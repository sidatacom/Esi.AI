using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Esi.AI.Models;
using Esi.AI.Studio.Data;
using Esi.AI.Studio.Hubs;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Esi.AI.Studio.Services;

public sealed class ModelLibraryService : ILocalModelCatalog, IModelDirectoryCatalog, IHuggingFaceCatalog, IModelDownloadManager, IAsyncDisposable
{
    private static readonly JsonSerializerOptions SettingsJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient httpClient;
    private readonly IHubContext<DataHub> hubContext;
    private readonly IDbContextFactory<ApplicationDbContext> dbContextFactory;
    private readonly ILocalModelScanner localModelScanner;
    private readonly ModelLibraryOptions options;
    private readonly ConcurrentDictionary<Guid, ModelDownloadStatus> downloads = new();
    private readonly ConcurrentDictionary<Guid, DownloadOperation> downloadOperations = new();
    private readonly Channel<DownloadOperation> downloadQueue = Channel.CreateUnbounded<DownloadOperation>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource queueCancellation = new();
    private readonly SemaphoreSlim persistenceLock = new(1, 1);
    private readonly SemaphoreSlim downloadSlots;
    private readonly SemaphoreSlim fileDownloadSlots;
    private readonly ConcurrentDictionary<string, ModelMemoryProfile> modelMemoryProfiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Task queueWorker;
    private int disposed;

    public ModelLibraryService(
        HttpClient httpClient,
        IHubContext<DataHub> hubContext,
        IDbContextFactory<ApplicationDbContext> dbContextFactory,
        IOptions<ModelLibraryOptions>? configuredOptions = null,
        ILocalModelScanner? localModelScanner = null)
    {
        this.httpClient = httpClient;
        this.hubContext = hubContext;
        this.dbContextFactory = dbContextFactory;
        this.localModelScanner = localModelScanner ?? new LocalModelScanner();
        this.options = ReadPersistedOptions(dbContextFactory, configuredOptions?.Value ?? new ModelLibraryOptions());
        if (!string.IsNullOrWhiteSpace(this.options.HuggingFaceToken))
            this.httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", this.options.HuggingFaceToken);
        downloadSlots = new(Math.Max(1, this.options.MaxParallelDownloads));
        fileDownloadSlots = new(Math.Max(1, this.options.MaxParallelFileDownloads));
        queueWorker = ProcessDownloadQueueAsync(queueCancellation.Token);
    }

    public IReadOnlyList<string> GetModelDirectories() => GetDirectories();

    public Task<IReadOnlyList<LocalModelInfo>> ScanLocalModelsAsync(CancellationToken cancellationToken = default) =>
        localModelScanner.ScanAsync(GetDirectories(), cancellationToken);

    public async Task<IReadOnlyList<LocalModelInfo>> ScanLocalModelsAsync(
        ConfigurationBackend backend,
        CancellationToken cancellationToken = default)
    {
        var models = await ScanLocalModelsAsync(cancellationToken);
        if (backend == ConfigurationBackend.OpenVino)
            return models.Where(model => model.Format == ReferenceModelFormat.OpenVinoIr).ToArray();

        return backend switch
        {
            ConfigurationBackend.Llama => models.Where(model => model.Format == ReferenceModelFormat.Gguf).ToArray(),
            ConfigurationBackend.Vllm => models.Where(model => model.Format == ReferenceModelFormat.Transformers).ToArray(),
            _ => []
        };
    }

    public async Task<IReadOnlyList<HuggingFaceModelInfo>> SearchHuggingFaceAsync(HuggingFaceSearchRequest request, CancellationToken cancellationToken = default)
    {
        var libraries = request.Libraries?
            .Where(library => !string.IsNullOrWhiteSpace(library) && !library.Equals("all", StringComparison.OrdinalIgnoreCase))
            .Select(library => library.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];
        var apps = request.Apps?
            .Where(app => !string.IsNullOrWhiteSpace(app) && !app.Equals("all", StringComparison.OrdinalIgnoreCase))
            .Select(app => app.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];
        if (IsRepositoryId(request.Query))
        {
            var modelId = request.Query!.Trim();
            var repository = await ResolveRepositoryAsync(modelId, cancellationToken);
            return [new HuggingFaceModelInfo(modelId, modelId.Split('/')[0], 0, 0, null, repository.LibraryName, repository.PipelineTag, repository.Tags)];
        }
        if (libraries.Length > 1 || apps.Length > 1)
        {
            IEnumerable<string?> libraryFilters = libraries.Length > 0 ? libraries.Select(library => (string?)library) : [null];
            IEnumerable<string?> appFilters = apps.Length > 0 ? apps.Select(app => (string?)app) : [null];
            var results = await Task.WhenAll(libraryFilters.SelectMany(library => appFilters.Select(app =>
                SearchHuggingFaceQueryAsync(request with
                {
                    Libraries = library is null ? null : [library],
                    Apps = app is null ? null : [app]
                }, cancellationToken))));
            var merged = new List<HuggingFaceModelInfo>();
            var seenModelIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var resultLimit = Math.Clamp(options.SearchLimit, 1, 100);
            for (var index = 0; index < results.Max(modelSet => modelSet.Count) && merged.Count < resultLimit; index++)
            {
                foreach (var modelSet in results)
                {
                    if (index >= modelSet.Count || !seenModelIds.Add(modelSet[index].Id))
                        continue;
                    merged.Add(modelSet[index]);
                    if (merged.Count == resultLimit)
                        break;
                }
            }

            return await ApplyMemoryFilterAsync(merged, request, cancellationToken);
        }

        var searchModels = await SearchHuggingFaceQueryAsync(
            request with
            {
                Libraries = libraries.Length == 1 ? libraries : null,
                Apps = apps.Length == 1 ? apps : null
            },
            cancellationToken);
        return await ApplyMemoryFilterAsync(searchModels, request, cancellationToken);
    }

    private static bool IsRepositoryId(string? query) =>
        query?.Trim().Split('/') is [var owner, var repository]
        && !string.IsNullOrWhiteSpace(owner)
        && !string.IsNullOrWhiteSpace(repository);

    private async Task<IReadOnlyList<HuggingFaceModelInfo>> ApplyMemoryFilterAsync(
        IReadOnlyList<HuggingFaceModelInfo> models,
        HuggingFaceSearchRequest request,
        CancellationToken cancellationToken)
    {
        if (request.VramBudgetGiB is not > 0 || request.ContextLength is not > 0)
            return models;

        using var limiter = new SemaphoreSlim(4);
        var matches = await Task.WhenAll(models.Select(async model =>
        {
            await limiter.WaitAsync(cancellationToken);
            try
            {
                return await FitsMemoryBudgetAsync(model.Id, request.VramBudgetGiB.Value, request.ContextLength.Value, cancellationToken);
            }
            finally
            {
                limiter.Release();
            }
        }));

        return models.Where((_, index) => matches[index]).ToArray();
    }

    private async Task<bool> FitsMemoryBudgetAsync(string modelId, int vramBudgetGiB, uint contextLength, CancellationToken cancellationToken)
    {
        if (!modelMemoryProfiles.TryGetValue(modelId, out var profile))
        {
            profile = await ReadModelMemoryProfileAsync(modelId, cancellationToken);
            if (profile is null)
                return false;
            modelMemoryProfiles.TryAdd(modelId, profile);
        }

        if (profile.MaximumContextLength < contextLength)
            return false;

        var kvCacheBytes = (double)contextLength * 2 * profile.LayerCount * profile.KeyValueHeadCount * profile.HeadDimension * 2;
        var estimatedBytes = profile.WeightBytes * 1.1 + kvCacheBytes * 1.1;
        var usableBytes = vramBudgetGiB * 1024d * 1024d * 1024d * .9;
        return estimatedBytes <= usableBytes;
    }

    private async Task<ModelMemoryProfile?> ReadModelMemoryProfileAsync(string modelId, CancellationToken cancellationToken)
    {
        try
        {
            var repository = await ResolveRepositoryAsync(modelId, cancellationToken);
            var weightBytes = GetModelWeightBytes(repository.Files);
            if (weightBytes is null)
                return null;

            using var response = await httpClient.GetAsync($"{GetRepositoryPath(modelId)}/resolve/{Uri.EscapeDataString(repository.Revision)}/config.json", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var config = document.RootElement;
            var layerCount = GetConfigNumber(config, "num_hidden_layers", "n_layer", "num_layers");
            var hiddenSize = GetConfigNumber(config, "hidden_size", "d_model", "n_embd");
            var attentionHeadCount = GetConfigNumber(config, "num_attention_heads", "n_head");
            var keyValueHeadCount = GetConfigNumber(config, "num_key_value_heads", "num_kv_heads") ?? attentionHeadCount;
            var maximumContextLength = GetConfigNumber(config, "max_position_embeddings", "max_seq_len", "max_model_len", "max_sequence_length", "seq_length");
            if (layerCount is null || hiddenSize is null || attentionHeadCount is null || keyValueHeadCount is null || maximumContextLength is null || attentionHeadCount == 0)
                return null;

            var headDimension = GetConfigNumber(config, "head_dim") ?? hiddenSize / attentionHeadCount.Value;
            return headDimension > 0
                ? new ModelMemoryProfile(weightBytes.Value, layerCount.Value, keyValueHeadCount.Value, headDimension.Value, maximumContextLength.Value)
                : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static long? GetModelWeightBytes(IReadOnlyList<RepositoryFile> files)
    {
        var weightFiles = files.Where(file => IsWeightFile(file.Name)).ToArray();
        if (weightFiles.Length == 0 || weightFiles.Any(file => file.SizeInBytes is null))
            return null;

        var ggufGroups = weightFiles
            .Where(file => file.Name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            .GroupBy(file => GetGgufSetKey(file.Name), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Sum(file => file.SizeInBytes!.Value))
            .ToArray();
        return ggufGroups.Length > 0 ? ggufGroups.Min() : weightFiles.Sum(file => file.SizeInBytes!.Value);
    }

    private static bool IsWeightFile(string fileName) =>
        fileName.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".pt", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".pth", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase);

    private static long? GetConfigNumber(JsonElement config, params string[] names)
    {
        foreach (var name in names)
        {
            if (!config.TryGetProperty(name, out var value))
                continue;
            if (value.TryGetInt64(out var number))
                return number;
            if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out number))
                return number;
        }

        if (config.TryGetProperty("text_config", out var textConfig) && textConfig.ValueKind == JsonValueKind.Object)
            return GetConfigNumber(textConfig, names);
        return null;
    }

    private static string GetRepositoryPath(string modelId)
    {
        var segments = modelId.Split('/');
        return $"{Uri.EscapeDataString(segments[0])}/{Uri.EscapeDataString(segments[1])}";
    }

    private async Task<IReadOnlyList<HuggingFaceModelInfo>> SearchHuggingFaceQueryAsync(
        HuggingFaceSearchRequest request,
        CancellationToken cancellationToken)
    {
        await RefreshHuggingFaceAuthorizationAsync(cancellationToken);
        var queryParts = new List<string> { $"search={Uri.EscapeDataString(request.Query ?? string.Empty)}" };
        AddQueryParts(queryParts, "filter", request.Libraries);
        AddQueryParts(queryParts, "pipeline_tag", request.Tasks);
        AddQueryParts(queryParts, "num_parameters", request.ParameterRanges);
        AddPrefixedFilterParts(queryParts, request.Languages, "language:");
        AddQueryParts(queryParts, "filter", request.Licenses);
        AddPrefixedFilterParts(queryParts, request.Hardware, "hardware:");
        if (request.BaseOnly)
            AddQueryPart(queryParts, "filter", "base");
        AddQueryParts(queryParts, "filter", request.Filters);
        AddQueryParts(queryParts, "apps", request.Apps);
        AddQueryParts(queryParts, "inference_provider", request.InferenceAvailable ? ["all"] : request.InferenceProviders);
        if (!string.IsNullOrWhiteSpace(request.Sort) && !request.Sort.Equals("trending", StringComparison.OrdinalIgnoreCase))
            AddQueryPart(queryParts, "sort", request.Sort);
        queryParts.Add("limit=" + Math.Clamp(options.SearchLimit, 1, 100));
        queryParts.Add("direction=-1");
        var url = "api/models?" + string.Join('&', queryParts);
        using var response = await httpClient.GetAsync(url, cancellationToken);
        EnsureHuggingFaceSuccessStatusCode(response);
        var models = await response.Content.ReadFromJsonAsync<List<HuggingFaceModelInfo>>(cancellationToken: cancellationToken) ?? [];
        return models;
    }

    public async Task<HuggingFaceRepositoryMetadata> GetHuggingFaceModelMetadataAsync(
        string modelId,
        CancellationToken cancellationToken = default)
    {
        ValidateModelId(modelId);
        var repository = await ResolveRepositoryAsync(modelId, cancellationToken);
        return new(modelId, repository.Revision, repository.LibraryName, repository.PipelineTag, repository.Tags ?? []);
    }

    private static void AddQueryPart(List<string> queryParts, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !value.Equals("all", StringComparison.OrdinalIgnoreCase))
            queryParts.Add($"{name}={Uri.EscapeDataString(value.Trim())}");
    }

    private static void AddQueryParts(List<string> queryParts, string name, IEnumerable<string>? values)
    {
        if (values is null)
            return;

        foreach (var value in values)
            AddQueryPart(queryParts, name, value);
    }

    private static void AddPrefixedFilterParts(List<string> queryParts, IEnumerable<string>? values, string prefix)
    {
        if (values is null)
            return;

        foreach (var value in values)
            AddQueryPart(queryParts, "filter", prefix + value);
    }

    public async Task<Guid> StartDownloadAsync(string modelId, string? fileName, string library = "gguf", CancellationToken cancellationToken = default)
    {
        ValidateModelId(modelId);
        await RefreshHuggingFaceAuthorizationAsync(cancellationToken);

        var normalizedLibrary = library.ToLowerInvariant();
        var repository = await ResolveRepositoryAsync(modelId, cancellationToken);
        var selectedFiles = normalizedLibrary switch
        {
            "gguf" => SelectGgufFiles(repository.Files, fileName),
            "strata" => SelectStrataFiles(repository.Files, fileName),
            _ => SelectRepositoryFiles(repository.Files)
        };
        if (selectedFiles.Count == 0)
            throw new InvalidOperationException("The Hugging Face repository does not contain downloadable files.");
        var directory = GetDirectories().FirstOrDefault() ?? throw new InvalidOperationException("No model directory is configured.");
        Directory.CreateDirectory(directory);
        var destination = normalizedLibrary == "gguf"
            ? directory
            : Path.Combine(directory, Path.GetFileName(modelId));
        Directory.CreateDirectory(destination);
        var downloadId = Guid.NewGuid();
        var operation = new DownloadOperation(downloadId, modelId, normalizedLibrary, selectedFiles.Select(file => file.Name).ToArray(), destination, repository.Revision);
        operation.InitializeFileStatuses(
            selectedFiles.Select(file => GetDownloadFilePath(destination, file.Name)).ToArray(),
            selectedFiles.Select(file => new DownloadFileStatus(file.Name, 0, file.SizeInBytes, false)).ToArray());
        var initialStatus = CreateDownloadStatus(operation, queued: true);
        downloads[downloadId] = initialStatus;
        downloadOperations[downloadId] = operation;
        await PersistDownloadAsync(operation, initialStatus, cancellationToken);
        await PublishDownloadUpdateAsync(initialStatus, eventName: "ModelDownload_Create");
        await downloadQueue.Writer.WriteAsync(operation, cancellationToken);
        return downloadId;
    }

    public async Task<IReadOnlyList<ModelDownloadOption>> GetDownloadOptionsAsync(string modelId, string library = "gguf", CancellationToken cancellationToken = default)
    {
        ValidateModelId(modelId);

        if (library.Equals("openvino", StringComparison.OrdinalIgnoreCase))
            return [new ModelDownloadOption("OpenVINO repository", 0)];

        var repository = await ResolveRepositoryAsync(modelId, cancellationToken);
        if (library.Equals("strata", StringComparison.OrdinalIgnoreCase))
        {
            var strataFiles = repository.Files
                .Where(file => file.Name.EndsWith(".strata", StringComparison.OrdinalIgnoreCase))
                .Where(file => IsStrataMainPackFile(file.Name))
                .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (strataFiles.Length == 0)
                throw new InvalidOperationException("The Hugging Face repository does not contain a native Strata file.");
            return strataFiles.Select(file =>
            {
                var selected = SelectStrataFiles(repository.Files, file.Name);
                var size = selected.All(item => item.SizeInBytes is not null)
                    ? (long?)selected.Sum(item => item.SizeInBytes!.Value)
                    : null;
                return new ModelDownloadOption(file.Name, selected.Count, size);
            }).ToArray();
        }
        if (!library.Equals("gguf", StringComparison.OrdinalIgnoreCase))
        {
            var repositoryFiles = SelectRepositoryFiles(repository.Files);
            var size = repositoryFiles.All(file => file.SizeInBytes is not null)
                ? (long?)repositoryFiles.Sum(file => file.SizeInBytes!.Value)
                : null;
            return [new ModelDownloadOption(string.Empty, repositoryFiles.Count, size)];
        }

        var files = SelectGgufFiles(repository.Files, null, requireSelection: false);
        return files
            .GroupBy(file => GetGgufSetKey(file.Name), StringComparer.OrdinalIgnoreCase)
            .Select(group => new ModelDownloadOption(
                group.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase).First().Name,
                group.Count(),
                group.All(file => file.SizeInBytes is not null) ? group.Sum(file => file.SizeInBytes!.Value) : null))
            .OrderBy(option => option.FileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void ValidateModelId(string modelId)
    {
        var segments = modelId.Split('/');
        if (string.IsNullOrWhiteSpace(modelId) || segments.Length != 2 || segments.Any(string.IsNullOrWhiteSpace) || segments.Any(segment => segment is "." or ".." || segment.Contains('\\')))
            throw new ArgumentException("A Hugging Face model id in the form owner/repository is required.", nameof(modelId));
    }

    public async Task PauseDownloadAsync(Guid downloadId, CancellationToken cancellationToken = default)
    {
        if (!downloadOperations.TryGetValue(downloadId, out var operation))
            return;

        operation.RequestPause();
        if (operation.Task is not null)
            await operation.Task.WaitAsync(cancellationToken);
    }

    public async Task ResumeDownloadAsync(Guid downloadId, CancellationToken cancellationToken = default)
    {
        if (!downloadOperations.TryGetValue(downloadId, out var operation) || !downloads.TryGetValue(downloadId, out var status) || !status.Paused)
            return;

        operation.Resume();
        operation.PrepareForQueue();
        var resumed = status with { Paused = false, Error = null, Queued = true };
        downloads[downloadId] = resumed;
        await PersistDownloadAsync(operation, resumed, cancellationToken);
        await PublishDownloadUpdateAsync(resumed);
        await downloadQueue.Writer.WriteAsync(operation, cancellationToken);
    }

    public async Task CancelDownloadAsync(Guid downloadId, CancellationToken cancellationToken = default)
    {
        if (!downloadOperations.TryGetValue(downloadId, out var operation) ||
            !downloads.TryGetValue(downloadId, out var status) ||
            status.Completed)
            return;

        operation.RequestCancel();
        await operation.Task.WaitAsync(cancellationToken);

        if (downloads.TryGetValue(downloadId, out var completed) && completed.Completed)
            return;

        DeleteDownloadFiles(operation);
        downloads.TryRemove(downloadId, out _);
        downloadOperations.TryRemove(downloadId, out _);
        await DeletePersistedDownloadAsync(downloadId, cancellationToken);
        await PublishDownloadUpdateAsync(status with { Error = null, Paused = false, Queued = false }, cancelled: true, eventName: "ModelDownload_Delete");
    }

    public async Task DeleteCompletedDownloadsAsync(CancellationToken cancellationToken = default)
    {
        var completedDownloads = downloads.Values.Where(status => status.Completed).ToArray();
        foreach (var status in completedDownloads)
        {
            if (!downloads.TryRemove(status.Id, out var removedStatus) || !removedStatus.Completed)
                continue;

            downloadOperations.TryRemove(status.Id, out _);
            await DeletePersistedDownloadAsync(status.Id, cancellationToken);
            await PublishDownloadUpdateAsync(removedStatus, cancelled: true, eventName: "ModelDownload_Delete");
        }
    }

    public async Task DeleteFailedDownloadsAsync(CancellationToken cancellationToken = default)
    {
        var failedDownloads = downloads.Values
            .Where(status => !status.Completed && !string.IsNullOrWhiteSpace(status.Error))
            .ToArray();
        foreach (var status in failedDownloads)
        {
            if (!downloads.TryRemove(status.Id, out var removedStatus))
                continue;

            if (downloadOperations.TryRemove(status.Id, out var operation))
                DeleteDownloadFiles(operation);
            await DeletePersistedDownloadAsync(status.Id, cancellationToken);
            await PublishDownloadUpdateAsync(removedStatus, cancelled: true, eventName: "ModelDownload_Delete");
        }
    }

    public async Task RestoreDownloadsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var persistedDownloads = await db.ModelDownloads
            .AsNoTracking()
            .Where(download => !download.Completed)
            .ToArrayAsync(cancellationToken);

        foreach (var persistedDownload in persistedDownloads)
        {
            var fileNames = JsonSerializer.Deserialize<string[]>(persistedDownload.FileNamesJson) ?? [];
            var fileStatuses = JsonSerializer.Deserialize<DownloadFileStatus[]>(persistedDownload.FileStatusesJson) ?? [];
            if (fileNames.Length == 0)
                continue;

            var operation = new DownloadOperation(
                persistedDownload.Id,
                persistedDownload.ModelId,
                persistedDownload.Library,
                fileNames,
                persistedDownload.DestinationPath,
                persistedDownload.Revision);
            var filePaths = fileNames.Select(fileName => GetDownloadFilePath(persistedDownload.DestinationPath, fileName)).ToArray();
            operation.InitializeFileStatuses(filePaths, fileStatuses);

            var allFilesCompleted = operation.FileStatuses.All(file => file.Completed);
            var needsManualResume = !allFilesCompleted && string.IsNullOrWhiteSpace(persistedDownload.Error);
            var status = CreateDownloadStatus(operation, completed: allFilesCompleted) with
            {
                Error = persistedDownload.Error,
                Paused = needsManualResume || (persistedDownload.Paused && !allFilesCompleted)
            };
            downloads[operation.Id] = status;
            downloadOperations[operation.Id] = operation;
            operation.Completion.TrySetResult();

            if (allFilesCompleted || needsManualResume)
            {
                await PersistDownloadAsync(operation, status, cancellationToken);
            }
        }
    }

    public ModelDownloadStatus? GetDownload(Guid downloadId) =>
        downloads.TryGetValue(downloadId, out var status) ? status : null;

    /// <summary>Returns the current in-memory state of all model downloads.</summary>
    public IReadOnlyList<ModelDownloadStatus> GetDownloads() =>
        downloads.Values.OrderByDescending(status => status.Id).ToArray();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        downloadQueue.Writer.TryComplete();
        foreach (var operation in downloadOperations.Values)
            operation.RequestPause();
        queueCancellation.Cancel();
        try
        {
            await queueWorker;
        }
        catch (OperationCanceledException)
        {
        }
        queueCancellation.Dispose();
        downloadSlots.Dispose();
        fileDownloadSlots.Dispose();
        persistenceLock.Dispose();
    }

    private async Task ProcessDownloadQueueAsync(CancellationToken cancellationToken)
    {
        var runningDownloads = new List<Task>();
        await foreach (var operation in downloadQueue.Reader.ReadAllAsync(cancellationToken))
        {
            try
            {
                await downloadSlots.WaitAsync(operation.Token);
            }
            catch (OperationCanceledException) when (operation.CancelRequested)
            {
                operation.Completion.TrySetResult();
                continue;
            }

            runningDownloads.Add(ProcessQueuedDownloadAsync(operation));
        }
        await Task.WhenAll(runningDownloads);
    }

    private async Task ProcessQueuedDownloadAsync(DownloadOperation operation)
    {
        try
        {
            await DownloadAsync(operation);
        }
        finally
        {
            downloadSlots.Release();
            operation.Completion.TrySetResult();
        }
    }

    private async Task<RepositorySnapshot> ResolveRepositoryAsync(string modelId, CancellationToken cancellationToken)
    {
        await RefreshHuggingFaceAuthorizationAsync(cancellationToken);
        var modelSegments = modelId.Split('/');
        using var response = await httpClient.GetAsync($"api/models/{Uri.EscapeDataString(modelSegments[0])}/{Uri.EscapeDataString(modelSegments[1])}", cancellationToken);
        EnsureHuggingFaceSuccessStatusCode(response);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var revision = document.RootElement.TryGetProperty("sha", out var sha) && sha.ValueKind == JsonValueKind.String && sha.GetString() is { Length: > 0 } value
            ? value
            : "main";
        var libraryName = document.RootElement.TryGetProperty("library_name", out var library) && library.ValueKind == JsonValueKind.String
            ? library.GetString()
            : null;
        var pipelineTag = document.RootElement.TryGetProperty("pipeline_tag", out var pipeline) && pipeline.ValueKind == JsonValueKind.String
            ? pipeline.GetString()
            : null;
        var tags = document.RootElement.TryGetProperty("tags", out var tagValues) && tagValues.ValueKind == JsonValueKind.Array
            ? tagValues.EnumerateArray()
                .Where(tag => tag.ValueKind == JsonValueKind.String)
                .Select(tag => tag.GetString())
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag!)
                .ToArray()
            : [];
        var files = document.RootElement.TryGetProperty("siblings", out var siblings)
            ? siblings.EnumerateArray()
                .Select(item => item.TryGetProperty("rfilename", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .ToArray()
            : [];
        var fileSizes = await ResolveFileSizesAsync(modelSegments, revision, cancellationToken);
        var repositoryFiles = files
            .Select(file => new RepositoryFile(file, fileSizes.TryGetValue(file, out var size) ? size : null))
            .ToArray();
        return repositoryFiles.Length > 0
            ? new RepositorySnapshot(repositoryFiles, revision, libraryName, pipelineTag, tags)
            : throw new InvalidOperationException("The Hugging Face repository does not contain downloadable files.");
    }

    private async Task<IReadOnlyDictionary<string, long>> ResolveFileSizesAsync(string[] modelSegments, string revision, CancellationToken cancellationToken)
    {
        var treeUrl = $"api/models/{Uri.EscapeDataString(modelSegments[0])}/{Uri.EscapeDataString(modelSegments[1])}/tree/{Uri.EscapeDataString(revision)}?recursive=true";
        using var response = await httpClient.GetAsync(treeUrl, cancellationToken);
        EnsureHuggingFaceSuccessStatusCode(response);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind is not JsonValueKind.Array)
            return new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        return document.RootElement.EnumerateArray()
            .Where(item => item.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String
                && item.TryGetProperty("size", out var size) && size.TryGetInt64(out _))
            .ToDictionary(item => item.GetProperty("path").GetString()!, item => item.GetProperty("size").GetInt64(), StringComparer.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<RepositoryFile> SelectGgufFiles(IReadOnlyList<RepositoryFile> files, string? requestedFile, bool requireSelection = true)
    {
        var ggufFiles = files.Where(file => file.Name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (ggufFiles.Length == 0)
            throw new InvalidOperationException("The Hugging Face repository does not contain a GGUF file.");
        if (string.IsNullOrWhiteSpace(requestedFile))
        {
            if (requireSelection && ggufFiles.Length > 1)
                throw new InvalidOperationException("Select a GGUF quantization before starting the download.");
            return ggufFiles;
        }

        var selectedKey = GetGgufSetKey(Path.GetFileName(requestedFile));
        var selectedFiles = ggufFiles.Where(file => GetGgufSetKey(file.Name).Equals(selectedKey, StringComparison.OrdinalIgnoreCase)).ToArray();
        return selectedFiles.Length > 0
            ? selectedFiles
            : throw new InvalidOperationException("The selected GGUF file is not present in the Hugging Face repository.");
    }

    private static IReadOnlyList<RepositoryFile> SelectRepositoryFiles(IReadOnlyList<RepositoryFile> files)
    {
        var repositoryFiles = files.Where(file => !Path.GetFileName(file.Name).StartsWith(".", StringComparison.Ordinal)).ToArray();
        return repositoryFiles.Length > 0
            ? repositoryFiles
            : throw new InvalidOperationException("The Hugging Face repository does not contain downloadable files.");
    }

    private static IReadOnlyList<RepositoryFile> SelectStrataFiles(IReadOnlyList<RepositoryFile> files, string? requestedFile)
    {
        if (string.IsNullOrWhiteSpace(requestedFile))
        {
            requestedFile = files.Any(file =>
                file.Name.Equals("Qwen4-35B-A3B-Balanced-v3-abliterated.strata", StringComparison.OrdinalIgnoreCase))
                ? "Qwen4-35B-A3B-Balanced-v3-abliterated.strata"
                : "Qwen4-35B-A3B-Uncensored-v6-IQ3_S-GSQ-Repair.strata";
        }

        var selectedName = Path.GetFileName(requestedFile);
        var selected = files.FirstOrDefault(file =>
            file.Name.Equals(selectedName, StringComparison.OrdinalIgnoreCase));
        if (selected is null)
            throw new InvalidOperationException("The selected native Strata file is not present in the Hugging Face repository.");

        var ple = files.FirstOrDefault(file =>
            file.Name.Equals("Qwen4-35B-A3B-PLE-Q4.gguf", StringComparison.OrdinalIgnoreCase))
            ?? files.FirstOrDefault(file =>
                file.Name.EndsWith("-PLE-Q4.gguf", StringComparison.OrdinalIgnoreCase));
        if (ple is null)
            throw new InvalidOperationException("The shared PLE table required by the native Strata model is missing.");

        var tokenizer = files
            .Where(file => file.Name.StartsWith("tokenizer/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (tokenizer.Length == 0)
            throw new InvalidOperationException("The tokenizer files required by the native Strata model are missing.");

        return [selected, ple, .. tokenizer];
    }

    private static bool IsStrataMainPackFile(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return name.EndsWith(".strata", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("MTP", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Vision", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Loop", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetGgufSetKey(string fileName)
    {
        var name = Path.GetFileName(fileName);
        var shardIndex = name.IndexOf("-000", StringComparison.OrdinalIgnoreCase);
        return shardIndex > 0 && name.Contains("-of-", StringComparison.OrdinalIgnoreCase)
            ? name[..shardIndex]
            : name;
    }

    private async Task DownloadAsync(DownloadOperation operation)
    {
        var downloadId = operation.Id;
        var modelId = operation.ModelId;
        var fileNames = operation.FileNames;
        var destination = operation.Destination;
        try
        {
            if (operation.CancelRequested)
                return;

            await RefreshHuggingFaceAuthorizationAsync(operation.Token);

            var filePaths = fileNames.Select(fileName => GetDownloadFilePath(destination, fileName)).ToArray();
            operation.InitializeFileStatuses(filePaths, operation.FileStatuses);
            await PublishDownloadStatusAsync(operation, false);
            var modelSegments = modelId.Split('/');
            await Task.WhenAll(fileNames.Select((fileName, index) =>
                DownloadFileAsync(operation, fileName, filePaths[index], modelSegments)));
            var missingFiles = filePaths
                .Where(filePath => !File.Exists(filePath) || new FileInfo(filePath).Length == 0)
                .Select(Path.GetFileName)
                .ToArray();
            if (missingFiles.Length > 0)
                throw new InvalidOperationException($"Download unvollständig. Fehlende Dateien: {string.Join(", ", missingFiles)}");
            var completed = CreateDownloadStatus(operation, completed: true);
            downloads[downloadId] = completed;
            var localModels = await ScanLocalModelsAsync();
            await PersistDownloadAsync(operation, completed);
            await PublishDownloadUpdateAsync(completed, localModels);
        }
        catch (OperationCanceledException) when (operation.CancelRequested)
        {
        }
        catch (OperationCanceledException) when (operation.PauseRequested)
        {
            if (downloads.TryGetValue(downloadId, out var currentStatus))
            {
                var paused = currentStatus with { Paused = true, Error = null };
                downloads[downloadId] = paused;
                await PersistDownloadAsync(operation, paused);
                await PublishDownloadUpdateAsync(paused);
            }
        }
        catch (Exception exception)
        {
            var currentStatus = downloads.TryGetValue(downloadId, out var status)
                ? status
                : CreateDownloadStatus(operation);
            var failed = currentStatus with { Error = exception.Message, Paused = false };
            downloads[downloadId] = failed;
            await PersistDownloadAsync(operation, failed);
            await PublishDownloadUpdateAsync(failed);
        }
    }

    private async Task DownloadFileAsync(DownloadOperation operation, string fileName, string filePath, string[] modelSegments)
    {
        await fileDownloadSlots.WaitAsync(operation.Token);
        try
        {
            var fileOffset = File.Exists(filePath) ? new FileInfo(filePath).Length : 0;
            var knownStatus = operation.GetFileStatus(fileName);
            if (knownStatus?.Completed == true)
            {
                return;
            }

            if (knownStatus?.TotalBytes is { } knownTotalBytes && fileOffset == knownTotalBytes)
            {
                await PublishFileStatusAsync(operation, new DownloadFileStatus(fileName, fileOffset, knownTotalBytes, true));
                return;
            }

            if (knownStatus?.TotalBytes is { } expectedBytes && fileOffset > expectedBytes)
            {
                File.Delete(filePath);
                fileOffset = 0;
            }

            var downloadUrl = $"{Uri.EscapeDataString(modelSegments[0])}/{Uri.EscapeDataString(modelSegments[1])}/resolve/{Uri.EscapeDataString(operation.Revision)}/{Uri.EscapeDataString(fileName)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            if (fileOffset > 0)
                request.Headers.Range = new RangeHeaderValue(fileOffset, null);
            var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, operation.Token);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && fileOffset > 0)
            {
                var remoteLength = response.Content.Headers.ContentRange?.Length;
                response.Dispose();
                if (remoteLength == fileOffset)
                {
                    await PublishFileStatusAsync(operation, new DownloadFileStatus(fileName, fileOffset, remoteLength, true));
                    return;
                }

                fileOffset = 0;
                using var restartRequest = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
                response = await httpClient.SendAsync(restartRequest, HttpCompletionOption.ResponseHeadersRead, operation.Token);
            }

            using (response)
            {
                EnsureHuggingFaceSuccessStatusCode(response);
                var append = fileOffset > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                if (!append)
                    fileOffset = 0;
                var totalBytes = response.Content.Headers.ContentLength is { } contentLength
                    ? (long?)(fileOffset + contentLength)
                    : null;
                await PublishFileStatusAsync(operation, new DownloadFileStatus(fileName, fileOffset, totalBytes, false));
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                await using var source = await response.Content.ReadAsStreamAsync(operation.Token);
                await using var target = new FileStream(filePath, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true);
                var downloaded = fileOffset;
                var buffer = new byte[1024 * 1024];
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(), operation.Token)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), operation.Token);
                    downloaded += read;
                    await PublishFileStatusAsync(operation, new DownloadFileStatus(fileName, downloaded, totalBytes, false));
                }
                await target.FlushAsync(operation.Token);
                await PublishFileStatusAsync(operation, new DownloadFileStatus(fileName, downloaded, totalBytes, true));
            }
        }
        finally
        {
            fileDownloadSlots.Release();
        }
    }

    private async Task PublishDownloadStatusAsync(DownloadOperation operation, bool queued)
    {
        var status = CreateDownloadStatus(operation, queued: queued);
        downloads[operation.Id] = status;
        operation.MarkStatusPublished(DateTimeOffset.UtcNow);
        await PersistDownloadAsync(operation, status);
        await PublishDownloadUpdateAsync(status);
    }

    private async Task PublishFileStatusAsync(DownloadOperation operation, DownloadFileStatus fileStatus)
    {
        ModelDownloadStatus status;
        lock (operation.SyncRoot)
        {
            operation.SetFileStatus(fileStatus);
            status = CreateDownloadStatus(operation);
            downloads[operation.Id] = status;
            if (!fileStatus.Completed && !operation.ShouldPublishStatus(DateTimeOffset.UtcNow))
                return;
        }
        await PersistDownloadAsync(operation, status);
        await PublishDownloadUpdateAsync(status);
    }

    private async Task PersistDownloadAsync(
        DownloadOperation operation,
        ModelDownloadStatus status,
        CancellationToken cancellationToken = default)
    {
        await persistenceLock.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await db.ModelDownloads.SingleOrDefaultAsync(download => download.Id == operation.Id, cancellationToken);
            if (entity is null)
            {
                entity = new ModelDownloadEntity
                {
                    Id = operation.Id,
                    CreatedAtUtc = DateTime.UtcNow
                };
                db.ModelDownloads.Add(entity);
            }

            entity.ModelId = operation.ModelId;
            entity.Library = operation.Library;
            entity.DestinationPath = operation.Destination;
            entity.Revision = operation.Revision;
            entity.FileNamesJson = JsonSerializer.Serialize(operation.FileNames);
            entity.FileStatusesJson = JsonSerializer.Serialize(status.Files ?? operation.FileStatuses);
            entity.Paused = status.Paused;
            entity.Completed = status.Completed;
            entity.Error = status.Error;
            entity.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            persistenceLock.Release();
        }
    }

    private async Task DeletePersistedDownloadAsync(Guid downloadId, CancellationToken cancellationToken)
    {
        await persistenceLock.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await db.ModelDownloads.SingleOrDefaultAsync(download => download.Id == downloadId, cancellationToken);
            if (entity is null)
                return;

            db.ModelDownloads.Remove(entity);
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            persistenceLock.Release();
        }
    }

    private static void DeleteDownloadFiles(DownloadOperation operation)
    {
        foreach (var fileName in operation.FileNames)
        {
            var path = GetDownloadFilePath(operation.Destination, fileName);
            if (File.Exists(path))
                File.Delete(path);
        }

        if (!operation.Library.Equals("gguf", StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(operation.Destination) &&
            !Directory.EnumerateFileSystemEntries(operation.Destination).Any())
            Directory.Delete(operation.Destination);
    }

    private static ModelDownloadStatus CreateDownloadStatus(DownloadOperation operation, bool completed = false, bool queued = false)
    {
        var files = operation.FileStatuses;
        var bytesDownloaded = files.Sum(file => file.BytesDownloaded);
        long? totalBytes = files.All(file => file.TotalBytes is not null)
            ? files.Sum(file => file.TotalBytes!.Value)
            : null;
        return new ModelDownloadStatus(operation.Id, operation.ModelId,
            files.Count == 1 ? files[0].FileName : "Modelldateien",
            operation.Destination, bytesDownloaded, totalBytes, completed, null, false, queued, files);
    }

    private static void EnsureHuggingFaceSuccessStatusCode(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException("Hugging Face verweigert den Zugriff auf dieses Repository. Für private oder geschützte Modelle bitte ModelLibrary:HuggingFaceToken oder die Umgebungsvariable HF_TOKEN konfigurieren.");

        response.EnsureSuccessStatusCode();
    }

    private static string GetDownloadFilePath(string destination, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains('\0'))
            throw new InvalidOperationException("The Hugging Face file name is invalid.");

        var normalizedFileName = fileName.Replace('\\', '/');
        if (Path.IsPathRooted(normalizedFileName))
            throw new InvalidOperationException("The Hugging Face file path must be relative.");

        var root = Path.GetFullPath(destination);
        var path = Path.GetFullPath(Path.Combine(root, normalizedFileName.Replace('/', Path.DirectorySeparatorChar)));
        var relativePath = Path.GetRelativePath(root, path);
        if (relativePath is "." or ".." || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
            throw new InvalidOperationException("The Hugging Face file path is outside the model directory.");

        return path;
    }

    private Task PublishDownloadUpdateAsync(ModelDownloadStatus status, IReadOnlyList<LocalModelInfo>? localModels = null, bool cancelled = false, string eventName = "ModelDownload_Update")
    {
        var download = new DownloadStatus(status.Id, status.ModelId, status.FileName, status.DestinationPath,
            status.BytesDownloaded, status.TotalBytes, status.Completed, status.Error, status.Paused, status.Queued, status.Files);
        var models = localModels?.Select(model => new LocalModel(
            model.Name,
            model.Path,
            model.SizeInBytes,
            model.LastWriteTimeUtc,
            model.Format,
            Files: model.Files)).ToArray();
        return hubContext.Clients.All.SendAsync(eventName, new ModelDownloadUpdate(download, models, cancelled));
    }

    private IReadOnlyList<string> GetDirectories()
    {
        var directories = options.Directories
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Select(ExpandDirectory)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (directories.Count == 0)
            directories.Add("/home/llm/models");
        return directories.Take(1).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string ExpandDirectory(string directory)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        directory = directory.Replace("%USERPROFILE%", userProfile, StringComparison.OrdinalIgnoreCase);
        if (directory.StartsWith("~/", StringComparison.Ordinal))
            directory = Path.Combine(userProfile, directory[2..]);
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(directory));
    }

    private static ModelLibraryOptions ReadPersistedOptions(
        IDbContextFactory<ApplicationDbContext>? dbContextFactory,
        ModelLibraryOptions configuredOptions)
    {
        if (dbContextFactory is null)
            return configuredOptions;

        using var db = dbContextFactory.CreateDbContext();
        var json = db.ApplicationSettings.AsNoTracking()
            .Select(settings => settings.InferenceTimeoutsJson)
            .SingleOrDefault();
        if (string.IsNullOrWhiteSpace(json))
            return configuredOptions;

        var settings = JsonSerializer.Deserialize<ApplicationSettings>(json, SettingsJsonOptions);
        var persisted = settings?.ModelLibrary;
        if (persisted is null)
            return configuredOptions;

        return new ModelLibraryOptions
        {
            Directories = persisted.Directories?.ToList() ?? [],
            SearchLimit = persisted.SearchLimit,
            MaxParallelDownloads = persisted.MaxParallelDownloads,
            MaxParallelFileDownloads = persisted.MaxParallelFileDownloads,
            HuggingFaceToken = string.IsNullOrWhiteSpace(persisted.HuggingFaceToken)
                ? configuredOptions.HuggingFaceToken
                : persisted.HuggingFaceToken
        };
    }

    private async Task RefreshHuggingFaceAuthorizationAsync(CancellationToken cancellationToken)
    {
        if (dbContextFactory is null)
        {
            httpClient.DefaultRequestHeaders.Authorization = string.IsNullOrWhiteSpace(options.HuggingFaceToken)
                ? null
                : new AuthenticationHeaderValue("Bearer", options.HuggingFaceToken);
            return;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var json = await db.ApplicationSettings.AsNoTracking()
            .Select(settings => settings.InferenceTimeoutsJson)
            .SingleOrDefaultAsync(cancellationToken);
        var configuredToken = options.HuggingFaceToken;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                configuredToken = JsonSerializer.Deserialize<ApplicationSettings>(json, SettingsJsonOptions)?.ModelLibrary?.HuggingFaceToken
                    ?? configuredToken;
            }
            catch (JsonException)
            {
                // Keep the process configuration token when persisted settings are invalid.
            }
        }

        httpClient.DefaultRequestHeaders.Authorization = string.IsNullOrWhiteSpace(configuredToken)
            ? null
            : new AuthenticationHeaderValue("Bearer", configuredToken);
    }
}

public sealed class ModelLibraryOptions
{
    public List<string> Directories { get; set; } = [];
    public int SearchLimit { get; set; } = 20;
    public int MaxParallelDownloads { get; set; } = 3;
    public int MaxParallelFileDownloads { get; set; } = 2;
    public string? HuggingFaceToken { get; set; }
}

public sealed record HuggingFaceModelInfo(
    string Id,
    string? Author,
    long Downloads,
    long Likes,
    DateTime? LastModified,
    [property: JsonPropertyName("library_name")] string? LibraryName = null,
    [property: JsonPropertyName("pipeline_tag")] string? PipelineTag = null,
    IReadOnlyList<string>? Tags = null);

internal sealed record RepositoryFile(string Name, long? SizeInBytes);

internal sealed record RepositorySnapshot(
    IReadOnlyList<RepositoryFile> Files,
    string Revision,
    string? LibraryName = null,
    string? PipelineTag = null,
    IReadOnlyList<string>? Tags = null);

public sealed record HuggingFaceRepositoryMetadata(
    string ModelId,
    string Revision,
    string? LibraryName,
    string? PipelineTag,
    IReadOnlyList<string> Tags);

internal sealed record ModelMemoryProfile(
    long WeightBytes,
    long LayerCount,
    long KeyValueHeadCount,
    long HeadDimension,
    long MaximumContextLength);

public sealed record ModelDownloadStatus(Guid Id, string ModelId, string FileName, string DestinationPath, long BytesDownloaded, long? TotalBytes, bool Completed, string? Error, bool Paused = false, bool Queued = false, IReadOnlyList<DownloadFileStatus>? Files = null);

internal sealed class DownloadOperation(Guid id, string modelId, string library, IReadOnlyList<string> fileNames, string destination, string revision)
{
    private CancellationTokenSource cancellationTokenSource = new();
    private int cancelRequested;
    private int pauseRequested;

    public Guid Id { get; } = id;
    public string ModelId { get; } = modelId;
    public string Library { get; } = library;
    public IReadOnlyList<string> FileNames { get; } = fileNames;
    public string Destination { get; } = destination;
    public string Revision { get; } = revision;
    private TaskCompletionSource completion = CreateCompletionSource();
    private readonly ConcurrentDictionary<string, DownloadFileStatus> fileStatuses = new(StringComparer.OrdinalIgnoreCase);
    public Task Task => completion.Task;
    public TaskCompletionSource Completion => completion;
    public object SyncRoot { get; } = new();
    public IReadOnlyList<DownloadFileStatus> FileStatuses => fileStatuses.Values.OrderBy(file => file.FileName, StringComparer.OrdinalIgnoreCase).ToArray();
    public bool PauseRequested => Volatile.Read(ref pauseRequested) != 0;
    public bool CancelRequested => Volatile.Read(ref cancelRequested) != 0;
    public CancellationToken Token => cancellationTokenSource.Token;
    private DateTimeOffset statusPublishedAtUtc;

    public void PrepareForQueue() => completion = CreateCompletionSource();

    public void InitializeFileStatuses(IReadOnlyList<string> filePaths, IReadOnlyList<DownloadFileStatus>? knownStatuses = null)
    {
        for (var index = 0; index < FileNames.Count; index++)
        {
            var fileName = FileNames[index];
            var path = filePaths[index];
            var bytesDownloaded = File.Exists(path) ? new FileInfo(path).Length : 0;
            var knownStatus = knownStatuses?.FirstOrDefault(status => status.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
            var completed = knownStatus?.TotalBytes is { } totalBytes && bytesDownloaded >= totalBytes;
            fileStatuses[fileName] = new DownloadFileStatus(fileName, bytesDownloaded, knownStatus?.TotalBytes, completed);
        }
    }

    public void SetFileStatus(DownloadFileStatus status) => fileStatuses[status.FileName] = status;

    public DownloadFileStatus? GetFileStatus(string fileName) =>
        fileStatuses.TryGetValue(fileName, out var status) ? status : null;

    public void RequestPause()
    {
        Volatile.Write(ref pauseRequested, 1);
        cancellationTokenSource.Cancel();
    }

    public void RequestCancel()
    {
        Volatile.Write(ref cancelRequested, 1);
        cancellationTokenSource.Cancel();
    }

    public void Resume()
    {
        cancellationTokenSource = new CancellationTokenSource();
        Volatile.Write(ref pauseRequested, 0);
    }

    public bool ShouldPublishStatus(DateTimeOffset now)
    {
        if (statusPublishedAtUtc != default && now - statusPublishedAtUtc < TimeSpan.FromSeconds(1))
            return false;

        statusPublishedAtUtc = now;
        return true;
    }

    public void MarkStatusPublished(DateTimeOffset now) => statusPublishedAtUtc = now;

    private static TaskCompletionSource CreateCompletionSource() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
