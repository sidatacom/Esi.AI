using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Esi.AI.Backend;

/// <summary>Describes a Docker container that serves an inference engine.</summary>
/// <param name="Name">The unique local container name.</param>
/// <param name="Image">The image reference to run.</param>
/// <param name="HostPort">The loopback port exposed by the container.</param>
/// <param name="ContainerPort">The port listened to inside the container.</param>
/// <param name="Arguments">Arguments passed to the image entry point.</param>
/// <param name="Volumes">Host and container directory mappings.</param>
/// <param name="Devices">Host devices exposed to the container.</param>
/// <param name="Environment">Container environment variables.</param>
/// <param name="SupplementaryGroupIds">Host group IDs needed for device access.</param>
/// <param name="UseAllNvidiaGpus">Whether to expose GPUs through NVIDIA Container Toolkit.</param>
/// <param name="NvidiaGpuDeviceIds">Optional NVIDIA device IDs to expose instead of every GPU.</param>
/// <param name="IpcMode">Optional Docker IPC mode.</param>
/// <param name="SharedMemorySize">Optional Docker shared-memory size, such as <c>2g</c>.</param>
/// <param name="MemlockUnlimited">Whether to allow unlimited memory locking.</param>
/// <param name="Privileged">Whether the engine requires privileged device access.</param>
/// <param name="StopTimeoutSeconds">How long Docker allows graceful shutdown before killing the container.</param>
public sealed record DockerContainerRequest(
    string Name,
    string Image,
    int HostPort,
    int ContainerPort,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<DockerVolumeMount>? Volumes = null,
    IReadOnlyList<DockerDevice>? Devices = null,
    IReadOnlyDictionary<string, string>? Environment = null,
    IReadOnlyList<string>? SupplementaryGroupIds = null,
    bool UseAllNvidiaGpus = false,
    IReadOnlyList<string>? NvidiaGpuDeviceIds = null,
    string? IpcMode = null,
    string? SharedMemorySize = null,
    bool MemlockUnlimited = false,
    bool Privileged = false,
    int StopTimeoutSeconds = 10,
    string? Entrypoint = null,
    IReadOnlyList<string>? EntrypointArguments = null);

/// <summary>Maps a host directory into an inference container.</summary>
/// <param name="HostPath">The existing host path.</param>
/// <param name="ContainerPath">The absolute path inside the container.</param>
/// <param name="ReadOnly">Whether the container receives read-only access.</param>
public sealed record DockerVolumeMount(string HostPath, string ContainerPath, bool ReadOnly = true);

/// <summary>Maps a host device into an inference container.</summary>
/// <param name="HostPath">The host device path.</param>
/// <param name="ContainerPath">The device path inside the container.</param>
/// <param name="Permissions">Docker device permissions.</param>
public sealed record DockerDevice(string HostPath, string ContainerPath, string Permissions = "rwm");

/// <summary>Identifies a started Docker container and its loopback endpoint.</summary>
/// <param name="Id">The Docker container ID.</param>
/// <param name="Name">The unique local container name.</param>
/// <param name="BaseAddress">The loopback address exposed to the host.</param>
/// <param name="StopTimeoutSeconds">How long Docker allows graceful shutdown before killing the container.</param>
public sealed record DockerContainerHandle(
    string Id,
    string Name,
    Uri BaseAddress,
    int StopTimeoutSeconds = 10);

/// <summary>Describes the Docker and Docker-health state of an inference container.</summary>
/// <param name="Id">The exact Docker container ID.</param>
/// <param name="Name">The container name.</param>
/// <param name="Running">Whether Docker reports the container process as running.</param>
/// <param name="State">Docker's container state, such as running, exited, dead, or restarting.</param>
/// <param name="Health">Docker health status, or an empty value when no Docker health check exists.</param>
/// <param name="Dead">Whether Docker reports the container itself as dead.</param>
/// <param name="Paused">Whether Docker has paused the container process.</param>
/// <param name="Restarting">Whether Docker is restarting the container.</param>
/// <param name="OOMKilled">Whether the container was killed because of an out-of-memory condition.</param>
/// <param name="ExitCode">The container exit code, when available.</param>
/// <param name="Error">Docker's container error text, when available.</param>
public sealed record DockerContainerStatus(
    string Id,
    string Name,
    bool Running,
    string State,
    string Health,
    bool Dead,
    bool Paused,
    bool Restarting,
    bool OOMKilled,
    int? ExitCode,
    string? Error,
    double CpuPercent = 0,
    ulong MemoryUsageBytes = 0,
    ulong MemoryLimitBytes = 0,
    int PidCount = 0,
    double HostLoadAverage = 0,
    ulong HostMemoryUsageBytes = 0,
    ulong HostMemoryLimitBytes = 0,
    bool HostFreezeRisk = false)
{
    /// <summary>Returns whether the container is safe to use for inference.</summary>
    public bool IsUsable =>
        Running &&
        !Dead &&
        !Paused &&
        !Restarting &&
        !OOMKilled &&
        string.IsNullOrWhiteSpace(Error) &&
        !HostFreezeRisk &&
        (string.IsNullOrWhiteSpace(Health) ||
         string.Equals(Health, "healthy", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(Health, "starting", StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns whether the status represents a zombie, hung, dead, exited, or unhealthy container.</summary>
    public bool IsZombieOrHung =>
        !Running ||
        Dead ||
        Paused ||
        Restarting ||
        OOMKilled ||
        HostFreezeRisk ||
        !string.IsNullOrWhiteSpace(Error) ||
        string.Equals(State, "dead", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(State, "exited", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(State, "zombie", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(State, "removing", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Health, "unhealthy", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Starts, inspects, logs, and stops inference-engine containers through Docker.</summary>
public interface IDockerContainerHost
{
    /// <summary>Starts a detached container and returns its host-side endpoint.</summary>
    /// <param name="request">The container image, runtime arguments, device access, and mounts.</param>
    /// <param name="cancellationToken">A token that cancels image startup.</param>
    /// <returns>The running container handle.</returns>
    Task<DockerContainerHandle> StartAsync(DockerContainerRequest request, CancellationToken cancellationToken = default);

    /// <summary>Checks whether a container is still running.</summary>
    /// <param name="container">The container to inspect.</param>
    /// <param name="cancellationToken">A token that cancels the inspection.</param>
    /// <returns><see langword="true"/> when Docker reports the container as running.</returns>
    Task<bool> IsRunningAsync(DockerContainerHandle container, CancellationToken cancellationToken = default);

    /// <summary>Inspects Docker state and health for exactly the identified container.</summary>
    /// <param name="container">The container to inspect.</param>
    /// <param name="cancellationToken">A token that cancels the inspection.</param>
    /// <returns>A combined Docker process, health, deadlock, and exit status snapshot.</returns>
    async Task<DockerContainerStatus> InspectAsync(
        DockerContainerHandle container,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(container);
        var running = await IsRunningAsync(container, cancellationToken).ConfigureAwait(false);
        return new DockerContainerStatus(
            container.Id,
            container.Name,
            running,
            running ? "running" : "exited",
            string.Empty,
            false,
            false,
            false,
            false,
            null,
            null);
    }

    /// <summary>Stops a container if it is still running.</summary>
    /// <param name="container">The container to stop.</param>
    /// <param name="cancellationToken">A token that cancels the stop operation.</param>
    Task StopAsync(DockerContainerHandle container, CancellationToken cancellationToken = default);

    /// <summary>Reads the recent output of a container.</summary>
    /// <param name="container">The container whose logs are read.</param>
    /// <param name="cancellationToken">A token that cancels the log query.</param>
    /// <returns>The recent combined container output.</returns>
    Task<string> ReadLogsAsync(DockerContainerHandle container, CancellationToken cancellationToken = default);
}

/// <summary>Implements Docker container lifecycle operations using the Docker CLI.</summary>
public sealed class DockerContainerHost : IDockerContainerHost
{
    /// <summary>Checks whether the Linux host exposes an Intel DRM GPU device.</summary>
    public static bool HasIntelGpu()
    {
        if (!OperatingSystem.IsLinux())
            return false;
        foreach (var cardDirectory in Directory.EnumerateDirectories("/sys/class/drm", "card*", SearchOption.TopDirectoryOnly))
        {
            var vendorPath = Path.Combine(cardDirectory, "device", "vendor");
            if (File.Exists(vendorPath) &&
                string.Equals(File.ReadAllText(vendorPath).Trim(), "0x8086", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <inheritdoc />
    public async Task<DockerContainerHandle> StartAsync(
        DockerContainerRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);
        var arguments = BuildRunArguments(request);
        var result = await ExecuteDockerAsync(arguments, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Docker failed to start '{request.Name}': {result.StandardError.Trim()}");

        var containerId = result.StandardOutput.Trim();
        if (containerId.Length == 0)
            throw new InvalidOperationException($"Docker started '{request.Name}' without returning a container ID.");

        return new DockerContainerHandle(
            containerId,
            request.Name,
            new Uri($"http://127.0.0.1:{request.HostPort}/"),
            request.StopTimeoutSeconds);
    }

    /// <inheritdoc />
    public async Task<bool> IsRunningAsync(
        DockerContainerHandle container,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(container);
        var status = await InspectAsync(container, cancellationToken).ConfigureAwait(false);
        return status.Running;
    }

    /// <inheritdoc />
    public async Task<DockerContainerStatus> InspectAsync(
        DockerContainerHandle container,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(container);
        var result = await ExecuteDockerAsync(
            ["inspect", "--type", "container", container.Id],
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Docker could not inspect '{container.Name}': {result.StandardError.Trim()}");
        var status = ParseContainerStatus(container, result.StandardOutput);
        if (!status.Running)
            return status;

        var stats = await ExecuteDockerAsync(
            ["stats", "--no-stream", "--format", "{{json .}}", container.Id],
            cancellationToken).ConfigureAwait(false);
        if (stats.ExitCode != 0)
            throw new InvalidOperationException($"Docker could not read stats for '{container.Name}': {stats.StandardError.Trim()}");

        var snapshot = ReadHostSnapshot();
        var containerStats = ParseContainerStats(stats.StandardOutput);
        var hostFreezeRisk = IsHostFreezeRisk(snapshot, containerStats);
        return status with
        {
            CpuPercent = containerStats.CpuPercent,
            MemoryUsageBytes = containerStats.MemoryUsageBytes,
            MemoryLimitBytes = containerStats.MemoryLimitBytes,
            PidCount = containerStats.PidCount,
            HostLoadAverage = snapshot.LoadAverage,
            HostMemoryUsageBytes = snapshot.MemoryUsageBytes,
            HostMemoryLimitBytes = snapshot.MemoryLimitBytes,
            HostFreezeRisk = hostFreezeRisk
        };
    }

    /// <inheritdoc />
    public async Task StopAsync(
        DockerContainerHandle container,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(container);
        var stop = await ExecuteDockerAsync(
            ["stop", "--time", container.StopTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), container.Id],
            cancellationToken).ConfigureAwait(false);
        if (stop.ExitCode != 0)
        {
            await RemoveAsync(container, cancellationToken).ConfigureAwait(false);
            return;
        }
        await RemoveAsync(container, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<string> ReadLogsAsync(
        DockerContainerHandle container,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(container);
        var result = await ExecuteDockerAsync(
            ["logs", "--tail", "100", container.Id],
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Docker could not read logs for '{container.Name}': {result.StandardError.Trim()}");

        return string.Concat(result.StandardOutput, result.StandardError).Trim();
    }

    internal static IReadOnlyList<string> BuildRunArguments(DockerContainerRequest request)
    {
        var arguments = new List<string>
        {
            "run",
            "--detach",
            "--pull",
            "missing",
            "--name",
            request.Name,
            "--stop-timeout",
            request.StopTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--publish",
            $"127.0.0.1:{request.HostPort}:{request.ContainerPort}"
        };
        if (request.IpcMode is not null)
            arguments.AddRange(["--ipc", request.IpcMode]);
        if (request.SharedMemorySize is not null)
            arguments.AddRange(["--shm-size", request.SharedMemorySize]);
        if (request.MemlockUnlimited)
            arguments.AddRange(["--ulimit", "memlock=-1:-1"]);
        if (request.Privileged)
            arguments.Add("--privileged");
        if (!string.IsNullOrWhiteSpace(request.Entrypoint))
            arguments.AddRange(["--entrypoint", request.Entrypoint]);

        if (request.UseAllNvidiaGpus)
        {
            var gpuSelection = request.NvidiaGpuDeviceIds is { Count: > 0 }
                ? $"device={string.Join(",", request.NvidiaGpuDeviceIds)}"
                : "all";
            arguments.AddRange(["--gpus", gpuSelection]);
        }

        var supplementaryGroupIds = new HashSet<string>(request.SupplementaryGroupIds ?? [], StringComparer.Ordinal);
        foreach (var groupId in ResolveDeviceSupplementaryGroupIds(request.Devices))
            supplementaryGroupIds.Add(groupId);
        foreach (var groupId in supplementaryGroupIds)
            arguments.AddRange(["--group-add", groupId]);
        foreach (var device in request.Devices ?? [])
            arguments.AddRange(["--device", $"{device.HostPath}:{device.ContainerPath}:{device.Permissions}"]);
        foreach (var volume in request.Volumes ?? [])
            arguments.AddRange(["--volume", $"{Path.GetFullPath(volume.HostPath)}:{volume.ContainerPath}:{(volume.ReadOnly ? "ro" : "rw")}"]);
        foreach (var (key, value) in request.Environment ?? new Dictionary<string, string>())
            arguments.AddRange(["--env", $"{key}={value}"]);

        arguments.Add(request.Image);
        if (request.EntrypointArguments is { Count: > 0 })
            arguments.AddRange(request.EntrypointArguments);
        arguments.AddRange(request.Arguments);
        return arguments;
    }

    private static IReadOnlyList<string> ResolveDeviceSupplementaryGroupIds(IReadOnlyList<DockerDevice>? devices)
    {
        if (!OperatingSystem.IsLinux() || devices is null)
            return [];

        var devicePaths = devices
            .SelectMany(device => EnumerateDevicePaths(device.HostPath))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (devicePaths.Length == 0)
            return [];

        var startInfo = new ProcessStartInfo
        {
            FileName = "stat",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("%g");
        startInfo.ArgumentList.Add("--");
        foreach (var devicePath in devicePaths)
            startInfo.ArgumentList.Add(devicePath);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start stat to inspect Docker device permissions.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Could not inspect Docker device permissions: {error.Trim()}");

        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var groupId))
                throw new InvalidOperationException($"Could not parse Docker device group ID '{line}'.");
            if (groupId > 0)
                groupIds.Add(groupId.ToString(CultureInfo.InvariantCulture));
        }

        if (groupIds.Count == 0)
            return [];

        return groupIds.OrderBy(groupId => int.Parse(groupId, CultureInfo.InvariantCulture)).ToArray();
    }

    private static IEnumerable<string> EnumerateDevicePaths(string hostPath)
    {
        if (File.Exists(hostPath))
        {
            yield return hostPath;
            yield break;
        }

        if (!Directory.Exists(hostPath))
            yield break;

        foreach (var path in Directory.EnumerateFileSystemEntries(hostPath))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith("renderD", StringComparison.Ordinal) ||
                name.StartsWith("card", StringComparison.Ordinal) ||
                name.StartsWith("accel", StringComparison.Ordinal))
            {
                yield return path;
            }
        }
    }

    public static DockerContainerStatus ParseContainerStatus(
        DockerContainerHandle container,
        string inspectJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inspectJson);
        using var document = JsonDocument.Parse(inspectJson);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
        {
            if (root.GetArrayLength() == 0)
                throw new InvalidOperationException($"Docker returned no inspection record for '{container.Name}'.");
            root = root[0];
        }

        var state = root.TryGetProperty("State", out var stateElement) &&
                    stateElement.ValueKind == JsonValueKind.Object
            ? stateElement
            : default;

        static string ReadString(JsonElement element, string propertyName)
        {
            return element.ValueKind == JsonValueKind.Object &&
                   element.TryGetProperty(propertyName, out var value) &&
                   value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
        }

        static bool ReadBool(JsonElement element, string propertyName)
        {
            return element.ValueKind == JsonValueKind.Object &&
                   element.TryGetProperty(propertyName, out var value) &&
                   value.ValueKind is JsonValueKind.True;
        }

        static int? ReadInt(JsonElement element, string propertyName)
        {
            return element.ValueKind == JsonValueKind.Object &&
                   element.TryGetProperty(propertyName, out var value) &&
                   value.ValueKind == JsonValueKind.Number &&
                   value.TryGetInt32(out var number)
                ? number
                : null;
        }

        var stateName = ReadString(state, "Status");
        var running = ReadBool(state, "Running");
        var dead = ReadBool(state, "Dead");
        var paused = ReadBool(state, "Paused");
        var restarting = ReadBool(state, "Restarting");
        var oomKilled = ReadBool(state, "OOMKilled");
        var exitCode = ReadInt(state, "ExitCode");
        var error = ReadString(state, "Error");
        var health = string.Empty;
        if (state.ValueKind == JsonValueKind.Object &&
            state.TryGetProperty("Health", out var healthElement) &&
            healthElement.ValueKind == JsonValueKind.Object)
        {
            health = ReadString(healthElement, "Status");
        }

        return new DockerContainerStatus(
            container.Id,
            container.Name,
            running,
            stateName,
            health,
            dead,
            paused,
            restarting,
            oomKilled,
            exitCode,
            string.IsNullOrWhiteSpace(error) ? null : error);
    }

    public sealed record DockerContainerStats(
        double CpuPercent,
        ulong MemoryUsageBytes,
        ulong MemoryLimitBytes,
        int PidCount);

    private sealed record HostResourceSnapshot(
        double LoadAverage,
        ulong MemoryUsageBytes,
        ulong MemoryLimitBytes,
        ulong SwapUsageBytes);

    public static DockerContainerStats ParseContainerStats(string statsJson)
    {
        if (string.IsNullOrWhiteSpace(statsJson))
            return new DockerContainerStats(0, 0, 0, 0);

        using var document = JsonDocument.Parse(statsJson.Trim().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)[0]);
        var root = document.RootElement;

        static double ReadPercent(JsonElement element, string propertyName)
        {
            if (!element.TryGetProperty(propertyName, out var value) ||
                value.ValueKind != JsonValueKind.String)
                return 0;
            var text = value.GetString();
            if (string.IsNullOrWhiteSpace(text))
                return 0;
            text = text.Trim().TrimEnd('%');
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
                ? percent
                : 0;
        }

        static ulong ReadBytes(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return 0;
            text = text.Trim();
            var suffixStart = text.IndexOfAny(['0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '.']);
            if (suffixStart < 0)
                return 0;
            var suffixStartIndex = suffixStart;
            while (suffixStartIndex < text.Length &&
                   (char.IsDigit(text[suffixStartIndex]) || text[suffixStartIndex] is '.' or '+'))
                suffixStartIndex++;
            var number = text[..suffixStartIndex];
            var suffix = text[suffixStartIndex..].Trim();
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                return 0;
            return suffix.ToUpperInvariant() switch
            {
                "B" => (ulong)Math.Max(0, value),
                "KB" or "KIB" => (ulong)Math.Max(0, value * 1024),
                "MB" or "MIB" => (ulong)Math.Max(0, value * 1024 * 1024),
                "GB" or "GIB" => (ulong)Math.Max(0, value * 1024 * 1024 * 1024),
                "TB" or "TIB" => (ulong)Math.Max(0, value * 1024 * 1024 * 1024 * 1024),
                _ => 0
            };
        }

        var cpu = ReadPercent(root, "CPUPerc");
        string? memoryUsage = root.TryGetProperty("MemUsage", out var memoryUsageElement) &&
                              memoryUsageElement.ValueKind == JsonValueKind.String
            ? memoryUsageElement.GetString()
            : null;
        var memoryParts = memoryUsage?.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
        var usage = memoryParts.Length > 0 ? ReadBytes(memoryParts[0]) : 0;
        var limit = memoryParts.Length > 1 ? ReadBytes(memoryParts[1]) : 0;
        var pidCount = 0;
        if (root.TryGetProperty("PIDs", out var pidElement) &&
            pidElement.ValueKind == JsonValueKind.String &&
            int.TryParse(pidElement.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPidCount))
            pidCount = parsedPidCount;

        return new DockerContainerStats(cpu, usage, limit, pidCount);
    }

    private static HostResourceSnapshot ReadHostSnapshot()
    {
        var loadAverage = 0d;
        if (OperatingSystem.IsLinux() && File.Exists("/proc/loadavg"))
        {
            var fields = File.ReadAllText("/proc/loadavg").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length > 0)
                double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out loadAverage);
        }

        ulong memoryLimit = 0;
        ulong memoryAvailable = 0;
        ulong swapTotal = 0;
        ulong swapFree = 0;
        if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                var parts = line.Split(':', 2, StringSplitOptions.TrimEntries);
                if (parts.Length != 2)
                    continue;
                var values = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (values.Length == 0 ||
                    !ulong.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kilobytes))
                    continue;
                if (parts[0] is "MemTotal")
                    memoryLimit = kilobytes * 1024;
                if (parts[0] is "MemAvailable")
                    memoryAvailable = kilobytes * 1024;
                if (parts[0] is "SwapTotal")
                    swapTotal = kilobytes * 1024;
                if (parts[0] is "SwapFree")
                    swapFree = kilobytes * 1024;
            }
        }

        var memoryUsage = memoryLimit > memoryAvailable
            ? memoryLimit - memoryAvailable
            : 0;
        var swapUsage = swapTotal > swapFree ? swapTotal - swapFree : 0;
        return new HostResourceSnapshot(loadAverage, memoryUsage, memoryLimit, swapUsage);
    }

    private static bool IsHostFreezeRisk(
        HostResourceSnapshot host,
        DockerContainerStats container)
    {
        var hostMemoryPressure = host.MemoryLimitBytes > 0 &&
            (double)host.MemoryUsageBytes / host.MemoryLimitBytes >= 0.90;
        var containerMemoryPressure = container.MemoryLimitBytes > 0 &&
            (double)container.MemoryUsageBytes / container.MemoryLimitBytes >= 0.85;
        var processorPressure = host.LoadAverage > 0 &&
            host.LoadAverage >= Environment.ProcessorCount * 1.50d;
        var threadPressure = container.PidCount >= 1024;
        var swapPressure = hostMemoryPressure &&
            host.SwapUsageBytes > 0 &&
            host.MemoryLimitBytes > 0 &&
            host.SwapUsageBytes >= host.MemoryLimitBytes / 20;
        return hostMemoryPressure || containerMemoryPressure || processorPressure ||
               threadPressure || swapPressure;
    }

    private static void ValidateRequest(DockerContainerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Image);
        if (request.HostPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(request), "The host port must be between 1 and 65535.");
        if (request.ContainerPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(request), "The container port must be between 1 and 65535.");
        if (request.StopTimeoutSeconds is < 1 or > 3600)
            throw new ArgumentOutOfRangeException(nameof(request), "The container stop timeout must be between 1 and 3600 seconds.");
        if (request.IpcMode is not null &&
            request.IpcMode is not ("none" or "private" or "shareable" or "host"))
            throw new ArgumentException("The Docker IPC mode must be none, private, shareable, or host.", nameof(request));
        if (request.SharedMemorySize is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(request.SharedMemorySize);
        foreach (var volume in request.Volumes ?? [])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(volume.HostPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(volume.ContainerPath);
            if (!Directory.Exists(volume.HostPath) && !File.Exists(volume.HostPath))
                throw new DirectoryNotFoundException($"Docker volume source does not exist: {volume.HostPath}");
        }

        foreach (var device in request.Devices ?? [])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(device.HostPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(device.ContainerPath);
            if (!File.Exists(device.HostPath) && !Directory.Exists(device.HostPath))
                throw new FileNotFoundException($"Docker device does not exist: {device.HostPath}", device.HostPath);
        }
    }

    private static async Task<DockerCommandResult> ExecuteDockerAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "docker",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("The Docker CLI could not be started.");

        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        using var commandCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        commandCancellation.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(commandCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await Task.WhenAll(standardOutput, standardError).ConfigureAwait(false);
        return new DockerCommandResult(process.ExitCode, await standardOutput.ConfigureAwait(false), await standardError.ConfigureAwait(false));
    }

    private static async Task RemoveAsync(DockerContainerHandle container, CancellationToken cancellationToken)
    {
        var result = await ExecuteDockerAsync(
            ["rm", "--force", container.Id],
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode == 0)
            return;

        var inspection = await ExecuteDockerAsync(
            ["inspect", "--type", "container", container.Id],
            cancellationToken).ConfigureAwait(false);
        if (inspection.ExitCode != 0)
            return;

        throw new InvalidOperationException($"Docker failed to remove '{container.Name}': {result.StandardError.Trim()}");
    }

    private sealed record DockerCommandResult(int ExitCode, string StandardOutput, string StandardError);
}
