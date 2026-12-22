using System.Collections.Concurrent;
using System.Text.Json;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Core.ModelLoading;
using Esi.AI.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Core.Tests;

[TestClass]
public sealed class ModelRuntimeTests
{
    [TestMethod]
    public async Task LoadBackendAsync_WhenRuntimeLoads_PublishesLifecycleAndLoadedModel()
    {
        var backend = new RecordingBackendRuntime("llama.vulkan");
        var publisher = new RecordingStatusPublisher();
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([backend]), publisher);
        using var configuration = JsonDocument.Parse("{}");

        await runtime.LoadBackendAsync(new BackendLoadRequest("/models/model.gguf", backend.Descriptor.Id, configuration.RootElement));

        var status = runtime.LoadedModel_Read();
        Assert.IsTrue(status.IsModelLoaded);
        Assert.AreEqual(backend.Descriptor.Id, status.LoadedModels.Single().BackendVariantId);
        CollectionAssert.AreEqual(new[] { "create", "update" }, publisher.Events.ToArray());
    }

    [TestMethod]
    public async Task LoadBackendAsync_WhenRuntimeFails_PublishesDeleteAndPropagatesFailure()
    {
        var backend = new RecordingBackendRuntime("llama.vulkan")
        {
            LoadException = new InvalidOperationException("container failed")
        };
        var publisher = new RecordingStatusPublisher();
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([backend]), publisher);
        using var configuration = JsonDocument.Parse("{}");

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            runtime.LoadBackendAsync(new BackendLoadRequest("/models/model.gguf", backend.Descriptor.Id, configuration.RootElement)));

        Assert.AreEqual("container failed", exception.Message);
        Assert.IsFalse(runtime.LoadedModel_Read().LoadedModels.Any());
        CollectionAssert.AreEqual(new[] { "create", "update", "delete" }, publisher.Events.ToArray());
    }

    [TestMethod]
    public async Task GenerateBackendAsync_WhenVariantIsSelected_UsesThatRuntime()
    {
        var vulkan = new RecordingBackendRuntime("llama.vulkan");
        var cuda = new RecordingBackendRuntime("llama.cuda12");
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([vulkan, cuda]));
        using var configuration = JsonDocument.Parse("{}");
        await runtime.LoadBackendAsync(new BackendLoadRequest("/models/shared.gguf", vulkan.Descriptor.Id, configuration.RootElement));
        await runtime.LoadBackendAsync(new BackendLoadRequest("/models/shared.gguf", cuda.Descriptor.Id, configuration.RootElement));
        var request = new OpenAiBackendChatRequest(
            "CUDA",
            "shared",
            "/models/shared.gguf",
            [new OpenAiChatMessage("user", "hello")],
            [new ChatMessage("user", "hello")],
            null,
            new ChatGenerationOptions(),
            BackendVariantId: cuda.Descriptor.Id);

        var result = await runtime.GenerateBackendAsync(request);

        Assert.AreEqual("response from llama.cuda12", result.Text);
        Assert.IsNull(vulkan.LastRequest);
        Assert.AreSame(request, cuda.LastRequest);
    }

    [TestMethod]
    public async Task GetOpenVinoStatus_WhenContainerModelIsLoaded_ReportsRuntimeStatus()
    {
        var backend = new RecordingBackendRuntime(
            "openvino",
            new BackendVariantDescriptor("openvino", ConfigurationBackend.OpenVino, "OpenVINO", "OpenVINO container", "OpenVINO"));
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([backend]));
        using var configuration = JsonDocument.Parse("{}");
        await runtime.LoadBackendAsync(new BackendLoadRequest("/models/openvino", backend.Descriptor.Id, configuration.RootElement));

        var status = runtime.GetOpenVinoStatus();

        Assert.AreEqual("/models/openvino", status.ModelPath);
        Assert.AreEqual("OpenVINO", status.Device);
        Assert.IsTrue(status.IsModelLoaded);
    }

    [TestMethod]
    public async Task StopAsync_WhenRuntimeStopFails_AggregatesFailureAfterPublishingDelete()
    {
        var backend = new RecordingBackendRuntime("llama.vulkan") { StopException = new InvalidOperationException("stop failed") };
        var publisher = new RecordingStatusPublisher();
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([backend]), publisher);

        var exception = await Assert.ThrowsExactlyAsync<AggregateException>(() => runtime.StopAsync());

        Assert.AreEqual(1, exception.InnerExceptions.Count);
        CollectionAssert.AreEqual(new[] { "delete" }, publisher.Events.ToArray());
    }

    private sealed class RecordingBackendRuntime(
        string variantId,
        BackendVariantDescriptor? descriptor = null) : IBackendRuntime
    {
        private readonly object sync = new();
        private string? modelPath;

        public BackendVariantDescriptor Descriptor { get; } = descriptor ?? new(
            variantId,
            ConfigurationBackend.Llama,
            variantId,
            variantId,
            "Vulkan");

        public Exception? LoadException { get; init; }

        public Exception? StopException { get; init; }

        public OpenAiBackendChatRequest? LastRequest { get; private set; }

        public ModelLoadStatus GetStatus()
        {
            lock (sync)
            {
                var loaded = modelPath is not null;
                var models = loaded
                    ? new[]
                    {
                        new LoadedModelStatus(
                            modelPath!,
                            Descriptor.Family,
                            Descriptor.RuntimeName,
                            0,
                            2048,
                            1024,
                            [],
                            null,
                            "ready",
                            BackendVariantId: Descriptor.Id)
                    }
                    : [];
                return new ModelLoadStatus(
                    modelPath,
                    Descriptor.Route,
                    0,
                    2048,
                    loaded ? 1024UL : 0,
                    0,
                    [],
                    null,
                    "ready",
                    new Dictionary<string, float>(),
                    loaded,
                    models,
                    Descriptor.Id);
            }
        }

        public bool SupportsImageInput(string? requestedModelPath) => false;

        public Task LoadAsync(BackendLoadRequest request, CancellationToken cancellationToken = default)
        {
            if (LoadException is not null)
                throw LoadException;
            lock (sync)
                modelPath = request.ModelPath;
            return Task.CompletedTask;
        }

        public Task UnloadAsync(string requestedModelPath, CancellationToken cancellationToken = default)
        {
            lock (sync)
                modelPath = null;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            if (StopException is not null)
                throw StopException;
            lock (sync)
                modelPath = null;
            return Task.CompletedTask;
        }

        public Task<GenerationResult> GenerateAsync(
            OpenAiBackendChatRequest request,
            Func<string, Task>? onToken = null,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(new GenerationResult($"response from {Descriptor.Id}", 1, TimeSpan.Zero, 1));
        }

        public void Dispose()
        {
        }
    }

    private sealed class RecordingStatusPublisher : IModelRuntimeStatusPublisher
    {
        private readonly ConcurrentQueue<string> events = new();

        public IReadOnlyCollection<string> Events => events.ToArray();

        public Task LoadedModel_CreateAsync(ModelLoadStatus status, CancellationToken cancellationToken = default)
        {
            events.Enqueue("create");
            return Task.CompletedTask;
        }

        public Task LoadedModel_UpdateAsync(ModelLoadStatus status, CancellationToken cancellationToken = default)
        {
            events.Enqueue("update");
            return Task.CompletedTask;
        }

        public Task LoadedModel_DeleteAsync(ModelLoadStatus status, CancellationToken cancellationToken = default)
        {
            events.Enqueue("delete");
            return Task.CompletedTask;
        }
    }
}
