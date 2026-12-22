using System.Net;
using System.Text;
using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Backend.Vllm.Cuda12;
using Esi.AI.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Vllm.Cuda12.Tests;

[TestClass]
public sealed class VllmCuda12BackendTests
{
    [TestMethod]
    public void Descriptor_WhenModuleIsCreated_UsesStableCuda12Identity()
    {
        var descriptor = new VllmCuda12BackendModule().Descriptor;

        Assert.AreEqual("vllm.cuda12", descriptor.Id);
        Assert.AreEqual(ConfigurationBackend.Vllm, descriptor.Family);
        Assert.AreEqual("CUDA12", descriptor.Route);
    }

    [TestMethod]
    public void AddServices_WhenModuleIsRegistered_ProvidesDockerRuntime()
    {
        var services = new ServiceCollection();
        new VllmCuda12BackendModule().AddServices(services);
        using var provider = services.BuildServiceProvider();

        var runtime = provider.GetRequiredService<IBackendRuntime>();

        Assert.IsInstanceOfType<VllmCuda12Runtime>(runtime);
        Assert.AreEqual("vllm.cuda12", runtime.Descriptor.Id);
        Assert.IsInstanceOfType<DockerContainerHost>(provider.GetRequiredService<IDockerContainerHost>());
    }

    [TestMethod]
    public void BuildServeArguments_WhenEngineSettingsAreProvided_ForwardsOpenAiServerOptions()
    {
        var configuration = new VllmLoadRequest(
            "/models/qwen",
            ConfigurationBackend.Vllm,
            GpuMemoryUtilization: 88,
            MaxModelLength: 131072,
            TensorParallelSize: 2,
            TrustRemoteCode: true,
            EnforceEager: true,
            DType: "float16",
            KvCacheDType: "fp8",
            SpeculativeConfigJson: """{"method":"qwen3_5_mtp","num_speculative_tokens":2}""",
            MaxNumSeqs: 1,
            MaxNumBatchedTokens: 8192,
            EnablePrefixCaching: true,
            ToolCallParser: "hermes");

        var arguments = VllmDockerBackendRuntime.BuildServeArguments(configuration, "/models/qwen", usesXpu: false);

        CollectionAssert.Contains(arguments.ToArray(), "--max-model-len");
        CollectionAssert.Contains(arguments.ToArray(), "131072");
        CollectionAssert.Contains(arguments.ToArray(), "0.88");
        CollectionAssert.Contains(arguments.ToArray(), "--enable-auto-tool-choice");
        CollectionAssert.Contains(arguments.ToArray(), "--tool-call-parser");
        CollectionAssert.Contains(arguments.ToArray(), "--speculative-config");
        CollectionAssert.Contains(arguments.ToArray(), configuration.SpeculativeConfigJson);
    }

    [TestMethod]
    public async Task LoadGenerateAndStop_WhenOpenAiContainerIsReady_UsesDockerAndStreamsResponse()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"esi-vllm-cuda-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var modelPath = Path.Combine(directory, "config.json");
        var cachePath = Path.Combine(directory, "cache");
        await File.WriteAllTextAsync(modelPath, "{}");
        var host = new FakeDockerContainerHost();
        var handler = new FakeOpenAiHandler("/models");
        using var client = new HttpClient(handler);
        using var runtime = new VllmCuda12Runtime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new VllmLoadRequest(
            directory,
            ConfigurationBackend.Vllm,
            GpuMemoryUtilization: 90,
            MaxModelLength: 8192,
            TensorParallelSize: 1,
            Devices: ["cuda:0"],
            CacheDirectory: cachePath));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(directory, "vllm.cuda12", configuration.RootElement));

            var status = runtime.GetStatus();
            Assert.IsTrue(status.IsModelLoaded);
            Assert.AreEqual("vllm.cuda12", status.BackendVariantId);
            Assert.IsNotNull(host.StartedRequest);
            Assert.AreEqual("vllm/vllm-openai:v0.28.0", host.StartedRequest.Image);
            Assert.IsTrue(host.StartedRequest.UseAllNvidiaGpus);
            Assert.AreEqual("host", host.StartedRequest.IpcMode);
            Assert.AreEqual(120, host.StartedRequest.StopTimeoutSeconds);
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "/models");

            var chat = new OpenAiBackendChatRequest(
                "vLLM",
                "/models",
                directory,
                [new OpenAiChatMessage("user", "Say hello")],
                [new ChatMessage("user", "Say hello")],
                null,
                new ChatGenerationOptions(MaxTokens: 8),
                BackendVariantId: "vllm.cuda12");
            var result = await runtime.GenerateAsync(chat);

            Assert.AreEqual("container response", result.Text);
            Assert.AreEqual("/v1/chat/completions", handler.ChatRequestUri?.AbsolutePath);
            await runtime.StopAsync();
            Assert.IsTrue(host.Stopped);
            Assert.IsFalse(runtime.GetStatus().IsModelLoaded);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadAsync_WhenVariantDoesNotMatch_RejectsBeforeStartingContainer()
    {
        var host = new FakeDockerContainerHost();
        using var runtime = new VllmCuda12Runtime(host);
        using var configuration = JsonDocument.Parse("{}");
        var request = new BackendLoadRequest("org/model", "vllm.xpu", configuration.RootElement);

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => runtime.LoadAsync(request));

        Assert.IsNull(host.StartedRequest);
    }

    private sealed class FakeDockerContainerHost : IDockerContainerHost
    {
        public DockerContainerRequest? StartedRequest { get; private set; }
        public bool Stopped { get; private set; }

        public Task<DockerContainerHandle> StartAsync(
            DockerContainerRequest request,
            CancellationToken cancellationToken = default)
        {
            StartedRequest = request;
            return Task.FromResult(new DockerContainerHandle(
                "container-id",
                request.Name,
                new Uri($"http://127.0.0.1:{request.HostPort}/"),
                request.StopTimeoutSeconds));
        }

        public Task<bool> IsRunningAsync(DockerContainerHandle container, CancellationToken cancellationToken = default) =>
            Task.FromResult(!Stopped);

        public Task StopAsync(DockerContainerHandle container, CancellationToken cancellationToken = default)
        {
            Stopped = true;
            return Task.CompletedTask;
        }

        public Task<string> ReadLogsAsync(DockerContainerHandle container, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);
    }

    private sealed class FakeOpenAiHandler(string modelId) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public Uri? ChatRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            if (request.RequestUri?.AbsolutePath == "/v1/models")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        data = new[] { new { id = modelId } }
                    }))
                });
            }

            if (request.RequestUri?.AbsolutePath == "/v1/chat/completions")
            {
                ChatRequestUri = request.RequestUri;
                const string stream =
                    "data: {\"choices\":[{\"delta\":{\"content\":\"container response\"},\"finish_reason\":null}]}\n\n" +
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
                    "data: [DONE]\n\n";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(stream, Encoding.UTF8, "text/event-stream")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
