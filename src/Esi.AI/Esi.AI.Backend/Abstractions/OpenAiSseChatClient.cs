using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Esi.AI.Models;

namespace Esi.AI.Backend.Abstractions;

/// <summary>Calls an OpenAI-compatible SSE chat endpoint and returns normalized generation data.</summary>
public static class OpenAiSseChatClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Generates one streamed OpenAI chat completion.</summary>
    public static async Task<GenerationResult> GenerateAsync(
        HttpClient httpClient,
        Uri endpoint,
        OpenAiBackendChatRequest request,
        Func<string, Task>? onToken = null,
        CancellationToken cancellationToken = default,
        string? apiKey = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(request);
        if (request.StructuredMessages.Count == 0)
            throw new ArgumentException("At least one chat message is required.", nameof(request));

        var chatRequest = new OpenAiChatRequest(request.Model, request.StructuredMessages, true)
        {
            MaxTokens = request.Options.MaxTokens,
            Temperature = request.Options.Temperature,
            TopP = request.Options.TopP,
            TopK = request.Options.TopK,
            MinP = request.Options.MinP,
            RepetitionPenalty = request.Options.RepetitionPenalty,
            FrequencyPenalty = request.Options.FrequencyPenalty,
            PresencePenalty = request.Options.PresencePenalty,
            Seed = request.Options.Seed,
            Stop = request.Options.StopSequences,
            Tools = request.Tools,
            ToolChoice = request.Options.ToolChoice,
            ReasoningEffort = NormalizeReasoningEffort(request.Options.ReasoningEffort),
            ResponseFormat = string.IsNullOrWhiteSpace(request.Options.StructuredOutputJsonSchema)
                ? null
                : JsonSerializer.SerializeToElement(new
                {
                    type = "json_schema",
                    json_schema = new
                    {
                        name = "esi_ai_response",
                        schema = JsonDocument.Parse(request.Options.StructuredOutputJsonSchema).RootElement
                    }
                }),
            StreamOptions = new OpenAiStreamOptions(true)
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(chatRequest, options: JsonOptions)
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var response = await httpClient.SendAsync(
            message,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException(
                $"OpenAI backend '{endpoint.Host}' returned {(int)response.StatusCode}: {error}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var text = new StringBuilder();
        var stopwatch = Stopwatch.StartNew();
        double? firstTokenMs = null;
        var tokenCount = 0;
        var promptTokenCount = 0;
        var tokensPerSecond = 0d;
        var finishReason = "stop";
        var toolCalls = new List<OpenAiToolCall>();
        var isReasoning = false;
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;
            var data = line[5..].Trim();
            if (data.Length == 0 || data == "[DONE]")
                continue;

            using var chunk = JsonDocument.Parse(data);
            var root = chunk.RootElement;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                promptTokenCount = Math.Max(promptTokenCount, ReadInt32(usage, "prompt_tokens"));
                tokenCount = Math.Max(tokenCount, ReadInt32(usage, "completion_tokens"));
                tokensPerSecond = ReadDouble(usage, "tokens_per_second") ?? tokensPerSecond;
            }
            if (!root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
                continue;

            var choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String)
                finishReason = finish.GetString() ?? finishReason;
            if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
                continue;
            if (delta.TryGetProperty("reasoning_content", out var reasoningContent) &&
                reasoningContent.ValueKind == JsonValueKind.String)
            {
                var value = reasoningContent.GetString();
                if (!string.IsNullOrEmpty(value))
                {
                    firstTokenMs ??= stopwatch.Elapsed.TotalMilliseconds;
                    if (!isReasoning)
                    {
                        isReasoning = true;
                        text.Append("<think>");
                        if (onToken is not null)
                            await onToken("<think>").ConfigureAwait(false);
                    }

                    text.Append(value);
                    if (onToken is not null)
                        await onToken(value).ConfigureAwait(false);
                }
            }
            if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
            {
                var value = content.GetString();
                if (!string.IsNullOrEmpty(value))
                {
                    firstTokenMs ??= stopwatch.Elapsed.TotalMilliseconds;
                    if (isReasoning)
                    {
                        isReasoning = false;
                        text.Append("</think>");
                        if (onToken is not null)
                            await onToken("</think>").ConfigureAwait(false);
                    }

                    text.Append(value);
                    if (onToken is not null)
                        await onToken(value).ConfigureAwait(false);
                }
            }
            if (delta.TryGetProperty("tool_calls", out var toolCallElements) &&
                toolCallElements.ValueKind == JsonValueKind.Array)
            {
                foreach (var toolCallElement in toolCallElements.EnumerateArray())
                {
                    var parsed = JsonSerializer.Deserialize<OpenAiToolCall>(toolCallElement.GetRawText(), JsonOptions);
                    if (parsed is not null)
                        toolCalls.Add(parsed);
                }
            }
        }

        if (isReasoning)
        {
            text.Append("</think>");
            if (onToken is not null)
                await onToken("</think>").ConfigureAwait(false);
        }
        stopwatch.Stop();
        if (text.Length == 0 && toolCalls.Count == 0)
            throw new InvalidOperationException("The OpenAI backend returned an empty answer.");
        if (tokenCount <= 0)
            tokenCount = Math.Max(1, (text.Length + 3) / 4);
        double? decodeDurationMs = firstTokenMs is double firstToken
            ? Math.Max(0, stopwatch.Elapsed.TotalMilliseconds - firstToken)
            : stopwatch.Elapsed.TotalMilliseconds;
        if (tokensPerSecond <= 0 && tokenCount > 0 && decodeDurationMs is > 0)
            tokensPerSecond = tokenCount / (decodeDurationMs.Value / 1000d);
        return new GenerationResult(
            text.ToString(),
            tokenCount,
            stopwatch.Elapsed,
            tokensPerSecond,
            promptTokenCount,
            toolCalls.Count > 0 ? "tool_calls" : finishReason,
            toolCalls.Count == 0 ? null : toolCalls,
            firstTokenMs,
            firstTokenMs,
            decodeDurationMs);
    }

    private static int ReadInt32(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.TryGetInt32(out var result) ? result : 0;

    private static double? ReadDouble(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.TryGetDouble(out var result) ? result : null;

    private static string? NormalizeReasoningEffort(string? reasoningEffort) =>
        string.Equals(reasoningEffort, "none", StringComparison.OrdinalIgnoreCase)
            ? null
            : reasoningEffort;
}
