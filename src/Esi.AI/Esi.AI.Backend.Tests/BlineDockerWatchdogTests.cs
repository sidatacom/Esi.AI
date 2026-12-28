using System.Net;
using System.Text;
using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Tests;

[TestClass]
public sealed class BlineDockerWatchdogTests
{
    [TestMethod]
    public async Task LoadAsync_WhenB70SnapshotIsReady_LoadsThroughSharedDockerWatchdog()
    {
        var snapshot = Directory.CreateTempSubdirectory("esi-bline-snapshot-").FullName;
        var drafter = Directory.CreateTempSubdirectory("esi-bline-drafter-").FullName;
        var host = new FakeBlineDockerHost();
        using var client = new HttpClient(new BlineOpenAiHandler());

        try
        {
            using var runtime = new BlineDockerRuntime(host, client);
            using var configuration = JsonSerializer.SerializeToDocument(new BlineLoadRequest(
                snapshot,
                ConfigurationBackend.Bline,
                MaxModelLength: 131072,
                TensorParallelSize: 1,
                Slots: 4,
                KvCacheType: "int4",
                EnableDflash: true,
                DraftModelPath: drafter,
                CopyLookup: false,
                StartupTimeout: TimeSpan.FromSeconds(30)));

            await runtime.LoadAsync(new BackendLoadRequest(
                snapshot,
                "bline",
                configuration.RootElement));

            Assert.IsTrue(host.Started);
            Assert.IsNotNull(host.StartedRequest);
            Assert.AreEqual("esi-ai/bline:v1.5.1-local", host.StartedRequest.Image);
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "--model");
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "/models/bline");
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "--drafter-model");
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "/models/bline-drafter");
            Assert.IsTrue(host.StartedRequest.Devices?.Any(device => device.HostPath == "/dev/dri") == true);
        }
        finally
        {
            Directory.Delete(snapshot, recursive: true);
            Directory.Delete(drafter, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadAsync_WhenSnapshotDoesNotExist_RejectsBeforeContainerStart()
    {
        var host = new FakeBlineDockerHost();
        using var client = new HttpClient(new BlineOpenAiHandler());
        using var runtime = new BlineDockerRuntime(host, client);
        var missingSnapshot = Path.Combine(
            Path.GetTempPath(),
            $"esi-bline-missing-{Guid.NewGuid():N}");
        using var configuration = JsonSerializer.SerializeToDocument(new BlineLoadRequest(
            missingSnapshot,
            ConfigurationBackend.Bline));

        await Assert.ThrowsExactlyAsync<DirectoryNotFoundException>(() =>
            runtime.LoadAsync(new BackendLoadRequest(
                missingSnapshot,
                "bline",
                configuration.RootElement)));

        Assert.IsFalse(host.Started);
    }

    [TestMethod]
    public async Task LoadAsync_WhenDflashIsEnabledWithoutDrafter_RejectsBeforeContainerStart()
    {
        var snapshot = Directory.CreateTempSubdirectory("esi-bline-snapshot-").FullName;
        var host = new FakeBlineDockerHost();
        using var client = new HttpClient(new BlineOpenAiHandler());

        try
        {
            using var runtime = new BlineDockerRuntime(host, client);
            using var configuration = JsonSerializer.SerializeToDocument(new BlineLoadRequest(
                snapshot,
                ConfigurationBackend.Bline,
                EnableDflash: true,
                DraftModelPath: null));

            await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                runtime.LoadAsync(new BackendLoadRequest(
                    snapshot,
                    "bline",
                    configuration.RootElement)));

            Assert.IsFalse(host.Started);
        }
        finally
        {
            Directory.Delete(snapshot, recursive: true);
        }
    }

    private sealed class FakeBlineDockerHost : IDockerContainerHost
    {
        public bool Started { get; private set; }
        public DockerContainerRequest? StartedRequest { get; private set; }

        public Task<DockerContainerHandle> StartAsync(
            DockerContainerRequest request,
            CancellationToken cancellationToken = default)
        {
            Started = true;
            StartedRequest = request;
            return Task.FromResult(new DockerContainerHandle(
                "bline-container-id",
                request.Name,
                new Uri($"http://127.0.0.1:{request.HostPort}/"),
                request.StopTimeoutSeconds));
        }

        public Task<bool> IsRunningAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Started);

        public Task<DockerContainerStatus> InspectAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DockerContainerStatus(
                container.Id,
                container.Name,
                true,
                "running",
                "healthy",
                false,
                false,
                false,
                false,
                0,
                null));

        public Task StopAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default)
        {
            Started = false;
            return Task.CompletedTask;
        }

        public Task<string> ReadLogsAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default) =>
            Task.FromResult("bline ready");
    }

    private sealed class BlineOpenAiHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/v1/models")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"data":[{"id":"bline"}]}""",
                        Encoding.UTF8,
                        "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
