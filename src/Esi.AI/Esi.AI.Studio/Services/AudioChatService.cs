using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using Esi.AI.Models;
using Esi.AI.Studio.Contracts;
using Esi.AI.Studio.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Esi.AI.Studio.Services;

/// <summary>Manages continuous microphone sessions and streams recognized and synthesized turns.</summary>
public interface IAudioChatService
{
    AudioChatRuntimeReadiness Readiness();
    Task<AudioChatSessionInfo> StartAsync(string connectionId, AudioChatStartRequest request, CancellationToken cancellationToken);
    Task<AudioChatChunkReceipt> WriteAudioAsync(string connectionId, AudioChatAudioChunkRequest request, CancellationToken cancellationToken);
    Task<bool> PlaybackCompletedAsync(string connectionId, Guid sessionId, Guid turnId);
    Task StopAsync(string connectionId, Guid sessionId, CancellationToken cancellationToken);
    Task DisconnectAsync(string connectionId);
}

internal sealed class AudioChatService(
    IOptions<AudioChatOptions> options,
    IAudioTranscriber transcriber,
    IAudioSpeechSynthesizer speechSynthesizer,
    IServiceScopeFactory scopeFactory,
    IHubContext<DataHub> hubContext,
    ILogger<AudioChatService> logger) : IAudioChatService
{
    private readonly ConcurrentDictionary<string, AudioSession> sessions = new(StringComparer.Ordinal);

    public AudioChatRuntimeReadiness Readiness()
    {
        var settings = options.Value;
        var whisper = transcriber.GetStatus();
        var piper = speechSynthesizer.GetStatus();
        var settingsIssue = settings.SampleRate == 16000 &&
            settings.MaximumChunkBytes > 0 &&
            settings.MaximumChunkBytes % sizeof(short) == 0 &&
            settings.BufferedChunkCapacity > 0 &&
            settings.VoiceThresholdRms > 0 &&
            settings.EndOfSpeechSilenceMilliseconds > 0 &&
            settings.PreRollMilliseconds >= 0 &&
            settings.MinimumSpeechMilliseconds >= 0 &&
            settings.MaximumUtteranceSeconds > 0 &&
            settings.PlaybackAcknowledgementTimeoutSeconds > 0
                ? null
                : "AudioChat settings are invalid. Use 16 kHz PCM16 mono and positive buffer/VAD limits.";

        return new AudioChatRuntimeReadiness(
            whisper.IsReady && piper.IsReady && settingsIssue is null,
            whisper.IsReady,
            whisper.Issue,
            piper.IsReady,
            piper.Issue,
            settingsIssue,
            settings.SampleRate,
            settings.MaximumChunkBytes,
            false,
            null);
    }

    public async Task<AudioChatSessionInfo> StartAsync(
        string connectionId,
        AudioChatStartRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        ArgumentNullException.ThrowIfNull(request);
        if (request.ChatId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.ModelPath) ||
            string.IsNullOrWhiteSpace(request.Backend))
            throw new ArgumentException("A chat, model path, and backend are required.", nameof(request));

        var readiness = Readiness();
        if (!readiness.IsReady)
        {
            var issues = new[] { readiness.WhisperIssue, readiness.PiperIssue, readiness.ConfigurationIssue }
                .Where(issue => !string.IsNullOrWhiteSpace(issue));
            throw new InvalidOperationException(string.Join(" ", issues));
        }

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
            if (await dataService.Chat_ReadAsync(request.ChatId, cancellationToken).ConfigureAwait(false) is null)
                throw new InvalidOperationException("The selected chat does not exist.");
        }

        var session = new AudioSession(
            connectionId,
            request,
            options.Value,
            cancellationToken,
            false);
        if (!sessions.TryAdd(connectionId, session))
        {
            session.Dispose();
            throw new InvalidOperationException("An audio-chat session is already active for this SignalR connection.");
        }

        session.Worker = Task.Run(() => ProcessSessionAsync(session));
        return new AudioChatSessionInfo(session.Id, options.Value.SampleRate, "pcm_s16le_mono", options.Value.MaximumChunkBytes);
    }

    public async Task<AudioChatChunkReceipt> WriteAudioAsync(
        string connectionId,
        AudioChatAudioChunkRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Pcm16Mono is null ||
            request.Pcm16Mono.Length == 0 ||
            request.Pcm16Mono.Length % sizeof(short) != 0 ||
            request.Pcm16Mono.Length > options.Value.MaximumChunkBytes)
            throw new ArgumentException(
                $"Audio chunks must contain 1 to {options.Value.MaximumChunkBytes} bytes of complete PCM16 samples.",
                nameof(request));

        var session = GetSession(connectionId, request.SessionId);
        if (session.IsBusy &&
            AudioVoiceActivityDetector.CalculateRms(request.Pcm16Mono) >= options.Value.VoiceThresholdRms &&
            session.TryCancelTurn(out var cancelledTurnId))
        {
            await hubContext.Clients.Client(connectionId)
                .SendAsync(
                    "AudioChat_TurnCancelled",
                    new AudioChatTurnCancelled(session.Id, cancelledTurnId, "visitor-speech"),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        await session.Audio.Writer.WriteAsync(request.Pcm16Mono.ToArray(), cancellationToken).ConfigureAwait(false);
        return new AudioChatChunkReceipt(true);
    }

    public Task<bool> PlaybackCompletedAsync(string connectionId, Guid sessionId, Guid turnId)
    {
        var session = GetSessionOrNull(connectionId, sessionId);
        return Task.FromResult(session?.CompletePlayback(turnId) ?? false);
    }

    public async Task StopAsync(string connectionId, Guid sessionId, CancellationToken cancellationToken)
    {
        if (!sessions.TryGetValue(connectionId, out var session))
            return;
        if (session.Id != sessionId)
            throw new InvalidOperationException("The audio-chat session ID does not match the active SignalR session.");

        session.Audio.Writer.TryComplete();
        await session.Worker.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DisconnectAsync(string connectionId)
    {
        if (!sessions.TryRemove(connectionId, out var session))
            return;

        session.Cancel();
        session.Audio.Writer.TryComplete();
        try
        {
            await session.Worker.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (session.Cancellation.IsCancellationRequested)
        {
        }
    }

    private async Task ProcessSessionAsync(AudioSession session)
    {
        try
        {
            await SendStateAsync(session, "listening", session.Cancellation.Token).ConfigureAwait(false);
            await foreach (var chunk in session.Audio.Reader.ReadAllAsync(session.Cancellation.Token).ConfigureAwait(false))
            {
                var utterance = session.VoiceActivityDetector.ProcessChunk(chunk);
                if (utterance is null)
                    continue;

                await ProcessUtteranceAsync(session, utterance, session.Cancellation.Token).ConfigureAwait(false);
                while (session.Audio.Reader.TryRead(out _))
                {
                }
            }

            var finalUtterance = session.VoiceActivityDetector.Flush();
            if (finalUtterance is not null)
                await ProcessUtteranceAsync(session, finalUtterance, session.Cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (session.Cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Audio-chat session {SessionId} failed.", session.Id);
            await SendErrorAsync(session, exception).ConfigureAwait(false);
        }
        finally
        {
            ((ICollection<KeyValuePair<string, AudioSession>>)sessions)
                .Remove(new KeyValuePair<string, AudioSession>(session.ConnectionId, session));
            try
            {
                if (!session.Cancellation.IsCancellationRequested)
                    await SendStateAsync(session, "stopped", CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Could not report stopped audio-chat session {SessionId}.", session.Id);
            }
            finally
            {
                session.Dispose();
            }
        }
    }

    private async Task ProcessUtteranceAsync(AudioSession session, byte[] pcm16Mono, CancellationToken cancellationToken)
    {
        var turnId = Guid.NewGuid();
        using var turnCancellation = session.BeginTurn(turnId, cancellationToken);
        var turnToken = turnCancellation.Token;
        try
        {
            await SendStateAsync(session, "transcribing", turnToken).ConfigureAwait(false);
            var transcription = await transcriber.TranscribeAsync(pcm16Mono, turnToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(transcription.Text))
                return;
            var languageProfile = speechSynthesizer.ResolveLanguage(transcription.DetectedLanguage);
            var (languageGeneration, languageChanged) = session.AcceptLanguage(languageProfile.Locale);
            if (languageChanged)
            {
                await hubContext.Clients.Client(session.ConnectionId)
                    .SendAsync(
                        "AudioChat_LanguageChanged",
                        new AudioChatLanguageChanged(
                            session.Id,
                            languageProfile.Locale,
                            languageGeneration),
                        turnToken)
                    .ConfigureAwait(false);
            }

            await hubContext.Clients.Client(session.ConnectionId)
                .SendAsync(
                    "AudioChat_Transcript",
                    new AudioChatTranscriptUpdate(
                        session.Id,
                        turnId,
                        transcription.Text,
                        transcription.DetectedLanguage,
                        transcription.LanguageProbability),
                    turnToken)
                .ConfigureAwait(false);
            await SendStateAsync(session, "responding", turnToken).ConfigureAwait(false);

            await using var scope = scopeFactory.CreateAsyncScope();
            var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
            var chatRequest = new ChatExchangeRequest(
                transcription.Text,
                session.Request.ModelPath,
                session.Request.Backend,
                BackendVariantId: session.Request.BackendVariantId,
                ResponseLocale: languageProfile.Locale);
            var pendingSpeech = new StringBuilder();
            PersistedChat? completedChat = null;
            var audioSequence = 0;
            var lastAudioSequence = -1;
            TaskCompletionSource? playbackCompletion = null;

            await foreach (var update in dataService.Chat_UpdateStreamAsync(
                session.Request.ChatId,
                chatRequest,
                turnToken).WithCancellation(turnToken).ConfigureAwait(false))
            {
                if (update.IsCompleted && update.Chat is not null)
                {
                    completedChat = update.Chat;
                    continue;
                }

                if (string.IsNullOrEmpty(update.Delta))
                    continue;

                await hubContext.Clients.Client(session.ConnectionId)
                    .SendAsync("AudioChat_Text", new AudioChatTextUpdate(session.Id, turnId, update.Delta), turnToken)
                    .ConfigureAwait(false);
                pendingSpeech.Append(update.Delta);

                while (TryTakeSpeechSegment(pendingSpeech, out var speechText))
                {
                    if (playbackCompletion is null)
                    {
                        playbackCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        session.SetPlayback(turnId, playbackCompletion);
                    }
                    await SynthesizeAndSendAsync(
                        session,
                        turnId,
                        speechText,
                        audioSequence,
                        languageProfile.Locale,
                        languageGeneration,
                        turnToken).ConfigureAwait(false);
                    lastAudioSequence = audioSequence++;
                }
            }

            var finalSpeech = pendingSpeech.ToString().Trim();
            if (finalSpeech.Length > 0)
            {
                if (playbackCompletion is null)
                {
                    playbackCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    session.SetPlayback(turnId, playbackCompletion);
                }
                await SynthesizeAndSendAsync(
                    session,
                    turnId,
                    finalSpeech,
                    audioSequence,
                    languageProfile.Locale,
                    languageGeneration,
                    turnToken).ConfigureAwait(false);
                lastAudioSequence = audioSequence;
            }

            if (completedChat is null)
                throw new InvalidOperationException("The chat stream ended without a completed response.");

            if (playbackCompletion is not null)
            {
                await hubContext.Clients.Client(session.ConnectionId)
                    .SendAsync(
                        "AudioChat_PlaybackReady",
                        new AudioChatPlaybackReady(session.Id, turnId, lastAudioSequence),
                        turnToken)
                    .ConfigureAwait(false);
                await SendStateAsync(session, "awaiting-playback", turnToken).ConfigureAwait(false);
                await playbackCompletion.Task.WaitAsync(
                    TimeSpan.FromSeconds(options.Value.PlaybackAcknowledgementTimeoutSeconds),
                    turnToken).ConfigureAwait(false);
                session.ClearPlayback(turnId);
            }

            await hubContext.Clients.Client(session.ConnectionId)
                .SendAsync("AudioChat_TurnCompleted", new AudioChatTurnCompleted(session.Id, turnId, completedChat), turnToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (turnCancellation.IsCancellationRequested)
        {
        }
        finally
        {
            session.ClearPlayback(turnId);
            session.CompleteTurn(turnId);
            if (!session.Cancellation.IsCancellationRequested)
                await SendStateAsync(session, "listening", CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task SynthesizeAndSendAsync(
        AudioSession session,
        Guid turnId,
        string text,
        int sequence,
        string locale,
        long languageGeneration,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        await SendStateAsync(session, "speaking", cancellationToken).ConfigureAwait(false);
        var synthesis = await speechSynthesizer
            .SynthesizeAsync(text, locale, cancellationToken)
            .ConfigureAwait(false);

        await hubContext.Clients.Client(session.ConnectionId)
            .SendAsync(
                "AudioChat_AudioChunk",
                new AudioChatAudioChunk(
                    session.Id,
                    turnId,
                    sequence,
                    "audio/wav",
                    synthesis.Audio,
                    synthesis.AudioDurationMilliseconds,
                    null,
                    locale,
                    languageGeneration,
                    VisemeFrames: synthesis.VisemeFrames),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task SendStateAsync(AudioSession session, string state, CancellationToken cancellationToken) =>
        await hubContext.Clients.Client(session.ConnectionId)
            .SendAsync("AudioChat_State", new AudioChatStateUpdate(session.Id, state), cancellationToken)
            .ConfigureAwait(false);

    private async Task SendErrorAsync(AudioSession session, Exception exception)
    {
        try
        {
            await hubContext.Clients.Client(session.ConnectionId)
                .SendAsync("AudioChat_Error", new AudioChatError(session.Id, exception.Message), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception sendException)
        {
            logger.LogError(sendException, "Could not report audio-chat failure for session {SessionId}.", session.Id);
        }
    }

    private AudioSession GetSession(string connectionId, Guid sessionId) =>
        GetSessionOrNull(connectionId, sessionId)
        ?? throw new InvalidOperationException("The audio-chat session is not active for this SignalR connection.");

    private AudioSession? GetSessionOrNull(string connectionId, Guid sessionId) =>
        sessions.TryGetValue(connectionId, out var session) && session.Id == sessionId
            ? session
            : null;

    private static bool TryTakeSpeechSegment(StringBuilder pendingSpeech, out string speechText)
    {
        for (var index = 0; index < pendingSpeech.Length; index++)
        {
            if (pendingSpeech[index] is not ('.' or '!' or '?' or '\n'))
                continue;

            speechText = pendingSpeech.ToString(0, index + 1).Trim();
            pendingSpeech.Remove(0, index + 1);
            return speechText.Length > 0;
        }

        speechText = string.Empty;
        return false;
    }

    private sealed class AudioSession : IDisposable
    {
        private int disposed;
        private readonly object playbackSync = new();
        private TaskCompletionSource? playbackCompletion;
        private Guid currentPlaybackTurn;
        private readonly AudioTurnCancellation turnCancellation = new();
        private string? activeLocale;
        private long languageGeneration;

        public AudioSession(
            string connectionId,
            AudioChatStartRequest request,
            AudioChatOptions options,
            CancellationToken connectionAborted,
            bool visemeAnalysisEnabled)
        {
            ConnectionId = connectionId;
            Request = request;
            Id = Guid.NewGuid();
            VisemeAnalysisEnabled = visemeAnalysisEnabled;
            Cancellation = CancellationTokenSource.CreateLinkedTokenSource(connectionAborted);
            Audio = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(options.BufferedChunkCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });
            VoiceActivityDetector = new AudioVoiceActivityDetector(options);
        }

        public string ConnectionId { get; }
        public AudioChatStartRequest Request { get; }
        public Guid Id { get; }
        public bool VisemeAnalysisEnabled { get; }
        public CancellationTokenSource Cancellation { get; }
        public Channel<byte[]> Audio { get; }
        public AudioVoiceActivityDetector VoiceActivityDetector { get; }
        public Task Worker { get; set; } = Task.CompletedTask;
        public bool IsBusy => turnCancellation.IsBusy;

        public (long Generation, bool Changed) AcceptLanguage(string locale)
        {
            var changed = !string.Equals(activeLocale, locale, StringComparison.OrdinalIgnoreCase);
            if (changed)
            {
                activeLocale = locale;
                languageGeneration++;
            }

            return (languageGeneration, changed);
        }

        public CancellationTokenSource BeginTurn(Guid turnId, CancellationToken cancellationToken) =>
            turnCancellation.BeginTurn(turnId, cancellationToken);

        public bool TryCancelTurn(out Guid turnId) =>
            turnCancellation.TryCancel(out turnId);

        public void CompleteTurn(Guid turnId) =>
            turnCancellation.Complete(turnId);

        public void SetPlayback(Guid turnId, TaskCompletionSource completion)
        {
            lock (playbackSync)
            {
                currentPlaybackTurn = turnId;
                playbackCompletion = completion;
            }
        }

        public bool CompletePlayback(Guid turnId)
        {
            lock (playbackSync)
            {
                if (currentPlaybackTurn != turnId)
                    return false;

                return playbackCompletion?.TrySetResult() ?? false;
            }
        }

        public void ClearPlayback(Guid turnId)
        {
            lock (playbackSync)
            {
                if (currentPlaybackTurn == turnId)
                {
                    currentPlaybackTurn = Guid.Empty;
                    playbackCompletion = null;
                }
            }
        }

        public void Cancel()
        {
            if (Volatile.Read(ref disposed) != 0)
                return;

            try
            {
                Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                turnCancellation.CancelActive();
                VoiceActivityDetector.Dispose();
                Cancellation.Dispose();
            }
        }
    }
}

/// <summary>Owns the one active audio assistant turn and its cancellation token.</summary>
internal sealed class AudioTurnCancellation
{
    private readonly object sync = new();
    private Guid activeTurnId;
    private CancellationTokenSource? activeCancellation;
    private int busy;

    /// <summary>Gets a value indicating whether one assistant turn is active.</summary>
    internal bool IsBusy => Volatile.Read(ref busy) != 0;

    /// <summary>Begins a turn and creates its linked cancellation token.</summary>
    internal CancellationTokenSource BeginTurn(Guid turnId, CancellationToken cancellationToken)
    {
        if (turnId == Guid.Empty)
            throw new ArgumentException("The turn ID is required.", nameof(turnId));

        var turnCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (sync)
        {
            if (activeCancellation is not null)
            {
                turnCancellation.Dispose();
                throw new InvalidOperationException("An audio assistant turn is already active.");
            }

            activeTurnId = turnId;
            activeCancellation = turnCancellation;
            Volatile.Write(ref busy, 1);
        }
        return turnCancellation;
    }

    /// <summary>Cancels the active turn once and returns its identifier.</summary>
    internal bool TryCancel(out Guid turnId)
    {
        lock (sync)
        {
            turnId = activeTurnId;
            if (activeCancellation is null || activeCancellation.IsCancellationRequested)
                return false;

            activeCancellation.Cancel();
            return true;
        }
    }

    /// <summary>Marks the specified turn complete.</summary>
    internal void Complete(Guid turnId)
    {
        lock (sync)
        {
            if (activeTurnId != turnId)
                return;

            activeTurnId = Guid.Empty;
            activeCancellation = null;
            Volatile.Write(ref busy, 0);
        }
    }

    /// <summary>Cancels an active turn during session disposal.</summary>
    internal void CancelActive()
    {
        lock (sync)
        {
            activeCancellation?.Cancel();
        }
    }
}
