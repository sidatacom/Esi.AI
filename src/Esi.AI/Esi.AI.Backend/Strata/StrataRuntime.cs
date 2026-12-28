using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;

namespace Esi.AI.Backend.Strata;

/// <summary>Runs Strata in its upstream Docker image and uses its authenticated OpenAI API.</summary>
public sealed class StrataDockerRuntime : DockerOpenAiBackendRuntime
{
    private const int ContainerPort = 8080;
    private const uint MinimumContextSize = 131072;
    private const string IntelImage = "ghcr.io/niko1221/strata:0.2.38-sycl";
    private const string NvidiaImage = "ghcr.io/niko1221/strata:0.2.38-cuda12";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Gets the stable Strata runtime identity.</summary>
    public static BackendVariantDescriptor RuntimeDescriptor { get; } = new(
        "strata.intel",
        ConfigurationBackend.Strata,
        "Strata",
        "Strata",
        "Intel SYCL / NVIDIA CUDA");

    public static BackendVariantDescriptor NvidiaRuntimeDescriptor { get; } = new(
        "strata.nvidia",
        ConfigurationBackend.Strata,
        "Strata NVIDIA",
        "Strata",
        "NVIDIA CUDA");

    public StrataDockerRuntime(
        IDockerContainerHost? containerHost = null,
        HttpClient? httpClient = null)
        : this(RuntimeDescriptor, containerHost, httpClient)
    {
    }

    public StrataDockerRuntime(
        BackendVariantDescriptor descriptor,
        IDockerContainerHost? containerHost = null,
        HttpClient? httpClient = null)
        : base(descriptor, containerHost, httpClient)
    {
    }

    /// <inheritdoc />
    protected override DockerBackendLaunch CreateLaunch(BackendLoadRequest request, int hostPort)
    {
        var configuration = ReadConfiguration(request, Descriptor.Id);
        ValidateContextSize(configuration.ContextSize);
        ValidateConfiguration(configuration);
        var isNvidia = string.Equals(configuration.Backend, "nvidia", StringComparison.OrdinalIgnoreCase);
        if (!isNvidia && !DockerContainerHost.HasIntelGpu())
            throw new NotSupportedException(
                "Strata Intel container inference requires an Intel GPU visible through /sys/class/drm.");
        var model = ResolveModel(request.ModelPath);
        var dataRoot = ResolveDataRoot(configuration.ContainerDataDirectory);
        Directory.CreateDirectory(dataRoot);

        var apiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PORT"] = ContainerPort.ToString(CultureInfo.InvariantCulture),
            ["API_KEY"] = apiKey,
            ["PRESET"] = string.IsNullOrWhiteSpace(configuration.Preset) ? "docker" : configuration.Preset,
            ["MODEL_PATH"] = model.ContainerPath,
            ["CONTEXT"] = configuration.ContextSize.ToString(CultureInfo.InvariantCulture),
            ["KV"] = configuration.Kv,
            ["PARALLEL"] = configuration.ParallelRequests.ToString(CultureInfo.InvariantCulture),
            ["VISION"] = configuration.Vision,
            ["DRAFTING"] = configuration.Drafting,
            ["LOOP"] = configuration.Loop,
            ["TUNE"] = configuration.Tune,
            ["TUNE_ALLOW_SMALL"] = configuration.TuneAllowSmall ? "1" : "0",
            ["RETUNE"] = configuration.Retune ? "1" : "0"
        };
        if (!model.IsPreparedStrataFile)
        {
            environment["FAMILY"] = configuration.Family;
            environment["MODEL"] = configuration.Model;
        }
        AddOptionalEnvironment(environment, "DRAFT_VOCAB", configuration.DraftVocab);
        AddOptionalEnvironment(environment, "GPU", configuration.Gpu);
        AddOptionalEnvironment(environment, "GPU_ROLES", configuration.GpuRoles);
        if (configuration.SetValues is { Count: > 0 })
            environment["STRATA_SET"] = string.Join(' ', configuration.SetValues
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim()));

        var volumes = new List<DockerVolumeMount>
        {
            new(dataRoot, "/data", ReadOnly: false),
            new(model.HostDirectory, "/models", ReadOnly: true)
        };
        if (!string.IsNullOrWhiteSpace(configuration.DataDir))
        {
            var configuredDataDirectory = Path.GetFullPath(configuration.DataDir);
            Directory.CreateDirectory(configuredDataDirectory);
            volumes.Add(new DockerVolumeMount(
                configuredDataDirectory,
                "/data/Strata-data",
                ReadOnly: false));
        }

        var hostDevices = isNvidia
            ? []
            : new[] { new DockerDevice("/dev/dri", "/dev/dri") };
        var nvidiaDeviceIds = isNvidia ? ResolveNvidiaDeviceIds(configuration.Gpu) : [];
        var selectedDevices = CreateDeviceStatuses(configuration.Backend, configuration.Gpu);
        return new DockerBackendLaunch(
            new DockerContainerRequest(
                $"esi-ai-strata-{Guid.NewGuid():N}",
                isNvidia ? NvidiaImage : IntelImage,
                hostPort,
                ContainerPort,
                [],
                volumes,
                hostDevices,
                environment,
                UseAllNvidiaGpus: isNvidia,
                NvidiaGpuDeviceIds: nvidiaDeviceIds,
                SharedMemorySize: "2g",
                MemlockUnlimited: true,
                StopTimeoutSeconds: 120,
                Entrypoint: isNvidia ? null : "/bin/sh",
                EntrypointArguments: isNvidia
                    ? null
                    : [
                        "-lc",
                        "cp /opt/strata/entrypoint.sh /tmp/esi-strata-entrypoint.sh && " +
                        "sed -i 's|components engine --output json|components engine --backend sycl --output json|g' " +
                        "/tmp/esi-strata-entrypoint.sh && exec /bin/sh /tmp/esi-strata-entrypoint.sh"
                    ]),
            ExpectedModelId: null,
            model.HostModelPath,
            model.SizeInBytes,
            configuration.ContextSize,
            0,
            selectedDevices,
            new Dictionary<string, float>(),
            SupportsImageInput: false,
            ApiKey: apiKey,
            StartupTimeout: configuration.StartupTimeout ?? TimeSpan.FromMinutes(30),
            RequiresImageInput: !string.Equals(configuration.Vision, "off", StringComparison.OrdinalIgnoreCase));
    }

    internal static StrataLoadRequest ReadConfiguration(BackendLoadRequest request)
    {
        return ReadConfiguration(request, RuntimeDescriptor.Id);
    }

    internal static StrataLoadRequest ReadConfiguration(BackendLoadRequest request, string expectedVariantId)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(request.VariantId, expectedVariantId, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"This runtime supports only '{expectedVariantId}'.", nameof(request));
        if (request.Configuration.ValueKind is not JsonValueKind.Object)
            throw new ArgumentException("A Strata container configuration object is required.", nameof(request));

        try
        {
            var configuration = request.Configuration.Deserialize<StrataLoadRequest>(JsonOptions)
                ?? throw new ArgumentException("A Strata container configuration object is required.", nameof(request));
            if (string.IsNullOrWhiteSpace(configuration.ModelPath))
                throw new ArgumentException("A Strata model path is required.", nameof(request));
            if (string.Equals(configuration.Backend, "intel", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(configuration.Backend, "nvidia", StringComparison.OrdinalIgnoreCase))
            {
                var normalizedBackend = string.Equals(expectedVariantId, NvidiaRuntimeDescriptor.Id, StringComparison.OrdinalIgnoreCase)
                    ? "nvidia"
                    : "intel";
                configuration = configuration with { Backend = normalizedBackend };
                var legacyMtpEnabled = request.Configuration.TryGetProperty("mtp", out var mtp) &&
                    mtp.ValueKind == JsonValueKind.String &&
                    string.Equals(mtp.GetString(), "on", StringComparison.OrdinalIgnoreCase);
                var drafting = legacyMtpEnabled &&
                    string.Equals(configuration.Drafting, "off", StringComparison.OrdinalIgnoreCase)
                        ? "auto"
                        : configuration.Drafting;
                return configuration with { ModelPath = request.ModelPath, Drafting = drafting };
            }
            throw new ArgumentException("The Strata compute backend must be 'intel' or 'nvidia'.", nameof(request));
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("The Strata container configuration is invalid.", nameof(request), exception);
        }
    }

    internal static void ValidateContextSize(uint contextSize)
    {
        if (contextSize < MinimumContextSize)
            throw new ArgumentOutOfRangeException(nameof(contextSize), contextSize,
                $"Strata requires a context size of at least {MinimumContextSize} tokens.");
    }

    private static void ValidateConfiguration(StrataLoadRequest configuration)
    {
        if (configuration.ParallelRequests is < 1 or > 8)
            throw new ArgumentOutOfRangeException(nameof(configuration), "Strata parallel requests must be between 1 and 8.");
        if (!new[] { "off", "auto", "mtp", "dflash2" }.Contains(configuration.Drafting, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Strata drafting must be off, auto, mtp, or dflash2.", nameof(configuration));
        if (!new[] { "off", "on", "gpu", "cpu" }.Contains(configuration.Vision, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Strata vision must be off, on, gpu, or cpu.", nameof(configuration));
        if (!new[] { "off", "on" }.Contains(configuration.Loop, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Strata loop must be off or on.", nameof(configuration));
        if (!new[] { "skip", "quick", "thorough" }.Contains(configuration.Tune, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Strata tuning must be skip, quick, or thorough.", nameof(configuration));
        if (!string.IsNullOrWhiteSpace(configuration.Gpu) && !string.IsNullOrWhiteSpace(configuration.GpuRoles))
            throw new ArgumentException("Configure Strata GPU or GPU roles, not both.", nameof(configuration));
        if (configuration.SetValues is { } setValues &&
            setValues.Any(value => string.IsNullOrWhiteSpace(value) || !value.Contains('=') || value.Any(char.IsWhiteSpace)))
            throw new ArgumentException("Each Strata advanced setting must be one KEY=VALUE token without whitespace.", nameof(configuration));
    }

    internal static DeviceStatus[] CreateDeviceStatuses(string backend, string? gpu)
    {
        var (route, vendor, driver) = backend.ToLowerInvariant() switch
        {
            "intel" => ("xpu", "Intel", "Strata SYCL"),
            "nvidia" => ("cuda", "NVIDIA", "Strata CUDA"),
            _ => throw new ArgumentException($"Unsupported Strata compute backend '{backend}'.", nameof(backend))
        };
        var gpuIndices = ParseGpuIndices(gpu);
        if (gpuIndices.Count == 0)
            gpuIndices = [0];
        return gpuIndices
            .Select(index => new DeviceStatus(
                $"{route}:{index.ToString(CultureInfo.InvariantCulture)}",
                vendor,
                0,
                null,
                vendor,
                driver))
            .ToArray();
    }

    private static ModelSource ResolveModel(string requestedPath)
    {
        var modelPath = requestedPath.Trim();
        if (File.Exists(modelPath))
        {
            var fullPath = Path.GetFullPath(modelPath);
            return new(
                fullPath,
                Path.GetDirectoryName(fullPath)!,
                $"/models/{Path.GetFileName(fullPath)}",
                string.Equals(Path.GetExtension(fullPath), ".strata", StringComparison.OrdinalIgnoreCase),
                (ulong)new FileInfo(fullPath).Length);
        }
        if (Directory.Exists(modelPath))
        {
            var fullPath = Path.GetFullPath(modelPath);
            var containsStrataFile = Directory.EnumerateFiles(fullPath, "*.strata", SearchOption.TopDirectoryOnly).Any();
            return new(fullPath, fullPath, "/models", containsStrataFile, GetDirectorySize(fullPath));
        }
        throw new FileNotFoundException("The Strata model file or directory was not found.", modelPath);
    }

    private static string ResolveDataRoot(string? configuredDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredDirectory))
        {
            var configuredPath = Path.GetFullPath(configuredDirectory);
            Directory.CreateDirectory(configuredPath);
            return configuredPath;
        }

        var configuredDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dataHome = string.IsNullOrWhiteSpace(configuredDataHome)
            ? !string.IsNullOrWhiteSpace(userProfile)
                ? Path.Combine(userProfile, ".local", "share")
                : throw new InvalidOperationException("Set XDG_DATA_HOME or configure a Strata data directory.")
            : configuredDataHome;
        return Path.Combine(dataHome, "strata");
    }

    private static IReadOnlyList<string> ResolveNvidiaDeviceIds(string? gpu) =>
        ParseGpuIndices(gpu)
            .Select(index => index.ToString(CultureInfo.InvariantCulture))
            .ToArray();

    private static IReadOnlyList<int> ParseGpuIndices(string? gpu)
    {
        if (string.IsNullOrWhiteSpace(gpu))
            return [];
        var indices = new List<int>();
        foreach (var value in gpu.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index < 0)
                throw new ArgumentException($"Invalid Strata GPU index '{value}'.", nameof(gpu));
            if (!indices.Contains(index))
                indices.Add(index);
        }
        return indices;
    }

    private static void AddOptionalEnvironment(IDictionary<string, string> environment, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            environment[key] = value.Trim();
    }

    private static ulong GetDirectorySize(string path) =>
        Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Aggregate(0UL, (total, file) => checked(total + (ulong)new FileInfo(file).Length));

    private sealed record ModelSource(
        string HostModelPath,
        string HostDirectory,
        string ContainerPath,
        bool IsPreparedStrataFile,
        ulong SizeInBytes);
}
