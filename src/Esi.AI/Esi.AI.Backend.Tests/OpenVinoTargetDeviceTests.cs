using System.Net;
using System.Text;
using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Tests;

[TestClass]
public sealed class OpenVinoTargetDeviceTests
{
    [TestMethod]
    [DataRow("GPU.1")]
    [DataRow("MULTI:GPU.0,GPU.1")]
    public async Task LoadAsync_WhenNumberedGpuTargetIsConfigured_PreservesTargetForModelServer(
        string targetDevice)
    {
        var modelPath = Path.Combine(Path.GetTempPath(), $"esi-openvino-device-{Guid.NewGuid():N}");
        Directory.CreateDirectory(modelPath);
        var host = new FakeDockerContainerHost();
        var handler = new FakeOpenAiHandler(Path.GetFileName(modelPath));
        using var client = new HttpClient(handler);
        using var runtime = new OpenVinoDockerRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new OpenVinoLoadRequest(
            modelPath,
            targetDevice,
            Devices: new Dictionary<string, OpenVinoDeviceSetting>
            {
                [targetDevice] = new(true, 1f)
            }));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(modelPath, "openvino", configuration.RootElement));

            var request = host.StartedRequest
                ?? throw new InvalidOperationException("The Docker host did not receive a container request.");
            var argumentIndex = request.Arguments.ToList().IndexOf("--target_device");
            Assert.IsTrue(argumentIndex >= 0);
            Assert.AreEqual(targetDevice, request.Arguments[argumentIndex + 1]);

            var generation = new OpenAiBackendChatRequest(
                "OpenVINO",
                Path.GetFileName(modelPath),
                modelPath,
                [new OpenAiChatMessage("user", "Hello")],
                [new ChatMessage("user", "Hello")],
                null,
                new ChatGenerationOptions(MaxTokens: 8, ReasoningEffort: "none"),
                BackendVariantId: "openvino");
            await runtime.GenerateAsync(generation);
            Assert.IsFalse((handler.ChatRequestJson ?? string.Empty).Contains("\"reasoning_effort\"", StringComparison.Ordinal));
        }
        finally
        {
            await runtime.StopAsync();
            Directory.Delete(modelPath, recursive: true);
        }
    }

    private sealed class FakeDockerContainerHost : IDockerContainerHost
    {
        public DockerContainerRequest? StartedRequest { get; private set; }
        private bool stopped;

        public Task<DockerContainerHandle> StartAsync(
            DockerContainerRequest request,
            CancellationToken cancellationToken = default)
        {
            StartedRequest = request;
            stopped = false;
            return Task.FromResult(new DockerContainerHandle(
                "container-id",
                request.Name,
                new Uri($"http://127.0.0.1:{request.HostPort}/"),
                request.StopTimeoutSeconds));
        }

        public Task<bool> IsRunningAsync(DockerContainerHandle container, CancellationToken cancellationToken = default) =>
            Task.FromResult(!stopped);

        public Task StopAsync(DockerContainerHandle container, CancellationToken cancellationToken = default)
        {
            stopped = true;
            return Task.CompletedTask;
        }

        public Task<string> ReadLogsAsync(DockerContainerHandle container, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);
    }

    private sealed class FakeOpenAiHandler(string modelId) : HttpMessageHandler
    {
        public string? ChatRequestJson { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/v1/chat/completions")
            {
                ChatRequestJson = request.Content is null
                    ? null
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                const string stream =
                    "data: {\"choices\":[{\"delta\":{\"content\":\"ok\"},\"finish_reason\":null}]}\n\n" +
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":1,\"completion_tokens\":1}}\n\n" +
                    "data: [DONE]\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(stream, Encoding.UTF8, "text/event-stream")
                };
            }

            var response = request.RequestUri?.AbsolutePath == "/v1/models"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new { data = new[] { new { id = modelId } } }),
                        Encoding.UTF8,
                        "application/json")
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            return response;
        }
    }
}
