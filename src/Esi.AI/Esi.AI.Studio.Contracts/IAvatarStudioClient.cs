using Esi.AI.Models;

namespace Esi.AI.Studio.Contracts;

/// <summary>Provides the server-owned Studio operations required by an avatar client.</summary>
public interface IAvatarStudioClient : IAudioChatClientService
{
    /// <summary>Creates the chat, selects the configured model, and starts audio processing.</summary>
    /// <param name="request">The client voice and prompt preferences.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>The created chat and active audio session.</returns>
    Task<AvatarStudioStartResult> Avatar_StartAsync(
        AvatarStudioStartRequest request,
        CancellationToken cancellationToken = default);
}
