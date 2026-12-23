using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;

namespace Esi.AI.Backend;

/// <summary>Runs a pinned vLLM OpenAI server image for one accelerator family.</summary>
public abstract class VllmDockerBackendRuntime : DockerOpenAiBackendRuntime
{
    private const int ContainerPort = 8000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly string image;
    private readonly bool usesXpu;

    /// <summary>Creates a vLLM container runtime for a registered backend variant.</summary>
    /// <param name="descriptor">The stable backend variant identity.</param>
    /// <param name="image">The pinned upstream vLLM OpenAI image.</param>
    /// <param name="usesXpu">Whether the container targets an Intel XPU.</param>
    /// <param name="containerHost">An optional Docker container host.</param>
    /// <param name="httpClient">An optional HTTP client used for readiness and generation.</param>
    protected VllmDockerBackendRuntime(
        BackendVariantDescriptor descriptor,
        string image,
        bool usesXpu,
        IDockerContainerHost? containerHost = null,
        HttpClient? httpClient = null)
        : base(descriptor, containerHost, httpClient)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        this.image = image;
        this.usesXpu = usesXpu;
    }

    /// <inheritdoc />
    protected override DockerBackendLaunch CreateLaunch(BackendLoadRequest request, int hostPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ModelPath);
        var configuration = ReadConfiguration(request);
        var devices = ResolveDevices(configuration, usesXpu);
        if (configuration.TensorParallelSize > devices.Count)
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Tensor parallel size cannot exceed the number of selected accelerator devices.");
        if (configuration.GpuMemoryUtilization is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(request), "GPU memory utilization must be between 0 and 100 percent.");
        if (configuration.StartupTimeout is { } startupTimeout && startupTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(request), "The startup timeout must be positive.");
        if (usesXpu && configuration.EnableBf16MtpDraft)
            throw new NotSupportedException(
                "The pinned upstream vLLM XPU image does not include Esi.AI's former host-side BF16 MTP patch.");

        var model = ResolveModel(request.ModelPath);
        if (usesXpu && TryResolveXeServeModel(model.HostPath, out var xeServeModelDirectory, out var xeServePleFile))
        {
            return CreateXeServeLaunch(
                xeServeModelDirectory,
                xeServePleFile,
                configuration,
                devices,
                hostPort);
        }
        var cacheDirectory = ResolveCacheDirectory(configuration.CacheDirectory);
        var volumes = new List<DockerVolumeMount>
        {
            new(cacheDirectory, "/root/.cache/huggingface", ReadOnly: false)
        };
        if (model.HostPath is not null)
            volumes.Add(new DockerVolumeMount(model.HostPath, model.ContainerDirectory));
        if (usesXpu && Directory.Exists("/dev/dri/by-path"))
            volumes.Add(new DockerVolumeMount("/dev/dri/by-path", "/dev/dri/by-path"));

        var arguments = BuildServeArguments(configuration, model.ContainerModelPath, usesXpu);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HF_HOME"] = "/root/.cache/huggingface"
        };
        IReadOnlyList<DockerDevice> containerDevices = [];
        IReadOnlyList<string> nvidiaDeviceIds = [];
        if (usesXpu)
        {
            var xpu = configuration.XpuRuntimeSettings ?? new VllmXpuRuntimeSettings();
            environment["VLLM_TARGET_DEVICE"] = "xpu";
            environment["VLLM_PLATFORM"] = "xpu";
            environment["CUDA_VISIBLE_DEVICES"] = string.Empty;
            environment["ZE_AFFINITY_MASK"] = string.Join(
                ',',
                devices.Select(device => device[(device.IndexOf(':') + 1)..]));
            environment["ONEAPI_DEVICE_SELECTOR"] = xpu.OneApiDeviceSelector;
            environment["ZE_FLAT_DEVICE_HIERARCHY"] = xpu.ZeFlatDeviceHierarchy;
            environment["PYTORCH_ALLOC_CONF"] = xpu.PyTorchAllocatorConfig;
            environment["CCL_ZE_IPC_EXCHANGE"] = xpu.CclZeIpcExchange;
            environment["CCL_ATL_TRANSPORT"] = xpu.CclAtlTransport;
            environment["FI_PROVIDER"] = xpu.FiProvider;
            environment["VLLM_WORKER_MULTIPROC_METHOD"] = xpu.WorkerMultiprocessMethod;
            environment["SYCL_UR_USE_LEVEL_ZERO_V2"] = "0";
            environment["UR_L0_ENABLE_RELAXED_ALLOCATION_LIMITS"] = "1";
            environment["CCL_ENABLE_SYCL_KERNELS"] = "1";
            containerDevices = CreateXpuDeviceMappings();
        }
        else
        {
            environment["VLLM_USE_FLASHINFER_SAMPLER"] = "0";
            nvidiaDeviceIds = devices
                .Select(device => device[(device.IndexOf(':') + 1)..])
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        var statusDevices = devices.Select(device => new DeviceStatus(
            device,
            usesXpu ? "Intel XPU" : "CUDA 12",
            0,
            null,
            usesXpu ? "Intel" : "NVIDIA",
            usesXpu ? "vLLM XPU" : "vLLM CUDA 12")).ToArray();

        return new DockerBackendLaunch(
            new DockerContainerRequest(
                $"esi-ai-{Descriptor.Id.Replace('.', '-')}-{Guid.NewGuid():N}",
                image,
                hostPort,
                ContainerPort,
                arguments,
                volumes,
                containerDevices,
                environment,
                UseAllNvidiaGpus: !usesXpu,
                NvidiaGpuDeviceIds: nvidiaDeviceIds,
                IpcMode: "host",
                Privileged: usesXpu,
                StopTimeoutSeconds: 120),
            model.ContainerModelPath,
            model.HostModelPath,
            model.SizeInBytes,
            configuration.MaxModelLength,
            0,
            statusDevices,
            new Dictionary<string, float>(),
            configuration.SupportsImageInput,
            StartupTimeout: configuration.StartupTimeout);
    }

    internal static VllmLoadRequest ReadConfiguration(BackendLoadRequest request)
    {
        if (!string.Equals(request.VariantId, "vllm.cuda12", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(request.VariantId, "vllm.xpu", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The request does not target a vLLM Docker variant.", nameof(request));
        if (request.Configuration.ValueKind is not JsonValueKind.Object)
            throw new ArgumentException("A vLLM configuration object is required.", nameof(request));

        try
        {
            var configuration = request.Configuration.Deserialize<VllmLoadRequest>(JsonOptions)
                ?? throw new ArgumentException("A vLLM configuration object is required.", nameof(request));
            if (configuration.Backend != ConfigurationBackend.Vllm)
                throw new ArgumentException("The configuration backend must be Vllm.", nameof(request));
            ArgumentException.ThrowIfNullOrWhiteSpace(configuration.ModelPath);
            if (configuration.MaxModelLength == 0)
                throw new ArgumentOutOfRangeException(nameof(request), "Maximum model length must be positive.");
            if (configuration.TensorParallelSize < 1)
                throw new ArgumentOutOfRangeException(nameof(request), "Tensor parallel size must be at least one.");
            var safetensorsLoadStrategy = string.IsNullOrWhiteSpace(configuration.SafetensorsLoadStrategy)
                ? string.Empty
                : configuration.SafetensorsLoadStrategy.Trim();
            if (safetensorsLoadStrategy.Length > 0 &&
                !new[] { "eager", "lazy", "prefetch", "torchao" }.Contains(
                    safetensorsLoadStrategy,
                    StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    "The safetensors load strategy must be eager, lazy, prefetch, or torchao.",
                    nameof(request));
            }
            var compilationConfigJson = string.IsNullOrWhiteSpace(configuration.CompilationConfigJson)
                ? string.Empty
                : configuration.CompilationConfigJson.Trim();
            if (compilationConfigJson.Length > 0)
            {
                using var compilationConfiguration = JsonDocument.Parse(compilationConfigJson);
                if (compilationConfiguration.RootElement.ValueKind is not JsonValueKind.Object)
                    throw new ArgumentException("The vLLM compilation configuration must be a JSON object.", nameof(request));
                compilationConfigJson = compilationConfiguration.RootElement.GetRawText();
            }
            if (configuration.ModelPath != request.ModelPath)
                configuration = configuration with { ModelPath = request.ModelPath };
            configuration = configuration with
            {
                SafetensorsLoadStrategy = safetensorsLoadStrategy.ToLowerInvariant(),
                CompilationConfigJson = compilationConfigJson
            };
            if (configuration.Devices is { Count: > 0 } &&
                configuration.Devices.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Selected vLLM device routes cannot be empty.", nameof(request));
            return configuration;
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("The vLLM configuration is invalid.", nameof(request), exception);
        }
    }

    private DockerBackendLaunch CreateXeServeLaunch(
        string modelDirectory,
        string pleFile,
        VllmLoadRequest configuration,
        IReadOnlyList<string> devices,
        int hostPort)
    {
        var statusDevices = devices.Select(device => new DeviceStatus(
            device,
            "Intel XPU",
            0,
            null,
            "Intel",
            "XeServe native XPU")).ToArray();
        var modelSize = Directory.EnumerateFiles(modelDirectory, "*", SearchOption.AllDirectories)
            .Aggregate(0UL, (total, file) => checked(total + (ulong)new FileInfo(file).Length));
        var pleSize = (ulong)new FileInfo(pleFile).Length;
        var arguments = new[]
        {
            "serve",
            "--model", "/models",
            "--ngram-table", "/ngram/ngram_int8_row128.bin",
            "--host", "0.0.0.0",
            "--port", ContainerPort.ToString(CultureInfo.InvariantCulture),
            "--no-vision",
            "--reasoning-effort", "off"
        };
        var containerRequest = new DockerContainerRequest(
            $"esi-ai-xe-serve-{Guid.NewGuid():N}",
            "ghcr.io/sergiiob/xe-serve:v0.9.0",
            hostPort,
            ContainerPort,
            arguments,
            new[]
            {
                new DockerVolumeMount(modelDirectory, "/models", ReadOnly: true),
                new DockerVolumeMount(pleFile, "/ngram/ngram_int8_row128.bin", ReadOnly: true)
            },
            CreateXpuDeviceMappings(),
            new Dictionary<string, string>(StringComparer.Ordinal),
            IpcMode: "host",
            Privileged: true,
            SharedMemorySize: "16g",
            MemlockUnlimited: true,
            StopTimeoutSeconds: 120);
        return new DockerBackendLaunch(
            containerRequest,
            "models",
            modelDirectory,
            checked(modelSize + pleSize),
            configuration.MaxModelLength,
            0,
            statusDevices,
            new Dictionary<string, float>(),
            SupportsImageInput: false,
            StartupTimeout: configuration.StartupTimeout);
    }

    private static bool TryResolveXeServeModel(string? modelPath, out string modelDirectory, out string pleFile)
    {
        modelDirectory = string.Empty;
        pleFile = string.Empty;
        if (string.IsNullOrWhiteSpace(modelPath) || !Directory.Exists(modelPath))
            return false;

        modelDirectory = Path.GetFullPath(modelPath);
        if (!File.Exists(Path.Combine(modelDirectory, "tensor_sha256_manifest.json")) &&
            !Directory.EnumerateFiles(modelDirectory, "*.safetensors", SearchOption.TopDirectoryOnly).Any())
            return false;

        var candidates = new[]
        {
            Path.Combine(modelDirectory, "ngram_int8_row128.bin"),
            "/mnt/synology-backup/models/native/Qwen4-35B-A3B-PLE/ngram_int8_row128.bin"
        };
        pleFile = candidates.FirstOrDefault(File.Exists) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(pleFile))
            throw new InvalidOperationException(
                "The native XeBit Qwen4 model requires ngram_int8_row128.bin from the PLE table.");
        return true;
    }

    internal static IReadOnlyList<string> ResolveDevices(VllmLoadRequest configuration, bool usesXpu)
    {
        var prefix = usesXpu ? "xpu" : "cuda";
        var requested = configuration.Devices is { Count: > 0 }
            ? configuration.Devices
            : [configuration.Device.StartsWith(prefix + ":", StringComparison.OrdinalIgnoreCase)
                ? configuration.Device
                : $"{prefix}:0"];
        var resolved = new List<string>();
        foreach (var route in requested)
        {
            var parts = route.Trim().Split(':', 2);
            if (parts.Length != 2 ||
                !string.Equals(parts[0], prefix, StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) ||
                ordinal < 0)
            {
                throw new ArgumentException(
                    $"Invalid {prefix.ToUpperInvariant()} device route '{route}'. Expected '{prefix}:<index>'.",
                    nameof(configuration));
            }

            var normalized = $"{prefix}:{ordinal.ToString(CultureInfo.InvariantCulture)}";
            if (!resolved.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                resolved.Add(normalized);
        }

        if (resolved.Count == 0)
            throw new ArgumentException($"At least one {prefix.ToUpperInvariant()} device route is required.", nameof(configuration));
        return resolved;
    }

    internal static IReadOnlyList<string> BuildServeArguments(
        VllmLoadRequest configuration,
        string modelPath,
        bool usesXpu)
    {
        var arguments = new List<string>
        {
            "--model", modelPath,
            "--host", "0.0.0.0",
            "--port", ContainerPort.ToString(CultureInfo.InvariantCulture),
            "--max-model-len", configuration.MaxModelLength.ToString(CultureInfo.InvariantCulture),
            "--tensor-parallel-size", configuration.TensorParallelSize.ToString(CultureInfo.InvariantCulture)
        };
        AddBooleanOption(arguments, configuration.TrustRemoteCode, "--trust-remote-code", "--no-trust-remote-code");
        AddBooleanOption(arguments, configuration.LanguageModelOnly, "--language-model-only", "--no-language-model-only");
        AddOption(arguments, "--safetensors-load-strategy", configuration.SafetensorsLoadStrategy);
        AddBooleanOption(arguments, configuration.EnableChunkedPrefill, "--enable-chunked-prefill", "--no-enable-chunked-prefill");
        if (!string.IsNullOrWhiteSpace(configuration.CompilationConfigJson))
            AddOption(arguments, "--compilation-config", configuration.CompilationConfigJson);
        else
            AddBooleanOption(
                arguments,
                configuration.EnforceEager || usesXpu && !configuration.EnableXpuGraph,
                "--enforce-eager",
                "--no-enforce-eager");
        AddOption(arguments, "--gpu-memory-utilization", configuration.GpuMemoryUtilization is > 0
            ? (configuration.GpuMemoryUtilization.Value / 100f).ToString("0.##", CultureInfo.InvariantCulture)
            : null);
        AddOption(arguments, "--quantization", configuration.Quantization);
        AddOption(arguments, "--dtype", configuration.DType);
        AddOption(arguments, "--kv-cache-dtype", configuration.KvCacheDType);
        AddOption(arguments, "--max-num-seqs", configuration.MaxNumSeqs is > 0
            ? configuration.MaxNumSeqs.ToString(CultureInfo.InvariantCulture)
            : null);
        AddOption(arguments, "--max-num-batched-tokens", configuration.MaxNumBatchedTokens is > 0
            ? configuration.MaxNumBatchedTokens.ToString(CultureInfo.InvariantCulture)
            : null);
        AddBooleanOption(arguments, configuration.EnablePrefixCaching, "--enable-prefix-caching", "--no-enable-prefix-caching");
        if (!string.IsNullOrWhiteSpace(configuration.SpeculativeConfigJson))
        {
            using var speculativeConfiguration = JsonDocument.Parse(configuration.SpeculativeConfigJson);
            if (speculativeConfiguration.RootElement.ValueKind is not JsonValueKind.Object)
                throw new ArgumentException("The vLLM speculative configuration must be a JSON object.", nameof(configuration));
            AddOption(arguments, "--speculative-config", speculativeConfiguration.RootElement.GetRawText());
        }
        if (!string.IsNullOrWhiteSpace(configuration.ToolCallParser))
        {
            arguments.Add("--enable-auto-tool-choice");
            AddOption(arguments, "--tool-call-parser", configuration.ToolCallParser);
        }

        return arguments;
    }

    private static IReadOnlyList<DockerDevice> CreateXpuDeviceMappings()
    {
        return [new DockerDevice("/dev/dri", "/dev/dri")];
    }

    private static ModelSource ResolveModel(string requestedModelPath)
    {
        var modelPath = requestedModelPath.Trim();
        if (File.Exists(modelPath))
        {
            var fullPath = Path.GetFullPath(modelPath);
            var directory = Path.GetDirectoryName(fullPath)
                ?? throw new ArgumentException("The model file has no parent directory.", nameof(requestedModelPath));
            var modelName = Path.GetFileName(fullPath);
            return new(fullPath, $"/models/{modelName}", directory, "/models", GetModelSize(fullPath));
        }

        if (Directory.Exists(modelPath))
        {
            var fullPath = Path.GetFullPath(modelPath);
            return new(fullPath, "/models", fullPath, "/models", GetModelSize(fullPath));
        }

        if (Path.IsPathRooted(modelPath))
            throw new FileNotFoundException("The vLLM model path was not found.", modelPath);
        if (modelPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length < 2)
            throw new ArgumentException("A vLLM model must be a local path or a Hugging Face model ID.", nameof(requestedModelPath));

        return new(modelPath, modelPath, null, "/models", 0);
    }

    private static string ResolveCacheDirectory(string? configuredDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredDirectory))
        {
            var configuredPath = Path.GetFullPath(configuredDirectory);
            Directory.CreateDirectory(configuredPath);
            return configuredPath;
        }

        var baseDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDirectory))
            baseDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        var cacheDirectory = Path.Combine(baseDirectory, "Esi.AI", "vllm", "huggingface");
        Directory.CreateDirectory(cacheDirectory);
        return cacheDirectory;
    }

    private static ulong GetModelSize(string modelPath)
    {
        if (File.Exists(modelPath))
            return (ulong)new FileInfo(modelPath).Length;
        if (!Directory.Exists(modelPath))
            return 0;
        return Directory.EnumerateFiles(modelPath, "*", SearchOption.AllDirectories)
            .Aggregate(0UL, (total, file) => checked(total + (ulong)new FileInfo(file).Length));
    }

    private static void AddOption(List<string> arguments, string option, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            arguments.AddRange([option, value]);
    }

    private static void AddBooleanOption(List<string> arguments, bool enabled, string enableOption, string disableOption)
    {
        arguments.Add(enabled ? enableOption : disableOption);
    }

    private sealed record ModelSource(
        string HostModelPath,
        string ContainerModelPath,
        string? HostPath,
        string ContainerDirectory,
        ulong SizeInBytes);
}
