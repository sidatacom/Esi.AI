using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Esi.AI.Backend;

/// <summary>Registers the LLama.cpp CUDA 12 container runtime.</summary>
public sealed class LlamaCuda12DockerBackendModule : IBackendModule
{
    /// <inheritdoc />
    public BackendVariantDescriptor Descriptor { get; } = new(
        "llama.cuda12",
        ConfigurationBackend.Llama,
        "Llama.cpp CUDA 12",
        "llama.cpp CUDA 12 container",
        "CUDA");

    /// <inheritdoc />
    public void AddServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDockerContainerHost, DockerContainerHost>();
        services.AddSingleton<IBackendRuntime>(serviceProvider =>
            new LlamaCuda12DockerRuntime(serviceProvider.GetRequiredService<IDockerContainerHost>()));
    }
}

/// <summary>Registers the LLama.cpp Intel SYCL container runtime.</summary>
public sealed class LlamaSyclDockerBackendModule : IBackendModule
{
    /// <inheritdoc />
    public BackendVariantDescriptor Descriptor { get; } = new(
        "llama.sycl",
        ConfigurationBackend.Llama,
        "Llama.cpp SYCL",
        "llama.cpp Intel SYCL container",
        "SYCL");

    /// <inheritdoc />
    public void AddServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDockerContainerHost, DockerContainerHost>();
        services.AddSingleton<IBackendRuntime>(serviceProvider =>
            new LlamaSyclDockerRuntime(serviceProvider.GetRequiredService<IDockerContainerHost>()));
    }
}

/// <summary>Registers the LLama.cpp Vulkan container runtime.</summary>
public sealed class LlamaVulkanDockerBackendModule : IBackendModule
{
    /// <inheritdoc />
    public BackendVariantDescriptor Descriptor { get; } = new(
        "llama.vulkan",
        ConfigurationBackend.Llama,
        "Llama.cpp Vulkan",
        "llama.cpp Vulkan container",
        "Vulkan");

    /// <inheritdoc />
    public void AddServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDockerContainerHost, DockerContainerHost>();
        services.AddSingleton<IBackendRuntime>(serviceProvider =>
            new LlamaVulkanDockerRuntime(serviceProvider.GetRequiredService<IDockerContainerHost>()));
    }
}

/// <summary>Runs GGUF models through the upstream LLama.cpp OpenAI-compatible server image.</summary>
public abstract class LlamaDockerRuntime : DockerOpenAiBackendRuntime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string image;
    private readonly bool usesNvidiaGpu;

    /// <summary>Initializes a LLama.cpp container runtime for one device backend.</summary>
    /// <param name="descriptor">The stable runtime variant.</param>
    /// <param name="image">The LLama.cpp server image.</param>
    /// <param name="usesNvidiaGpu">Whether NVIDIA Container Toolkit is required.</param>
    /// <param name="containerHost">An optional Docker container host.</param>
    /// <param name="httpClient">An optional HTTP client.</param>
    protected LlamaDockerRuntime(
        BackendVariantDescriptor descriptor,
        string image,
        bool usesNvidiaGpu,
        IDockerContainerHost? containerHost = null,
        HttpClient? httpClient = null)
        : base(descriptor, containerHost, httpClient)
    {
        this.image = image;
        this.usesNvidiaGpu = usesNvidiaGpu;
    }

    /// <inheritdoc />
    protected override DockerBackendLaunch CreateLaunch(BackendLoadRequest request, int hostPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ModelPath);
        var configuration = request.Configuration.Deserialize<LoadModelRequest>(JsonOptions)
            ?? throw new ArgumentException("A LLama load configuration is required.", nameof(request));
        var modelPath = Path.GetFullPath(request.ModelPath);
        if (!File.Exists(modelPath))
            throw new FileNotFoundException("The LLama model file was not found.", modelPath);
        if (!string.Equals(Path.GetFullPath(configuration.ModelPath), modelPath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The LLama configuration model path does not match the backend request.", nameof(request));
        if (!modelPath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("LLama.cpp container backends require a GGUF model.", nameof(request));

        var modelDirectory = Path.GetDirectoryName(modelPath)
            ?? throw new ArgumentException("The LLama model path has no parent directory.", nameof(request));
        var modelId = ResolveGgufModelId(modelPath);
        ResolveCompleteGgufSet(modelPath, configuration.ModelFiles);
        var modelContainerPath = $"/models/{Path.GetFileName(modelPath)}";
        var arguments = new List<string>
        {
            "--model", modelContainerPath,
            "--host", "0.0.0.0",
            "--port", "8080",
            "--alias", modelId,
            "--ctx-size", configuration.ContextSize.ToString(CultureInfo.InvariantCulture),
            "--n-gpu-layers", configuration.GpuLayerCount.ToString(CultureInfo.InvariantCulture)
        };
        var advanced = configuration.Advanced;
        AddOption(arguments, "--threads", advanced.Threads?.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--threads-batch", advanced.BatchThreads?.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--batch-size", advanced.BatchSize.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--ubatch-size", advanced.UBatchSize.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--parallel", advanced.SeqMax.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--rope-freq-base", advanced.RopeFrequencyBase?.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--rope-freq-scale", advanced.RopeFrequencyScale?.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--rope-scaling", advanced.YarnScalingType);
        AddOption(arguments, "--yarn-ext-factor", advanced.YarnExtrapolationFactor?.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--yarn-attn-factor", advanced.YarnAttentionFactor?.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--yarn-beta-fast", advanced.YarnBetaFast?.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--yarn-beta-slow", advanced.YarnBetaSlow?.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--yarn-orig-ctx", advanced.YarnOriginalContext?.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--load-mode", ResolveLoadMode(advanced));
        AddSwitch(arguments, advanced.NoKqvOffload, "--no-kv-offload");
        AddSwitch(arguments, advanced.Embeddings, "--embeddings");
        if (advanced.FlashAttention is bool flashAttention)
            arguments.AddRange(["--flash-attn", flashAttention ? "on" : "off"]);
        AddSwitch(arguments, advanced.OpOffload, "--op-offload", "--no-op-offload");
        AddSwitch(arguments, advanced.SwaFull, "--swa-full", string.Empty);
        AddSwitch(arguments, advanced.KVUnified, "--kv-unified", "--no-kv-unified");
        AddOption(arguments, "--cache-type-k", NormalizeLlamaCacheType(advanced.TypeK));
        AddOption(arguments, "--cache-type-v", NormalizeLlamaCacheType(advanced.TypeV));
        AddOption(arguments, "--pooling", ResolvePoolingType(advanced.PoolingType));
        AddSwitch(arguments, advanced.CheckTensors, "--check-tensors");
        AddOption(arguments, "--moe-cache-mib", advanced.MoeCacheSize.ToString(CultureInfo.InvariantCulture));
        AddOption(arguments, "--moe-cache-cpu-share", advanced.MoeCacheCpuShare.ToString(CultureInfo.InvariantCulture));
        if (advanced.TensorBufferOverrides is { Count: > 0 })
            arguments.AddRange([
                "--override-tensor",
                string.Join(",", advanced.TensorBufferOverrides.Select(overrideSetting => $"{overrideSetting.Pattern}={overrideSetting.BufferType}"))
            ]);

        var volumes = new List<DockerVolumeMount>
        {
            new(modelDirectory, "/models")
        };
        var mmprojPath = ResolveMmprojPath(configuration, modelDirectory);
        if (mmprojPath is not null)
        {
            if (Descriptor.Id != "llama.vulkan")
                throw new NotSupportedException($"{Descriptor.Route} container does not advertise LLama MTMD image input.");
            var mmprojDirectory = Path.GetDirectoryName(mmprojPath)!;
            var mmprojContainerPath = string.Equals(mmprojDirectory, modelDirectory, StringComparison.Ordinal)
                ? $"/models/{Path.GetFileName(mmprojPath)}"
                : "/mmproj/" + Path.GetFileName(mmprojPath);
            if (!string.Equals(mmprojDirectory, modelDirectory, StringComparison.Ordinal))
                volumes.Add(new DockerVolumeMount(mmprojDirectory, "/mmproj"));
            arguments.AddRange(["--mmproj", mmprojContainerPath]);
        }

        if (configuration.VulkanDeviceWeights is { Count: > 0 })
            arguments.AddRange([
                "--tensor-split",
                string.Join(",", configuration.VulkanDeviceWeights.Values.Select(weight => weight.ToString(CultureInfo.InvariantCulture)))
            ]);

        var devices = Descriptor.Id == "llama.sycl" || Descriptor.Id == "llama.vulkan"
            ? CreateDrmDevices()
            : [];
        var gpuDeviceIds = usesNvidiaGpu
            ? ResolveNvidiaDeviceIds(configuration.Devices)
            : [];
        var selectedDevices = (configuration.Devices ?? [])
            .Select(device => new DeviceStatus(device, Descriptor.Route, 0, null, ResolveVendor(), Descriptor.RuntimeName))
            .ToArray();
        return new DockerBackendLaunch(
            new DockerContainerRequest(
                CreateContainerName(Descriptor.Id),
                image,
                hostPort,
                8080,
                arguments,
                volumes,
                devices,
                SupplementaryGroupIds: [],
                UseAllNvidiaGpus: usesNvidiaGpu,
                NvidiaGpuDeviceIds: gpuDeviceIds),
            modelId,
            modelPath,
            (ulong)new FileInfo(modelPath).Length,
            configuration.ContextSize,
            configuration.GpuLayerCount,
            selectedDevices,
            configuration.VulkanDeviceWeights,
            mmprojPath is not null && Descriptor.Id == "llama.vulkan");
    }

    private static string ResolveGgufModelId(string modelPath)
    {
        var splitMatch = Regex.Match(
            Path.GetFileName(modelPath),
            @"^(?<base>.+)-\d{5}-of-\d{5}\.gguf$",
            RegexOptions.IgnoreCase);
        return splitMatch.Success
            ? splitMatch.Groups["base"].Value
            : Path.GetFileNameWithoutExtension(modelPath);
    }

    private static void ResolveCompleteGgufSet(string modelPath, IReadOnlyList<string>? modelFiles)
    {
        var splitMatch = Regex.Match(
            Path.GetFileName(modelPath),
            @"^(?<base>.+)-(?<index>\d{5})-of-(?<total>\d{5})\.gguf$",
            RegexOptions.IgnoreCase);
        if (!splitMatch.Success)
            return;

        var baseName = splitMatch.Groups["base"].Value;
        var declaredTotal = int.Parse(splitMatch.Groups["total"].Value);
        var modelDirectory = Path.GetDirectoryName(modelPath)!;
        var shardPaths = modelFiles is { Count: > 0 }
            ? modelFiles
            : Directory.EnumerateFiles(modelDirectory, "*.gguf", SearchOption.TopDirectoryOnly).ToArray();
        var shards = shardPaths
            .Select(path => (Path: path, Match: Regex.Match(
                Path.GetFileName(path),
                @"^(?<base>.+)-(?<index>\d{5})-of-(?<total>\d{5})\.gguf$",
                RegexOptions.IgnoreCase)))
            .Where(item =>
                item.Match.Success &&
                string.Equals(item.Match.Groups["base"].Value, baseName, StringComparison.OrdinalIgnoreCase))
            .Select(item => (
                item.Path,
                Index: int.Parse(item.Match.Groups["index"].Value),
                Total: int.Parse(item.Match.Groups["total"].Value)))
            .Where(item => item.Total == declaredTotal)
            .OrderBy(item => item.Index)
            .ToArray();

        var isComplete = declaredTotal > 1
            && shards.Length == declaredTotal
            && shards.Select(item => item.Index).Distinct().Count() == declaredTotal
            && shards.Select(item => item.Index).SequenceEqual(
                Enumerable.Range(1, declaredTotal))
            && shards.All(item => File.Exists(item.Path) && new FileInfo(item.Path).Length > 0);
        if (!isComplete)
            throw new InvalidOperationException(
                $"The split GGUF model set '{baseName}' is incomplete or has missing shards.");
    }

    private static string? ResolveMmprojPath(LoadModelRequest configuration, string modelDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuration.MmprojPath))
        {
            var configuredPath = Path.GetFullPath(configuration.MmprojPath);
            if (!File.Exists(configuredPath))
                throw new FileNotFoundException("The configured LLama mmproj file was not found.", configuredPath);
            return configuredPath;
        }

        var candidates = Directory.EnumerateFiles(modelDirectory, "*mmproj*.gguf", SearchOption.TopDirectoryOnly).ToArray();
        return candidates.Length switch
        {
            0 => null,
            1 => candidates[0],
            _ => throw new InvalidOperationException(
                $"Multiple LLama mmproj files were found in '{modelDirectory}'. Select one explicitly.")
        };
    }

    private static string? NormalizeLlamaCacheType(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? value
            : value.Trim().ToLowerInvariant();

    private IReadOnlyList<DockerDevice> CreateDrmDevices()
    {
        if (!Directory.Exists("/dev/dri"))
            throw new DirectoryNotFoundException($"{Descriptor.Route} containers require host DRM devices under /dev/dri.");

        var devices = Directory.EnumerateFileSystemEntries("/dev/dri", "renderD*")
            .Concat(Directory.EnumerateFileSystemEntries("/dev/dri", "card*"))
            .Select(device => new DockerDevice(device, device))
            .ToArray();
        return devices.Length > 0
            ? devices
            : throw new DirectoryNotFoundException($"{Descriptor.Route} containers require at least one DRM card or render node under /dev/dri.");
    }

    private static IReadOnlyList<string> ResolveNvidiaDeviceIds(IReadOnlyList<string>? devices) =>
        devices?
            .Where(device => device.StartsWith("cuda:", StringComparison.OrdinalIgnoreCase))
            .Select(device => device[(device.IndexOf(':') + 1)..])
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];

    private string ResolveVendor() => Descriptor.Id switch
    {
        "llama.cuda12" => "NVIDIA",
        "llama.sycl" => "Intel",
        _ => "GPU"
    };

    private static string CreateContainerName(string variantId) =>
        $"esi-ai-{variantId.Replace('.', '-')}-{Guid.NewGuid():N}";

    private static void AddOption(ICollection<string> arguments, string option, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            arguments.Add(option);
            arguments.Add(value);
        }
    }

    private static string ResolveLoadMode(LlamaAdvancedSettings settings) =>
        settings.UseDirectIO
            ? "dio"
            : (settings.UseMemorymap, settings.UseMemoryLock) switch
            {
                (true, true) => "mmap+mlock",
                (true, false) => "mmap",
                (false, true) => "mlock",
                _ => "none"
            };

    private static string? ResolvePoolingType(string poolingType) =>
        string.Equals(poolingType, "Unspecified", StringComparison.OrdinalIgnoreCase)
            ? null
            : poolingType.ToLowerInvariant();

    private static void AddSwitch(ICollection<string> arguments, bool value, string option)
    {
        if (value)
            arguments.Add(option);
    }

    private static void AddSwitch(ICollection<string> arguments, bool? value, string enabledOption, string disabledOption)
    {
        if (value is bool enabled)
        {
            var option = enabled ? enabledOption : disabledOption;
            if (!string.IsNullOrWhiteSpace(option))
                arguments.Add(option);
        }
    }
}

/// <summary>Runs the LLama.cpp CUDA 12 server image.</summary>
public sealed class LlamaCuda12DockerRuntime(
    IDockerContainerHost? containerHost = null,
    HttpClient? httpClient = null)
    : LlamaDockerRuntime(
        new BackendVariantDescriptor(
            "llama.cuda12",
            ConfigurationBackend.Llama,
            "Llama.cpp CUDA 12",
            "llama.cpp CUDA 12 container",
            "CUDA"),
        "ghcr.io/ggml-org/llama.cpp:server-cuda",
        true,
        containerHost,
        httpClient);

/// <summary>Runs the LLama.cpp Intel SYCL server image.</summary>
public sealed class LlamaSyclDockerRuntime(
    IDockerContainerHost? containerHost = null,
    HttpClient? httpClient = null)
    : LlamaDockerRuntime(
        new BackendVariantDescriptor(
            "llama.sycl",
            ConfigurationBackend.Llama,
            "Llama.cpp SYCL",
            "llama.cpp Intel SYCL container",
            "SYCL"),
        "ghcr.io/ggml-org/llama.cpp:server-intel",
        false,
        containerHost,
        httpClient);

/// <summary>Runs the LLama.cpp Vulkan server image.</summary>
public sealed class LlamaVulkanDockerRuntime(
    IDockerContainerHost? containerHost = null,
    HttpClient? httpClient = null)
    : LlamaDockerRuntime(
        new BackendVariantDescriptor(
            "llama.vulkan",
            ConfigurationBackend.Llama,
            "Llama.cpp Vulkan",
            "llama.cpp Vulkan container",
            "Vulkan"),
        "ghcr.io/ggml-org/llama.cpp:server-vulkan",
        false,
        containerHost,
        httpClient);
