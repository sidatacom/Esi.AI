using System.Diagnostics;
using System.Globalization;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using LLama;
using LLama.Common;
using LLama.Native;
using Esi.AI.Core.Chat;
using Esi.AI.Models;

namespace Esi.AI.Core.ModelLoading;

public sealed class LlamaModelLoader : IDisposable
{
    private readonly string applicationDirectory;
    private readonly SemaphoreSlim loadLock = new(1, 1);
    private readonly Dictionary<string, LoadedModel> loadedModels = new(StringComparer.OrdinalIgnoreCase);
    private LLamaWeights? weights;
    private bool backendConfigured;
    private readonly ConcurrentQueue<string> loadLog = new();
    private readonly ConcurrentDictionary<LlamaChatSession, byte> chatSessions = new();
    private CancellationTokenSource? activeLoadCancellation;
    private string? configuredBackend;

    /// <summary>Creates a LLama model loader using the application's native runtime directory.</summary>
    /// <param name="applicationDirectory">Optional application directory containing the runtimes folder.</param>
    public LlamaModelLoader(string? applicationDirectory = null)
    {
        this.applicationDirectory = applicationDirectory ?? AppContext.BaseDirectory;
    }

    public bool IsLoaded => weights is not null;

    public string? LoadedModelPath { get; private set; }

    public float Progress { get; private set; }

    public ModelLoadStatus? Status { get; private set; }

    public bool SupportsImageInput(string? modelPath)
    {
        loadLock.Wait();
        try
        {
            var normalizedModelPath = string.IsNullOrWhiteSpace(modelPath)
                ? LoadedModelPath
                : Path.GetFullPath(modelPath);
            return normalizedModelPath is not null && loadedModels.TryGetValue(normalizedModelPath, out var model) && model.MtmdWeights?.SupportsVision == true;
        }
        finally
        {
            loadLock.Release();
        }
    }

    public ModelLoadStatus GetStatus()
    {
        var status = Status ?? CreateDiscoveryStatus(configuredBackend);
        return status with { LoadLog = string.Join(Environment.NewLine, loadLog) };
    }

    public LlamaChatSession CreateChatSession(string systemPrompt)
        => CreateChatSession(systemPrompt, LoadedModelPath);

    public LlamaChatSession CreateChatSession(string systemPrompt, string? modelPath)
    {
        loadLock.Wait();
        try
        {
            if (string.IsNullOrWhiteSpace(modelPath))
                throw new InvalidOperationException("Load a model before starting a chat.");

            var normalizedModelPath = Path.GetFullPath(modelPath);
            if (!loadedModels.TryGetValue(normalizedModelPath, out var loadedModel))
                throw new InvalidOperationException("The selected model is not loaded.");

            var parameters = new ModelParams(normalizedModelPath)
            {
                ContextSize = loadedModel.Status.ContextSize
            };
            var context = loadedModel.Weights.CreateContext(parameters);
            LlamaChatSession? session = null;
            session = new LlamaChatSession(context, systemPrompt, loadedModel.MtmdWeights, () => chatSessions.TryRemove(session!, out _));
            chatSessions.TryAdd(session, 0);
            return session;
        }
        finally
        {
            loadLock.Release();
        }
    }

    public async Task LoadAsync(string modelPath, string backend, int gpuLayerCount, uint contextSize = (uint)LlamaContextSize.Context128K, IReadOnlyDictionary<string, float>? vulkanDeviceWeights = null, LlamaLoadOptions? advanced = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            throw new ArgumentException("A model path is required.", nameof(modelPath));
        }

        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("The model file was not found.", modelPath);
        }

        if (!string.Equals(Path.GetExtension(modelPath), ".gguf", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The model file must use the .gguf extension.", nameof(modelPath));
        }

        if (gpuLayerCount < -1)
        {
            throw new ArgumentOutOfRangeException(nameof(gpuLayerCount), "GPU layers must be -1 (all layers) or greater.");
        }

        if (!Enum.IsDefined((LlamaContextSize)contextSize))
        {
            throw new ArgumentOutOfRangeException(nameof(contextSize), "The context size must be one of the supported values.");
        }

        if (!string.Equals(backend, "SYCL", StringComparison.OrdinalIgnoreCase))
            BackendRuntimePaths.PrependLibraryPath(BackendRuntimePaths.GetLlamaDirectory(backend, applicationDirectory));
        new BackendPrerequisiteProvisioner().EnsureLlamaReady(backend, applicationDirectory);
        advanced ??= new();
        if (string.Equals(backend, "SYCL", StringComparison.OrdinalIgnoreCase))
            BackendRuntimePaths.PrepareSyclRuntimeEnvironment(applicationDirectory);
        ConfigureSyclDeviceSelector(backend, advanced.Devices);
        ConfigureBackend(backend);
        if (string.Equals(backend, "SYCL", StringComparison.OrdinalIgnoreCase) && CreateBackendDeviceStatuses(backend).Count == 0)
        {
            throw new InvalidOperationException(
                "The SYCL backend was selected, but no SYCL device is available. Install the matching Intel oneAPI/Level Zero runtime for libggml-sycl.so before loading a SYCL model.");
        }

        while (loadLog.TryDequeue(out _))
        {
        }

        await loadLock.WaitAsync(cancellationToken);

        try
        {
            activeLoadCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var loadCancellationToken = activeLoadCancellation.Token;
            Progress = 0;
            var backendDevices = ResolveBackendDevices(backend, advanced.Devices);
            var parameters = new ModelParams(Path.GetFullPath(modelPath))
            {
                GpuLayerCount = string.Equals(backend, "SYCL", StringComparison.OrdinalIgnoreCase) ? -1 : gpuLayerCount,
                ContextSize = contextSize,
                SplitMode = GPUSplitMode.Layer,
                Devices = backendDevices,
                SeqMax = advanced.SeqMax,
                RecurrentRollbackSnapshots = advanced.RecurrentRollbackSnapshots,
                LoadMode = ResolveLoadMode(advanced.UseMemorymap, advanced.UseDirectIO, advanced.UseMemoryLock),
                Threads = advanced.Threads,
                BatchThreads = advanced.BatchThreads,
                BatchSize = advanced.BatchSize,
                UBatchSize = advanced.UBatchSize,
                Embeddings = advanced.Embeddings,
                NoKqvOffload = advanced.NoKqvOffload,
                FlashAttention = advanced.FlashAttention,
                VocabOnly = advanced.VocabOnly,
                OpOffload = advanced.OpOffload,
                SwaFull = advanced.SwaFull,
                KVUnified = advanced.KVUnified,
                RopeFrequencyBase = advanced.RopeFrequencyBase,
                RopeFrequencyScale = advanced.RopeFrequencyScale,
                YarnExtrapolationFactor = advanced.YarnExtrapolationFactor,
                YarnAttentionFactor = advanced.YarnAttentionFactor,
                YarnBetaFast = advanced.YarnBetaFast,
                YarnBetaSlow = advanced.YarnBetaSlow,
                YarnOriginalContext = advanced.YarnOriginalContext
            };
            var deviceWeights = vulkanDeviceWeights ?? new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            var enabledDevices = deviceWeights
                .Where(device => device.Value > 0)
                .Select(device => device.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (string.Equals(backend, "VULKAN", StringComparison.OrdinalIgnoreCase))
            {
                parameters.TensorSplits.Clear();
                var splitIndex = 0;
                foreach (var device in deviceWeights
                    .Where(device => device.Value > 0)
                    .OrderBy(device => GetVulkanDeviceIndex(device.Key)))
                {
                    if (splitIndex >= parameters.TensorSplits.Length)
                        break;

                    parameters.TensorSplits[splitIndex++] = device.Value;
                }

                if (enabledDevices.Count == 0)
                {
                    parameters.GpuLayerCount = 0;
                }
            }
            var mmprojPath = ResolveMmprojPath(parameters.ModelPath, advanced.MmprojPath);
            LLamaWeights loadedWeights;
            try
            {
                loadedWeights = await LLamaWeights.LoadFromFileAsync(
                    parameters,
                    loadCancellationToken,
                    new Progress<float>(value => Progress = value));
            }
            catch
            {
                Status = CreateStatus(parameters.ModelPath, backend, parameters.GpuLayerCount, parameters.ContextSize ?? contextSize, 0, deviceWeights, advanced.Devices, false);
                throw;
            }

            MtmdWeights? loadedMmproj = null;
            try
            {
                if (mmprojPath is not null)
                {
                    var mtmdParameters = MtmdContextParams.Default();
                    mtmdParameters.UseGpu = IsGpuBackend(backend) && parameters.GpuLayerCount > 0;
                    loadedMmproj = await MtmdWeights.LoadFromFileAsync(mmprojPath, loadedWeights, mtmdParameters, loadCancellationToken);
                }
            }
            catch
            {
                loadedWeights.Dispose();
                throw;
            }

            if (loadedModels.Remove(parameters.ModelPath, out var previousModel))
                previousModel.Dispose();

            var loadedModel = new LoadedModel(loadedWeights, loadedMmproj, CreateStatus(parameters.ModelPath, backend, parameters.GpuLayerCount, parameters.ContextSize ?? contextSize, loadedWeights.SizeInBytes, deviceWeights, advanced.Devices, true));
            loadedModels[parameters.ModelPath] = loadedModel;
            weights = loadedWeights;
            LoadedModelPath = parameters.ModelPath;
            Status = loadedModel.Status with { LoadedModels = CreateLoadedModelStatuses() };
        }
        finally
        {
            activeLoadCancellation?.Dispose();
            activeLoadCancellation = null;
            loadLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        activeLoadCancellation?.Cancel();
        await loadLock.WaitAsync(CancellationToken.None);
        try
        {
            DisposeChatSessions();
            foreach (var model in loadedModels.Values)
                model.Dispose();
            loadedModels.Clear();
            weights = null;
            weights = null;
            LoadedModelPath = null;
            Progress = 0;
            while (loadLog.TryDequeue(out _))
            {
            }
            Status = CreateDiscoveryStatus(configuredBackend);
        }
        finally
        {
            loadLock.Release();
        }
    }

    public async Task UnloadAsync(string modelPath, CancellationToken cancellationToken = default)
    {
        await loadLock.WaitAsync(cancellationToken);
        try
        {
            if (!loadedModels.Remove(Path.GetFullPath(modelPath), out var model))
                return;

            model.Dispose();
            var current = loadedModels.Values.LastOrDefault();
            weights = current?.Weights;
            LoadedModelPath = current?.Status.ModelPath;
            Status = current is null
                ? CreateDiscoveryStatus(configuredBackend)
                : current.Status with { LoadedModels = CreateLoadedModelStatuses() };
        }
        finally
        {
            loadLock.Release();
        }
    }

    private static int GetVulkanDeviceIndex(string deviceName) =>
        int.TryParse(deviceName.TrimStart("Vulkan".ToCharArray()), out var index) ? index : int.MaxValue;

    private static List<string> ResolveBackendDevices(string backend, IReadOnlyList<string>? requestedDevices)
    {
        if (requestedDevices is not { Count: > 0 })
            return [];

        var availableDevices = Enumerable.Range(0, checked((int)NativeApi.ggml_backend_dev_count()))
            .Select(index => Marshal.PtrToStringAnsi(NativeApi.ggml_backend_dev_name(NativeApi.ggml_backend_dev_get((nuint)index))))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var prefix = backend.Trim().ToUpperInvariant();
        return requestedDevices
            .Select(device => ResolveBackendDeviceAlias(prefix, device, availableDevices))
            .ToList();
    }

    private static LLamaLoadMode ResolveLoadMode(bool useMemorymap, bool useDirectIo, bool useMemoryLock) =>
        useDirectIo ? LLamaLoadMode.DirectIO :
        useMemoryLock && useMemorymap ? LLamaLoadMode.MemoryMapAndLock :
        useMemoryLock ? LLamaLoadMode.MemoryLock :
        useMemorymap ? LLamaLoadMode.MemoryMap :
        LLamaLoadMode.None;

    private static string ResolveBackendDeviceAlias(string backend, string device, IReadOnlySet<string> availableDevices)
    {
        if (availableDevices.Contains(device))
            return device;

        throw new ArgumentException(
            $"Backend device '{device}' was not found. Available {backend} devices: {string.Join(", ", availableDevices.Where(name => name.StartsWith(backend, StringComparison.OrdinalIgnoreCase)))}.",
            nameof(ModelParams.Devices));
    }

    private ModelLoadStatus CreateStatus(string modelPath, string backend, int gpuLayerCount, uint contextSize, ulong modelSize, IReadOnlyDictionary<string, float> deviceWeights, IReadOnlyList<string>? requestedDevices, bool isModelLoaded)
    {
        var nativeLog = string.Join(Environment.NewLine, loadLog);
        var normalizedBackend = backend.Trim().ToUpperInvariant();
        IReadOnlyList<DeviceStatus> discoveredDevices = normalizedBackend switch
        {
            "VULKAN" => CreateDiscoveryStatus(normalizedBackend).Devices,
            "CUDA" or "SYCL" => CreateBackendDeviceStatuses(normalizedBackend),
            _ => []
        };
        IReadOnlyList<DeviceStatus> loadedDevices = normalizedBackend switch
        {
            "VULKAN" => ParseVulkanDevices(nativeLog),
            "CUDA" or "SYCL" => ParseGpuDeviceStatuses(nativeLog, normalizedBackend, requestedDevices),
            _ => []
        };
        IReadOnlyList<DeviceStatus> devices = normalizedBackend is "VULKAN" or "CUDA" or "SYCL"
            ? MergeDevices(loadedDevices, discoveredDevices)
            : [];
        var cpuBufferMiB = ParseCpuBufferMiB(nativeLog);
        return new ModelLoadStatus(
            modelPath,
            normalizedBackend,
            gpuLayerCount,
            contextSize,
            modelSize,
            devices.Count,
            devices,
            cpuBufferMiB,
            nativeLog,
            deviceWeights.OrderBy(device => device.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(device => device.Key, device => device.Value, StringComparer.OrdinalIgnoreCase),
            isModelLoaded,
            CreateLoadedModelStatuses());
    }

    private IReadOnlyList<LoadedModelStatus> CreateLoadedModelStatuses() =>
        loadedModels.Values.Select(model => new LoadedModelStatus(
            model.Status.ModelPath!,
            ConfigurationBackend.Llama,
            model.Status.Backend,
            model.Status.GpuLayerCount,
            model.Status.ContextSize,
            model.Status.ModelSizeInBytes,
            model.Status.Devices,
            model.Status.CpuModelBufferMiB)).ToArray();

    private static IReadOnlyList<DeviceStatus> MergeDevices(
        IReadOnlyList<DeviceStatus> loadedDevices,
        IReadOnlyList<DeviceStatus> discoveredDevices)
    {
        return discoveredDevices
            .Concat(loadedDevices)
            .GroupBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var discovered = group.FirstOrDefault(device => device.MemoryCapacityMiB is not null);
                var loaded = group.Last();
                return loaded with
                {
                    DeviceCaption = loaded.DeviceCaption ?? discovered?.DeviceCaption,
                    Vendor = loaded.Vendor ?? discovered?.Vendor,
                    Driver = loaded.Driver ?? discovered?.Driver,
                    MemoryCapacityMiB = loaded.MemoryCapacityMiB ?? discovered?.MemoryCapacityMiB
                };
            })
            .OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<DeviceStatus> CreateBackendDeviceStatuses(string backend)
    {
        var prefix = backend.Trim().ToUpperInvariant() switch
        {
            "VULKAN" => "VULKAN",
            "CUDA" => "CUDA",
            "SYCL" => "SYCL",
            _ => string.Empty
        };
        if (prefix.Length == 0)
            return [];

        var devices = new List<DeviceStatus>();
        for (nuint index = 0; index < NativeApi.ggml_backend_dev_count(); index++)
        {
            var device = NativeApi.ggml_backend_dev_get(index);
            var name = Marshal.PtrToStringAnsi(NativeApi.ggml_backend_dev_name(device));
            if (string.IsNullOrWhiteSpace(name) || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            devices.Add(new DeviceStatus(
                name,
                name,
                0,
                null,
                prefix is "CUDA" ? "NVIDIA" : "Intel",
                $"{prefix} native runtime"));
        }

        return devices;
    }

    internal static IReadOnlyList<DeviceStatus> ParseGpuDeviceStatuses(
        string nativeLog,
        string backend,
        IReadOnlyList<string>? requestedDevices)
    {
        var prefix = backend.Trim().ToUpperInvariant();
        if (prefix is not ("CUDA" or "SYCL"))
            return [];

        var devicePattern = $"{Regex.Escape(prefix)}\\d+";
        var assignedLayers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Regex.Matches(
            nativeLog,
            $@"layer\s+\d+\s+assigned to device (?<device>{devicePattern})",
            RegexOptions.IgnoreCase))
        {
            var device = match.Groups["device"].Value;
            assignedLayers[device] = assignedLayers.GetValueOrDefault(device) + 1;
        }

        var modelBuffers = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Regex.Matches(
            nativeLog,
            $@"(?<device>{devicePattern}) model buffer size\s*=\s*(?<size>[0-9.]+)\s*MiB",
            RegexOptions.IgnoreCase))
        {
            if (double.TryParse(match.Groups["size"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size))
                modelBuffers[match.Groups["device"].Value] = size;
        }

        if (assignedLayers.Count == 0 && requestedDevices is { Count: 1 } &&
            requestedDevices[0].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            var offloadMatch = Regex.Match(
                nativeLog,
                @"offloaded\s+(?<layers>\d+)\s*/\s*\d+\s+layers to GPU",
                RegexOptions.IgnoreCase);
            if (int.TryParse(offloadMatch.Groups["layers"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var layerCount))
                assignedLayers[requestedDevices[0]] = layerCount;
        }

        return assignedLayers.Keys.Concat(modelBuffers.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(device => new DeviceStatus(
                device,
                null,
                assignedLayers.GetValueOrDefault(device),
                modelBuffers.TryGetValue(device, out var size) ? size : null,
                prefix == "CUDA" ? "NVIDIA" : "Intel",
                $"{prefix} native runtime"))
            .ToArray();
    }

    private static IReadOnlyList<DeviceStatus> ParseVulkanDevices(string nativeLog)
    {
        var devices = new Dictionary<string, (int Layers, double? MemoryMiB, string? Description)>();
        foreach (Match match in Regex.Matches(nativeLog, @"(?:found|using)\s+(?:Vulkan\d+\s*:\s*)?(.+?)(?=\r?$)", RegexOptions.IgnoreCase | RegexOptions.Multiline))
        {
            var description = match.Groups[1].Value.Trim();
            if (description.Contains("Vulkan", StringComparison.OrdinalIgnoreCase))
            {
                var name = Regex.Match(description, @"\bVulkan\d+\b", RegexOptions.IgnoreCase).Value;
                if (!string.IsNullOrWhiteSpace(name))
                    devices[name] = (0, null, description);
            }
        }
        foreach (Match match in Regex.Matches(nativeLog, @"layer\s+\d+ assigned to device (Vulkan\d+)", RegexOptions.IgnoreCase))
        {
            var name = match.Groups[1].Value;
            devices.TryGetValue(name, out var status);
            devices[name] = (status.Layers + 1, status.MemoryMiB, status.Description);
        }

        foreach (Match match in Regex.Matches(nativeLog, @"(Vulkan\d+) model buffer size\s*=\s*([0-9.]+)\s*MiB", RegexOptions.IgnoreCase))
        {
            var name = match.Groups[1].Value;
            devices.TryGetValue(name, out var status);
            devices[name] = (status.Layers, double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), status.Description);
        }

        return devices
            .OrderBy(item => item.Key, StringComparer.Ordinal)
            .Select(item => new DeviceStatus(item.Key, item.Value.Description, item.Value.Layers, item.Value.MemoryMiB))
            .ToArray();
    }

    private static double? ParseCpuBufferMiB(string nativeLog)
    {
        var match = Regex.Match(nativeLog, @"CPU(?:_Mapped)? model buffer size\s*=\s*([0-9.]+)\s*MiB", RegexOptions.IgnoreCase);
        return match.Success ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    private static ModelLoadStatus CreateDiscoveryStatus(string? backend = null)
    {
        var normalizedBackend = string.IsNullOrWhiteSpace(backend) ? "VULKAN" : backend.Trim().ToUpperInvariant();
        var devices = new List<DeviceStatus>();
        if (normalizedBackend == "VULKAN")
        {
            if (FindExecutable("vulkaninfo") is null)
                return CreateDiscoveryStatusWithoutExternalProbe(normalizedBackend, devices);

            try
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "vulkaninfo",
                    Arguments = string.Empty,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (process is not null)
                {
                    var outputTask = process.StandardOutput.ReadToEndAsync();
                    var errorTask = process.StandardError.ReadToEndAsync();
                    process.WaitForExit(5000);
                    var output = outputTask.GetAwaiter().GetResult();
                    var error = errorTask.GetAwaiter().GetResult();
                    devices.AddRange(ParseDiscoveredVulkanDevices(output + Environment.NewLine + error));
                }
            }
            catch (Exception)
            {
            }
        }
        else
        {
            devices.AddRange(CreateBackendDeviceStatuses(normalizedBackend));
        }

        return new ModelLoadStatus(
            null,
            normalizedBackend,
            0,
            (uint)LlamaContextSize.Context128K,
            0,
            devices.Count,
            devices,
            null,
            string.Empty,
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase),
            false,
            []);
    }

    private static ModelLoadStatus CreateDiscoveryStatusWithoutExternalProbe(string backend, IReadOnlyList<DeviceStatus> devices)
    {
        return new ModelLoadStatus(
            null,
            backend,
            0,
            (uint)LlamaContextSize.Context128K,
            0,
            devices.Count,
            devices,
            null,
            string.Empty,
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase),
            false,
            []);
    }

    private static string? FindExecutable(string command)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
            return null;

        return path.Split(Path.PathSeparator)
            .Select(directory => Path.Combine(directory, command))
            .FirstOrDefault(IsExecutable);
    }

    private static bool IsExecutable(string path)
    {
        if (!File.Exists(path))
            return false;

        return !OperatingSystem.IsLinux()
            || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
    }

    private static IReadOnlyList<DeviceStatus> ParseDiscoveredVulkanDevices(string output)
    {
        var devices = new List<DeviceStatus>();
        foreach (Match match in Regex.Matches(output, @"(?ms)^GPU(?<index>\d+):\s*(?<block>.*?)(?=^GPU\d+:|\z)"))
        {
            var block = match.Groups["block"].Value;
            var description = Regex.Match(block, @"(?m)^\s*deviceName\s*=\s*(.+)$").Groups[1].Value.Trim();
            if (string.IsNullOrWhiteSpace(description) || description.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase))
                continue;

            var memoryMatch = Regex.Match(block, @"(?m)^\s*memoryHeaps\[\d+\]:\s*\r?\n\s*size\s*=\s*(\d+)");
            var memoryCapacityMiB = memoryMatch.Success && long.TryParse(memoryMatch.Groups[1].Value, out var bytes)
                ? bytes / 1024d / 1024d
                : (double?)null;
            var vendor = description.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                ? "Intel"
                : description.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? "NVIDIA" : null;
            devices.Add(new DeviceStatus(
                $"Vulkan{match.Groups["index"].Value}",
                description,
                0,
                null,
                vendor,
                vendor is null ? null : $"{vendor} Vulkan driver",
                memoryCapacityMiB));
        }

        return devices;
    }

    private void ConfigureBackend(string backend)
    {
        var normalizedBackend = backend.Trim().ToUpperInvariant();
        if (backendConfigured)
        {
            if (!string.Equals(configuredBackend, normalizedBackend, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"LLamaSharp native backend is process-wide and is already configured as '{configuredBackend}'. Restart the process before selecting '{normalizedBackend}'.");
            return;
        }

        switch (normalizedBackend)
        {
            case "VULKAN":
                NativeLibraryConfig.All.WithCuda(false).WithVulkan().WithSycl(false).WithLogCallback(HandleNativeLog);
                break;
            case "CUDA":
                NativeLibraryConfig.All.WithCuda().WithVulkan(false).WithSycl(false).WithAutoFallback(false).WithLogCallback(HandleNativeLog);
                break;
            case "SYCL":
                NativeLibraryConfig.All.WithCuda(false).WithVulkan(false).WithSycl().WithAutoFallback(false).WithLogCallback(HandleNativeLog);
                break;
            case "CPU":
                NativeLibraryConfig.All.WithCuda(false).WithVulkan(false).WithSycl(false).WithLogCallback(HandleNativeLog);
                break;
            default:
                throw new ArgumentException("Backend must be Vulkan, CUDA, SYCL, or CPU.", nameof(backend));
        }

        backendConfigured = true;
        configuredBackend = normalizedBackend;
    }

    private static void ConfigureSyclDeviceSelector(string backend, IReadOnlyList<string>? requestedDevices)
    {
        if (!string.Equals(backend, "SYCL", StringComparison.OrdinalIgnoreCase))
            return;

        var selectors = requestedDevices?
            .Select(device => Regex.Match(device, @"^SYCL(?<index>\d+)$", RegexOptions.IgnoreCase))
            .Where(match => match.Success)
            .Select(match => int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture))
            .ToArray() ?? [];
        Environment.SetEnvironmentVariable(
            "ONEAPI_DEVICE_SELECTOR",
            "level_zero:gpu");
    }

    private static bool IsGpuBackend(string backend) =>
        backend.Equals("VULKAN", StringComparison.OrdinalIgnoreCase) ||
        backend.Equals("CUDA", StringComparison.OrdinalIgnoreCase) ||
        backend.Equals("SYCL", StringComparison.OrdinalIgnoreCase);

    private void HandleNativeLog(LLamaLogLevel level, string message)
    {
        loadLog.Enqueue(message.TrimEnd());
    }

    public void Dispose()
    {
        activeLoadCancellation?.Cancel();
        DisposeChatSessions();
        foreach (var model in loadedModels.Values)
            model.Dispose();
        loadedModels.Clear();
        weights = null;
        activeLoadCancellation?.Dispose();
        loadLock.Dispose();
    }

    private void DisposeChatSessions()
    {
        foreach (var session in chatSessions.Keys)
            session.Dispose();
        chatSessions.Clear();
    }

    private static string? ResolveMmprojPath(string modelPath, string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var fullPath = Path.GetFullPath(configuredPath.Trim());
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("The configured multimodal projector file was not found.", fullPath);
            return fullPath;
        }

        var directory = Path.GetDirectoryName(modelPath);
        return directory is null || !Directory.Exists(directory)
            ? null
            : Directory.EnumerateFiles(directory)
                .Where(path => Path.GetFileName(path).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase))
                .Where(path => string.Equals(Path.GetExtension(path), ".gguf", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
    }

    private sealed record LoadedModel(LLamaWeights Weights, MtmdWeights? MtmdWeights, ModelLoadStatus Status) : IDisposable
    {
        public void Dispose()
        {
            MtmdWeights?.Dispose();
            Weights.Dispose();
        }
    }
}

public sealed record LlamaLoadOptions(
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
    string? MmprojPath = null,
    IReadOnlyList<string>? Devices = null);
