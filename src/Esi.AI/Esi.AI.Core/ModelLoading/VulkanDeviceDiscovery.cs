using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Esi.AI.Models;

namespace Esi.AI.Core.ModelLoading;

/// <summary>Discovers physical Vulkan GPUs using the host Vulkan loader.</summary>
public static class VulkanDeviceDiscovery
{
    /// <summary>Queries physical GPUs reported by <c>vulkaninfo</c>.</summary>
    public static async Task<IReadOnlyList<DeviceStatus>> DiscoverAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "The Vulkan device discovery timeout must be positive.");

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "vulkaninfo",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        process.StartInfo.ArgumentList.Add("--summary");

        try
        {
            if (!process.Start())
                throw new InvalidOperationException("The Vulkan device query could not be started.");
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException("Vulkan device discovery requires vulkaninfo from the host Vulkan tools.", exception);
        }

        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(outputTask, errorTask).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
                throw;

            throw new TimeoutException($"Vulkan device discovery exceeded its {timeout.TotalSeconds:0.##}-second limit.");
        }

        var output = await outputTask.ConfigureAwait(false);
        var error = await errorTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"vulkaninfo failed with exit code {process.ExitCode}: {error.Trim()}");

        return ParseOutput(output);
    }

    internal static IReadOnlyList<DeviceStatus> ParseOutput(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var devices = new List<DeviceStatus>();
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int? deviceIndex = null;

        void AddDevice()
        {
            if (deviceIndex is not int index ||
                !properties.TryGetValue("deviceType", out var type) ||
                type is not ("PHYSICAL_DEVICE_TYPE_DISCRETE_GPU" or "PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU") ||
                !properties.TryGetValue("deviceName", out var name) ||
                string.IsNullOrWhiteSpace(name) ||
                !properties.TryGetValue("vendorID", out var vendorId))
            {
                return;
            }

            var vendor = ResolveVendor(vendorId);
            var driver = string.Join(' ', new[]
            {
                properties.GetValueOrDefault("driverName"),
                properties.GetValueOrDefault("driverInfo")
            }.Where(value => !string.IsNullOrWhiteSpace(value)));
            devices.Add(new DeviceStatus(
                $"vulkan:{index.ToString(CultureInfo.InvariantCulture)}",
                name,
                0,
                null,
                vendor,
                string.IsNullOrWhiteSpace(driver) ? vendor : driver));
        }

        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var value = line.Trim();
            if (value.StartsWith("GPU", StringComparison.Ordinal) &&
                value.EndsWith(':') &&
                int.TryParse(value.AsSpan(3, value.Length - 4), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                AddDevice();
                properties.Clear();
                deviceIndex = index;
                continue;
            }

            if (deviceIndex is null)
                continue;

            var separator = value.IndexOf('=');
            if (separator <= 0)
                continue;

            var key = value[..separator].Trim();
            if (key is "deviceType" or "deviceName" or "vendorID" or "driverName" or "driverInfo")
                properties[key] = value[(separator + 1)..].Trim();
        }

        AddDevice();
        return devices;
    }

    private static string ResolveVendor(string vendorId) => vendorId.ToLowerInvariant() switch
    {
        "0x8086" => "Intel",
        "0x10de" => "NVIDIA",
        "0x1002" => "AMD",
        _ => $"Vulkan vendor {vendorId}"
    };
}
