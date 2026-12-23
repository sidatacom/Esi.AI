using System.Net;
using System.Text;
using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Tests;

[TestClass]
public sealed class LlamaCacheTypeTests
{
    [TestMethod]
    public async Task LoadAsync_WhenSplitGgufSetIsComplete_UsesSetAliasAndRequiresAllShards()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"esi-llama-split-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var first = Path.Combine(directory, "Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf");
        var second = Path.Combine(directory, "Qwen4-35B-A3B-UD-IQ4_XS-00002-of-00002.gguf");
        await File.WriteAllBytesAsync(first, [1, 2, 3]);
        await File.WriteAllBytesAsync(second, [4, 5, 6]);
        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new FakeOpenAiHandler("Qwen4-35B-A3B-UD-IQ4_XS"));
        using var runtime = new LlamaSyclDockerRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new LoadModelRequest(
            first,
            "SYCL",
            -1,
            32768,
            new Dictionary<string, float>(),
            new LlamaAdvancedSettings(),
            Devices: ["SYCL0"]));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(first, "llama.sycl", configuration.RootElement));

            var request = host.StartedRequest
                ?? throw new InvalidOperationException("The Docker host did not receive a container request.");
            Assert.AreEqual(
                "Qwen4-35B-A3B-UD-IQ4_XS",
                GetOptionValue(request.Arguments, "--alias"));
            Assert.AreEqual(
                "/models/" + Path.GetFileName(first),
                GetOptionValue(request.Arguments, "--model"));
        }
        finally
        {
            await runtime.StopAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadAsync_WhenSplitGgufSetIsIncomplete_RejectsLoadBeforeContainerStart()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"esi-llama-split-incomplete-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var first = Path.Combine(directory, "Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf");
        await File.WriteAllBytesAsync(first, [1, 2, 3]);
        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new FakeOpenAiHandler("Qwen4-35B-A3B-UD-IQ4_XS"));
        using var runtime = new LlamaSyclDockerRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new LoadModelRequest(
            first,
            "SYCL",
            -1,
            32768,
            new Dictionary<string, float>(),
            new LlamaAdvancedSettings(),
            Devices: ["SYCL0"]));

        try
        {
            var exception = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
                () => runtime.LoadAsync(new BackendLoadRequest(first, "llama.sycl", configuration.RootElement)));
            StringAssert.Contains(exception.Message, "split GGUF model set");
            Assert.IsNull(host.StartedRequest);
        }
        finally
        {
            await runtime.StopAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadAsync_WhenCacheTypesUseUiCasing_EmitsLlamaCppLowercaseValues()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"esi-llama-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var modelPath = Path.Combine(directory, "model.gguf");
        await File.WriteAllBytesAsync(modelPath, [1]);
        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new FakeOpenAiHandler("model"));
        using var runtime = new LlamaSyclDockerRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new LoadModelRequest(
            modelPath,
            "SYCL",
            -1,
            32768,
            new Dictionary<string, float>(),
            new LlamaAdvancedSettings(TypeK: "F16", TypeV: "Q8_0"),
            Devices: ["SYCL0"]));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(modelPath, "llama.sycl", configuration.RootElement));

            var arguments = (host.StartedRequest
                ?? throw new InvalidOperationException("The Docker host did not receive a container request.")).Arguments;
            Assert.AreEqual("f16", GetOptionValue(arguments, "--cache-type-k"));
            Assert.AreEqual("q8_0", GetOptionValue(arguments, "--cache-type-v"));
        }
        finally
        {
            await runtime.StopAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string GetOptionValue(IReadOnlyList<string> arguments, string option)
    {
        var index = arguments.ToList().IndexOf(option);
        Assert.IsTrue(index >= 0 && index + 1 < arguments.Count, $"Option '{option}' was not emitted with a value.");
        return arguments[index + 1];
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
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = request.RequestUri?.AbsolutePath == "/v1/models"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new { data = new[] { new { id = modelId } } }),
                        Encoding.UTF8,
                        "application/json")
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            return Task.FromResult(response);
        }
    }
}
