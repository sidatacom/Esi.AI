using Esi.AI.Models;

namespace Esi.AI.Studio.Contracts;

/// <summary>
/// Application contract used by the Studio workbench and server orchestration.
/// </summary>
public interface IDataService
{
    Task<CopilotSessionStatus> CopilotSession_CreateAsync(CopilotSessionCreateRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CopilotSessionStatus>> CopilotSession_ReadAsync(CancellationToken cancellationToken = default);
    Task<CopilotSessionStatus?> CopilotSession_ReadAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CopilotSessionStatus?> CopilotSession_UpdateAsync(Guid id, CopilotSessionUpdateRequest request, CancellationToken cancellationToken = default);
    Task CopilotSession_DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CopilotAuthStatus> CopilotAuth_ReadAsync(CancellationToken cancellationToken = default);
    Task<CopilotAuthLoginBeginResult> CopilotAuth_LoginBeginAsync(CopilotAuthLoginBeginRequest request, CancellationToken cancellationToken = default);
    Task<CopilotAuthLoginBeginResult> CopilotAuth_LoginAdvanceAsync(CopilotAuthLoginAdvanceRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CopilotModelOption>> CopilotModel_ReadAsync(CancellationToken cancellationToken = default);

    Task<PersistedChat> Chat_CreateAsync(CreateChatRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ChatSummary>> Chat_ReadAsync(CancellationToken cancellationToken = default);
    Task<PersistedChat?> Chat_ReadAsync(Guid id, CancellationToken cancellationToken = default);
    Task<PersistedChat?> Chat_UpdateAsync(Guid id, ChatExchangeRequest request, CancellationToken cancellationToken = default);
    IAsyncEnumerable<ChatStreamUpdate> Chat_UpdateStreamAsync(Guid id, ChatExchangeRequest request, CancellationToken cancellationToken = default);
    Task Chat_DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ModelSettings>> ModelSettings_ReadAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FlowDefinition>> FlowDefinition_ReadAsync(CancellationToken cancellationToken = default);
    Task<FlowDefinition> FlowDefinition_CreateAsync(FlowDefinition definition, CancellationToken cancellationToken = default);
    Task<FlowDefinition> FlowDefinition_UpdateAsync(FlowDefinition definition, CancellationToken cancellationToken = default);
    Task FlowDefinition_DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ApplicationSettings> ApplicationSettings_ReadAsync(CancellationToken cancellationToken = default);

    Task<ApplicationSettings> ApplicationSettings_UpdateAsync(ApplicationSettings settings, CancellationToken cancellationToken = default);
    Task<BackendRuntimeOptions> BackendRuntimePackage_ReadAsync(CancellationToken cancellationToken = default);
    Task<BackendRuntimeOptions> BackendRuntimePackage_CreateAsync(BackendRuntimeOptions options, CancellationToken cancellationToken = default);
    Task<BackendRuntimeOptions> BackendRuntimePackage_UpdateAsync(BackendRuntimeOptions options, CancellationToken cancellationToken = default);
    Task BackendRuntimePackage_DeleteAsync(string packageId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProviderTraceEntry>> ProviderTrace_ReadAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates a pending inference log entry.</summary>
    Task<InferenceLog> InferenceLog_CreateAsync(InferenceLog log, CancellationToken cancellationToken = default);

    /// <summary>Reads the latest persisted inference log entries.</summary>
    Task<IReadOnlyList<InferenceLog>> InferenceLog_ReadAsync(CancellationToken cancellationToken = default);

    /// <summary>Updates a running inference log entry.</summary>
    Task<InferenceLog> InferenceLog_UpdateAsync(InferenceLog log, CancellationToken cancellationToken = default);

    /// <summary>Deletes a completed inference log entry.</summary>
    Task InferenceLog_DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Deletes all completed inference log entries and preserves requests that are still running.</summary>
    /// <param name="cancellationToken">A token that cancels deletion.</param>
    /// <returns>The number of deleted entries.</returns>
    Task<int> InferenceLog_ClearCompletedAsync(CancellationToken cancellationToken = default);

    Task ModelSettings_UpdateAsync(ModelSettings settings, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Model>> Model_ReadAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BackendModel>> BackendModel_ReadAsync(ConfigurationBackend backend, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Model>> Model_UpdateAsync(CancellationToken cancellationToken = default);

    Task SetModelConfigurationAsync(string modelPath, Guid? configurationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ModelConfiguration>> ModelConfiguration_ReadAsync(CancellationToken cancellationToken = default);

    Task<ModelConfiguration?> ModelConfiguration_ReadAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ModelConfiguration> ModelConfiguration_CreateAsync(ModelConfiguration configuration, CancellationToken cancellationToken = default);

    Task<ModelConfiguration> ModelConfiguration_UpdateAsync(ModelConfiguration configuration, CancellationToken cancellationToken = default);

    Task ModelConfiguration_DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    Task ModelConfiguration_SetDefaultAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Creates a persisted benchmark history entry and publishes it to connected clients.</summary>
    /// <param name="run">The profile snapshot and request settings for the benchmark series.</param>
    /// <param name="cancellationToken">A token that cancels creation.</param>
    /// <returns>The created benchmark run.</returns>
    Task<BenchmarkRun> BenchmarkRun_CreateAsync(BenchmarkRun run, CancellationToken cancellationToken = default);

    /// <summary>Reads the persisted benchmark history.</summary>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    /// <returns>The benchmark history ordered from newest to oldest.</returns>
    Task<IReadOnlyList<BenchmarkRun>> BenchmarkRun_ReadAsync(CancellationToken cancellationToken = default);

    /// <summary>Appends samples or finalizes a running benchmark history entry.</summary>
    /// <param name="run">The updated benchmark run.</param>
    /// <param name="cancellationToken">A token that cancels the update.</param>
    /// <returns>The persisted benchmark run.</returns>
    Task<BenchmarkRun> BenchmarkRun_UpdateAsync(BenchmarkRun run, CancellationToken cancellationToken = default);

    /// <summary>Deletes a benchmark history entry and publishes its removal.</summary>
    /// <param name="id">The benchmark history identifier.</param>
    /// <param name="cancellationToken">A token that cancels deletion.</param>
    Task BenchmarkRun_DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LocalModel>> LocalModel_ReadAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LocalModel>> LocalModel_UpdateAsync(ModelCompatibilityUpdate update, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LocalModel>> LocalModel_UpdateAsync(string modelPath, string huggingFaceModelId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LocalModel>> LocalModel_DeleteAsync(ModelDeletionRequest request, CancellationToken cancellationToken = default);
    Task<ModelCleanupPreview> LocalModel_CleanPreviewAsync(ModelCleanupRequest request, CancellationToken cancellationToken = default);
    Task<ModelCleanupResult> LocalModel_CleanAsync(ModelCleanupRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> ModelDirectory_ReadAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HuggingFaceModel>> SearchModelsAsync(HuggingFaceSearchRequest request, CancellationToken cancellationToken = default);
    Task<Guid> ModelDownload_CreateAsync(ModelDownloadRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ModelDownloadOption>> ModelDownload_ReadOptionsAsync(string modelId, string library = "gguf", CancellationToken cancellationToken = default);
    Task<DownloadStatus?> ModelDownload_ReadAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DownloadStatus>> ModelDownload_ReadAsync(CancellationToken cancellationToken = default);
    Task ModelDownload_UpdateAsync(Guid id, bool paused, CancellationToken cancellationToken = default);
    Task ModelDownload_DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task ModelDownload_DeleteCompletedAsync(CancellationToken cancellationToken = default);
    Task ModelDownload_DeleteFailedAsync(CancellationToken cancellationToken = default);
    Task<ModelStatus> SelectModelAsync(SelectModelRequest request, CancellationToken cancellationToken = default);
    Task<ModelLoadStatus> LoadedModel_ReadAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BackendAcceleratorDevice>> BackendDevice_ReadAsync(string backendVariantId, CancellationToken cancellationToken = default);
    Task<VulkanLogStatus> VulkanLog_CreateAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<VulkanLogStatus>> VulkanLog_ReadAsync(CancellationToken cancellationToken = default);
    Task<VulkanLogStatus> VulkanLog_UpdateAsync(Guid id, CancellationToken cancellationToken = default);
    Task VulkanLog_DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ModelLoadStatus> LoadModelAsync(LoadModelRequest request, CancellationToken cancellationToken = default);
    Task<ModelLoadStatus> LoadPythonModelAsync(PythonInferenceLoadRequest request, CancellationToken cancellationToken = default);

    Task<ModelLoadStatus> UnloadModelAsync(CancellationToken cancellationToken = default);

    Task<ModelLoadStatus> UnloadModelAsync(string modelPath, CancellationToken cancellationToken = default);

    Task<ModelLoadStatus> UnloadModelAsync(string modelPath, ConfigurationBackend backend, CancellationToken cancellationToken = default, string backendVariantId = "");

    Task<TrainingRunStatus> TrainingRun_CreateAsync(CreateTrainingRunRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TrainingRunStatus>> TrainingRun_ReadAsync(CancellationToken cancellationToken = default);
    Task<TrainingRunStatus?> TrainingRun_UpdateAsync(Guid id, CancellationToken cancellationToken = default);
    Task TrainingRun_DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<string> TrainingRun_SampleDataset_CreateAsync(CancellationToken cancellationToken = default);

    Task<OpenVinoDiagnosticsDto> GetDiagnosticsAsync(CancellationToken cancellationToken = default);
    Task<OpenVinoSolveResultDto> SolveDiagnosticAsync(string checkId, CancellationToken cancellationToken = default);
    Task<BackendPrerequisiteDiagnostics> GetBackendPrerequisitesAsync(ConfigurationBackend backend, string pythonExecutable = "python3", CancellationToken cancellationToken = default, IReadOnlyList<string>? devices = null);
    Task<BackendRequirementState> BackendRequirement_ReadAsync(CancellationToken cancellationToken = default);

    Task BackendRequirement_InitializeAsync(CancellationToken cancellationToken = default);

    Task<BackendRequirementState> BackendRequirement_UpdateAsync(CancellationToken cancellationToken = default);
    Task<BackendPrerequisiteSolveResult> PrepareBackendAsync(ConfigurationBackend backend, string pythonExecutable = "python3", CancellationToken cancellationToken = default, IReadOnlyList<string>? devices = null);
    Task<IReadOnlyList<BackendRuntimeStatus>> BackendRuntime_ReadAsync(CancellationToken cancellationToken = default);
    Task<BackendRuntimeStatus> BackendRuntime_CreateAsync(BackendRuntimeInstallRequest request, CancellationToken cancellationToken = default);
    Task<BackendRuntimeStatus> BackendRuntime_UpdateAsync(string packageId, CancellationToken cancellationToken = default);
    Task BackendRuntime_DeleteAsync(string packageId, CancellationToken cancellationToken = default);
    Task<OpenVinoLoadResultDto> LoadModelAsync(OpenVinoLoadRequest request, CancellationToken cancellationToken = default);
    Task CancelOpenVinoLoadAsync();
    Task<OpenVinoModelStatusDto> GetOpenVinoModelStatusAsync(CancellationToken cancellationToken = default);
}
