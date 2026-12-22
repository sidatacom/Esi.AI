using Esi.AI.Core.ModelLoading;
using Esi.AI.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class BackendPrerequisiteProvisionerTests
{
    [TestMethod]
    public async Task DiagnoseAsync_WhenDockerCliIsMissing_ReturnsUnavailableCheck()
    {
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        var emptyPath = Path.Combine(Path.GetTempPath(), $"esi-empty-path-{Guid.NewGuid():N}");
        Directory.CreateDirectory(emptyPath);
        try
        {
            Environment.SetEnvironmentVariable("PATH", emptyPath);

            var diagnostics = await new BackendPrerequisiteProvisioner()
                .DiagnoseAsync(ConfigurationBackend.Vllm);

            Assert.IsFalse(diagnostics.IsReady);
            Assert.AreEqual("vLLM", diagnostics.BackendName);
            Assert.IsFalse(diagnostics.Checks.Single(check => check.Id == "docker-cli").IsAvailable);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Directory.Delete(emptyPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task PrepareAsync_WhenDockerCliIsMissing_ReportsContainerPrerequisiteFailure()
    {
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        var emptyPath = Path.Combine(Path.GetTempPath(), $"esi-empty-path-{Guid.NewGuid():N}");
        Directory.CreateDirectory(emptyPath);
        try
        {
            Environment.SetEnvironmentVariable("PATH", emptyPath);

            var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                new BackendPrerequisiteProvisioner().PrepareAsync(ConfigurationBackend.Strata));

            StringAssert.Contains(exception.Message, "Docker CLI was not found");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Directory.Delete(emptyPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task DiagnoseAsync_WhenBackendHasNoContainerRuntime_ThrowsArgumentOutOfRangeException()
    {
        var provisioner = new BackendPrerequisiteProvisioner();

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() =>
            provisioner.DiagnoseAsync((ConfigurationBackend)999));
    }
}
