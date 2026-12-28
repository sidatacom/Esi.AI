using System.Globalization;
using System.Text.Json;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Esi.AI.Backend;

/// <summary>Registers the OpenVINO GenAI Model Server container runtime.</summary>
public sealed class OpenVinoDockerBackendModule : IBackendModule
{
    /// <inheritdoc />
    public BackendVariantDescriptor Descriptor { get; } = new(
        "openvino",
        ConfigurationBackend.OpenVino,
        "OpenVINO",
        "OpenVINO Model Server container",
        "OpenVINO");

    /// <inheritdoc />
    public void AddServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDockerContainerHost, DockerContainerHost>();
        services.AddSingleton<IBackendRuntime>(serviceProvider =>
            new OpenVinoDockerRuntime(serviceProvider.GetRequiredService<IDockerContainerHost>()));
    }
}

/// <summary>Runs a local OpenVINO IR or GGUF model through OpenVINO GenAI Model Server.</summary>
public sealed class OpenVinoDockerRuntime(
    IDockerContainerHost? containerHost = null,
    HttpClient? httpClient = null)
    : DockerOpenAiBackendRuntime(
        new BackendVariantDescriptor(
            "openvino",
            ConfigurationBackend.OpenVino,
            "OpenVINO",
            "OpenVINO Model Server container",
            "OpenVINO"),
        containerHost,
        httpClient)
{
    private const int ContainerPort = 8000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    protected override DockerBackendLaunch CreateLaunch(BackendLoadRequest request, int hostPort)
    {
        var configuration = request.Configuration.Deserialize<OpenVinoLoadRequest>(JsonOptions)
            ?? throw new ArgumentException("An OpenVINO load configuration is required.", nameof(request));
        var modelPath = Path.GetFullPath(request.ModelPath);
        if (!string.Equals(Path.GetFullPath(configuration.ModelPath), modelPath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The OpenVINO configuration model path does not match the backend request.", nameof(request));
        if (!File.Exists(modelPath) && !Directory.Exists(modelPath))
            throw new FileNotFoundException("The OpenVINO model path was not found.", modelPath);
        var targetDevice = configuration.Device.ToUpperInvariant();
        if (!IsSupportedTargetDevice(targetDevice))
            throw new ArgumentException("OpenVINO container inference requires CPU, GPU, MULTI:GPU, or NPU.", nameof(request));
        if ((targetDevice == "GPU" || targetDevice.StartsWith("GPU.", StringComparison.Ordinal)) &&
            !DockerContainerHost.HasIntelGpu())
            throw new NotSupportedException(
                "OpenVINO GPU container inference requires an Intel GPU visible through /sys/class/drm.");

        var modelName = Directory.Exists(modelPath)
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(modelPath))
            : Path.GetFileNameWithoutExtension(modelPath);
        if (string.IsNullOrWhiteSpace(modelName))
            throw new ArgumentException("The OpenVINO model path must have a model name.", nameof(request));

        var volumes = new List<DockerVolumeMount>();
        string modelContainerPath;
        if (Directory.Exists(modelPath))
        {
            volumes.Add(new DockerVolumeMount(modelPath, "/models"));
            modelContainerPath = "/models";
        }
        else
        {
            var modelDirectory = Path.GetDirectoryName(modelPath)
                ?? throw new ArgumentException("The OpenVINO model file has no parent directory.", nameof(request));
            volumes.Add(new DockerVolumeMount(modelDirectory, "/models"));
            modelContainerPath = $"/models/{Path.GetFileName(modelPath)}";
        }

        var arguments = new List<string>
        {
            "--model_path", modelContainerPath,
            "--model_name", modelName,
            "--task", "text_generation",
            "--target_device", targetDevice,
            "--rest_port", ContainerPort.ToString(CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrWhiteSpace(configuration.CacheDirectory))
        {
            var cacheDirectory = Path.GetFullPath(configuration.CacheDirectory);
            Directory.CreateDirectory(cacheDirectory);
            volumes.Add(new DockerVolumeMount(cacheDirectory, "/cache", ReadOnly: false));
            arguments.AddRange(["--cache_dir", "/cache"]);
        }

        if (targetDevice == "NPU" && configuration.Npu is { } npu)
        {
            if (npu.MaxPromptLength < 1 || npu.MinResponseLength < 1)
                throw new ArgumentOutOfRangeException(nameof(request), "OpenVINO NPU prompt and response lengths must be positive.");
            var pluginConfig = new Dictionary<string, object>
            {
                ["MAX_PROMPT_LEN"] = npu.MaxPromptLength,
                ["MIN_RESPONSE_LEN"] = npu.MinResponseLength,
                ["PREFILL_HINT"] = npu.PrefillHint,
                ["GENERATE_HINT"] = npu.GenerateHint
            };
            arguments.AddRange(["--plugin_config", JsonSerializer.Serialize(pluginConfig)]);
        }

        var devices = targetDevice == "CPU"
            ? []
            : Directory.Exists("/dev/dri")
                ? new[] { new DockerDevice("/dev/dri", "/dev/dri") }
                : [];
        if (targetDevice != "CPU" && devices.Length == 0)
            throw new DirectoryNotFoundException("OpenVINO GPU/NPU containers require the host /dev/dri device directory.");
        if (targetDevice == "NPU")
        {
            if (!Directory.Exists("/dev/accel"))
                throw new DirectoryNotFoundException("OpenVINO NPU containers require the host /dev/accel device directory.");
            devices = [.. devices, new DockerDevice("/dev/accel", "/dev/accel")];
        }

        var modelDirectoryPath = Directory.Exists(modelPath) ? modelPath : Path.GetDirectoryName(modelPath)!;
        var supportsImages = File.Exists(Path.Combine(modelDirectoryPath, "openvino_vision_embeddings_model.xml"));
        var modelSize = GetModelSize(modelPath);
        var deviceStatuses = configuration.Devices is { Count: > 0 }
            ? configuration.Devices
                .Where(device => device.Value.Enabled)
                .Select(device => new DeviceStatus(
                    device.Key,
                    targetDevice,
                    0,
                    null,
                    "Intel",
                    "OpenVINO"))
                .ToArray()
            : [new DeviceStatus(targetDevice, "OpenVINO", 0, null, "Intel", "OpenVINO")];

        return new DockerBackendLaunch(
            new DockerContainerRequest(
                $"esi-ai-openvino-{Guid.NewGuid():N}",
                "openvino/model_server@sha256:c2ef0467b8267fcc779d07502c0e35952fffaa0a93f6ef69b48178a106fb97a8",
                hostPort,
                ContainerPort,
                arguments,
                volumes,
                devices),
            modelName,
            modelPath,
            modelSize,
            0,
            0,
            deviceStatuses,
            new Dictionary<string, float>(),
            supportsImages);
    }

    private static ulong GetModelSize(string modelPath)
    {
        if (File.Exists(modelPath))
            return (ulong)new FileInfo(modelPath).Length;

        return Directory.EnumerateFiles(modelPath, "*", SearchOption.AllDirectories)
            .Aggregate(0UL, (total, file) => checked(total + (ulong)new FileInfo(file).Length));
    }

    private static bool IsSupportedTargetDevice(string targetDevice) =>
        targetDevice == "CPU" ||
        targetDevice == "NPU" ||
        IsGpuTarget(targetDevice) ||
        targetDevice.StartsWith("MULTI:", StringComparison.Ordinal) &&
        targetDevice[6..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(IsGpuTarget);

    private static bool IsGpuTarget(string targetDevice) =>
        targetDevice == "GPU" ||
        targetDevice.StartsWith("GPU.", StringComparison.Ordinal) &&
        int.TryParse(
            targetDevice[4..],
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var index) &&
        index >= 0;
}
