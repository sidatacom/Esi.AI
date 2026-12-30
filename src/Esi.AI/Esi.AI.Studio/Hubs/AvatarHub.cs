using Esi.AI.Models;
using Esi.AI.Studio.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Esi.AI.Studio.Hubs;

/// <summary>Provides the restricted audio-agent surface used by Raspberry Pi avatars.</summary>
[Authorize(Policy = "AvatarClient")]
public sealed class AvatarHub(
    IAudioChatService audioChatService,
    IAvatarStudioSessionService avatarStudioSessionService) : Hub
{
    /// <summary>Reads whether speech recognition and synthesis are ready.</summary>
    public Task<AudioChatRuntimeReadiness> AudioChat_Readiness() =>
        Task.FromResult(audioChatService.Readiness());

    /// <summary>Creates and starts one Studio-owned avatar session.</summary>
    public Task<AvatarStudioStartResult> Avatar_Start(
        AvatarStudioStartRequest request) =>
        avatarStudioSessionService.StartAsync(
            Context.ConnectionId,
            request,
            useAvatarHub: true,
            Context.ConnectionAborted);

    /// <summary>Synthesizes the initial receptionist greeting.</summary>
    public Task AudioChat_Greet(AudioChatGreetingRequest request) =>
        audioChatService.GreetAsync(
            Context.ConnectionId,
            request,
            Context.ConnectionAborted);

    /// <summary>Queues one microphone PCM16 chunk.</summary>
    public Task<AudioChatChunkReceipt> AudioChat_AudioChunk(
        AudioChatAudioChunkRequest request) =>
        audioChatService.WriteAudioAsync(
            Context.ConnectionId,
            request,
            Context.ConnectionAborted);

    /// <summary>Acknowledges completed playback for one response sequence.</summary>
    public Task<bool> AudioChat_PlaybackCompleted(
        Guid sessionId,
        Guid turnId) =>
        audioChatService.PlaybackCompletedAsync(
            Context.ConnectionId,
            sessionId,
            turnId);

    /// <summary>Stops one active avatar audio session.</summary>
    public Task AudioChat_Stop(Guid sessionId) =>
        audioChatService.StopAsync(
            Context.ConnectionId,
            sessionId,
            Context.ConnectionAborted);

    /// <inheritdoc />
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        try
        {
            await audioChatService.DisconnectAsync(Context.ConnectionId);
        }
        finally
        {
            await base.OnDisconnectedAsync(exception);
        }
    }
}
