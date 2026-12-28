using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Esi.AI.Backend.Abstractions;
using Esi.AI.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Tests;

[TestClass]
public sealed class OpenAiSseMetricsTests
{
    [TestMethod]
    public async Task GenerateAsync_WhenUsageOmitsServerRate_CalculatesChatTimingMetrics()
    {
        using var client = new HttpClient(new FakeSseHandler());
        var request = new OpenAiBackendChatRequest(
            "test",
            "test-model",
            "/models/test",
            [new OpenAiChatMessage("user", "Hello")],
            [new ChatMessage("user", "Hello")],
            null,
            new ChatGenerationOptions(MaxTokens: 64));

        var result = await OpenAiSseChatClient.GenerateAsync(
            client,
            new Uri("http://127.0.0.1/v1/chat/completions"),
            request);

        Assert.AreEqual("Hello!", result.Text);
        Assert.AreEqual(8, result.TokenCount);
        Assert.AreEqual(4, result.PromptTokenCount);
        Assert.IsNotNull(result.TimeToFirstTokenMs);
        Assert.IsNotNull(result.PrefillDurationMs);
        Assert.IsNotNull(result.DecodeDurationMs);
        Assert.IsTrue(result.DecodeDurationMs > 0);
        Assert.IsTrue(result.TokensPerSecond > 0);
    }

    [TestMethod]
    public async Task GenerateAsync_WhenUsageOmitsTokenCount_EstimatesNonZeroMetrics()
    {
        using var client = new HttpClient(new NoUsageSseHandler());
        var request = new OpenAiBackendChatRequest(
            "test",
            "test-model",
            "/models/test",
            [new OpenAiChatMessage("user", "Hello")],
            [new ChatMessage("user", "Hello")],
            null,
            new ChatGenerationOptions(MaxTokens: 64));

        var result = await OpenAiSseChatClient.GenerateAsync(
            client,
            new Uri("http://127.0.0.1/v1/chat/completions"),
            request);

        Assert.IsTrue(result.TokenCount > 0);
        Assert.IsNotNull(result.DecodeDurationMs);
        Assert.IsTrue(result.DecodeDurationMs > 0);
        Assert.IsTrue(result.TokensPerSecond > 0);
    }

    [TestMethod]
    public async Task GenerateAsync_WhenBackendReturnsReasoningOnly_PreservesReasoningAndUsage()
    {
        using var client = new HttpClient(new ReasoningSseHandler());
        var request = new OpenAiBackendChatRequest(
            "test",
            "test-model",
            "/models/test",
            [new OpenAiChatMessage("user", "Hello")],
            [new ChatMessage("user", "Hello")],
            null,
            new ChatGenerationOptions(MaxTokens: 64));

        var result = await OpenAiSseChatClient.GenerateAsync(
            client,
            new Uri("http://127.0.0.1/v1/chat/completions"),
            request);

        Assert.AreEqual("<think>reasoning</think>", result.Text);
        Assert.AreEqual(8, result.TokenCount);
        Assert.AreEqual("length", result.FinishReason);
    }

    private sealed class NoUsageSseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            const string stream =
                "data: {\"choices\":[{\"delta\":{\"content\":\"Hello!\"},\"finish_reason\":null}]}\n\n" +
                "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
                "data: [DONE]\n\n";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(stream, Encoding.UTF8, "text/event-stream")
            });
        }
    }

    private sealed class FakeSseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new DelayedSseContent()
            });
    }

    private sealed class DelayedSseContent : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await WriteAsync(stream, "data: {\"choices\":[{\"delta\":{\"content\":\"Hello!\"},\"finish_reason\":null}]}\n\n");
            await Task.Delay(25);
            await WriteAsync(
                stream,
                "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":4,\"completion_tokens\":8}}\n\n");
            await WriteAsync(stream, "data: [DONE]\n\n");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }

        private static async Task WriteAsync(Stream stream, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }
    }

    private sealed class ReasoningSseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            const string stream =
                "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"reasoning\"},\"finish_reason\":null}]}\n\n" +
                "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"length\"}],\"usage\":{\"prompt_tokens\":4,\"completion_tokens\":8}}\n\n" +
                "data: [DONE]\n\n";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(stream, Encoding.UTF8, "text/event-stream")
            });
        }
    }
}
