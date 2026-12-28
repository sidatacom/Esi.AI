using System.Net;
using System.Text;
using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Tests;

[TestClass]
public sealed class IaisDockerWatchdogTests
{
    [TestMethod]
    public async Task LoadAsync_WhenB70SnapshotIsReady_LoadsThroughSharedDockerWatchdog()
    {
        var snapshot = Directory.CreateTempSubdirectory("esi-iais-snapshot-").FullName;
        await File.WriteAllTextAsync(
            Path.Combine(snapshot, "config.json"),
            """{"model_type":"qwen4_moe","max_position_embeddings":1048576}""");
        var host = new FakeIaisDockerHost();
        using var client = new HttpClient(new IaisOpenAiHandler());

        try
        {
            using var runtime = new IaisDockerRuntime(host, client);
            using var configuration = JsonSerializer.SerializeToDocument(new IaisLoadRequest(
                snapshot,
                ConfigurationBackend.Iais,
                MaxModelLength: 131072,
                ParallelRequests: 1,
                SpeculativeDecoding: "dflash",
                DraftModel: "/tmp/qwen4-dflash",
                PrefixSplitLast: true,
                StartupTimeout: TimeSpan.FromSeconds(30)));

            await runtime.LoadAsync(new BackendLoadRequest(
                snapshot,
                "iais",
                configuration.RootElement));

            Assert.IsTrue(host.Started);
            Assert.IsNotNull(host.StartedRequest);
            Assert.AreEqual("urakozz/intel-arc-inference-server@sha256:0ec702f201972e9b630fcb26604c4fabc63cfefb21174b4325e72a66e088c1c3", host.StartedRequest.Image);
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "131072");
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "--draft-model");
            Assert.IsTrue(host.StartedRequest.Devices?.Any(device => device.HostPath == "/dev/dri") == true);
        }
        finally
        {
            Directory.Delete(snapshot, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadAsync_WhenB70SnapshotDoesNotExist_RejectsBeforeContainerStart()
    {
        var host = new FakeIaisDockerHost();
        using var client = new HttpClient(new IaisOpenAiHandler());
        using var runtime = new IaisDockerRuntime(host, client);
        var missingSnapshot = Path.Combine(
            Path.GetTempPath(),
            $"esi-iais-missing-{Guid.NewGuid():N}");
        using var configuration = JsonSerializer.SerializeToDocument(new IaisLoadRequest(
            missingSnapshot,
            ConfigurationBackend.Iais));

        await Assert.ThrowsExactlyAsync<DirectoryNotFoundException>(() =>
            runtime.LoadAsync(new BackendLoadRequest(
                missingSnapshot,
                "iais",
                configuration.RootElement)));

        Assert.IsFalse(host.Started);
    }

    private sealed class FakeIaisDockerHost : IDockerContainerHost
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
                "iais-container-id",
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
            Task.FromResult("iais ready");
    }

    private sealed class IaisOpenAiHandler : HttpMessageHandler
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
                        """{"data":[{"id":"Qwen4"}]}""",
                        Encoding.UTF8,
                        "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
