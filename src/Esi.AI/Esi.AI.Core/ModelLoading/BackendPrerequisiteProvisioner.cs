using System.Diagnostics;
using Esi.AI.Models;

namespace Esi.AI.Core.ModelLoading;

/// <summary>Checks Docker and host accelerator access for containerized inference backends.</summary>
public sealed class BackendPrerequisiteProvisioner
{
    /// <summary>Verifies that Docker and the selected host accelerator are ready for a backend container.</summary>
    public async Task<BackendPrerequisiteDiagnostics> DiagnoseAsync(
        ConfigurationBackend backend,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? devices = null)
    {
        if (backend is not (ConfigurationBackend.Llama or
            ConfigurationBackend.OpenVino or
            ConfigurationBackend.Vllm or
            ConfigurationBackend.Strata or
            ConfigurationBackend.Iais or
            ConfigurationBackend.Bline))
        {
            throw new ArgumentOutOfRangeException(nameof(backend), backend, "The backend does not use a container runtime.");
        }

        return await DiagnoseDockerAsync(
            backend,
            devices,
            timeout ?? TimeSpan.FromSeconds(20),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Confirms Docker prerequisites without installing software or pulling an engine image.</summary>
    public async Task<BackendPreparationResult> PrepareAsync(
        ConfigurationBackend backend,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? devices = null)
    {
        var diagnostics = await DiagnoseAsync(backend, timeout, cancellationToken, devices).ConfigureAwait(false);
        if (!diagnostics.IsReady)
        {
            var details = string.Join(" ",
                diagnostics.Checks
                    .Where(check => !check.IsAvailable && !check.IsOptional)
                    .Select(check => check.Detail));
            throw new InvalidOperationException($"{diagnostics.BackendName} container requirements are not ready. {details}");
        }

        return new(
            backend,
            EnvironmentCreated: false,
            "Docker is ready. The pinned inference image is pulled when the model is loaded.");
    }

    private static async Task<BackendPrerequisiteDiagnostics> DiagnoseDockerAsync(
        ConfigurationBackend backend,
        IReadOnlyList<string>? devices,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var backendName = backend switch
        {
            ConfigurationBackend.OpenVino => "OpenVINO GenAI",
            ConfigurationBackend.Vllm => "vLLM",
            ConfigurationBackend.Strata => "Strata",
            ConfigurationBackend.Iais => "Intel Arc Inference Server",
            ConfigurationBackend.Bline => "B-Line",
            _ => "llama.cpp"
        };
        var checks = new List<BackendPrerequisiteCheck>();
        var docker = FindExecutable("docker");
        if (docker is null)
        {
            checks.Add(new("docker-cli", "Docker CLI", false, "The Docker CLI was not found on PATH.", false));
            return new(backend, backendName, false, checks, "Docker is required to start this inference backend.");
        }

        checks.Add(new("docker-cli", "Docker CLI", true, $"Found executable '{docker}'.", false));
        var daemon = await RunProcessAsync(
            docker,
            ["info", "--format", "{{.ServerVersion}}"],
            timeout,
            cancellationToken).ConfigureAwait(false);
        checks.Add(new BackendPrerequisiteCheck(
            "docker-daemon",
            "Docker daemon",
            daemon.ExitCode == 0,
            daemon.ExitCode == 0
                ? $"Docker daemon {daemon.StandardOutput.Trim()} is available."
                : $"Docker daemon is unavailable: {daemon.Output}",
            false));
        if (daemon.ExitCode != 0)
            return new(backend, backendName, false, checks, daemon.Output);

        var route = devices?
            .Select(device => device.Split(':', 2)[0].Trim().ToLowerInvariant())
            .FirstOrDefault();
        if (backend == ConfigurationBackend.OpenVino ||
            backend == ConfigurationBackend.Iais ||
            backend == ConfigurationBackend.Bline ||
            route is "xpu" or "sycl" or "vulkan" or "npu")
        {
            var isNpu = route == "npu";
            var devicePath = isNpu ? "/dev/accel" : "/dev/dri";
            var deviceReady = OperatingSystem.IsLinux() &&
                Directory.Exists(devicePath) &&
                Directory.EnumerateFileSystemEntries(devicePath).Any();
            checks.Add(new BackendPrerequisiteCheck(
                isNpu ? "container-npu-device" : "container-drm-device",
                isNpu ? "Container NPU device access" : "Container DRM device access",
                deviceReady,
                deviceReady
                    ? $"The host exposes accelerator devices under {devicePath}."
                    : $"No accelerator device was found under {devicePath}.",
                false));
        }
        else if (route == "cuda")
        {
            var nvidiaDriver = FindExecutable("nvidia-smi") is not null;
            checks.Add(new BackendPrerequisiteCheck(
                "container-nvidia-runtime",
                "NVIDIA container runtime",
                nvidiaDriver,
                nvidiaDriver
                    ? "The NVIDIA driver utility is available; Docker must also have NVIDIA Container Toolkit configured."
                    : "nvidia-smi was not found on PATH.",
                false));
        }

        return new(
            backend,
            backendName,
            checks.Where(check => !check.IsOptional).All(check => check.IsAvailable),
            checks);
    }

    private static string? FindExecutable(string command)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [string.Empty];
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory, command + extension);
                if (File.Exists(candidate) && (OperatingSystem.IsWindows() || IsExecutable(candidate)))
                    return candidate;
            }
        }
        return null;
    }

    private static bool IsExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return true;

        try
        {
            return File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute) ||
                File.GetUnixFileMode(path).HasFlag(UnixFileMode.GroupExecute) ||
                File.GetUnixFileMode(path).HasFlag(UnixFileMode.OtherExecute);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static async Task<DockerCommandResult> RunProcessAsync(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException($"Could not start '{executable}'.");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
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
            throw;
        }

        await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        return new(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    private sealed record DockerCommandResult(int ExitCode, string StandardOutput, string StandardError)
    {
        public string Output => string.Concat(StandardOutput, StandardError).Trim();
    }
}

/// <summary>Describes a completed Docker prerequisite check.</summary>
public sealed record BackendPreparationResult(
    ConfigurationBackend Backend,
    bool EnvironmentCreated,
    string Message);
