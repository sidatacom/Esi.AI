using System.Globalization;
using System.Text.Json;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Esi.AI.Backend;

/// <summary>Registers the Intel Arc Inference Server Docker variant.</summary>
public sealed class IaisDockerBackendModule : IBackendModule
{
    /// <inheritdoc />
    public BackendVariantDescriptor Descriptor { get; } = new(
        "iais",
        ConfigurationBackend.Iais,
        "Intel Arc Inference Server",
        "Intel Arc Inference Server",
        "IAIS");

    /// <inheritdoc />
    public void AddServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDockerContainerHost, DockerContainerHost>();
        services.AddSingleton<IBackendRuntime>(serviceProvider =>
            new IaisDockerRuntime(
                serviceProvider.GetRequiredService<IDockerContainerHost>()));
    }
}

/// <summary>Runs Intel Arc Inference Server through its OpenAI-compatible Docker container.</summary>
public sealed class IaisDockerRuntime(
    IDockerContainerHost? containerHost = null,
    HttpClient? httpClient = null)
    : DockerOpenAiBackendRuntime(
        new BackendVariantDescriptor(
            "iais",
            ConfigurationBackend.Iais,
            "Intel Arc Inference Server",
            "Intel Arc Inference Server",
            "IAIS"),
        containerHost,
        httpClient)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const int ContainerPort = 8000;

    /// <inheritdoc />
    protected override DockerBackendLaunch CreateLaunch(BackendLoadRequest request, int hostPort)
    {
        ArgumentNullException.ThrowIfNull(request);
        var configuration = request.Configuration.Deserialize<IaisLoadRequest>(JsonOptions)
            ?? throw new ArgumentException("An IAIS load configuration is required.", nameof(request));
        if (configuration.Backend != ConfigurationBackend.Iais)
            throw new ArgumentException("The IAIS configuration backend must be Iais.", nameof(request));
        if (configuration.MaxModelLength is < 256 or > 1048576)
            throw new ArgumentOutOfRangeException(nameof(request), "IAIS context size must be between 256 and 1048576.");
        if (configuration.ParallelRequests is < 1 or > 16)
            throw new ArgumentOutOfRangeException(nameof(request), "IAIS parallel request count must be between 1 and 16.");

        var snapshotPath = Path.GetFullPath(configuration.ModelPath);
        if (!Directory.Exists(snapshotPath))
            throw new DirectoryNotFoundException($"The IAIS model snapshot was not found: {snapshotPath}");

        var configPath = Path.Combine(snapshotPath, "config.json");
        if (!File.Exists(configPath))
            throw new FileNotFoundException("The IAIS model snapshot has no config.json.", configPath);

        var arguments = new List<string>
        {
            "/models/Qwen4",
            "--parallel", configuration.ParallelRequests.ToString(CultureInfo.InvariantCulture),
            "--max-len", configuration.MaxModelLength.ToString(CultureInfo.InvariantCulture),
            "--spec", NormalizeSpeculation(configuration.SpeculativeDecoding),
            "--host", "0.0.0.0",
            "--port", ContainerPort.ToString(CultureInfo.InvariantCulture)
        };
        if (NormalizeSpeculation(configuration.SpeculativeDecoding) == "dflash")
        {
            if (string.IsNullOrWhiteSpace(configuration.DraftModel))
                throw new ArgumentException("IAIS DFlash speculative decoding requires a draft model.", nameof(request));
            arguments.AddRange(["--draft-model", configuration.DraftModel]);
        }
        if (configuration.PrefixSplitLast)
            arguments.Add("--prefix-split-last");

        var modelSize = Directory.EnumerateFiles(snapshotPath, "*", SearchOption.AllDirectories)
            .Aggregate(0UL, (total, file) => checked(total + (ulong)new FileInfo(file).Length));

        return new DockerBackendLaunch(
            new DockerContainerRequest(
                $"esi-ai-iais-{Guid.NewGuid():N}",
                "urakozz/intel-arc-inference-server@sha256:0ec702f201972e9b630fcb26604c4fabc63cfefb21174b4325e72a66e088c1c3",
                hostPort,
                ContainerPort,
                arguments,
                Volumes: [new DockerVolumeMount(snapshotPath, "/models/Qwen4", ReadOnly: true)],
                Devices: [new DockerDevice("/dev/dri", "/dev/dri")],
                IpcMode: "host",
                SharedMemorySize: "16g",
                MemlockUnlimited: true,
                StopTimeoutSeconds: 120),
            ExpectedModelId: null,
            ModelPath: snapshotPath,
            ModelSizeInBytes: modelSize,
            ContextSize: configuration.MaxModelLength,
            GpuLayerCount: 0,
            Devices: [new DeviceStatus("xpu:0", "Intel Arc B70", 0, null, "Intel", "IAIS")],
            DeviceWeights: new Dictionary<string, float>(),
            SupportsImageInput: false,
            ApiKey: null,
            StartupTimeout: configuration.StartupTimeout ?? TimeSpan.FromMinutes(30));
    }

    private static string NormalizeSpeculation(string speculativeDecoding)
    {
        var normalized = string.IsNullOrWhiteSpace(speculativeDecoding)
            ? "auto"
            : speculativeDecoding.Trim().ToLowerInvariant();
        return normalized is "auto" or "off" or "mtp" or "dflash"
            ? normalized
            : throw new ArgumentException("IAIS speculative decoding must be auto, off, mtp, or dflash.");
    }
}
