using System.ClientModel;
using System.Runtime.CompilerServices;
using Esi.AI.Core.ModelLoading;
using Esi.AI.Models;
using Microsoft.Extensions.AI;
using OpenAI;
using AgentChatMessage = Microsoft.Extensions.AI.ChatMessage;
using AgentChatResponse = Microsoft.Extensions.AI.ChatResponse;

namespace Esi.AI.Studio.Services.Avatar;

/// <summary>Adapts one selected Studio model runtime to Microsoft.Extensions.AI.</summary>
public sealed class StudioLocalChatClient(
    OpenAiBackendBridgeServer bridge,
    ModelRuntime modelRuntime,
    IInferenceScheduler scheduler,
    string modelPath,
    string backend,
    string? backendVariantId) : IChatClient
{
    /// <inheritdoc />
    public async Task<AgentChatResponse> GetResponseAsync(
        IEnumerable<AgentChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        using var session = OpenSession(cancellationToken);
        using var client = CreateClient(session);
        return await client.GetResponseAsync(
            messages,
            options,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<AgentChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        using var session = OpenSession(cancellationToken);
        using var client = CreateClient(session);
        await foreach (var update in client.GetStreamingResponseAsync(
                           messages,
                           options,
                           cancellationToken)
                           .ConfigureAwait(false))
        {
            yield return update;
        }
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType.IsInstanceOfType(this)
            ? this
            : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private OpenAiBackendBridgeServer.BridgeSession OpenSession(
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            throw new InvalidOperationException(
                "The Studio model path is required for avatar inference.");
        }

        if (string.IsNullOrWhiteSpace(backend))
        {
            throw new InvalidOperationException(
                "The Studio backend is required for avatar inference.");
        }

        var model = Path.GetFileNameWithoutExtension(modelPath);
        var request = new OpenAiBackendChatRequest(
            backend,
            model,
            modelPath,
            [],
            [],
            null,
            new ChatGenerationOptions(),
            BackendVariantId: backendVariantId ?? string.Empty);
        return bridge.OpenSession(
            request,
            async (normalized, onDelta, token) =>
                await scheduler.RunAsync(
                    () => modelRuntime.GenerateBackendAsync(
                        normalized,
                        onDelta,
                        token),
                    token).ConfigureAwait(false),
            cancellationToken);
    }

    private IChatClient CreateClient(
        OpenAiBackendBridgeServer.BridgeSession session)
    {
        var client = new OpenAIClient(
            new ApiKeyCredential(session.Token),
            new OpenAIClientOptions
            {
                Endpoint = bridge.Endpoint
            });
        return client
            .GetChatClient(Path.GetFileNameWithoutExtension(modelPath))
            .AsIChatClient();
    }
}
