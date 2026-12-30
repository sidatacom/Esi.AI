using Esi.AI.Models;

namespace Esi.AI.Studio.Services.Avatar;

/// <summary>Runs one server-owned avatar turn through the configured agent runtime.</summary>
public interface IAvatarAgentRuntime
{
    /// <summary>Streams one avatar response and persists the completed turn.</summary>
    /// <param name="operationId">The non-model-controlled operation identifier.</param>
    /// <param name="chatId">The persisted avatar conversation identifier.</param>
    /// <param name="request">The validated model and user request.</param>
    /// <param name="cancellationToken">A token that cancels the run.</param>
    IAsyncEnumerable<ChatStreamUpdate> RunAsync(
        Guid operationId,
        Guid chatId,
        ChatExchangeRequest request,
        CancellationToken cancellationToken = default);
}
