using System.Collections.Concurrent;
using System.Text.Json;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Esi.AI.Core.ModelLoading;

/// <summary>Exposes process-wide model runtime cleanup to application lifecycle services.</summary>
public interface IModelRuntimeShutdown
{
    /// <summary>Stops every active model runtime and releases its resources.</summary>
    Task StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>Coordinates packaged backend runtimes and publishes one loaded-model collection.</summary>
public sealed class ModelRuntime : IHostedService, IModelRuntimeShutdown, IDisposable
{
    private static readonly JsonSerializerOptions BackendConfigurationJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IBackendRuntimeResolver backendRuntimeResolver;
    private readonly IModelRuntimeStatusPublisher statusPublisher;
    private readonly ModelLifecycleCoordinator lifecycleCoordinator;
    private readonly ILogger<ModelRuntime> logger;
    private readonly SemaphoreSlim backendStartupLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, PendingModel> pendingModels = new();
    private int stopStarted;
    private int disposed;

    /// <summary>Creates a model runtime coordinator for all registered backend variants.</summary>
    /// <param name="backendRuntimeResolver">The central backend runtime resolver.</param>
    /// <param name="statusPublisher">The publisher for client-visible model collection changes.</param>
    /// <param name="lifecycleCoordinator">The coordinator for load-operation state.</param>
    /// <param name="logger">The optional structured logger.</param>
    public ModelRuntime(
        IBackendRuntimeResolver backendRuntimeResolver,
        IModelRuntimeStatusPublisher? statusPublisher = null,
        ModelLifecycleCoordinator? lifecycleCoordinator = null,
        ILogger<ModelRuntime>? logger = null)
    {
        this.backendRuntimeResolver = backendRuntimeResolver ?? throw new ArgumentNullException(nameof(backendRuntimeResolver));
        this.statusPublisher = statusPublisher ?? NoOpModelRuntimeStatusPublisher.Instance;
        this.lifecycleCoordinator = lifecycleCoordinator ?? new ModelLifecycleCoordinator();
        this.logger = logger ?? NullLogger<ModelRuntime>.Instance;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <summary>Reads the current active and loading loaded-model collection.</summary>
    public ModelLoadStatus LoadedModel_Read()
    {
        var statuses = backendRuntimeResolver.Runtimes.Select(runtime => runtime.GetStatus()).ToArray();
        var loadedModels = statuses.SelectMany(status => status.LoadedModels).ToArray();
        var pending = CreatePendingModelStatuses(loadedModels);
        var primaryStatus = statuses
            .OrderByDescending(status => status.IsModelLoaded)
            .ThenByDescending(status => status.ModelPath is not null)
            .FirstOrDefault();

        return (primaryStatus ?? EmptyStatus()) with
        {
            LoadedModels = loadedModels.Concat(pending).ToArray()
        };
    }

    /// <summary>Reads the LLama status without allowing another backend to replace the response.</summary>
    public ModelLoadStatus LoadedLlamaModel_Read()
    {
        var llamaStatus = backendRuntimeResolver.Runtimes
            .Where(runtime => runtime.Descriptor.Family == ConfigurationBackend.Llama)
            .Select(runtime => runtime.GetStatus())
            .FirstOrDefault(status => status.IsModelLoaded || status.ModelPath is not null)
            ?? EmptyStatus("Llama");
        return llamaStatus with { LoadedModels = LoadedModel_Read().LoadedModels };
    }

    /// <summary>Returns the current OpenVINO model status from its server-owned runtime.</summary>
    public OpenVinoModelStatusDto GetOpenVinoStatus()
    {
        var status = TryResolveBackendRuntime("openvino")?.GetStatus();
        return status is null
            ? new OpenVinoModelStatusDto(null, null, false, 0, string.Empty)
            : new OpenVinoModelStatusDto(
                status.ModelPath,
                status.Backend,
                status.IsModelLoaded,
                status.ModelSizeInBytes,
                status.LoadLog);
    }

    /// <summary>Returns the current lifecycle state for all model loading operations.</summary>
    public IReadOnlyList<ModelLifecycleState> ReadLifecycleStates() => lifecycleCoordinator.ReadAll();

    /// <summary>Checks image capability against the runtime owning the requested model.</summary>
    public bool SupportsImageInput(string backend, string? modelPath)
    {
        var matchingRuntimes = backendRuntimeResolver.Runtimes
            .Where(runtime => runtime.GetStatus().LoadedModels.Any(model =>
                string.Equals(model.ModelPath, modelPath, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (matchingRuntimes.Length == 1)
            return matchingRuntimes[0].SupportsImageInput(modelPath);
        if (matchingRuntimes.Length > 1)
        {
            var matchingRoute = matchingRuntimes.SingleOrDefault(runtime =>
                string.Equals(runtime.Descriptor.Route, backend, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(runtime.Descriptor.Id, backend, StringComparison.OrdinalIgnoreCase));
            if (matchingRoute is not null)
                return matchingRoute.SupportsImageInput(modelPath);
        }

        return false;
    }

    /// <summary>Loads a LLama model through its selected central backend runtime.</summary>
    public Task LoadAsync(LoadModelRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var runtime = backendRuntimeResolver.Resolve(ConfigurationBackend.Llama, request.Backend);
        return LoadBackendAsync(new BackendLoadRequest(
            request.ModelPath,
            runtime.Descriptor.Id,
            JsonSerializer.SerializeToElement(request, BackendConfigurationJsonOptions)), cancellationToken);
    }

    /// <summary>Loads an OpenVINO model through its central container runtime.</summary>
    public Task LoadAsync(OpenVinoLoadRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var runtime = backendRuntimeResolver.Resolve(ConfigurationBackend.OpenVino, "OpenVINO");
        return LoadBackendAsync(new BackendLoadRequest(
            request.ModelPath,
            runtime.Descriptor.Id,
            JsonSerializer.SerializeToElement(request, BackendConfigurationJsonOptions)), cancellationToken);
    }

    /// <summary>Loads a vLLM model through the selected registered backend variant.</summary>
    public Task LoadAsync(VllmLoadRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Backend != ConfigurationBackend.Vllm)
            throw new ArgumentException("The vLLM request must select the vLLM backend.", nameof(request));

        var variantId = "vllm.cuda12";
        var runtime = backendRuntimeResolver.Resolve(variantId);
        return LoadBackendAsync(new BackendLoadRequest(
            request.ModelPath,
            runtime.Descriptor.Id,
            JsonSerializer.SerializeToElement(request, BackendConfigurationJsonOptions)), cancellationToken);
    }

    /// <summary>Loads a model through one registered backend variant.</summary>
    public Task LoadBackendAsync(BackendLoadRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var runtime = backendRuntimeResolver.Resolve(request.VariantId);
        return TrackPendingModelAsync(
            request.ModelPath,
            runtime.Descriptor.Family,
            runtime.Descriptor.RuntimeName,
            () => runtime.LoadAsync(request, cancellationToken),
            request.VariantId,
            cancellationToken);
    }

    /// <summary>Checks whether a backend variant is registered.</summary>
    public bool HasBackendRuntime(string variantId) =>
        backendRuntimeResolver.Runtimes.Any(runtime =>
            string.Equals(runtime.Descriptor.Id, variantId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Gets the display route for a registered backend variant.</summary>
    public string? GetBackendRoute(string variantId) => TryResolveBackendRuntime(variantId)?.Descriptor.Route;

    /// <summary>Gets the family for a registered backend variant.</summary>
    public ConfigurationBackend? GetBackendFamily(string variantId) => TryResolveBackendRuntime(variantId)?.Descriptor.Family;

    /// <summary>Gets the loaded runtime variant for a model path.</summary>
    public string? GetLoadedBackendVariantId(string? modelPath, string? requestedVariantId = null)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
            return null;
        var matches = backendRuntimeResolver.Runtimes
            .SelectMany(runtime => runtime.GetStatus().LoadedModels)
            .Where(model => model.IsModelLoaded &&
                string.Equals(model.ModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
            .Where(model => string.IsNullOrWhiteSpace(requestedVariantId) ||
                string.Equals(model.BackendVariantId, requestedVariantId, StringComparison.OrdinalIgnoreCase))
            .Select(model => model.BackendVariantId)
            .Where(variantId => !string.IsNullOrWhiteSpace(variantId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new InvalidOperationException($"Multiple backend variants have loaded '{modelPath}'.")
        };
    }

    /// <summary>Generates a normalized response through the selected backend runtime.</summary>
    public Task<GenerationResult> GenerateBackendAsync(
        OpenAiBackendChatRequest request,
        Func<string, Task>? onToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.BackendVariantId);
        return backendRuntimeResolver.Resolve(request.BackendVariantId)
            .GenerateAsync(request, onToken, cancellationToken);
    }

    /// <summary>Stops all LLama containers and publishes the resulting model collection.</summary>
    public Task StopLlamaAsync(CancellationToken cancellationToken = default) =>
        StopFamilyAsync(ConfigurationBackend.Llama, cancellationToken);

    /// <summary>Stops all OpenVINO containers and publishes the resulting model collection.</summary>
    public Task UnloadOpenVinoAsync(CancellationToken cancellationToken = default) =>
        StopFamilyAsync(ConfigurationBackend.OpenVino, cancellationToken);

    /// <summary>Stops all vLLM runtimes and publishes the resulting model collection.</summary>
    public Task StopVllmAsync(CancellationToken cancellationToken = default) =>
        StopFamilyAsync(ConfigurationBackend.Vllm, cancellationToken);

    /// <summary>Unloads one model from its owning LLama backend container.</summary>
    public Task UnloadLlamaAsync(string modelPath, CancellationToken cancellationToken = default) =>
        UnloadAsync(modelPath, ConfigurationBackend.Llama, cancellationToken);

    /// <summary>Unloads one model from the selected backend family.</summary>
    public async Task UnloadAsync(
        string modelPath,
        ConfigurationBackend backend,
        CancellationToken cancellationToken = default,
        string backendVariantId = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        var variantId = string.IsNullOrWhiteSpace(backendVariantId)
            ? GetLoadedBackendVariantId(modelPath)
            : backendVariantId;
        if (string.IsNullOrWhiteSpace(variantId))
            throw new InvalidOperationException($"No backend runtime currently owns model '{modelPath}'.");

        var runtime = backendRuntimeResolver.Resolve(variantId);
        if (runtime.Descriptor.Family != backend)
            throw new ArgumentException(
                $"Backend variant '{variantId}' belongs to '{runtime.Descriptor.Family}', not '{backend}'.",
                nameof(backendVariantId));

        await runtime.UnloadAsync(modelPath, cancellationToken).ConfigureAwait(false);
        await statusPublisher.LoadedModel_DeleteAsync(LoadedModel_Read(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops every active model runtime and releases its loaded models.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref stopStarted, 1) != 0)
            return;

        var failures = new List<Exception>();
        await Task.WhenAll(backendRuntimeResolver.Runtimes.Select(runtime =>
            StopRuntimeAsync(runtime.Descriptor.Id, () => runtime.StopAsync(cancellationToken), failures))).ConfigureAwait(false);
        await PublishStatusAsync(
            "LoadedModel_Delete",
            () => statusPublisher.LoadedModel_DeleteAsync(LoadedModel_Read(), cancellationToken)).ConfigureAwait(false);
        if (failures.Count > 0)
            throw new AggregateException("One or more model runtimes failed to stop.", failures);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
            backendStartupLock.Dispose();
    }

    private async Task StopFamilyAsync(ConfigurationBackend family, CancellationToken cancellationToken)
    {
        var failures = new List<Exception>();
        await Task.WhenAll(backendRuntimeResolver.Runtimes
            .Where(runtime => runtime.Descriptor.Family == family)
            .Select(runtime => StopRuntimeAsync(
                runtime.Descriptor.Id,
                () => runtime.StopAsync(cancellationToken),
                failures))).ConfigureAwait(false);
        if (failures.Count > 0)
            throw new AggregateException($"One or more {family} runtimes failed to stop.", failures);
        await statusPublisher.LoadedModel_DeleteAsync(LoadedModel_Read(), cancellationToken).ConfigureAwait(false);
    }

    private async Task TrackPendingModelAsync(
        string modelPath,
        ConfigurationBackend backend,
        string runtimeName,
        Func<Task> load,
        string backendVariantId,
        CancellationToken cancellationToken)
    {
        var key = Guid.NewGuid();
        var pendingRegistered = false;
        var startupLockHeld = false;
        var completed = false;
        Exception? loadFailure = null;
        try
        {
            await backendStartupLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            startupLockHeld = true;
            var runtime = backendRuntimeResolver.Resolve(backendVariantId);
            if (runtime.GetStatus().LoadedModels.Any(loaded =>
                string.Equals(loaded.ModelPath, modelPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(loaded.BackendVariantId, backendVariantId, StringComparison.OrdinalIgnoreCase)))
            {
                backendStartupLock.Release();
                startupLockHeld = false;
                return;
            }
            var waitingForPendingLoad = pendingModels.Values.Any(pending =>
                string.Equals(pending.ModelPath, modelPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(pending.BackendVariantId, backendVariantId, StringComparison.OrdinalIgnoreCase));
            if (waitingForPendingLoad)
            {
                backendStartupLock.Release();
                startupLockHeld = false;
                while (!cancellationToken.IsCancellationRequested)
                {
                    if (!pendingModels.Values.Any(pending =>
                        string.Equals(pending.ModelPath, modelPath, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(pending.BackendVariantId, backendVariantId, StringComparison.OrdinalIgnoreCase)))
                        break;
                    await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                }
                if (runtime.GetStatus().LoadedModels.Any(loaded =>
                    string.Equals(loaded.ModelPath, modelPath, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(loaded.BackendVariantId, backendVariantId, StringComparison.OrdinalIgnoreCase)))
                    return;
            }
            pendingModels[key] = new PendingModel(modelPath, backend, runtimeName, backendVariantId);
            pendingRegistered = true;
            lifecycleCoordinator.Begin(modelPath, backend, runtimeName);
            await PublishStatusAsync(
                "LoadedModel_Create",
                () => statusPublisher.LoadedModel_CreateAsync(LoadedModel_Read())).ConfigureAwait(false);

            await StopUnusedBackendsAsync(key, backendVariantId, cancellationToken).ConfigureAwait(false);
            backendStartupLock.Release();
            startupLockHeld = false;

            await load().ConfigureAwait(false);
            completed = true;
        }
        catch (Exception exception)
        {
            loadFailure = exception;
            throw;
        }
        finally
        {
            if (startupLockHeld)
                backendStartupLock.Release();
            if (pendingRegistered)
            {
                pendingModels.TryRemove(key, out _);
                if (completed)
                    lifecycleCoordinator.Complete(modelPath, backend, runtimeName);
                else if (loadFailure is not null)
                    lifecycleCoordinator.Fail(modelPath, backend, runtimeName, loadFailure.Message);

                var status = LoadedModel_Read();
                await PublishStatusAsync(
                    "LoadedModel_Update",
                    () => statusPublisher.LoadedModel_UpdateAsync(status)).ConfigureAwait(false);
                if (!completed)
                {
                    await PublishStatusAsync(
                        "LoadedModel_Delete",
                        () => statusPublisher.LoadedModel_DeleteAsync(status)).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task StopUnusedBackendsAsync(
        Guid currentOperationId,
        string requestedBackendVariantId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var failures = new List<Exception>();
        foreach (var runtime in backendRuntimeResolver.Runtimes)
        {
            if (string.Equals(runtime.Descriptor.Id, requestedBackendVariantId, StringComparison.OrdinalIgnoreCase) ||
                runtime.GetStatus().IsModelLoaded ||
                HasPendingBackendLoad(currentOperationId, runtime.Descriptor.Id))
                continue;

            await StopRuntimeAsync(
                runtime.Descriptor.Id,
                () => runtime.StopAsync(CancellationToken.None),
                failures).ConfigureAwait(false);
        }

        if (failures.Count > 0)
            throw new AggregateException("Could not stop unused backend runtimes before starting a backend.", failures);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private bool HasPendingBackendLoad(Guid currentOperationId, string backendVariantId) =>
        pendingModels.Any(pending =>
            pending.Key != currentOperationId &&
            string.Equals(pending.Value.BackendVariantId, backendVariantId, StringComparison.OrdinalIgnoreCase));

    private IReadOnlyList<LoadedModelStatus> CreatePendingModelStatuses(IReadOnlyCollection<LoadedModelStatus> loadedModels) =>
        pendingModels.Values
            .Where(pending => !loadedModels.Any(model =>
                string.Equals(model.BackendVariantId, pending.BackendVariantId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(model.ModelPath, pending.ModelPath, StringComparison.OrdinalIgnoreCase)))
            .Select(pending => new LoadedModelStatus(
                pending.ModelPath,
                pending.Backend,
                pending.Runtime,
                0,
                0,
                0,
                [],
                null,
                backendRuntimeResolver.Resolve(pending.BackendVariantId).GetStatus().LoadLog,
                IsLoading: true,
                IsModelLoaded: false,
                BackendVariantId: pending.BackendVariantId))
            .ToArray();

    private async Task PublishStatusAsync(string eventName, Func<Task> publish)
    {
        try
        {
            await publish().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to publish model runtime status event {EventName}.", eventName);
        }
    }

    private async Task StopRuntimeAsync(string runtime, Func<Task> stop, ICollection<Exception> failures)
    {
        try
        {
            await stop().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            lock (failures)
                failures.Add(exception);
            logger.LogError(exception, "Failed to stop the {Runtime} model runtime.", runtime);
        }
    }

    private IBackendRuntime? TryResolveBackendRuntime(string variantId) =>
        string.IsNullOrWhiteSpace(variantId)
            ? null
            : backendRuntimeResolver.Runtimes.FirstOrDefault(runtime =>
                string.Equals(runtime.Descriptor.Id, variantId, StringComparison.OrdinalIgnoreCase));

    private static ModelLoadStatus EmptyStatus(string backend = "") =>
        new(null, backend, 0, 0, 0, 0, [], null, string.Empty, new Dictionary<string, float>(), false, []);

    private sealed record PendingModel(
        string ModelPath,
        ConfigurationBackend Backend,
        string Runtime,
        string BackendVariantId);

    private sealed class NoOpModelRuntimeStatusPublisher : IModelRuntimeStatusPublisher
    {
        public static NoOpModelRuntimeStatusPublisher Instance { get; } = new();

        public Task LoadedModel_CreateAsync(ModelLoadStatus status, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task LoadedModel_UpdateAsync(ModelLoadStatus status, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task LoadedModel_DeleteAsync(ModelLoadStatus status, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
