using System.Net;
using System.Text;
using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Backend.Vllm.Xpu;
using Esi.AI.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Tests;

[TestClass]
public sealed class VllmXpuOptionsTests
{
    [TestMethod]
    public async Task LoadAsync_WhenQwenXpuOptionsAreConfigured_PassesThemToTheServeCommand()
    {
        var modelPath = Path.Combine(Path.GetTempPath(), $"esi-vllm-xpu-options-{Guid.NewGuid():N}");
        Directory.CreateDirectory(modelPath);
        await File.WriteAllTextAsync(Path.Combine(modelPath, "config.json"), "{}");

        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new FakeOpenAiHandler("/models"));
        using var runtime = new VllmXpuRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new VllmLoadRequest(
            modelPath,
            ConfigurationBackend.Vllm,
            MaxModelLength: 32768,
            TensorParallelSize: 1,
            Device: "xpu:0",
            Devices: ["xpu:0"],
            KvCacheDType: "fp8",
            EnablePrefixCaching: true,
            EnableXpuGraph: true,
            SafetensorsLoadStrategy: "lazy",
            LanguageModelOnly: true,
            EnableChunkedPrefill: true,
            CompilationConfigJson: "{\"cudagraph_mode\":\"NONE\"}",
            CacheDirectory: Path.Combine(modelPath, "cache")));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(modelPath, "vllm.xpu", configuration.RootElement));
            Assert.IsTrue(runtime.GetStatus().IsModelLoaded);

            var arguments = (host.StartedRequest
                ?? throw new InvalidOperationException("The Docker host did not receive a container request.")).Arguments;
            Assert.AreEqual("32768", GetOptionValue(arguments, "--max-model-len"));
            Assert.AreEqual("1", GetOptionValue(arguments, "--tensor-parallel-size"));
            Assert.AreEqual("fp8", GetOptionValue(arguments, "--kv-cache-dtype"));
            Assert.AreEqual("lazy", GetOptionValue(arguments, "--safetensors-load-strategy"));
            Assert.AreEqual("{\"cudagraph_mode\":\"NONE\"}", GetOptionValue(arguments, "--compilation-config"));
            CollectionAssert.Contains(arguments.ToArray(), "--enable-prefix-caching");
            CollectionAssert.Contains(arguments.ToArray(), "--language-model-only");
            CollectionAssert.Contains(arguments.ToArray(), "--enable-chunked-prefill");
            CollectionAssert.DoesNotContain(arguments.ToArray(), "--enforce-eager");

            var tokens = new List<string>();
            var result = await runtime.GenerateAsync(
                CreateChatRequest(modelPath),
                token =>
                {
                    tokens.Add(token);
                    return Task.CompletedTask;
                });
            Assert.AreEqual("container response", result.Text);
            CollectionAssert.AreEqual(new[] { "container response" }, tokens.ToArray());
        }
        finally
        {
            await runtime.StopAsync();
            Assert.IsFalse(runtime.GetStatus().IsModelLoaded);
            Directory.Delete(modelPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadAsync_WhenSafetensorsStrategyIsNull_UsesTheModelDefault()
    {
        var cachePath = Path.Combine(Path.GetTempPath(), $"esi-vllm-xpu-cache-{Guid.NewGuid():N}");
        string? safetensorsLoadStrategy = null;
        using var configuration = JsonSerializer.SerializeToDocument(new
        {
            ModelPath = "org/model",
            Backend = ConfigurationBackend.Vllm,
            Device = "xpu:0",
            Devices = new[] { "xpu:0" },
            CacheDirectory = cachePath,
            SafetensorsLoadStrategy = safetensorsLoadStrategy
        });

        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new FakeOpenAiHandler("org/model"));
        using var runtime = new VllmXpuRuntime(host, client);

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest("org/model", "vllm.xpu", configuration.RootElement));

            var arguments = (host.StartedRequest
                ?? throw new InvalidOperationException("The Docker host did not receive a container request.")).Arguments;
            CollectionAssert.DoesNotContain(arguments.ToArray(), "--safetensors-load-strategy");
            Assert.IsTrue(runtime.GetStatus().IsModelLoaded);
        }
        finally
        {
            await runtime.StopAsync();
            if (Directory.Exists(cachePath))
                Directory.Delete(cachePath, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadAsync_WhenContainerExitsBeforeReadiness_StopsItAndReportsLogs()
    {
        var cachePath = Path.Combine(Path.GetTempPath(), $"esi-vllm-xpu-error-cache-{Guid.NewGuid():N}");
        var host = new FakeDockerContainerHost(startsRunning: false, logs: "engine exited");
        using var client = new HttpClient(new FakeOpenAiHandler("org/model"));
        using var runtime = new VllmXpuRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new VllmLoadRequest(
            "org/model",
            ConfigurationBackend.Vllm,
            Device: "xpu:0",
            Devices: ["xpu:0"],
            CacheDirectory: cachePath));

        try
        {
            var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                runtime.LoadAsync(new BackendLoadRequest("org/model", "vllm.xpu", configuration.RootElement)));

            StringAssert.Contains(exception.Message, "engine exited");
            Assert.IsTrue(host.Stopped);
            Assert.IsFalse(runtime.GetStatus().IsModelLoaded);
        }
        finally
        {
            if (Directory.Exists(cachePath))
                Directory.Delete(cachePath, recursive: true);
        }
    }

    [TestMethod]
    public async Task GenerateAsync_WhenCallerCancels_PropagatesCancellation()
    {
        var cachePath = Path.Combine(Path.GetTempPath(), $"esi-vllm-xpu-cancel-cache-{Guid.NewGuid():N}");
        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new FakeOpenAiHandler("org/model", delayChat: true));
        using var runtime = new VllmXpuRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new VllmLoadRequest(
            "org/model",
            ConfigurationBackend.Vllm,
            Device: "xpu:0",
            Devices: ["xpu:0"],
            CacheDirectory: cachePath));

        await runtime.LoadAsync(new BackendLoadRequest("org/model", "vllm.xpu", configuration.RootElement));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        try
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                runtime.GenerateAsync(CreateChatRequest("org/model"), cancellationToken: cancellation.Token));
        }
        finally
        {
            await runtime.StopAsync();
            if (Directory.Exists(cachePath))
                Directory.Delete(cachePath, recursive: true);
        }
    }

    private static OpenAiBackendChatRequest CreateChatRequest(string modelPath) =>
        new(
            "vLLM",
            modelPath,
            modelPath,
            [new OpenAiChatMessage("user", "Say hello")],
            [new ChatMessage("user", "Say hello")],
            null,
            new ChatGenerationOptions(MaxTokens: 8),
            BackendVariantId: "vllm.xpu");

    private static string GetOptionValue(IReadOnlyList<string> arguments, string option)
    {
        var index = arguments.ToList().IndexOf(option);
        Assert.IsTrue(index >= 0 && index + 1 < arguments.Count, $"Option '{option}' was not emitted with a value.");
        return arguments[index + 1];
    }

    private sealed class FakeDockerContainerHost : IDockerContainerHost
    {
        private readonly bool startsRunning;
        private readonly string logs;

        public FakeDockerContainerHost(bool startsRunning = true, string logs = "")
        {
            this.startsRunning = startsRunning;
            this.logs = logs;
        }

        public DockerContainerRequest? StartedRequest { get; private set; }
        public bool Stopped => isStopped;
        private bool isStopped;

        public Task<DockerContainerHandle> StartAsync(
            DockerContainerRequest request,
            CancellationToken cancellationToken = default)
        {
            StartedRequest = request;
            isStopped = false;
            return Task.FromResult(new DockerContainerHandle(
                "container-id",
                request.Name,
                new Uri($"http://127.0.0.1:{request.HostPort}/"),
                request.StopTimeoutSeconds));
        }

        public Task<bool> IsRunningAsync(DockerContainerHandle container, CancellationToken cancellationToken = default) =>
            Task.FromResult(startsRunning && !isStopped);

        public Task StopAsync(DockerContainerHandle container, CancellationToken cancellationToken = default)
        {
            isStopped = true;
            return Task.CompletedTask;
        }

        public Task<string> ReadLogsAsync(DockerContainerHandle container, CancellationToken cancellationToken = default) =>
            Task.FromResult(logs);
    }

    private sealed class FakeOpenAiHandler(string modelId, bool delayChat = false) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/v1/models")
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new { data = new[] { new { id = modelId } } }),
                        Encoding.UTF8,
                        "application/json")
                };
                return response;
            }

            if (request.RequestUri?.AbsolutePath == "/v1/chat/completions")
            {
                if (delayChat)
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

                const string stream =
                    "data: {\"choices\":[{\"delta\":{\"content\":\"container response\"},\"finish_reason\":null}]}\n\n" +
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
                    "data: [DONE]\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(stream, Encoding.UTF8, "text/event-stream")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
