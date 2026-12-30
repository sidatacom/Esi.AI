using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Esi.AI.Models;
using Microsoft.Extensions.Hosting;

namespace Esi.AI.Studio.Services;

/// <summary>Defines the normalized generation operation exposed through the internal OpenAI bridge.</summary>
/// <param name="Request">The normalized request that the active backend receives.</param>
/// <param name="OnDelta">The optional server-generated stream callback.</param>
/// <param name="CancellationToken">The cancellation token supplied by the OpenAI client.</param>
public delegate Task<GenerationResult> OpenAiBackendExecution(
    OpenAiBackendChatRequest Request,
    Func<string, Task>? OnDelta,
    CancellationToken CancellationToken);

/// <summary>Hosts the loopback-only OpenAI endpoint used by Semantic Kernel to reach local runtimes.</summary>
public sealed class OpenAiBackendBridgeServer : IHostedService, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, BridgeSession> sessions = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource stopping = new();
    private HttpListener? listener;
    private Task? serveTask;
    private int disposed;

    /// <summary>Gets the internal OpenAI v1 endpoint used by local clients.</summary>
    public Uri Endpoint { get; private set; } = new("http://127.0.0.1:1/v1");

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (listener is not null)
            return Task.CompletedTask;

        var port = ReserveLoopbackPort();
        listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        Endpoint = new Uri($"http://127.0.0.1:{port}/v1");
        serveTask = ServeAsync(stopping.Token);
        return Task.CompletedTask;
    }

    /// <summary>Registers one normalized backend call with a short-lived bearer credential.</summary>
    public BridgeSession OpenSession(
        OpenAiBackendChatRequest request,
        OpenAiBackendExecution execution,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(execution);
        if (listener is not { IsListening: true })
            throw new InvalidOperationException("The internal OpenAI backend bridge is not running.");

        var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var session = new BridgeSession(
            token,
            request,
            execution,
            sessions,
            cancellationToken);
        if (!sessions.TryAdd(token, session))
            throw new InvalidOperationException("The internal OpenAI backend session could not be registered.");
        return session;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        stopping.Cancel();
        listener?.Stop();
        if (serveTask is not null)
        {
            try
            {
                await serveTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
            }
        }
        foreach (var session in sessions.Values)
            session.Cancel();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        listener?.Close();
        stopping.Dispose();
    }

    private async Task ServeAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener!.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            _ = HandleRequestAsync(context, cancellationToken);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var token = ReadBearerToken(context.Request.Headers["Authorization"]);
        if (string.IsNullOrWhiteSpace(token) || !sessions.TryGetValue(token, out var session))
        {
            await WriteErrorAsync(
                context.Response,
                HttpStatusCode.Unauthorized,
                "The internal backend bridge rejected an invalid session credential.").ConfigureAwait(false);
            return;
        }

        try
        {
            if (context.Request.HttpMethod == HttpMethod.Get.Method &&
                context.Request.Url?.AbsolutePath == "/v1/models")
            {
                await WriteJsonAsync(
                    context.Response,
                    new OpenAiModelListResponse("list",
                    [
                        new OpenAiModel(
                            session.Request.Model,
                            "model",
                            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                            "esi-ai-local",
                            session.Request.Model,
                            Loaded: true)
                    ])).ConfigureAwait(false);
                return;
            }

            if (context.Request.HttpMethod != HttpMethod.Post.Method ||
                context.Request.Url?.AbsolutePath != "/v1/chat/completions")
            {
                await WriteErrorAsync(context.Response, HttpStatusCode.NotFound, "The internal OpenAI route was not found.")
                    .ConfigureAwait(false);
                return;
            }

            using var requestReader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding);
            var requestJson = await requestReader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            var stream = true;
            if (!string.IsNullOrWhiteSpace(requestJson))
            {
                var request = JsonSerializer.Deserialize<OpenAiChatRequest>(
                    requestJson,
                    JsonOptions)
                    ?? throw new InvalidDataException(
                        "The internal OpenAI request could not be deserialized.");
                stream = request.Stream;
                session.ApplyRequest(request);
            }

            if (stream)
                await StreamCompletionAsync(context.Response, session, cancellationToken).ConfigureAwait(false);
            else
                await WriteCompletionAsync(context.Response, session, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            session.Fail(exception);
            if (context.Response.OutputStream.CanWrite)
            {
                await WriteErrorAsync(
                    context.Response,
                    HttpStatusCode.BadGateway,
                    exception.Message).ConfigureAwait(false);
            }
        }
        finally
        {
            context.Response.Close();
        }
    }

    private static async Task StreamCompletionAsync(
        HttpListenerResponse response,
        BridgeSession session,
        CancellationToken cancellationToken)
    {
        response.ContentType = "text/event-stream; charset=utf-8";
        response.Headers["Cache-Control"] = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        var completionId = $"chatcmpl-{Guid.NewGuid():N}";
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await WriteSseAsync(response, new OpenAiChatCompletionChunk(
            completionId,
            "chat.completion.chunk",
            created,
            session.Request.Model,
            [new(0, new OpenAiChatCompletionDelta(Role: "assistant"), null)]), cancellationToken).ConfigureAwait(false);

        GenerationResult result;
        try
        {
            result = await session.ExecuteAsync(
                async delta =>
                {
                    await WriteSseAsync(response, new OpenAiChatCompletionChunk(
                        completionId,
                        "chat.completion.chunk",
                        created,
                        session.Request.Model,
                        [new(0, new OpenAiChatCompletionDelta(Content: delta), null)]), cancellationToken)
                        .ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            session.Cancel();
            throw;
        }

        if (result.ToolCalls is { Count: > 0 })
        {
            await WriteSseAsync(response, new OpenAiChatCompletionChunk(
                completionId,
                "chat.completion.chunk",
                created,
                session.Request.Model,
                [new(
                    0,
                    new OpenAiChatCompletionDelta(
                        ToolCalls: result.ToolCalls.Select((toolCall, index) =>
                            new OpenAiToolCallDelta(
                                index,
                                toolCall.Id,
                                toolCall.Type,
                                new OpenAiToolCallFunctionDelta(
                                    toolCall.Function.Name,
                                    toolCall.Function.Arguments))).ToArray()),
                    null)]), cancellationToken).ConfigureAwait(false);
        }

        await WriteSseAsync(response, new OpenAiChatCompletionChunk(
            completionId,
            "chat.completion.chunk",
            created,
            session.Request.Model,
            [new(0, new OpenAiChatCompletionDelta(), result.FinishReason)],
            ToUsage(result)), cancellationToken).ConfigureAwait(false);
        await WriteSseDataAsync(response, "[DONE]", cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteCompletionAsync(
        HttpListenerResponse response,
        BridgeSession session,
        CancellationToken cancellationToken)
    {
        var result = await session.ExecuteAsync(null).ConfigureAwait(false);
        await WriteJsonAsync(
            response,
            new OpenAiChatCompletionResponse(
                $"chatcmpl-{Guid.NewGuid():N}",
                "chat.completion",
                DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                session.Request.Model,
                [new(0, new OpenAiChatMessage("assistant", result.Text, result.ToolCalls), result.FinishReason)],
                ToUsage(result))).ConfigureAwait(false);
    }

    private static OpenAiUsage ToUsage(GenerationResult result) => new(
        result.PromptTokenCount,
        result.TokenCount,
        (result.PromptTokenCount ?? 0) + result.TokenCount,
        result.TokensPerSecond > 0 ? result.TokensPerSecond : null,
        result.TimeToFirstTokenMs,
        result.PrefillDurationMs,
        result.DecodeDurationMs);

    private static async Task WriteSseAsync<T>(
        HttpListenerResponse response,
        T payload,
        CancellationToken cancellationToken)
    {
        await WriteSseDataAsync(response, JsonSerializer.Serialize(payload, JsonOptions), cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task WriteSseDataAsync(
        HttpListenerResponse response,
        string payload,
        CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes($"data: {payload}\n\n");
        await response.OutputStream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await response.OutputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteJsonAsync<T>(
        HttpListenerResponse response,
        T payload,
        HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        response.StatusCode = (int)statusCode;
        response.ContentType = "application/json; charset=utf-8";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        response.ContentLength64 = bytes.LongLength;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private static Task WriteErrorAsync(
        HttpListenerResponse response,
        HttpStatusCode statusCode,
        string message) =>
        WriteJsonAsync(
            response,
            new OpenAiErrorResponse(new OpenAiError(message, "server_error")),
            statusCode);

    private static string? ReadBearerToken(string? authorization)
    {
        const string prefix = "Bearer ";
        return authorization?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true
            ? authorization[prefix.Length..].Trim()
            : null;
    }

    private static OpenAiBackendChatRequest MergeRequest(
        OpenAiBackendChatRequest existing,
        OpenAiChatRequest incoming)
    {
        var structuredMessages = existing.StructuredMessages;
        var messages = existing.Messages;
        if (incoming.Messages is { Count: > 0 }
            && incoming.Messages.All(message => IsStringContent(message.Content)))
        {
            structuredMessages = incoming.Messages;
            messages = incoming.Messages.Select(message => new ChatMessage(
                message.Role,
                ReadStringContent(message.Content),
                ToolCalls: message.ToolCalls,
                ToolCallId: message.ToolCallId)).ToArray();
        }

        var options = existing.Options with
        {
            MaxTokens = incoming.MaxCompletionTokens
                ?? incoming.MaxTokens
                ?? existing.Options.MaxTokens,
            Temperature = incoming.Temperature ?? existing.Options.Temperature,
            TopP = incoming.TopP ?? existing.Options.TopP,
            TopK = incoming.TopK ?? existing.Options.TopK,
            MinP = incoming.MinP ?? existing.Options.MinP,
            RepetitionPenalty = incoming.RepetitionPenalty
                ?? existing.Options.RepetitionPenalty,
            FrequencyPenalty = incoming.FrequencyPenalty
                ?? existing.Options.FrequencyPenalty,
            PresencePenalty = incoming.PresencePenalty
                ?? existing.Options.PresencePenalty,
            Seed = incoming.Seed ?? existing.Options.Seed,
            StopSequences = incoming.Stop ?? existing.Options.StopSequences,
            ReasoningEffort = incoming.ReasoningEffort
                ?? existing.Options.ReasoningEffort,
            Tools = incoming.Tools ?? existing.Options.Tools,
            ToolChoice = incoming.ToolChoice ?? existing.Options.ToolChoice,
            StructuredOutputJsonSchema =
                incoming.ResponseFormat?.GetRawText()
                ?? existing.Options.StructuredOutputJsonSchema
        };

        return existing with
        {
            StructuredMessages = structuredMessages,
            Messages = messages,
            Tools = incoming.Tools ?? existing.Tools,
            Options = options
        };
    }

    private static bool IsStringContent(object? content) =>
        content is null
        || content is string
        || content is JsonElement { ValueKind: JsonValueKind.String or JsonValueKind.Null };

    private static string ReadStringContent(object? content)
    {
        if (content is string text)
        {
            return text;
        }

        return content is JsonElement element
            && element.ValueKind == JsonValueKind.String
                ? element.GetString() ?? string.Empty
                : string.Empty;
    }

    private static int ReserveLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Owns one internal request session and its eventual generation result.</summary>
    public sealed class BridgeSession : IDisposable
    {
        private readonly ConcurrentDictionary<string, BridgeSession> owner;
        private readonly OpenAiBackendExecution execution;
        private readonly CancellationTokenSource cancellation;
        private readonly TaskCompletionSource<GenerationResult> completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int disposed;
        private int executed;

        internal BridgeSession(
            string token,
            OpenAiBackendChatRequest request,
            OpenAiBackendExecution execution,
            ConcurrentDictionary<string, BridgeSession> owner,
            CancellationToken cancellationToken)
        {
            Token = token;
            Request = request;
            this.execution = execution;
            this.owner = owner;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        /// <summary>Gets the one-use bearer token for this bridge session.</summary>
        public string Token { get; }

        internal OpenAiBackendChatRequest Request { get; private set; }

        internal void ApplyRequest(OpenAiChatRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            Request = MergeRequest(Request, request);
        }

        /// <summary>Waits for the exact backend result after Semantic Kernel completes the HTTP call.</summary>
        public Task<GenerationResult> GetCompletionAsync(CancellationToken cancellationToken) =>
            completion.Task.WaitAsync(cancellationToken);

        internal async Task<GenerationResult> ExecuteAsync(Func<string, Task>? onDelta)
        {
            if (Interlocked.Exchange(ref executed, 1) != 0)
                throw new InvalidOperationException("The internal OpenAI bridge session has already been used.");
            try
            {
                var result = await execution(Request, onDelta, cancellation.Token).ConfigureAwait(false);
                completion.TrySetResult(result);
                return result;
            }
            catch (OperationCanceledException exception)
            {
                completion.TrySetCanceled(exception.CancellationToken);
                throw;
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
                throw;
            }
        }

        internal void Fail(Exception exception) => completion.TrySetException(exception);

        internal void Cancel()
        {
            cancellation.Cancel();
            completion.TrySetCanceled(cancellation.Token);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            owner.TryRemove(Token, out _);
            cancellation.Dispose();
        }
    }
}
