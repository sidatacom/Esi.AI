using System.Text.Json;
using System.Text.Json.Serialization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Studio.Contracts;
using Esi.AI.Studio.Data;
using Esi.AI.Core.Chat;
using Esi.AI.Core.ModelLoading;
using Esi.AI.Models;
using Esi.AI.PyTorch;
using Esi.AI.Module.Copilot;
using Microsoft.EntityFrameworkCore;

namespace Esi.AI.Studio.Services;

public sealed class DataService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    ILocalModelCatalog localModelCatalog,
    IModelDirectoryCatalog modelDirectoryCatalog,
    IHuggingFaceCatalog huggingFaceCatalog,
    IModelDownloadManager downloadManager,
    OpenVinoDiagnosticsService openVinoDiagnostics,
    OpenVinoDriverInstaller openVinoInstaller,
    ModelRuntime modelRuntime,
    BackendPrerequisiteProvisioner? backendPrerequisites = null,
    IBackendRequirementState? requirementMonitor = null,
    IInferenceService? inferenceService = null,
    ApplicationSettingsService? applicationSettingsService = null,
    ProviderTraceStore? providerTraceStore = null,
    BackendSandboxBroker? backendSandbox = null,
    IOptimajetFlowRuntime? optimajetFlowRuntime = null,
    VulkanLogStore? vulkanLogStore = null,
    IVulkanLogStatusPublisher? vulkanLogStatusPublisher = null,
    IPyTorchTrainingService? pyTorchTrainingService = null,
    IBenchmarkRunPublisher? benchmarkRunPublisher = null,
    InferenceLogService? inferenceLogService = null,
    ModelConfigurationLoadCoordinator? configurationLoadCoordinator = null,
    ICopilotSessionService? copilotSessionService = null,
    IInferenceFailureCoordinator? inferenceFailureCoordinator = null) : IDataService
{
    private static readonly SemaphoreSlim localModelMetadataSync = new(1, 1);
    private static readonly JsonSerializerOptions ConfigurationJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly IInferenceService effectiveInferenceService = inferenceService ?? new InferenceService(modelRuntime, new InferenceScheduler());
    private readonly ApplicationSettingsService effectiveApplicationSettings = applicationSettingsService ?? new(dbContextFactory);
    private readonly BackendSandboxBroker? effectiveBackendSandbox = backendSandbox;
    private readonly IOptimajetFlowRuntime? effectiveOptimajetFlowRuntime = optimajetFlowRuntime;
    private readonly VulkanLogStore effectiveVulkanLogStore = vulkanLogStore ?? new();
    private readonly IVulkanLogStatusPublisher? effectiveVulkanLogStatusPublisher = vulkanLogStatusPublisher;
    private readonly ModelConfigurationLoadCoordinator effectiveConfigurationLoadCoordinator =
        configurationLoadCoordinator ?? new();
    private readonly ICopilotSessionService? effectiveCopilotSessionService = copilotSessionService;
    private readonly IInferenceFailureCoordinator effectiveInferenceFailureCoordinator =
        inferenceFailureCoordinator ?? NoOpInferenceFailureCoordinator.Instance;
    private readonly object openVinoLoadSync = new();
    private CancellationTokenSource? openVinoLoadCancellation;

    #region CopilotSessions

    public Task<CopilotSessionStatus> CopilotSession_CreateAsync(
        CopilotSessionCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        return effectiveCopilotSessionService?.CopilotSession_CreateAsync(request, cancellationToken)
            ?? throw new InvalidOperationException("The Copilot SDK session service is not configured.");
    }

    public Task<IReadOnlyList<CopilotSessionStatus>> CopilotSession_ReadAsync(
        CancellationToken cancellationToken = default)
    {
        return effectiveCopilotSessionService?.CopilotSession_ReadAsync(cancellationToken)
            ?? throw new InvalidOperationException("The Copilot SDK session service is not configured.");
    }

    public Task<CopilotSessionStatus?> CopilotSession_ReadAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return effectiveCopilotSessionService?.CopilotSession_ReadAsync(id, cancellationToken)
            ?? throw new InvalidOperationException("The Copilot SDK session service is not configured.");
    }

    public Task<CopilotSessionStatus?> CopilotSession_UpdateAsync(
        Guid id,
        CopilotSessionUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        return effectiveCopilotSessionService?.CopilotSession_UpdateAsync(id, request, cancellationToken)
            ?? throw new InvalidOperationException("The Copilot SDK session service is not configured.");
    }

    public Task CopilotSession_DeleteAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return effectiveCopilotSessionService?.CopilotSession_DeleteAsync(id, cancellationToken)
            ?? throw new InvalidOperationException("The Copilot SDK session service is not configured.");
    }

    public Task<CopilotAuthStatus> CopilotAuth_ReadAsync(CancellationToken cancellationToken = default)
    {
        return effectiveCopilotSessionService?.CopilotAuth_ReadAsync(cancellationToken)
            ?? throw new InvalidOperationException("The Copilot SDK session service is not configured.");
    }

    public Task<CopilotAuthLoginBeginResult> CopilotAuth_LoginBeginAsync(CopilotAuthLoginBeginRequest request, CancellationToken cancellationToken = default)
    {
        return effectiveCopilotSessionService?.CopilotAuth_LoginBeginAsync(request, cancellationToken)
            ?? throw new InvalidOperationException("The Copilot SDK session service is not configured.");
    }

    public Task<CopilotAuthLoginBeginResult> CopilotAuth_LoginAdvanceAsync(CopilotAuthLoginAdvanceRequest request, CancellationToken cancellationToken = default)
    {
        return effectiveCopilotSessionService?.CopilotAuth_LoginAdvanceAsync(request, cancellationToken)
            ?? throw new InvalidOperationException("The Copilot SDK session service is not configured.");
    }

    public Task<IReadOnlyList<CopilotModelOption>> CopilotModel_ReadAsync(CancellationToken cancellationToken = default)
    {
        return effectiveCopilotSessionService?.CopilotModel_ReadAsync(cancellationToken)
            ?? throw new InvalidOperationException("The Copilot SDK session service is not configured.");
    }

    #endregion

    #region BackendRequirements

    public Task<BackendRequirementState> BackendRequirement_ReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(requirementMonitor?.Current ?? new BackendRequirementState([], DateTimeOffset.MinValue));

    public Task BackendRequirement_InitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (requirementMonitor is not null && !requirementMonitor.Current.IsRefreshing)
            requirementMonitor.RequestRefresh();

        return Task.CompletedTask;
    }

    public Task<BackendRequirementState> BackendRequirement_UpdateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (requirementMonitor is null)
            return Task.FromResult(new BackendRequirementState([], DateTimeOffset.MinValue));

        requirementMonitor.RequestRefresh();
        return Task.FromResult(requirementMonitor.Current);
    }

    public Task<IReadOnlyList<ProviderTraceEntry>> ProviderTrace_ReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(providerTraceStore?.Read() ?? (IReadOnlyList<ProviderTraceEntry>)[]);

    public Task<InferenceLog> InferenceLog_CreateAsync(InferenceLog log, CancellationToken cancellationToken = default) =>
        GetInferenceLogService().InferenceLog_CreateAsync(log, cancellationToken);

    public Task<IReadOnlyList<InferenceLog>> InferenceLog_ReadAsync(CancellationToken cancellationToken = default) =>
        GetInferenceLogService().InferenceLog_ReadAsync(cancellationToken);

    public Task<InferenceLog> InferenceLog_UpdateAsync(InferenceLog log, CancellationToken cancellationToken = default) =>
        GetInferenceLogService().InferenceLog_UpdateAsync(log, cancellationToken);

    public Task InferenceLog_DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        GetInferenceLogService().InferenceLog_DeleteAsync(id, cancellationToken);

    public Task<int> InferenceLog_ClearCompletedAsync(CancellationToken cancellationToken = default) =>
        GetInferenceLogService().InferenceLog_ClearCompletedAsync(cancellationToken);

    #endregion

    #region LocalModels

    public async Task<IReadOnlyList<LocalModel>> LocalModel_ReadAsync(CancellationToken cancellationToken = default)
    {
        await localModelMetadataSync.WaitAsync(cancellationToken);
        try
        {
            return await LocalModel_ReadCoreAsync(cancellationToken);
        }
        finally
        {
            localModelMetadataSync.Release();
        }
    }

    private async Task<IReadOnlyList<LocalModel>> LocalModel_ReadCoreAsync(CancellationToken cancellationToken)
    {
        var scannedModels = await localModelCatalog.ScanLocalModelsAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var metadata = await db.ModelMetadata
            .ToDictionaryAsync(item => item.ModelPath, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var downloadedModelIds = await GetCompletedDownloadModelIdsAsync(db, cancellationToken);
        var result = new List<LocalModel>(scannedModels.Count);
        var now = DateTime.UtcNow;

        foreach (var model in scannedModels)
        {
            if (!metadata.TryGetValue(model.Path, out var entity))
            {
                entity = new ModelMetadataEntity
                {
                    Id = Guid.NewGuid(),
                    ModelPath = model.Path,
                    CompatibleBackendsJson = JsonSerializer.Serialize(ModelBackendCompatibility.ForFormat(model.Format)),
                    CapabilitiesJson = JsonSerializer.Serialize(new ModelCapabilities()),
                    UpdatedAtUtc = now
                };
                db.ModelMetadata.Add(entity);
                metadata[model.Path] = entity;
            }

            if (entity.IsDeleted)
                continue;

            if (string.IsNullOrWhiteSpace(entity.HuggingFaceModelId) && downloadedModelIds.TryGetValue(model.Path, out var huggingFaceModelId))
            {
                entity.HuggingFaceModelId = huggingFaceModelId;
                entity.UpdatedAtUtc = now;
            }

            if (!entity.IsManuallyConfigured && entity.HuggingFaceSynchronizedAtUtc is null && !string.IsNullOrWhiteSpace(entity.HuggingFaceModelId))
            {
                var huggingFaceMetadata = await huggingFaceCatalog.GetHuggingFaceModelMetadataAsync(entity.HuggingFaceModelId, cancellationToken);
                entity.CompatibleBackendsJson = JsonSerializer.Serialize(ModelBackendCompatibility.FromHuggingFace(huggingFaceMetadata.LibraryName, huggingFaceMetadata.Tags));
                entity.CapabilitiesJson = JsonSerializer.Serialize(ModelBackendCompatibility.CapabilitiesFromHuggingFace(huggingFaceMetadata.PipelineTag, huggingFaceMetadata.Tags));
                entity.HuggingFaceRevision = huggingFaceMetadata.Revision;
                entity.HuggingFaceSynchronizedAtUtc = now;
                entity.UpdatedAtUtc = now;
            }

            ConfigurationBackend[] compatibleBackends;
            if (model.Format == ReferenceModelFormat.Strata)
            {
                compatibleBackends = [ConfigurationBackend.Strata];
                entity.CompatibleBackendsJson = JsonSerializer.Serialize(compatibleBackends);
                entity.UpdatedAtUtc = now;
            }
            else
            {
                compatibleBackends = JsonSerializer.Deserialize<ConfigurationBackend[]>(entity.CompatibleBackendsJson) ?? [];
            }
            var capabilities = JsonSerializer.Deserialize<ModelCapabilities>(entity.CapabilitiesJson) ?? new ModelCapabilities();
            var displayName = string.IsNullOrWhiteSpace(entity.HuggingFaceModelId)
                ? model.Name
                : entity.HuggingFaceModelId;
            result.Add(new LocalModel(
                displayName,
                model.Path,
                model.SizeInBytes,
                model.LastWriteTimeUtc,
                model.Format,
                compatibleBackends,
                entity.HuggingFaceModelId,
                capabilities,
                model.Files));
        }

        if (db.ChangeTracker.HasChanges())
            await db.SaveChangesAsync(cancellationToken);

        return result;
    }

    private static async Task<IReadOnlyDictionary<string, string>> GetCompletedDownloadModelIdsAsync(
        ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        var downloads = await db.ModelDownloads.AsNoTracking()
            .Where(download => download.Completed && download.Error == null)
            .ToArrayAsync(cancellationToken);
        var modelIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var download in downloads)
        {
            if (download.Library.Equals("openvino", StringComparison.OrdinalIgnoreCase) ||
                download.Library.Equals("transformers", StringComparison.OrdinalIgnoreCase))
            {
                modelIds[Path.GetFullPath(download.DestinationPath)] = download.ModelId;
                continue;
            }

            var fileNames = JsonSerializer.Deserialize<string[]>(download.FileNamesJson) ?? [];
            foreach (var fileName in fileNames)
            {
                var modelPath = Path.GetFullPath(Path.Combine(download.DestinationPath, fileName.Replace('/', Path.DirectorySeparatorChar)));
                modelIds[modelPath] = download.ModelId;
            }
        }

        return modelIds;
    }

    public IReadOnlyList<string> GetModelDirectories() => modelDirectoryCatalog.GetModelDirectories();

    public Task<IReadOnlyList<string>> ModelDirectory_ReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(GetModelDirectories());

    public async Task<IReadOnlyList<HuggingFaceModel>> SearchModelsAsync(HuggingFaceSearchRequest request, CancellationToken cancellationToken = default) =>
        (await huggingFaceCatalog.SearchHuggingFaceAsync(request, cancellationToken))
        .Select(model => new HuggingFaceModel(
            model.Id,
            model.Author,
            model.Downloads,
            model.Likes,
            model.LastModified,
            model.LibraryName,
            model.PipelineTag,
            model.Tags,
            ModelBackendCompatibility.FromHuggingFace(model.LibraryName, model.Tags))).ToArray();

    public async Task<IReadOnlyList<LocalModel>> LocalModel_UpdateAsync(ModelCompatibilityUpdate update, CancellationToken cancellationToken = default)
    {
        var modelPath = Path.GetFullPath(update.ModelPath.Trim());
        await localModelMetadataSync.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await db.ModelMetadata.SingleOrDefaultAsync(item => item.ModelPath == modelPath, cancellationToken);
            entity ??= new ModelMetadataEntity { Id = Guid.NewGuid(), ModelPath = modelPath };
            var existingBackends = JsonSerializer.Deserialize<ConfigurationBackend[]>(entity.CompatibleBackendsJson) ?? [];
            var compatibleBackends = update.CompatibleBackends is null
                ? existingBackends
                : NormalizeBackends(update.CompatibleBackends);
            entity.CompatibleBackendsJson = JsonSerializer.Serialize(compatibleBackends);
            entity.CapabilitiesJson = JsonSerializer.Serialize(update.Capabilities ?? new ModelCapabilities());
            entity.HuggingFaceModelId = string.IsNullOrWhiteSpace(update.HuggingFaceModelId) ? null : update.HuggingFaceModelId.Trim();
            entity.IsManuallyConfigured = true;
            entity.UpdatedAtUtc = DateTime.UtcNow;
            if (db.Entry(entity).State == EntityState.Detached)
                db.ModelMetadata.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            localModelMetadataSync.Release();
        }

        return await LocalModel_ReadAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<LocalModel>> LocalModel_UpdateAsync(
        string modelPath,
        string huggingFaceModelId,
        CancellationToken cancellationToken = default)
    {
        var normalizedPath = Path.GetFullPath(modelPath.Trim());
        var normalizedModelId = huggingFaceModelId.Trim();
        var metadata = await huggingFaceCatalog.GetHuggingFaceModelMetadataAsync(normalizedModelId, cancellationToken);
        var compatibleBackends = ModelBackendCompatibility.FromHuggingFace(metadata.LibraryName, metadata.Tags);

        await localModelMetadataSync.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await db.ModelMetadata.SingleOrDefaultAsync(item => item.ModelPath == normalizedPath, cancellationToken);
            entity ??= new ModelMetadataEntity { Id = Guid.NewGuid(), ModelPath = normalizedPath };
            entity.CompatibleBackendsJson = JsonSerializer.Serialize(compatibleBackends);
            entity.CapabilitiesJson = JsonSerializer.Serialize(ModelBackendCompatibility.CapabilitiesFromHuggingFace(metadata.PipelineTag, metadata.Tags));
            entity.HuggingFaceModelId = normalizedModelId;
            entity.HuggingFaceRevision = metadata.Revision;
            entity.HuggingFaceSynchronizedAtUtc = DateTime.UtcNow;
            entity.IsManuallyConfigured = false;
            entity.UpdatedAtUtc = DateTime.UtcNow;
            if (db.Entry(entity).State == EntityState.Detached)
                db.ModelMetadata.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            localModelMetadataSync.Release();
        }

        return await LocalModel_ReadAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<LocalModel>> LocalModel_DeleteAsync(
        ModelDeletionRequest request,
        CancellationToken cancellationToken = default)
    {
        var modelPath = Path.GetFullPath(request.ModelPath.Trim());
        if (!IsWithinModelDirectory(modelPath))
            throw new InvalidOperationException("The model path is outside the configured model directories.");

        await localModelMetadataSync.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var metadata = await db.ModelMetadata.SingleOrDefaultAsync(item => item.ModelPath == modelPath, cancellationToken);
            if (request.DeleteFiles)
                DeleteModelFiles(modelPath);

            if (metadata is not null)
            {
                if (request.DeleteFiles)
                    db.ModelMetadata.Remove(metadata);
                else
                {
                    metadata.IsDeleted = true;
                    metadata.UpdatedAtUtc = DateTime.UtcNow;
                }
            }
            else if (!request.DeleteFiles)
            {
                db.ModelMetadata.Add(new ModelMetadataEntity
                {
                    Id = Guid.NewGuid(),
                    ModelPath = modelPath,
                    IsDeleted = true,
                    UpdatedAtUtc = DateTime.UtcNow
                });
            }

            var models = await db.Models.Where(model => model.Path == modelPath).ToArrayAsync(cancellationToken);
            db.Models.RemoveRange(models);
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            localModelMetadataSync.Release();
        }

        return await LocalModel_ReadAsync(cancellationToken);
    }

    public async Task<ModelCleanupPreview> LocalModel_CleanPreviewAsync(
        ModelCleanupRequest request,
        CancellationToken cancellationToken = default)
    {
        var (directoryPath, candidates) = await GetModelCleanupCandidatesAsync(request.DirectoryPath, cancellationToken);
        return new ModelCleanupPreview(directoryPath, candidates, candidates.Sum(model => model.SizeInBytes));
    }

    public async Task<ModelCleanupResult> LocalModel_CleanAsync(
        ModelCleanupRequest request,
        CancellationToken cancellationToken = default)
    {
        var deletedCount = 0;
        long reclaimedBytes = 0;
        await localModelMetadataSync.WaitAsync(cancellationToken);
        try
        {
            var (directoryPath, candidates) = await GetModelCleanupCandidatesAsync(request.DirectoryPath, cancellationToken);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var referencedPaths = await GetReferencedModelPathsAsync(db, cancellationToken);
            var protectedRuntimePaths = GetProtectedRuntimeModelPaths();
            var activeDownloadPaths = await GetActiveModelDownloadPathsAsync(db, cancellationToken);

            foreach (var candidate in candidates)
            {
                if (!IsPathWithinDirectory(candidate.Path, directoryPath) ||
                    !IsWithinModelDirectory(candidate.Path) ||
                    IsPathReferenced(candidate.Path, referencedPaths) ||
                    IsPathReferenced(candidate.Path, protectedRuntimePaths) ||
                    IsPathReferenced(candidate.Path, activeDownloadPaths))
                    continue;

                if (!File.Exists(candidate.Path) && !Directory.Exists(candidate.Path))
                    continue;

                DeleteModelFiles(candidate.Path);
                var metadata = await db.ModelMetadata.SingleOrDefaultAsync(item => item.ModelPath == candidate.Path, cancellationToken);
                if (metadata is not null)
                    db.ModelMetadata.Remove(metadata);

                var modelEntries = await db.Models.Where(model => model.Path == candidate.Path).ToArrayAsync(cancellationToken);
                db.Models.RemoveRange(modelEntries);
                await db.SaveChangesAsync(cancellationToken);
                deletedCount++;
                reclaimedBytes += candidate.SizeInBytes;
            }
        }
        finally
        {
            localModelMetadataSync.Release();
        }

        return new ModelCleanupResult(deletedCount, reclaimedBytes);
    }

    private async Task<(string DirectoryPath, IReadOnlyList<LocalModel> Candidates)> GetModelCleanupCandidatesAsync(
        string requestedDirectoryPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestedDirectoryPath))
            throw new ArgumentException("A configured model directory is required.", nameof(requestedDirectoryPath));

        var directoryPath = ResolveConfiguredModelDirectory(requestedDirectoryPath);
        var scannedModels = await localModelCatalog.ScanLocalModelsAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var referencedPaths = await GetReferencedModelPathsAsync(db, cancellationToken);
        var protectedRuntimePaths = GetProtectedRuntimeModelPaths();
        var activeDownloadPaths = await GetActiveModelDownloadPathsAsync(db, cancellationToken);

        var candidates = scannedModels
            .Where(model => IsPathWithinDirectory(model.Path, directoryPath))
            .Where(model => !IsPathReferenced(model.Path, referencedPaths))
            .Where(model => !IsPathReferenced(model.Path, protectedRuntimePaths))
            .Where(model => !IsPathReferenced(model.Path, activeDownloadPaths))
            .Select(model => new LocalModel(
                model.Name,
                model.Path,
                model.SizeInBytes,
                model.LastWriteTimeUtc,
                model.Format,
                Files: model.Files))
            .ToArray();

        return (directoryPath, candidates);
    }

    private string ResolveConfiguredModelDirectory(string requestedDirectoryPath)
    {
        var requestedPath = Path.GetFullPath(requestedDirectoryPath.Trim());
        return modelDirectoryCatalog.GetModelDirectories()
            .Select(directory => Path.GetFullPath(directory))
            .FirstOrDefault(directory => string.Equals(directory, requestedPath, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("The model directory is not configured in the model library.");
    }

    private static async Task<string[]> GetReferencedModelPathsAsync(
        ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        var configurationPaths = await db.ModelConfigurations.AsNoTracking()
            .Select(configuration => configuration.ModelPath)
            .ToArrayAsync(cancellationToken);
        var settingsPaths = await db.ModelSettings.AsNoTracking()
            .Select(settings => settings.ModelPath)
            .ToArrayAsync(cancellationToken);
        var chatPaths = await db.ChatMessages.AsNoTracking()
            .Where(message => message.ModelPath != null)
            .Select(message => message.ModelPath!)
            .ToArrayAsync(cancellationToken);
        var assignedModelPaths = await db.Models.AsNoTracking()
            .Where(model => model.ConfigurationId != null)
            .Select(model => model.Path)
            .ToArrayAsync(cancellationToken);
        var manuallyConfiguredPaths = await db.ModelMetadata.AsNoTracking()
            .Where(metadata => metadata.IsManuallyConfigured && !metadata.IsDeleted)
            .Select(metadata => metadata.ModelPath)
            .ToArrayAsync(cancellationToken);

        return configurationPaths
            .Concat(settingsPaths)
            .Concat(chatPaths)
            .Concat(assignedModelPaths)
            .Concat(manuallyConfiguredPaths)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
    }

    private async Task<string[]> GetActiveModelDownloadPathsAsync(
        ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        var persistedPaths = await db.ModelDownloads.AsNoTracking()
            .Where(download => !download.Completed && download.Error == null)
            .Select(download => download.DestinationPath)
            .ToArrayAsync(cancellationToken);
        var activePaths = downloadManager.GetDownloads()
            .Where(download => !download.Completed && download.Error is null)
            .Select(download => download.DestinationPath);

        return persistedPaths.Concat(activePaths).ToArray();
    }

    private IReadOnlyList<string> GetProtectedRuntimeModelPaths()
    {
        var status = modelRuntime.LoadedModel_Read();
        var paths = status.LoadedModels
            .Where(model => model.IsLoading || model.IsModelLoaded)
            .Select(model => model.ModelPath)
            .ToList();
        if (status.IsModelLoaded && !string.IsNullOrWhiteSpace(status.ModelPath))
            paths.Add(status.ModelPath);

        return paths;
    }

    private static bool IsPathReferenced(string modelPath, IEnumerable<string> referencePaths) =>
        referencePaths.Any(referencePath => PathsOverlap(modelPath, referencePath));

    private static bool PathsOverlap(string firstPath, string secondPath)
    {
        if (string.IsNullOrWhiteSpace(firstPath) || string.IsNullOrWhiteSpace(secondPath))
            return false;

        var first = Path.TrimEndingDirectorySeparator(Path.GetFullPath(firstPath));
        var second = Path.TrimEndingDirectorySeparator(Path.GetFullPath(secondPath));
        return string.Equals(first, second, StringComparison.OrdinalIgnoreCase) ||
            IsPathWithinDirectory(first, second) ||
            IsPathWithinDirectory(second, first);
    }

    private static bool IsPathWithinDirectory(string path, string directory)
    {
        var relativePath = Path.GetRelativePath(directory, path);
        return relativePath == "." ||
            (relativePath != ".." &&
                !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !Path.IsPathRooted(relativePath));
    }

    private bool IsWithinModelDirectory(string modelPath) => modelDirectoryCatalog.GetModelDirectories()
        .Select(Path.GetFullPath)
        .Any(directory =>
        {
            var relativePath = Path.GetRelativePath(directory, modelPath);
            return relativePath is not "." and not ".." &&
                !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !Path.IsPathRooted(relativePath);
        });

    private static void DeleteModelFiles(string modelPath)
    {
        if (File.Exists(modelPath))
            File.Delete(modelPath);
        else if (Directory.Exists(modelPath))
            Directory.Delete(modelPath, recursive: true);
    }

    #endregion

    #region ModelDownloads

    public Task<Guid> ModelDownload_CreateAsync(ModelDownloadRequest request, CancellationToken cancellationToken = default) =>
        downloadManager.StartDownloadAsync(request.ModelId, request.FileName, request.Library, cancellationToken);

    public Task<IReadOnlyList<ModelDownloadOption>> ModelDownload_ReadOptionsAsync(string modelId, string library = "gguf", CancellationToken cancellationToken = default) =>
        downloadManager.GetDownloadOptionsAsync(modelId, library, cancellationToken);

    public Task ModelDownload_UpdateAsync(Guid id, bool paused, CancellationToken cancellationToken = default) =>
        paused ? downloadManager.PauseDownloadAsync(id, cancellationToken) : downloadManager.ResumeDownloadAsync(id, cancellationToken);

    public Task ModelDownload_DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        downloadManager.CancelDownloadAsync(id, cancellationToken);

    public Task ModelDownload_DeleteCompletedAsync(CancellationToken cancellationToken = default) =>
        downloadManager.DeleteCompletedDownloadsAsync(cancellationToken);

    public Task ModelDownload_DeleteFailedAsync(CancellationToken cancellationToken = default) =>
        downloadManager.DeleteFailedDownloadsAsync(cancellationToken);

    public DownloadStatus? ModelDownload_Read(Guid id)
    {
        var status = downloadManager.GetDownload(id);
        return status is null ? null : new DownloadStatus(status.Id, status.ModelId, status.FileName, status.DestinationPath,
            status.BytesDownloaded, status.TotalBytes, status.Completed, status.Error, status.Paused, status.Queued, status.Files);
    }

    /// <summary>Returns the current model download state for SignalR synchronization.</summary>
    public IReadOnlyList<DownloadStatus> ModelDownload_Read() =>
        downloadManager.GetDownloads().Select(status => new DownloadStatus(
            status.Id,
            status.ModelId,
            status.FileName,
            status.DestinationPath,
            status.BytesDownloaded,
            status.TotalBytes,
            status.Completed,
            status.Error,
            status.Paused,
            status.Queued,
            status.Files)).ToArray();

    public Task<DownloadStatus?> ModelDownload_ReadAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(ModelDownload_Read(id));

    public Task<IReadOnlyList<DownloadStatus>> ModelDownload_ReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(ModelDownload_Read());

    #endregion

    #region ModelSelection

    public async Task<ModelStatus> SelectModelAsync(SelectModelRequest request, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(request.Path) || !request.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A fully qualified GGUF path is required.");
        var settings = (await ModelSettings_ReadAsync(cancellationToken))
            .FirstOrDefault(item => item.Backend == ConfigurationBackend.Llama);
        var variantId = settings?.BackendVariantId ?? "llama.vulkan";
        var requestSettings = settings is null
            ? new LoadModelRequest(request.Path, "Vulkan", 0, (uint)LlamaContextSize.Context128K,
                new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase), null)
            : BackendConfigurationJson.Deserialize<LoadModelRequest>(
                settings.ConfigurationJson,
                variantId,
                ConfigurationJsonOptions);
        await ModelSettings_UpdateAsync(new ModelSettings(
            request.Path,
            ConfigurationBackend.Llama,
            BackendConfigurationJson.Serialize(variantId, requestSettings with { ModelPath = request.Path }, ConfigurationJsonOptions),
            settings?.ConfigurationId,
            variantId), cancellationToken);
        return new ModelStatus(request.Path, requestSettings.Backend, requestSettings.GpuLayerCount, requestSettings.ContextSize, 0, false);
    }

    #endregion

    #region ModelSettings

    #region FlowDefinitions

    public async Task<IReadOnlyList<FlowDefinition>> FlowDefinition_ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var definitions = await db.FlowDefinitions.AsNoTracking()
            .OrderBy(definition => definition.Name)
            .ToArrayAsync(cancellationToken);
        return definitions.Select(ToFlowDefinition).ToArray();
    }

    public Task<FlowDefinition> FlowDefinition_CreateAsync(FlowDefinition definition, CancellationToken cancellationToken = default) =>
        FlowDefinition_SaveAsync(definition with { Id = Guid.Empty }, cancellationToken);

    public Task<FlowDefinition> FlowDefinition_UpdateAsync(FlowDefinition definition, CancellationToken cancellationToken = default) =>
        FlowDefinition_SaveAsync(definition, cancellationToken);

    public async Task FlowDefinition_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var definition = await db.FlowDefinitions.SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("The flow definition was not found.");
        db.FlowDefinitions.Remove(definition);
        await db.SaveChangesAsync(cancellationToken);
    }

    #region BenchmarkRuns

    public async Task<BenchmarkRun> BenchmarkRun_CreateAsync(BenchmarkRun run, CancellationToken cancellationToken = default)
    {
        ValidateBenchmarkRun(run);
        if (run.Measurements.Count != 0)
            throw new ArgumentException("A new benchmark history entry cannot contain measurements.", nameof(run));

        var now = DateTime.UtcNow;
        var entity = new BenchmarkRunEntity
        {
            Id = Guid.NewGuid(),
            ProfileId = run.ProfileId,
            Backend = run.ProfileSnapshot.Backend,
            BackendVariantId = run.ProfileSnapshot.BackendVariantId,
            ModelPath = run.ProfileSnapshot.ModelPath,
            ProfileSnapshotJson = JsonSerializer.Serialize(run.ProfileSnapshot, ConfigurationJsonOptions),
            SettingsJson = JsonSerializer.Serialize(run.Settings, ConfigurationJsonOptions),
            MeasurementsJson = "[]",
            State = BenchmarkRunState.Running,
            CreatedAtUtc = now
        };

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.BenchmarkRuns.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        var created = ToBenchmarkRun(entity);
        await GetBenchmarkRunPublisher().PublishCreateAsync(created, cancellationToken);
        return created;
    }

    public async Task<IReadOnlyList<BenchmarkRun>> BenchmarkRun_ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entities = await db.BenchmarkRuns.AsNoTracking()
            .OrderByDescending(run => run.CreatedAtUtc)
            .ToArrayAsync(cancellationToken);
        return entities.Select(ToBenchmarkRun).ToArray();
    }

    public async Task<BenchmarkRun> BenchmarkRun_UpdateAsync(BenchmarkRun run, CancellationToken cancellationToken = default)
    {
        ValidateBenchmarkRun(run);
        if (run.Id == Guid.Empty)
            throw new ArgumentException("A persisted benchmark history identifier is required.", nameof(run));

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.BenchmarkRuns.SingleOrDefaultAsync(item => item.Id == run.Id, cancellationToken)
            ?? throw new KeyNotFoundException("The benchmark history entry was not found.");
        var previous = ToBenchmarkRun(entity);
        if (previous.State != BenchmarkRunState.Running)
            throw new InvalidOperationException("Only a running benchmark history entry can be updated.");
        if (previous.ProfileId != run.ProfileId ||
            previous.ProfileSnapshot != run.ProfileSnapshot ||
            previous.Settings != run.Settings)
            throw new InvalidOperationException("The profile snapshot and benchmark settings cannot be changed after a run starts.");
        if (run.Measurements.Count < previous.Measurements.Count ||
            !previous.Measurements.SequenceEqual(run.Measurements.Take(previous.Measurements.Count)))
            throw new InvalidOperationException("Benchmark measurements are append-only.");
        if (run.Measurements.Count > run.Settings.WarmupCount + run.Settings.MeasuredRunCount)
            throw new ArgumentException("The benchmark contains more samples than configured.", nameof(run));
        if (!Enum.IsDefined(run.State))
            throw new ArgumentOutOfRangeException(nameof(run), "The benchmark state is invalid.");
        if (run.State == BenchmarkRunState.Completed &&
            run.Measurements.Count != run.Settings.WarmupCount + run.Settings.MeasuredRunCount)
            throw new InvalidOperationException("A benchmark can only be completed after all configured samples have been saved.");

        entity.MeasurementsJson = JsonSerializer.Serialize(run.Measurements, ConfigurationJsonOptions);
        entity.State = run.State;
        entity.CompletedAtUtc = run.State == BenchmarkRunState.Running ? null : DateTime.UtcNow;
        entity.ErrorMessage = string.IsNullOrWhiteSpace(run.ErrorMessage) ? null : run.ErrorMessage;
        await db.SaveChangesAsync(cancellationToken);

        var updated = ToBenchmarkRun(entity);
        await GetBenchmarkRunPublisher().PublishUpdateAsync(updated, cancellationToken);
        return updated;
    }

    public async Task BenchmarkRun_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.BenchmarkRuns.SingleOrDefaultAsync(run => run.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("The benchmark history entry was not found.");
        if (entity.State == BenchmarkRunState.Running)
            throw new InvalidOperationException("A running benchmark history entry cannot be deleted.");
        var deleted = ToBenchmarkRun(entity);
        db.BenchmarkRuns.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
        await GetBenchmarkRunPublisher().PublishDeleteAsync(deleted, cancellationToken);
    }

    private static void ValidateBenchmarkRun(BenchmarkRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(run.ProfileSnapshot);
        ArgumentNullException.ThrowIfNull(run.Settings);
        ArgumentNullException.ThrowIfNull(run.Measurements);
        if (run.ProfileId == Guid.Empty || run.ProfileSnapshot.Id != run.ProfileId)
            throw new ArgumentException("The benchmark profile snapshot must match the original profile identifier.", nameof(run));
        if (string.IsNullOrWhiteSpace(run.ProfileSnapshot.Name) ||
            string.IsNullOrWhiteSpace(run.ProfileSnapshot.ModelPath) ||
            string.IsNullOrWhiteSpace(run.ProfileSnapshot.BackendVariantId))
            throw new ArgumentException("The benchmark profile snapshot must include its name, model path, and backend variant.", nameof(run));
        if (!Enum.IsDefined(run.ProfileSnapshot.Backend))
            throw new ArgumentException("The benchmark profile backend is invalid.", nameof(run));
        if (run.Settings.Kind is not ("short" or "long") ||
            run.Settings.RepeatCount is < 1 or > 262144 ||
            run.Settings.WarmupCount is < 0 or > 20 ||
            run.Settings.MeasuredRunCount is < 1 or > 20 ||
            run.Settings.MaxTokens < 1 ||
            string.IsNullOrWhiteSpace(run.Settings.PromptVersion) ||
            !double.IsFinite(run.Settings.Temperature) ||
            !double.IsFinite(run.Settings.TopP) ||
            !double.IsFinite(run.Settings.MinP) ||
            !double.IsFinite(run.Settings.RepetitionPenalty) ||
            !double.IsFinite(run.Settings.FrequencyPenalty) ||
            !double.IsFinite(run.Settings.PresencePenalty))
            throw new ArgumentException("The benchmark request settings are invalid.", nameof(run));
        if (run.Settings.Kind == "long" &&
            (run.Settings.WarmupCount != 0 || run.Settings.MeasuredRunCount != 1))
            throw new ArgumentException("A long-context probe must contain one sample and no warm-ups.", nameof(run));
        if (run.Measurements.Any(measurement =>
            string.IsNullOrWhiteSpace(measurement.RunId) ||
            measurement.HttpStatus is < 200 or >= 300 ||
            measurement.CompletionTokens < 0))
            throw new ArgumentException("One or more benchmark measurements are invalid.", nameof(run));
    }

    private static BenchmarkRun ToBenchmarkRun(BenchmarkRunEntity entity)
    {
        var profileSnapshot = JsonSerializer.Deserialize<ModelConfiguration>(entity.ProfileSnapshotJson, ConfigurationJsonOptions)
            ?? throw new InvalidDataException($"Benchmark history entry '{entity.Id}' has an invalid profile snapshot.");
        var settings = JsonSerializer.Deserialize<BenchmarkRunSettings>(entity.SettingsJson, ConfigurationJsonOptions)
            ?? throw new InvalidDataException($"Benchmark history entry '{entity.Id}' has invalid request settings.");
        var measurements = JsonSerializer.Deserialize<List<BenchmarkMeasurement>>(entity.MeasurementsJson, ConfigurationJsonOptions)
            ?? throw new InvalidDataException($"Benchmark history entry '{entity.Id}' has invalid measurement data.");
        return new BenchmarkRun(
            entity.Id,
            entity.ProfileId,
            profileSnapshot,
            settings,
            measurements,
            entity.State,
            entity.CreatedAtUtc,
            entity.CompletedAtUtc,
            entity.ErrorMessage);
    }

    private IBenchmarkRunPublisher GetBenchmarkRunPublisher() =>
        benchmarkRunPublisher ?? throw new InvalidOperationException("Benchmark run SignalR publishing is not configured.");

    #endregion

    private InferenceLogService GetInferenceLogService() =>
        inferenceLogService ?? throw new InvalidOperationException("Inference log persistence and SignalR publishing are not configured.");

    public async Task FlowDefinition_SeedDefaultsAsync(CancellationToken cancellationToken = default)
    {
        var definitions = await FlowDefinition_ReadAsync(cancellationToken).ConfigureAwait(false);
        var defaults = new (string Name, string Trigger, string Target)[]
        {
            ("Chat request router", "Receive chat request", "Loaded local model"),
            ("Vision request router", "Receive vision request", "Vision backend"),
            ("Tool calling router", "Receive tool request", "Loaded local model")
        };
        var now = DateTime.UtcNow;

        foreach (var (name, trigger, target) in defaults)
        {
            var existing = definitions.FirstOrDefault(definition =>
                string.Equals(definition.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (!existing.IsPublished)
                    await FlowDefinition_UpdateAsync(existing with
                    {
                        IsPublished = true,
                        Version = existing.Version + 1
                    }, cancellationToken).ConfigureAwait(false);

                continue;
            }

            var json = JsonSerializer.Serialize(new
            {
                nodes = new[]
                {
                    new { name = trigger, detail = name, kind = "trigger" },
                    new { name = $"Route to {target}", detail = target, kind = "backend" }
                }
            });
            await FlowDefinition_CreateAsync(
                new FlowDefinition(Guid.Empty, name, 1, true, json, now, now), cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<FlowRoutingDecision> FlowRouteAsync(OpenAiChatRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return FlowRouteCoreAsync(
            FlowRoutingService.SelectWorkflowName(
                request.Tools is { Count: > 0 },
                FlowRoutingService.ContainsImage(request.Messages),
                request.EsiWorkflow),
            request.Model,
            cancellationToken);
    }

    public Task<FlowRoutingDecision> FlowRouteAsync(ChatExchangeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var hasImages = request.Images is { Count: > 0 } || request.ContentParts?.Any(part => part.ImageIndex is not null) == true;
        return FlowRouteCoreAsync(
            FlowRoutingService.SelectWorkflowName(false, hasImages),
            request.ModelPath,
            cancellationToken);
    }

    private async Task<FlowRoutingDecision> FlowRouteCoreAsync(
        string workflowName,
        string? currentModelIdentifier,
        CancellationToken cancellationToken)
    {
        var definitions = await FlowDefinition_ReadAsync(cancellationToken).ConfigureAwait(false);
        var definition = definitions
            .FirstOrDefault(item => item.IsPublished && string.Equals(item.Name, workflowName, StringComparison.OrdinalIgnoreCase));
        if (definition is null)
        {
            await FlowDefinition_SeedDefaultsAsync(cancellationToken).ConfigureAwait(false);
            definition = (await FlowDefinition_ReadAsync(cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(item => item.IsPublished && string.Equals(item.Name, workflowName, StringComparison.OrdinalIgnoreCase));
        }

        if (definition is null)
            throw new InvalidOperationException($"The published workflow '{workflowName}' is not configured.");

        var routeTarget = FlowRoutingService.ReadRouteTarget(definition);
        var executedTarget = await (effectiveOptimajetFlowRuntime
            ?? throw new InvalidOperationException("The Optimajet workflow runtime is unavailable."))
            .ExecuteRouteAsync(definition, routeTarget, cancellationToken).ConfigureAwait(false);
        var configurations = await ModelConfiguration_ReadAsync(cancellationToken).ConfigureAwait(false);
        var selectedConfiguration = configurations.FirstOrDefault(configuration =>
            string.Equals(configuration.Name, executedTarget, StringComparison.OrdinalIgnoreCase));
        if (selectedConfiguration is null && string.Equals(executedTarget, "Vision backend", StringComparison.OrdinalIgnoreCase))
        {
            var localModels = await LocalModel_ReadAsync(cancellationToken).ConfigureAwait(false);
            var visionPath = localModels.FirstOrDefault(model => model.Capabilities?.ImageInput == true)?.Path;
            selectedConfiguration = configurations.FirstOrDefault(configuration =>
                string.Equals(configuration.ModelPath, visionPath, StringComparison.OrdinalIgnoreCase));
        }

        var preservesIncomingModel = executedTarget.Equals("Loaded local model", StringComparison.OrdinalIgnoreCase) ||
            executedTarget.Equals("Multimodal local model", StringComparison.OrdinalIgnoreCase) ||
            executedTarget.Equals("Local chat backend", StringComparison.OrdinalIgnoreCase);
        if (selectedConfiguration is null && !preservesIncomingModel)
            throw new InvalidOperationException($"The workflow '{workflowName}' references an unavailable backend route '{executedTarget}'.");

        return new FlowRoutingDecision(
            definition.Name,
            definition.Version,
            executedTarget,
            selectedConfiguration?.Name ?? currentModelIdentifier,
            selectedConfiguration);
    }

    private async Task<(ChatExchangeRequest Request, string Backend)> ApplyChatFlowRouteAsync(
        ChatExchangeRequest request,
        CancellationToken cancellationToken)
    {
        var decision = await FlowRouteAsync(request, cancellationToken).ConfigureAwait(false);
        if (decision.SelectedConfiguration is not { } configuration)
        {
            var requestedBackend = request.Backend;
            if (!string.IsNullOrWhiteSpace(request.BackendVariantId))
            {
                var backendVariantId = request.BackendVariantId;
                var backendRoute = modelRuntime.GetBackendRoute(backendVariantId)
                    ?? throw new InvalidOperationException($"No backend route is registered for '{backendVariantId}'.");
                requestedBackend = modelRuntime.GetBackendFamily(backendVariantId) switch
                {
                    ConfigurationBackend.Vllm => "vLLM",
                    ConfigurationBackend.Strata => "Strata",
                    ConfigurationBackend.Iais => "Intel Arc Inference Server",
                    ConfigurationBackend.Bline => "B-Line",
                    ConfigurationBackend.OpenVino => "OpenVINO",
                    ConfigurationBackend.Llama => backendRoute,
                    _ => backendRoute
                };
            }

            var validatedBackend = ValidateChatBackend(requestedBackend);
            return (request with { Backend = validatedBackend }, validatedBackend);
        }

        var isLoaded = modelRuntime.LoadedModel_Read().LoadedModels.Any(model =>
            !model.IsLoading &&
            string.Equals(model.ModelPath, configuration.ModelPath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(model.BackendVariantId, configuration.BackendVariantId, StringComparison.OrdinalIgnoreCase));
        if (!isLoaded)
        {
            if (!configuration.AutoLaunch)
                throw new InvalidOperationException($"The flow-selected configuration '{configuration.Name}' is not loaded and AutoLaunch is disabled.");

            await LoadModelConfigurationAsync(configuration.Id, cancellationToken).ConfigureAwait(false);
        }

        var backend = configuration.Backend switch
        {
            ConfigurationBackend.Llama => configuration.BackendVariantId.ToLowerInvariant() switch
            {
                "llama.vulkan" => "Vulkan",
                "llama.cuda12" => "CUDA",
                "llama.sycl" => "SYCL",
                _ => "CPU"
            },
            ConfigurationBackend.OpenVino => "OpenVINO",
            ConfigurationBackend.Vllm => "vLLM",
            ConfigurationBackend.Strata => "Strata",
            ConfigurationBackend.Iais => "Intel Arc Inference Server",
            ConfigurationBackend.Bline => "B-Line",
            _ => throw new ArgumentOutOfRangeException(nameof(configuration), configuration.Backend, "Unsupported backend family.")
        };
        return (request with
        {
            ModelPath = configuration.ModelPath,
            Backend = backend,
            BackendVariantId = configuration.BackendVariantId
        }, backend);
    }

    private async Task<FlowDefinition> FlowDefinition_SaveAsync(FlowDefinition definition, CancellationToken cancellationToken)
    {
        var name = definition.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A flow name is required.", nameof(definition));
        if (string.IsNullOrWhiteSpace(definition.DefinitionJson))
            throw new ArgumentException("A flow definition is required.", nameof(definition));

        using var document = JsonDocument.Parse(definition.DefinitionJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("The flow definition must be a JSON object.", nameof(definition));

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var duplicateName = await db.FlowDefinitions.AnyAsync(item => item.Name == name && item.Id != definition.Id, cancellationToken);
        if (duplicateName)
            throw new InvalidOperationException($"A flow named '{name}' already exists.");

        var now = DateTime.UtcNow;
        var entity = definition.Id == Guid.Empty
            ? new FlowDefinitionEntity { Id = Guid.NewGuid(), CreatedAtUtc = now }
            : await db.FlowDefinitions.SingleOrDefaultAsync(item => item.Id == definition.Id, cancellationToken)
                ?? throw new KeyNotFoundException("The flow definition was not found.");
        entity.Name = name;
        entity.Version = definition.Version < 1 ? 1 : definition.Version;
        entity.IsPublished = definition.IsPublished;
        entity.DefinitionJson = definition.DefinitionJson;
        entity.UpdatedAtUtc = now;
        if (db.Entry(entity).State == EntityState.Detached)
            db.FlowDefinitions.Add(entity);

        await db.SaveChangesAsync(cancellationToken);
        return ToFlowDefinition(entity);
    }

    private static FlowDefinition ToFlowDefinition(FlowDefinitionEntity entity) =>
        new(entity.Id, entity.Name, entity.Version, entity.IsPublished, entity.DefinitionJson, entity.CreatedAtUtc, entity.UpdatedAtUtc);

    #endregion

    public Task<ApplicationSettings> ApplicationSettings_ReadAsync(CancellationToken cancellationToken = default) =>
        effectiveApplicationSettings.ReadAsync(cancellationToken);

    public async Task<ApplicationSettings> ApplicationSettings_UpdateAsync(ApplicationSettings settings, CancellationToken cancellationToken = default)
    {
        var previousSettings = await effectiveApplicationSettings.ReadAsync(cancellationToken).ConfigureAwait(false);
        var updatedSettings = await effectiveApplicationSettings.UpdateAsync(settings, cancellationToken).ConfigureAwait(false);
        foreach (var backendId in BackendRequirementMonitor.GetNewlyEnabledBackendIds(
            previousSettings.EnabledBackendIds,
            updatedSettings.EnabledBackendIds))
            requirementMonitor?.RequestRefresh(backendId);

        return updatedSettings;
    }

    public async Task<IReadOnlyList<ModelSettings>> ModelSettings_ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return (await db.ModelSettings.AsNoTracking().OrderBy(item => item.Backend).ToArrayAsync(cancellationToken))
            .Select(ToModelSettings).ToArray();
    }

    public async Task ModelSettings_UpdateAsync(ModelSettings settings, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(settings.Backend))
            throw new ArgumentException("A valid model backend is required.", nameof(settings));
        EnsureSupportedBackend(settings.Backend);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var backendVariantId = ResolveAndValidateBackendVariantId(
            settings.Backend, settings.ConfigurationJson, settings.BackendVariantId, nameof(settings.BackendVariantId));
        var settingsForBackend = await db.ModelSettings
            .Where(item => item.Backend == settings.Backend)
            .ToArrayAsync(cancellationToken);
        var entity = settingsForBackend.FirstOrDefault(item =>
            string.Equals(item.BackendVariantId, backendVariantId, StringComparison.OrdinalIgnoreCase));
        entity ??= settingsForBackend.FirstOrDefault(item =>
            ConfigurationResolvesToVariant(item.Backend, item.ConfigurationJson, backendVariantId));
        entity ??= new ModelSettingsEntity { Backend = settings.Backend };
        entity.ModelPath = settings.ModelPath;
        entity.BackendVariantId = backendVariantId;
        entity.ConfigurationJson = settings.ConfigurationJson;
        entity.Devices = settings.Devices.ToList();
        entity.ConfigurationId = settings.ConfigurationId;
        entity.UpdatedAtUtc = DateTime.UtcNow;
        if (db.Entry(entity).State == EntityState.Detached)
            db.ModelSettings.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Models

    public async Task<IReadOnlyList<Model>> Model_ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var models = await db.Models.AsNoTracking()
            .OrderBy(model => model.Name)
            .ToArrayAsync(cancellationToken);
        var storedModels = models.Select(ToModel).ToArray();
        var scannedModels = await localModelCatalog.ScanLocalModelsAsync(cancellationToken);
        var filesByPath = scannedModels
            .GroupBy(model => model.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Files, StringComparer.OrdinalIgnoreCase);
        return storedModels
            .Select(model => filesByPath.TryGetValue(model.Path, out var files)
                ? model with { Files = files }
                : model)
            .ToArray();
    }

    /// <summary>Synchronizes and returns internal models together with persisted load configurations.</summary>
    public async Task<ApplicationModelCatalog> ApplicationModelCatalog_ReadAsync(CancellationToken cancellationToken = default)
    {
        var models = await Model_UpdateAsync(cancellationToken);
        var configurations = await ModelConfiguration_ReadAsync(cancellationToken);
        return new ApplicationModelCatalog(models, configurations);
    }

    /// <summary>Loads an internal model using the persisted configuration selected by its internal ID.</summary>
    public Task<ModelLoadStatus> LoadConfiguredModelAsync(
        ApplicationModelLoadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ModelId == Guid.Empty)
            throw new ArgumentException("ModelId is required.", nameof(request));
        if (request.ConfigurationId == Guid.Empty)
            throw new ArgumentException("ConfigurationId is required.", nameof(request));

        return effectiveConfigurationLoadCoordinator.RunAsync(
            async () =>
            {
                try
                {
                    return await LoadConfiguredModelCoreAsync(request).ConfigureAwait(false);
                }
                catch (DockerContainerWatchdogException exception)
                {
                    await effectiveInferenceFailureCoordinator.FailAsync(
                        exception,
                        request.ConfigurationId.ToString("D")).ConfigureAwait(false);
                    throw;
                }
            },
            cancellationToken);
    }

    private async Task<ModelLoadStatus> LoadConfiguredModelCoreAsync(ApplicationModelLoadRequest request)
    {
        var model = (await Model_ReadAsync(CancellationToken.None)).SingleOrDefault(item => item.Id == request.ModelId)
            ?? throw new KeyNotFoundException($"The model '{request.ModelId}' was not found.");
        var configuration = await ModelConfiguration_ReadAsync(request.ConfigurationId, CancellationToken.None)
            ?? throw new KeyNotFoundException($"The model configuration '{request.ConfigurationId}' was not found.");
        if (configuration.Backend is ConfigurationBackend.Sglang or ConfigurationBackend.DotLlm)
            throw new NotSupportedException(
                $"The '{configuration.Backend}' backend is no longer supported by Esi.AI Studio.");
        EnsureSupportedBackend(configuration.Backend);
        if (!string.Equals(Path.GetFullPath(model.Path), Path.GetFullPath(configuration.ModelPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected model configuration does not belong to the selected model.");
        await SetModelConfigurationAsync(model.Path, configuration.Id, CancellationToken.None);

        var loadedStatus = GetLoadedConfigurationStatus(configuration);
        if (loadedStatus is not null)
            return loadedStatus;

        if (modelRuntime.HasBackendRuntime(configuration.BackendVariantId))
        {
            var backendConfiguration = configuration.Backend switch
            {
                ConfigurationBackend.Llama => JsonSerializer.SerializeToElement(
                    DeserializeConfiguration<LoadModelRequest>(configuration.ConfigurationJson, configuration.BackendVariantId) with
                    {
                        ModelPath = model.Path,
                        ModelFiles = model.Files
                    }, ConfigurationJsonOptions),
                ConfigurationBackend.OpenVino => JsonSerializer.SerializeToElement(
                    DeserializeConfiguration<OpenVinoLoadRequest>(configuration.ConfigurationJson, configuration.BackendVariantId) with { ModelPath = model.Path }, ConfigurationJsonOptions),
                ConfigurationBackend.Strata when configuration.BackendVariantId is "strata.intel" or "strata.nvidia" =>
                    JsonSerializer.SerializeToElement(
                        DeserializeConfiguration<StrataLoadRequest>(configuration.ConfigurationJson, configuration.BackendVariantId) with { ModelPath = model.Path },
                        ConfigurationJsonOptions),
                ConfigurationBackend.Vllm => JsonSerializer.SerializeToElement(
                    DeserializeConfiguration<VllmLoadRequest>(configuration.ConfigurationJson, configuration.BackendVariantId) with { ModelPath = model.Path, Backend = ConfigurationBackend.Vllm },
                    ConfigurationJsonOptions),
                ConfigurationBackend.Iais => JsonSerializer.SerializeToElement(
                    DeserializeConfiguration<IaisLoadRequest>(configuration.ConfigurationJson, configuration.BackendVariantId) with { ModelPath = model.Path },
                    ConfigurationJsonOptions),
                ConfigurationBackend.Bline => JsonSerializer.SerializeToElement(
                    DeserializeConfiguration<BlineLoadRequest>(configuration.ConfigurationJson, configuration.BackendVariantId) with { ModelPath = model.Path },
                    ConfigurationJsonOptions),
                _ => throw new ArgumentException($"The backend variant '{configuration.BackendVariantId}' is not supported by this host.", nameof(request))
            };
            await modelRuntime.LoadBackendAsync(
                new Esi.AI.Backend.Abstractions.BackendLoadRequest(
                    model.Path,
                    configuration.BackendVariantId,
                    backendConfiguration),
                CancellationToken.None);
            return modelRuntime.LoadedModel_Read();
        }

        switch (configuration.Backend)
        {
            case ConfigurationBackend.Llama:
                await LoadModelAsync(DeserializeConfiguration<LoadModelRequest>(configuration.ConfigurationJson, configuration.BackendVariantId) with
                {
                    ModelPath = model.Path,
                    ModelFiles = model.Files
                }, CancellationToken.None);
                break;
            case ConfigurationBackend.OpenVino:
                await modelRuntime.LoadAsync(DeserializeConfiguration<OpenVinoLoadRequest>(configuration.ConfigurationJson, configuration.BackendVariantId) with { ModelPath = model.Path }, CancellationToken.None);
                break;
            case ConfigurationBackend.Vllm:
                await LoadVllmModelAsync(DeserializeConfiguration<VllmLoadRequest>(configuration.ConfigurationJson, configuration.BackendVariantId) with
                {
                    ModelPath = model.Path,
                    Backend = configuration.Backend
                }, CancellationToken.None);
                break;
            case ConfigurationBackend.Strata:
                await modelRuntime.LoadBackendAsync(
                    new Esi.AI.Backend.Abstractions.BackendLoadRequest(
                        model.Path,
                        configuration.BackendVariantId,
                        JsonSerializer.SerializeToElement(
                            DeserializeConfiguration<StrataLoadRequest>(configuration.ConfigurationJson, configuration.BackendVariantId) with { ModelPath = model.Path },
                            ConfigurationJsonOptions)),
                    CancellationToken.None);
                break;
            case ConfigurationBackend.Iais:
                await modelRuntime.LoadBackendAsync(
                    new BackendLoadRequest(
                        model.Path,
                        "iais",
                        JsonSerializer.SerializeToElement(
                            DeserializeConfiguration<IaisLoadRequest>(configuration.ConfigurationJson, "iais") with { ModelPath = model.Path },
                            ConfigurationJsonOptions)),
                    CancellationToken.None);
                break;
            case ConfigurationBackend.Bline:
                await modelRuntime.LoadBackendAsync(
                    new BackendLoadRequest(
                        model.Path,
                        "bline",
                        JsonSerializer.SerializeToElement(
                            DeserializeConfiguration<BlineLoadRequest>(configuration.ConfigurationJson, "bline") with { ModelPath = model.Path },
                            ConfigurationJsonOptions)),
                    CancellationToken.None);
                break;
            default:
                throw new NotSupportedException(
                    $"The persisted model configuration backend '{configuration.Backend}' is no longer supported.");
        }

        return modelRuntime.LoadedModel_Read();
    }

    /// <summary>Resolves an OpenAI model identifier or configuration name to a persisted configuration.</summary>
    public async Task<ModelConfiguration?> ResolveApiModelConfigurationAsync(
        string? identifier,
        CancellationToken cancellationToken = default)
    {
        var configurations = await ModelConfiguration_ReadAsync(cancellationToken);
        if (Guid.TryParse(identifier, out var configurationId))
            return configurations.FirstOrDefault(configuration => configuration.Id == configurationId);
        if (!string.IsNullOrWhiteSpace(identifier))
            return configurations.FirstOrDefault(configuration => string.Equals(configuration.Name, identifier.Trim(), StringComparison.OrdinalIgnoreCase));

        return configurations.FirstOrDefault(configuration => configuration.IsDefault) ?? configurations.FirstOrDefault();
    }

    /// <summary>Loads the model belonging to one persisted configuration.</summary>
    public Task<ModelLoadStatus> LoadModelConfigurationAsync(
        Guid configurationId,
        CancellationToken cancellationToken = default)
    {
        if (configurationId == Guid.Empty)
            throw new ArgumentException("ConfigurationId is required.", nameof(configurationId));

        return effectiveConfigurationLoadCoordinator.RunAsync(
            () => LoadModelConfigurationCoreAsync(configurationId),
            cancellationToken);
    }

    private async Task<ModelLoadStatus> LoadModelConfigurationCoreAsync(Guid configurationId)
    {
        var configuration = await ModelConfiguration_ReadAsync(configurationId, CancellationToken.None).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"The model configuration '{configurationId}' was not found.");
        var loadedStatus = GetLoadedConfigurationStatus(configuration);
        if (loadedStatus is not null)
            return loadedStatus;

        var model = (await Model_UpdateAsync(CancellationToken.None)).SingleOrDefault(item =>
            string.Equals(item.Path, configuration.ModelPath, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"The model '{configuration.ModelPath}' was not found.");

        return await LoadConfiguredModelCoreAsync(
            new ApplicationModelLoadRequest(model.Id, configuration.Id)).ConfigureAwait(false);
    }

    private ModelLoadStatus? GetLoadedConfigurationStatus(ModelConfiguration configuration)
    {
        var currentStatus = modelRuntime.LoadedModel_Read();
        return currentStatus.LoadedModels.Any(model =>
            model.IsModelLoaded &&
            !model.IsLoading &&
            string.Equals(model.ModelPath, configuration.ModelPath, StringComparison.OrdinalIgnoreCase) &&
            model.Backend == configuration.Backend &&
            string.Equals(model.BackendVariantId, configuration.BackendVariantId, StringComparison.OrdinalIgnoreCase))
            ? currentStatus
            : null;
    }

    public async Task<IReadOnlyList<BackendModel>> BackendModel_ReadAsync(ConfigurationBackend backend, CancellationToken cancellationToken = default)
    {
        EnsureSupportedBackend(backend);
        var models = (await LocalModel_ReadAsync(cancellationToken))
            .Where(model => model.CompatibleBackends?.Contains(backend) == true)
            .ToArray();
        return models.Select(model => new BackendModel(
            model.Name,
            model.Path,
            model.SizeInBytes,
            model.LastWriteTimeUtc,
            backend,
            CompatibleBackends: model.CompatibleBackends)).ToArray();
    }

    private static IReadOnlyList<ConfigurationBackend> NormalizeBackends(IEnumerable<ConfigurationBackend> backends) =>
        Enum.GetValues<ConfigurationBackend>()
            .Where(backend => IsSupportedBackend(backend) && backends.Contains(backend))
            .ToArray();

    public async Task<IReadOnlyList<Model>> Model_UpdateAsync(CancellationToken cancellationToken = default)
    {
        await localModelMetadataSync.WaitAsync(cancellationToken);
        try
        {
            var models = await LocalModel_ReadCoreAsync(cancellationToken);
            var discoveredModels = models.Select(model => new Model(
                Guid.Empty,
                model.Name,
                model.Path,
                model.SizeInBytes,
                model.LastWriteTimeUtc,
                Files: model.Files)).ToArray();
            if (discoveredModels.Length == 0)
                return await Model_ReadAsync(cancellationToken);

            await SyncModelsCoreAsync(discoveredModels, cancellationToken);
            return await Model_ReadAsync(cancellationToken);
        }
        finally
        {
            localModelMetadataSync.Release();
        }
    }

    public async Task SetModelConfigurationAsync(string modelPath, Guid? configurationId, CancellationToken cancellationToken = default)
    {
        var normalizedPath = modelPath.Trim();
        if (string.IsNullOrWhiteSpace(normalizedPath))
            return;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var modelExists = await db.Models
            .AnyAsync(item => item.Path == normalizedPath, cancellationToken);
        if (!modelExists)
            return;

        if (configurationId.HasValue)
        {
            var configuration = await db.ModelConfigurations.SingleOrDefaultAsync(item => item.Id == configurationId.Value, cancellationToken)
                ?? throw new KeyNotFoundException("The model configuration was not found.");
            if (!string.Equals(configuration.ModelPath.Trim(), normalizedPath, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The model configuration does not belong to the selected model.", nameof(configurationId));
        }

        await db.Models
            .Where(item => item.Path == normalizedPath)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.ConfigurationId, configurationId)
                .SetProperty(item => item.UpdatedAtUtc, DateTime.UtcNow),
                cancellationToken);
    }

    private async Task SyncModelsCoreAsync(IReadOnlyList<Model> models, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existingEntities = await db.Models.AsNoTracking()
            .OrderByDescending(model => model.UpdatedAtUtc)
            .ToListAsync(cancellationToken);
        var existing = new Dictionary<string, ModelEntity>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in existingEntities)
        {
            if (!existing.ContainsKey(entity.Path))
                existing.Add(entity.Path, entity);
        }
        var incomingModels = models
            .GroupBy(model => model.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(model => model.ConfigurationId.HasValue)
                .ThenBy(model => model.Id == Guid.Empty)
                .First())
            .ToList();
        var incomingPaths = incomingModels.Select(model => model.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now = DateTime.UtcNow;
        foreach (var model in incomingModels)
        {
            if (existing.TryGetValue(model.Path, out var entity))
            {
                await db.Models
                    .Where(item => item.Id == entity.Id)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.Name, model.Name)
                        .SetProperty(item => item.SizeInBytes, model.SizeInBytes)
                        .SetProperty(item => item.LastWriteTimeUtc, model.LastWriteTimeUtc)
                        .SetProperty(item => item.UpdatedAtUtc, now),
                        cancellationToken);
            }
            else
            {
                db.Models.Add(new ModelEntity
                {
                    Id = model.Id == Guid.Empty ? Guid.NewGuid() : model.Id,
                    Name = model.Name,
                    Path = model.Path,
                    SizeInBytes = model.SizeInBytes,
                    LastWriteTimeUtc = model.LastWriteTimeUtc,
                    UpdatedAtUtc = now,
                    ConfigurationId = model.ConfigurationId
                });
            }
        }
        foreach (var entity in existing.Values.Where(model => !incomingPaths.Contains(model.Path)))
        {
            await db.Models
                .Where(item => item.Id == entity.Id)
                .ExecuteDeleteAsync(cancellationToken);
        }
        if (db.ChangeTracker.Entries<ModelEntity>().Any(entry => entry.State == EntityState.Added))
            await db.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region ModelConfigurations

    public async Task<IReadOnlyList<ModelConfiguration>> ModelConfiguration_ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entities = await db.ModelConfigurations.AsNoTracking()
            .OrderByDescending(profile => profile.IsDefault)
            .ThenBy(profile => profile.Name)
            .ToArrayAsync(cancellationToken);
        return entities
            .GroupBy(entity => entity.Id)
            .Select(group => group.OrderByDescending(entity => entity.UpdatedAtUtc).First())
            .Select(ToConfiguration)
            .ToArray();
    }

    public async Task<ModelConfiguration?> ModelConfiguration_ReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.ModelConfigurations.AsNoTracking()
            .Where(profile => profile.Id == id)
            .SingleOrDefaultAsync(cancellationToken);
        return entity is null ? null : ToConfiguration(entity);
    }

    public Task<ModelConfiguration> ModelConfiguration_CreateAsync(ModelConfiguration configuration, CancellationToken cancellationToken = default) =>
        ModelConfiguration_SaveAsync(configuration with { Id = Guid.Empty }, cancellationToken);

    public Task<ModelConfiguration> ModelConfiguration_UpdateAsync(ModelConfiguration configuration, CancellationToken cancellationToken = default) =>
        ModelConfiguration_SaveAsync(configuration, cancellationToken);

    private async Task<ModelConfiguration> ModelConfiguration_SaveAsync(ModelConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ValidateConfiguration(configuration);
        EnsureSupportedBackend(configuration.Backend);
        var backendVariantId = ResolveAndValidateBackendVariantId(
            configuration.Backend, configuration.ConfigurationJson, configuration.BackendVariantId,
            nameof(configuration.BackendVariantId));
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existingConfigurations = await db.ModelConfigurations.AsNoTracking()
            .Where(item => item.Backend == configuration.Backend && item.Id != configuration.Id)
            .Select(item => new { item.Name, item.BackendVariantId, item.ConfigurationJson })
            .ToArrayAsync(cancellationToken);
        var duplicateName = existingConfigurations.Any(item =>
            string.Equals(item.Name, configuration.Name.Trim(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(
                string.IsNullOrWhiteSpace(item.BackendVariantId)
                    ? ResolveBackendVariantId(configuration.Backend, item.ConfigurationJson)
                    : item.BackendVariantId,
                backendVariantId,
                StringComparison.OrdinalIgnoreCase));
        if (duplicateName)
            throw new InvalidOperationException(
                $"A model configuration named '{configuration.Name.Trim()}' already exists for backend variant '{backendVariantId}'.");

        var now = DateTime.UtcNow;
        var entity = configuration.Id == Guid.Empty
            ? new ModelConfigurationEntity { Id = Guid.NewGuid(), CreatedAtUtc = now }
            : await db.ModelConfigurations.SingleOrDefaultAsync(item => item.Id == configuration.Id, cancellationToken)
                ?? throw new KeyNotFoundException("The model configuration was not found.");
        var modelPathChanged = configuration.Id != Guid.Empty &&
            !string.Equals(entity.ModelPath.Trim(), configuration.ModelPath.Trim(), StringComparison.OrdinalIgnoreCase);
        entity.Name = configuration.Name.Trim();
        entity.Description = string.IsNullOrWhiteSpace(configuration.Description) ? null : configuration.Description.Trim();
        entity.ModelPath = configuration.ModelPath.Trim();
        entity.Backend = configuration.Backend;
        entity.BackendVariantId = backendVariantId;
        entity.IsDefault = configuration.IsDefault;
        entity.AutoLaunch = configuration.AutoLaunch;
        entity.SchemaVersion = configuration.SchemaVersion < 1 ? 1 : configuration.SchemaVersion;
        entity.ConfigurationJson = configuration.ConfigurationJson;
        entity.InferenceTimeoutJson = configuration.InferenceTimeout is null
            ? null
            : JsonSerializer.Serialize(configuration.InferenceTimeout, ConfigurationJsonOptions);
        entity.UpdatedAtUtc = now;
        if (entity.Id == Guid.Empty)
            entity.Id = Guid.NewGuid();
        if (db.Entry(entity).State == EntityState.Detached)
            db.ModelConfigurations.Add(entity);

        if (entity.IsDefault)
            await ClearOtherDefaultsAsync(db, entity.Id, cancellationToken);
        else if (!await db.ModelConfigurations.AnyAsync(item => item.IsDefault && item.Id != entity.Id, cancellationToken))
            entity.IsDefault = true;

        if (modelPathChanged)
        {
            var assignedModels = await db.Models
                .Where(model => model.ConfigurationId == entity.Id)
                .ToArrayAsync(cancellationToken);
            foreach (var model in assignedModels)
                model.ConfigurationId = null;

            var targetModel = await db.Models.SingleOrDefaultAsync(
                model => model.Path == entity.ModelPath,
                cancellationToken);
            if (targetModel is not null)
                targetModel.ConfigurationId = entity.Id;
        }

        await db.SaveChangesAsync(cancellationToken);
        return ToConfiguration(entity);
    }

    public async Task ModelConfiguration_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.ModelConfigurations.SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("The model configuration was not found.");
        db.ModelConfigurations.Remove(entity);
        if (entity.IsDefault)
        {
            var replacement = await db.ModelConfigurations
                .Where(item => item.Id != id)
                .OrderBy(item => item.Name)
                .FirstOrDefaultAsync(cancellationToken);
            if (replacement is not null)
                replacement.IsDefault = true;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ModelConfiguration_SetDefaultAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.ModelConfigurations.SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("The model configuration was not found.");
        await ClearOtherDefaultsAsync(db, id, cancellationToken);
        entity.IsDefault = true;
        entity.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<InferenceTimeoutSettings?> GetActiveInferenceTimeoutAsync(
        string modelPath,
        ConfigurationBackend backend,
        CancellationToken cancellationToken = default)
    {
        var normalizedPath = modelPath.Trim();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var model = await db.Models.AsNoTracking().SingleOrDefaultAsync(item => item.Path == normalizedPath, cancellationToken);
        if (model?.ConfigurationId is not Guid configurationId)
            return null;

        var configuration = await db.ModelConfigurations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == configurationId && item.Backend == backend, cancellationToken);
        if (string.IsNullOrWhiteSpace(configuration?.InferenceTimeoutJson))
            return null;

        return JsonSerializer.Deserialize<InferenceTimeoutSettings>(configuration.InferenceTimeoutJson, ConfigurationJsonOptions);
    }

    #endregion

    #region Chats

    public Task<PersistedChat> Chat_CreateAsync(CreateChatRequest request, CancellationToken cancellationToken = default) =>
        Chat_CreateCoreAsync(request.Title, cancellationToken);

    public async Task<IReadOnlyList<ChatSummary>> Chat_ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.ChatConversations.AsNoTracking().OrderByDescending(chat => chat.UpdatedAtUtc)
            .Select(chat => new ChatSummary(chat.Id, chat.Title, chat.UpdatedAtUtc, chat.Messages.Count)).ToArrayAsync(cancellationToken);
    }

    private async Task<PersistedChat> Chat_CreateCoreAsync(string? title, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var chat = new ChatConversationEntity { Id = Guid.NewGuid(), Title = string.IsNullOrWhiteSpace(title) ? "Neuer Chat" : title.Trim(), CreatedAtUtc = now, UpdatedAtUtc = now };
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.ChatConversations.Add(chat);
        await db.SaveChangesAsync(cancellationToken);
        return ToChat(chat);
    }

    public async Task<PersistedChat?> Chat_ReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var chat = await db.ChatConversations.AsNoTracking().Include(item => item.Messages).SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        return chat is null ? null : ToChat(chat);
    }

    public async Task Chat_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var chat = await db.ChatConversations.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (chat is null)
            return;

        db.ChatConversations.Remove(chat);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<PersistedChat?> Chat_UpdateCoreAsync(Guid id, string userContent, GenerationResult generation, string modelPath, string backend, CancellationToken cancellationToken = default) =>
        await PersistChatUpdateAsync(id, userContent, generation, modelPath, backend, cancellationToken);

    internal async Task<PersistedChat?> PersistAgentChatUpdateAsync(
        Guid id,
        string userContent,
        GenerationResult generation,
        string modelPath,
        string backend,
        CancellationToken cancellationToken = default) =>
        await PersistChatUpdateAsync(
            id,
            userContent,
            generation,
            modelPath,
            backend,
            cancellationToken).ConfigureAwait(false);

    private async Task<PersistedChat?> PersistChatUpdateAsync(Guid id, string userContent, GenerationResult generation, string modelPath, string backend, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var chat = await db.ChatConversations.Include(item => item.Messages).SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (chat is null) return null;
        var now = DateTime.UtcNow;
        chat.Messages.Add(new ChatMessageEntity { Role = "user", Content = userContent, CreatedAtUtc = now });
        chat.Messages.Add(new ChatMessageEntity { Role = "assistant", Content = generation.Text, ModelPath = modelPath, Backend = backend, TokenCount = generation.TokenCount, TokensPerSecond = generation.TokensPerSecond, TimeToFirstTokenMs = generation.TimeToFirstTokenMs, PrefillDurationMs = generation.PrefillDurationMs, DecodeDurationMs = generation.DecodeDurationMs, CreatedAtUtc = now });
        chat.UpdatedAtUtc = now;
        if (chat.Title == "Neuer Chat") chat.Title = userContent.Length > 60 ? userContent[..60] : userContent;
        await db.SaveChangesAsync(cancellationToken);
        return ToChat(chat);
    }

    #endregion

    #region LoadedModel

    public Task<ModelLoadStatus> LoadedModel_ReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(modelRuntime.LoadedModel_Read());

    public async Task<ModelLoadStatus> LoadModelAsync(LoadModelRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.ModelPath) ||
            !string.Equals(Path.GetExtension(request.ModelPath), ".gguf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("LLama loading requires a .gguf model path.", nameof(request));

        try
        {
            await modelRuntime.LoadAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (DockerContainerWatchdogException exception)
        {
            await effectiveInferenceFailureCoordinator.FailAsync(exception).ConfigureAwait(false);
            throw;
        }
        return modelRuntime.LoadedModel_Read();
    }

    public async Task<ModelLoadStatus> LoadBackendVariantAsync(
        string modelPath,
        string backendVariantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(backendVariantId);
        try
        {
            await modelRuntime.LoadBackendAsync(
                new BackendLoadRequest(modelPath, backendVariantId, JsonSerializer.SerializeToElement(new { })),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DockerContainerWatchdogException exception)
        {
            await effectiveInferenceFailureCoordinator.FailAsync(exception).ConfigureAwait(false);
            throw;
        }
        return modelRuntime.LoadedModel_Read();
    }

    public async Task<ModelLoadStatus> LoadVllmModelAsync(VllmLoadRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Backend != ConfigurationBackend.Vllm)
            throw new ArgumentException("A vLLM backend is required.", nameof(request));
        if (request.Device.StartsWith("xpu:", StringComparison.OrdinalIgnoreCase) ||
            request.Devices?.Any(device => device.StartsWith("xpu:", StringComparison.OrdinalIgnoreCase)) == true)
            throw new NotSupportedException("The Intel XPU vLLM backend is no longer supported. Use IAIS or another Intel backend.");

        try
        {
            await modelRuntime.LoadAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (DockerContainerWatchdogException exception)
        {
            await effectiveInferenceFailureCoordinator.FailAsync(exception).ConfigureAwait(false);
            throw;
        }
        return modelRuntime.LoadedModel_Read();
    }

    public async Task<ModelLoadStatus> UnloadModelAsync(CancellationToken cancellationToken = default)
    {
        await modelRuntime.StopLlamaAsync(cancellationToken);
        return modelRuntime.LoadedModel_Read();
    }

    public async Task<ModelLoadStatus> UnloadModelAsync(string modelPath, CancellationToken cancellationToken = default)
    {
        await modelRuntime.UnloadLlamaAsync(modelPath, cancellationToken);
        return modelRuntime.LoadedModel_Read();
    }

    public async Task<ModelLoadStatus> UnloadModelAsync(string modelPath, ConfigurationBackend backend, CancellationToken cancellationToken = default, string backendVariantId = "")
    {
        await modelRuntime.UnloadAsync(modelPath, backend, cancellationToken, backendVariantId);
        return modelRuntime.LoadedModel_Read();
    }

    #endregion

    #region BackendDiagnostics

    public Task<OpenVinoDiagnosticsDto> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        if (effectiveBackendSandbox is not null)
            return effectiveBackendSandbox.DiagnoseOpenVinoAsync(cancellationToken);

        var result = openVinoDiagnostics.Diagnose();
        return Task.FromResult(new OpenVinoDiagnosticsDto
        {
            IsGpuReady = result.IsGpuReady,
            IsNpuReady = result.IsNpuReady,
            Devices = result.Devices.Select(device => new OpenVinoDeviceDto { Id = device.Id, Name = device.Name, IsCompatible = device.IsCompatible, Vendor = device.Vendor, Driver = device.Driver, Detail = device.Detail }).ToArray(),
            Checks = result.Checks.Select(check => new OpenVinoDiagnosticCheckDto { Id = check.Id, Name = check.Name, IsAvailable = check.IsAvailable, Detail = check.Detail, CanSolve = check.CanSolve }).ToArray(),
            Error = result.Error
        });
    }

    public async Task<OpenVinoSolveResultDto> SolveDiagnosticAsync(string checkId, CancellationToken cancellationToken = default)
    {
        var result = checkId switch
        {
            "level-zero-loader" or "intel-level-zero-gpu" => await openVinoInstaller.InstallAsync(cancellationToken),
            "render-permissions" => await openVinoInstaller.AddUserToRenderGroupsAsync(cancellationToken),
            _ => new OpenVinoInstallResult(false, "This diagnostic cannot be repaired automatically.", string.Empty)
        };
        return new OpenVinoSolveResultDto
        {
            Succeeded = result.Succeeded,
            Message = result.Message,
            Output = string.IsNullOrWhiteSpace(result.Output) ? "No installer output was returned by the server." : result.Output
        };
    }

    public async Task<BackendPrerequisiteDiagnostics> GetBackendPrerequisitesAsync(
        ConfigurationBackend backend,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? devices = null)
    {
        EnsureSupportedBackend(backend);
        if (effectiveBackendSandbox is not null)
        {
            return await effectiveBackendSandbox.DiagnoseRequirementsAsync(
                backend,
                AppContext.BaseDirectory,
                devices,
                cancellationToken).ConfigureAwait(false);
        }

        if (backend != ConfigurationBackend.OpenVino)
        {
            return await (backendPrerequisites ?? new BackendPrerequisiteProvisioner())
                .DiagnoseAsync(backend, cancellationToken: cancellationToken, devices: devices)
                .ConfigureAwait(false);
        }

        var result = openVinoDiagnostics.Diagnose();
        var checks = result.Checks.Select(check => new BackendPrerequisiteCheck(check.Id, check.Name, check.IsAvailable, check.Detail, check.CanSolve)).ToArray();
        return new(backend, "OpenVINO", result.IsGpuReady || result.IsNpuReady, checks, result.Error);
    }

    public async Task<IReadOnlyList<BackendAcceleratorDevice>> BackendDevice_ReadAsync(string backendVariantId, CancellationToken cancellationToken = default)
    {
        var sandbox = effectiveBackendSandbox ?? throw new InvalidOperationException("The backend device discovery worker is not configured.");
        return await sandbox.DiscoverDevicesAsync(backendVariantId, AppContext.BaseDirectory, cancellationToken).ConfigureAwait(false);
    }

    public async Task<VulkanLogStatus> VulkanLog_CreateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var status = effectiveVulkanLogStore.Create();
        try
        {
            if (effectiveVulkanLogStatusPublisher is not null)
                await effectiveVulkanLogStatusPublisher.PublishCreateAsync(status, cancellationToken).ConfigureAwait(false);
            return await CompleteVulkanLogUpdateAsync(status, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await VulkanLog_DeleteAsync(status.Id, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public Task<IReadOnlyList<VulkanLogStatus>> VulkanLog_ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(effectiveVulkanLogStore.Read());
    }

    public async Task<VulkanLogStatus> VulkanLog_UpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var status = effectiveVulkanLogStore.BeginUpdate(id);
        try
        {
            if (effectiveVulkanLogStatusPublisher is not null)
                await effectiveVulkanLogStatusPublisher.PublishUpdateAsync(status, cancellationToken).ConfigureAwait(false);
            return await CompleteVulkanLogUpdateAsync(status, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await VulkanLog_DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task VulkanLog_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var deleted = effectiveVulkanLogStore.Delete(id);
        if (deleted is not null && effectiveVulkanLogStatusPublisher is not null)
            await effectiveVulkanLogStatusPublisher.PublishDeleteAsync(deleted, cancellationToken).ConfigureAwait(false);
    }

    private async Task<VulkanLogStatus> CompleteVulkanLogUpdateAsync(VulkanLogStatus status, CancellationToken cancellationToken)
    {
        var sandbox = effectiveBackendSandbox ?? throw new InvalidOperationException("The backend device discovery worker is not configured.");
        var log = await sandbox.ReadVulkanLogAsync(AppContext.BaseDirectory, cancellationToken).ConfigureAwait(false);
        var updated = effectiveVulkanLogStore.Update(status with
        {
            LoadLog = log,
            IsLoading = false,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        if (effectiveVulkanLogStatusPublisher is not null)
            await effectiveVulkanLogStatusPublisher.PublishUpdateAsync(updated, cancellationToken).ConfigureAwait(false);
        return updated;
    }

    public async Task<BackendPrerequisiteSolveResult> PrepareBackendAsync(
        ConfigurationBackend backend,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? devices = null)
    {
        EnsureSupportedBackend(backend);
        if (backend is not (ConfigurationBackend.Llama or ConfigurationBackend.Vllm or ConfigurationBackend.Strata or ConfigurationBackend.Iais or ConfigurationBackend.Bline))
            return new(false, "This backend has no user-space preparation action.", string.Empty);

        try
        {
            var result = await (backendPrerequisites ?? new BackendPrerequisiteProvisioner())
                .PrepareAsync(backend, cancellationToken: cancellationToken, devices: devices)
                .ConfigureAwait(false);
            requirementMonitor?.RequestRefresh(backend, devices);
            return new(true, result.Message, result.Message);
        }
        catch (Exception exception)
        {
            return new(false, exception.Message, exception.ToString());
        }
    }

    public async Task<OpenVinoLoadResultDto> LoadModelAsync(OpenVinoLoadRequest request, CancellationToken cancellationToken = default)
    {
        using var loadCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (openVinoLoadSync)
            openVinoLoadCancellation = loadCancellation;

        try
        {
            await modelRuntime.LoadAsync(request, loadCancellation.Token);
            return new OpenVinoLoadResultDto(true, $"OpenVINO model loaded on {request.Device}.", request.Device);
        }
        catch (OperationCanceledException) when (loadCancellation.IsCancellationRequested)
        {
            return new OpenVinoLoadResultDto(false, "OpenVINO model loading was cancelled.", request.Device);
        }
        catch (Exception exception)
        {
            if (exception is DockerContainerWatchdogException dockerException)
                await effectiveInferenceFailureCoordinator.FailAsync(dockerException).ConfigureAwait(false);
            return new OpenVinoLoadResultDto(false, exception.ToString(), request.Device);
        }
        finally
        {
            lock (openVinoLoadSync)
            {
                if (ReferenceEquals(openVinoLoadCancellation, loadCancellation))
                    openVinoLoadCancellation = null;
            }
        }
    }

    public Task CancelOpenVinoLoadAsync()
    {
        lock (openVinoLoadSync)
            openVinoLoadCancellation?.Cancel();

        return Task.CompletedTask;
    }

    public Task<OpenVinoModelStatusDto> GetOpenVinoModelStatusAsync(CancellationToken cancellationToken = default)
    {
        var status = modelRuntime.GetOpenVinoStatus();
        var modelSizeInBytes = status.ModelPath is not null && File.Exists(status.ModelPath)
            ? (ulong)new FileInfo(status.ModelPath).Length
            : 0;
        return Task.FromResult(new OpenVinoModelStatusDto(status.ModelPath, status.Device, status.IsModelLoaded, modelSizeInBytes, status.LoadLog));
    }

    #endregion

    #region TrainingRuns

    public Task<TrainingRunStatus> TrainingRun_CreateAsync(CreateTrainingRunRequest request, CancellationToken cancellationToken = default) =>
        GetPyTorchTrainingService().TrainingRun_CreateAsync(request, cancellationToken);

    public Task<IReadOnlyList<TrainingRunStatus>> TrainingRun_ReadAsync(CancellationToken cancellationToken = default) =>
        GetPyTorchTrainingService().TrainingRun_ReadAsync(cancellationToken);

    public Task<TrainingRunStatus?> TrainingRun_UpdateAsync(Guid id, CancellationToken cancellationToken = default) =>
        GetPyTorchTrainingService().TrainingRun_UpdateAsync(id, cancellationToken);

    public Task TrainingRun_DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        GetPyTorchTrainingService().TrainingRun_DeleteAsync(id, cancellationToken);

    public Task<string> TrainingRun_SampleDataset_CreateAsync(CancellationToken cancellationToken = default) =>
        GetPyTorchTrainingService().TrainingRun_SampleDataset_CreateAsync(cancellationToken);

    private IPyTorchTrainingService GetPyTorchTrainingService() =>
        pyTorchTrainingService ?? throw new InvalidOperationException("PyTorch training is not configured.");

    #endregion

    #region ChatMessages

    public async Task<PersistedChat?> Chat_UpdateAsync(Guid id, ChatExchangeRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Content))
            return null;
        var chat = await Chat_ReadAsync(id, cancellationToken);
        if (chat is null)
            return null;

        var (routedRequest, backend) = await ApplyChatFlowRouteAsync(request, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(routedRequest.ModelPath))
            return null;

        var generation = await effectiveInferenceService.GenerateAsync(chat, routedRequest, backend, cancellationToken: cancellationToken);
        return await Chat_UpdateCoreAsync(id, request.Content.Trim(), generation, routedRequest.ModelPath, backend, cancellationToken);
    }

    public async IAsyncEnumerable<ChatStreamUpdate> Chat_UpdateStreamAsync(
        Guid id,
        ChatExchangeRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Content))
            yield break;

        var chat = await Chat_ReadAsync(id, cancellationToken);
        if (chat is null)
            yield break;

        var (routedRequest, backend) = await ApplyChatFlowRouteAsync(request, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(routedRequest.ModelPath))
            yield break;

        var deltas = Channel.CreateUnbounded<string>();
        var generationTask = Task.Factory.StartNew(
            () => effectiveInferenceService.GenerateAsync(
                chat,
                routedRequest,
                backend,
                delta =>
                {
                    deltas.Writer.TryWrite(delta);
                    return Task.CompletedTask;
                },
                cancellationToken),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();
        _ = CompleteGenerationChannelAsync(generationTask, deltas.Writer);

        await foreach (var delta in deltas.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            if (!string.IsNullOrEmpty(delta))
                yield return new ChatStreamUpdate(id, delta);

        var generation = await generationTask.ConfigureAwait(false);
        var persistedChat = await Chat_UpdateCoreAsync(id, request.Content.Trim(), generation, routedRequest.ModelPath, backend, cancellationToken);
        if (persistedChat is not null)
            yield return new ChatStreamUpdate(id, string.Empty, true, persistedChat);
    }

    #endregion

    #region Helpers

    private static string ValidateChatBackend(string? backend)
    {
        var normalizedBackend = backend?.Trim();
        if (normalizedBackend is null ||
            (!string.Equals(normalizedBackend, "OpenVINO", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(normalizedBackend, "Vulkan", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(normalizedBackend, "CUDA", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(normalizedBackend, "SYCL", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(normalizedBackend, "XPU", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(normalizedBackend, "CPU", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(normalizedBackend, "vLLM", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(normalizedBackend, "Strata", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Unsupported chat backend '{backend}'.", nameof(backend));

        return normalizedBackend;
    }

    private static async Task CompleteGenerationChannelAsync(Task<GenerationResult> generationTask, ChannelWriter<string> writer)
    {
        try
        {
            await generationTask.ConfigureAwait(false);
            writer.TryComplete();
        }
        catch (Exception exception)
        {
            writer.TryComplete(exception);
        }
    }

    private static PersistedChat ToChat(ChatConversationEntity chat) => new(chat.Id, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc,
        chat.Messages.OrderBy(message => message.CreatedAtUtc).ThenBy(message => message.Id).Select(message =>
        {
            var backend = IsStrataModelPath(message.ModelPath)
                ? "Strata"
                : message.Backend;
            return new PersistedChatMessage(
                message.Role,
                message.Content,
                message.CreatedAtUtc,
                message.ModelPath,
                backend,
                message.TokenCount,
                message.TokensPerSecond,
                message.TimeToFirstTokenMs,
                message.PrefillDurationMs,
                message.DecodeDurationMs);
        }).ToArray());

    private static bool IsStrataModelPath(string? modelPath) =>
        !string.IsNullOrWhiteSpace(modelPath) &&
        string.Equals(Path.GetExtension(modelPath), ".strata", StringComparison.OrdinalIgnoreCase);

    private static ModelSettings ToModelSettings(ModelSettingsEntity entity) =>
        new(entity.ModelPath, entity.Backend, entity.ConfigurationJson, entity.ConfigurationId,
            ResolvePersistedBackendVariantId(entity.Backend, entity.ConfigurationJson, entity.BackendVariantId))
        {
            Devices = entity.Devices.ToList()
        };

    private static ModelConfiguration ToConfiguration(ModelConfigurationEntity entity) =>
        new(entity.Id, entity.Name, entity.Description, entity.ModelPath, entity.IsDefault, entity.SchemaVersion,
            entity.ConfigurationJson, entity.CreatedAtUtc, entity.UpdatedAtUtc, entity.Backend,
            DeserializeInferenceTimeout(entity.InferenceTimeoutJson), entity.AutoLaunch,
            ResolvePersistedBackendVariantId(entity.Backend, entity.ConfigurationJson, entity.BackendVariantId));

    private static string ResolvePersistedBackendVariantId(
        ConfigurationBackend backend,
        string configurationJson,
        string? persistedVariantId)
    {
        if (backend is ConfigurationBackend.Sglang or ConfigurationBackend.DotLlm or ConfigurationBackend.EsiLlm)
        {
            if (!string.IsNullOrWhiteSpace(persistedVariantId))
                return persistedVariantId;
            try
            {
                using var document = JsonDocument.Parse(configurationJson);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        if (!string.IsNullOrWhiteSpace(property.Name))
                            return property.Name;
                    }
                }
            }
            catch (JsonException)
            {
            }
            return string.Empty;
        }
        var resolvedVariantId = ResolveBackendVariantId(backend, configurationJson);
        if (!string.IsNullOrWhiteSpace(persistedVariantId) &&
            !string.Equals(persistedVariantId.Trim(), resolvedVariantId, StringComparison.OrdinalIgnoreCase))
            throw new JsonException(
                $"The stored backend variant '{persistedVariantId}' does not match the configuration variant '{resolvedVariantId}'.");

        return resolvedVariantId;
    }

    private static string ResolveAndValidateBackendVariantId(
        ConfigurationBackend backend,
        string configurationJson,
        string? suppliedVariantId,
        string parameterName)
    {
        EnsureSupportedBackend(backend);
        var resolvedVariantId = ResolveBackendVariantId(backend, configurationJson);
        if (string.IsNullOrWhiteSpace(suppliedVariantId) ||
            string.Equals(suppliedVariantId.Trim(), resolvedVariantId, StringComparison.OrdinalIgnoreCase))
            return resolvedVariantId;

        throw new ArgumentException(
            $"Backend variant '{suppliedVariantId}' does not match the configuration variant '{resolvedVariantId}'.",
            parameterName);
    }

    private static bool ConfigurationResolvesToVariant(
        ConfigurationBackend backend,
        string configurationJson,
        string backendVariantId)
    {
        try
        {
            return string.Equals(
                ResolveBackendVariantId(backend, configurationJson), backendVariantId, StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string ResolveBackendVariantId(ConfigurationBackend backend, string configurationJson)
    {
        var variantId = BackendConfigurationJson.GetBackendVariantId(configurationJson);
        if (backend == ConfigurationBackend.Vllm ||
            variantId.StartsWith("vllm.", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The vLLM backend is no longer supported.");
        var belongsToBackend = backend switch
        {
            ConfigurationBackend.Llama => variantId is "llama.vulkan" or "llama.cuda12" or "llama.sycl",
            ConfigurationBackend.OpenVino => string.Equals(variantId, "openvino", StringComparison.Ordinal),
            ConfigurationBackend.Vllm => string.Equals(variantId, "vllm.cuda12", StringComparison.Ordinal),
            ConfigurationBackend.Sglang => variantId.StartsWith("sglang.", StringComparison.Ordinal),
            ConfigurationBackend.DotLlm => variantId.StartsWith("dotllm.", StringComparison.Ordinal),
            ConfigurationBackend.Strata => variantId is "strata.intel" or "strata.nvidia",
            ConfigurationBackend.Iais => string.Equals(variantId, "iais", StringComparison.Ordinal),
            ConfigurationBackend.Bline => string.Equals(variantId, "bline", StringComparison.Ordinal),
            _ => false
        };
        if (!belongsToBackend)
            throw new JsonException($"The configuration block '{variantId}' does not match backend '{backend}'.");

        return variantId;
    }

    private static bool IsSupportedBackend(ConfigurationBackend backend) =>
        backend is ConfigurationBackend.Llama or ConfigurationBackend.OpenVino or ConfigurationBackend.Vllm or ConfigurationBackend.Strata or ConfigurationBackend.Iais or ConfigurationBackend.Bline;

    private static void EnsureSupportedBackend(ConfigurationBackend backend)
    {
        if (IsSupportedBackend(backend))
            return;

        if (backend is ConfigurationBackend.Sglang or ConfigurationBackend.DotLlm or ConfigurationBackend.EsiLlm)
            throw new NotSupportedException($"The '{backend}' backend is no longer supported by Esi.AI Studio.");

        throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unsupported backend family.");
    }

    private static InferenceTimeoutSettings? DeserializeInferenceTimeout(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<InferenceTimeoutSettings>(json, ConfigurationJsonOptions);

    private static T DeserializeConfiguration<T>(string configurationJson, string backendVariantId)
        where T : class
    {
        try
        {
            return BackendConfigurationJson.Deserialize<T>(configurationJson, backendVariantId, ConfigurationJsonOptions);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("The selected model configuration is invalid.", nameof(configurationJson), exception);
        }
    }

    private static Model ToModel(ModelEntity entity) =>
        new(entity.Id, entity.Name, entity.Path, entity.SizeInBytes, entity.LastWriteTimeUtc, entity.ConfigurationId);

    private static void ValidateConfiguration(ModelConfiguration configuration)
    {
        if (!Enum.IsDefined(configuration.Backend))
            throw new ArgumentException("A valid configuration backend is required.", nameof(configuration));
        if (string.IsNullOrWhiteSpace(configuration.Name))
            throw new ArgumentException("A model configuration name is required.", nameof(configuration));
        if (string.IsNullOrWhiteSpace(configuration.ModelPath))
            throw new ArgumentException("A model path is required for a model configuration.", nameof(configuration));
        if (configuration.Name.Trim().Length > 120)
            throw new ArgumentException("A model configuration name cannot exceed 120 characters.", nameof(configuration));
        if (configuration.ConfigurationJson is null)
            throw new ArgumentException("Configuration JSON is required.", nameof(configuration));
        try
        {
            using var document = JsonDocument.Parse(configuration.ConfigurationJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Configuration JSON must contain an object.", nameof(configuration));
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("Configuration JSON is invalid.", nameof(configuration), exception);
        }
    }

    private static async Task ClearOtherDefaultsAsync(
        ApplicationDbContext db,
        Guid selectedId,
        CancellationToken cancellationToken)
    {
        await db.ModelConfigurations
            .Where(item => item.Id != selectedId && item.IsDefault)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.IsDefault, false)
                .SetProperty(item => item.UpdatedAtUtc, DateTime.UtcNow), cancellationToken);
    }

    private static LlamaAdvancedSettings DeserializeAdvancedSettings(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<LlamaAdvancedSettings>(json) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    private static IReadOnlyDictionary<string, BackendDeviceSetting> DeserializeVulkanDevices(string json)
    {
        try
        {
            var devices = JsonSerializer.Deserialize<Dictionary<string, BackendDeviceSetting?>>(json);
            if (devices is not null && devices.Values.All(setting => setting is not null))
                return devices.ToDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
        }

        var legacyWeights = JsonSerializer.Deserialize<Dictionary<string, float>>(json)
            ?? new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        return legacyWeights.ToDictionary(
            pair => pair.Key,
            pair => new BackendDeviceSetting(pair.Value > 0, Math.Max(0, pair.Value)),
            StringComparer.OrdinalIgnoreCase);
    }

    #endregion
}