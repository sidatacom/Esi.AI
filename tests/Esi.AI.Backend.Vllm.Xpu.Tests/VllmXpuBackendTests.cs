using System.Net;
using System.Text;
using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Backend.Vllm.Xpu;
using Esi.AI.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Vllm.Xpu.Tests;

[TestClass]
public sealed class VllmXpuBackendTests
{
    [TestMethod]
    public void Descriptor_WhenModuleIsCreated_UsesStableXpuIdentity()
    {
        var descriptor = new VllmXpuBackendModule().Descriptor;

        Assert.AreEqual("vllm.xpu", descriptor.Id);
        Assert.AreEqual(ConfigurationBackend.Vllm, descriptor.Family);
        Assert.AreEqual("XPU", descriptor.Route);
    }

    [TestMethod]
    public void AddServices_WhenModuleIsRegistered_ProvidesDockerRuntime()
    {
        var services = new ServiceCollection();
        new VllmXpuBackendModule().AddServices(services);
        using var provider = services.BuildServiceProvider();

        var runtime = provider.GetRequiredService<IBackendRuntime>();

        Assert.IsInstanceOfType<VllmXpuRuntime>(runtime);
        Assert.AreEqual("vllm.xpu", runtime.Descriptor.Id);
        Assert.IsInstanceOfType<DockerContainerHost>(provider.GetRequiredService<IDockerContainerHost>());
    }

    [TestMethod]
    public void ResolveDevices_WhenXpuRouteIsSelected_ReturnsNormalizedRoute()
    {
        var configuration = new VllmLoadRequest(
            "org/model",
            ConfigurationBackend.Vllm,
            Device: "xpu:1",
            Devices: ["xpu:1"]);

        var devices = VllmDockerBackendRuntime.ResolveDevices(configuration, usesXpu: true);

        CollectionAssert.AreEqual(new[] { "xpu:1" }, devices.ToArray());
    }

    [TestMethod]
    public void ResolveDevices_WhenCudaRouteIsSelectedForXpu_RejectsRoute()
    {
        var configuration = new VllmLoadRequest(
            "org/model",
            ConfigurationBackend.Vllm,
            Device: "cuda:0",
            Devices: ["cuda:0"]);

        Assert.ThrowsExactly<ArgumentException>(() =>
            VllmDockerBackendRuntime.ResolveDevices(configuration, usesXpu: true));
    }

    [TestMethod]
    public async Task LoadGenerateAndStop_WhenOpenAiContainerIsReady_UsesXpuDockerAndStreamsResponse()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"esi-vllm-xpu-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "config.json"), "{}");
        var cachePath = Path.Combine(directory, "cache");
        var host = new FakeDockerContainerHost();
        var handler = new FakeOpenAiHandler("/models");
        using var client = new HttpClient(handler);
        using var runtime = new VllmXpuRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new VllmLoadRequest(
            directory,
            ConfigurationBackend.Vllm,
            MaxModelLength: 32768,
            TensorParallelSize: 1,
            Device: "xpu:1",
            Devices: ["xpu:1"],
            EnableXpuGraph: true,
            EnablePrefixCaching: true,
            XpuRuntimeSettings: new VllmXpuRuntimeSettings(
                OneApiDeviceSelector: "level_zero:gpu",
                CclZeIpcExchange: "disabled"),
            CacheDirectory: cachePath));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(directory, "vllm.xpu", configuration.RootElement));

            var status = runtime.GetStatus();
            Assert.IsTrue(status.IsModelLoaded);
            Assert.AreEqual("xpu:1", status.Devices.Single().DeviceId);
            Assert.AreEqual("vllm/vllm-openai-xpu:v0.28.0", host.StartedRequest!.Image);
            Assert.IsTrue(host.StartedRequest.Privileged);
            Assert.AreEqual("host", host.StartedRequest.IpcMode);
            Assert.AreEqual("xpu", host.StartedRequest.Environment!["VLLM_TARGET_DEVICE"]);
            Assert.AreEqual("1", host.StartedRequest.Environment["ZE_AFFINITY_MASK"]);
            Assert.AreEqual("disabled", host.StartedRequest.Environment["CCL_ZE_IPC_EXCHANGE"]);
            Assert.IsFalse(host.StartedRequest.Arguments.Contains("--enforce-eager"));
            CollectionAssert.Contains(
                host.StartedRequest.Devices!.Select(device => device.HostPath).ToArray(),
                "/dev/dri");

            var request = new OpenAiBackendChatRequest(
                "vLLM",
                "/models",
                directory,
                [new OpenAiChatMessage("user", "Say hello")],
                [new ChatMessage("user", "Say hello")],
                null,
                new ChatGenerationOptions(MaxTokens: 8),
                BackendVariantId: "vllm.xpu");
            var result = await runtime.GenerateAsync(request);

            Assert.AreEqual("container response", result.Text);
            Assert.AreEqual("/v1/chat/completions", handler.ChatRequestUri?.AbsolutePath);
            await runtime.StopAsync();
            Assert.IsTrue(host.Stopped);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadAsync_WhenLegacyBf16MtpPatchIsRequested_RejectsBeforeStartingContainer()
    {
        var host = new FakeDockerContainerHost();
        using var runtime = new VllmXpuRuntime(host);
        using var configuration = JsonSerializer.SerializeToDocument(new VllmLoadRequest(
            "org/model",
            ConfigurationBackend.Vllm,
            Device: "xpu:0",
            Devices: ["xpu:0"],
            EnableBf16MtpDraft: true));

        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            runtime.LoadAsync(new BackendLoadRequest("org/model", "vllm.xpu", configuration.RootElement)));

        StringAssert.Contains(exception.Message, "former host-side BF16 MTP patch");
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
