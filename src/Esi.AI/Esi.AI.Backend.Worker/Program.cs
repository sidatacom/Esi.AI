using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Backend.Vllm.Cuda12;
using Esi.AI.Backend.Vllm.Xpu;
using Esi.AI.Core.ModelLoading;
using Esi.AI.Models;

namespace Esi.AI.Backend.Worker;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<int> Main()
    {
        var input = await Console.In.ReadLineAsync();
        if (string.IsNullOrWhiteSpace(input))
        {
            await Console.Error.WriteLineAsync("The backend worker received no request.");
            return 2;
        }

        try
        {
            var request = JsonSerializer.Deserialize<BackendWorkerRequest>(input, JsonOptions)
                ?? throw new InvalidOperationException("The backend worker request was empty.");
            using var parentLifetimeCancellation = new CancellationTokenSource();
            var parentShutdownTask = BackendProcessLifecycle.WaitForParentShutdownAsync(parentLifetimeCancellation.Token);
            try
            {
                var executionTask = Task.Run(() => ExecuteAsync(request));
                if (await Task.WhenAny(executionTask, parentShutdownTask).ConfigureAwait(false) == parentShutdownTask)
                {
                    await parentShutdownTask.ConfigureAwait(false);
                    return 0;
                }

                var response = await executionTask.ConfigureAwait(false);
                await Console.Out.WriteLineAsync(JsonSerializer.Serialize(response, JsonOptions)).ConfigureAwait(false);
                return response.Succeeded ? 0 : 1;
            }
            finally
            {
                parentLifetimeCancellation.Cancel();
                try
                {
                    await parentShutdownTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (parentLifetimeCancellation.IsCancellationRequested)
                {
                }
            }
        }
        catch (Exception exception)
        {
            var response = new BackendWorkerResponse(false, Error: exception.ToString());
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(response, JsonOptions));
            return 1;
        }
    }

    private static async Task<BackendWorkerResponse> ExecuteAsync(BackendWorkerRequest request)
    {
        var applicationDirectory = string.IsNullOrWhiteSpace(request.ApplicationDirectory)
            ? AppContext.BaseDirectory
            : request.ApplicationDirectory;
        var timeout = TimeSpan.FromSeconds(Math.Clamp(request.TimeoutSeconds, 1, 300));
        var provisioner = new BackendPrerequisiteProvisioner();

        return request.Operation switch
        {
            "diagnose-requirements" => new BackendWorkerResponse(
                true,
                Prerequisites: await provisioner.DiagnoseAsync(
                    request.Backend,
                    timeout,
                    devices: request.Devices)),
            "discover-devices" => await DiscoverDevicesAsync(request, applicationDirectory, timeout),
            "diagnose-openvino" => new BackendWorkerResponse(
                true,
                OpenVino: MapOpenVino(DiagnoseOpenVino())),
            _ => throw new ArgumentException($"Unsupported backend worker operation '{request.Operation}'.", nameof(request))
        };
    }

    private static OpenVinoDiagnostics DiagnoseOpenVino()
    {
        var originalOutput = Console.Out;
        try
        {
            Console.SetOut(Console.Error);
            return new OpenVinoDiagnosticsService().Diagnose();
        }
        finally
        {
            Console.SetOut(originalOutput);
        }
    }

    internal static async Task<BackendWorkerResponse> DiscoverDevicesAsync(
        BackendWorkerRequest request,
        string applicationDirectory,
        TimeSpan timeout)
    {
        var variantId = request.BackendVariantId?.Trim().ToLowerInvariant()
            ?? throw new ArgumentException("A backend variant ID is required for device discovery.", nameof(request));
        if (variantId == "openvino")
        {
            return new BackendWorkerResponse(true, Devices: DiagnoseOpenVino().Devices
                .Where(device => device.IsCompatible)
                .Select(device => new BackendAcceleratorDevice(device.Id, device.Name, device.Vendor, device.Driver))
                .ToArray());
        }

        if (variantId is "vllm.cuda12" or "llama.cuda12")
        {
            return new BackendWorkerResponse(true, Devices: (await NvidiaDeviceDiscovery.DiscoverAsync(timeout).ConfigureAwait(false))
                .Select(device => new BackendAcceleratorDevice(
                    device.DeviceId,
                    device.DeviceCaption ?? device.DeviceId,
                    device.Vendor ?? string.Empty,
                    device.Driver ?? string.Empty))
                .ToArray());
        }

        if (variantId == "llama.sycl")
            return new BackendWorkerResponse(true, Devices: MapLlamaSyclDevices(DiagnoseOpenVino().Devices));

        if (variantId == "llama.vulkan")
        {
            var vulkanDevices = await VulkanDeviceDiscovery.DiscoverAsync(timeout).ConfigureAwait(false);
            return new BackendWorkerResponse(true, Devices: vulkanDevices
                .Select(device => new BackendAcceleratorDevice(
                    device.DeviceId,
                    device.DeviceCaption ?? device.DeviceId,
                    device.Vendor ?? string.Empty,
                    device.Driver ?? string.Empty))
                .ToArray());
        }

        if (variantId == "strata.intel")
        {
            var nvidiaDevices = await NvidiaDeviceDiscovery.DiscoverAsync(timeout).ConfigureAwait(false);
            var devices = nvidiaDevices
                .Select(device => new BackendAcceleratorDevice(
                    device.DeviceId,
                    device.DeviceCaption ?? device.DeviceId,
                    device.Vendor ?? string.Empty,
                    device.Driver ?? string.Empty))
                .Concat(MapVllmXpuDevices(DiagnoseOpenVino().Devices))
                .ToArray();
            return new BackendWorkerResponse(true, Devices: devices);
        }

        if (variantId == "vllm.xpu")
        {
            return new BackendWorkerResponse(true, Devices: MapVllmXpuDevices(DiagnoseOpenVino().Devices));
        }

        throw new ArgumentException($"No device discovery is registered for backend variant '{variantId}'.", nameof(request));
    }

    private static OpenVinoDiagnosticsDto MapOpenVino(OpenVinoDiagnostics result) => new()
    {
        IsGpuReady = result.IsGpuReady,
        IsNpuReady = result.IsNpuReady,
        Devices = result.Devices.Select(device => new OpenVinoDeviceDto
        {
            Id = device.Id,
            Name = device.Name,
            IsCompatible = device.IsCompatible,
            Vendor = device.Vendor,
            Driver = device.Driver,
            Detail = device.Detail
        }).ToArray(),
        Checks = result.Checks.Select(check => new OpenVinoDiagnosticCheckDto
        {
            Id = check.Id,
            Name = check.Name,
            IsAvailable = check.IsAvailable,
            Detail = check.Detail,
            CanSolve = check.CanSolve
        }).ToArray(),
        Error = result.Error
    };

    internal static IReadOnlyList<BackendAcceleratorDevice> MapVllmXpuDevices(
        IReadOnlyList<OpenVinoDeviceStatus> devices) =>
        MapIntelGpuDevices(devices, "xpu");

    internal static IReadOnlyList<BackendAcceleratorDevice> MapLlamaSyclDevices(
        IReadOnlyList<OpenVinoDeviceStatus> devices) =>
        MapIntelGpuDevices(devices, "sycl");

    private static IReadOnlyList<BackendAcceleratorDevice> MapIntelGpuDevices(
        IReadOnlyList<OpenVinoDeviceStatus> devices,
        string routePrefix) =>
        devices
            .Where(device => device.IsCompatible &&
                device.Id.StartsWith("GPU", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(device.Vendor, "Intel", StringComparison.OrdinalIgnoreCase))
            .Select((device, index) => new BackendAcceleratorDevice(
                ResolveIntelRoute(device.Id, index, routePrefix),
                device.Name,
                device.Vendor,
                device.Driver))
            .ToArray();

    private static string ResolveIntelRoute(string deviceId, int fallbackIndex, string routePrefix)
    {
        var separator = deviceId.LastIndexOf('.');
        return separator >= 0 &&
            int.TryParse(deviceId[(separator + 1)..], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var index)
                ? $"{routePrefix}:{index}"
                : $"{routePrefix}:{fallbackIndex}";
    }
}