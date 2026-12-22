using System.Text.Json;
using Esi.AI.Models;

namespace Esi.AI.Studio.Client.State;

public sealed class PythonState(StrataParameterCollection? strataParameters = null) : IBackendTabConfigurationData
{
    public string ModelPath { get; set; } = string.Empty;
    public string Device { get; set; } = string.Empty;
    public List<string> Devices { get; } = [];
    public IReadOnlyList<string> SelectedDevices => GetDevices();
    public int? GpuMemoryUtilization { get; set; } = 90;
    public int MaxModelLength { get; set; } = 2048;
    public int? MaxInputTokens { get; set; }
    public int? MaxOutputTokens { get; set; }
    public int TensorParallelSize { get; set; } = 1;
    public bool TrustRemoteCode { get; set; } = true;
    public string Quantization { get; set; } = string.Empty;
    public string DType { get; set; } = "float16";
    public string KvCacheDType { get; set; } = "fp8";
    public string SafetensorsLoadStrategy { get; set; } = string.Empty;
    public string CompilationConfigJson { get; set; } = string.Empty;
    public int MtpTokens { get; set; }
    public int MaxNumSeqs { get; set; } = 1;
    public int MaxNumBatchedTokens { get; set; } = 8192;
    public bool EnablePrefixCaching { get; set; } = true;
    public bool LanguageModelOnly { get; set; }
    public bool EnableChunkedPrefill { get; set; }
    public bool EnableXpuGraph { get; set; } = true;
    public bool EnableBf16MtpDraft { get; set; }
    public string OneApiDeviceSelector { get; set; } = "level_zero:gpu";
    public string ZeFlatDeviceHierarchy { get; set; } = "COMPOSITE";
    public string PyTorchAllocatorConfig { get; set; } = "expandable_segments:True";
    public string CclZeIpcExchange { get; set; } = "sockets";
    public string CclAtlTransport { get; set; } = "ofi";
    public string FiProvider { get; set; } = "tcp";
    public string WorkerMultiprocessMethod { get; set; } = "spawn";
    public string ToolCallParser { get; set; } = "hermes";
    public bool SupportsImageInput { get; set; }
    public StrataParameterCollection Strata { get; } = strataParameters ?? new();
    public bool IsDeviceSelected(string device) => Devices.Contains(device, StringComparer.OrdinalIgnoreCase);

    public void Load(StrataLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ModelPath = request.ModelPath;
        Strata.Reset();
        Strata.Set("preset", request.Preset ?? string.Empty);
        Strata.Set("backend", request.Backend);
        Strata.Set("family", request.Family);
        Strata.Set("model", request.Model);
        Strata.Set("dataDir", request.DataDir ?? string.Empty);
        Strata.Set("containerDataDirectory", request.ContainerDataDirectory ?? string.Empty);
        Strata.Set("contextSize", checked((int)Math.Min(int.MaxValue, request.ContextSize)));
        Strata.Set("kv", request.Kv);
        Strata.Set("parallelRequests", request.ParallelRequests);
        Strata.Set("drafting", request.Drafting);
        Strata.Set("draftVocab", request.DraftVocab);
        Strata.Set("loop", request.Loop);
        Strata.Set("vision", request.Vision);
        Strata.Set("gpu", request.Gpu);
        Strata.Set("gpuRoles", request.GpuRoles);
        Strata.Set("tune", request.Tune);
        Strata.Set("tuneAllowSmall", request.TuneAllowSmall);
        Strata.Set("retune", request.Retune);
        Strata.Set("setValues", request.SetValues is null
            ? string.Empty
            : string.Join(Environment.NewLine, request.SetValues));
        SetStrataDeviceRoute();
    }

    public StrataLoadRequest ToStrataRequest(string modelPath)
    {
        var setValues = Strata.Get<string>("setValues")
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
        return new StrataLoadRequest(
            modelPath,
            Preset: string.IsNullOrWhiteSpace(Strata.Get<string>("preset")) ? null : Strata.Get<string>("preset"),
            Family: Strata.Get<string>("family"),
            Model: Strata.Get<string>("model"),
            Backend: Strata.Get<string>("backend"),
            DataDir: string.IsNullOrWhiteSpace(Strata.Get<string>("dataDir")) ? null : Strata.Get<string>("dataDir"),
            ContainerDataDirectory: string.IsNullOrWhiteSpace(Strata.Get<string>("containerDataDirectory"))
                ? null
                : Strata.Get<string>("containerDataDirectory"),
            ContextSize: checked((uint)Math.Max(1, Strata.Get<int>("contextSize"))),
            Kv: Strata.Get<string>("kv"),
            ParallelRequests: Strata.Get<int>("parallelRequests"),
            Drafting: Strata.Get<string>("drafting"),
            DraftVocab: Strata.Get<string>("draftVocab"),
            Vision: Strata.Get<string>("vision"),
            Loop: Strata.Get<string>("loop"),
            Gpu: Strata.Get<string>("gpu"),
            GpuRoles: Strata.Get<string>("gpuRoles"),
            Tune: Strata.Get<string>("tune"),
            TuneAllowSmall: Strata.Get<bool>("tuneAllowSmall"),
            Retune: Strata.Get<bool>("retune"),
            SetValues: setValues.Length == 0 ? null : setValues);
    }

    public void Load(VllmLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ModelPath = request.ModelPath;
        Devices.Clear();
        foreach (var device in request.Devices ?? [])
        {
            if (!string.IsNullOrWhiteSpace(device) && !Devices.Contains(device, StringComparer.OrdinalIgnoreCase))
                Devices.Add(device.Trim());
        }
        if (Devices.Count == 0 && !string.IsNullOrWhiteSpace(request.Device))
            Devices.Add(request.Device.Trim());
        Device = Devices.FirstOrDefault() ?? string.Empty;
        GpuMemoryUtilization = request.GpuMemoryUtilization;
        MaxModelLength = (int)Math.Min(int.MaxValue, request.MaxModelLength);
        TensorParallelSize = request.TensorParallelSize;
        TrustRemoteCode = request.TrustRemoteCode;
        MaxInputTokens = request.MaxInputTokens is > 0 ? (int)Math.Min(int.MaxValue, request.MaxInputTokens.Value) : null;
        MaxOutputTokens = request.MaxOutputTokens is > 0 ? (int)Math.Min(int.MaxValue, request.MaxOutputTokens.Value) : null;
        Quantization = request.Quantization;
        DType = request.DType;
        KvCacheDType = request.KvCacheDType;
        SafetensorsLoadStrategy = request.SafetensorsLoadStrategy;
        MaxNumSeqs = request.MaxNumSeqs > 0 ? (int)Math.Min(int.MaxValue, request.MaxNumSeqs) : MaxNumSeqs;
        MaxNumBatchedTokens = request.MaxNumBatchedTokens > 0 ? (int)Math.Min(int.MaxValue, request.MaxNumBatchedTokens) : MaxNumBatchedTokens;
        MtpTokens = GetMtpTokenCount(request.SpeculativeConfigJson);
        EnablePrefixCaching = request.EnablePrefixCaching;
        LanguageModelOnly = request.LanguageModelOnly;
        EnableChunkedPrefill = request.EnableChunkedPrefill;
        CompilationConfigJson = request.CompilationConfigJson;
        EnableXpuGraph = request.EnableXpuGraph;
        EnableBf16MtpDraft = request.EnableBf16MtpDraft;
        ToolCallParser = request.ToolCallParser;
        SupportsImageInput = request.SupportsImageInput;
        var xpuSettings = request.XpuRuntimeSettings ?? new VllmXpuRuntimeSettings();
        OneApiDeviceSelector = xpuSettings.OneApiDeviceSelector;
        ZeFlatDeviceHierarchy = xpuSettings.ZeFlatDeviceHierarchy;
        PyTorchAllocatorConfig = xpuSettings.PyTorchAllocatorConfig;
        CclZeIpcExchange = xpuSettings.CclZeIpcExchange;
        CclAtlTransport = xpuSettings.CclAtlTransport;
        FiProvider = xpuSettings.FiProvider;
        WorkerMultiprocessMethod = xpuSettings.WorkerMultiprocessMethod;
    }

    public void Load(VllmLoadRequest request, string backendVariantId)
    {
        Load(request);
        var (defaultDevice, devicePrefix) = backendVariantId.ToLowerInvariant() switch
        {
            "vllm.cuda12" => ("cuda:0", "cuda:"),
            "vllm.xpu" => ("xpu:0", "xpu:"),
            _ => ((string?)null, null)
        };
        if (defaultDevice is null || devicePrefix is null || GetDevices().Any(device =>
                device.StartsWith(devicePrefix, StringComparison.OrdinalIgnoreCase)))
            return;

        Devices.Clear();
        Devices.Add(defaultDevice);
        Device = defaultDevice;
    }

    public VllmLoadRequest ToRequest(ConfigurationBackend backend, string? backendVariantId = null)
    {
        var variantId = backendVariantId ??
            (Device.StartsWith("xpu:", StringComparison.OrdinalIgnoreCase) ? "vllm.xpu" : "vllm.cuda12");
        var isXpu = backend == ConfigurationBackend.Vllm &&
            string.Equals(variantId, "vllm.xpu", StringComparison.OrdinalIgnoreCase);
        return new VllmLoadRequest(
            ModelPath,
            backend,
            GpuMemoryUtilization,
            (uint)Math.Max(1, MaxModelLength),
            Math.Max(1, TensorParallelSize),
            TrustRemoteCode,
            EnforceEager: !isXpu || !EnableXpuGraph && string.IsNullOrWhiteSpace(CompilationConfigJson),
            Device: GetDevices().FirstOrDefault() ?? Device,
            Devices: GetDevices(),
            Quantization: Quantization,
            DType: DType,
            KvCacheDType: KvCacheDType,
            SpeculativeConfigJson: MtpTokens > 0
                ? $"{{\"method\":\"qwen3_5_mtp\",\"num_speculative_tokens\":{MtpTokens}}}"
                : string.Empty,
            MaxNumSeqs: (uint)Math.Max(0, MaxNumSeqs),
            MaxNumBatchedTokens: (uint)Math.Max(0, MaxNumBatchedTokens),
            EnablePrefixCaching: EnablePrefixCaching,
            EnableXpuGraph: isXpu && EnableXpuGraph,
            EnableBf16MtpDraft: isXpu && EnableBf16MtpDraft,
            XpuRuntimeSettings: isXpu
                ? new VllmXpuRuntimeSettings(
                    OneApiDeviceSelector,
                    ZeFlatDeviceHierarchy,
                    PyTorchAllocatorConfig,
                    CclZeIpcExchange,
                    CclAtlTransport,
                    FiProvider,
                    WorkerMultiprocessMethod)
                : null,
            MaxInputTokens: GetOptionalTokenLimit(MaxInputTokens, nameof(MaxInputTokens)),
            MaxOutputTokens: GetOptionalTokenLimit(MaxOutputTokens, nameof(MaxOutputTokens)),
            ToolCallParser: ToolCallParser,
            SupportsImageInput: SupportsImageInput,
            SafetensorsLoadStrategy: SafetensorsLoadStrategy,
            LanguageModelOnly: isXpu && LanguageModelOnly,
            EnableChunkedPrefill: isXpu && EnableChunkedPrefill,
            CompilationConfigJson: isXpu ? CompilationConfigJson : string.Empty);
    }

    public void Reset()
    {
        Device = string.Empty;
        Devices.Clear();
        GpuMemoryUtilization = 90;
        MaxModelLength = 2048;
        MaxInputTokens = null;
        MaxOutputTokens = null;
        TensorParallelSize = 1;
        TrustRemoteCode = true;
        Quantization = string.Empty;
        DType = "float16";
        KvCacheDType = "fp8";
        SafetensorsLoadStrategy = string.Empty;
        CompilationConfigJson = string.Empty;
        MtpTokens = 0;
        MaxNumSeqs = 1;
        MaxNumBatchedTokens = 8192;
        EnablePrefixCaching = true;
        LanguageModelOnly = false;
        EnableChunkedPrefill = false;
        EnableXpuGraph = true;
        EnableBf16MtpDraft = false;
        ToolCallParser = "hermes";
        SupportsImageInput = false;
        OneApiDeviceSelector = "level_zero:gpu";
        ZeFlatDeviceHierarchy = "COMPOSITE";
        PyTorchAllocatorConfig = "expandable_segments:True";
        CclZeIpcExchange = "sockets";
        CclAtlTransport = "ofi";
        FiProvider = "tcp";
        WorkerMultiprocessMethod = "spawn";
        Strata.Reset();
    }

    private void SetStrataDeviceRoute()
    {
        var routePrefix = string.Equals(Strata.Get<string>("backend"), "nvidia", StringComparison.OrdinalIgnoreCase)
            ? "cuda"
            : "xpu";
        var indices = Strata.Get<string>("gpu")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(value => int.TryParse(value, out var index) && index >= 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var routes = indices.Length == 0
            ? [$"{routePrefix}:0"]
            : indices.Select(index => $"{routePrefix}:{index}").ToArray();
        Devices.Clear();
        Devices.AddRange(routes);
        Device = routes[0];
    }

    private IReadOnlyList<string> GetDevices() =>
        Devices.Where(device => !string.IsNullOrWhiteSpace(device))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static uint? GetOptionalTokenLimit(int? value, string parameterName)
    {
        if (value is null)
            return null;
        if (value <= 0)
            throw new ArgumentOutOfRangeException(parameterName, "A configured token limit must be greater than zero.");
        return (uint)value.Value;
    }

    private static int GetMtpTokenCount(string speculativeConfigJson)
    {
        if (string.IsNullOrWhiteSpace(speculativeConfigJson))
            return 0;

        using var configuration = JsonDocument.Parse(speculativeConfigJson);
        return configuration.RootElement.TryGetProperty("num_speculative_tokens", out var tokenCount) &&
            tokenCount.TryGetInt32(out var count) && count > 0
                ? count
                : 0;
    }
}
