using System.Net.Http.Headers;
using System.Net.Http.Json;
using Esi.AI.Models;
using Esi.AI.Studio.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Tests;

[TestClass]
public sealed class OpenAiBackendBridgeRequestTests
{
    [TestMethod]
    public async Task Bridge_UsesAgentMessagesAndToolDefinitionsFromRequest()
    {
        OpenAiBackendChatRequest? executed = null;
        var bridge = new OpenAiBackendBridgeServer();
        await bridge.StartAsync(CancellationToken.None);
        using var session = bridge.OpenSession(
            new OpenAiBackendChatRequest(
                "Llama",
                "avatar-model",
                "/models/avatar-model.gguf",
                [],
                [],
                null,
                new ChatGenerationOptions()),
            (request, _, _) =>
            {
                executed = request;
                return Task.FromResult(
                    new GenerationResult(
                        "done",
                        1,
                        TimeSpan.FromMilliseconds(1),
                        1));
            },
            CancellationToken.None);

        try
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", session.Token);
            var response = await client.PostAsJsonAsync(
                new Uri(
                    $"{bridge.Endpoint.AbsoluteUri.TrimEnd('/')}/chat/completions",
                    UriKind.Absolute),
                new OpenAiChatRequest(
                    "avatar-model",
                    [
                        new OpenAiChatMessage("system", "Reception agent"),
                        new OpenAiChatMessage("user", "Confirm my appointment")
                    ],
                    false)
                {
                    Tools =
                    [
                        new OpenAiToolDefinition(
                            "function",
                            new OpenAiToolFunction(
                                "appointment.confirm",
                                "Confirm one appointment",
                                System.Text.Json.JsonDocument.Parse(
                                    """{"type":"object","properties":{}}""").RootElement))
                    ]
                });

            response.EnsureSuccessStatusCode();
            await session.GetCompletionAsync(CancellationToken.None);

            Assert.IsNotNull(executed);
            Assert.AreEqual(2, executed.Messages.Count);
            Assert.AreEqual(
                "Confirm my appointment",
                executed.Messages[^1].Content);
            Assert.AreEqual(1, executed.Tools?.Count);
            Assert.AreEqual(
                "appointment.confirm",
                executed.Tools?[0].Function.Name);
        }
        finally
        {
            await bridge.StopAsync(CancellationToken.None);
            await bridge.DisposeAsync();
        }
    }
}
