using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.Components;
using Esi.AI.Models;
using Esi.AI.Studio.Contracts;
using System.Runtime.CompilerServices;

namespace Esi.AI.Studio.Client.Services;

public sealed class SignalRDataService : IDataService, ICopilotSessionEvents, IModelDownloadEvents, IModelRuntimeEvents, IBackendRequirementEvents, IBackendRuntimeEvents, IApplicationSettingsEvents, IProviderTraceEvents, IInferenceLogEvents, IVulkanLogEvents, ITrainingRunEvents, IBenchmarkRunEvents, IAsyncDisposable
{
    private readonly HubConnection connection;
    private readonly IClientStateStore stateStore;
    private readonly ILogger<SignalRDataService> logger;

    public event Func<ModelDownloadUpdate, Task>? ModelDownload_Create;
    public event Func<ModelDownloadUpdate, Task>? ModelDownload_Update;
    public event Func<ModelDownloadUpdate, Task>? ModelDownload_Delete;
    public event Func<IReadOnlyList<ModelDownloadUpdate>, Task>? ModelDownload_Read;
    public event Func<ModelLoadStatus, Task>? LoadedModel_Read;
    public event Func<ModelLoadStatus, Task>? LoadedModel_Create;
    public event Func<ModelLoadStatus, Task>? LoadedModel_Update;
    public event Func<ModelLoadStatus, Task>? LoadedModel_Delete;
    public event Func<BackendRequirementState, Task>? BackendRequirement_Read;
    public event Func<BackendRequirementState, Task>? BackendRequirement_Update;
    public event Func<IReadOnlyList<BackendRuntimeStatus>, Task>? BackendRuntime_Read;
    public event Func<BackendRuntimeStatus, Task>? BackendRuntime_Create;
    public event Func<BackendRuntimeStatus, Task>? BackendRuntime_Update;
    public event Func<BackendRuntimeStatus, Task>? BackendRuntime_Delete;
    public event Func<ApplicationSettings, Task>? ApplicationSettings_Update;
    public event Func<ProviderTraceEntry, Task>? ProviderTrace_Create;
    public event Func<IReadOnlyList<InferenceLog>, Task>? InferenceLog_Read;
    public event Func<InferenceLog, Task>? InferenceLog_Create;
    public event Func<InferenceLog, Task>? InferenceLog_Update;
    public event Func<InferenceLog, Task>? InferenceLog_Delete;
    public event Func<IReadOnlyList<VulkanLogStatus>, Task>? VulkanLog_Read;
    public event Func<VulkanLogStatus, Task>? VulkanLog_Create;
    public event Func<VulkanLogStatus, Task>? VulkanLog_Update;
    public event Func<VulkanLogStatus, Task>? VulkanLog_Delete;
    public event Func<IReadOnlyList<TrainingRunStatus>, Task>? TrainingRun_Read;
    public event Func<TrainingRunStatus, Task>? TrainingRun_Create;
    public event Func<TrainingRunStatus, Task>? TrainingRun_Update;
    public event Func<TrainingRunStatus, Task>? TrainingRun_Delete;
    public event Func<IReadOnlyList<BenchmarkRun>, Task>? BenchmarkRun_Read;
    public event Func<BenchmarkRun, Task>? BenchmarkRun_Create;
    public event Func<BenchmarkRun, Task>? BenchmarkRun_Update;
    public event Func<BenchmarkRun, Task>? BenchmarkRun_Delete;
    public event Func<IReadOnlyList<CopilotSessionStatus>, Task>? CopilotSession_Read;
    public event Func<CopilotSessionStatus, Task>? CopilotSession_Create;
    public event Func<CopilotSessionStatus, Task>? CopilotSession_Update;
    public event Func<CopilotSessionStatus, Task>? CopilotSession_Delete;
    public event Func<CopilotSessionStreamUpdate, Task>? CopilotSession_Stream;

    public SignalRDataService(
        NavigationManager navigationManager,
        IClientStateStore stateStore,
        ILogger<SignalRDataService> logger)
    {
        this.stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        connection = new HubConnectionBuilder()
            .WithUrl(navigationManager.ToAbsoluteUri("/hubs/data"))
            .WithAutomaticReconnect()
            .WithServerTimeout(TimeSpan.FromMinutes(15))
            .WithKeepAliveInterval(TimeSpan.FromSeconds(10))
            .Build();
        connection.Reconnected += HandleReconnectedAsync;
        connection.On<ModelDownloadUpdate>("ModelDownload_Create", async update =>
        {
            stateStore.ModelDownload_Create(update);
            var handler = ModelDownload_Create;
            if (handler is not null)
                await handler(update);
        });
        connection.On<ModelDownloadUpdate>("ModelDownload_Update", async update =>
        {
            stateStore.ModelDownload_Update(update);
            var handler = ModelDownload_Update;
            if (handler is not null)
                await handler(update);
        });
        connection.On<ModelDownloadUpdate>("ModelDownload_Delete", async update =>
        {
            stateStore.ModelDownload_Delete(update);
            var handler = ModelDownload_Delete;
            if (handler is not null)
                await handler(update);
        });
        connection.On<IReadOnlyList<ModelDownloadUpdate>>("ModelDownload_Read", async updates =>
        {
            stateStore.ModelDownload_Read(updates);
            var handler = ModelDownload_Read;
            if (handler is not null)
                await handler(updates);
        });
        connection.On<IReadOnlyList<VulkanLogStatus>>("VulkanLog_Read", async statuses =>
        {
            stateStore.VulkanLog_Read(statuses);
            var handler = VulkanLog_Read;
            if (handler is not null)
                await handler(statuses);
        });
        connection.On<VulkanLogStatus>("VulkanLog_Create", async status =>
        {
            stateStore.VulkanLog_Create(status);
            var handler = VulkanLog_Create;
            if (handler is not null)
                await handler(status);
        });
        connection.On<VulkanLogStatus>("VulkanLog_Update", async status =>
        {
            stateStore.VulkanLog_Update(status);
            var handler = VulkanLog_Update;
            if (handler is not null)
                await handler(status);
        });
        connection.On<VulkanLogStatus>("VulkanLog_Delete", async status =>
        {
            stateStore.VulkanLog_Delete(status);
            var handler = VulkanLog_Delete;
            if (handler is not null)
                await handler(status);
        });
        connection.On<IReadOnlyList<TrainingRunStatus>>("TrainingRun_Read", async statuses =>
        {
            stateStore.TrainingRun_Read(statuses);
            var handler = TrainingRun_Read;
            if (handler is not null)
                await handler(statuses);
        });
        connection.On<TrainingRunStatus>("TrainingRun_Create", async status =>
        {
            stateStore.TrainingRun_Create(status);
            var handler = TrainingRun_Create;
            if (handler is not null)
                await handler(status);
        });
        connection.On<TrainingRunStatus>("TrainingRun_Update", async status =>
        {
            stateStore.TrainingRun_Update(status);
            var handler = TrainingRun_Update;
            if (handler is not null)
                await handler(status);
        });
        connection.On<TrainingRunStatus>("TrainingRun_Delete", async status =>
        {
            stateStore.TrainingRun_Delete(status);
            var handler = TrainingRun_Delete;
            if (handler is not null)
                await handler(status);
        });
        connection.On<BenchmarkRun>("BenchmarkRun_Create", async run =>
        {
            var handler = BenchmarkRun_Create;
            if (handler is not null)
                await handler(run);
        });
        connection.On<BenchmarkRun>("BenchmarkRun_Update", async run =>
        {
            var handler = BenchmarkRun_Update;
            if (handler is not null)
                await handler(run);
        });
        connection.On<BenchmarkRun>("BenchmarkRun_Delete", async run =>
        {
            var handler = BenchmarkRun_Delete;
            if (handler is not null)
                await handler(run);
        });
        connection.On<IReadOnlyList<CopilotSessionStatus>>("CopilotSession_Read", async statuses =>
        {
            var handler = CopilotSession_Read;
            if (handler is not null)
                await handler(statuses);
        });
        connection.On<CopilotSessionStatus>("CopilotSession_Create", async status =>
        {
            var handler = CopilotSession_Create;
            if (handler is not null)
                await handler(status);
        });
        connection.On<CopilotSessionStatus>("CopilotSession_Update", async status =>
        {
            var handler = CopilotSession_Update;
            if (handler is not null)
                await handler(status);
        });
        connection.On<CopilotSessionStatus>("CopilotSession_Delete", async status =>
        {
            var handler = CopilotSession_Delete;
            if (handler is not null)
                await handler(status);
        });
        connection.On<CopilotSessionStreamUpdate>("CopilotSession_Stream", async update =>
        {
            var handler = CopilotSession_Stream;
            if (handler is not null)
                await handler(update);
        });
        connection.On<ModelLoadStatus>("LoadedModel_Read", async status =>
        {
            stateStore.LoadedModel_Read(status);
            var handler = LoadedModel_Read;
            if (handler is not null)
                await handler(status);
        });
            connection.On<ModelLoadStatus>("LoadedModel_Create", async status =>
            {
                stateStore.LoadedModel_Create(status);
                var handler = LoadedModel_Create;
                if (handler is not null)
                    await handler(status);
            });
            connection.On<ModelLoadStatus>("LoadedModel_Update", async status =>
            {
                stateStore.LoadedModel_Update(status);
                var handler = LoadedModel_Update;
                if (handler is not null)
                    await handler(status);
            });
            connection.On<ModelLoadStatus>("LoadedModel_Delete", async status =>
            {
                stateStore.LoadedModel_Delete(status);
                var handler = LoadedModel_Delete;
                if (handler is not null)
                    await handler(status);
            });
        connection.On<BackendRequirementState>("BackendRequirement_Read", async state =>
        {
            stateStore.BackendRequirement_Read(state);
            var handler = BackendRequirement_Read;
            if (handler is not null)
                await handler(state);
        });
        connection.On<BackendRequirementState>("BackendRequirement_Update", async state =>
        {
            stateStore.BackendRequirement_Update(state);
            var handler = BackendRequirement_Update;
            if (handler is not null)
                await handler(state);
        });
        connection.On<IReadOnlyList<BackendRuntimeStatus>>("BackendRuntime_Read", async statuses =>
        {
            stateStore.BackendRuntime_Read(statuses);
            var handler = BackendRuntime_Read;
            if (handler is not null)
                await handler(statuses);
        });
        connection.On<BackendRuntimeStatus>("BackendRuntime_Create", async status =>
        {
            stateStore.BackendRuntime_Create(status);
            var handler = BackendRuntime_Create;
            if (handler is not null)
                await handler(status);
        });
        connection.On<BackendRuntimeStatus>("BackendRuntime_Update", async status =>
        {
            stateStore.BackendRuntime_Update(status);
            var handler = BackendRuntime_Update;
            if (handler is not null)
                await handler(status);
        });
        connection.On<BackendRuntimeStatus>("BackendRuntime_Delete", async status =>
        {
            stateStore.BackendRuntime_Delete(status);
            var handler = BackendRuntime_Delete;
            if (handler is not null)
                await handler(status);
        });
            connection.On<ApplicationSettings>("ApplicationSettings_Update", async settings =>
            {
                var handler = ApplicationSettings_Update;
                if (handler is not null)
                await handler(settings);
            });
        connection.On<ProviderTraceEntry>("ProviderTrace_Create", async entry =>
        {
            var handler = ProviderTrace_Create;
            if (handler is not null)
                await handler(entry);
        });
        connection.On<IReadOnlyList<InferenceLog>>("InferenceLog_Read", async logs =>
        {
            var handler = InferenceLog_Read;
            if (handler is not null)
                await handler(logs);
        });
        connection.On<InferenceLog>("InferenceLog_Create", async log =>
        {
            var handler = InferenceLog_Create;
            if (handler is not null)
                await handler(log);
        });
        connection.On<InferenceLog>("InferenceLog_Update", async log =>
        {
            var handler = InferenceLog_Update;
            if (handler is not null)
                await handler(log);
        });
        connection.On<InferenceLog>("InferenceLog_Delete", async log =>
        {
            var handler = InferenceLog_Delete;
            if (handler is not null)
                await handler(log);
        });
    }

    public async Task<IReadOnlyList<ModelSettings>> ModelSettings_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<ModelSettings>>("ModelSettings_Read", cancellationToken);
    }

    public async Task<IReadOnlyList<FlowDefinition>> FlowDefinition_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<FlowDefinition>>("FlowDefinition_Read", cancellationToken);
    }

    public async Task<FlowDefinition> FlowDefinition_CreateAsync(FlowDefinition definition, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<FlowDefinition>("FlowDefinition_Create", definition, cancellationToken);
    }

    public async Task<FlowDefinition> FlowDefinition_UpdateAsync(FlowDefinition definition, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<FlowDefinition>("FlowDefinition_Update", definition, cancellationToken);
    }

    public async Task FlowDefinition_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("FlowDefinition_Delete", id, cancellationToken);
    }

    public async Task<CopilotSessionStatus> CopilotSession_CreateAsync(
        CopilotSessionCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<CopilotSessionStatus>("CopilotSession_Create", request, cancellationToken);
    }

    public async Task<IReadOnlyList<CopilotSessionStatus>> CopilotSession_ReadAsync(
        CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<CopilotSessionStatus>>("CopilotSession_Read", cancellationToken);
    }

    public async Task<CopilotSessionStatus?> CopilotSession_ReadAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<CopilotSessionStatus?>("CopilotSession_ReadById", id, cancellationToken);
    }

    public async Task<CopilotSessionStatus?> CopilotSession_UpdateAsync(
        Guid id,
        CopilotSessionUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<CopilotSessionStatus?>("CopilotSession_Update", id, request, cancellationToken);
    }

    public async Task CopilotSession_DeleteAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("CopilotSession_Delete", id, cancellationToken);
    }

    public async Task<CopilotAuthStatus> CopilotAuth_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<CopilotAuthStatus>("CopilotAuth_Read", cancellationToken);
    }

    public async Task<CopilotAuthLoginBeginResult> CopilotAuth_LoginBeginAsync(CopilotAuthLoginBeginRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<CopilotAuthLoginBeginResult>("CopilotAuth_LoginBegin", request, cancellationToken);
    }

    public async Task<CopilotAuthLoginBeginResult> CopilotAuth_LoginAdvanceAsync(CopilotAuthLoginAdvanceRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<CopilotAuthLoginBeginResult>("CopilotAuth_LoginAdvance", request, cancellationToken);
    }

    public async Task<IReadOnlyList<CopilotModelOption>> CopilotModel_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<CopilotModelOption>>("CopilotModel_Read", cancellationToken);
    }

    public async Task ModelSettings_UpdateAsync(ModelSettings settings, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("ModelSettings_Update", settings, cancellationToken);
    }

    public async Task<ApplicationSettings> ApplicationSettings_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ApplicationSettings>("ApplicationSettings_Read", cancellationToken);
    }

    public async Task<ApplicationSettings> ApplicationSettings_UpdateAsync(ApplicationSettings settings, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("ApplicationSettings_Update", settings, cancellationToken);
        return settings;
    }

    public async Task<BackendRuntimeOptions> BackendRuntimePackage_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<BackendRuntimeOptions>("BackendRuntimePackage_Read", cancellationToken);
    }

    public async Task<BackendRuntimeOptions> BackendRuntimePackage_CreateAsync(BackendRuntimeOptions options, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<BackendRuntimeOptions>("BackendRuntimePackage_Create", options, cancellationToken);
    }

    public async Task<BackendRuntimeOptions> BackendRuntimePackage_UpdateAsync(BackendRuntimeOptions options, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<BackendRuntimeOptions>("BackendRuntimePackage_Update", options, cancellationToken);
    }

    public async Task BackendRuntimePackage_DeleteAsync(string packageId, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("BackendRuntimePackage_Delete", packageId, cancellationToken);
    }

    public async Task<IReadOnlyList<ProviderTraceEntry>> ProviderTrace_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<ProviderTraceEntry>>("ProviderTrace_Read", cancellationToken);
    }

    public async Task<InferenceLog> InferenceLog_CreateAsync(InferenceLog log, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<InferenceLog>("InferenceLog_Create", log, cancellationToken);
    }

    public async Task<IReadOnlyList<InferenceLog>> InferenceLog_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var logs = await connection.InvokeAsync<IReadOnlyList<InferenceLog>>("InferenceLog_Read", cancellationToken);
        var handler = InferenceLog_Read;
        if (handler is not null)
            await handler(logs);

        return logs;
    }

    public async Task<InferenceLog> InferenceLog_UpdateAsync(InferenceLog log, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<InferenceLog>("InferenceLog_Update", log, cancellationToken);
    }

    public async Task InferenceLog_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("InferenceLog_Delete", id, cancellationToken);
    }

    public async Task<int> InferenceLog_ClearCompletedAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<int>("InferenceLog_ClearCompleted", cancellationToken);
    }

    public async Task<IReadOnlyList<Model>> Model_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<Model>>("Model_Read", cancellationToken);
    }

    public async Task<IReadOnlyList<Model>> Model_UpdateAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<Model>>("Model_Update", cancellationToken);
    }

    public async Task SetModelConfigurationAsync(string modelPath, Guid? configurationId, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("Model_SetConfiguration", modelPath, configurationId, cancellationToken);
    }

    public async Task<IReadOnlyList<BackendModel>> BackendModel_ReadAsync(ConfigurationBackend backend, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<BackendModel>>("BackendModel_Read", backend, cancellationToken);
    }

    public async Task<IReadOnlyList<ModelConfiguration>> ModelConfiguration_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<ModelConfiguration>>("ModelConfiguration_Read", cancellationToken);
    }

    public async Task<ModelConfiguration?> ModelConfiguration_ReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelConfiguration?>("ModelConfiguration_ReadById", id, cancellationToken);
    }

    public async Task<ModelConfiguration> ModelConfiguration_CreateAsync(ModelConfiguration configuration, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelConfiguration>("ModelConfiguration_Create", configuration, cancellationToken);
    }

    public async Task<ModelConfiguration> ModelConfiguration_UpdateAsync(ModelConfiguration configuration, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelConfiguration>("ModelConfiguration_Update", configuration, cancellationToken);
    }

    public async Task ModelConfiguration_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("ModelConfiguration_Delete", id, cancellationToken);
    }

    public async Task ModelConfiguration_SetDefaultAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("ModelConfiguration_SetDefault", id, cancellationToken);
    }

    public async Task<IReadOnlyList<BenchmarkRun>> BenchmarkRun_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var runs = await connection.InvokeAsync<IReadOnlyList<BenchmarkRun>>("BenchmarkRun_Read", cancellationToken);
        var handler = BenchmarkRun_Read;
        if (handler is not null)
            await handler(runs);
        return runs;
    }

    public async Task<BenchmarkRun> BenchmarkRun_CreateAsync(BenchmarkRun run, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<BenchmarkRun>("BenchmarkRun_Create", run, cancellationToken);
    }

    public async Task<BenchmarkRun> BenchmarkRun_UpdateAsync(BenchmarkRun run, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<BenchmarkRun>("BenchmarkRun_Update", run, cancellationToken);
    }

    public async Task BenchmarkRun_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("BenchmarkRun_Delete", id, cancellationToken);
    }

    public async Task<ModelLoadStatus> LoadedModel_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var status = await connection.InvokeAsync<ModelLoadStatus>("LoadedModel_Read", cancellationToken);
        stateStore.LoadedModel_Read(status);
        return status;
    }

    public async Task<ModelLoadStatus> LoadModelAsync(LoadModelRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelLoadStatus>("LoadModel", request, cancellationToken);
    }

    public async Task<ModelLoadStatus> LoadPythonModelAsync(PythonInferenceLoadRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelLoadStatus>("LoadPythonModel", request, cancellationToken);
    }

    public async Task<ModelLoadStatus> UnloadModelAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelLoadStatus>("UnloadModel", cancellationToken);
    }

    public async Task<ModelLoadStatus> UnloadModelAsync(string modelPath, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelLoadStatus>("UnloadModelByPath", modelPath, cancellationToken);
    }

    public async Task<ModelLoadStatus> UnloadModelAsync(string modelPath, ConfigurationBackend backend, CancellationToken cancellationToken = default, string backendVariantId = "")
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelLoadStatus>("UnloadModelByPathForBackend", modelPath, backend, backendVariantId, cancellationToken);
    }

    public async Task<OpenVinoDiagnosticsDto> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<OpenVinoDiagnosticsDto>("GetOpenVinoDiagnostics", cancellationToken);
    }

    public async Task<OpenVinoSolveResultDto> SolveDiagnosticAsync(string checkId, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<OpenVinoSolveResultDto>("SolveOpenVinoDiagnostic", checkId, cancellationToken);
    }

    public async Task<BackendPrerequisiteDiagnostics> GetBackendPrerequisitesAsync(ConfigurationBackend backend, string pythonExecutable = "python3", CancellationToken cancellationToken = default, IReadOnlyList<string>? devices = null)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<BackendPrerequisiteDiagnostics>("GetBackendPrerequisites", backend, pythonExecutable, devices, cancellationToken);
    }

    public async Task<IReadOnlyList<BackendAcceleratorDevice>> BackendDevice_ReadAsync(string backendVariantId, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<BackendAcceleratorDevice>>("BackendDevice_Read", backendVariantId, cancellationToken);
    }

    public async Task<VulkanLogStatus> VulkanLog_CreateAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var status = await connection.InvokeAsync<VulkanLogStatus>("VulkanLog_Create", cancellationToken);
        stateStore.VulkanLog_Update(status);
        return status;
    }

    public async Task<IReadOnlyList<VulkanLogStatus>> VulkanLog_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var statuses = await connection.InvokeAsync<IReadOnlyList<VulkanLogStatus>>("VulkanLog_Read", cancellationToken);
        stateStore.VulkanLog_Read(statuses);
        var handler = VulkanLog_Read;
        if (handler is not null)
            await handler(statuses);

        return statuses;
    }

    public async Task<VulkanLogStatus> VulkanLog_UpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var status = await connection.InvokeAsync<VulkanLogStatus>("VulkanLog_Update", id, cancellationToken);
        stateStore.VulkanLog_Update(status);
        return status;
    }

    public async Task VulkanLog_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("VulkanLog_Delete", id, cancellationToken);
    }

    public async Task<BackendRequirementState> BackendRequirement_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var state = await connection.InvokeAsync<BackendRequirementState>("BackendRequirement_Read", cancellationToken);
        stateStore.BackendRequirement_Read(state);
        var handler = BackendRequirement_Read;
        if (handler is not null)
            await handler(state);

        return state;
    }

    public async Task BackendRequirement_InitializeAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("BackendRequirement_Initialize", cancellationToken);
    }

    public async Task<BackendRequirementState> BackendRequirement_UpdateAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<BackendRequirementState>("BackendRequirement_Update", cancellationToken);
    }

    public async Task<BackendPrerequisiteSolveResult> PrepareBackendAsync(ConfigurationBackend backend, string pythonExecutable = "python3", CancellationToken cancellationToken = default, IReadOnlyList<string>? devices = null)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<BackendPrerequisiteSolveResult>("PrepareBackend", backend, pythonExecutable, devices, cancellationToken);
    }

    public async Task<IReadOnlyList<BackendRuntimeStatus>> BackendRuntime_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var statuses = await connection.InvokeAsync<IReadOnlyList<BackendRuntimeStatus>>("BackendRuntime_Read", cancellationToken);
        stateStore.BackendRuntime_Read(statuses);
        return statuses;
    }

    public async Task<BackendRuntimeStatus> BackendRuntime_CreateAsync(BackendRuntimeInstallRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<BackendRuntimeStatus>("BackendRuntime_Create", request, cancellationToken);
    }

    public async Task<BackendRuntimeStatus> BackendRuntime_UpdateAsync(string packageId, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<BackendRuntimeStatus>("BackendRuntime_Update", packageId, cancellationToken);
    }

    public async Task BackendRuntime_DeleteAsync(string packageId, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("BackendRuntime_Delete", packageId, cancellationToken);
    }

    public async Task<OpenVinoLoadResultDto> LoadModelAsync(OpenVinoLoadRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<OpenVinoLoadResultDto>("LoadOpenVinoModel", request, cancellationToken);
    }

    public async Task CancelOpenVinoLoadAsync()
    {
        await EnsureConnectedAsync(CancellationToken.None);
        await connection.InvokeAsync("CancelOpenVinoLoad");
    }

    public async Task<OpenVinoModelStatusDto> GetOpenVinoModelStatusAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<OpenVinoModelStatusDto>("GetOpenVinoModelStatus", cancellationToken);
    }

    public async Task<IReadOnlyList<LocalModel>> LocalModel_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<LocalModel>>("LocalModel_Read", cancellationToken);
    }

    public async Task<IReadOnlyList<LocalModel>> LocalModel_UpdateAsync(ModelCompatibilityUpdate update, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<LocalModel>>("LocalModel_Update", update, cancellationToken);
    }

    public async Task<IReadOnlyList<LocalModel>> LocalModel_UpdateAsync(string modelPath, string huggingFaceModelId, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<LocalModel>>("LocalModel_UpdateMetadata", modelPath, huggingFaceModelId, cancellationToken);
    }

    public async Task<IReadOnlyList<LocalModel>> LocalModel_DeleteAsync(ModelDeletionRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<LocalModel>>("LocalModel_Delete", request, cancellationToken);
    }

    public async Task<ModelCleanupPreview> LocalModel_CleanPreviewAsync(ModelCleanupRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelCleanupPreview>("LocalModel_CleanPreview", request, cancellationToken);
    }

    public async Task<ModelCleanupResult> LocalModel_CleanAsync(ModelCleanupRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelCleanupResult>("LocalModel_Clean", request, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ModelDirectory_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<string>>("ModelDirectory_Read", cancellationToken);
    }

    public async Task<IReadOnlyList<HuggingFaceModel>> SearchModelsAsync(HuggingFaceSearchRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<HuggingFaceModel>>("SearchModels", request, cancellationToken);
    }

    public async Task<Guid> ModelDownload_CreateAsync(ModelDownloadRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<Guid>("ModelDownload_Create", request, cancellationToken);
    }

    public async Task<IReadOnlyList<ModelDownloadOption>> ModelDownload_ReadOptionsAsync(string modelId, string library = "gguf", CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<ModelDownloadOption>>("ModelDownload_ReadOptions", modelId, library, cancellationToken);
    }

    public async Task ModelDownload_UpdateAsync(Guid id, bool paused, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("ModelDownload_Update", id, paused, cancellationToken);
    }

    public async Task ModelDownload_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("ModelDownload_Delete", id, cancellationToken);
    }

    public async Task ModelDownload_DeleteCompletedAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("ModelDownload_DeleteCompleted", cancellationToken);
    }

    public async Task ModelDownload_DeleteFailedAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("ModelDownload_DeleteFailed", cancellationToken);
    }

    public async Task<DownloadStatus?> ModelDownload_ReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<DownloadStatus?>("ModelDownload_ReadById", id, cancellationToken);
    }

    public async Task<IReadOnlyList<DownloadStatus>> ModelDownload_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var downloads = await connection.InvokeAsync<IReadOnlyList<DownloadStatus>>("ModelDownload_Read", cancellationToken);
        var updates = downloads.Select(download => new ModelDownloadUpdate(download)).ToArray();
        stateStore.ModelDownload_Read(updates);
        var handler = ModelDownload_Read;
        if (handler is not null)
            await handler(updates);

        return downloads;
    }

    public async Task<ModelStatus> SelectModelAsync(SelectModelRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<ModelStatus>("SelectModel", request, cancellationToken);
    }

    public async Task<IReadOnlyList<ChatSummary>> Chat_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<IReadOnlyList<ChatSummary>>("Chat_Read", cancellationToken);
    }

    public async Task<TrainingRunStatus> TrainingRun_CreateAsync(CreateTrainingRunRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<TrainingRunStatus>("TrainingRun_Create", request, cancellationToken);
    }

    public async Task<IReadOnlyList<TrainingRunStatus>> TrainingRun_ReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var statuses = await connection.InvokeAsync<IReadOnlyList<TrainingRunStatus>>("TrainingRun_Read", cancellationToken);
        stateStore.TrainingRun_Read(statuses);
        var handler = TrainingRun_Read;
        if (handler is not null)
            await handler(statuses);

        return statuses;
    }

    public async Task<TrainingRunStatus?> TrainingRun_UpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<TrainingRunStatus?>("TrainingRun_Update", id, cancellationToken);
    }

    public async Task TrainingRun_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("TrainingRun_Delete", id, cancellationToken);
    }

    public async Task<string> TrainingRun_SampleDataset_CreateAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<string>("TrainingRun_SampleDataset_Create", cancellationToken);
    }

    public async Task<PersistedChat> Chat_CreateAsync(CreateChatRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<PersistedChat>("Chat_Create", request, cancellationToken);
    }

    public async Task<PersistedChat?> Chat_ReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<PersistedChat?>("Chat_ReadById", id, cancellationToken);
    }

    public async Task Chat_DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await connection.InvokeAsync("Chat_Delete", id, cancellationToken);
    }

    public async Task<PersistedChat?> Chat_UpdateAsync(Guid id, ChatExchangeRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await connection.InvokeAsync<PersistedChat?>("Chat_Update", id, request, cancellationToken);
    }

    public async IAsyncEnumerable<ChatStreamUpdate> Chat_UpdateStreamAsync(Guid id, ChatExchangeRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        await foreach (var update in connection.StreamAsync<ChatStreamUpdate>("Chat_UpdateStream", id, request, cancellationToken).ConfigureAwait(false))
            yield return update;
    }

    private async Task HandleReconnectedAsync(string? connectionId)
    {
        if (ModelDownload_Read is not null)
            await RefreshAfterReconnectAsync("model downloads", () => ModelDownload_ReadAsync());
        if (InferenceLog_Read is not null)
            await RefreshAfterReconnectAsync("inference logs", () => InferenceLog_ReadAsync());
        if (VulkanLog_Read is not null)
            await RefreshAfterReconnectAsync("Vulkan logs", () => VulkanLog_ReadAsync());
        if (BackendRequirement_Read is not null || BackendRequirement_Update is not null)
            await RefreshAfterReconnectAsync("backend requirements", () => BackendRequirement_ReadAsync());
        if (TrainingRun_Read is not null ||
            TrainingRun_Create is not null ||
            TrainingRun_Update is not null ||
            TrainingRun_Delete is not null)
            await RefreshAfterReconnectAsync("training runs", () => TrainingRun_ReadAsync());
    }

    private async Task RefreshAfterReconnectAsync<T>(string collection, Func<Task<T>> refreshAsync)
    {
        try
        {
            await refreshAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to refresh {Collection} after the data connection reconnected.", collection);
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        Exception? lastStartException = null;
        for (var attempt = 1; connection.State == HubConnectionState.Disconnected && attempt <= 10; attempt++)
        {
            try
            {
                await connection.StartAsync(cancellationToken);
                lastStartException = null;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                lastStartException = exception;
                if (attempt < 10)
                    await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }
        }

        while (connection.State is HubConnectionState.Connecting or HubConnectionState.Reconnecting)
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);

        if (connection.State != HubConnectionState.Connected)
        {
            if (lastStartException is not null)
                throw new InvalidOperationException("The data connection could not be established.", lastStartException);

            throw new InvalidOperationException("The data connection is not active.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        connection.Reconnected -= HandleReconnectedAsync;
        await connection.DisposeAsync();
    }
}