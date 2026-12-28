using System.Text;
using System.Text.Json;
using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Core.ModelLoading;
using Esi.AI.Models;
using Esi.AI.Studio.Controllers;
using Esi.AI.Studio.Data;
using Esi.AI.Studio.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class OpenAiCompatibleControllerTests
{
    [TestMethod]
    public async Task ListModels_WhenNoModelLoaded_ReturnsOpenAiModelList()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);

        var result = await controller.ListModels(CancellationToken.None);
        var response = ((OkObjectResult)result).Value;
        var json = JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        StringAssert.Contains(json, "\"object\":\"list\"");
        StringAssert.Contains(json, "\"object\":\"list\"");
    }

    [TestMethod]
    public async Task ListModels_WhenRequestIsCanceled_ReturnsEmptyResult()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var controller = CreateController(runtime, new CanceledLocalModelCatalog());

        var result = await controller.ListModels(cancellation.Token);

        Assert.IsInstanceOfType<EmptyResult>(result);
    }

    [TestMethod]
    public async Task ListModels_WhenOperationIsCanceledWithoutCallerCancellation_Propagates()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime, new UnexpectedlyCanceledLocalModelCatalog());

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => controller.ListModels(CancellationToken.None));
    }

    [TestMethod]
    public void GetApplicationModels_WhenNoModelLoaded_ReturnsModelLoadStatus()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);

        var result = controller.GetApplicationModels();

        var response = ((OkObjectResult)result).Value as ModelLoadStatus;
        Assert.IsNotNull(response);
        Assert.IsFalse(response.IsModelLoaded);
        Assert.IsEmpty(response.LoadedModels);
    }

    [TestMethod]
    public async Task LoadLlamaModel_WhenRequestBodyIsMissing_ReturnsBadRequest()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);

        var result = await controller.LoadLlamaModel(null, CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
    }

    [TestMethod]
    public async Task LoadConfiguredModel_WhenRequestBodyIsMissing_ReturnsBadRequest()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);

        var result = await controller.LoadConfiguredModel(null, CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
    }

    [TestMethod]
    public async Task UnloadApplicationModel_WhenCallerIsRemote_ReturnsForbidden()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);
        controller.HttpContext.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("192.0.2.1");

        var result = await controller.UnloadApplicationModel(
            new ApplicationModelUnloadRequest("/models/model.gguf", ConfigurationBackend.Llama),
            CancellationToken.None);

        Assert.AreEqual(StatusCodes.Status403Forbidden, ((ObjectResult)result).StatusCode);
    }

    [TestMethod]
    public async Task ListModels_WhenLocalModelsExist_ReturnsEveryModelWithDisplayName()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var models = new[]
        {
            new LocalModelInfo("Qwen 3", "/models/qwen3.gguf", 100, DateTime.UtcNow, ReferenceModelFormat.Gguf),
            new LocalModelInfo("SmolLM", "/models/smollm.gguf", 100, DateTime.UtcNow, ReferenceModelFormat.Gguf)
        };
        var controller = CreateController(runtime, new TestLocalModelCatalog(models));

        var result = await controller.ListModels(CancellationToken.None);
        var response = ((OkObjectResult)result).Value as OpenAiModelListResponse;

        Assert.IsNotNull(response);
        Assert.AreEqual(2, response.Data.Count);
        Assert.AreEqual("/models/qwen3.gguf", response.Data[0].Id);
        Assert.AreEqual("Qwen 3", response.Data[0].Name);
        Assert.IsTrue(response.Data[0].Capabilities!.ToolCalling);
        Assert.AreEqual("SmolLM", response.Data[1].Name);
    }

    [TestMethod]
    public async Task ListModels_WhenStoredImageCapabilityExistsButModelIsUnloaded_PreservesImageInput()
    {
        var directory = Directory.CreateTempSubdirectory("esi-ai-capabilities-").FullName;
        var modelPath = Path.Combine(directory, "vision.gguf");
        var databasePath = Path.Combine(directory, "test.db");
        await File.WriteAllBytesAsync(modelPath, [0x47, 0x47, 0x55, 0x46]);

        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        var dbContextFactory = new TestDbContextFactory(dbOptions);
        await using (var db = await dbContextFactory.CreateDbContextAsync())
            await db.Database.EnsureCreatedAsync();

        await using var modelLibrary = new ModelLibraryService(
            new HttpClient { BaseAddress = new Uri("https://huggingface.co/") },
            null!,
            dbContextFactory,
            Options.Create(new ModelLibraryOptions { Directories = [directory] }));
        using var llamaRuntime = new LlamaVulkanDockerRuntime();
        var dataService = new DataService(
            dbContextFactory,
            modelLibrary,
            modelLibrary,
            modelLibrary,
            modelLibrary,
            new OpenVinoDiagnosticsService(),
            new OpenVinoDriverInstaller(),
            new ModelRuntime(new BackendRuntimeResolver([llamaRuntime])));
        await dataService.LocalModel_UpdateAsync(new ModelCompatibilityUpdate(
            modelPath,
            Capabilities: new ModelCapabilities(ToolCalling: false, ImageInput: true, Thinking: true)));
        var configuration = await dataService.ModelConfiguration_CreateAsync(new ModelConfiguration(
            Guid.Empty,
            "Vision CPU",
            "Vision test configuration",
            modelPath,
            true,
            1,
            BackendConfigurationJson.Serialize("llama.vulkan",
                new LoadModelRequest(modelPath, "Vulkan", 0, 4096, new Dictionary<string, float>(), null)),
            default,
            default,
            ConfigurationBackend.Llama));

        using var runtime = new ModelRuntime(new BackendRuntimeResolver([llamaRuntime]));
        var controller = CreateController(runtime, dataService: dataService);

        var result = await controller.ListModels(CancellationToken.None);
        var response = ((OkObjectResult)result).Value as OpenAiModelListResponse;

        Assert.IsNotNull(response);
        var model = response.Data.Single();
        Assert.AreEqual(configuration.Id.ToString("D"), model.Id);
        Assert.AreEqual(configuration.Name, model.Name);
        Assert.IsTrue(model.AutoLaunch);
        Assert.AreEqual(4_096u, model.ContextLength);
        Assert.IsTrue(model.Capabilities!.ToolCalling);
        Assert.IsTrue(model.Capabilities.ImageInput);
        Assert.IsTrue(model.Capabilities.Thinking);

        Directory.Delete(directory, recursive: true);
    }

    [TestMethod]
    public void GetModelContextLength_VllmProfile_UsesConfiguredLengthUnlessRuntimeReportsOne()
    {
        var configuration = new ModelConfiguration(
            Guid.NewGuid(),
            "Qwen vLLM",
            null,
            "/models/qwen",
            false,
            1,
            BackendConfigurationJson.Serialize(
                "vllm.cuda12",
                new VllmLoadRequest(
                    "/models/qwen",
                    ConfigurationBackend.Strata,
                    MaxModelLength: 131_072)),
            default,
            default,
            ConfigurationBackend.Vllm,
            BackendVariantId: "vllm.cuda12");

        Assert.AreEqual(131_072u, OpenAiCompatibleController.GetModelContextLength(configuration, null));
        Assert.AreEqual(65_536u, OpenAiCompatibleController.GetModelContextLength(configuration, 65_536));
    }

    [TestMethod]
    public void GetModelContextLength_StrataProfile_UsesStrataContextConfiguration()
    {
        var configuration = new ModelConfiguration(
            Guid.NewGuid(),
            "Qwen4 Strata",
            null,
            "/models/qwen4",
            false,
            1,
            BackendConfigurationJson.Serialize(
                "strata.intel",
                new StrataLoadRequest("/models/qwen4", ContextSize: 32768)),
            default,
            default,
            ConfigurationBackend.Strata,
            BackendVariantId: "strata.intel");

        Assert.AreEqual(32768u, OpenAiCompatibleController.GetModelContextLength(configuration, null));
        var limits = OpenAiCompatibleController.GetModelTokenLimits(configuration, null);
        Assert.AreEqual(16384u, limits.MaxInputTokens);
        Assert.AreEqual(16384u, limits.MaxOutputTokens);
    }

    [TestMethod]
    public void GetModelTokenLimits_VllmProfile_CapsInputToRemainingContext()
    {
        var configuration = new ModelConfiguration(
            Guid.NewGuid(),
            "Qwen vLLM",
            null,
            "/models/qwen",
            false,
            1,
            BackendConfigurationJson.Serialize(
                "vllm.cuda12",
                new VllmLoadRequest(
                    "/models/qwen",
                    ConfigurationBackend.Vllm,
                    MaxModelLength: 131_072,
                    MaxInputTokens: 131_072,
                    MaxOutputTokens: 65_536)),
            default,
            default,
            ConfigurationBackend.Vllm,
            BackendVariantId: "vllm.cuda12");

        var tokenLimits = OpenAiCompatibleController.GetModelTokenLimits(configuration, null);

        Assert.AreEqual((uint?)65_536, tokenLimits.MaxInputTokens);
        Assert.AreEqual((uint?)65_536, tokenLimits.MaxOutputTokens);
    }

    [TestMethod]
    public void OpenAiModel_SerializesAllProviderCapabilities()
    {
        var model = new OpenAiModel(
            "/models/vision.gguf",
            "model",
            1,
            "esi-ai",
            "vision",
            new ModelCapabilities(ToolCalling: true, ImageInput: true, AgentMode: true, Thinking: true))
        {
            ContextLength = 131_072,
            MaxInputTokens = 65_536,
            MaxOutputTokens = 65_536
        };

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(model, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var capabilities = document.RootElement.GetProperty("capabilities");

        Assert.IsTrue(capabilities.GetProperty("toolCalling").GetBoolean());
        Assert.IsTrue(capabilities.GetProperty("imageInput").GetBoolean());
        Assert.IsTrue(capabilities.GetProperty("agentMode").GetBoolean());
        Assert.IsTrue(capabilities.GetProperty("thinking").GetBoolean());
        Assert.AreEqual(131_072u, document.RootElement.GetProperty("context_length").GetUInt32());
        Assert.AreEqual(65_536u, document.RootElement.GetProperty("max_input_tokens").GetUInt32());
        Assert.AreEqual(65_536u, document.RootElement.GetProperty("max_output_tokens").GetUInt32());
    }

    [TestMethod]
    public void InferenceTimeoutPolicy_WhenBackendDefaultExists_UsesThatBackendDefault()
    {
        using var document = JsonDocument.Parse("{\"name\":\"lookup\"}");
        var request = new OpenAiBackendChatRequest(
            "OpenVINO",
            "model",
            "/models/model",
            [new OpenAiChatMessage("user", "Hello")],
            [new ChatMessage("user", "Hello")],
            [new OpenAiToolDefinition("function", new OpenAiToolFunction("lookup", Parameters: document.RootElement.Clone()))],
            new ChatGenerationOptions());
        var policy = new InferenceTimeoutPolicy(Options.Create(new InferenceTimeoutOptions
        {
            Backends = new Dictionary<string, InferenceTimeoutBackendOptions>(StringComparer.OrdinalIgnoreCase)
            {
                ["OpenVINO"] = new() { BaseSeconds = 10, SecondsPerTool = 2, SecondsPerPrefillToken = .05 }
            }
        }));

        var decision = policy.Calculate(request);

        Assert.AreEqual("OpenVINO", decision.Backend);
        Assert.AreEqual(1, decision.ToolCount);
        Assert.IsTrue(decision.Timeout > TimeSpan.FromSeconds(12));
    }

    [TestMethod]
    public async Task InferenceTimeoutPolicy_WhenProfileOverrideExists_UsesProfileOverride()
    {
        var request = new OpenAiBackendChatRequest(
            "vLLM",
            "model",
            "/models/model",
            [new OpenAiChatMessage("user", "Hello")],
            [new ChatMessage("user", "Hello")],
            null!,
            new ChatGenerationOptions(),
            new InferenceTimeoutSettings("vLLM", BaseSeconds: 4, SecondsPerTool: 0, SecondsPerPrefillToken: 0));
        var policy = new InferenceTimeoutPolicy(Options.Create(new InferenceTimeoutOptions
        {
            Backends = new Dictionary<string, InferenceTimeoutBackendOptions>(StringComparer.OrdinalIgnoreCase)
            {
                ["vLLM"] = new() { BaseSeconds = 1000, SecondsPerTool = 1000, SecondsPerPrefillToken = 1000 }
            }
        }));

        var decision = await policy.CalculateAsync(request);

        Assert.AreEqual(TimeSpan.FromSeconds(4), decision.Timeout);
    }

    [TestMethod]
    public async Task CreateChatCompletion_WhenReasoningEffortIsUnsupported_ReturnsBadRequest()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);
        var request = new OpenAiChatRequest(
            null,
            new[] { new OpenAiChatMessage("user", "Hello") })
        {
            ReasoningEffort = "unsupported"
        };

        var result = await controller.CreateChatCompletion(request, CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
    }

    [TestMethod]
    public async Task CreateChatCompletion_WhenMessagesAreEmpty_ReturnsBadRequest()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);

        var result = await controller.CreateChatCompletion(
            new OpenAiChatRequest(null, Array.Empty<OpenAiChatMessage>()),
            CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
        Assert.IsTrue(controller.Response.Headers["X-Esi-Inference-Id"].ToString().StartsWith("req-", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CreateChatCompletion_WhenNoModelIsLoaded_ReturnsServiceUnavailable()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);

        var result = await controller.CreateChatCompletion(
            new OpenAiChatRequest(null, new[] { new OpenAiChatMessage("user", "Hello") }),
            CancellationToken.None);

        var statusCode = ((ObjectResult)result).StatusCode;
        Assert.AreEqual(StatusCodes.Status503ServiceUnavailable, statusCode);
    }

    [TestMethod]
    public async Task CreateChatCompletion_WhenCommonSamplingOptionsAreProvided_ReachesRuntime()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);
        var request = new OpenAiChatRequest(
            null,
            new[] { new OpenAiChatMessage("user", "Hello") })
        {
            TopK = 12,
            MinP = .05f,
            RepetitionPenalty = 1.1f,
            Seed = 42,
            Stop = ["END"]
        };

        var result = await controller.CreateChatCompletion(request, CancellationToken.None);

        Assert.AreEqual(StatusCodes.Status503ServiceUnavailable, ((ObjectResult)result).StatusCode);
    }

    [TestMethod]
    public async Task CreateChatCompletion_WhenLocalToolIsRequestedAndNoModelIsLoaded_ReturnsServiceUnavailable()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);
        var request = new OpenAiChatRequest(
            null,
            new[] { new OpenAiChatMessage("user", "Use a tool.") })
        {
            Tools = new[] { new OpenAiToolDefinition("function", new OpenAiToolFunction("lookup")) }
        };

        var result = await controller.CreateChatCompletion(request, CancellationToken.None);

        Assert.AreEqual(StatusCodes.Status503ServiceUnavailable, ((ObjectResult)result).StatusCode);
    }

    [TestMethod]
    public async Task CreateChatCompletion_WhenLocalContentIsMultimodalAndNoModelIsLoaded_ReturnsServiceUnavailable()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var controller = CreateController(runtime);
        using var document = JsonDocument.Parse("[{\"type\":\"text\",\"text\":\"Hello\"}]");
        var request = new OpenAiChatRequest(
            null,
            new[] { new OpenAiChatMessage("user", document.RootElement.Clone()) });

        var result = await controller.CreateChatCompletion(request, CancellationToken.None);

        Assert.AreEqual(StatusCodes.Status503ServiceUnavailable, ((ObjectResult)result).StatusCode);
    }

    [TestMethod]
    public void ParseMessage_WhenLocalImageDataUrlIsProvided_ReturnsDecodedImage()
    {
        var imageData = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var dataUrl = $"data:image/png;base64,{Convert.ToBase64String(imageData)}";
        using var document = JsonDocument.Parse($"[{{\"type\":\"text\",\"text\":\"Describe\"}},{{\"type\":\"image_url\",\"image_url\":{{\"url\":\"{dataUrl}\"}}}}]");

        var message = OpenAiCompatibleBackendMiddleware.ParseMessage(new OpenAiChatMessage("user", document.RootElement.Clone()));

        Assert.AreEqual("Describe", message.Content);
        Assert.IsNotNull(message.Images);
        Assert.AreEqual("image/png", message.Images[0].MediaType);
        CollectionAssert.AreEqual(imageData, message.Images[0].Data);
    }

    [TestMethod]
    public void MultimodalChat_WhenPictureFileIsProvided_PreservesOrderedImageContent()
    {
        var imageData = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "test-chat-with-picture.png"));
        var dataUrl = $"data:image/png;base64,{Convert.ToBase64String(imageData)}";
        using var document = JsonDocument.Parse($"[{{\"type\":\"text\",\"text\":\"Describe the image\"}},{{\"type\":\"image_url\",\"image_url\":{{\"url\":\"{dataUrl}\"}}}}]");

        var message = OpenAiCompatibleBackendMiddleware.ParseMessage(new OpenAiChatMessage("user", document.RootElement.Clone()));

        Assert.AreEqual("Describe the image", message.Content);
        Assert.IsNotNull(message.Images);
        Assert.AreEqual(1, message.Images.Count);
        Assert.AreEqual("image/png", message.Images[0].MediaType);
        CollectionAssert.AreEqual(imageData, message.Images[0].Data);
        CollectionAssert.AreEqual(
            new[] { new ChatMessageContentPart(Text: "Describe the image"), new ChatMessageContentPart(ImageIndex: 0) },
            message.ContentParts!.ToArray());
    }

    [TestMethod]
    [TestCategory("OpenVINO.Integration")]
    public async Task OpenAiCompatibleApi_WhenPictureIsProvided_DescribesVisibleTools()
    {
        var apiUrl = Environment.GetEnvironmentVariable("ESI_STUDIO_API_URL");
        if (string.IsNullOrWhiteSpace(apiUrl))
        {
            Assert.Inconclusive("Set ESI_STUDIO_API_URL to run the model-backed OpenVINO integration test.");
        }

        using var client = new HttpClient
        {
            BaseAddress = new Uri(apiUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromMinutes(5)
        };

        using var modelsResponse = await client.GetAsync("v1/models");
        var modelsJson = await modelsResponse.Content.ReadAsStringAsync();
        Assert.IsTrue(modelsResponse.IsSuccessStatusCode, modelsJson);
        using var modelsDocument = JsonDocument.Parse(modelsJson);
        var model = modelsDocument.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .FirstOrDefault(item =>
                item.GetProperty("loaded").GetBoolean() &&
                item.GetProperty("capabilities").GetProperty("imageInput").GetBoolean());
        Assert.IsTrue(model.ValueKind is not JsonValueKind.Undefined, "No loaded image-capable model was reported by the Studio WebAPI.");

        var imageData = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "test-chat-with-picture.png"));
        var dataUrl = $"data:image/png;base64,{Convert.ToBase64String(imageData)}";
        var request = new
        {
            model = model.GetProperty("id").GetString(),
            messages = new[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = "Lies die vier sichtbaren Logo-Beschriftungen im Bild von links nach rechts und nenne ihre Namen exakt." },
                        new { type = "image_url", image_url = new { url = dataUrl } }
                    }
                }
            },
            stream = false,
            max_tokens = 512,
            temperature = 0
        };

        using var requestContent = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("v1/chat/completions", requestContent);
        var responseJson = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(response.IsSuccessStatusCode, responseJson);
        using var responseDocument = JsonDocument.Parse(responseJson);
        var answer = responseDocument.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();

        Assert.IsFalse(string.IsNullOrWhiteSpace(answer), responseJson);
        Assert.IsFalse(answer.Contains("UNKNOWN_EXCEPTION", StringComparison.OrdinalIgnoreCase), responseJson);
    }

    [TestMethod]
    public void ParseMessage_WhenContentIsJsonStringElement_ReturnsText()
    {
        using var document = JsonDocument.Parse("\"Describe this image\"");

        var message = OpenAiCompatibleBackendMiddleware.ParseMessage(new OpenAiChatMessage("user", document.RootElement.Clone()));

        Assert.AreEqual("Describe this image", message.Content);
        Assert.IsNull(message.Images);
    }

    [TestMethod]
    public void ParseMessage_WhenRemoteImageUrlIsProvided_ThrowsArgumentException()
    {
        using var document = JsonDocument.Parse("[{\"type\":\"image_url\",\"image_url\":{\"url\":\"https://example.com/image.png\"}}]");

        Assert.Throws<ArgumentException>(() => OpenAiCompatibleBackendMiddleware.ParseMessage(new OpenAiChatMessage("user", document.RootElement.Clone())));
    }

    [TestMethod]
    public void Prepare_WhenVllmRequestsJsonObject_MapsObjectSchema()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler());
        var status = new ModelLoadStatus("/models/model", "vLLM", 0, 4096, 0, 0, [], null, string.Empty, new Dictionary<string, float>(), true, []);
        using var responseFormat = JsonDocument.Parse("""{"type":"json_object"}""");
        var request = new OpenAiChatRequest(null, [new OpenAiChatMessage("user", "Return JSON.")])
        {
            ResponseFormat = responseFormat.RootElement.Clone()
        };

        var normalized = middleware.Prepare(request, status);

        Assert.AreEqual("""{"type":"object"}""", normalized.Options.StructuredOutputJsonSchema);
    }

    [TestMethod]
    public void Prepare_WhenVllmRequestsJsonSchema_MapsConstrainedSchema()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler());
        var status = new ModelLoadStatus("/models/model", "vLLM", 0, 4096, 0, 0, [], null, string.Empty, new Dictionary<string, float>(), true, []);
        using var responseFormat = JsonDocument.Parse(
            """{"type":"json_schema","json_schema":{"name":"rewrite","strict":true,"schema":{"type":"object","properties":{"language":{"type":"string"},"text":{"type":"string"}},"required":["language","text"],"additionalProperties":false}}}""");
        var request = new OpenAiChatRequest(null, [new OpenAiChatMessage("user", "Return the rewrite.")])
        {
            ResponseFormat = responseFormat.RootElement.Clone()
        };

        var normalized = middleware.Prepare(request, status);
        using var schema = JsonDocument.Parse(normalized.Options.StructuredOutputJsonSchema!);

        Assert.AreEqual("object", schema.RootElement.GetProperty("type").GetString());
        CollectionAssert.AreEqual(
            new[] { "language", "text" },
            schema.RootElement.GetProperty("required").EnumerateArray()
                .Select(property => property.GetString())
                .ToArray());
        Assert.IsFalse(schema.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [TestMethod]
    public void Prepare_WhenVllmRequestsJsonSchemaWithoutObjectSchema_ThrowsArgumentException()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler());
        var status = new ModelLoadStatus("/models/model", "vLLM", 0, 4096, 0, 0, [], null, string.Empty, new Dictionary<string, float>(), true, []);
        using var responseFormat = JsonDocument.Parse(
            """{"type":"json_schema","json_schema":{"name":"rewrite","strict":true,"schema":"object"}}""");
        var request = new OpenAiChatRequest(null, [new OpenAiChatMessage("user", "Return the rewrite.")])
        {
            ResponseFormat = responseFormat.RootElement.Clone()
        };

        var exception = Assert.ThrowsExactly<ArgumentException>(() => middleware.Prepare(request, status));

        StringAssert.Contains(exception.Message, "json_schema");
    }

    [TestMethod]
    public void Prepare_WhenNonVllmBackendRequestsJsonObject_ThrowsArgumentException()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler());
        var status = new ModelLoadStatus("/models/model", "OpenVINO", 0, 4096, 0, 0, [], null, string.Empty, new Dictionary<string, float>(), true, []);
        using var responseFormat = JsonDocument.Parse("""{"type":"json_object"}""");
        var request = new OpenAiChatRequest(null, [new OpenAiChatMessage("user", "Return JSON.")])
        {
            ResponseFormat = responseFormat.RootElement.Clone()
        };

        var exception = Assert.Throws<ArgumentException>(() => middleware.Prepare(request, status));

        Assert.Contains("supported only by vLLM", exception.Message);
    }

    [TestMethod]
    public void Prepare_WhenToolsAreProvided_PreservesStructuredToolsWithoutPromptInjection()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler());
        var status = new ModelLoadStatus("/models/model.gguf", "OpenVINO", 0, 4096, 0, 0, [], null, string.Empty, new Dictionary<string, float>(), true, []);
        var request = new OpenAiChatRequest(null, [new OpenAiChatMessage("user", "Use lookup.")])
        {
            Tools = [new OpenAiToolDefinition("function", new OpenAiToolFunction("lookup", "Looks up a value."))]
        };

        var normalized = middleware.Prepare(request, status);

        Assert.AreEqual("Use lookup.", normalized.StructuredMessages[0].Content?.ToString());
        Assert.AreEqual("Use lookup.", normalized.Messages[0].Content);
        Assert.AreEqual("lookup", normalized.Tools![0].Function.Name);
    }

    [TestMethod]
    public void Prepare_WhenLoadedModelHasVariant_PreservesVariantIdentity()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler());
        var status = new ModelLoadStatus("/models/model.gguf", "CUDA", 0, 4096, 0, 0, [], null, string.Empty,
            new Dictionary<string, float>(), true, [], "llama.cuda12");
        var request = new OpenAiChatRequest(null, [new OpenAiChatMessage("user", "Hi")]);

        var normalized = middleware.Prepare(request, status);

        Assert.AreEqual("llama.cuda12", normalized.BackendVariantId);
    }

    [TestMethod]
    public void Prepare_WhenManyToolsAreProvided_PreservesEveryToolDefinition()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler());
        var status = new ModelLoadStatus("/models/model.gguf", "vLLM", 0, 4096, 0, 0, [], null, string.Empty, new Dictionary<string, float>(), true, []);
        var tools = Enumerable.Range(1, 89)
            .Select(index => new OpenAiToolDefinition(
                "function",
                new OpenAiToolFunction($"lookup_{index}", $"Looks up value {index}.")))
            .ToArray();
        var request = new OpenAiChatRequest(null, [new OpenAiChatMessage("user", "Use a lookup.")])
        {
            Tools = tools
        };

        var normalized = middleware.Prepare(request, status);

        Assert.IsNotNull(normalized.Tools);
        Assert.AreEqual(89, normalized.Tools.Count);
        CollectionAssert.AreEqual(
            tools.Select(tool => tool.Function.Name).ToArray(),
            normalized.Tools.Select(tool => tool.Function.Name).ToArray());
    }

    [TestMethod]
    public void Prepare_WhenOpenVinoReceivesManyTools_PreservesAllToolDefinitions()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler());
        var status = new ModelLoadStatus("/models/model.gguf", "OpenVINO", 0, 4096, 0, 0, [], null, string.Empty, new Dictionary<string, float>(), true, []);
        var tools = Enumerable.Range(1, 89)
            .Select(index => new OpenAiToolDefinition(
                "function",
                new OpenAiToolFunction($"lookup_{index}", $"Looks up value {index}.")))
            .ToArray();
        var request = new OpenAiChatRequest(null, [new OpenAiChatMessage("user", "Use a lookup.")])
        {
            Tools = tools
        };

        var normalized = middleware.Prepare(request, status);

        Assert.IsNotNull(normalized.Tools);
        Assert.AreEqual(89, normalized.Tools.Count);
        Assert.AreEqual("lookup_1", normalized.Tools[0].Function.Name);
        Assert.AreEqual("lookup_89", normalized.Tools[^1].Function.Name);
    }

    [TestMethod]
    public void Prepare_WhenOpenVinoRequestsHugeOutput_PreservesRequestedOutputLimit()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler());
        var status = new ModelLoadStatus("/models/model.gguf", "OpenVINO", 0, 4096, 0, 0, [], null, string.Empty, new Dictionary<string, float>(), true, []);
        var request = new OpenAiChatRequest(null, [new OpenAiChatMessage("user", "Reply briefly.")])
        {
            MaxTokens = 65536
        };

        var normalized = middleware.Prepare(request, status);

        Assert.AreEqual(65536, normalized.Options.MaxTokens);
    }

    [TestMethod]
    public void Prepare_WhenLlamaContainerReceivesTools_PreservesToolDefinitions()
    {
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler());
        var status = new ModelLoadStatus("/models/model.gguf", "Vulkan", 0, 4096, 0, 0, [], null, string.Empty, new Dictionary<string, float>(), true, []);
        var request = new OpenAiChatRequest(null, [new OpenAiChatMessage("user", "Use lookup.")])
        {
            Tools = [new OpenAiToolDefinition("function", new OpenAiToolFunction("lookup"))]
        };

        var normalized = middleware.Prepare(request, status);

        Assert.AreEqual("lookup", normalized.Tools!.Single().Function.Name);
    }

    [TestMethod]
    public void Prepare_WhenOpenVinoToolsAndSamplingAreProvided_PreservesOpenAiOptions()
    {
        using var toolParameters = JsonDocument.Parse("{\"type\":\"object\"}");
        using var toolChoice = JsonDocument.Parse("{\"type\":\"function\",\"function\":{\"name\":\"lookup\"}}");
        var tool = new OpenAiToolDefinition(
            "function",
            new OpenAiToolFunction("lookup", Parameters: toolParameters.RootElement.Clone()));
        var request = new OpenAiChatRequest("model", [new OpenAiChatMessage("user", "Use lookup.")])
        {
            Temperature = 0,
            Tools = [tool],
            ToolChoice = toolChoice.RootElement.Clone()
        };
        var status = new ModelLoadStatus(
            "/models/model",
            "OpenVINO",
            0,
            0,
            0,
            1,
            [],
            null,
            string.Empty,
            new Dictionary<string, float>(),
            true,
            [],
            "openvino");
        using var runtime = new ModelRuntime(new BackendRuntimeResolver([]));
        using var scheduler = new InferenceScheduler();
        var middleware = new OpenAiCompatibleBackendMiddleware(runtime, scheduler);

        var prepared = middleware.Prepare(request, status);

        Assert.AreEqual(0f, prepared.Options.Temperature);
        Assert.AreEqual(1, prepared.Tools!.Count);
        Assert.AreEqual("lookup", prepared.Tools[0].Function.Name);
        Assert.AreEqual("lookup", prepared.Options.ToolChoice!.Value.GetProperty("function").GetProperty("name").GetString());
    }

    private static OpenAiCompatibleController CreateController(
        ModelRuntime runtime,
        ILocalModelCatalog? catalog = null,
        DataService? dataService = null)
    {
        var controller = new OpenAiCompatibleController(
            runtime,
            catalog ?? new EmptyLocalModelCatalog(),
            new OpenAiCompatibleBackendMiddleware(runtime, new InferenceScheduler()),
            dataService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
        return controller;
    }

    private sealed class EmptyLocalModelCatalog : ILocalModelCatalog
    {
        public Task<IReadOnlyList<LocalModelInfo>> ScanLocalModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LocalModelInfo>>([]);
    }

    private sealed class TestLocalModelCatalog(IReadOnlyList<LocalModelInfo> models) : ILocalModelCatalog
    {
        public Task<IReadOnlyList<LocalModelInfo>> ScanLocalModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(models);
    }

    private sealed class CanceledLocalModelCatalog : ILocalModelCatalog
    {
        public Task<IReadOnlyList<LocalModelInfo>> ScanLocalModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromCanceled<IReadOnlyList<LocalModelInfo>>(cancellationToken);
    }

    private sealed class UnexpectedlyCanceledLocalModelCatalog : ILocalModelCatalog
    {
        public Task<IReadOnlyList<LocalModelInfo>> ScanLocalModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<IReadOnlyList<LocalModelInfo>>(new OperationCanceledException());
    }

    private sealed class TestDbContextFactory(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);

        public Task<ApplicationDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ApplicationDbContext(options));
    }

}