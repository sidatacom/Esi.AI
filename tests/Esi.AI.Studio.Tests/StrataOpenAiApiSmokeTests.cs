using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class StrataOpenAiApiSmokeTests
{
    [TestMethod]
    [TestCategory("HardwareIntegration")]
    [Timeout(600_000)]
    public async Task ChatCompletions_At256KContext_MeetsConfiguredSpeedTarget()
    {
        var baseAddress = Environment.GetEnvironmentVariable("STRATA_OPENAI_API_BASE_URL");
        if (string.IsNullOrWhiteSpace(baseAddress))
            Assert.Inconclusive("Set STRATA_OPENAI_API_BASE_URL to an already-running Strata OpenAI API.");
        var backendName = Environment.GetEnvironmentVariable("STRATA_BACKEND") ?? "unspecified";
        var minimumRate = 80d;
        var minimumRateText = Environment.GetEnvironmentVariable("STRATA_MIN_TOKENS_PER_SECOND");
        if (!string.IsNullOrWhiteSpace(minimumRateText) &&
            (!double.TryParse(minimumRateText, NumberStyles.Float, CultureInfo.InvariantCulture, out minimumRate) || minimumRate <= 0))
        {
            Assert.Fail("STRATA_MIN_TOKENS_PER_SECOND must be a positive number.");
        }

        using var httpClient = new HttpClient
        {
            BaseAddress = new Uri($"{baseAddress.TrimEnd('/')}/", UriKind.Absolute),
            Timeout = Timeout.InfiniteTimeSpan
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var cancellationToken = timeout.Token;
        var apiKey = Environment.GetEnvironmentVariable("STRATA_OPENAI_API_KEY");
        if (!string.IsNullOrWhiteSpace(apiKey))
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var modelsResponse = await httpClient.GetAsync("models", cancellationToken);
        var modelsPayload = await modelsResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.IsTrue(modelsResponse.IsSuccessStatusCode, $"The Strata /models request failed: {modelsPayload}");

        using var modelsDocument = JsonDocument.Parse(modelsPayload);
        var models = modelsDocument.RootElement.GetProperty("data");
        Assert.IsTrue(models.GetArrayLength() > 0, "The Strata OpenAI API returned no models.");
        var model = models[0];
        var contextLength = model.TryGetProperty("context_length", out var context)
            ? context.GetInt32()
            : model.GetProperty("max_context_length").GetInt32();
        Assert.AreEqual(262144, contextLength, "The test requires a 256K context configuration.");

        var modelId = model.GetProperty("id").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(modelId), "The Strata model ID was empty.");
        var requestPayload = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
        {
            ["model"] = modelId,
            ["messages"] = new[]
            {
                new Dictionary<string, string>
                {
                    ["role"] = "user",
                    ["content"] = "Write a detailed explanation of reliable software testing. Continue until the output limit; do not conclude early."
                }
            },
            ["max_tokens"] = 512,
            ["temperature"] = 0.2,
            ["reasoning_effort"] = "off",
            ["stream"] = true,
            ["stream_options"] = new Dictionary<string, bool> { ["include_usage"] = true }
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new ByteArrayContent(requestPayload)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var stopwatch = Stopwatch.StartNew();
        using var response = await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        Assert.IsTrue(
            response.IsSuccessStatusCode,
            $"The Strata OpenAI chat request failed: {await response.Content.ReadAsStringAsync(cancellationToken)}");

        await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(responseStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        string? apiError = null;
        var completionTokens = 0;
        double? tokensPerSecond = null;
        var responseCharacters = 0;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            var payload = line[5..].Trim();
            if (payload.Length == 0 || payload == "[DONE]")
                continue;

            using var chunk = JsonDocument.Parse(payload);
            var root = chunk.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                apiError = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message)
                    ? message.GetString()
                    : error.ValueKind == JsonValueKind.String
                        ? error.GetString()
                        : error.ToString();
                break;
            }

            if (root.TryGetProperty("usage", out var usage))
            {
                if (usage.TryGetProperty("completion_tokens", out var tokenCount))
                    completionTokens = tokenCount.GetInt32();
                if (usage.TryGetProperty("tokens_per_second", out var rate) && rate.TryGetDouble(out var reportedRate))
                    tokensPerSecond = reportedRate;
            }
            if (root.TryGetProperty("timings", out var timings) &&
                timings.ValueKind == JsonValueKind.Object &&
                timings.TryGetProperty("predicted_per_second", out var predictedRate) &&
                predictedRate.TryGetDouble(out var measuredDecodeRate))
                tokensPerSecond = measuredDecodeRate;

            if (root.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("delta", out var delta))
            {
                if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                    responseCharacters += content.GetString()?.Length ?? 0;
            }
        }
        stopwatch.Stop();

        Assert.IsNull(apiError, $"The Strata OpenAI stream reported an engine error: {apiError}");
        Assert.IsTrue(responseCharacters > 0, "The Strata OpenAI stream returned no answer text.");
        Assert.IsTrue(completionTokens >= 128, "The test needs enough generated tokens for a useful speed measurement.");
        var wallRate = completionTokens / stopwatch.Elapsed.TotalSeconds;
        var measuredRate = tokensPerSecond ?? wallRate;
        var rateSource = tokensPerSecond.HasValue ? "Strata decode timing" : "end-to-end wall rate";
        TestContext.WriteLine($"Backend: {backendName}; context: {contextLength}; target: {minimumRate:F1} tok/s; completion tokens: {completionTokens}; measured: {measuredRate:F1} tok/s ({rateSource}); wall: {wallRate:F1} tok/s.");
        Assert.IsTrue(measuredRate >= minimumRate, $"Expected at least {minimumRate:F1} tok/s on {backendName}, received {measuredRate:F1} tok/s.");
    }

    public TestContext TestContext { get; set; }
}
