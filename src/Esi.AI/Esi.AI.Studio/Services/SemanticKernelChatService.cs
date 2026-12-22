using Esi.AI.Models;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;

#pragma warning disable SKEXP0010

namespace Esi.AI.Studio.Services;

/// <summary>Orchestrates every local chat through Semantic Kernel and the internal OpenAI transport.</summary>
public interface ISemanticKernelChatService
{
    /// <summary>Generates one normalized chat response through Semantic Kernel's OpenAI connector.</summary>
    Task<GenerationResult> GenerateAsync(
        OpenAiBackendChatRequest request,
        OpenAiBackendExecution execution,
        Func<string, Task>? onDelta = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Uses Semantic Kernel as the single server-side chat orchestration boundary.</summary>
public sealed class SemanticKernelChatService(OpenAiBackendBridgeServer bridge) : ISemanticKernelChatService
{
    /// <inheritdoc />
    public async Task<GenerationResult> GenerateAsync(
        OpenAiBackendChatRequest request,
        OpenAiBackendExecution execution,
        Func<string, Task>? onDelta = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(execution);

        using var session = bridge.OpenSession(request, execution, cancellationToken);
        using var httpClient = new HttpClient
        {
            BaseAddress = bridge.Endpoint,
            Timeout = Timeout.InfiniteTimeSpan
        };
        httpClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", session.Token);

        var builder = Kernel.CreateBuilder();
        builder.AddOpenAIChatCompletion(
            request.Model,
            bridge.Endpoint,
            session.Token,
            serviceId: "esi-local",
            httpClient: httpClient);
        var kernel = builder.Build();
        var service = kernel.GetRequiredService<IChatCompletionService>("esi-local");
        var history = CreateHistory(request);
        var settings = new OpenAIPromptExecutionSettings
        {
            Temperature = request.Options.Temperature,
            TopP = request.Options.TopP,
            MaxTokens = request.Options.MaxTokens,
            FrequencyPenalty = request.Options.FrequencyPenalty,
            PresencePenalty = request.Options.PresencePenalty,
            Seed = request.Options.Seed,
            StopSequences = request.Options.StopSequences?.ToList()
        };

        try
        {
            await foreach (var content in service.GetStreamingChatMessageContentsAsync(
                history,
                settings,
                kernel,
                cancellationToken).ConfigureAwait(false))
            {
                var delta = content.Content;
                if (!string.IsNullOrEmpty(delta) && onDelta is not null)
                    await onDelta(delta).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }

        return await session.GetCompletionAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ChatHistory CreateHistory(OpenAiBackendChatRequest request)
    {
        var history = new ChatHistory();
        foreach (var message in request.Messages)
        {
            var content = new ChatMessageContentItemCollection();
            if (message.ContentParts is { Count: > 0 })
            {
                foreach (var part in message.ContentParts)
                {
                    if (part.Text is not null)
                        content.Add(new TextContent(part.Text));
                    else if (part.ImageIndex is { } imageIndex &&
                        message.Images is { } images &&
                        imageIndex >= 0 &&
                        imageIndex < images.Count)
                    {
                        var image = images[imageIndex];
                        content.Add(new ImageContent(new ReadOnlyMemory<byte>(image.Data), image.MediaType));
                    }
                }
            }
            else
            {
                if (!string.IsNullOrEmpty(message.Content))
                    content.Add(new TextContent(message.Content));
                foreach (var image in message.Images ?? [])
                    content.Add(new ImageContent(new ReadOnlyMemory<byte>(image.Data), image.MediaType));
            }

            var role = message.Role.ToLowerInvariant() switch
            {
                "system" or "developer" => AuthorRole.System,
                "assistant" => AuthorRole.Assistant,
                "tool" => AuthorRole.Tool,
                _ => AuthorRole.User
            };
            history.AddMessage(role, content);
        }
        if (history.Count == 0)
            history.AddUserMessage("Respond to the registered Esi.AI request.");
        return history;
    }
}
