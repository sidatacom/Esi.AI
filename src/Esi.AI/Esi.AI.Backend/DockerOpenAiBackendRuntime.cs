using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;

namespace Esi.AI.Backend;

/// <summary>Runs a model engine in Docker and delegates inference through its OpenAI-compatible API.</summary>
public abstract class DockerOpenAiBackendRuntime : IBackendRuntime
{
    private static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ReadinessPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ApiRequestTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultGenerationInactivityTimeout = TimeSpan.FromSeconds(45);
    private const int GenerationReadinessFailureTolerance = 3;
    private readonly object sync = new();
    private readonly SemaphoreSlim lifecycleLock = new(1, 1);
    private readonly IDockerContainerHost containerHost;
    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;
    private DockerContainerHandle? container;
    private DockerBackendLaunch? activeLaunch;
    private string? loadedModelId;
    private bool discoveredImageInput;
    private string loadLog = string.Empty;
    private bool isLoading;
    private int disposed;

    /// <summary>Initializes a backend runtime with a Docker host and an HTTP client.</summary>
    /// <param name="descriptor">The stable backend variant identity.</param>
    /// <param name="containerHost">An optional Docker container host.</param>
    /// <param name="httpClient">An optional HTTP client used for readiness and inference requests.</param>
    protected DockerOpenAiBackendRuntime(
        BackendVariantDescriptor descriptor,
        IDockerContainerHost? containerHost = null,
        HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Descriptor = descriptor;
        this.containerHost = containerHost ?? new DockerContainerHost();
        this.httpClient = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        ownsHttpClient = httpClient is null;
    }

    /// <inheritdoc />
    public BackendVariantDescriptor Descriptor { get; }

    /// <inheritdoc />
    public ModelLoadStatus GetStatus()
    {
        lock (sync)
        {
            var launch = activeLaunch;
            var loaded = container is not null && loadedModelId is not null && launch is not null;
            var devices = launch?.Devices ?? [];
            var loadedModels = loaded
                ? new[]
                {
                    new LoadedModelStatus(
                        launch!.ModelPath,
                        Descriptor.Family,
                        Descriptor.RuntimeName,
                        launch.GpuLayerCount,
                        launch.ContextSize,
                        launch.ModelSizeInBytes,
                        devices,
                        null,
                        loadLog,
                        BackendVariantId: Descriptor.Id)
                }
                : [];
            var hasActivity = isLoading || loaded;

            return new ModelLoadStatus(
                hasActivity ? launch?.ModelPath : null,
                Descriptor.Route,
                launch?.GpuLayerCount ?? 0,
                launch?.ContextSize ?? 0,
                launch?.ModelSizeInBytes ?? 0,
                devices.Count,
                devices,
                null,
                loadLog,
                launch?.DeviceWeights ?? new Dictionary<string, float>(),
                loaded,
                loadedModels,
                Descriptor.Id);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<DeviceStatus> DiscoverDevices() => [];

    /// <inheritdoc />
    public bool SupportsImageInput(string? modelPath)
    {
        lock (sync)
        {
            return container is not null &&
                activeLaunch is { } launch &&
                (launch.SupportsImageInput || discoveredImageInput) &&
                (string.IsNullOrWhiteSpace(modelPath) ||
                    string.Equals(NormalizeModelPath(modelPath), launch.ModelPath, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <inheritdoc />
    public async Task LoadAsync(BackendLoadRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        if (!string.Equals(request.VariantId, Descriptor.Id, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"This runtime supports only '{Descriptor.Id}'.", nameof(request));

        await lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(cancellationToken).ConfigureAwait(false);
            var launch = CreateLaunch(request, AllocateHostPort());
            var startupTimeout = launch.StartupTimeout ?? DefaultStartupTimeout;
            if (startupTimeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(request), "The backend startup timeout must be positive.");
            lock (sync)
            {
                isLoading = true;
                activeLaunch = launch;
                loadedModelId = null;
                discoveredImageInput = false;
                loadLog = $"Starting {Descriptor.RuntimeName} container '{launch.Container.Image}'...";
            }

            DockerContainerHandle? startedContainer = null;
            try
            {
                startedContainer = await containerHost.StartAsync(launch.Container, cancellationToken).ConfigureAwait(false);
                lock (sync)
                    container = startedContainer;
                var modelInfo = await WaitUntilReadyAsync(
                    startedContainer,
                    launch,
                    startupTimeout,
                    cancellationToken).ConfigureAwait(false);
                if (launch.RequiresImageInput && !modelInfo.SupportsImageInput)
                    throw new InvalidOperationException(
                        $"{Descriptor.RuntimeName} did not advertise image input for model '{modelInfo.Id}', although vision is enabled.");
                lock (sync)
                {
                    loadedModelId = modelInfo.Id;
                    discoveredImageInput = modelInfo.SupportsImageInput;
                    loadLog = $"Container '{startedContainer.Name}' is ready with model '{modelInfo.Id}'.";
                }
            }
            catch (Exception loadException)
            {
                if (startedContainer is not null)
                {
                    try
                    {
                        await containerHost.StopAsync(startedContainer, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception stopException)
                    {
                        lock (sync)
                            loadLog = string.Concat(loadLog, Environment.NewLine, stopException.Message);
                        throw new AggregateException(
                            $"Loading {Descriptor.RuntimeName} failed and its container could not be stopped.",
                            loadException,
                            stopException);
                    }
                }

                lock (sync)
                {
                    container = null;
                    activeLaunch = null;
                    loadedModelId = null;
                    discoveredImageInput = false;
                    loadLog = loadException.Message;
                }
                throw;
            }
            finally
            {
                lock (sync)
                    isLoading = false;
            }
        }
        finally
        {
            lifecycleLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task UnloadAsync(string modelPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        await lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (sync)
            {
                if (activeLaunch is null)
                    return;
                if (!string.Equals(
                    NormalizeModelPath(modelPath),
                    activeLaunch.ModelPath,
                    StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("The requested model path is not loaded by this backend.", nameof(modelPath));
            }

            await StopCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lifecycleLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lifecycleLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<GenerationResult> GenerateAsync(
        OpenAiBackendChatRequest request,
        Func<string, Task>? onToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        DockerContainerHandle activeContainer;
        string modelId;
        string? apiKey;
        TimeSpan inactivityTimeout;
        lock (sync)
        {
            activeContainer = container
                ?? throw new InvalidOperationException($"The {Descriptor.RuntimeName} container is not running.");
            modelId = loadedModelId
                ?? throw new InvalidOperationException($"The {Descriptor.RuntimeName} model has not finished loading.");
            apiKey = activeLaunch?.ApiKey;
            inactivityTimeout = activeLaunch?.GenerationInactivityTimeout ?? DefaultGenerationInactivityTimeout;
            if (!string.Equals(request.BackendVariantId, Descriptor.Id, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"The request does not target backend variant '{Descriptor.Id}'.", nameof(request));
            if (request.ModelPath is not null && activeLaunch is not null &&
                !string.Equals(NormalizeModelPath(request.ModelPath), activeLaunch.ModelPath, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The requested model path is not loaded by this backend.", nameof(request));
        }

        try
        {
            await VerifyContainerStatusAsync(activeContainer, "before generation").ConfigureAwait(false);
            using var generationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var watchdogCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var generationProgress = Stopwatch.StartNew();
            var monitor = RunGenerationWatchdogAsync(
                activeContainer,
                generationProgress,
                inactivityTimeout,
                watchdogCancellation,
                generationCancellation);
            async Task TrackTokenAsync(string token)
            {
                generationProgress.Restart();
                if (onToken is not null)
                    await onToken(token).ConfigureAwait(false);
            }

            GenerationResult result;
            try
            {
                result = await OpenAiSseChatClient.GenerateAsync(
                    httpClient,
                    new Uri(activeContainer.BaseAddress, "v1/chat/completions"),
                    request with { Model = modelId },
                    TrackTokenAsync,
                    generationCancellation.Token,
                    apiKey).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                var watchdogFailure = await monitor.ConfigureAwait(false);
                if (watchdogFailure is not null)
                    throw watchdogFailure;
                throw;
            }

            watchdogCancellation.Cancel();
            var monitorFailure = await monitor.ConfigureAwait(false);
            if (monitorFailure is not null)
                throw monitorFailure;
            await VerifyContainerStillReadyAsync(activeContainer, modelId, apiKey, cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException exception)
        {
            var watchdogException = new DockerContainerWatchdogException(
                $"{Descriptor.RuntimeName} OpenAI API stopped answering during generation.",
                exception);
            await RecoverFailedDockerContainerAsync(activeContainer, watchdogException).ConfigureAwait(false);
            throw watchdogException;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            var watchdogException = new DockerContainerWatchdogException(
                $"{Descriptor.RuntimeName} OpenAI API timed out during generation.",
                exception);
            await RecoverFailedDockerContainerAsync(activeContainer, watchdogException).ConfigureAwait(false);
            throw watchdogException;
        }
        catch (DockerContainerWatchdogException watchdogException)
        {
            await RecoverFailedDockerContainerAsync(activeContainer, watchdogException).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            var watchdogException = new DockerContainerWatchdogException(
                $"{Descriptor.RuntimeName} Docker-backed inference failed during generation.",
                exception);
            await RecoverFailedDockerContainerAsync(activeContainer, watchdogException).ConfigureAwait(false);
            throw watchdogException;
        }
    }

    /// <summary>Creates the engine-specific Docker container request and expected model metadata.</summary>
    /// <param name="request">The normalized backend load request.</param>
    /// <param name="hostPort">The available host port for the container API.</param>
    /// <returns>The launch settings consumed by the shared lifecycle implementation.</returns>
    protected abstract DockerBackendLaunch CreateLaunch(BackendLoadRequest request, int hostPort);

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        if (ownsHttpClient)
            httpClient.Dispose();
        lifecycleLock.Dispose();
    }

    private async Task<OpenAiModelInfo> WaitUntilReadyAsync(
        DockerContainerHandle activeContainer,
        DockerBackendLaunch launch,
        TimeSpan startupTimeout,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < startupTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await VerifyContainerStatusAsync(activeContainer, "during startup").ConfigureAwait(false);

            try
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    new Uri(activeContainer.BaseAddress, "v1/models"));
                AddAuthorization(request, launch.ApiKey);
                using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                requestCancellation.CancelAfter(ApiRequestTimeout);
                using var response = await httpClient.SendAsync(request, requestCancellation.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    var modelInfo = await ReadModelInfoAsync(response, launch.ExpectedModelId, cancellationToken).ConfigureAwait(false);
                    if (modelInfo is not null)
                        return modelInfo;
                }
            }
            catch (HttpRequestException)
            {
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }

            await Task.Delay(ReadinessPollInterval, cancellationToken).ConfigureAwait(false);
        }

        var containerLogs = await containerHost.ReadLogsAsync(activeContainer, cancellationToken).ConfigureAwait(false);
        throw new DockerContainerWatchdogException(
            $"{Descriptor.RuntimeName} container did not publish model '{launch.ExpectedModelId ?? "any model"}' within {startupTimeout}.{Environment.NewLine}{containerLogs}");
    }

    private static async Task<OpenAiModelInfo?> ReadModelInfoAsync(
        HttpResponseMessage response,
        string? expectedModelId,
        CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var model in data.EnumerateArray())
        {
            if (model.TryGetProperty("id", out var id) &&
                id.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(id.GetString()))
            {
                var modelId = id.GetString()!;
                if (expectedModelId is null || string.Equals(modelId, expectedModelId, StringComparison.Ordinal))
                    return new(modelId, HasImageInput(model));
            }
        }

        return null;
    }

    private static bool HasImageInput(JsonElement model)
    {
        if (model.TryGetProperty("capabilities", out var capabilities) &&
            capabilities.ValueKind == JsonValueKind.Object &&
            (capabilities.TryGetProperty("imageInput", out var imageInput) ||
             capabilities.TryGetProperty("image_input", out imageInput)) &&
            imageInput.ValueKind is JsonValueKind.True)
            return true;

        return model.TryGetProperty("architecture", out var architecture) &&
            architecture.ValueKind == JsonValueKind.Object &&
            architecture.TryGetProperty("input_modalities", out var modalities) &&
            modalities.ValueKind == JsonValueKind.Array &&
            modalities.EnumerateArray().Any(modality =>
                modality.ValueKind == JsonValueKind.String &&
                string.Equals(modality.GetString(), "image", StringComparison.OrdinalIgnoreCase));
    }

    private static void AddAuthorization(HttpRequestMessage request, string? apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
    }

    private async Task VerifyContainerStillReadyAsync(
        DockerContainerHandle activeContainer,
        string expectedModelId,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        await VerifyContainerStatusAsync(activeContainer, "during or after generation").ConfigureAwait(false);

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(activeContainer.BaseAddress, "v1/models"));
        AddAuthorization(request, apiKey);
        using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCancellation.CancelAfter(ApiRequestTimeout);
        try
        {
            using var response = await httpClient.SendAsync(request, requestCancellation.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var logs = await containerHost.ReadLogsAsync(activeContainer, CancellationToken.None).ConfigureAwait(false);
                throw new DockerContainerWatchdogException(
                    $"{Descriptor.RuntimeName} container stopped serving its model after generation " +
                    $"(HTTP {(int)response.StatusCode}).{Environment.NewLine}{logs}");
            }

            if (await ReadModelInfoAsync(response, expectedModelId, cancellationToken).ConfigureAwait(false) is null)
            {
                var logs = await containerHost.ReadLogsAsync(activeContainer, CancellationToken.None).ConfigureAwait(false);
                throw new DockerContainerWatchdogException(
                    $"{Descriptor.RuntimeName} container no longer reports model '{expectedModelId}' after generation." +
                    $"{Environment.NewLine}{logs}");
            }
        }
        catch (HttpRequestException exception)
        {
            var logs = await containerHost.ReadLogsAsync(activeContainer, CancellationToken.None).ConfigureAwait(false);
            throw new DockerContainerWatchdogException(
                $"{Descriptor.RuntimeName} OpenAI API stopped answering after generation.{Environment.NewLine}{logs}",
                exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            var logs = await containerHost.ReadLogsAsync(activeContainer, CancellationToken.None).ConfigureAwait(false);
            throw new DockerContainerWatchdogException(
                $"{Descriptor.RuntimeName} OpenAI API readiness timed out after generation.{Environment.NewLine}{logs}",
                exception);
        }
    }

    private async Task VerifyContainerStatusAsync(
        DockerContainerHandle activeContainer,
        string phase)
    {
        DockerContainerStatus status;
        try
        {
            status = await containerHost.InspectAsync(activeContainer, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new DockerContainerWatchdogException(
                $"{Descriptor.RuntimeName} Docker state could not be inspected {phase}.",
                exception);
        }

        if (!status.IsUsable)
        {
            var logs = await containerHost.ReadLogsAsync(activeContainer, CancellationToken.None).ConfigureAwait(false);
            throw new DockerContainerWatchdogException(
                $"{Descriptor.RuntimeName} Docker container is zombie/hung or unusable {phase}: " +
                $"state='{status.State}', health='{status.Health}', dead={status.Dead}, " +
                $"paused={status.Paused}, restarting={status.Restarting}, oomKilled={status.OOMKilled}, " +
                $"exitCode={status.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}.{Environment.NewLine}{logs}");
        }
    }

    private async Task<DockerContainerWatchdogException?> RunGenerationWatchdogAsync(
        DockerContainerHandle activeContainer,
        Stopwatch generationProgress,
        TimeSpan inactivityTimeout,
        CancellationTokenSource watchdogCancellation,
        CancellationTokenSource generationCancellation)
    {
        if (inactivityTimeout <= TimeSpan.Zero)
            inactivityTimeout = DefaultGenerationInactivityTimeout;
        var apiReadinessFailures = 0;

        while (!watchdogCancellation.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(ReadinessPollInterval, watchdogCancellation.Token).ConfigureAwait(false);
                var status = await containerHost.InspectAsync(
                    activeContainer,
                    watchdogCancellation.Token).ConfigureAwait(false);
                if (!status.IsUsable)
                {
                    var logs = await containerHost.ReadLogsAsync(activeContainer, CancellationToken.None).ConfigureAwait(false);
                    var failure = new DockerContainerWatchdogException(
                        $"{Descriptor.RuntimeName} Docker container became zombie/hung or host-constrained during generation: " +
                        $"state='{status.State}', health='{status.Health}', hostFreezeRisk={status.HostFreezeRisk}, " +
                        $"cpu={status.CpuPercent.ToString("0.0", CultureInfo.InvariantCulture)}%, " +
                        $"memory={status.MemoryUsageBytes}/{status.MemoryLimitBytes}, " +
                        $"pids={status.PidCount}, hostLoad={status.HostLoadAverage.ToString("0.00", CultureInfo.InvariantCulture)}." +
                        $"{Environment.NewLine}{logs}");
                    watchdogCancellation.Cancel();
                    generationCancellation.Cancel();
                    return failure;
                }

                using var readinessRequest = new HttpRequestMessage(
                    HttpMethod.Get,
                    new Uri(activeContainer.BaseAddress, "v1/models"));
                AddAuthorization(readinessRequest, activeLaunch?.ApiKey);
                using var readinessCancellation = CancellationTokenSource.CreateLinkedTokenSource(watchdogCancellation.Token);
                readinessCancellation.CancelAfter(ApiRequestTimeout);
                try
                {
                    using var readinessResponse = await httpClient.SendAsync(
                        readinessRequest,
                        readinessCancellation.Token).ConfigureAwait(false);
                    apiReadinessFailures = readinessResponse.IsSuccessStatusCode
                        ? 0
                        : apiReadinessFailures + 1;
                }
                catch (HttpRequestException)
                {
                    apiReadinessFailures++;
                }
                catch (OperationCanceledException) when (!watchdogCancellation.IsCancellationRequested)
                {
                    apiReadinessFailures++;
                }

                if (apiReadinessFailures >= GenerationReadinessFailureTolerance)
                {
                    var logs = await containerHost.ReadLogsAsync(activeContainer, CancellationToken.None).ConfigureAwait(false);
                    var failure = new DockerContainerWatchdogException(
                        $"{Descriptor.RuntimeName} OpenAI API stopped answering during generation after " +
                        $"{apiReadinessFailures} consecutive readiness failures.{Environment.NewLine}{logs}");
                    watchdogCancellation.Cancel();
                    generationCancellation.Cancel();
                    return failure;
                }

                if (generationProgress.Elapsed >= inactivityTimeout)
                {
                    var logs = await containerHost.ReadLogsAsync(activeContainer, CancellationToken.None).ConfigureAwait(false);
                    var failure = new DockerContainerWatchdogException(
                        $"{Descriptor.RuntimeName} OpenAI generation made no progress for " +
                        $"{inactivityTimeout.TotalSeconds:F0} seconds.{Environment.NewLine}{logs}");
                    watchdogCancellation.Cancel();
                    generationCancellation.Cancel();
                    return failure;
                }
            }
            catch (OperationCanceledException) when (watchdogCancellation.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception exception)
            {
                var failure = new DockerContainerWatchdogException(
                    $"{Descriptor.RuntimeName} Docker generation watchdog could not inspect or recover the container.",
                    exception);
                watchdogCancellation.Cancel();
                generationCancellation.Cancel();
                return failure;
            }
        }

        return null;
    }

    private async Task RecoverFailedDockerContainerAsync(
        DockerContainerHandle activeContainer,
        Exception exception)
    {
        lock (sync)
        {
            if (container is not null &&
                string.Equals(container.Id, activeContainer.Id, StringComparison.Ordinal))
            {
                container = null;
                activeLaunch = null;
                loadedModelId = null;
                discoveredImageInput = false;
                isLoading = false;
                loadLog = exception.Message;
            }
        }

        try
        {
            await containerHost.StopAsync(activeContainer, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception stopException)
        {
            throw new AggregateException(
                $"{Descriptor.RuntimeName} Docker container failed and could not be cleaned up.",
                exception,
                stopException);
        }
    }

    private async Task StopCoreAsync(CancellationToken cancellationToken)
    {
        DockerContainerHandle? activeContainer;
        lock (sync)
            activeContainer = container;
        if (activeContainer is not null)
            await containerHost.StopAsync(activeContainer, cancellationToken).ConfigureAwait(false);

        lock (sync)
        {
            container = null;
            activeLaunch = null;
            loadedModelId = null;
            discoveredImageInput = false;
            isLoading = false;
            loadLog = string.Empty;
        }
    }

    private static int AllocateHostPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    protected static string NormalizeModelPath(string modelPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        var trimmedPath = modelPath.Trim();
        return Path.IsPathRooted(trimmedPath) ||
            File.Exists(trimmedPath) ||
            Directory.Exists(trimmedPath)
                ? Path.GetFullPath(trimmedPath)
                : trimmedPath;
    }
}

/// <summary>Contains engine-specific values used by the shared Docker/OpenAI lifecycle.</summary>
/// <param name="Container">The engine container request.</param>
/// <param name="ExpectedModelId">The expected model ID, or null when the engine chooses its own ID.</param>
/// <param name="ModelPath">The normalized host model path.</param>
/// <param name="ModelSizeInBytes">The model size reported to Studio.</param>
/// <param name="ContextSize">The configured model context size.</param>
/// <param name="GpuLayerCount">The configured number of accelerator layers.</param>
/// <param name="Devices">The selected accelerator devices.</param>
/// <param name="DeviceWeights">The backend-specific device weights.</param>
/// <param name="SupportsImageInput">Whether the loaded model accepts image input.</param>
/// <param name="ApiKey">Optional bearer token required by the engine API.</param>
/// <param name="StartupTimeout">Optional engine-specific model startup timeout.</param>
/// <param name="GenerationInactivityTimeout">Optional maximum time without a generated token or callback before the Docker watchdog declares the container hung.</param>
public sealed record DockerBackendLaunch(
    DockerContainerRequest Container,
    string? ExpectedModelId,
    string ModelPath,
    ulong ModelSizeInBytes,
    uint ContextSize,
    int GpuLayerCount,
    IReadOnlyList<DeviceStatus> Devices,
    IReadOnlyDictionary<string, float> DeviceWeights,
    bool SupportsImageInput,
    string? ApiKey = null,
    TimeSpan? StartupTimeout = null,
    bool RequiresImageInput = false,
    TimeSpan? GenerationInactivityTimeout = null);

internal sealed record OpenAiModelInfo(string Id, bool SupportsImageInput);

/// <summary>Indicates that a Docker inference container or its OpenAI API became unusable.</summary>
public sealed class DockerContainerWatchdogException : InvalidOperationException
{
    /// <summary>Creates a watchdog exception for a Docker container lifecycle failure.</summary>
    public DockerContainerWatchdogException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
    }
}
