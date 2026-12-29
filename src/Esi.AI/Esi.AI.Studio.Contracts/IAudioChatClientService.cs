using Esi.AI.Models;

namespace Esi.AI.Studio.Contracts;

/// <summary>Defines browser audio-chat operations over the central Studio connection.</summary>
public interface IAudioChatClientService
{
    /// <summary>Occurs when the server changes the active audio-chat state.</summary>
    event Func<AudioChatStateUpdate, Task>? AudioChat_State;

    /// <summary>Occurs when one visitor utterance has been transcribed.</summary>
    event Func<AudioChatTranscriptUpdate, Task>? AudioChat_Transcript;

    /// <summary>Occurs when the server accepts a new conversation language.</summary>
    event Func<AudioChatLanguageChanged, Task>? AudioChat_LanguageChanged;

    /// <summary>Occurs when assistant response text streams from the server.</summary>
    event Func<AudioChatTextUpdate, Task>? AudioChat_Text;

    /// <summary>Occurs when a synthesized WAV chunk and viseme frames are ready.</summary>
    event Func<AudioChatAudioChunk, Task>? AudioChat_AudioChunk;
    event Func<AudioChatVisemeUpdate, Task>? AudioChat_VisemeUpdate;

    /// <summary>Occurs when the server has emitted all audio chunks for a turn.</summary>
    event Func<AudioChatPlaybackReady, Task>? AudioChat_PlaybackReady;

    /// <summary>Occurs when the assistant turn has completed.</summary>
    event Func<AudioChatTurnCompleted, Task>? AudioChat_TurnCompleted;

    /// <summary>Occurs when visitor barge-in cancels the active assistant turn.</summary>
    event Func<AudioChatTurnCancelled, Task>? AudioChat_TurnCancelled;

    /// <summary>Occurs when the server reports an audio-chat failure.</summary>
    event Func<AudioChatError, Task>? AudioChat_Error;

    /// <summary>Reads the current speech-runtime readiness.</summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>The current readiness state.</returns>
    Task<AudioChatRuntimeReadiness> AudioChat_ReadinessAsync(CancellationToken cancellationToken = default);

    /// <summary>Starts one audio-chat session for the current connection.</summary>
    /// <param name="request">The persisted-chat and model selection.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>The active session contract.</returns>
    Task<AudioChatSessionInfo> AudioChat_StartAsync(
        AudioChatStartRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Synthesizes the initial receptionist greeting after the client session is active.</summary>
    Task AudioChat_GreetAsync(
        AudioChatGreetingRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Writes one microphone PCM16 chunk to the active session.</summary>
    /// <param name="request">The session and PCM16 payload.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>The queue receipt.</returns>
    Task<AudioChatChunkReceipt> AudioChat_AudioChunkAsync(
        AudioChatAudioChunkRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Acknowledges that all queued audio for a turn has played.</summary>
    /// <param name="sessionId">The active session identifier.</param>
    /// <param name="turnId">The completed playback turn.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns><see langword="true"/> when the playback owner was found; otherwise <see langword="false"/>.</returns>
    Task<bool> AudioChat_PlaybackCompletedAsync(
        Guid sessionId,
        Guid turnId,
        CancellationToken cancellationToken = default);

    /// <summary>Stops the current audio-chat session.</summary>
    /// <param name="sessionId">The active session identifier.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>A task representing the stop operation.</returns>
    Task AudioChat_StopAsync(Guid sessionId, CancellationToken cancellationToken = default);
}
