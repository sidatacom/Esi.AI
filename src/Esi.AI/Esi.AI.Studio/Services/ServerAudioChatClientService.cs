using Esi.AI.Models;
using Esi.AI.Studio.Contracts;

namespace Esi.AI.Studio.Services;

/// <summary>Rejects browser-only audio-chat use during accidental server-side component rendering.</summary>
internal sealed class ServerAudioChatClientService : IAvatarStudioClient
{
    event Func<AudioChatStateUpdate, Task>? IAudioChatClientService.AudioChat_State
    {
        add { }
        remove { }
    }

    event Func<AudioChatTranscriptUpdate, Task>? IAudioChatClientService.AudioChat_Transcript
    {
        add { }
        remove { }
    }

    event Func<AudioChatLanguageChanged, Task>? IAudioChatClientService.AudioChat_LanguageChanged
    {
        add { }
        remove { }
    }

    event Func<AudioChatTextUpdate, Task>? IAudioChatClientService.AudioChat_Text
    {
        add { }
        remove { }
    }

    event Func<AudioChatAudioChunk, Task>? IAudioChatClientService.AudioChat_AudioChunk
    {
        add { }
        remove { }
    }

    event Func<AudioChatVisemeUpdate, Task>? IAudioChatClientService.AudioChat_VisemeUpdate
    {
        add { }
        remove { }
    }

    event Func<AudioChatPlaybackReady, Task>? IAudioChatClientService.AudioChat_PlaybackReady
    {
        add { }
        remove { }
    }

    event Func<AudioChatTurnCompleted, Task>? IAudioChatClientService.AudioChat_TurnCompleted
    {
        add { }
        remove { }
    }

    event Func<AudioChatTurnCancelled, Task>? IAudioChatClientService.AudioChat_TurnCancelled
    {
        add { }
        remove { }
    }

    event Func<AudioChatError, Task>? IAudioChatClientService.AudioChat_Error
    {
        add { }
        remove { }
    }

    public Task<AudioChatRuntimeReadiness> AudioChat_ReadinessAsync(CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("AudioChat must run in the Interactive WebAssembly client.");

    public Task<AvatarStudioStartResult> Avatar_StartAsync(
        AvatarStudioStartRequest request,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Avatar start must run in the Interactive WebAssembly client.");

    public Task<AudioChatSessionInfo> AudioChat_StartAsync(
        AudioChatStartRequest request,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("AudioChat must run in the Interactive WebAssembly client.");

    public Task AudioChat_GreetAsync(
        AudioChatGreetingRequest request,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("AudioChat must run in the Interactive WebAssembly client.");

    public Task<AudioChatChunkReceipt> AudioChat_AudioChunkAsync(
        AudioChatAudioChunkRequest request,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("AudioChat must run in the Interactive WebAssembly client.");

    public Task<bool> AudioChat_PlaybackCompletedAsync(
        Guid sessionId,
        Guid turnId,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("AudioChat must run in the Interactive WebAssembly client.");

    public Task AudioChat_StopAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("AudioChat must run in the Interactive WebAssembly client.");
}
