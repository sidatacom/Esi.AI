using System.Text.Json;
using System.Net;
using System.Text;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.OpenVino.Tests;

[TestClass]
public sealed class OpenVinoBackendTests
{
    [TestMethod]
    public void Descriptor_WhenModuleIsCreated_UsesStableOpenVinoIdentity()
    {
        var descriptor = new OpenVinoDockerBackendModule().Descriptor;

        Assert.AreEqual("openvino", descriptor.Id);
        Assert.AreEqual(ConfigurationBackend.OpenVino, descriptor.Family);
        Assert.AreEqual("OpenVINO", descriptor.Route);
    }

    [TestMethod]
    public void AddServices_WhenModuleIsRegistered_ProvidesUnifiedContainerRuntime()
    {
        var services = new ServiceCollection();
        new OpenVinoDockerBackendModule().AddServices(services);
        using var provider = services.BuildServiceProvider();

        var runtime = provider.GetRequiredService<IBackendRuntime>();

        Assert.IsInstanceOfType<OpenVinoDockerRuntime>(runtime);
        Assert.AreEqual("openvino", runtime.Descriptor.Id);
    }

    [TestMethod]
    public async Task LoadAsync_WhenCpuDeviceIsRequested_StartsCpuContainer()
    {
        var modelPath = Path.Combine(Path.GetTempPath(), $"esi-ai-openvino-{Guid.NewGuid():N}.gguf");
        await File.WriteAllBytesAsync(modelPath, [1]);
        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new FakeOpenAiHandler(Path.GetFileNameWithoutExtension(modelPath)));
        using var runtime = new OpenVinoDockerRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new OpenVinoLoadRequest(modelPath, "CPU"));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(modelPath, "openvino", configuration.RootElement));
            Assert.IsTrue(host.Started);
            Assert.IsNotNull(host.StartedRequest);
            CollectionAssert.Contains(host.StartedRequest.Arguments.ToArray(), "CPU");
        }
        finally
        {
            File.Delete(modelPath);
        }
    }

    private sealed class FakeDockerContainerHost : IDockerContainerHost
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
                "fake-container-id",
                request.Name,
                new Uri($"http://127.0.0.1:{request.HostPort}/")));
        }

        public Task<bool> IsRunningAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task StopAsync(DockerContainerHandle container, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<string> ReadLogsAsync(
            DockerContainerHandle container,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);
    }

    private sealed class FakeOpenAiHandler(string modelId) : HttpMessageHandler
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
                        $$"""{"data":[{"id":"{{modelId}}"}]}""",
                        Encoding.UTF8,
                        "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
