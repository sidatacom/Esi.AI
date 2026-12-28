using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Net;
using System.Text;

namespace Esi.AI.Backend.Tests;

[TestClass]
public sealed class DockerContainerWatchdogTests
{
    [TestMethod]
    public void ParseContainerStatus_RunningHealthyContainer_IsUsable()
    {
        var handle = new DockerContainerHandle("container-id", "esi-ai-test", new Uri("http://127.0.0.1:8000/"));
        var status = DockerContainerHost.ParseContainerStatus(
            handle,
            """
            [{
              "State": {
                "Status": "running",
                "Running": true,
                "Paused": false,
                "Restarting": false,
                "OOMKilled": false,
                "Dead": false,
                "ExitCode": 0,
                "Error": "",
                "Health": { "Status": "healthy" }
              }
            }]
            """);

        Assert.IsTrue(status.IsUsable);
        Assert.IsFalse(status.IsZombieOrHung);
    }

    [TestMethod]
    public void ParseContainerStatus_DeadUnhealthyContainer_IsZombieOrHung()
    {
        var handle = new DockerContainerHandle("container-id", "esi-ai-test", new Uri("http://127.0.0.1:8000/"));
        var status = DockerContainerHost.ParseContainerStatus(
            handle,
            """
            [{"State":{
              "Status":"dead",
              "Running":false,
              "Paused":false,
              "Restarting":false,
              "OOMKilled":false,
              "Dead":true,
              "ExitCode":137,
              "Error":"deadlock",
              "Health":{"Status":"unhealthy"}
            }}]
            """);

        Assert.IsFalse(status.IsUsable);
        Assert.IsTrue(status.IsZombieOrHung);
        Assert.AreEqual(137, status.ExitCode);
    }

    [TestMethod]
    public void ParseContainerStats_WhenDockerReportsPercentAndMemory_ReturnsHostWatchdogMetrics()
    {
        var stats = DockerContainerHost.ParseContainerStats(
            """{"CPUPerc":"12.34%","MemUsage":"1GiB / 8GiB","PIDs":"42"}""");

        Assert.AreEqual(12.34, stats.CpuPercent, 0.001);
        Assert.AreEqual(42, stats.PidCount);
        Assert.AreEqual(1024UL * 1024 * 1024, stats.MemoryUsageBytes);
        Assert.AreEqual(8UL * 1024 * 1024 * 1024, stats.MemoryLimitBytes);
    }

    [TestMethod]
    public void DockerContainerStatus_WhenHostFreezeRiskIsSet_IsZombieOrHung()
    {
        var status = new DockerContainerStatus(
            "container-id",
            "esi-ai-test",
            true,
            "running",
            "healthy",
            false,
            false,
            false,
            false,
            0,
            null,
            HostFreezeRisk: true);

        Assert.IsFalse(status.IsUsable);
        Assert.IsTrue(status.IsZombieOrHung);
    }

    [TestMethod]
    public async Task LoadAsync_WhenContainerExitsDuringStartup_StopsAffectedContainerAndRejectsOperation()
    {
        var host = new WatchdogDockerHost(
            new DockerContainerStatus(
                "startup-id",
                "esi-ai-startup",
                false,
                "exited",
                string.Empty,
                false,
                false,
                false,
                false,
                137,
                "container exited during load"));
        var runtime = new TestDockerRuntime(host);

        await Assert.ThrowsExactlyAsync<DockerContainerWatchdogException>(() =>
            runtime.LoadAsync(new BackendLoadRequest(
                "test-model",
                "test.docker",
                System.Text.Json.JsonDocument.Parse("{}").RootElement)));

        Assert.IsTrue(host.Stopped);
        Assert.AreEqual("startup-id", host.StoppedId);
    }

    [TestMethod]
    public async Task GenerateAsync_WhenContainerExitsBeforeGeneration_StopsAffectedContainerAndRejectsOperation()
    {
        var host = new WatchdogDockerHost(
            new DockerContainerStatus(
                "container-id",
                "esi-ai-test",
                true,
                "running",
                "healthy",
                false,
                false,
                false,
                false,
                0,
                null));
        var runtime = new TestDockerRuntime(host);
        await runtime.LoadAsync(new BackendLoadRequest("test-model", "test.docker", System.Text.Json.JsonDocument.Parse("{}").RootElement));

        host.Status = new DockerContainerStatus(
            "container-id",
            "esi-ai-test",
            false,
            "exited",
            string.Empty,
            false,
            false,
            false,
            false,
            137,
            "engine exited");

        await Assert.ThrowsExactlyAsync<DockerContainerWatchdogException>(() =>
            runtime.GenerateAsync(new OpenAiBackendChatRequest(
                "Test",
                "test-model",
                "test-model",
                [new OpenAiChatMessage("user", "hello")],
                [new ChatMessage("user", "hello")],
                null,
                new ChatGenerationOptions(),
                BackendVariantId: "test.docker")));

        Assert.IsTrue(host.Stopped);
        Assert.AreEqual("container-id", host.StoppedId);
    }

    [TestMethod]
    public async Task GenerateAsync_WhenSseMakesNoProgress_WatchdogCancelsAndStopsContainer()
    {
        var host = new WatchdogDockerHost(
            new DockerContainerStatus(
                "hung-id",
                "esi-ai-hung",
                true,
                "running",
                "healthy",
                false,
                false,
                false,
                false,
                0,
                null));
        using var httpClient = new HttpClient(new HungGenerationHandler());
        var runtime = new TestDockerRuntime(host, httpClient);
        await runtime.LoadAsync(new BackendLoadRequest("test-model", "test.docker", System.Text.Json.JsonDocument.Parse("{}").RootElement));

        await Assert.ThrowsExactlyAsync<DockerContainerWatchdogException>(() =>
            runtime.GenerateAsync(new OpenAiBackendChatRequest(
                "Test",
                "test-model",
                "test-model",
                [new OpenAiChatMessage("user", "hello")],
                [new ChatMessage("user", "hello")],
                null,
                new ChatGenerationOptions(),
                BackendVariantId: "test.docker")));

        Assert.IsTrue(host.Stopped);
        Assert.AreEqual("hung-id", host.StoppedId);
    }

    [TestMethod]
    public async Task GenerateAsync_WhenApiPortStopsAnswering_StopsAffectedContainerAndRejectsOperation()
    {
        var host = new WatchdogDockerHost(
            new DockerContainerStatus(
                "affected-id",
                "esi-ai-affected",
                true,
                "running",
                "healthy",
                false,
                false,
                false,
                false,
                0,
                null));
        var httpClient = new HttpClient(new PortFailureHandler());
        var runtime = new TestDockerRuntime(host, httpClient);
        await runtime.LoadAsync(new BackendLoadRequest("test-model", "test.docker", System.Text.Json.JsonDocument.Parse("{}").RootElement));

        await Assert.ThrowsExactlyAsync<DockerContainerWatchdogException>(() =>
            runtime.GenerateAsync(new OpenAiBackendChatRequest(
                "Test",
                "test-model",
                "test-model",
                [new OpenAiChatMessage("user", "hello")],
                [new ChatMessage("user", "hello")],
                null,
                new ChatGenerationOptions(),
                BackendVariantId: "test.docker")));

        Assert.IsTrue(host.Stopped);
        Assert.AreEqual("affected-id", host.StoppedId);
    }

    private sealed class TestDockerRuntime(
        IDockerContainerHost host,
        HttpClient? httpClient = null) : DockerOpenAiBackendRuntime(
            new BackendVariantDescriptor(
                "test.docker",
                ConfigurationBackend.OpenVino,
                "Test Docker",
                "Test Docker",
                "test"),
            host,
            httpClient ?? new HttpClient(new ReadyHandler()))
    {
        protected override DockerBackendLaunch CreateLaunch(BackendLoadRequest request, int hostPort) =>
            new(
                new DockerContainerRequest(
                    "esi-ai-test",
                    "esi-ai/test:latest",
                    hostPort,
                    8000,
                    []),
                "test-model",
                "test-model",
                1,
                4096,
                0,
                [],
                new Dictionary<string, float>(),
                SupportsImageInput: false,
                GenerationInactivityTimeout: TimeSpan.FromMilliseconds(50));
    }

    private sealed class WatchdogDockerHost(DockerContainerStatus status) : IDockerContainerHost
    {
        public DockerContainerStatus Status { get; set; } = status;
        public bool Stopped { get; private set; }
        public string? StoppedId { get; private set; }

        public Task<DockerContainerHandle> StartAsync(
            DockerContainerRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DockerContainerHandle(
                Status.Id,
                request.Name,
                new Uri($"http://127.0.0.1:{request.HostPort}/"),
                request.StopTimeoutSeconds));

        public Task<bool> IsRunningAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Status.Running);

        public Task<DockerContainerStatus> InspectAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);

        public Task StopAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default)
        {
            Stopped = true;
            StoppedId = container.Id;
            Status = Status with { Running = false, State = "exited" };
            return Task.CompletedTask;
        }

        public Task<string> ReadLogsAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default) =>
            Task.FromResult("engine log");
    }

    private sealed class HungGenerationHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/v1/models")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"data":[{"id":"test-model"}]}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class ReadyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"data":[{"id":"test-model"}]}""",
                    Encoding.UTF8,
                    "application/json")
            });
    }

    private sealed class PortFailureHandler : HttpMessageHandler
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
                        """{"data":[{"id":"test-model"}]}""",
                        Encoding.UTF8,
                        "application/json")
                });
            }

            return Task.FromException<HttpResponseMessage>(
                new HttpRequestException("connection refused"));
        }
    }
}
