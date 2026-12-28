using System.Text.Json;
using System.Text.Json.Serialization;

namespace Esi.AI.Models;

public enum ConfigurationBackend
{
    Llama = 0,
    OpenVino = 1,
    Vllm = 2,
    /// <summary>Legacy persisted backend value; Studio no longer provides a runtime for it.</summary>
    Sglang = 3,
    /// <summary>Legacy persisted backend value; Studio no longer provides a runtime for it.</summary>
    DotLlm = 4,
    /// <summary>Legacy persisted value; EsiLLM is no longer provided as a backend runtime.</summary>
    EsiLlm = 5,
    /// <summary>Strata inference runtime using its Intel SYCL or NVIDIA CUDA container.</summary>
    Strata = 6,
    /// <summary>Intel Arc Inference Server for Intel Arc Pro B-series containers.</summary>
    Iais = 7,
    /// <summary>B-Line C++20/SYCL/XMX inference server for Intel Arc B-series containers.</summary>
    Bline = 8
}

public sealed record BackendModel(
    string Name,
    string Path,
    long SizeInBytes,
    DateTime LastWriteTimeUtc,
    ConfigurationBackend Backend,
    Guid? ConfigurationId = null,
    IReadOnlyList<ConfigurationBackend>? CompatibleBackends = null);

public sealed record ModelSettings(
    string ModelPath,
    ConfigurationBackend Backend,
    string ConfigurationJson,
    Guid? ConfigurationId = null,
    string BackendVariantId = "")
{
    public List<Device> Devices { get; set; } = new List<Device>();
}

/// <summary>Stores application-wide runtime policies for every local backend.</summary>
public sealed record ApplicationSettings(
    IReadOnlyList<InferenceTimeoutSettings> InferenceTimeouts,
    ConfigurationBackend? LastSelectedBackend = null,
    BackendSandboxSettings? BackendSandbox = null,
    ModelLibrarySettings? ModelLibrary = null,
    string? LastSelectedBackendId = null,
    IReadOnlyList<string>? EnabledBackendIds = null);

/// <summary>Contains the non-sensitive application settings needed to initialize backend tabs.</summary>
public sealed record BackendTabPreferencesSnapshot(
    ConfigurationBackend? LastSelectedBackend,
    string? LastSelectedBackendId,
    IReadOnlyList<string>? EnabledBackendIds);

/// <summary>Stores the resource limits and timeouts for isolated backend worker processes.</summary>
public sealed record BackendSandboxSettings(
    int CpuQuotaPercent = 200,
    string MemoryLimitBytes = "4G",
    int TaskLimit = 64,
    int DiagnosticTimeoutSeconds = 20,
    int WorkerTimeoutSeconds = 60);

/// <summary>Stores the local model directories and download limits in application settings.</summary>
public sealed record ModelLibrarySettings(
    IReadOnlyList<string>? Directories = null,
    int SearchLimit = 20,
    int MaxParallelDownloads = 3,
    int MaxParallelFileDownloads = 2,
    string? HuggingFaceToken = null);

/// <summary>Configures the inference deadline formula for one backend family.</summary>
public sealed record InferenceTimeoutSettings(
    string Backend,
    double BaseSeconds = 120,
    double SecondsPerTool = 1,
    double SecondsPerPrefillToken = .01);

public sealed record Model(
    Guid Id,
    string Name,
    string Path,
    long SizeInBytes,
    DateTime LastWriteTimeUtc,
    Guid? ConfigurationId = null,
    IReadOnlyList<string>? Files = null);

public sealed record ModelConfiguration(
    Guid Id,
    string Name,
    string? Description,
    string ModelPath,
    bool IsDefault,
    int SchemaVersion,
    string ConfigurationJson,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    ConfigurationBackend Backend = ConfigurationBackend.Llama,
    InferenceTimeoutSettings? InferenceTimeout = null,
    bool AutoLaunch = true,
    string BackendVariantId = "");

/// <summary>Describes the internal models and persisted configurations available to the application API.</summary>
public sealed record ApplicationModelCatalog(
    IReadOnlyList<Model> Models,
    IReadOnlyList<ModelConfiguration> Configurations);

/// <summary>Selects an internal model and its persisted backend configuration for loading.</summary>
public sealed record ApplicationModelLoadRequest(
    Guid ModelId,
    Guid ConfigurationId);

/// <summary>Describes the prerequisite checks for one inference backend.</summary>
public sealed record BackendPrerequisiteDiagnostics(
    ConfigurationBackend Backend,
    string BackendName,
    bool IsReady,
    IReadOnlyList<BackendPrerequisiteCheck> Checks,
    string? Error = null,
    IReadOnlyList<BackendAcceleratorDevice>? AvailableDevices = null);

/// <summary>Describes one accelerator reported by a backend runtime.</summary>
public record BackendAcceleratorDevice(
    string Route,
    string Label,
    string Vendor,
    string Driver);

public sealed record Device(
    string Route,
    string Label,
    string Vendor,
    string Driver,
    double Priority = 0)
    : BackendAcceleratorDevice(Route, Label, Vendor, Driver);

/// <summary>Describes one bounded diagnostic operation executed by the backend worker.</summary>
public sealed record BackendWorkerRequest(
    string Operation,
    ConfigurationBackend Backend = ConfigurationBackend.Llama,
    string? ApplicationDirectory = null,
    int TimeoutSeconds = 20,
    IReadOnlyList<string>? Devices = null,
    string? BackendVariantId = null);

/// <summary>Contains the result returned by one isolated backend worker process.</summary>
public sealed record BackendWorkerResponse(
    bool Succeeded,
    BackendPrerequisiteDiagnostics? Prerequisites = null,
    OpenVinoDiagnosticsDto? OpenVino = null,
    string? Error = null,
    IReadOnlyList<BackendAcceleratorDevice>? Devices = null,
    string? LoadLog = null);

/// <summary>Represents one server-owned Vulkan device-discovery log.</summary>
public sealed record VulkanLogStatus(
    Guid Id,
    string LoadLog,
    bool IsLoading,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

/// <summary>Describes one backend prerequisite and whether it can be repaired.</summary>
public sealed record BackendPrerequisiteCheck(
    string Id,
    string Name,
    bool IsAvailable,
    string Detail,
    bool CanSolve,
    bool IsOptional = false);

/// <summary>Contains the cached prerequisite state for all known backend/vendor routes.</summary>
public sealed record BackendRequirementState(
    IReadOnlyList<BackendRequirementSnapshot> Entries,
    DateTimeOffset UpdatedAtUtc,
    bool IsRefreshing = false);

/// <summary>Contains prerequisite diagnostics for one backend and vendor route.</summary>
public sealed record BackendRequirementSnapshot(
    ConfigurationBackend Backend,
    string Vendor,
    IReadOnlyList<string> Devices,
    BackendPrerequisiteDiagnostics Diagnostics,
    string BackendId = "",
    OpenVinoDiagnosticsDto? OpenVinoDiagnostics = null);

/// <summary>Contains the result and output of a backend preparation action.</summary>
public sealed record BackendPrerequisiteSolveResult(
    bool Succeeded,
    string Message,
    string Output);

public sealed record LoadModelRequest(
    string ModelPath,
    string Backend,
    int GpuLayerCount,
    uint ContextSize,
    IReadOnlyDictionary<string, float> VulkanDeviceWeights,
    LlamaAdvancedSettings? AdvancedSettings,
    string? MmprojPath = null,
    IReadOnlyList<string>? Devices = null,
    IReadOnlyList<string>? ModelFiles = null)
{
    [JsonIgnore]
    public LlamaAdvancedSettings Advanced { get; } = AdvancedSettings ?? new();
}

public sealed record ChatRequest(IReadOnlyList<ChatMessageRequest> Messages, string? SystemPrompt = null);

public sealed record ChatMessageRequest(string Role, string Content);

public sealed record ChatMessage(
    string Role,
    string Content,
    IReadOnlyList<ChatImage>? Images = null,
    IReadOnlyList<ChatMessageContentPart>? ContentParts = null,
    IReadOnlyList<OpenAiToolCall>? ToolCalls = null,
    string? ToolCallId = null);

/// <summary>Contains decoded image data attached to a chat message.</summary>
public sealed record ChatImage(string MediaType, byte[] Data);

/// <summary>Describes one text or image part in a normalized chat message.</summary>
public sealed record ChatMessageContentPart(string? Text = null, int? ImageIndex = null);

/// <summary>Contains sampling and stopping options shared by every local inference backend.</summary>
public sealed record ChatGenerationOptions(
    int MaxTokens = 128,
    float Temperature = .7f,
    float TopP = .9f,
    int TopK = 50,
    float MinP = .1f,
    float RepetitionPenalty = 1f,
    float FrequencyPenalty = 0,
    float PresencePenalty = 0,
    int PenaltyCount = 64,
    int? Seed = null,
    IReadOnlyList<string>? StopSequences = null,
    string? ReasoningEffort = null,
    IReadOnlyList<OpenAiToolDefinition>? Tools = null,
    JsonElement? ToolChoice = null,
    string? StructuredOutputJsonSchema = null);

/// <summary>Contains normalized text, usage, timing, and tool-call data returned by a backend.</summary>
public sealed record GenerationResult(
    string Text,
    int TokenCount,
    TimeSpan Duration,
    double TokensPerSecond,
    int? PromptTokenCount = null,
    string FinishReason = "stop",
    IReadOnlyList<OpenAiToolCall>? ToolCalls = null,
    double? TimeToFirstTokenMs = null,
    double? PrefillDurationMs = null,
    double? DecodeDurationMs = null);

public sealed record ChatResponse(string Content);

public sealed record OpenAiChatRequest(
    string? Model,
    IReadOnlyList<OpenAiChatMessage>? Messages,
    bool Stream = false)
{
    [JsonPropertyName("max_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxTokens { get; init; }

    [JsonPropertyName("max_completion_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxCompletionTokens { get; init; }

    [JsonPropertyName("temperature")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Temperature { get; init; }

    [JsonPropertyName("top_p")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? TopP { get; init; }

    [JsonPropertyName("top_k")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TopK { get; init; }

    [JsonPropertyName("min_p")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? MinP { get; init; }

    [JsonPropertyName("repetition_penalty")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? RepetitionPenalty { get; init; }

    [JsonPropertyName("frequency_penalty")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? FrequencyPenalty { get; init; }

    [JsonPropertyName("presence_penalty")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? PresencePenalty { get; init; }

    [JsonPropertyName("seed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Seed { get; init; }

    [JsonPropertyName("stop")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Stop { get; init; }

    [JsonPropertyName("tools")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<OpenAiToolDefinition>? Tools { get; init; }

    [JsonPropertyName("tool_choice")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? ToolChoice { get; init; }

    [JsonPropertyName("stream_options")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OpenAiStreamOptions? StreamOptions { get; init; }

    /// <summary>Requests constrained JSON-object output; currently supported by vLLM backends.</summary>
    [JsonPropertyName("response_format")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? ResponseFormat { get; init; }

    [JsonPropertyName("reasoning_effort")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningEffort { get; init; }

    /// <summary>Selects a published Esi.AI workflow for request routing.</summary>
    [JsonPropertyName("esi_workflow")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EsiWorkflow { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>Contains one normalized OpenAI chat request ready for a local backend adapter.</summary>
public sealed record OpenAiBackendChatRequest(
    string Backend,
    string Model,
    string? ModelPath,
    IReadOnlyList<OpenAiChatMessage> StructuredMessages,
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<OpenAiToolDefinition>? Tools,
    ChatGenerationOptions Options,
    InferenceTimeoutSettings? InferenceTimeout = null,
    string BackendVariantId = "");

public sealed record OpenAiChatMessage(
    string Role,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Content = null,
    [property: JsonPropertyName("tool_calls")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<OpenAiToolCall>? ToolCalls = null,
    [property: JsonPropertyName("tool_call_id")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ToolCallId = null);

public sealed record OpenAiToolDefinition(
    string Type,
    OpenAiToolFunction Function);

public sealed record OpenAiToolFunction(
    string Name,
    string? Description = null,
    JsonElement? Parameters = null);

public sealed record OpenAiStreamOptions(
    [property: JsonPropertyName("include_usage")] bool IncludeUsage = false);

public sealed record OpenAiToolCall(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("function")] OpenAiToolCallFunction Function);

public sealed record OpenAiToolCallFunction(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("arguments")] string Arguments);

public sealed record OpenAiModelListResponse(string Object, IReadOnlyList<OpenAiModel> Data);

/// <summary>Describes the capabilities supported by an individual language model.</summary>
public sealed record ModelCapabilities(
    bool ToolCalling = false,
    bool ImageInput = false,
    bool AgentMode = false,
    bool Thinking = false);

public sealed record OpenAiModel(
    string Id,
    string Object,
    long Created,
    [property: JsonPropertyName("owned_by")] string OwnedBy,
    string? Name = null,
    ModelCapabilities? Capabilities = null,
    bool Loaded = false,
    Guid? ConfigurationId = null,
    ConfigurationBackend? ConfigurationBackend = null,
    bool AutoLaunch = true)
{
    /// <summary>Gets the configured or active context length in tokens, when known.</summary>
    [JsonPropertyName("context_length")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? ContextLength { get; init; }

    /// <summary>Gets the effective maximum input token count advertised to API clients.</summary>
    [JsonPropertyName("max_input_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? MaxInputTokens { get; init; }

    /// <summary>Gets the configured maximum output token count advertised to API clients.</summary>
    [JsonPropertyName("max_output_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? MaxOutputTokens { get; init; }
}

public sealed record OpenAiChatCompletionResponse(
    string Id,
    string Object,
    long Created,
    string Model,
    IReadOnlyList<OpenAiChatCompletionChoice> Choices,
    OpenAiUsage? Usage = null);

public sealed record OpenAiChatCompletionChoice(
    int Index,
    OpenAiChatMessage Message,
    [property: JsonPropertyName("finish_reason")] string FinishReason);

public sealed record OpenAiChatCompletionChunk(
    string Id,
    string Object,
    long Created,
    string Model,
    IReadOnlyList<OpenAiChatCompletionChunkChoice> Choices,
    OpenAiUsage? Usage = null);

public sealed record OpenAiChatCompletionChunkChoice(
    int Index,
    OpenAiChatCompletionDelta Delta,
    [property: JsonPropertyName("finish_reason")] string? FinishReason);

public sealed record OpenAiChatCompletionDelta(
    string? Role = null,
    string? Content = null,
    [property: JsonPropertyName("tool_calls")] IReadOnlyList<OpenAiToolCallDelta>? ToolCalls = null);

public sealed record OpenAiToolCallDelta(
    int Index,
    string? Id = null,
    string? Type = null,
    OpenAiToolCallFunctionDelta? Function = null);

public sealed record OpenAiToolCallFunctionDelta(
    string? Name = null,
    string? Arguments = null);

public sealed record OpenAiUsage(
    [property: JsonPropertyName("prompt_tokens")] int? PromptTokens = null,
    [property: JsonPropertyName("completion_tokens")] int? CompletionTokens = null,
    [property: JsonPropertyName("total_tokens")] int? TotalTokens = null,
    [property: JsonPropertyName("tokens_per_second")] double? TokensPerSecond = null,
    [property: JsonPropertyName("time_to_first_token_ms")] double? TimeToFirstTokenMs = null,
    [property: JsonPropertyName("prefill_duration_ms")] double? PrefillDurationMs = null,
    [property: JsonPropertyName("decode_duration_ms")] double? DecodeDurationMs = null);

public sealed record OpenAiErrorResponse(OpenAiError Error);

public sealed record OpenAiError(string Message, string Type);

public sealed record CreateChatRequest(string? Title = null);

public sealed record ChatExchangeRequest(
    string Content,
    string? ModelPath = null,
    string? Backend = null,
    IReadOnlyList<ChatImage>? Images = null,
    IReadOnlyList<ChatMessageContentPart>? ContentParts = null,
    string? BackendVariantId = null,
    string? ResponseLocale = null,
    string? SystemPrompt = null,
    string? VoiceProfileId = null);

public sealed record ChatSummary(Guid Id, string Title, DateTime UpdatedAtUtc, int MessageCount);

public sealed record PersistedChat(Guid Id, string Title, DateTime CreatedAtUtc, DateTime UpdatedAtUtc, IReadOnlyList<PersistedChatMessage> Messages);

public sealed record PersistedChatMessage(string Role, string Content, DateTime CreatedAtUtc, string? ModelPath = null, string? Backend = null, int? TokenCount = null, double? TokensPerSecond = null, double? TimeToFirstTokenMs = null, double? PrefillDurationMs = null, double? DecodeDurationMs = null);

public sealed record ChatStreamUpdate(Guid ChatId, string Delta, bool IsCompleted = false, PersistedChat? Chat = null);

public sealed record ModelDownloadRequest(string ModelId, string? FileName = null, string Library = "gguf");

public sealed record ModelDownloadOption(string FileName, int FileCount, long? SizeInBytes = null)
{
    public string Label
    {
        get
        {
            var parts = new List<string> { string.IsNullOrWhiteSpace(FileName) ? "Repository" : FileName };
            if (FileCount > 1)
                parts.Add($"{FileCount} Dateien");
            if (SizeInBytes is long size)
                parts.Add(FormatSize(size));
            return string.Join(" · ", parts);
        }
    }

    private static string FormatSize(long size)
    {
        const double unit = 1024;
        var value = (double)size;
        var units = new[] { "B", "KiB", "MiB", "GiB", "TiB" };
        var index = 0;
        while (value >= unit && index < units.Length - 1)
        {
            value /= unit;
            index++;
        }

        return $"{value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} {units[index]}";
    }
}

public sealed record HuggingFaceSearchRequest(
    string Query,
    IReadOnlyList<string>? Libraries = null,
    IReadOnlyList<string>? Tasks = null,
    IReadOnlyList<string>? ParameterRanges = null,
    IReadOnlyList<string>? Languages = null,
    IReadOnlyList<string>? Licenses = null,
    IReadOnlyList<string>? Hardware = null,
    IReadOnlyList<string>? Filters = null,
    IReadOnlyList<string>? Apps = null,
    IReadOnlyList<string>? InferenceProviders = null,
    bool BaseOnly = false,
    bool InferenceAvailable = false,
    string Sort = "downloads",
    int? VramBudgetGiB = null,
    uint? ContextLength = null);

public sealed record SelectModelRequest(string Path);

public sealed record LlamaAdvancedSettings(
    uint SeqMax = 1,
    uint RecurrentRollbackSnapshots = 0,
    bool UseMemorymap = true,
    bool UseDirectIO = false,
    bool UseMemoryLock = false,
    int? Threads = null,
    int? BatchThreads = null,
    uint BatchSize = 512,
    uint UBatchSize = 512,
    bool Embeddings = false,
    bool NoKqvOffload = false,
    bool? FlashAttention = null,
    bool VocabOnly = false,
    bool? OpOffload = null,
    bool? SwaFull = null,
    bool? KVUnified = null,
    float? RopeFrequencyBase = null,
    float? RopeFrequencyScale = null,
    float? YarnExtrapolationFactor = null,
    float? YarnAttentionFactor = null,
    float? YarnBetaFast = null,
    float? YarnBetaSlow = null,
    uint? YarnOriginalContext = null,
    string ContextType = "Default",
    string? TypeK = null,
    string? TypeV = null,
    string PoolingType = "Unspecified",
    string AttentionType = "Unspecified",
    string? YarnScalingType = null,
    bool CheckTensors = false,
    float Temperature = .75f,
    int TopK = 40,
    float TopP = .9f,
    float MinP = .1f,
    float RepeatPenalty = 1f,
    float FrequencyPenalty = 0,
    float PresencePenalty = 0,
    int PenaltyCount = 64,
    int MaxTokens = -1,
    int TokensKeep = 0,
    uint Seed = 0,
    bool DecodeSpecialTokens = false,
    bool LoadMtp = false,
    ulong MoeCacheSize = 0,
    float MoeCacheCpuShare = 0,
    IReadOnlyList<LlamaTensorBufferOverride>? TensorBufferOverrides = null);

/// <summary>Maps a llama.cpp tensor name pattern to a CPU or accelerator buffer.</summary>
public sealed record LlamaTensorBufferOverride(string Pattern, string BufferType);

public sealed record OpenVinoDeviceSetting(bool Enabled, float Weight);

public sealed record BackendDeviceSetting(bool Enabled, float Weight);

public sealed record OpenVinoLoadRequest(
    string ModelPath,
    string Device,
    string CacheDirectory = "",
    int MaxNewTokens = 128,
    float Temperature = .7f,
    float TopP = .9f,
    bool DoSample = true,
    OpenVinoNpuSettings? Npu = null,
    int TopK = 50,
    float RepetitionPenalty = 1.2f,
    IReadOnlyDictionary<string, OpenVinoDeviceSetting>? Devices = null);

/// <summary>Stores typed runtime environment options for the vLLM Intel XPU container.</summary>
public sealed record VllmXpuRuntimeSettings(
    string OneApiDeviceSelector = "level_zero:gpu",
    string ZeFlatDeviceHierarchy = "COMPOSITE",
    string PyTorchAllocatorConfig = "expandable_segments:True",
    string CclZeIpcExchange = "sockets",
    string CclAtlTransport = "ofi",
    string FiProvider = "tcp",
    string WorkerMultiprocessMethod = "spawn");

/// <summary>Configures the upstream Strata Docker image and its OpenAI-compatible API.</summary>
public sealed record StrataLoadRequest(
    string ModelPath,
    string? Preset = null,
    string Family = "qwen",
    string Model = "IQ3_XXS",
    string Backend = "intel",
    string? DataDir = null,
    string? ContainerDataDirectory = null,
    uint ContextSize = 262144,
    string Kv = "int8",
    int ParallelRequests = 1,
    string Drafting = "auto",
    string DraftVocab = "",
    string Vision = "off",
    string Loop = "off",
    string Gpu = "",
    string GpuRoles = "",
    string Tune = "skip",
    bool TuneAllowSmall = false,
    bool Retune = false,
    IReadOnlyList<string>? SetValues = null,
    TimeSpan? StartupTimeout = null);

/// <summary>Stores the snapshot and request settings for the Intel Arc Inference Server.</summary>
public sealed record IaisLoadRequest(
    string ModelPath,
    ConfigurationBackend Backend = ConfigurationBackend.Iais,
    uint MaxModelLength = 131072,
    int ParallelRequests = 1,
    string SpeculativeDecoding = "auto",
    string? DraftModel = null,
    bool PrefixSplitLast = true,
    TimeSpan? StartupTimeout = null);

/// <summary>Stores model and speculative settings for the B-Line Intel Docker runtime.</summary>
public sealed record BlineLoadRequest(
    string ModelPath,
    ConfigurationBackend Backend = ConfigurationBackend.Bline,
    uint MaxModelLength = 131072,
    int TensorParallelSize = 1,
    int Slots = 4,
    string KvCacheType = "int4",
    bool EnableDflash = false,
    string? DraftModelPath = null,
    bool CopyLookup = false,
    bool VisionEnabled = false,
    string? VisionModelPath = null,
    TimeSpan? StartupTimeout = null);

/// <summary>Stores engine options and optional token budgets for the vLLM Docker runtime.</summary>
/// <param name="MaxInputTokens">The configured input token cap; null uses a context-aware default.</param>
/// <param name="MaxOutputTokens">The configured output token cap; null uses a context-aware default.</param>
public sealed record VllmLoadRequest(
    string ModelPath,
    ConfigurationBackend Backend,
    int? GpuMemoryUtilization = null,
    uint MaxModelLength = 2048,
    int TensorParallelSize = 1,
    bool TrustRemoteCode = true,
    TimeSpan? StartupTimeout = null,
    bool EnforceEager = false,
    string Device = "cuda:0",
    IReadOnlyList<string>? Devices = null,
    string Quantization = "",
    string DType = "",
    string KvCacheDType = "",
    string SpeculativeConfigJson = "",
    uint MaxNumSeqs = 0,
    uint MaxNumBatchedTokens = 0,
    bool EnablePrefixCaching = false,
    bool EnableXpuGraph = false,
    bool EnableBf16MtpDraft = false,
    VllmXpuRuntimeSettings? XpuRuntimeSettings = null,
    uint? MaxInputTokens = null,
    uint? MaxOutputTokens = null,
    string? CacheDirectory = null,
    string ToolCallParser = "hermes",
    bool SupportsImageInput = false,
    string SafetensorsLoadStrategy = "",
    bool LanguageModelOnly = false,
    bool EnableChunkedPrefill = false,
    string CompilationConfigJson = "");

/// <summary>Identifies one loaded model and its backend for an application API unload operation.</summary>
public sealed record ApplicationModelUnloadRequest(
    string ModelPath,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ConfigurationBackend Backend,
    string BackendVariantId = "");

public sealed record OpenVinoNpuSettings(
    int MaxPromptLength = 1024,
    int MinResponseLength = 128,
    string PrefillHint = "DYNAMIC",
    string GenerateHint = "FAST_COMPILE");

public sealed record OpenVinoLoadResultDto(bool Succeeded, string Message, string Device);

public sealed record OpenVinoModelStatusDto(
    string? ModelPath,
    string? Device,
    bool IsModelLoaded,
    ulong ModelSizeInBytes,
    string LoadLog);

public sealed record ModelLoadStatus(
    string? ModelPath,
    string Backend,
    int GpuLayerCount,
    uint ContextSize,
    ulong ModelSizeInBytes,
    int FoundGpuCount,
    IReadOnlyList<DeviceStatus> Devices,
    double? CpuModelBufferMiB,
    string LoadLog,
    IReadOnlyDictionary<string, float> VulkanDeviceWeights,
    bool IsModelLoaded,
    IReadOnlyList<LoadedModelStatus> LoadedModels,
    string BackendVariantId = "");

public sealed record DeviceStatus(
    string DeviceId,
    string? DeviceCaption,
    int AssignedLayerCount,
    double? ModelBufferMiB,
    string? Vendor = null,
    string? Driver = null,
    double? MemoryCapacityMiB = null)
{
    public string Name => DeviceId;

    public string? Description => DeviceCaption;
}

public sealed record LoadedModelStatus(
    string ModelPath,
    ConfigurationBackend Backend,
    string Runtime,
    int GpuLayerCount,
    uint ContextSize,
    ulong ModelSizeInBytes,
    IReadOnlyList<DeviceStatus> Devices,
    double? CpuModelBufferMiB,
    string LoadLog = "",
    bool IsLoading = false,
    bool IsModelLoaded = true,
    string BackendVariantId = "");
