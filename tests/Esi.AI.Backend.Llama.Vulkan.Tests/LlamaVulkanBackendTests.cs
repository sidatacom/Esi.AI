using System.Text;
using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Llama.Vulkan.Tests;

[TestClass]
public sealed class LlamaVulkanBackendTests
{
    [TestMethod]
    public void Descriptor_WhenModuleIsCreated_UsesStableVulkanIdentity()
    {
        var module = new LlamaVulkanDockerBackendModule();

        Assert.AreEqual("llama.vulkan", module.Descriptor.Id);
        Assert.AreEqual("Vulkan", module.Descriptor.Route);
    }

    [TestMethod]
    public void AddServices_WhenModuleIsRegistered_ProvidesContainerRuntime()
    {
        var services = new ServiceCollection();
        new LlamaVulkanDockerBackendModule().AddServices(services);
        using var provider = services.BuildServiceProvider();

        var runtime = provider.GetRequiredService<IBackendRuntime>();

        Assert.IsInstanceOfType<LlamaVulkanDockerRuntime>(runtime);
        Assert.AreEqual("llama.vulkan", runtime.Descriptor.Id);
    }

    [TestMethod]
    public void AddBackendModule_WhenMultipleModulesAreRegistered_ResolvesEachVariant()
    {
        var services = new ServiceCollection();
        services.AddBackendModule(new LlamaVulkanDockerBackendModule());
        services.AddBackendModule(new LlamaCuda12DockerBackendModule());
        using var provider = services.BuildServiceProvider();

        var resolver = provider.GetRequiredService<IBackendRuntimeResolver>();

        Assert.AreEqual(2, resolver.Runtimes.Count);
        Assert.AreEqual("llama.vulkan", resolver.Resolve("llama.vulkan").Descriptor.Id);
        Assert.AreEqual("llama.cuda12", resolver.Resolve("llama.cuda12").Descriptor.Id);
        Assert.AreEqual("llama.vulkan", resolver.Resolve(ConfigurationBackend.Llama, "Vulkan").Descriptor.Id);
    }

    [TestMethod]
    public async Task LoadAsync_WhenOpenVinoCpuRouteIsRequested_RejectsBeforeStartingContainer()
    {
        var modelPath = Path.Combine(Path.GetTempPath(), $"esi-ai-openvino-{Guid.NewGuid():N}.gguf");
        await File.WriteAllBytesAsync(modelPath, [1]);
        var host = new FakeDockerContainerHost();
        using var runtime = new OpenVinoDockerRuntime(host);
        using var configuration = JsonSerializer.SerializeToDocument(new OpenVinoLoadRequest(modelPath, "CPU"));

        try
        {
            var exception = await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                runtime.LoadAsync(new BackendLoadRequest(modelPath, "openvino", configuration.RootElement)));

            StringAssert.Contains(exception.Message, "GPU, MULTI:GPU, or NPU");
            Assert.IsNull(host.StartedRequest);
        }
        finally
        {
            File.Delete(modelPath);
        }
    }

    [TestMethod]
    public void BuildRunArguments_WhenModelMountIsConfigured_BindsThePublishedPortToLoopback()
    {
        var request = new DockerContainerRequest(
            "esi-ai-test",
            "engine/image:tag",
            8123,
            8080,
            ["--model", "/models/model with spaces.gguf", ";not-a-shell-command"],
            [new DockerVolumeMount(Path.GetTempPath(), "/models")]);

        var arguments = DockerContainerHost.BuildRunArguments(request);

        CollectionAssert.Contains(arguments.ToArray(), "127.0.0.1:8123:8080");
        CollectionAssert.Contains(arguments.ToArray(), "/models/model with spaces.gguf");
        CollectionAssert.Contains(arguments.ToArray(), ";not-a-shell-command");
        Assert.IsFalse(arguments.Contains("--privileged"));
    }

    [TestMethod]
    public void BuildRunArguments_WhenEngineRequiresSharedResources_AddsStructuredDockerOptions()
    {
        var request = new DockerContainerRequest(
            "esi-ai-vllm-xpu",
            "engine/image:tag",
            8123,
            8000,
            ["--model", "/models/model"],
            IpcMode: "host",
            SharedMemorySize: "2g",
            MemlockUnlimited: true,
            Privileged: true,
            StopTimeoutSeconds: 120);

        var arguments = DockerContainerHost.BuildRunArguments(request);

        CollectionAssert.Contains(arguments.ToArray(), "host");
        CollectionAssert.Contains(arguments.ToArray(), "2g");
        CollectionAssert.Contains(arguments.ToArray(), "memlock=-1:-1");
        CollectionAssert.Contains(arguments.ToArray(), "--privileged");
        CollectionAssert.Contains(arguments.ToArray(), "120");
    }

    [TestMethod]
    public void ContainerStatus_WhenCpuIsSaturated_RemainsUsable()
    {
        var status = new DockerContainerStatus(
            "fake-container-id",
            "esi-ai-test",
            true,
            "running",
            "healthy",
            false,
            false,
            false,
            false,
            0,
            string.Empty,
            CpuPercent: 100.8,
            MemoryUsageBytes: 625_000_000,
            MemoryLimitBytes: 32_000_000_000,
            PidCount: 25,
            HostLoadAverage: 1,
            HostMemoryUsageBytes: 13_000_000_000,
            HostMemoryLimitBytes: 32_000_000_000);

        Assert.IsTrue(status.IsUsable);
        Assert.IsFalse(status.HostFreezeRisk);
    }

    [TestMethod]
    public async Task LoadAsync_WhenReadinessReturnsThreeTransientFailures_WaitsUntilModelIsReady()
    {
        var modelPath = Path.Combine(Path.GetTempPath(), $"esi-ai-{Guid.NewGuid():N}.gguf");
        await File.WriteAllBytesAsync(modelPath, [1]);
        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new DelayedFakeOpenAiHandler(
            Path.GetFileNameWithoutExtension(modelPath),
            transientFailures: 3));
        using var runtime = new LlamaVulkanDockerRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new LoadModelRequest(
            modelPath,
            "Vulkan",
            -1,
            32768,
            new Dictionary<string, float>(),
            new LlamaAdvancedSettings()));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(modelPath, "llama.vulkan", configuration.RootElement));

            Assert.IsTrue(runtime.GetStatus().IsModelLoaded);
        }
        finally
        {
            await runtime.UnloadAsync(modelPath);
            File.Delete(modelPath);
        }
    }

    [TestMethod]
    public async Task LoadGenerateAndStop_WhenOpenAiContainerIsReady_StreamsResponseAndStopsContainer()
    {
        var modelPath = Path.Combine(Path.GetTempPath(), $"esi-ai-{Guid.NewGuid():N}.gguf");
        await File.WriteAllBytesAsync(modelPath, [1]);
        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new FakeOpenAiHandler(Path.GetFileNameWithoutExtension(modelPath)));
        using var runtime = new LlamaCuda12DockerRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new LoadModelRequest(
            modelPath,
            "CUDA",
            12,
            4096,
            new Dictionary<string, float>(),
            new LlamaAdvancedSettings(Threads: 4, BatchSize: 64)));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(modelPath, "llama.cuda12", configuration.RootElement));

            var status = runtime.GetStatus();
            Assert.IsTrue(status.IsModelLoaded);
            Assert.AreEqual("llama.cuda12", status.BackendVariantId);
            Assert.AreEqual(12, status.GpuLayerCount);
            Assert.IsNotNull(host.StartedRequest);
            Assert.AreEqual("ghcr.io/ggml-org/llama.cpp:server-cuda", host.StartedRequest.Image);
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "--ctx-size");
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "4096");
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "12");

            var chat = new OpenAiBackendChatRequest(
                "CUDA",
                Path.GetFileNameWithoutExtension(modelPath),
                modelPath,
                [new OpenAiChatMessage("user", "Say hello")],
                [new ChatMessage("user", "Say hello")],
                null,
                new ChatGenerationOptions(MaxTokens: 8),
                BackendVariantId: "llama.cuda12");
            var deltas = new List<string>();
            var result = await runtime.GenerateAsync(chat, delta =>
            {
                deltas.Add(delta);
                return Task.CompletedTask;
            });

            Assert.AreEqual("container response", result.Text);
            CollectionAssert.AreEqual(new[] { "container response" }, deltas);
            await runtime.StopAsync();
            Assert.IsTrue(host.Stopped);
            Assert.IsFalse(runtime.GetStatus().IsModelLoaded);
        }
        finally
        {
            File.Delete(modelPath);
        }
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
                "fake-container-id",
                request.Name,
                new Uri($"http://127.0.0.1:{request.HostPort}/")));
        }

        public Task<bool> IsRunningAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(!Stopped);

        public Task StopAsync(DockerContainerHandle container, CancellationToken cancellationToken = default)
        {
            Stopped = true;
            return Task.CompletedTask;
        }

        public Task<string> ReadLogsAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);
    }

    private sealed class DelayedFakeOpenAiHandler(
        string modelId,
        int transientFailures) : HttpMessageHandler
    {
        private int readinessAttempts;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/v1/models")
            {
                if (readinessAttempts++ < transientFailures)
                {
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
                }

                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        data = new[] { new { id = modelId } }
                    }))
                });
            }

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    private sealed class FakeOpenAiHandler(string modelId) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/v1/models")
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        data = new[] { new { id = modelId } }
                    }))
                });
            }

            if (request.RequestUri?.AbsolutePath == "/v1/chat/completions")
            {
                const string stream =
                    "data: {\"choices\":[{\"delta\":{\"content\":\"container response\"},\"finish_reason\":null}]}\n\n" +
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
                    "data: [DONE]\n\n";
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(stream, Encoding.UTF8, "text/event-stream")
                });
            }

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }
}
