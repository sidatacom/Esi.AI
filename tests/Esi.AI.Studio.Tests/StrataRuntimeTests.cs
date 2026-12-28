using System.Net;
using System.Text;
using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Backend.Strata;
using Esi.AI.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class StrataRuntimeTests
{
    [TestMethod]
    public void NvidiaProfilePayload_WhenWrappedByVariantId_Deserializes()
    {
        const string configurationJson =
            """
            {"strata.nvidia":{"modelPath":"/models/qwen.strata","preset":"esi-qwen4-nvidia","family":"qwen","model":"IQ3_XXS","backend":"nvidia","dataDir":"/models/strata-data","containerDataDirectory":null,"contextSize":131072,"kv":"int8","parallelRequests":1,"drafting":"mtp","draftVocab":"","vision":"off","loop":"off","gpu":"","gpuRoles":"","tune":"skip","tuneAllowSmall":false,"retune":false,"setValues":[],"startupTimeout":null}}
            """;

        var request = BackendConfigurationJson.Deserialize<StrataLoadRequest>(
            configurationJson,
            "strata.nvidia");

        Assert.AreEqual("nvidia", request.Backend);
        Assert.AreEqual(131072U, request.ContextSize);
        Assert.AreEqual("mtp", request.Drafting);
    }

    [TestMethod]
    public async Task LoadAsync_WhenNvidiaVariantIsSelected_UsesCudaImageAndNvidiaBackend()
    {
        var root = Path.Combine(Path.GetTempPath(), $"esi-strata-nvidia-{Guid.NewGuid():N}");
        var modelDirectory = Path.Combine(root, "model");
        Directory.CreateDirectory(modelDirectory);
        var modelPath = Path.Combine(modelDirectory, "qwen.strata");
        await File.WriteAllBytesAsync(modelPath, [1]);
        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new FakeOpenAiHandler("qwen/model", supportsImageInput: false));
        using var runtime = new StrataDockerRuntime(
            StrataDockerRuntime.NvidiaRuntimeDescriptor,
            host,
            client);
        using var configuration = JsonSerializer.SerializeToDocument(new StrataLoadRequest(
            modelPath,
            Preset: "studio",
            Backend: "intel",
            ContextSize: 131072,
            Kv: "int8",
            ParallelRequests: 1,
            Drafting: "mtp"));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(
                modelPath,
                "strata.nvidia",
                configuration.RootElement));

            var container = host.StartedRequest;
            Assert.IsNotNull(container);
            Assert.AreEqual("ghcr.io/niko1221/strata:0.2.38-cuda12", container.Image);
            Assert.IsTrue(container.UseAllNvidiaGpus);
            Assert.AreEqual("studio", container.Environment!["PRESET"]);
            Assert.IsTrue(container.Volumes?.Any(volume => volume.ContainerPath == "/data") == true);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadGenerateAndStop_WhenIntelContainerIsReady_UsesSyclImageAndAuthenticatedOpenAiApi()
    {
        var root = Path.Combine(Path.GetTempPath(), $"esi-strata-{Guid.NewGuid():N}");
        var modelDirectory = Path.Combine(root, "model");
        var preparedDataDirectory = Path.Combine(root, "prepared-data");
        var containerDataDirectory = Path.Combine(root, "container-data");
        Directory.CreateDirectory(modelDirectory);
        Directory.CreateDirectory(preparedDataDirectory);
        var modelPath = Path.Combine(modelDirectory, "qwen.strata");
        await File.WriteAllBytesAsync(modelPath, [1]);

        var host = new FakeDockerContainerHost();
        var handler = new FakeOpenAiHandler("qwen/model", supportsImageInput: true);
        using var client = new HttpClient(handler);
        using var runtime = new StrataDockerRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new StrataLoadRequest(
            modelPath,
            Preset: "studio",
            Backend: "intel",
            DataDir: preparedDataDirectory,
            ContainerDataDirectory: containerDataDirectory,
            ContextSize: 262144,
            Kv: "int8",
            ParallelRequests: 2,
            Drafting: "mtp",
            Vision: "on",
            Gpu: "0",
            SetValues: ["spec=4"]));

        try
        {
            await runtime.LoadAsync(new BackendLoadRequest(
                modelPath,
                "strata.intel",
                configuration.RootElement));

            var container = host.StartedRequest;
            Assert.IsNotNull(container);
            Assert.AreEqual("ghcr.io/niko1221/strata:0.2.38-sycl", container.Image);
            Assert.AreEqual("/bin/sh", container.Entrypoint);
            Assert.IsTrue(container.EntrypointArguments?.Any(argument =>
                argument.Contains("--backend sycl", StringComparison.Ordinal)) == true);
            Assert.IsFalse(container.UseAllNvidiaGpus);
            Assert.IsTrue(container.Devices!.Any(device => device.HostPath == "/dev/dri"));
            Assert.AreEqual("8080", container.Environment!["PORT"]);
            Assert.AreEqual("studio", container.Environment["PRESET"]);
            Assert.AreEqual("/models/qwen.strata", container.Environment["MODEL_PATH"]);
            Assert.AreEqual("262144", container.Environment["CONTEXT"]);
            Assert.AreEqual("mtp", container.Environment["DRAFTING"]);
            Assert.AreEqual("on", container.Environment["VISION"]);
            Assert.AreEqual("spec=4", container.Environment["STRATA_SET"]);
            Assert.AreEqual(64, container.Environment["API_KEY"].Length);
            Assert.IsTrue(container.Volumes?.Any(volume =>
                volume.HostPath == containerDataDirectory && volume.ContainerPath == "/data") == true);
            Assert.IsTrue(container.Volumes?.Any(volume =>
                volume.HostPath == preparedDataDirectory && volume.ContainerPath == "/data/Strata-data") == true);
            Assert.AreEqual(Path.GetFullPath(modelPath), runtime.GetStatus().LoadedModels.Single().ModelPath);
            Assert.IsTrue(runtime.SupportsImageInput(modelPath));

            var request = new OpenAiBackendChatRequest(
                "Strata",
                "client-model",
                modelPath,
                [new OpenAiChatMessage("user", "Say hello")],
                [new ChatMessage("user", "Say hello")],
                null,
                new ChatGenerationOptions(MaxTokens: 8),
                BackendVariantId: "strata.intel");
            var result = await runtime.GenerateAsync(request);

            Assert.AreEqual("container response", result.Text);
            Assert.AreEqual("/v1/chat/completions", handler.ChatRequestUri?.AbsolutePath);
            StringAssert.Contains(handler.RequestBody, "\"model\":\"qwen/model\"");
            Assert.AreEqual("Bearer", handler.AuthorizationScheme);
            Assert.IsFalse(string.IsNullOrWhiteSpace(handler.AuthorizationParameter));
            await runtime.StopAsync();
            Assert.IsTrue(host.Stopped);
            Assert.IsFalse(runtime.GetStatus().IsModelLoaded);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadAsync_WhenVisionIsRequestedButModelDoesNotAdvertiseIt_StopsContainer()
    {
        var root = Path.Combine(Path.GetTempPath(), $"esi-strata-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var modelPath = Path.Combine(root, "qwen.gguf");
        await File.WriteAllBytesAsync(modelPath, [1]);
        var host = new FakeDockerContainerHost();
        using var client = new HttpClient(new FakeOpenAiHandler("qwen/model", supportsImageInput: false));
        using var runtime = new StrataDockerRuntime(host, client);
        using var configuration = JsonSerializer.SerializeToDocument(new StrataLoadRequest(
            modelPath,
            Backend: "nvidia",
            Vision: "on"));

        try
        {
            var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                runtime.LoadAsync(new BackendLoadRequest(modelPath, "strata.intel", configuration.RootElement)));

            StringAssert.Contains(exception.Message, "did not advertise image input");
            Assert.IsTrue(host.Stopped);
            Assert.IsFalse(runtime.GetStatus().IsModelLoaded);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void ReadConfiguration_WhenUnsupportedComputeBackendIsSpecified_RejectsRequest()
    {
        using var configuration = JsonSerializer.SerializeToDocument(new StrataLoadRequest(
            "/models/model.strata",
            Backend: "rocm"));
        var request = new BackendLoadRequest("/models/model.strata", "strata.intel", configuration.RootElement);

        Assert.ThrowsExactly<ArgumentException>(() => StrataDockerRuntime.ReadConfiguration(request));
    }

    [TestMethod]
    public void ValidateContextSize_WhenBelowMinimum_RejectsRequest()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => StrataDockerRuntime.ValidateContextSize(131071));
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

    private sealed class FakeOpenAiHandler(string modelId, bool supportsImageInput) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public Uri? ChatRequestUri { get; private set; }
        public string? AuthorizationScheme { get; private set; }
        public string? AuthorizationParameter { get; private set; }
        public string RequestBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            AuthorizationScheme = request.Headers.Authorization?.Scheme;
            AuthorizationParameter = request.Headers.Authorization?.Parameter;
            if (request.RequestUri?.AbsolutePath == "/v1/models")
            {
                var model = supportsImageInput
                    ? new { id = modelId, architecture = new { input_modalities = new[] { "text", "image" } } }
                    : new { id = modelId, architecture = new { input_modalities = new[] { "text" } } };
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { model } }))
                };
            }

            if (request.RequestUri?.AbsolutePath == "/v1/chat/completions")
            {
                ChatRequestUri = request.RequestUri;
                RequestBody = request.Content is null
                    ? string.Empty
                    : await request.Content.ReadAsStringAsync(cancellationToken);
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
