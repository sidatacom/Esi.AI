using System.Text.Json;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Core.Chat;
using Esi.AI.Core.ModelLoading;
using Esi.AI.Models;
using Esi.AI.Studio.Client.State;
using Esi.AI.Studio.Data;
using Esi.AI.Studio.Hubs;
using Esi.AI.Studio.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class BackendCatalogIntegrationTests
{
    [TestMethod]
    [DataRow(ConfigurationBackend.Llama, "llama.vulkan", BackendTab.LlamaVulkan)]
    [DataRow(ConfigurationBackend.Llama, "llama.cuda12", BackendTab.LlamaCuda12)]
    [DataRow(ConfigurationBackend.Llama, "llama.sycl", BackendTab.LlamaSycl)]
    [DataRow(ConfigurationBackend.OpenVino, "openvino", BackendTab.OpenVino)]
    public void ResolveBackendTab_BackendVariantId_ReturnsMatchingTab(
        ConfigurationBackend backend, string backendVariantId, BackendTab expected)
    {
        Assert.AreEqual(expected, BackendPageState.ResolveBackendTab(backend, backendVariantId));
    }

    [TestMethod]
    [DataRow(ConfigurationBackend.Sglang, "sglang.cuda12")]
    [DataRow(ConfigurationBackend.DotLlm, "dotllm.cpu")]
    public void ResolveBackendTab_WhenLegacyBackendIsUnsupported_ThrowsArgumentException(
        ConfigurationBackend backend, string backendVariantId)
    {
        Assert.ThrowsExactly<ArgumentException>(() => BackendPageState.ResolveBackendTab(backend, backendVariantId));
    }

    [TestMethod]
    [DataRow(ConfigurationBackend.Sglang)]
    [DataRow(ConfigurationBackend.DotLlm)]
    public async Task ModelSettings_UpdateAsync_WhenBackendWasRemoved_ThrowsNotSupportedException(ConfigurationBackend backend)
    {
        await using var context = await TestContext.CreateAsync();

        var exception = await Assert.ThrowsExceptionAsync<NotSupportedException>(
            () => context.DataService.ModelSettings_UpdateAsync(new ModelSettings(context.ModelPath, backend, "{}")));

        Assert.Contains("no longer supported", exception.Message);
    }

    [TestMethod]
    [DataRow(ConfigurationBackend.Sglang)]
    [DataRow(ConfigurationBackend.DotLlm)]
    public async Task BackendModel_ReadAsync_WhenBackendWasRemoved_ThrowsNotSupportedException(ConfigurationBackend backend)
    {
        await using var context = await TestContext.CreateAsync();

        var exception = await Assert.ThrowsExceptionAsync<NotSupportedException>(
            () => context.DataService.BackendModel_ReadAsync(backend));

        Assert.Contains("no longer supported", exception.Message);
    }

    [TestMethod]
    [DataRow(ConfigurationBackend.Sglang)]
    [DataRow(ConfigurationBackend.DotLlm)]
    public async Task ModelConfiguration_CreateAsync_WhenBackendWasRemoved_ThrowsNotSupportedException(ConfigurationBackend backend)
    {
        await using var context = await TestContext.CreateAsync();
        var now = DateTime.UtcNow;
        var configuration = new ModelConfiguration(
            Guid.Empty, "Removed backend", null, context.ModelPath, false, 1, "{}", now, now, backend);

        var exception = await Assert.ThrowsExceptionAsync<NotSupportedException>(
            () => context.DataService.ModelConfiguration_CreateAsync(configuration));

        Assert.Contains("no longer supported", exception.Message);
    }

    [TestMethod]
    [DataRow(ConfigurationBackend.Sglang)]
    [DataRow(ConfigurationBackend.DotLlm)]
    public async Task LoadConfiguredModelAsync_WhenLegacyConfigurationIsSelected_ThrowsNotSupportedException(ConfigurationBackend backend)
    {
        await using var context = await TestContext.CreateAsync();
        var now = DateTime.UtcNow;
        var configurationId = Guid.NewGuid();
        await context.AddPersistedConfigurationAsync(new ModelConfigurationEntity
        {
            Id = configurationId,
            Name = "Legacy backend",
            ModelPath = context.ModelPath,
            Backend = backend,
            ConfigurationJson = "{}",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        var model = (await context.DataService.Model_UpdateAsync())
            .Single(item => string.Equals(item.Path, context.ModelPath, StringComparison.OrdinalIgnoreCase));

        var exception = await Assert.ThrowsExceptionAsync<NotSupportedException>(
            () => context.DataService.LoadConfiguredModelAsync(new ApplicationModelLoadRequest(model.Id, configurationId)));

        Assert.Contains("no longer supported", exception.Message);
    }

    [TestMethod]
    public async Task ConfiguredModelLoad_ConcurrentScopes_LoadsSameStrataConfigurationOnce()
    {
        var backendRuntime = new CountingVllmXpuRuntime();
        var modelRuntime = new ModelRuntime(new BackendRuntimeResolver([backendRuntime]));
        await using var context = await TestContext.CreateAsync(modelRuntime: modelRuntime);
        var configurationId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await context.AddPersistedConfigurationAsync(new ModelConfigurationEntity
        {
            Id = configurationId,
            Name = "Strata NVIDIA",
            ModelPath = context.ModelPath,
            Backend = ConfigurationBackend.Strata,
            BackendVariantId = backendRuntime.Descriptor.Id,
            ConfigurationJson = "{\"strata.nvidia\":{\"Backend\":\"nvidia\",\"ContextSize\":131072}}",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        var model = (await context.DataService.Model_UpdateAsync())
            .Single(item => string.Equals(item.Path, context.ModelPath, StringComparison.OrdinalIgnoreCase));
        var additionalDataService = context.CreateAdditionalDataService();

        var loadResults = await Task.WhenAll(
            context.DataService.LoadConfiguredModelAsync(new ApplicationModelLoadRequest(model.Id, configurationId)),
            additionalDataService.LoadModelConfigurationAsync(configurationId));

        Assert.AreEqual(1, backendRuntime.LoadCount);
        Assert.IsTrue(loadResults.All(status => status.LoadedModels.Any(loadedModel =>
            string.Equals(loadedModel.ModelPath, context.ModelPath, StringComparison.OrdinalIgnoreCase) &&
            loadedModel.BackendVariantId == backendRuntime.Descriptor.Id)));
        await additionalDataService.LoadConfiguredModelAsync(new ApplicationModelLoadRequest(model.Id, configurationId));
        Assert.AreEqual(1, backendRuntime.LoadCount);
    }

    [TestMethod]
    [DataRow(ConfigurationBackend.Sglang)]
    [DataRow(ConfigurationBackend.DotLlm)]
    public async Task BackendPreparation_WhenBackendWasRemoved_ThrowsNotSupportedException(ConfigurationBackend backend)
    {
        await using var context = await TestContext.CreateAsync();

        var exception = await Assert.ThrowsExceptionAsync<NotSupportedException>(
            () => context.DataService.PrepareBackendAsync(backend));

        Assert.Contains("no longer supported", exception.Message);
    }

    [TestMethod]
    public async Task ModelSettings_UpdateAsync_WhenBackendVariantsShareFamily_PersistsEachVariant()
    {
        await using var context = await TestContext.CreateAsync();
        await context.DataService.ModelSettings_UpdateAsync(new ModelSettings(
            "strata-intel-model",
            ConfigurationBackend.Strata,
            "{\"strata.intel\":{\"Backend\":\"intel\",\"ContextSize\":131072}}",
            BackendVariantId: "strata.intel"));
        await context.DataService.ModelSettings_UpdateAsync(new ModelSettings(
            "strata-nvidia-model",
            ConfigurationBackend.Strata,
            "{\"strata.nvidia\":{\"Backend\":\"nvidia\",\"ContextSize\":131072}}",
            BackendVariantId: "strata.nvidia"));

        var settings = (await context.DataService.ModelSettings_ReadAsync())
            .Where(item => item.Backend == ConfigurationBackend.Strata)
            .ToDictionary(item => item.BackendVariantId, StringComparer.OrdinalIgnoreCase);

        Assert.AreEqual(2, settings.Count);
        Assert.AreEqual("strata-intel-model", settings["strata.intel"].ModelPath);
        Assert.AreEqual("strata-nvidia-model", settings["strata.nvidia"].ModelPath);
    }

    [TestMethod]
    public async Task BackendVariant_WhenStrataDeviceRouteIsMissing_PreservesExplicitVariant()
    {
        await using var context = await TestContext.CreateAsync();
        const string configurationJson = "{\"strata.nvidia\":{\"Backend\":\"nvidia\",\"Gpu\":\"\",\"ContextSize\":131072}}";

        await context.DataService.ModelSettings_UpdateAsync(new ModelSettings(
            context.ModelPath,
            ConfigurationBackend.Strata,
            configurationJson,
            BackendVariantId: "strata.nvidia"));

        var settings = (await context.DataService.ModelSettings_ReadAsync())
            .Single(item => item.Backend == ConfigurationBackend.Strata);
        Assert.AreEqual("strata.nvidia", settings.BackendVariantId);

        var now = DateTime.UtcNow;
        var configuration = await context.DataService.ModelConfiguration_CreateAsync(new ModelConfiguration(
            Guid.Empty,
            "Strata NVIDIA without explicit device route",
            null,
            context.ModelPath,
            false,
            1,
            configurationJson,
            now,
            now,
            ConfigurationBackend.Strata,
            BackendVariantId: "strata.nvidia"));

        Assert.AreEqual("strata.nvidia", configuration.BackendVariantId);
        var loadedConfiguration = await context.DataService.ModelConfiguration_ReadAsync(configuration.Id);
        Assert.IsNotNull(loadedConfiguration);
        Assert.AreEqual("strata.nvidia", loadedConfiguration.BackendVariantId);
        Assert.AreEqual(configurationJson, loadedConfiguration.ConfigurationJson);
    }

    [TestMethod]
    public async Task ModelSettings_UpdateAsync_WhenConfigurationJsonIsFlat_RejectsIt()
    {
        await using var context = await TestContext.CreateAsync();
        var settings = new ModelSettings(
            context.ModelPath,
            ConfigurationBackend.Strata,
            "{\"Device\":\"xpu:0\",\"Devices\":[\"xpu:0\"]}",
            BackendVariantId: "strata.nvidia");

        await Assert.ThrowsExceptionAsync<JsonException>(
            () => context.DataService.ModelSettings_UpdateAsync(settings));
    }

    [TestMethod]
    public async Task ModelSettings_UpdateAsync_WhenVariantIsNotRegistered_RejectsIt()
    {
        await using var context = await TestContext.CreateAsync();
        var settings = new ModelSettings(
            context.ModelPath,
            ConfigurationBackend.Llama,
            "{\"llama.cpu\":{}}",
            BackendVariantId: "llama.cpu");

        await Assert.ThrowsExceptionAsync<JsonException>(
            () => context.DataService.ModelSettings_UpdateAsync(settings));
    }

    [TestMethod]
    public async Task ProfileRead_WhenPersistedVariantDisagreesWithJsonWrapper_RejectsIt()
    {
        await using var context = await TestContext.CreateAsync();
        var now = DateTime.UtcNow;
        await using (var db = await context.CreateDbContextAsync())
        {
            db.ModelSettings.Add(new ModelSettingsEntity
            {
                ModelPath = context.ModelPath,
                Backend = ConfigurationBackend.Vllm,
                BackendVariantId = "vllm.cuda12",
                ConfigurationJson = "{\"vllm.xpu\":{}}"
            });
            await db.SaveChangesAsync();
        }

        await context.AddPersistedConfigurationAsync(new ModelConfigurationEntity
        {
            Id = Guid.NewGuid(),
            Name = "Mismatched persisted profile",
            ModelPath = context.ModelPath,
            Backend = ConfigurationBackend.Vllm,
            BackendVariantId = "vllm.cuda12",
            ConfigurationJson = "{\"vllm.xpu\":{}}",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });

        await Assert.ThrowsExceptionAsync<ArgumentException>(() => context.DataService.ModelSettings_ReadAsync());
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => context.DataService.ModelConfiguration_ReadAsync());
    }

    [TestMethod]
    public void PythonState_Load_WhenXpuProfileHasNoDeviceRoute_UsesXpuDefaultRoute()
    {
        var state = new PythonState();
        var request = new VllmLoadRequest("model", ConfigurationBackend.Vllm);

        state.Load(request, "vllm.xpu");

        Assert.AreEqual("xpu:0", state.Device);
        CollectionAssert.AreEqual(new[] { "xpu:0" }, state.SelectedDevices.ToArray());
        Assert.IsFalse(state.EnableXpuGraph);
    }

    [TestMethod]
    public void PythonState_WhenCreated_LeavesQuantizationToModelConfig()
    {
        var state = new PythonState();

        var request = state.ToRequest(ConfigurationBackend.Vllm, "vllm.xpu");

        Assert.AreEqual(string.Empty, request.Quantization);
    }

    [TestMethod]
    public void PythonState_Load_WhenTokenLimitsConfigured_RestoresAndPreservesThem()
    {
        var state = new PythonState();
        var request = new VllmLoadRequest(
            "model",
            ConfigurationBackend.Vllm,
            MaxModelLength: 262_144,
            MaxInputTokens: 131_072,
            MaxOutputTokens: 65_536);

        state.Load(request, "vllm.xpu");

        Assert.AreEqual(131_072, state.MaxInputTokens);
        Assert.AreEqual(65_536, state.MaxOutputTokens);
        Assert.AreEqual((uint?)131_072, state.ToRequest(ConfigurationBackend.Vllm, "vllm.xpu").MaxInputTokens);
        Assert.AreEqual((uint?)65_536, state.ToRequest(ConfigurationBackend.Vllm, "vllm.xpu").MaxOutputTokens);
    }

    [TestMethod]
    public void PythonState_Load_WhenXpuProfileHasExplicitCudaRoute_UsesXpuDefault()
    {
        var state = new PythonState();
        var request = new VllmLoadRequest(
            "model",
            ConfigurationBackend.Vllm,
            Device: "cuda:0",
            Devices: ["cuda:0"]);

        state.Load(request, "vllm.xpu");

        Assert.AreEqual("xpu:0", state.Device);
        CollectionAssert.AreEqual(new[] { "xpu:0" }, state.SelectedDevices.ToArray());
    }

    [TestMethod]
    public void AddEsiAiBackendModules_RegistersEveryPackagedVariant()
    {
        using var provider = new ServiceCollection()
            .AddEsiAiBackendModules()
            .BuildServiceProvider();
        var runtimeIds = provider.GetRequiredService<IBackendRuntimeResolver>()
            .Runtimes.Select(runtime => runtime.Descriptor.Id).ToArray();

        CollectionAssert.AreEquivalent(
            new[] { "llama.cuda12", "llama.sycl", "llama.vulkan", "openvino", "iais", "bline", "strata.intel", "strata.nvidia" },
            runtimeIds);
        var strata = provider.GetRequiredService<IBackendRuntimeResolver>().Resolve("strata.intel");
        Assert.AreEqual(ConfigurationBackend.Strata, strata.Descriptor.Family);
        Assert.AreEqual("Intel SYCL / NVIDIA CUDA", strata.Descriptor.Route);
    }

    [TestMethod]
    public void BackendReferenceModels_DefineOneEntryPerActiveBackend()
    {
        var references = BackendReferenceModels.All;

        Assert.AreEqual(3, references.Count);
        CollectionAssert.AreEquivalent(
            new[] { ConfigurationBackend.Llama, ConfigurationBackend.OpenVino, ConfigurationBackend.Vllm },
            references.Select(reference => reference.Backend).ToArray());
        Assert.IsTrue(references.All(reference => !string.IsNullOrWhiteSpace(reference.ModelId)));
        Assert.IsTrue(references.All(reference => !string.IsNullOrWhiteSpace(reference.EnvironmentVariable)));
        var openVinoReference = references.Single(reference => reference.Backend == ConfigurationBackend.OpenVino);
        Assert.AreEqual("OpenVINO/Qwen2.5-1.5B-Instruct-int4-ov", openVinoReference.ModelId);
        Assert.AreEqual(ReferenceModelFormat.OpenVinoIr, openVinoReference.Format);
        Assert.AreEqual("Qwen2.5 1.5B Instruct INT4", openVinoReference.Name);
        Assert.IsTrue(references.All(reference => reference.Name.Contains("Qwen2.5 1.5B Instruct", StringComparison.Ordinal)));
        Assert.AreEqual(2, references.Select(reference => reference.ModelId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.AreEqual(1, references.Count(reference => reference.Format == ReferenceModelFormat.Gguf));
        Assert.AreEqual(1, references.Count(reference => reference.Format == ReferenceModelFormat.OpenVinoIr));
        Assert.AreEqual(1, references.Count(reference => reference.Format == ReferenceModelFormat.Transformers));
    }

    [TestMethod]
    public async Task SearchHuggingFaceAsync_UsesOpenVinoLibraryFilter()
    {
        var handler = new RecordingHttpMessageHandler();
        var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        await library.SearchHuggingFaceAsync(new HuggingFaceSearchRequest("Qwen2.5", ["openvino"]));

        StringAssert.Contains(handler.RequestUri!.Query, "filter=openvino");
    }

    [TestMethod]
    public async Task SearchHuggingFaceAsync_UsesAppFilter()
    {
        var handler = new RecordingHttpMessageHandler();
        var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        await library.SearchHuggingFaceAsync(new HuggingFaceSearchRequest("Qwen", ["transformers"], Apps: ["vllm"]));

        StringAssert.Contains(handler.RequestUri!.Query, "filter=transformers");
        StringAssert.Contains(handler.RequestUri.Query, "apps=vllm");
    }

    [TestMethod]
    public async Task SearchHuggingFaceAsync_MergesMultipleAppsAsOr()
    {
        var handler = new RecordingHttpMessageHandler();
        var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        await library.SearchHuggingFaceAsync(new HuggingFaceSearchRequest("Qwen", Apps: ["vllm", "sglang"]));

        Assert.AreEqual(2, handler.RequestUris.Count);
        StringAssert.Contains(handler.RequestUris[0].Query, "apps=vllm");
        Assert.IsFalse(handler.RequestUris[0].Query.Contains("apps=sglang", StringComparison.Ordinal));
        StringAssert.Contains(handler.RequestUris[1].Query, "apps=sglang");
        Assert.IsFalse(handler.RequestUris[1].Query.Contains("apps=vllm", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task SearchHuggingFaceAsync_AllFilters_UsesHuggingFaceQueryParameters()
    {
        var handler = new RecordingHttpMessageHandler();
        var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        await library.SearchHuggingFaceAsync(new HuggingFaceSearchRequest(
            "Qwen",
            Libraries: ["gguf", "openvino"],
            Tasks: ["text-generation", "image-to-text"],
            ParameterRanges: ["n<1B"],
            Languages: ["de"],
            Licenses: ["license:mit"],
            Hardware: ["cuda", "vulkan"],
            Filters: ["endpoints_compatible"],
            Apps: ["vllm", "sglang"],
            InferenceProviders: ["groq", "together"],
            BaseOnly: true,
            InferenceAvailable: false,
            Sort: "likes"));

        var queries = string.Join('&', handler.RequestUris.Select(uri => uri.Query));
        StringAssert.Contains(queries, "filter=gguf");
        StringAssert.Contains(queries, "filter=openvino");
        StringAssert.Contains(queries, "pipeline_tag=text-generation");
        StringAssert.Contains(queries, "pipeline_tag=image-to-text");
        StringAssert.Contains(queries, "num_parameters=n%3C1B");
        StringAssert.Contains(queries, "filter=language%3Ade");
        StringAssert.Contains(queries, "filter=license%3Amit");
        StringAssert.Contains(queries, "filter=hardware%3Acuda");
        StringAssert.Contains(queries, "filter=hardware%3Avulkan");
        StringAssert.Contains(queries, "filter=base");
        StringAssert.Contains(queries, "filter=endpoints_compatible");
        StringAssert.Contains(queries, "apps=vllm");
        StringAssert.Contains(queries, "apps=sglang");
        StringAssert.Contains(queries, "inference_provider=groq");
        StringAssert.Contains(queries, "inference_provider=together");
        StringAssert.Contains(queries, "sort=likes");
    }

    [TestMethod]
    public async Task SearchHuggingFaceAsync_TrendingWithoutFilters_OmitsOptionalQueryParameters()
    {
        var handler = new RecordingHttpMessageHandler();
        var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        await library.SearchHuggingFaceAsync(new HuggingFaceSearchRequest("Qwen", Libraries: [], Sort: "trending"));

        var query = handler.RequestUri!.Query;
        Assert.IsFalse(query.Contains("filter=", StringComparison.Ordinal));
        Assert.IsFalse(query.Contains("pipeline_tag=", StringComparison.Ordinal));
        Assert.IsFalse(query.Contains("hardware=", StringComparison.Ordinal));
        Assert.IsFalse(query.Contains("sort=", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task SearchHuggingFaceAsync_VramBudgetAndContextMatch_ReturnsOnlyFittingModels()
    {
        var library = new ModelLibraryService(
            new HttpClient(new MemoryFilterHttpMessageHandler()) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        var results = await library.SearchHuggingFaceAsync(new HuggingFaceSearchRequest("fit", VramBudgetGiB: 12, ContextLength: 131_072));

        CollectionAssert.AreEquivalent(new[] { "owner/fits" }, results.Select(model => model.Id).ToArray());
        await library.DisposeAsync();
    }

    [TestMethod]
    public async Task SearchHuggingFaceAsync_ContextExceedsModelMaximum_ExcludesModel()
    {
        var library = new ModelLibraryService(
            new HttpClient(new MemoryFilterHttpMessageHandler()) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        var results = await library.SearchHuggingFaceAsync(new HuggingFaceSearchRequest("context", VramBudgetGiB: 32, ContextLength: 131_072));

        CollectionAssert.AreEquivalent(new[] { "owner/fits" }, results.Select(model => model.Id).ToArray());
        await library.DisposeAsync();
    }

    [TestMethod]
    public async Task SearchHuggingFaceAsync_MissingMemoryMetadata_ExcludesModelWhenFilterActive()
    {
        var library = new ModelLibraryService(
            new HttpClient(new MemoryFilterHttpMessageHandler()) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        var results = await library.SearchHuggingFaceAsync(new HuggingFaceSearchRequest("missing", VramBudgetGiB: 32, ContextLength: 131_072));

        CollectionAssert.AreEquivalent(new[] { "owner/fits" }, results.Select(model => model.Id).ToArray());
        await library.DisposeAsync();
    }

    [TestMethod]
    public async Task GetHuggingFaceModelMetadataAsync_UnauthorizedExplainsTokenConfiguration()
    {
        var library = new ModelLibraryService(
            new HttpClient(new UnauthorizedHttpMessageHandler()) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        var exception = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            library.GetHuggingFaceModelMetadataAsync("owner/repository"));

        StringAssert.Contains(exception.Message, "HF_TOKEN");
    }

    [TestMethod]
    public async Task GetDownloadOptionsAsync_SeparatesQuantizationsAndGroupsShards()
    {
        var handler = new ModelFilesHttpMessageHandler();
        var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        var options = await library.GetDownloadOptionsAsync("owner/repository");

        Assert.AreEqual(2, options.Count);
        var q4Option = options.Single(option => option.FileName.Contains("Q4_K_M", StringComparison.Ordinal));
        var q8Option = options.Single(option => option.FileName.Contains("Q8_0", StringComparison.Ordinal));
        Assert.AreEqual(2, q4Option.FileCount);
        Assert.AreEqual(1, q8Option.FileCount);
        Assert.AreEqual(3_000_000_000L, q4Option.SizeInBytes);
        Assert.AreEqual(1_500_000_000L, q8Option.SizeInBytes);
        StringAssert.Contains(q4Option.Label, "2 Dateien");
        StringAssert.Contains(q4Option.Label, "2.79 GiB");
    }

    [TestMethod]
    public async Task GetDownloadOptionsAsync_ReturnsWholeRepositoryForNonGgufLibrary()
    {
        var handler = new ModelFilesHttpMessageHandler();
        var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            null!,
            Options.Create(new ModelLibraryOptions()));

        var options = await library.GetDownloadOptionsAsync("owner/repository", "transformers");

        Assert.AreEqual(1, options.Count);
        Assert.AreEqual(3, options[0].FileCount);
        StringAssert.StartsWith(options[0].Label, "Repository");
    }

    [TestMethod]
    public async Task StartDownloadAsync_MultipleRequestsRunInParallel()
    {
        var directory = Directory.CreateTempSubdirectory("esi-ai-download-queue-").FullName;
        var handler = new QueuedDownloadHttpMessageHandler();
        var databasePath = Path.Combine(directory, "test.db");
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        var dbContextFactory = new TestDbContextFactory(dbOptions);
        await using (var db = await dbContextFactory.CreateDbContextAsync())
            await db.Database.EnsureCreatedAsync();
        await using var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            new NoOpHubContext(),
            dbContextFactory,
            Options.Create(new ModelLibraryOptions { Directories = [directory], MaxParallelDownloads = 2, MaxParallelFileDownloads = 4 }));

        try
        {
            var downloadIds = await Task.WhenAll(
                library.StartDownloadAsync("owner/first", "first-00001-of-00002.gguf"),
                library.StartDownloadAsync("owner/second", "second-00001-of-00002.gguf"));

            foreach (var downloadId in downloadIds)
                await WaitForDownloadCompletionAsync(library, downloadId);

            Assert.AreEqual(2, downloadIds.Select(downloadId => library.GetDownload(downloadId)?.Files?.Count).Min());
            Assert.AreEqual(4, handler.MaxConcurrentDownloads);
        }
        finally
        {
            dbContextFactory.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task RestoreDownloadsAsync_PausesIncompleteDownloadForManualResume()
    {
        var directory = Directory.CreateTempSubdirectory("esi-ai-download-restore-").FullName;
        var databasePath = Path.Combine(directory, "test.db");
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        var dbContextFactory = new TestDbContextFactory(dbOptions);
        await using (var db = await dbContextFactory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
            db.ModelDownloads.Add(new ModelDownloadEntity
            {
                Id = Guid.NewGuid(),
                ModelId = "owner/repository",
                Library = "transformers",
                DestinationPath = directory,
                Revision = "revision",
                FileNamesJson = System.Text.Json.JsonSerializer.Serialize(new[] { "model.safetensors" }),
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var handler = new TrackingDownloadHttpMessageHandler();
        await using var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            new NoOpHubContext(),
            dbContextFactory,
            Options.Create(new ModelLibraryOptions { Directories = [directory] }));

        try
        {
            await library.RestoreDownloadsAsync();

            var status = library.GetDownloads().Single();
            Assert.IsTrue(status.Paused);
            Assert.IsFalse(status.Queued);
            Assert.AreEqual(0, handler.RequestCount);

            await using var db = await dbContextFactory.CreateDbContextAsync();
            Assert.IsTrue((await db.ModelDownloads.SingleAsync()).Paused);
        }
        finally
        {
            dbContextFactory.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task CancelDownloadAsync_RestoredDownload_RemovesFilesAndPersistedDownload()
    {
        var directory = Directory.CreateTempSubdirectory("esi-ai-download-restored-cancel-").FullName;
        var databasePath = Path.Combine(directory, "test.db");
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        var dbContextFactory = new TestDbContextFactory(dbOptions);
        var downloadId = Guid.NewGuid();
        var filePath = Path.Combine(directory, "model.safetensors");
        await File.WriteAllTextAsync(filePath, "partial");
        await using (var db = await dbContextFactory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
            db.ModelDownloads.Add(new ModelDownloadEntity
            {
                Id = downloadId,
                ModelId = "owner/repository",
                Library = "transformers",
                DestinationPath = directory,
                Revision = "revision",
                FileNamesJson = System.Text.Json.JsonSerializer.Serialize(new[] { "model.safetensors" }),
                FileStatusesJson = System.Text.Json.JsonSerializer.Serialize(new[] { new DownloadFileStatus("model.safetensors", 7, 100, false) }),
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var handler = new TrackingDownloadHttpMessageHandler();
        await using var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            new NoOpHubContext(),
            dbContextFactory,
            Options.Create(new ModelLibraryOptions { Directories = [directory] }));

        try
        {
            await library.RestoreDownloadsAsync();
            await library.CancelDownloadAsync(downloadId);

            Assert.IsNull(library.GetDownload(downloadId));
            Assert.IsFalse(File.Exists(filePath));
            await using var db = await dbContextFactory.CreateDbContextAsync();
            Assert.IsNull(await db.ModelDownloads.FindAsync(downloadId));
        }
        finally
        {
            dbContextFactory.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task StartDownloadAsync_MultipleFilesRespectFileConcurrencyLimit()
    {
        var directory = Directory.CreateTempSubdirectory("esi-ai-download-file-limit-").FullName;
        var handler = new QueuedDownloadHttpMessageHandler();
        var databasePath = Path.Combine(directory, "test.db");
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        var dbContextFactory = new TestDbContextFactory(dbOptions);
        await using (var db = await dbContextFactory.CreateDbContextAsync())
            await db.Database.EnsureCreatedAsync();
        await using var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            new NoOpHubContext(),
            dbContextFactory,
            Options.Create(new ModelLibraryOptions { Directories = [directory], MaxParallelFileDownloads = 2 }));

        try
        {
            var downloadId = await library.StartDownloadAsync("owner/first", "first-00001-of-00002.gguf");

            await WaitForDownloadCompletionAsync(library, downloadId);

            Assert.AreEqual(2, handler.MaxConcurrentDownloads);
        }
        finally
        {
            dbContextFactory.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task CancelDownloadAsync_RemovesPartialFilesAndPersistedDownload()
    {
        var directory = Directory.CreateTempSubdirectory("esi-ai-download-cancel-").FullName;
        var databasePath = Path.Combine(directory, "test.db");
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        var dbContextFactory = new TestDbContextFactory(dbOptions);
        await using (var db = await dbContextFactory.CreateDbContextAsync())
            await db.Database.EnsureCreatedAsync();
        var handler = new CancellableDownloadHttpMessageHandler();
        await using var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            new NoOpHubContext(),
            dbContextFactory,
            Options.Create(new ModelLibraryOptions { Directories = [directory] }));

        try
        {
            var downloadId = await library.StartDownloadAsync("owner/repository", "model.gguf");
            await handler.DownloadStarted;

            await library.CancelDownloadAsync(downloadId);

            Assert.IsNull(library.GetDownload(downloadId));
            await using var db = await dbContextFactory.CreateDbContextAsync();
            Assert.IsNull(await db.ModelDownloads.FindAsync(downloadId));
            Assert.IsFalse(File.Exists(Path.Combine(directory, "model.gguf")));
        }
        finally
        {
            dbContextFactory.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task CancelDownloadAsync_RemovesQueuedDownloadWithoutWaitingForSlot()
    {
        var directory = Directory.CreateTempSubdirectory("esi-ai-download-queued-cancel-").FullName;
        var databasePath = Path.Combine(directory, "test.db");
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        var dbContextFactory = new TestDbContextFactory(dbOptions);
        await using (var db = await dbContextFactory.CreateDbContextAsync())
            await db.Database.EnsureCreatedAsync();
        var handler = new CancellableDownloadHttpMessageHandler();
        await using var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            new NoOpHubContext(),
            dbContextFactory,
            Options.Create(new ModelLibraryOptions { Directories = [directory], MaxParallelDownloads = 1 }));

        try
        {
            var activeDownloadId = await library.StartDownloadAsync("owner/active", null, "transformers");
            await handler.DownloadStarted;
            var queuedDownloadId = await library.StartDownloadAsync("owner/queued", null, "transformers");

            await library.CancelDownloadAsync(queuedDownloadId);

            Assert.IsNull(library.GetDownload(queuedDownloadId));
            await library.CancelDownloadAsync(activeDownloadId);
        }
        finally
        {
            dbContextFactory.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task RestoreDownloadsAsync_DoesNotResumeFailedDownload()
    {
        var directory = Directory.CreateTempSubdirectory("esi-ai-download-failed-restore-").FullName;
        var databasePath = Path.Combine(directory, "test.db");
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        var dbContextFactory = new TestDbContextFactory(dbOptions);
        await using (var db = await dbContextFactory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
            db.ModelDownloads.Add(new ModelDownloadEntity
            {
                Id = Guid.NewGuid(),
                ModelId = "owner/repository",
                Library = "transformers",
                DestinationPath = directory,
                Revision = "revision",
                FileNamesJson = System.Text.Json.JsonSerializer.Serialize(new[] { "model.safetensors" }),
                Error = "Hugging Face access was denied.",
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var handler = new TrackingDownloadHttpMessageHandler();
        await using var library = new ModelLibraryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://huggingface.co/") },
            new NoOpHubContext(),
            dbContextFactory,
            Options.Create(new ModelLibraryOptions { Directories = [directory] }));

        try
        {
            await library.RestoreDownloadsAsync();
            await Task.Delay(100);

            var status = library.GetDownloads().Single();
            Assert.AreEqual("Hugging Face access was denied.", status.Error);
            Assert.IsFalse(status.Queued);
            Assert.AreEqual(0, handler.RequestCount);
        }
        finally
        {
            dbContextFactory.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task BackendModel_ReadAsync_FiltersLocalModelsByBackend()
    {
        await using var context = await TestContext.CreateAsync();
        var llamaModels = await context.DataService.BackendModel_ReadAsync(ConfigurationBackend.Llama);
        var openVinoModels = await context.DataService.BackendModel_ReadAsync(ConfigurationBackend.OpenVino);
        var vllmModels = await context.DataService.BackendModel_ReadAsync(ConfigurationBackend.Vllm);
        var strataModels = await context.DataService.BackendModel_ReadAsync(ConfigurationBackend.Strata);

        Assert.AreEqual(1, llamaModels.Count);
        Assert.AreEqual(ConfigurationBackend.Llama, llamaModels[0].Backend);
        Assert.AreEqual(0, openVinoModels.Count);
        Assert.AreEqual(1, vllmModels.Count);
        Assert.AreEqual(0, strataModels.Count);
    }

    [TestMethod]
    public void ModelBackendCompatibility_FromHuggingFaceMetadata_ReturnsVllm()
    {
        var backends = ModelBackendCompatibility.FromHuggingFace("transformers", ["vllm"]);

        CollectionAssert.AreEquivalent(
            new[] { ConfigurationBackend.Vllm },
            backends.ToArray());
    }

    [TestMethod]
    public void ModelBackendCompatibility_FromGgufHuggingFaceMetadata_ReturnsLlama()
    {
        var backends = ModelBackendCompatibility.FromHuggingFace("transformers", ["transformers", "gguf"]);

        CollectionAssert.AreEquivalent(
            new[] { ConfigurationBackend.Llama },
            backends.ToArray());
    }

    [TestMethod]
    public void ModelBackendCompatibility_DoesNotInferBackendsFromPipelineTag()
    {
        var backends = ModelBackendCompatibility.FromHuggingFace(null, []);

        Assert.AreEqual(0, backends.Count);
    }

    [TestMethod]
    public void ModelBackendCompatibility_CapabilitiesFromHuggingFaceMetadata_MapsToolingVisionAndThinking()
    {
        var capabilities = ModelBackendCompatibility.CapabilitiesFromHuggingFace(
            "image-text-to-text",
            ["tool-use", "reasoning"]);

        Assert.IsTrue(capabilities.ToolCalling);
        Assert.IsTrue(capabilities.ImageInput);
        Assert.IsTrue(capabilities.Thinking);
    }

    [TestMethod]
    public async Task LocalModel_ReadAsync_UsesHuggingFaceIdAsDisplayName()
    {
        await using var context = await TestContext.CreateAsync();

        await context.DataService.LocalModel_UpdateAsync(new ModelCompatibilityUpdate(
            context.ModelPath,
            [ConfigurationBackend.Vllm],
            "owner/model-id",
            new ModelCapabilities()));

        var model = (await context.DataService.LocalModel_ReadAsync())
            .Single(item => item.Path == context.ModelPath);

        Assert.AreEqual("owner/model-id", model.Name);
        Assert.AreEqual("owner/model-id", model.HuggingFaceModelId);
    }

    [TestMethod]
    public async Task LocalModel_UpdateAsync_ManualAssignmentControlsBackendPicker()
    {
        await using var context = await TestContext.CreateAsync();

        await context.DataService.LocalModel_UpdateAsync(new ModelCompatibilityUpdate(
            context.ModelPath,
            [ConfigurationBackend.Vllm]));

        var refreshed = (await context.DataService.LocalModel_ReadAsync()).Single(model => model.Path == context.ModelPath);
        var vllmModels = await context.DataService.BackendModel_ReadAsync(ConfigurationBackend.Vllm);
        var llamaModels = await context.DataService.BackendModel_ReadAsync(ConfigurationBackend.Llama);

        CollectionAssert.AreEquivalent(new[] { ConfigurationBackend.Vllm }, refreshed.CompatibleBackends!.ToArray());
        Assert.AreEqual(1, vllmModels.Count);
        Assert.AreEqual(0, llamaModels.Count);
    }

    [TestMethod]
    public async Task LocalModel_UpdateAsync_CapabilityUpdatePreservesBackendAssignment()
    {
        await using var context = await TestContext.CreateAsync();

        await context.DataService.LocalModel_UpdateAsync(new ModelCompatibilityUpdate(
            context.ModelPath,
            [ConfigurationBackend.Vllm]));

        var models = await context.DataService.LocalModel_UpdateAsync(new ModelCompatibilityUpdate(
            context.ModelPath,
            Capabilities: new ModelCapabilities(ToolCalling: true)));
        var model = models.Single(item => item.Path == context.ModelPath);

        CollectionAssert.AreEquivalent(
            new[] { ConfigurationBackend.Vllm },
            model.CompatibleBackends!.ToArray());
        Assert.IsTrue(model.Capabilities!.ToolCalling);
    }

    [TestMethod]
    public async Task LocalModel_UpdateAsync_FromHuggingFaceUsesRepositoryMetadata()
    {
        await using var context = await TestContext.CreateAsync(new HuggingFaceMetadataHttpMessageHandler());

        var models = await context.DataService.LocalModel_UpdateAsync(context.ModelPath, "owner/repository");
        var model = models.Single(item => item.Path == context.ModelPath);

        CollectionAssert.AreEquivalent(
            new[] { ConfigurationBackend.Vllm },
            model.CompatibleBackends!.ToArray());
        Assert.AreEqual("owner/repository", model.HuggingFaceModelId);
        Assert.IsTrue(model.Capabilities!.ToolCalling);
        Assert.IsTrue(model.Capabilities.Thinking);
    }

    [TestMethod]
    public async Task LocalModel_ReadAsync_RestoresHuggingFaceMetadataFromCompletedDownload()
    {
        await using var context = await TestContext.CreateAsync(new HuggingFaceMetadataHttpMessageHandler());
        await context.AddCompletedDownloadAsync("owner/repository");

        var model = (await context.DataService.LocalModel_ReadAsync()).Single(item => item.Path == context.ModelPath);

        Assert.AreEqual("owner/repository", model.HuggingFaceModelId);
        CollectionAssert.AreEquivalent(
            new[] { ConfigurationBackend.Vllm },
            model.CompatibleBackends!.ToArray());
        Assert.IsTrue(model.Capabilities!.ToolCalling);
        Assert.IsTrue(model.Capabilities.Thinking);
    }

    [TestMethod]
    public async Task LocalModel_ReadAsync_RestoresHuggingFaceIdFromCompletedTransformersDownload()
    {
        await using var context = await TestContext.CreateAsync(new HuggingFaceMetadataHttpMessageHandler());
        var modelPath = await context.AddCompletedTransformersDownloadAsync("owner/transformer");

        var model = (await context.DataService.LocalModel_ReadAsync()).Single(item => item.Path == modelPath);

        Assert.AreEqual("owner/transformer", model.HuggingFaceModelId);
    }

    [TestMethod]
    public async Task LocalModel_ReadAsync_ConcurrentScopes_ReturnsModelsWithoutDuplicateMetadata()
    {
        await using var context = await TestContext.CreateAsync();
        var services = new[] { context.DataService, context.CreateAdditionalDataService() };

        var results = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(index => services[index % services.Length].LocalModel_ReadAsync()));

        Assert.AreEqual(16, results.Length);
        foreach (var models in results)
        {
            Assert.AreEqual(1, models.Count);
            Assert.AreEqual(context.ModelPath, models[0].Path);
        }
    }

    [TestMethod]
    public async Task Model_UpdateAsync_ConcurrentScopes_DoesNotThrowConcurrencyException()
    {
        await using var context = await TestContext.CreateAsync();
        var services = new[] { context.DataService, context.CreateAdditionalDataService() };

        var results = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(index => services[index % services.Length].Model_UpdateAsync()));

        Assert.AreEqual(16, results.Length);
        foreach (var models in results)
        {
            Assert.IsTrue(models.Count > 0);
            Assert.IsTrue(models.All(model => !string.IsNullOrWhiteSpace(model.Path)));
            Assert.IsTrue(models.Any(model => model.Path == context.ModelPath));
        }
    }

    [TestMethod]
    public async Task SetModelConfigurationAsync_ConcurrentScopes_DoesNotThrowConcurrencyException()
    {
        await using var context = await TestContext.CreateAsync();
        await context.DataService.Model_UpdateAsync();
        var profile = await context.DataService.ModelConfiguration_CreateAsync(new ModelConfiguration(
            Guid.Empty,
            "Concurrent configuration",
            null,
            context.ModelPath,
            false,
            1,
            "{\"llama.vulkan\":{}}",
            default,
            default,
            ConfigurationBackend.Llama,
            BackendVariantId: "llama.vulkan"));
        var services = new[] { context.DataService, context.CreateAdditionalDataService() };

        await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(index => services[index % services.Length].SetModelConfigurationAsync(
                context.ModelPath,
                index % 2 == 0 ? profile.Id : null)));

        var models = await context.DataService.Model_ReadAsync();
        Assert.IsTrue(models.Any(model =>
            string.Equals(model.Path, context.ModelPath, StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task Chat_DeleteAsync_ExistingChat_RemovesChatAndMessages()
    {
        await using var context = await TestContext.CreateAsync();
        var chat = await context.DataService.Chat_CreateAsync(new CreateChatRequest("Test chat"));
        await context.AddChatMessageAsync(chat.Id);

        await context.DataService.Chat_DeleteAsync(chat.Id);

        Assert.IsNull(await context.DataService.Chat_ReadAsync(chat.Id));
        Assert.IsFalse((await context.DataService.Chat_ReadAsync()).Any(summary => summary.Id == chat.Id));
        Assert.AreEqual(0, await context.GetChatMessageCountAsync(chat.Id));
    }

    [TestMethod]
    public async Task LocalModel_DeleteAsync_WithoutFiles_HidesModelAndKeepsFile()
    {
        await using var context = await TestContext.CreateAsync();

        var models = await context.DataService.LocalModel_DeleteAsync(new ModelDeletionRequest(context.ModelPath, false));

        Assert.IsTrue(File.Exists(context.ModelPath));
        Assert.IsFalse(models.Any(model => model.Path == context.ModelPath));
    }

    [TestMethod]
    public async Task LocalModel_DeleteAsync_WithFiles_DeletesModelAndFile()
    {
        await using var context = await TestContext.CreateAsync();

        var models = await context.DataService.LocalModel_DeleteAsync(new ModelDeletionRequest(context.ModelPath, true));

        Assert.IsFalse(File.Exists(context.ModelPath));
        Assert.IsFalse(models.Any(model => model.Path == context.ModelPath));
    }

    [TestMethod]
    public async Task LocalModel_CleanAsync_DeletesUnconfiguredModelsAndPreservesConfiguredModels()
    {
        await using var context = await TestContext.CreateAsync();
        await context.AddModelConfigurationAsync(context.ModelPath);
        var unusedModelPath = await context.CreateModelFileAsync("unused.gguf");

        var preview = await context.DataService.LocalModel_CleanPreviewAsync(new ModelCleanupRequest(context.ModelDirectory));

        Assert.AreEqual(unusedModelPath, preview.Candidates.Single().Path);
        var result = await context.DataService.LocalModel_CleanAsync(new ModelCleanupRequest(context.ModelDirectory));

        Assert.AreEqual(1, result.DeletedCount);
        Assert.IsTrue(File.Exists(context.ModelPath));
        Assert.IsFalse(File.Exists(unusedModelPath));
    }

    [TestMethod]
    public async Task LocalModelScanner_GgufSplitShards_AreOneModel()
    {
        var directory = Directory.CreateTempSubdirectory("esi-gguf-shards-").FullName;
        try
        {
            var baseName = "Qwen4-35B-A3B-abliterated-UD-IQ4_XS";
            var first = Path.Combine(directory, $"{baseName}-00001-of-00002.gguf");
            var second = Path.Combine(directory, $"{baseName}-00002-of-00002.gguf");
            await File.WriteAllBytesAsync(first, [1, 2, 3]);
            await File.WriteAllBytesAsync(second, [4, 5, 6, 7]);

            var scanner = new LocalModelScanner();
            var models = await scanner.ScanAsync([directory]);

            Assert.AreEqual(1, models.Count);
            Assert.AreEqual($"{baseName}.gguf", models[0].Name);
            Assert.AreEqual(first, models[0].Path);
            Assert.AreEqual(7, models[0].SizeInBytes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task LocalModelScanner_PleSidecar_IsNotListedAsStandaloneModel()
    {
        var directory = Directory.CreateTempSubdirectory("esi-strata-ple-").FullName;
        try
        {
            await File.WriteAllBytesAsync(
                Path.Combine(directory, "Qwen4-35B-A3B-PLE-Q4.gguf"),
                [1, 2, 3]);

            var models = await new LocalModelScanner().ScanAsync([directory]);

            Assert.AreEqual(0, models.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task LocalModelScanner_NativeStrataFile_IsScannedWithStrataFormat()
    {
        var directory = Directory.CreateTempSubdirectory("esi-strata-model-").FullName;
        try
        {
            var path = Path.Combine(directory, "Qwen4-35B-A3B-Uncensored-v6-IQ3_S-GSQ-Repair.strata");
            await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);

            var models = await new LocalModelScanner().ScanAsync([directory]);

            var model = models.Single();
            Assert.AreEqual(Path.GetFileName(path), model.Name);
            Assert.AreEqual(path, model.Path);
            Assert.AreEqual(ReferenceModelFormat.Strata, model.Format);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void ModelBackendCompatibility_NativeStrataTags_UsesOnlyStrataBackend()
    {
        var fromFormat = ModelBackendCompatibility.ForFormat(ReferenceModelFormat.Strata);
        var fromHuggingFace = ModelBackendCompatibility.FromHuggingFace(
            "gguf",
            ["gguf", "strata", "qwen4", "abliterated"]);

        CollectionAssert.AreEqual(
            new[] { ConfigurationBackend.Strata },
            fromFormat.ToArray());
        CollectionAssert.AreEqual(
            new[] { ConfigurationBackend.Strata },
            fromHuggingFace.ToArray());
    }

    [TestMethod]
    public async Task ModelMetadataSeeder_SeedsHuggingFaceAndProviderMetadata()
    {
        await using var context = await TestContext.CreateAsync();
        var seeder = new ModelMetadataSeeder(context.DbContextFactory);

        await seeder.SeedAsync();
        await seeder.SeedAsync();

        await using var db = await context.CreateDbContextAsync();
        var metadata = await db.ModelMetadata.ToListAsync();

        Assert.AreEqual(5, metadata.Count);
        Assert.IsTrue(metadata.All(item => !string.IsNullOrWhiteSpace(item.HuggingFaceModelId)));
        Assert.IsTrue(metadata.All(item => item.IsManuallyConfigured));
        Assert.IsTrue(metadata.All(item => item.IsManuallyConfigured));
        var sc117 = metadata.First(item => item.HuggingFaceModelId == "SC117/Qwen4-35B-A3B-abliterated-Strata");
        CollectionAssert.Contains(JsonSerializer.Deserialize<ConfigurationBackend[]>(sc117.CompatibleBackendsJson)!,
            ConfigurationBackend.Strata);
        Assert.IsTrue(sc117.ModelPath.EndsWith(".strata", StringComparison.Ordinal));
        var qwen4 = metadata.FirstOrDefault(item =>
            item.ModelPath.EndsWith(".gguf", StringComparison.Ordinal));
        if (qwen4 is not null)
        {
            var qwen4Backends = JsonSerializer.Deserialize<ConfigurationBackend[]>(qwen4.CompatibleBackendsJson);
            Assert.IsTrue(qwen4Backends is not null);
        }
    }

    [TestMethod]
    public async Task ModelConfigurationSeeder_LegacyStrataSetting_MigratesToStrataBackend()
    {
        await using var context = await TestContext.CreateAsync();
        await using (var db = await context.CreateDbContextAsync())
        {
            db.ModelSettings.Add(new ModelSettingsEntity
            {
                ModelPath = "/home/llm/models/Qwen4-35B-A3B-abliterated-Strata/Qwen4-35B-A3B-Balanced-v3-abliterated.strata",
                Backend = ConfigurationBackend.Strata,
                BackendVariantId = "strata.intel",
                ConfigurationJson = "{\"strata.intel\":{}}",
                UpdatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await new ModelConfigurationSeeder(context.DbContextFactory).SeedAsync();

        await using var migratedDb = await context.CreateDbContextAsync();
        var setting = await migratedDb.ModelSettings
            .SingleAsync(item => item.Backend == ConfigurationBackend.Strata);
        Assert.AreEqual(ConfigurationBackend.Strata, setting.Backend);
        Assert.IsFalse(string.IsNullOrWhiteSpace(setting.ModelPath));
        Assert.AreEqual(Guid.Parse("f8f9c0d8-86b5-4e77-8f08-6d62f6ad7c9b"), setting.ConfigurationId);
    }

    [TestMethod]
    public async Task ModelConfigurationSeeder_LegacyVllmXpuProfile_RemovesLegacyConfigurationAndSetting()
    {
        await using var context = await TestContext.CreateAsync();
        await using (var db = await context.CreateDbContextAsync())
        {
            db.ModelConfigurations.Add(new ModelConfigurationEntity
            {
                Id = Guid.Parse("e7e3a7f2-3dc9-4d7c-bf4e-6b2ee4d267a1"),
                Name = "Legacy vLLM XPU",
                ModelPath = "/models/legacy-xpu",
                Backend = ConfigurationBackend.Vllm,
                BackendVariantId = "vllm.xpu",
                SchemaVersion = 1,
                ConfigurationJson = "{\"vllm.xpu\":{}}",
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            db.ModelSettings.Add(new ModelSettingsEntity
            {
                ModelPath = "/models/legacy-xpu",
                Backend = ConfigurationBackend.Vllm,
                BackendVariantId = "vllm.xpu",
                ConfigurationJson = "{\"vllm.xpu\":{}}",
                UpdatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await new ModelConfigurationSeeder(context.DbContextFactory).SeedAsync();

        await using var migratedDb = await context.CreateDbContextAsync();
        Assert.IsFalse(await migratedDb.ModelConfigurations
            .AnyAsync(item => item.BackendVariantId == "vllm.xpu"));
        Assert.IsFalse(await migratedDb.ModelSettings
            .AnyAsync(item => item.BackendVariantId == "vllm.xpu"));
    }

    [TestMethod]
    public async Task ModelSeeders_StrataProfilesUseConfiguredModelDirectory()
    {
        await using var context = await TestContext.CreateAsync();
        var modelRoot = Path.Combine(Path.GetTempPath(), $"esi-model-root-{Guid.NewGuid():N}");
        var modelDirectoryCatalog = new FixedModelDirectoryCatalog(modelRoot);

        await new ModelConfigurationSeeder(context.DbContextFactory, modelDirectoryCatalog).SeedAsync();
        await new ModelMetadataSeeder(context.DbContextFactory, modelDirectoryCatalog).SeedAsync();

        var configurations = await context.DataService.ModelConfiguration_ReadAsync();
        var reference = configurations.Single(configuration =>
            configuration.BackendVariantId == "strata.intel" && configuration.Name == "Reference");
        var expectedReferencePath = Path.Combine(
            modelRoot,
            "Qwen4-35B-A3B-abliterated-Strata",
            "Qwen4-35B-A3B-Balanced-v3-abliterated.strata");
        Assert.AreEqual(expectedReferencePath, reference.ModelPath);
        Assert.AreEqual(
            expectedReferencePath,
            BackendConfigurationJson.Deserialize<StrataLoadRequest>(
                reference.ConfigurationJson,
                reference.BackendVariantId).ModelPath);

        var benchmark = configurations.Single(configuration =>
            configuration.BackendVariantId == "strata.nvidia" && configuration.Name == "Benchmark - Qwen4 - Strata NVIDIA");
        var expectedBenchmarkPath = Path.Combine(
            modelRoot,
            "Qwen4-35B-A3B-abliterated-Strata",
            "Qwen4-35B-A3B-Compact-abliterated.strata");
        Assert.IsTrue(benchmark.ModelPath.EndsWith(".strata", StringComparison.Ordinal));
        var intelBenchmark = configurations.Single(configuration =>
            configuration.Name == "Benchmark - Qwen4 - Strata Intel");
        Assert.IsTrue(
            intelBenchmark.ModelPath.EndsWith(".strata", StringComparison.Ordinal) ||
            intelBenchmark.ModelPath.EndsWith(".gguf", StringComparison.Ordinal));
        await using var db = await context.CreateDbContextAsync();
        var metadata = await db.ModelMetadata.SingleAsync(item =>
            item.HuggingFaceModelId == "SC117/Qwen4-35B-A3B-abliterated-Strata");
        Assert.AreEqual(expectedReferencePath, metadata.ModelPath);
    }

    [TestMethod]
    public async Task LoadConfiguredModelAsync_UsesPersistedCatalogWithoutRescanningNas()
    {
        await using var context = await TestContext.CreateAsync();
        using var modelRuntime = new ModelRuntime(new BackendRuntimeResolver([]));
        var localModelCatalog = new CountingLocalModelCatalog();
        var dataService = new DataService(
            context.DbContextFactory,
            localModelCatalog,
            null!,
            null!,
            null!,
            new OpenVinoDiagnosticsService(),
            new OpenVinoDriverInstaller(),
            modelRuntime);

        await Assert.ThrowsExceptionAsync<KeyNotFoundException>(() =>
            dataService.LoadConfiguredModelAsync(new ApplicationModelLoadRequest(Guid.NewGuid(), Guid.NewGuid())));

        Assert.AreEqual(1, localModelCatalog.ScanCount);
    }

    [TestMethod]
    public async Task ModelConfigurationSeeder_SeedsTwoConfigurationsForEveryBackendVariant()
    {
        await using var context = await TestContext.CreateAsync();
        var seeder = new ModelConfigurationSeeder(context.DbContextFactory);

        await seeder.SeedAsync();
        await seeder.SeedAsync();

        var configurations = await context.DataService.ModelConfiguration_ReadAsync();
        var variants = new[]
        {
            "llama.vulkan",
            "llama.cuda12",
            "llama.sycl",
            "strata.intel",
            "strata.nvidia",
            "iais",
            "bline",
            "openvino"
        };

        Assert.AreEqual(13, configurations.Count);
        foreach (var variant in variants)
        {
            var variantConfigurations = configurations
                .Where(configuration => string.Equals(configuration.BackendVariantId, variant, StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.IsTrue(variantConfigurations.Count >= 1, variant);
            if (variant != "iais" && variant != "bline" && variant != "strata.nvidia")
                Assert.IsTrue(variantConfigurations.Any(configuration =>
                    configuration.Name == "Reference" ||
                    configuration.Name == "Avatar - Nemotron Nano 12B"), variant);
            if (variant != "openvino" && variant != "bline")
            {
                Assert.IsTrue(
                    variantConfigurations.Any(configuration => configuration.Name.StartsWith("Benchmark - Qwen", StringComparison.Ordinal)),
                    variant);
            }
            Assert.IsTrue(variantConfigurations.All(configuration => !configuration.AutoLaunch), variant);
            if (variant.StartsWith("llama.", StringComparison.Ordinal))
            {
                if (variant == "llama.cuda12")
                {
                    var avatar = variantConfigurations.Single(configuration =>
                        configuration.Name == "Avatar - Nemotron Nano 12B");
                    var avatarRequest = BackendConfigurationJson.Deserialize<LoadModelRequest>(
                        avatar.ConfigurationJson,
                        variant);
                    StringAssert.EndsWith(avatarRequest.ModelPath, "nvidia_NVIDIA-Nemotron-Nano-12B-v2-Q4_K_M.gguf");
                    Assert.AreEqual(-1, avatarRequest.GpuLayerCount);
                    Assert.AreEqual(8192u, avatarRequest.ContextSize);
                    Assert.AreEqual("Q4_0", avatarRequest.Advanced.TypeK);
                    Assert.AreEqual("Q4_0", avatarRequest.Advanced.TypeV);
                }
                var benchmark = variantConfigurations.Single(configuration => configuration.Name.StartsWith("Benchmark - Qwen4", StringComparison.Ordinal));
                var request = BackendConfigurationJson.Deserialize<LoadModelRequest>(
                    benchmark.ConfigurationJson,
                    variant);
                Assert.AreEqual(131072u, request.ContextSize, variant);
                Assert.AreEqual(4096u, request.Advanced.BatchSize, variant);
                Assert.AreEqual(4096u, request.Advanced.UBatchSize, variant);
                Assert.IsTrue(request.Advanced.LoadMtp, variant);
                Assert.IsTrue(request.Advanced.TensorBufferOverrides!.Any(item =>
                    item.Pattern == @"blk\.[0-9]+\.ple_.*" && item.BufferType == "CPU"), variant);
                if (variant == "llama.cuda12")
                    Assert.AreEqual(0, request.GpuLayerCount, variant);
            }
            if (variant.StartsWith("vllm.", StringComparison.Ordinal))
            {
                var benchmarkName = variant == "vllm.cuda12"
                    ? "Benchmark - Qwen4 - vLLM CUDA12"
                    : "Benchmark - Qwen4 - vLLM XPU";
                var benchmark = variantConfigurations.Single(configuration =>
                    configuration.Name == benchmarkName);
                var request = BackendConfigurationJson.Deserialize<VllmLoadRequest>(
                    benchmark.ConfigurationJson,
                    variant);
                Assert.AreEqual(131072u, request.MaxModelLength, variant);
            }
        }

        var strataBenchmark = configurations.Single(configuration =>
            configuration.BackendVariantId == "strata.nvidia" &&
            configuration.Name == "Benchmark - Qwen4 - Strata NVIDIA");
        var strataRequest = BackendConfigurationJson.Deserialize<StrataLoadRequest>(
            strataBenchmark.ConfigurationJson,
            "strata.nvidia");
        Assert.AreEqual(ConfigurationBackend.Strata, strataBenchmark.Backend);
        Assert.AreEqual("nvidia", strataRequest.Backend);
        Assert.AreEqual(131072u, strataRequest.ContextSize);
        Assert.AreEqual(
            "/home/llm/models/Qwen4-35B-A3B-abliterated-Strata/Qwen4-35B-A3B-Compact-abliterated.strata",
            strataRequest.ModelPath);
        Assert.AreEqual("off", strataRequest.Vision);
        Assert.AreEqual("mtp", strataRequest.Drafting);

        var intelStrataBenchmark = configurations.Single(configuration =>
            configuration.Name == "Benchmark - Qwen4 - Strata Intel");
        var intelStrataRequest = BackendConfigurationJson.Deserialize<StrataLoadRequest>(
            intelStrataBenchmark.ConfigurationJson,
            "strata.intel");
        Assert.AreEqual("intel", intelStrataRequest.Backend);
        Assert.AreEqual(131072u, intelStrataRequest.ContextSize);
        Assert.AreEqual(
            "/home/llm/models/strata-engine/Qwen4-35B-A3B-Ultra.strata",
            intelStrataRequest.ModelPath);

    }

    [TestMethod]
    public async Task ModelConfigurationSeeder_ExistingCanonicalProfile_RepairsCanonicalFields()
    {
        await using var context = await TestContext.CreateAsync();
        var seeder = new ModelConfigurationSeeder(context.DbContextFactory);
        await seeder.SeedAsync();

        await using (var db = await context.DbContextFactory.CreateDbContextAsync())
        {
            var benchmark = await db.ModelConfigurations
                .SingleAsync(item => item.Id == Guid.Parse("b666178e-4654-4d97-a035-4bcbe14cbd40"));
            benchmark.Name = "Reference";
            benchmark.ModelPath = "/home/llm/models/reference/llama/Qwen2.5-1.5B-Instruct-Q4_K_M.gguf";
            benchmark.AutoLaunch = true;
            benchmark.ConfigurationJson = "{}";
            await db.SaveChangesAsync();
        }

        await seeder.SeedAsync();

        var repaired = await context.DataService.ModelConfiguration_ReadAsync(
            Guid.Parse("b666178e-4654-4d97-a035-4bcbe14cbd40"));
        Assert.IsNotNull(repaired);
        Assert.AreEqual("Benchmark - Qwen4 - LLama Vulkan", repaired.Name);
        StringAssert.Contains(repaired.ModelPath, "Qwen4");
        Assert.IsFalse(repaired.AutoLaunch);
        Assert.Contains("llama.vulkan", repaired.ConfigurationJson);
    }

    [TestMethod]
    public async Task ModelConfigurationSeeder_DuplicateCanonicalGuidWithDifferentTextCase_RemovesDuplicate()
    {
        await using var context = await TestContext.CreateAsync();
        var seeder = new ModelConfigurationSeeder(context.DbContextFactory);
        await seeder.SeedAsync();

        await using (var db = await context.CreateDbContextAsync())
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO ModelConfigurations (
                    Id, Name, Description, ModelPath, Backend, BackendVariantId,
                    IsDefault, AutoLaunch, SchemaVersion, ConfigurationJson,
                    InferenceTimeoutJson, CreatedAtUtc, UpdatedAtUtc)
                SELECT
                    UPPER(Id), 'Legacy duplicate', Description, ModelPath, Backend, BackendVariantId,
                    IsDefault, AutoLaunch, SchemaVersion, ConfigurationJson,
                    InferenceTimeoutJson, CreatedAtUtc, UpdatedAtUtc
                FROM ModelConfigurations
                WHERE Id = 'b4f35104-1123-472f-b656-a27720e87544'
                """);
        }

        await seeder.SeedAsync();

        var configurations = await context.DataService.ModelConfiguration_ReadAsync();
        var duplicates = configurations
            .Where(configuration =>
                configuration.Id == Guid.Parse("b4f35104-1123-472f-b656-a27720e87544"))
            .ToArray();
        Assert.HasCount(1, duplicates);
        Assert.AreEqual("Benchmark - Qwen4 - LLama CUDA12", duplicates[0].Name);
        Assert.HasCount(12, configurations);
        await using var verificationDb = await context.CreateDbContextAsync();
        Assert.AreEqual(12, await verificationDb.ModelConfigurations.CountAsync());
    }

    [TestMethod]
    public async Task ModelConfiguration_CreateAsync_AllowsSameNameAcrossBackends()
    {
        await using var context = await TestContext.CreateAsync();
        var now = DateTime.UtcNow;
        var llamaConfiguration = new ModelConfiguration(
            Guid.Empty, "Shared defaults", null, context.ModelPath, false, 1, "{\"llama.vulkan\":{}}", now, now, ConfigurationBackend.Llama);
        var openVinoConfiguration = llamaConfiguration with
        {
            Backend = ConfigurationBackend.OpenVino,
            ConfigurationJson = "{\"openvino\":{}}",
            BackendVariantId = "openvino"
        };

        var savedLlama = await context.DataService.ModelConfiguration_CreateAsync(llamaConfiguration);
        var savedOpenVino = await context.DataService.ModelConfiguration_CreateAsync(openVinoConfiguration);
        var configurations = await context.DataService.ModelConfiguration_ReadAsync();

        Assert.AreEqual(ConfigurationBackend.Llama, savedLlama.Backend);
        Assert.AreEqual(ConfigurationBackend.OpenVino, savedOpenVino.Backend);
        Assert.AreEqual("llama.vulkan", savedLlama.BackendVariantId);
        Assert.AreEqual("openvino", savedOpenVino.BackendVariantId);
        Assert.AreEqual(2, configurations.Count(configuration => configuration.Name == "Shared defaults"));
    }

    [TestMethod]
    public async Task ModelConfiguration_UpdateAsync_WhenModelChanges_TransfersModelAssignment()
    {
        await using var context = await TestContext.CreateAsync();
        var targetModelPath = await context.CreateModelFileAsync("target.gguf");
        var models = await context.DataService.Model_UpdateAsync();
        var sourceModel = models.Single(model => string.Equals(model.Path, context.ModelPath, StringComparison.OrdinalIgnoreCase));
        var targetModel = models.Single(model => string.Equals(model.Path, targetModelPath, StringComparison.OrdinalIgnoreCase));
        var profile = await context.DataService.ModelConfiguration_CreateAsync(new ModelConfiguration(
            Guid.Empty,
            "Movable profile",
            null,
            context.ModelPath,
            false,
            1,
            "{\"llama.vulkan\":{}}",
            default,
            default,
            ConfigurationBackend.Llama,
            BackendVariantId: "llama.vulkan"));
        await context.DataService.SetModelConfigurationAsync(context.ModelPath, profile.Id);

        var updated = await context.DataService.ModelConfiguration_UpdateAsync(profile with { ModelPath = targetModelPath });
        var updatedModels = await context.DataService.Model_ReadAsync();
        var updatedSourceModel = updatedModels.Single(model => model.Id == sourceModel.Id);
        var updatedTargetModel = updatedModels.Single(model => model.Id == targetModel.Id);

        Assert.AreEqual(profile.Id, updated.Id);
        Assert.AreEqual(targetModelPath, updated.ModelPath);
        Assert.IsNull(updatedSourceModel.ConfigurationId);
        Assert.AreEqual(profile.Id, updatedTargetModel.ConfigurationId);
    }

    [TestMethod]
    public async Task ModelConfiguration_CreateAsync_AllowsSameNameAcrossVariants_RejectsDuplicateWithinVariant()
    {
        await using var context = await TestContext.CreateAsync();
        var now = DateTime.UtcNow;
        var llamaSycl = new ModelConfiguration(
            Guid.Empty, "Benchmark", null, context.ModelPath, false, 1, "{\"llama.sycl\":{\"Backend\":\"SYCL\"}}", now, now,
            ConfigurationBackend.Llama, BackendVariantId: "llama.sycl");
        var llamaCuda = llamaSycl with
        {
            ConfigurationJson = "{\"llama.cuda12\":{\"Backend\":\"CUDA\"}}",
            BackendVariantId = "llama.cuda12"
        };

        var savedSycl = await context.DataService.ModelConfiguration_CreateAsync(llamaSycl);
        var savedCuda = await context.DataService.ModelConfiguration_CreateAsync(llamaCuda);
        var duplicateSycl = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => context.DataService.ModelConfiguration_CreateAsync(llamaSycl));

        Assert.AreEqual("llama.sycl", savedSycl.BackendVariantId);
        Assert.AreEqual("llama.cuda12", savedCuda.BackendVariantId);
        Assert.Contains("llama.sycl", duplicateSycl.Message);
    }

    [TestMethod]
    public async Task ModelConfiguration_CreateAsync_RemovedVllmRoutesAreRejected()
    {
        await using var context = await TestContext.CreateAsync();
        var now = DateTime.UtcNow;
        var xpu = new ModelConfiguration(
            Guid.Empty, "Benchmark", null, context.ModelPath, false, 1,
            "{\"vllm.xpu\":{\"Device\":\"xpu:0\",\"Devices\":[\"xpu:0\"],\"EnableXpuGraph\":true}}", now, now,
            ConfigurationBackend.Vllm, BackendVariantId: "vllm.xpu");
        var cuda = xpu with
        {
            ConfigurationJson = "{\"vllm.cuda12\":{\"Device\":\"cuda:0\",\"Devices\":[\"cuda:0\"],\"EnableXpuGraph\":true}}",
            BackendVariantId = "vllm.cuda12"
        };

        await Assert.ThrowsExceptionAsync<ArgumentException>(
            () => context.DataService.ModelConfiguration_CreateAsync(xpu));
        await Assert.ThrowsExceptionAsync<ArgumentException>(
            () => context.DataService.ModelConfiguration_CreateAsync(cuda));
    }

    [TestMethod]
    public async Task ModelConfiguration_ReadAsync_RemovedBackendProfiles_ReturnCatalogEntries()
    {
        await using var context = await TestContext.CreateAsync();
        var now = DateTime.UtcNow;
        await context.AddPersistedConfigurationAsync(new ModelConfigurationEntity
        {
            Id = Guid.NewGuid(),
            Name = "Removed SGLang",
            ModelPath = context.ModelPath,
            Backend = ConfigurationBackend.Sglang,
            ConfigurationJson = "{\"sglang.cuda12\":{\"Backend\":\"Sglang\",\"Device\":\"cuda:0\"}}",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        await context.AddPersistedConfigurationAsync(new ModelConfigurationEntity
        {
            Id = Guid.NewGuid(),
            Name = "Removed dotLLM",
            ModelPath = context.ModelPath,
            Backend = ConfigurationBackend.DotLlm,
            ConfigurationJson = "{\"dotllm.cpu\":{}}",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });

        var configurations = await context.DataService.ModelConfiguration_ReadAsync();

        Assert.AreEqual("sglang.cuda12", configurations.Single(configuration => configuration.Backend == ConfigurationBackend.Sglang).BackendVariantId);
        Assert.AreEqual("dotllm.cpu", configurations.Single(configuration => configuration.Backend == ConfigurationBackend.DotLlm).BackendVariantId);
    }

    [TestMethod]
    public async Task BackendVariantMismatch_InSettingsAndProfiles_ThrowsArgumentException()
    {
        await using var context = await TestContext.CreateAsync();
        const string xpuConfiguration = "{\"vllm.xpu\":{\"EnableXpuGraph\":false,\"Device\":\"\",\"Devices\":[]}}";
        var settings = new ModelSettings(
            context.ModelPath, ConfigurationBackend.Vllm, xpuConfiguration, BackendVariantId: "vllm.cuda12");
        var now = DateTime.UtcNow;
        var profile = new ModelConfiguration(
            Guid.Empty, "Mismatched vLLM route", null, context.ModelPath, false, 1, xpuConfiguration,
            now, now, ConfigurationBackend.Vllm, BackendVariantId: "vllm.cuda12");

        await Assert.ThrowsExceptionAsync<ArgumentException>(
            () => context.DataService.ModelSettings_UpdateAsync(settings));
        await Assert.ThrowsExceptionAsync<ArgumentException>(
            () => context.DataService.ModelConfiguration_CreateAsync(profile));
    }

    [TestMethod]
    public async Task ModelConfiguration_CreateAsync_EmptyModelPath_ThrowsArgumentException()
    {
        await using var context = await TestContext.CreateAsync();
        var configuration = new ModelConfiguration(
            Guid.Empty, "Missing model", null, string.Empty, false, 1, "{\"llama.cpu\":{}}", default, default, ConfigurationBackend.Llama);

        await Assert.ThrowsExceptionAsync<ArgumentException>(() => context.DataService.ModelConfiguration_CreateAsync(configuration));
    }

    private static async Task WaitForDownloadCompletionAsync(ModelLibraryService library, Guid downloadId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            var status = library.GetDownload(downloadId);
            if (status?.Completed == true)
                return;
            if (status?.Error is { Length: > 0 } error)
                throw new InvalidOperationException($"Download {downloadId} failed: {error}; files: {string.Join(", ", status.Files?.Select(file => $"{file.FileName}={file.BytesDownloaded}/{file.TotalBytes}") ?? [])}");

            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class CountingVllmXpuRuntime : IBackendRuntime
    {
        private string? modelPath;
        private int loadCount;

        public BackendVariantDescriptor Descriptor { get; } = new(
            "strata.nvidia",
            ConfigurationBackend.Strata,
            "NVIDIA",
            "Test Strata NVIDIA",
            "NVIDIA");

        public int LoadCount => Volatile.Read(ref loadCount);

        public ModelLoadStatus GetStatus()
        {
            var activeModelPath = Volatile.Read(ref modelPath);
            var loadedModels = activeModelPath is null
                ? Array.Empty<LoadedModelStatus>()
                : [new LoadedModelStatus(
                    activeModelPath,
                    ConfigurationBackend.Vllm,
                    Descriptor.RuntimeName,
                    0,
                    0,
                    0,
                    [],
                    null,
                    BackendVariantId: Descriptor.Id)];
            return new ModelLoadStatus(
                activeModelPath,
                Descriptor.Route,
                0,
                0,
                0,
                0,
                [],
                null,
                string.Empty,
                new Dictionary<string, float>(),
                loadedModels.Length > 0,
                loadedModels,
                Descriptor.Id);
        }

        public bool SupportsImageInput(string? path) => false;

        public async Task LoadAsync(BackendLoadRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref loadCount);
            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
            Volatile.Write(ref modelPath, request.ModelPath);
        }

        public Task UnloadAsync(string path, CancellationToken cancellationToken = default)
        {
            Volatile.Write(ref modelPath, null);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            Volatile.Write(ref modelPath, null);
            return Task.CompletedTask;
        }

        public Task<GenerationResult> GenerateAsync(
            OpenAiBackendChatRequest request,
            Func<string, Task>? onToken = null,
            CancellationToken cancellationToken = default) =>
            Task.FromException<GenerationResult>(new NotSupportedException());

        public void Dispose()
        {
        }
    }

    private sealed class TestContext : IAsyncDisposable
    {
        private readonly string directory;
        private readonly string databasePath;
        private readonly TestDbContextFactory dbContextFactory;
        private readonly ModelLibraryService modelLibrary;
        private readonly ModelRuntime modelRuntime;
        private readonly ModelConfigurationLoadCoordinator configurationLoadCoordinator;

        private TestContext(
            string directory,
            string databasePath,
            TestDbContextFactory dbContextFactory,
            ModelLibraryService modelLibrary,
            ModelRuntime modelRuntime,
            ModelConfigurationLoadCoordinator configurationLoadCoordinator,
            DataService dataService,
            string modelPath)
        {
            this.directory = directory;
            this.databasePath = databasePath;
            this.dbContextFactory = dbContextFactory;
            this.modelLibrary = modelLibrary;
            this.modelRuntime = modelRuntime;
            this.configurationLoadCoordinator = configurationLoadCoordinator;
            DataService = dataService;
            ModelPath = modelPath;
        }

        public DataService DataService { get; }
        public string ModelPath { get; }
        public string ModelDirectory => directory;
        public IDbContextFactory<ApplicationDbContext> DbContextFactory => dbContextFactory;
        public Task<ApplicationDbContext> CreateDbContextAsync() => dbContextFactory.CreateDbContextAsync();

        public DataService CreateAdditionalDataService() => new(
            dbContextFactory,
            modelLibrary,
            modelLibrary,
            modelLibrary,
            modelLibrary,
            new OpenVinoDiagnosticsService(),
            new OpenVinoDriverInstaller(),
            modelRuntime,
            configurationLoadCoordinator: configurationLoadCoordinator);

        public async Task<string> CreateModelFileAsync(string fileName)
        {
            var path = Path.Combine(directory, fileName);
            await File.WriteAllBytesAsync(path, [0x47, 0x47, 0x55, 0x46]);
            return path;
        }

        public async Task AddModelConfigurationAsync(string modelPath)
        {
            await using var db = await dbContextFactory.CreateDbContextAsync();
            var now = DateTime.UtcNow;
            db.ModelConfigurations.Add(new ModelConfigurationEntity
            {
                Id = Guid.NewGuid(),
                Name = "Pinned model",
                ModelPath = modelPath,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            await db.SaveChangesAsync();
        }

        public async Task AddPersistedConfigurationAsync(ModelConfigurationEntity configuration)
        {
            await using var db = await dbContextFactory.CreateDbContextAsync();
            db.ModelConfigurations.Add(configuration);
            await db.SaveChangesAsync();
        }

        public async Task AddCompletedDownloadAsync(string modelId)
        {
            await using var db = await dbContextFactory.CreateDbContextAsync();
            db.ModelDownloads.Add(new ModelDownloadEntity
            {
                Id = Guid.NewGuid(),
                ModelId = modelId,
                Library = "gguf",
                DestinationPath = directory,
                FileNamesJson = System.Text.Json.JsonSerializer.Serialize(new[] { Path.GetFileName(ModelPath) }),
                Completed = true,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        public async Task<string> AddCompletedTransformersDownloadAsync(string modelId)
        {
            var modelDirectory = Directory.CreateDirectory(Path.Combine(directory, "transformer-model")).FullName;
            await File.WriteAllTextAsync(Path.Combine(modelDirectory, "config.json"), "{}");
            await File.WriteAllTextAsync(Path.Combine(modelDirectory, "model.safetensors"), "model");

            await using var db = await dbContextFactory.CreateDbContextAsync();
            db.ModelDownloads.Add(new ModelDownloadEntity
            {
                Id = Guid.NewGuid(),
                ModelId = modelId,
                Library = "transformers",
                DestinationPath = modelDirectory,
                FileNamesJson = "[]",
                Completed = true,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            return modelDirectory;
        }

        public async Task AddChatMessageAsync(Guid chatId)
        {
            await using var db = await dbContextFactory.CreateDbContextAsync();
            db.ChatMessages.Add(new ChatMessageEntity
            {
                ConversationId = chatId,
                Role = "user",
                Content = "Hello",
                CreatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        public async Task<int> GetChatMessageCountAsync(Guid chatId)
        {
            await using var db = await dbContextFactory.CreateDbContextAsync();
            return await db.ChatMessages.CountAsync(message => message.ConversationId == chatId);
        }

        public static async Task<TestContext> CreateAsync(HttpMessageHandler? handler = null, ModelRuntime? modelRuntime = null)
        {
            var directory = Directory.CreateTempSubdirectory("esi-ai-studio-tests-").FullName;
            var modelPath = Path.Combine(directory, "local.gguf");
            await File.WriteAllBytesAsync(modelPath, [0x47, 0x47, 0x55, 0x46]);
            await File.WriteAllTextAsync(Path.Combine(directory, "local.safetensors"), "not a GGUF model");

            var databasePath = Path.Combine(directory, "test.db");
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite($"Data Source={databasePath}")
                .Options;
            var dbContextFactory = new TestDbContextFactory(options);
            await using (var db = await dbContextFactory.CreateDbContextAsync())
                await db.Database.EnsureCreatedAsync();

            var modelLibrary = new ModelLibraryService(
                new HttpClient(handler ?? new HttpClientHandler()) { BaseAddress = new Uri("https://huggingface.co/") },
                null!,
                dbContextFactory,
                Options.Create(new ModelLibraryOptions { Directories = [directory] }));
            modelRuntime ??= new ModelRuntime(new BackendRuntimeResolver([]));
            var configurationLoadCoordinator = new ModelConfigurationLoadCoordinator();
            var dataService = new DataService(
                dbContextFactory,
                modelLibrary,
                modelLibrary,
                modelLibrary,
                modelLibrary,
                new OpenVinoDiagnosticsService(),
                new OpenVinoDriverInstaller(),
                modelRuntime,
                configurationLoadCoordinator: configurationLoadCoordinator);
            return new TestContext(
                directory,
                databasePath,
                dbContextFactory,
                modelLibrary,
                modelRuntime,
                configurationLoadCoordinator,
                dataService,
                modelPath);
        }

        public ValueTask DisposeAsync()
        {
            modelRuntime.Dispose();
            dbContextFactory.Dispose();
            TryDelete(databasePath);
            TryDelete(directory);
            return ValueTask.CompletedTask;
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
                else if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }
    }

    private sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            RequestUris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class UnauthorizedHttpMessageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
    }

    private sealed class TrackingDownloadHttpMessageHandler : HttpMessageHandler
    {
        private int requestCount;

        public int RequestCount => Volatile.Read(ref requestCount);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref requestCount);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
        }
    }

    private sealed class ModelFilesHttpMessageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.RequestUri?.AbsolutePath.Contains("/tree/", StringComparison.Ordinal) == true
                ? "[{\"path\":\"model.Q4_K_M-00001-of-00002.gguf\",\"size\":1000000000},{\"path\":\"model.Q4_K_M-00002-of-00002.gguf\",\"size\":2000000000},{\"path\":\"model.Q8_0.gguf\",\"size\":1500000000}]"
                : "{\"sha\":\"revision\",\"siblings\":[{\"rfilename\":\"model.Q4_K_M-00001-of-00002.gguf\"},{\"rfilename\":\"model.Q4_K_M-00002-of-00002.gguf\"},{\"rfilename\":\"model.Q8_0.gguf\"}]}";
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(content)
            });
        }
    }

    private sealed class MemoryFilterHttpMessageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (path.Equals("/api/models", StringComparison.Ordinal))
            {
                var query = request.RequestUri?.Query ?? string.Empty;
                var models = query.Contains("search=context", StringComparison.Ordinal)
                    ? "[{\"id\":\"owner/fits\",\"author\":\"owner\",\"downloads\":1,\"likes\":1},{\"id\":\"owner/short\",\"author\":\"owner\",\"downloads\":1,\"likes\":1}]"
                    : query.Contains("search=missing", StringComparison.Ordinal)
                        ? "[{\"id\":\"owner/fits\",\"author\":\"owner\",\"downloads\":1,\"likes\":1},{\"id\":\"owner/missing\",\"author\":\"owner\",\"downloads\":1,\"likes\":1}]"
                        : "[{\"id\":\"owner/fits\",\"author\":\"owner\",\"downloads\":1,\"likes\":1},{\"id\":\"owner/large\",\"author\":\"owner\",\"downloads\":1,\"likes\":1}]";
                return Task.FromResult(JsonResponse(models));
            }

            if (segments.Length >= 4 && segments[0].Equals("api", StringComparison.Ordinal) && segments[1].Equals("models", StringComparison.Ordinal))
            {
                var modelId = $"{segments[2]}/{segments[3]}";
                if (segments.Length == 6 && segments[4].Equals("tree", StringComparison.Ordinal))
                {
                    var weightSize = modelId.Equals("owner/large", StringComparison.Ordinal) ? 11_000_000_000L : 1_000_000_000L;
                    return Task.FromResult(JsonResponse($"[{{\"path\":\"model.safetensors\",\"size\":{weightSize}}}]"));
                }
                if (modelId.Equals("owner/large", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse("{\"sha\":\"revision\",\"siblings\":[{\"rfilename\":\"model.safetensors\"}]}"));
                if (modelId.Equals("owner/short", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse("{\"sha\":\"revision\",\"siblings\":[{\"rfilename\":\"model.safetensors\"}]}"));
                if (modelId.Equals("owner/missing", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse("{\"sha\":\"revision\",\"siblings\":[{\"rfilename\":\"model.safetensors\"}]}"));
                return Task.FromResult(JsonResponse("{\"sha\":\"revision\",\"siblings\":[{\"rfilename\":\"model.safetensors\"}]}"));
            }

            if (path.EndsWith("/resolve/revision/config.json", StringComparison.Ordinal))
            {
                if (path.Contains("/short/", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse("{\"num_hidden_layers\":16,\"hidden_size\":4096,\"num_attention_heads\":32,\"num_key_value_heads\":8,\"max_position_embeddings\":4096}"));
                if (path.Contains("/missing/", StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
                return Task.FromResult(JsonResponse("{\"num_hidden_layers\":8,\"hidden_size\":2048,\"num_attention_heads\":32,\"num_key_value_heads\":4,\"max_position_embeddings\":131072}"));
            }

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage JsonResponse(string content) => new(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(content, System.Text.Encoding.UTF8, "application/json")
        };
    }

    private sealed class HuggingFaceMetadataHttpMessageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.RequestUri?.AbsolutePath.Contains("/tree/", StringComparison.Ordinal) == true
                ? "[{\"path\":\"config.json\",\"size\":10}]"
                : "{\"sha\":\"revision\",\"library_name\":\"transformers\",\"pipeline_tag\":\"text-generation\",\"tags\":[\"vllm\",\"tool-use\",\"thinking\"],\"siblings\":[{\"rfilename\":\"config.json\"}]}";
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(content)
            });
        }
    }

    private sealed class QueuedDownloadHttpMessageHandler : HttpMessageHandler
    {
        private int activeDownloads;
        private int maxConcurrentDownloads;

        public int MaxConcurrentDownloads => Volatile.Read(ref maxConcurrentDownloads);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.Contains("/api/models/", StringComparison.Ordinal))
            {
                var filePrefix = path.EndsWith("/first", StringComparison.Ordinal) ? "first" : "second";
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"sha\":\"revision\",\"siblings\":[{{\"rfilename\":\"{filePrefix}-00001-of-00002.gguf\"}},{{\"rfilename\":\"{filePrefix}-00002-of-00002.gguf\"}}]}}")
                };
            }

            var active = Interlocked.Increment(ref activeDownloads);
            while (active > Volatile.Read(ref maxConcurrentDownloads) &&
                Interlocked.CompareExchange(ref maxConcurrentDownloads, active, Volatile.Read(ref maxConcurrentDownloads)) != active)
            {
            }
            try
            {
                await Task.Delay(50, cancellationToken);
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([0x47, 0x47, 0x55, 0x46])
                };
            }
            finally
            {
                Interlocked.Decrement(ref activeDownloads);
            }
        }
    }

    private sealed class CancellableDownloadHttpMessageHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource downloadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task DownloadStarted => downloadStarted.Task;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath.Contains("/api/models/", StringComparison.Ordinal) == true)
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"sha\":\"revision\",\"siblings\":[{\"rfilename\":\"model.gguf\"}]}")
                };
            }

            downloadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }

    private sealed class NoOpHubContext : IHubContext<DataHub>
    {
        public IHubClients Clients { get; } = new NoOpHubClients();
        public IGroupManager Groups { get; } = new NoOpGroupManager();
    }

    private sealed class NoOpHubClients : IHubClients
    {
        private static readonly IClientProxy Proxy = new NoOpClientProxy();

        public IClientProxy All => Proxy;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => Proxy;
        public IClientProxy Client(string connectionId) => Proxy;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => Proxy;
        public IClientProxy Group(string groupName) => Proxy;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Proxy;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => Proxy;
        public IClientProxy User(string userId) => Proxy;
        public IClientProxy Users(IReadOnlyList<string> userIds) => Proxy;
    }

    private sealed class NoOpClientProxy : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class NoOpGroupManager : IGroupManager
    {
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class TestDbContextFactory(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>, IDisposable
    {
        public ApplicationDbContext CreateDbContext() => new(options);

        public Task<ApplicationDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ApplicationDbContext(options));

        public void Dispose()
        {
        }
    }

    private sealed class FixedModelDirectoryCatalog(string modelRoot) : IModelDirectoryCatalog
    {
        public IReadOnlyList<string> GetModelDirectories() => [modelRoot];
    }

    private sealed class CountingLocalModelCatalog : ILocalModelCatalog
    {
        public int ScanCount { get; private set; }

        public Task<IReadOnlyList<LocalModelInfo>> ScanLocalModelsAsync(CancellationToken cancellationToken = default)
        {
            ScanCount++;
            return Task.FromResult<IReadOnlyList<LocalModelInfo>>([]);
        }
    }
}
