using Esi.AI.Models;

namespace Esi.AI.Studio.Client.State;

/// <summary>Identifies the selectable backend configuration tab.</summary>
public enum BackendTab
{
    /// <summary>LLama Vulkan backend.</summary>
    LlamaVulkan,
    /// <summary>LLama CUDA 12 backend.</summary>
    LlamaCuda12,
    /// <summary>LLama SYCL backend.</summary>
    LlamaSycl,
    /// <summary>OpenVINO backend.</summary>
    OpenVino,
    /// <summary>vLLM CUDA 12 backend.</summary>
    VllmCuda12,
    /// <summary>Retained enum compatibility value; Intel vLLM XPU is not registered.</summary>
    VllmXpu,
    /// <summary>Strata GPU backend.</summary>
    StrataIntel,
    /// <summary>Strata NVIDIA/CUDA backend.</summary>
    StrataNvidia,
    /// <summary>Intel Arc Inference Server backend.</summary>
    Iais,
    /// <summary>B-Line SYCL/XMX backend.</summary>
    Bline
}

/// <summary>Single root state for the backends page.</summary>
public sealed class BackendPageState
{
    /// <summary>Creates the single backend-state aggregate and shares the Strata collection with Python state.</summary>
    public BackendPageState()
    {
        Parameters[BackendTab.StrataIntel] = new StrataParameterCollection();
        Parameters[BackendTab.StrataNvidia] = new StrataParameterCollection();
        Parameters[BackendTab.Iais] = new BackendParameterCollection();
        Parameters[BackendTab.Bline] = new BackendParameterCollection();
        Python = new PythonState(GetParameters<StrataParameterCollection>(BackendTab.StrataIntel));
    }

    /// <summary>Gets the parameter collection shared by every backend tab.</summary>
    public Dictionary<BackendTab, BackendParameterCollection> Parameters { get; } = [];

    /// <summary>Resolves a backend family and persisted runtime variant ID to its selectable tab.</summary>
    public static BackendTab ResolveBackendTab(ConfigurationBackend backend, string? backendVariantId)
    {
        var variantId = backendVariantId?.Trim().ToLowerInvariant();
        return (backend, variantId) switch
        {
            (ConfigurationBackend.Llama, "cuda" or "cuda12" or "llama.cuda12") => BackendTab.LlamaCuda12,
            (ConfigurationBackend.Llama, "sycl" or "sycl16" or "xpu" or "llama.sycl") => BackendTab.LlamaSycl,
            (ConfigurationBackend.Llama, "vulkan" or "llama.vulkan") => BackendTab.LlamaVulkan,
            (ConfigurationBackend.OpenVino, "openvino") => BackendTab.OpenVino,
            (ConfigurationBackend.Vllm, "vllm.cuda12") => BackendTab.VllmCuda12,
            (ConfigurationBackend.Strata, "strata.intel") => BackendTab.StrataIntel,
            (ConfigurationBackend.Strata, "strata.nvidia") => BackendTab.StrataNvidia,
            (ConfigurationBackend.Iais, "iais") => BackendTab.Iais,
            (ConfigurationBackend.Bline, "bline") => BackendTab.Bline,
            _ => throw new ArgumentException(
                $"Backend variant '{backendVariantId}' is not supported for '{backend}'.", nameof(backendVariantId))
        };
    }

    /// <summary>Maps the LLama backend name stored in model settings to its tab.</summary>
    public static BackendTab ResolveLlamaBackendName(string? backend) => backend?.Trim().ToLowerInvariant() switch
    {
        "cuda" or "cuda12" or "llama.cuda12" => BackendTab.LlamaCuda12,
        "sycl" or "sycl16" or "xpu" or "llama.sycl" => BackendTab.LlamaSycl,
        "vulkan" or "llama.vulkan" => BackendTab.LlamaVulkan,
        _ => BackendTab.LlamaVulkan
    };

    public BackendTab ActiveBackend { get; set; } = BackendTab.LlamaVulkan;
    public BackendTabPreferencesSnapshot? TabPreferences { get; set; }
    public Dictionary<BackendTab, Guid> SelectedProfileIds { get; set; } = [];
    public LlamaState Llama { get; set; } = new();
    public OpenVinoState OpenVino { get; set; } = new();
    public PythonState Python { get; private set; }
    public ProfileState Profiles { get; set; } = new();
    public LoadingState Loading { get; set; } = new();
    public RequirementsState Requirements { get; set; } = new();

    /// <summary>Gets the parameter collection for one backend tab.</summary>
    public T GetParameters<T>(BackendTab tab) where T : BackendParameterCollection
    {
        if (Parameters.TryGetValue(tab, out var collection) && collection is T typed)
            return typed;
        throw new InvalidOperationException($"Backend '{tab}' has no '{typeof(T).Name}' parameter collection.");
    }

    /// <summary>Stores the selected configuration for the active tab and its per-tab history.</summary>
    public void SelectProfile(BackendTab backend, Guid? profileId)
    {
        if (profileId is Guid selectedId)
            SelectedProfileIds[backend] = selectedId;
        else
            SelectedProfileIds.Remove(backend);
    }
}

/// <summary>Identifies the editor used for a backend configuration parameter.</summary>
public enum BackendParameterKind
{
    Text,
    Integer,
    Boolean,
    Select
}

/// <summary>Describes one generic backend configuration parameter.</summary>
public sealed record BackendParameterDefinition(
    string Key,
    string Label,
    BackendParameterKind Kind,
    object? DefaultValue,
    IReadOnlyList<(string Value, string Label)>? Options = null,
    int? MinimumValue = null);

/// <summary>Stores backend configuration values without adding one state property per parameter.</summary>
public class BackendParameterCollection
{
    private readonly Dictionary<string, object?> values = new(StringComparer.Ordinal);

    /// <summary>Creates an empty collection of backend parameters.</summary>
    public BackendParameterCollection(IEnumerable<BackendParameterDefinition>? definitions = null)
    {
        Definitions = definitions?.ToArray() ?? [];
        Reset();
    }

    /// <summary>Gets the stable parameter definitions in display order.</summary>
    public IReadOnlyList<BackendParameterDefinition> Definitions { get; }

    /// <summary>Gets a typed parameter value.</summary>
    public T Get<T>(string key)
    {
        if (!values.TryGetValue(key, out var value) || value is null)
            return default!;
        if (value is T typed)
            return typed;

        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Gets the raw value used by generic input controls.</summary>
    public object? GetValue(string key) => values.TryGetValue(key, out var value) ? value : null;

    /// <summary>Sets a parameter by key.</summary>
    public void Set(string key, object? value)
    {
        if (Definitions.All(definition => !string.Equals(definition.Key, key, StringComparison.Ordinal)))
            throw new ArgumentException($"Backend parameter '{key}' is not registered.", nameof(key));
        values[key] = value;
    }

    /// <summary>Parses and stores a generic browser input value.</summary>
    public void SetFromInput(BackendParameterDefinition definition, object? input)
    {
        ArgumentNullException.ThrowIfNull(definition);
        object? value = definition.Kind switch
        {
            BackendParameterKind.Boolean => input is bool boolean && boolean,
            BackendParameterKind.Integer => ParseInteger(definition, input),
            _ => input?.ToString() ?? string.Empty
        };
        values[definition.Key] = value;
    }

    /// <summary>Restores all values to their registered defaults.</summary>
    public void Reset()
    {
        values.Clear();
        foreach (var definition in Definitions)
            values[definition.Key] = definition.DefaultValue;
    }

    private static int? ParseInteger(BackendParameterDefinition definition, object? input)
    {
        var text = input?.ToString();
        if (string.IsNullOrWhiteSpace(text))
        {
            if (definition.MinimumValue is not null)
                throw new ArgumentException($"{definition.Label} is required.", definition.Key);
            return null;
        }

        if (!int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value))
            throw new ArgumentException($"{definition.Label} must be a whole number.", definition.Key);
        if (definition.MinimumValue is int minimumValue && value < minimumValue)
            throw new ArgumentOutOfRangeException(definition.Key, value, $"{definition.Label} must be at least {minimumValue}.");

        return value;
    }
}

/// <summary>Stores Strata Docker environment settings through one parameter collection.</summary>
public sealed class StrataParameterCollection : BackendParameterCollection
{
    private static readonly BackendParameterDefinition[] ParameterDefinitions =
    [
        new("preset", "Preset", BackendParameterKind.Text, string.Empty),
        new("backend", "Compute backend", BackendParameterKind.Select, "intel",
            [("intel", "Intel / SYCL"), ("nvidia", "NVIDIA / CUDA")]),
        new("family", "Model family", BackendParameterKind.Text, "qwen"),
        new("model", "Model/build name", BackendParameterKind.Text, "IQ3_XXS"),
        new("dataDir", "Data directory", BackendParameterKind.Text, string.Empty),
        new("containerDataDirectory", "Container state directory", BackendParameterKind.Text, string.Empty),
        new("contextSize", "Context size", BackendParameterKind.Integer, 262144, MinimumValue: 131072),
        new("kv", "KV cache format", BackendParameterKind.Select, "int8",
            [("int8", "int8"), ("q4_0", "q4_0"), ("k8v4", "k8v4"), ("fp16", "fp16")]),
        new("parallelRequests", "Parallel requests", BackendParameterKind.Integer, 1),
        new("drafting", "Drafting strategy", BackendParameterKind.Select, "auto",
            [("off", "Off"), ("auto", "Auto"), ("mtp", "MTP"), ("dflash2", "DFlash2")]),
        new("draftVocab", "Draft vocabulary", BackendParameterKind.Select, string.Empty,
            [("", "Automatic"), ("cjk", "CJK"), ("en", "English/code"), ("cyrillic", "Cyrillic"), ("fr", "French"), ("latin", "Latin"), ("arabic", "Arabic")]),
        new("loop", "Loop", BackendParameterKind.Select, "off",
            [("off", "Off"), ("on", "On")]),
        new("vision", "Vision", BackendParameterKind.Select, "off",
            [("off", "Off"), ("on", "On"), ("gpu", "GPU"), ("cpu", "CPU")]),
        new("gpu", "GPU list", BackendParameterKind.Text, string.Empty),
        new("gpuRoles", "GPU roles", BackendParameterKind.Text, string.Empty),
        new("tune", "Tuning", BackendParameterKind.Select, "skip",
            [("skip", "Skip"), ("quick", "Quick"), ("thorough", "Thorough")]),
        new("tuneAllowSmall", "Allow small tuning changes", BackendParameterKind.Boolean, false),
        new("retune", "Retune even when tuning is cached", BackendParameterKind.Boolean, false),
        new("setValues", "Advanced STRATA_SET values, one per line", BackendParameterKind.Text, string.Empty)
    ];

    /// <summary>Creates the default Strata collection.</summary>
    public StrataParameterCollection() : base(ParameterDefinitions)
    {
    }
}