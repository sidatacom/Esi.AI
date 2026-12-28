using System.Globalization;
using System.Text.Json;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Esi.AI.Backend;

/// <summary>Registers the B-Line Docker variant for Intel Arc B-series GPUs.</summary>
public sealed class BlineDockerBackendModule : IBackendModule
{
    /// <inheritdoc />
    public BackendVariantDescriptor Descriptor { get; } = new(
        "bline",
        ConfigurationBackend.Bline,
        "B-Line",
        "B-Line",
        "B-Line");

    /// <inheritdoc />
    public void AddServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDockerContainerHost, DockerContainerHost>();
        services.AddSingleton<IBackendRuntime>(serviceProvider =>
            new BlineDockerRuntime(
                serviceProvider.GetRequiredService<IDockerContainerHost>()));
    }
}

/// <summary>Runs B-Line through its OpenAI-compatible Docker container.</summary>
public sealed class BlineDockerRuntime(
    IDockerContainerHost? containerHost = null,
    HttpClient? httpClient = null)
    : DockerOpenAiBackendRuntime(
        new BackendVariantDescriptor(
            "bline",
            ConfigurationBackend.Bline,
            "B-Line",
            "B-Line",
            "B-Line"),
        containerHost,
        httpClient)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const int ContainerPort = 8000;

    /// <inheritdoc />
    protected override DockerBackendLaunch CreateLaunch(BackendLoadRequest request, int hostPort)
    {
        ArgumentNullException.ThrowIfNull(request);
        var configuration = request.Configuration.Deserialize<BlineLoadRequest>(JsonOptions)
            ?? throw new ArgumentException("A B-Line load configuration is required.", nameof(request));
        if (configuration.Backend != ConfigurationBackend.Bline)
            throw new ArgumentException("The B-Line configuration backend must be Bline.", nameof(request));
        if (configuration.MaxModelLength is < 256 or > 1048576)
            throw new ArgumentOutOfRangeException(nameof(request), "B-Line context size must be between 256 and 1048576.");
        if (configuration.TensorParallelSize is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(request), "B-Line tensor parallel size must be between 1 and 4.");
        if (configuration.Slots is < 1 or > 16)
            throw new ArgumentOutOfRangeException(nameof(request), "B-Line slot count must be between 1 and 16.");

        var kvCacheType = configuration.KvCacheType.Trim().ToLowerInvariant();
        if (kvCacheType is not ("int4" or "int8" or "fp16"))
            throw new ArgumentException("B-Line KV cache type must be int4, int8, or fp16.", nameof(request));

        var modelPath = Path.GetFullPath(configuration.ModelPath);
        if (!Directory.Exists(modelPath))
            throw new DirectoryNotFoundException($"The B-Line model snapshot was not found: {modelPath}");

        var volumes = new List<DockerVolumeMount>
        {
            new(modelPath, "/models/bline", ReadOnly: true)
        };
        var arguments = new List<string>
        {
            "--model", "/models/bline",
            "--served-model-name", "bline",
            "--tp", configuration.TensorParallelSize.ToString(CultureInfo.InvariantCulture),
            "--slots", configuration.Slots.ToString(CultureInfo.InvariantCulture),
            "--context", configuration.MaxModelLength.ToString(CultureInfo.InvariantCulture),
            "--kv", kvCacheType,
            "--host", "0.0.0.0",
            "--port", ContainerPort.ToString(CultureInfo.InvariantCulture)
        };

        if (configuration.EnableDflash)
        {
            if (string.IsNullOrWhiteSpace(configuration.DraftModelPath))
                throw new ArgumentException("B-Line DFlash requires a draft model snapshot.", nameof(request));
            var draftPath = Path.GetFullPath(configuration.DraftModelPath);
            if (!Directory.Exists(draftPath))
                throw new DirectoryNotFoundException($"The B-Line drafter snapshot was not found: {draftPath}");
            volumes.Add(new DockerVolumeMount(draftPath, "/models/bline-drafter", ReadOnly: true));
            arguments.AddRange([
                "--drafter-model", "/models/bline-drafter",
                "--drafter-wide", "15",
                "--drafter-cut", "0",
                "--drafter-tree", "7",
                "--drafter-tree-wide", "15",
                "--draft-vocab", "0",
                "--drafter-int4", "1"
            ]);
        }

        if (configuration.CopyLookup)
            arguments.AddRange(["--copy-lookup", "1"]);

        if (configuration.VisionEnabled)
        {
            if (string.IsNullOrWhiteSpace(configuration.VisionModelPath))
                throw new ArgumentException("B-Line vision requires a vision model snapshot.", nameof(request));
            var visionPath = Path.GetFullPath(configuration.VisionModelPath);
            if (!Directory.Exists(visionPath))
                throw new DirectoryNotFoundException($"The B-Line vision snapshot was not found: {visionPath}");
            volumes.Add(new DockerVolumeMount(visionPath, "/models/bline-vision", ReadOnly: true));
            arguments.AddRange(["--vision", "1", "--vision-model", "/models/bline-vision"]);
        }

        var modelSize = Directory.EnumerateFiles(modelPath, "*", SearchOption.AllDirectories)
            .Aggregate(0UL, (total, file) => checked(total + (ulong)new FileInfo(file).Length));

        return new DockerBackendLaunch(
            new DockerContainerRequest(
                $"esi-ai-bline-{Guid.NewGuid():N}",
                "esi-ai/bline:v1.5.1-local",
                hostPort,
                ContainerPort,
                arguments,
                Volumes: volumes,
                Devices: [new DockerDevice("/dev/dri", "/dev/dri")],
                IpcMode: "host",
                SharedMemorySize: "16g",
                MemlockUnlimited: true,
                StopTimeoutSeconds: 120),
            ExpectedModelId: "bline",
            ModelPath: modelPath,
            ModelSizeInBytes: modelSize,
            ContextSize: configuration.MaxModelLength,
            GpuLayerCount: 0,
            Devices: [new DeviceStatus("xpu:0", "Intel Arc B70", 0, null, "Intel", "B-Line")],
            DeviceWeights: new Dictionary<string, float>(),
            SupportsImageInput: configuration.VisionEnabled,
            RequiresImageInput: false,
            ApiKey: null,
            StartupTimeout: configuration.StartupTimeout ?? TimeSpan.FromMinutes(30));
    }
}
