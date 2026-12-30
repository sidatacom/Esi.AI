using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using Esi.AI.Models;
using Esi.AI.Studio.Contracts;
using Esi.AI.Studio.Hubs;
using Esi.AI.Studio.Services.Avatar;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Esi.AI.Studio.Services;

/// <summary>Manages continuous microphone sessions and streams recognized and synthesized turns.</summary>
public interface IAudioChatService
{
    AudioChatRuntimeReadiness Readiness();
    Task<AudioChatSessionInfo> StartAsync(string connectionId, AudioChatStartRequest request, CancellationToken cancellationToken);
    Task GreetAsync(string connectionId, AudioChatGreetingRequest request, CancellationToken cancellationToken);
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
    IHubContext<AvatarHub> avatarHubContext,
    ILogger<AudioChatService> logger) : IAudioChatService
{
    private readonly ConcurrentDictionary<string, AudioSession> sessions = new(StringComparer.Ordinal);

    public AudioChatRuntimeReadiness Readiness()
    {
        var settings = options.Value;
        var whisper = transcriber.GetStatus();
        var tts = speechSynthesizer.GetStatus();
        var settingsIssue = settings.SampleRate == 16000 &&
            settings.MaximumChunkBytes > 0 &&
            settings.MaximumChunkBytes % sizeof(short) == 0 &&
            settings.BufferedChunkCapacity > 0 &&
            settings.VoiceThresholdRms > 0 &&
            settings.BargeInThresholdRms >= settings.VoiceThresholdRms &&
            settings.EndOfSpeechSilenceMilliseconds > 0 &&
            settings.PreRollMilliseconds >= 0 &&
            settings.MinimumSpeechMilliseconds >= 0 &&
            settings.MaximumUtteranceSeconds > 0 &&
            settings.PlaybackAcknowledgementTimeoutSeconds > 0 &&
            settings.WhisperThreads > 0 &&
            settings.WhisperBeamSize > 0 &&
            settings.WhisperBestOf > 0 &&
            settings.WhisperVadThreshold is >= 0 and <= 1 &&
            settings.WhisperVadMinimumSpeechMilliseconds > 0 &&
            settings.WhisperVadMinimumSilenceMilliseconds > 0 &&
            settings.WhisperVadSpeechPaddingMilliseconds >= 0
                ? null
                : "AudioChat settings are invalid. Use 16 kHz PCM16 mono and positive STT/VAD limits.";

        return new AudioChatRuntimeReadiness(
            whisper.IsReady && tts.IsReady && settingsIssue is null,
            whisper.IsReady,
            whisper.Issue,
            tts.IsReady,
            tts.Issue,
            settingsIssue,
            settings.SampleRate,
            settings.MaximumChunkBytes,
            false,
            null);
    }

    public async Task<AudioChatSessionInfo> StartAsync(
        string connectionId,
        AudioChatStartRequest request,
        CancellationToken cancellationToken) =>
        await StartCoreAsync(
            connectionId,
            request,
            false,
            cancellationToken).ConfigureAwait(false);

    internal async Task<AudioChatSessionInfo> StartForAvatarHubAsync(
        string connectionId,
        AudioChatStartRequest request,
        CancellationToken cancellationToken) =>
        await StartCoreAsync(
            connectionId,
            request,
            true,
            cancellationToken).ConfigureAwait(false);

    private async Task<AudioChatSessionInfo> StartCoreAsync(
        string connectionId,
        AudioChatStartRequest request,
        bool useAvatarHub,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        ArgumentNullException.ThrowIfNull(request);
        if (request.ChatId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.ModelPath) ||
            string.IsNullOrWhiteSpace(request.Backend))
            throw new ArgumentException("A chat, model path, and backend are required.", nameof(request));
        ValidateSynthesisSettings(request.SynthesisSettings);

        var readiness = Readiness();
        if (!readiness.IsReady)
        {
            var issues = new[] { readiness.WhisperIssue, readiness.TtsIssue, readiness.ConfigurationIssue }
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
            false,
            useAvatarHub);
        if (!sessions.TryAdd(connectionId, session))
        {
            session.Dispose();
            throw new InvalidOperationException("An audio-chat session is already active for this SignalR connection.");
        }

        session.Worker = Task.Run(() => ProcessSessionAsync(session));
        return new AudioChatSessionInfo(session.Id, options.Value.SampleRate, "pcm_s16le_mono", options.Value.MaximumChunkBytes);
    }

    public async Task GreetAsync(
        string connectionId,
        AudioChatGreetingRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Text);
        var session = GetSession(connectionId, request.SessionId);
        var locale = string.IsNullOrWhiteSpace(request.Locale)
            ? session.Request.DefaultLocale ?? options.Value.DefaultLocale
            : request.Locale;
        var languageProfile = speechSynthesizer.ResolveLanguage(
            locale,
            session.Request.VoiceProfileId,
            session.Request.VoiceGender);
        var turnId = Guid.NewGuid();
        using var turnCancellation = session.BeginTurn(turnId, cancellationToken);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.SetPlayback(turnId, completion);
        try
        {
            await SynthesizeAndSendAsync(
                session,
                turnId,
                request.Text,
                0,
                languageProfile.Locale,
                session.AcceptLanguage(languageProfile.Locale).Generation,
                languageProfile.VoiceProfileId,
                turnCancellation.Token).ConfigureAwait(false);
            await GetClient(session)
                .SendAsync(
                    "AudioChat_PlaybackReady",
                    new AudioChatPlaybackReady(session.Id, turnId, 0),
                    turnCancellation.Token)
                .ConfigureAwait(false);
            await completion.Task.WaitAsync(
                TimeSpan.FromSeconds(options.Value.PlaybackAcknowledgementTimeoutSeconds),
                turnCancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            session.ClearPlayback(turnId);
            session.CompleteTurn(turnId);
            if (!session.Cancellation.IsCancellationRequested)
                await SendStateAsync(session, "listening", CancellationToken.None).ConfigureAwait(false);
        }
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

        var session = GetSessionOrNull(connectionId, request.SessionId);
        if (session is null)
            return new AudioChatChunkReceipt(false, "The audio-chat session is inactive or has ended.");
        var rms = AudioVoiceActivityDetector.CalculateRms(request.Pcm16Mono);
        if (session.IsBusy &&
            rms >= options.Value.BargeInThresholdRms &&
            session.TryCancelTurn(out var cancelledTurnId))
        {
            await GetClient(session)
                .SendAsync(
                    "AudioChat_TurnCancelled",
                    new AudioChatTurnCancelled(session.Id, cancelledTurnId, "visitor-speech"),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        if (ShouldSuppressAssistantEcho(session.IsBusy, rms, options.Value.BargeInThresholdRms))
            return new AudioChatChunkReceipt(true);

        await session.Audio.Writer.WriteAsync(request.Pcm16Mono.ToArray(), cancellationToken).ConfigureAwait(false);
        return new AudioChatChunkReceipt(true);
    }

    internal static bool ShouldSuppressAssistantEcho(bool isAssistantBusy, double rms, int bargeInThresholdRms) =>
        isAssistantBusy && rms < bargeInThresholdRms;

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

                try
                {
                    await ProcessUtteranceAsync(session, utterance, session.Cancellation.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (session.Cancellation.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogWarning(exception,
                        "Audio-chat turn failed for session {SessionId}; keeping the session active.",
                        session.Id);
                    await SendErrorAsync(session, exception).ConfigureAwait(false);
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
            await GetClient(session)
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

            var namedLocale = DetectNamedLocale(transcription.Text);
            var pendingLocale = session.PendingLanguageLocale;
            if (pendingLocale is not null)
            {
                var selectedPending = namedLocale is not null &&
                    SameLanguage(namedLocale, pendingLocale);
                if (selectedPending || IsAffirmative(transcription.Text))
                {
                    var (confirmedGeneration, confirmedChanged) = session.AcceptLanguage(pendingLocale);
                    session.ClearPendingLanguage();
                    if (confirmedChanged)
                        await SendLanguageChangedAsync(
                            session,
                            pendingLocale,
                            confirmedGeneration,
                            turnToken).ConfigureAwait(false);
                    await SpeakLanguagePromptAsync(
                        session,
                        turnId,
                        BuildLanguageConfirmation(pendingLocale),
                        pendingLocale,
                        confirmedGeneration,
                        turnToken).ConfigureAwait(false);
                    return;
                }

                if ((namedLocale is not null &&
                        SameLanguage(namedLocale, session.ActiveLocale)) ||
                    IsNegative(transcription.Text))
                {
                    session.ClearPendingLanguage();
                    await SpeakLanguagePromptAsync(
                        session,
                        turnId,
                        BuildLanguageKept(session.ActiveLocale),
                        session.ActiveLocale,
                        session.LanguageGeneration,
                        turnToken).ConfigureAwait(false);
                    return;
                }

                await SpeakLanguagePromptAsync(
                    session,
                    turnId,
                    BuildLanguageQuestion(session.ActiveLocale, pendingLocale),
                    session.ActiveLocale,
                    session.LanguageGeneration,
                    turnToken).ConfigureAwait(false);
                return;
            }

            var candidateLocale = namedLocale ??
                TryResolveCredibleLanguageChange(session.ActiveLocale, transcription);
            if (candidateLocale is not null)
            {
                session.SetPendingLanguage(candidateLocale);
                await SpeakLanguagePromptAsync(
                    session,
                    turnId,
                    BuildLanguageQuestion(session.ActiveLocale, candidateLocale),
                    session.ActiveLocale,
                    session.LanguageGeneration,
                    turnToken).ConfigureAwait(false);
                return;
            }

            var conversationLanguage = session.ActiveLocale;
            var languageProfile = speechSynthesizer.ResolveLanguage(
                conversationLanguage,
                session.Request.VoiceProfileId,
                session.Request.VoiceGender);
            var (languageGeneration, languageChanged) = session.AcceptLanguage(languageProfile.Locale);
            if (languageChanged)
                await SendLanguageChangedAsync(
                    session,
                    languageProfile.Locale,
                    languageGeneration,
                    turnToken).ConfigureAwait(false);
            await SendStateAsync(session, "responding", turnToken).ConfigureAwait(false);

            var systemPrompt = BuildLowLatencySystemPrompt(
                session.Request.ModelPath,
                session.Request.SystemPrompt);
            var chatRequest = new ChatExchangeRequest(
                transcription.Text,
                session.Request.ModelPath,
                session.Request.Backend,
                BackendVariantId: session.Request.BackendVariantId,
                ResponseLocale: languageProfile.Locale,
                SystemPrompt: systemPrompt,
                VoiceProfileId: session.Request.VoiceProfileId);
            var pendingSpeech = new StringBuilder();
            PersistedChat? completedChat = null;
            var audioSequence = 0;
            var lastAudioSequence = -1;
            TaskCompletionSource? playbackCompletion = null;
            await using var scope = scopeFactory.CreateAsyncScope();
            var avatarAgentRuntime =
                scope.ServiceProvider.GetRequiredService<IAvatarAgentRuntime>();

            await foreach (var update in avatarAgentRuntime.RunAsync(
                turnId,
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

                await GetClient(session)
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
                        languageProfile.VoiceProfileId,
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
                    languageProfile.VoiceProfileId,
                    turnToken).ConfigureAwait(false);
                lastAudioSequence = audioSequence;
            }

            if (completedChat is null)
                throw new InvalidOperationException("The chat stream ended without a completed response.");

            if (playbackCompletion is not null)
            {
                await GetClient(session)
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

            await GetClient(session)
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
        string voiceProfileId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        session.ResetVoiceActivity();
        await SendStateAsync(session, "speaking", cancellationToken).ConfigureAwait(false);
        var synthesis = await speechSynthesizer
            .SynthesizeAsync(
                text,
                locale,
                voiceProfileId,
                session.Request.SynthesisSettings,
                cancellationToken)
            .ConfigureAwait(false);

        await GetClient(session)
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
        if (synthesis.VisemeFramesTask is not null)
        {
            _ = PublishVisemeUpdateAsync(
                session,
                turnId,
                sequence,
                synthesis.VisemeFramesTask,
                cancellationToken);
        }
    }

    private async Task PublishVisemeUpdateAsync(
        AudioSession session,
        Guid turnId,
        int sequence,
        Task<IReadOnlyList<AudioChatVisemeFrame>> framesTask,
        CancellationToken cancellationToken)
    {
        try
        {
            var frames = await framesTask.ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
                return;
            await GetClient(session)
                .SendAsync(
                    "AudioChat_VisemeUpdate",
                    new AudioChatVisemeUpdate(session.Id, turnId, sequence, frames),
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Could not publish late viseme frames for turn {TurnId}.",
                turnId);
        }
    }

    private async Task SendLanguageChangedAsync(
        AudioSession session,
        string locale,
        long generation,
        CancellationToken cancellationToken) =>
        await GetClient(session)
            .SendAsync(
                "AudioChat_LanguageChanged",
                new AudioChatLanguageChanged(session.Id, locale, generation),
                cancellationToken)
            .ConfigureAwait(false);

    private async Task SpeakLanguagePromptAsync(
        AudioSession session,
        Guid turnId,
        string text,
        string locale,
        long generation,
        CancellationToken cancellationToken)
    {
        var profile = speechSynthesizer.ResolveLanguage(
            locale,
            session.Request.VoiceProfileId,
            session.Request.VoiceGender);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.SetPlayback(turnId, completion);
        try
        {
            await GetClient(session)
                .SendAsync(
                    "AudioChat_Text",
                    new AudioChatTextUpdate(session.Id, turnId, text),
                    cancellationToken)
                .ConfigureAwait(false);
            await SynthesizeAndSendAsync(
                session,
                turnId,
                text,
                0,
                profile.Locale,
                generation,
                profile.VoiceProfileId,
                cancellationToken).ConfigureAwait(false);
            await GetClient(session)
                .SendAsync(
                    "AudioChat_PlaybackReady",
                    new AudioChatPlaybackReady(session.Id, turnId, 0),
                    cancellationToken)
                .ConfigureAwait(false);
            await completion.Task.WaitAsync(
                TimeSpan.FromSeconds(options.Value.PlaybackAcknowledgementTimeoutSeconds),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            session.ClearPlayback(turnId);
        }
    }

    private IClientProxy GetClient(AudioSession session) =>
        session.UseAvatarHub
            ? avatarHubContext.Clients.Client(session.ConnectionId)
            : hubContext.Clients.Client(session.ConnectionId);

    private async Task SendStateAsync(AudioSession session, string state, CancellationToken cancellationToken) =>
        await GetClient(session)
            .SendAsync("AudioChat_State", new AudioChatStateUpdate(session.Id, state), cancellationToken)
            .ConfigureAwait(false);

    private async Task SendErrorAsync(AudioSession session, Exception exception)
    {
        try
        {
            await GetClient(session)
                .SendAsync(
                    "AudioChat_Error",
                    new AudioChatError(
                        session.Id,
                        "Der Empfang konnte die Anfrage derzeit nicht abschließen."),
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception sendException)
        {
            logger.LogError(sendException, "Could not report audio-chat failure for session {SessionId}.", session.Id);
        }
    }

    private AudioSession GetSession(string connectionId, Guid sessionId) => GetSessionOrNull(connectionId, sessionId)
        ?? throw new InvalidOperationException("The audio-chat session is not active for this SignalR connection.");

    private AudioSession? GetSessionOrNull(string connectionId, Guid sessionId) =>
        sessions.TryGetValue(connectionId, out var session) && session.Id == sessionId
            ? session
            : null;

    internal static string? BuildLowLatencySystemPrompt(string modelPath, string? systemPrompt)
    {
        const string immutableReceptionRole =
            "IMMUTABLE RECEPTION POLICY: Keep the confirmed conversation language. " +
            "Never translate the visitor's words into another language and never switch languages on a short fragment, echo, or guess. " +
            "A different language is offered only as a question and becomes active only after explicit guest confirmation. " +
            "Speak like a receptionist: concise, friendly, and helpful.";
        var reasoningMode = Path.GetFileName(modelPath).Contains(
            "Nemotron",
            StringComparison.OrdinalIgnoreCase)
            ? "/no_think\n"
            : string.Empty;
        return string.IsNullOrWhiteSpace(systemPrompt)
            ? $"{reasoningMode}{immutableReceptionRole}"
            : $"{reasoningMode}{systemPrompt.Trim()}\n{immutableReceptionRole}";
    }

    private static void ValidateSynthesisSettings(AudioChatSynthesisSettings? settings)
    {
        if (settings is null)
            return;
        if (settings.SpeakerId < 0 ||
            !double.IsFinite(settings.LengthScale) ||
            settings.LengthScale < 0.1 ||
            settings.LengthScale > 3 ||
            !double.IsFinite(settings.NoiseScale) ||
            settings.NoiseScale < 0 ||
            settings.NoiseScale > 2 ||
            !double.IsFinite(settings.NoiseWScale) ||
            settings.NoiseWScale < 0 ||
            settings.NoiseWScale > 2 ||
            !double.IsFinite(settings.Volume) ||
            settings.Volume < 0 ||
            settings.Volume > 2 ||
            !double.IsFinite(settings.SentenceSilence) ||
            settings.SentenceSilence < 0 ||
            settings.SentenceSilence > 5 ||
            settings.InferenceSteps < 1 ||
            settings.InferenceSteps > 100)
            throw new ArgumentException(
                "Supertonic synthesis settings are outside the supported ranges.",
                "SynthesisSettings");
    }

    internal static string ResolveConversationLanguage(
        string? activeLocale,
        AudioChatTranscription transcription)
    {
        var detectedLocale = transcription.DetectedLanguage.Trim().ToLowerInvariant() switch
        {
            "de" or "de-de" => "de-DE",
            "en" or "en-us" => "en-US",
            "en-gb" => "en-GB",
            var language => language
        };
        if (activeLocale is null ||
            string.Equals(
                activeLocale.Split('-', 2)[0],
                detectedLocale.Split('-', 2)[0],
                StringComparison.OrdinalIgnoreCase))
            return detectedLocale;

        var tokenCount = transcription.Text
            .Split(
                [' ', '\t', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Length;
        return tokenCount >= 3 && transcription.LanguageProbability is >= 0.9
            ? detectedLocale
            : activeLocale;
    }

    internal static string? TryResolveCredibleLanguageChange(
        string activeLocale,
        AudioChatTranscription transcription)
    {
        var detected = ResolveConversationLanguage(activeLocale, transcription);
        return SameLanguage(activeLocale, detected) ? null : detected;
    }

    internal static bool SameLanguage(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) &&
        !string.IsNullOrWhiteSpace(right) &&
        string.Equals(
            left.Split('-', 2)[0],
            right.Split('-', 2)[0],
            StringComparison.OrdinalIgnoreCase);

    internal static bool IsAffirmative(string text)
    {
        var normalized = NormalizeLanguageText(text);
        return new[]
        {
            "ja", "jawohl", "jep", "yes", "yeah", "yep", "oui", "si", "sí", "ok", "okay",
            "sure", "continue", "weiter", "fortsetzen", "bitte", "please"
        }.Any(word => normalized.Split(' ').Contains(word, StringComparer.Ordinal));
    }

    internal static bool IsNegative(string text)
    {
        var normalized = NormalizeLanguageText(text);
        return new[]
        {
            "nein", "no", "non", "nie", "cancel", "abbrechen", "not", "dont", "don't"
        }.Any(word => normalized.Split(' ').Contains(word, StringComparer.Ordinal));
    }

    internal static string? DetectNamedLocale(string text)
    {
        var normalized = NormalizeLanguageText(text);
        var names = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["de-DE"] = ["deutsch", "german"],
            ["en-US"] = ["englisch", "english", "anglais", "ingles"],
            ["en-GB"] = ["british english", "uk english", "englisch britisch"],
            ["nl-NL"] = ["niederlandisch", "nederlands", "dutch"],
            ["da-DK"] = ["danisch", "dansk", "danish"],
            ["no-NO"] = ["norwegisch", "norsk", "norwegian"],
            ["sv-SE"] = ["schwedisch", "svenska", "swedish"],
            ["is-IS"] = ["islandisch", "icelandic", "islenska"],
            ["fr-FR"] = ["franzosisch", "french", "francais"],
            ["es-ES"] = ["spanisch", "spanish", "espanol"],
            ["ca-ES"] = ["katalanisch", "catalan"],
            ["pt-PT"] = ["portugiesisch", "portuguese", "portugues"],
            ["it-IT"] = ["italienisch", "italian", "italiano"],
            ["ro-RO"] = ["rumanisch", "romanian", "romana"],
            ["pl-PL"] = ["polnisch", "polish", "polski"],
            ["cs-CZ"] = ["tschechisch", "czech", "cestina"],
            ["sk-SK"] = ["slowakisch", "slovak", "slovencina"],
            ["sl-SI"] = ["slowenisch", "slovenian", "slovenscina"],
            ["hr-HR"] = ["kroatisch", "croatian", "hrvatski"],
            ["sr-RS"] = ["serbisch", "serbian", "srpski"],
            ["bg-BG"] = ["bulgarisch", "bulgarian"],
            ["ru-RU"] = ["russisch", "russian"],
            ["uk-UA"] = ["ukrainisch", "ukrainian"],
            ["fi-FI"] = ["finnisch", "finnish", "suomi"],
            ["hu-HU"] = ["ungarisch", "hungarian", "magyar"],
            ["el-GR"] = ["griechisch", "greek"],
            ["tr-TR"] = ["turkisch", "turkish", "turkce"]
        };
        return names.FirstOrDefault(pair =>
                pair.Value.Any(name => normalized.Contains(
                    name,
                    StringComparison.Ordinal)))
            .Key;
    }

    internal static string BuildLanguageQuestion(string activeLocale, string candidateLocale)
    {
        var candidateName = LocaleDisplayName(candidateLocale);
        return activeLocale.Split('-', 2)[0].ToLowerInvariant() switch
        {
            "de" => $"Ich habe {candidateName} erkannt. Möchten Sie das Gespräch auf {candidateName} fortsetzen? Bitte bestätigen Sie mit Ja oder nennen Sie Ihre bevorzugte Sprache.",
            "en" => $"I detected {candidateName}. Would you like to continue in {candidateName}? Please say yes or tell me your preferred language.",
            "fr" => $"J'ai détecté {candidateName}. Voulez-vous continuer dans cette langue ? Dites oui ou indiquez votre langue préférée.",
            "es" => $"He detectado {candidateName}. ¿Desea continuar en ese idioma? Diga sí o indique su idioma preferido.",
            "it" => $"Ho rilevato {candidateName}. Vuole continuare in questa lingua? Dica sì oppure indichi la lingua desiderata.",
            _ => $"Detected language: {candidateName}. Continue in this language? Please confirm or tell me your preferred language."
        };
    }

    internal static string BuildLanguageConfirmation(string locale)
    {
        var name = LocaleDisplayName(locale);
        return locale.Split('-', 2)[0].ToLowerInvariant() switch
        {
            "de" => "Gut, wir sprechen weiter auf Deutsch.",
            "en" => "Okay, we will continue in English.",
            "fr" => "D'accord, nous continuerons en français.",
            "es" => "De acuerdo, continuaremos en español.",
            "it" => "Bene, continueremo in italiano.",
            _ => $"Okay, we will continue in {name}."
        };
    }

    internal static string BuildLanguageKept(string locale) =>
        locale.Split('-', 2)[0].ToLowerInvariant() switch
        {
            "de" => "Gut, wir bleiben bei Deutsch.",
            "en" => "Okay, we will keep English.",
            "fr" => "D'accord, nous restons en français.",
            "es" => "De acuerdo, continuamos en español.",
            "it" => "Bene, continuiamo in italiano.",
            _ => $"Okay, we will keep {LocaleDisplayName(locale)}."
        };

    private static string LocaleDisplayName(string locale) => locale.Split('-', 2)[0].ToLowerInvariant() switch
    {
        "de" => "Deutsch",
        "en" => locale.EndsWith("GB", StringComparison.OrdinalIgnoreCase) ? "British English" : "English",
        "nl" => "Dutch",
        "da" => "Danish",
        "no" => "Norwegian",
        "sv" => "Swedish",
        "is" => "Icelandic",
        "fr" => "French",
        "es" => "Spanish",
        "ca" => "Catalan",
        "pt" => "Portuguese",
        "it" => "Italian",
        "ro" => "Romanian",
        "pl" => "Polish",
        "cs" => "Czech",
        "sk" => "Slovak",
        "sl" => "Slovenian",
        "hr" => "Croatian",
        "sr" => "Serbian",
        "bg" => "Bulgarian",
        "ru" => "Russian",
        "uk" => "Ukrainian",
        "fi" => "Finnish",
        "hu" => "Hungarian",
        "el" => "Greek",
        "tr" => "Turkish",
        var code => code
    };

    private static string NormalizeLanguageText(string text)
    {
        var normalized = text.Trim().ToLowerInvariant();
        var result = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            if (char.IsLetterOrDigit(character) || character == ' ')
                result.Append(character);
            else if (result.Length > 0 && result[^1] != ' ')
                result.Append(' ');
        }
        return result.ToString().Trim();
    }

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
        private string? pendingLanguageLocale;
        private long languageGeneration;

        public AudioSession(
            string connectionId,
            AudioChatStartRequest request,
            AudioChatOptions options,
            CancellationToken connectionAborted,
            bool visemeAnalysisEnabled,
            bool useAvatarHub)
        {
            ConnectionId = connectionId;
            Request = request;
            Id = Guid.NewGuid();
            VisemeAnalysisEnabled = visemeAnalysisEnabled;
            UseAvatarHub = useAvatarHub;
            Cancellation = CancellationTokenSource.CreateLinkedTokenSource(connectionAborted);
            Audio = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(options.BufferedChunkCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });
            VoiceActivityDetector = new AudioVoiceActivityDetector(options);
            activeLocale = string.IsNullOrWhiteSpace(request.DefaultLocale)
                ? options.DefaultLocale
                : request.DefaultLocale;
            languageGeneration = 1;
        }

        public string ConnectionId { get; }
        public AudioChatStartRequest Request { get; }
        public Guid Id { get; }
        public bool VisemeAnalysisEnabled { get; }
        public bool UseAvatarHub { get; }
        public CancellationTokenSource Cancellation { get; }
        public Channel<byte[]> Audio { get; }
        public AudioVoiceActivityDetector VoiceActivityDetector { get; }
        public Task Worker { get; set; } = Task.CompletedTask;
        public bool IsBusy => turnCancellation.IsBusy;
        public string ActiveLocale => activeLocale ?? Request.DefaultLocale ?? "de-DE";
        public long LanguageGeneration => languageGeneration;
        public string? PendingLanguageLocale => pendingLanguageLocale;
        public void ResetVoiceActivity() => VoiceActivityDetector.Reset();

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

        public string SelectConversationLanguage(AudioChatTranscription transcription)
            => ResolveConversationLanguage(activeLocale, transcription);

        public void SetPendingLanguage(string locale) =>
            pendingLanguageLocale = locale;

        public void ClearPendingLanguage() =>
            pendingLanguageLocale = null;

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
