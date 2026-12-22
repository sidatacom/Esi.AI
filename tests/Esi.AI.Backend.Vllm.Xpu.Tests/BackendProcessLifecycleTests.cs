using System.Diagnostics;
using Esi.AI.Backend.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Vllm.Xpu.Tests;

[TestClass]
public sealed class BackendProcessLifecycleTests
{
    [TestMethod]
    public void ConfigureStartInfo_WhenStdinIsRedirected_EnablesParentLifetimePipe()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardInput = true
        };

        BackendProcessLifecycle.ConfigureStartInfo(startInfo);

        Assert.AreEqual("1", startInfo.Environment["ESI_PARENT_LIFETIME_PIPE"]);
    }

    [TestMethod]
    public async Task WaitForParentPipeClosureAsync_WhenLifetimeStreamEnds_Completes()
    {
        using var lifetimeStream = new StringReader(string.Empty);

        await BackendProcessLifecycle.WaitForParentPipeClosureAsync(lifetimeStream)
            .WaitAsync(TimeSpan.FromSeconds(1));
    }

    [TestMethod]
    public async Task WaitForParentPipeClosureAsync_WhenReaderBlocksSynchronously_ReturnsBeforeClosure()
    {
        using var lifetimeStream = new SynchronouslyBlockingTextReader();
        var invocation = Task.Factory.StartNew(
            () => BackendProcessLifecycle.WaitForParentPipeClosureAsync(lifetimeStream),
            CancellationToken.None,
            TaskCreationOptions.None,
            TaskScheduler.Default);

        try
        {
            await lifetimeStream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
            var waitTask = await invocation.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.IsFalse(waitTask.IsCompleted);
            lifetimeStream.Release();
            await waitTask.WaitAsync(TimeSpan.FromSeconds(1));
        }
        finally
        {
            lifetimeStream.Release();
        }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    public async Task ConfigureStartInfo_WhenLinux_PreservesChildExitCode()
    {
        var startInfo = CreateShellProcess("sleep 1; exit 7");
        BackendProcessLifecycle.ConfigureStartInfo(startInfo);

        using var process = new Process { StartInfo = startInfo };
        Assert.IsTrue(process.Start());

        await process.WaitForExitAsync();

        Assert.AreEqual(7, process.ExitCode);
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    public async Task StopAsync_WhenBackendHasChildProcesses_StopsTheEntireProcessGroup()
    {
        var startInfo = CreateShellProcess("sleep 60 & wait");
        BackendProcessLifecycle.ConfigureStartInfo(startInfo);

        using var process = new Process { StartInfo = startInfo };
        Assert.IsTrue(process.Start());
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        Assert.IsFalse(process.HasExited);

        await BackendProcessLifecycle.StopAsync(process);

        Assert.IsTrue(process.HasExited);
    }

    private static ProcessStartInfo CreateShellProcess(string command)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "/bin/sh",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(command);
        return startInfo;
    }

    private sealed class SynchronouslyBlockingTextReader : TextReader
    {
        private readonly ManualResetEventSlim release = new();

        public TaskCompletionSource<bool> ReadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task<string> ReadToEndAsync(CancellationToken cancellationToken)
        {
            ReadStarted.TrySetResult(true);
            release.Wait(cancellationToken);
            return Task.FromResult(string.Empty);
        }

        public void Release() => release.Set();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                release.Dispose();
            base.Dispose(disposing);
        }
    }
}
