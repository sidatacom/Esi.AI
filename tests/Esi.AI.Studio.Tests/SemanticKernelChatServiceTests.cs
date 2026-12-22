using System.Net;
using Esi.AI.Models;
using Esi.AI.Studio.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class SemanticKernelChatServiceTests
{
    [TestMethod]
    public async Task GenerateAsync_OpenAiBridgeExecution_StreamsBackendDeltasAndReturnsExactResult()
    {
        await using var bridge = new OpenAiBackendBridgeServer();
        await bridge.StartAsync(CancellationToken.None);
        var service = new SemanticKernelChatService(bridge);
        var request = CreateRequest();
        var expected = new GenerationResult(
            "Hello world",
            2,
            TimeSpan.Zero,
            80,
            3,
            "stop",
            TimeToFirstTokenMs: 12,
            PrefillDurationMs: 4,
            DecodeDurationMs: 25);
        var deltas = new List<string>();

        var result = await service.GenerateAsync(
            request,
            async (_, onToken, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (onToken is not null)
                {
                    await onToken("Hello ");
                    await onToken("world");
                }
                return expected;
            },
            delta =>
            {
                deltas.Add(delta);
                return Task.CompletedTask;
            });

        Assert.AreSame(expected, result);
        Assert.AreEqual("Hello world", string.Concat(deltas));
    }

    [TestMethod]
    public async Task GenerateAsync_BackendExecutionFails_PropagatesFailure()
    {
        await using var bridge = new OpenAiBackendBridgeServer();
        await bridge.StartAsync(CancellationToken.None);
        var service = new SemanticKernelChatService(bridge);
        var request = CreateRequest();
        var expected = new InvalidOperationException("native backend failed");

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            service.GenerateAsync(
                request,
                (_, _, _) => Task.FromException<GenerationResult>(expected)));
    }

    [TestMethod]
    public async Task OpenAiBridge_WithoutSessionCredential_RejectsRequest()
    {
        await using var bridge = new OpenAiBackendBridgeServer();
        await bridge.StartAsync(CancellationToken.None);
        using var client = new HttpClient { BaseAddress = bridge.Endpoint };

        using var response = await client.GetAsync("/v1/models");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static OpenAiBackendChatRequest CreateRequest() => new(
        "Strata",
        "test-model",
        "/models/test.strata",
        [new OpenAiChatMessage("user", "Say hello.")],
        [new ChatMessage("user", "Say hello.")],
        null,
        new ChatGenerationOptions(MaxTokens: 16),
        BackendVariantId: "strata.intel");
}
