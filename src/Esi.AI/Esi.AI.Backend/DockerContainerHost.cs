using System.Diagnostics;
using System.Globalization;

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
    int StopTimeoutSeconds = 10);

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
        var result = await ExecuteDockerAsync(
            ["ps", "--quiet", "--filter", $"id={container.Id}"],
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Docker could not inspect '{container.Name}': {result.StandardError.Trim()}");

        return !string.IsNullOrWhiteSpace(result.StandardOutput);
    }

    /// <inheritdoc />
    public async Task StopAsync(
        DockerContainerHandle container,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(container);
        var exists = await ExecuteDockerAsync(
            ["ps", "--all", "--quiet", "--filter", $"id={container.Id}"],
            cancellationToken).ConfigureAwait(false);
        if (exists.ExitCode != 0)
            throw new InvalidOperationException($"Docker could not inspect '{container.Name}': {exists.StandardError.Trim()}");
        if (string.IsNullOrWhiteSpace(exists.StandardOutput))
            return;

        if (!await IsRunningAsync(container, cancellationToken).ConfigureAwait(false))
        {
            await RemoveAsync(container, cancellationToken).ConfigureAwait(false);
            return;
        }

        var result = await ExecuteDockerAsync(
            ["stop", "--time", container.StopTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), container.Id],
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0 && await IsRunningAsync(container, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException($"Docker failed to stop '{container.Name}': {result.StandardError.Trim()}");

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
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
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
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Docker failed to remove '{container.Name}': {result.StandardError.Trim()}");
    }

    private sealed record DockerCommandResult(int ExitCode, string StandardOutput, string StandardError);
}
