namespace Esi.AI.Models;

/// <summary>Starts a continuous audio-chat session for an existing persisted chat.</summary>
/// <param name="ChatId">The persisted chat to continue.</param>
/// <param name="ModelPath">The loaded chat model path.</param>
/// <param name="Backend">The selected chat backend.</param>
/// <param name="BackendVariantId">The selected backend route, when applicable.</param>
public sealed record AudioChatStartRequest(
    Guid ChatId,
    string ModelPath,
    string Backend,
    string? BackendVariantId = null,
    string? SystemPrompt = null,
    string? VoiceProfileId = null,
    string? VoiceGender = null,
    string? DefaultLocale = null,
    AudioChatSynthesisSettings? SynthesisSettings = null);

/// <summary>Configures the complete Supertonic synthesis parameter set for one audio-chat session.</summary>
/// <param name="SpeakerId">The optional speaker index for multi-speaker models.</param>
/// <param name="LengthScale">The duration multiplier; values above one speak more slowly.</param>
/// <param name="NoiseScale">The stochastic phoneme noise amount.</param>
/// <param name="NoiseWScale">The stochastic duration noise amount.</param>
/// <param name="NormalizeAudio">Whether synthesized audio is peak-normalized before encoding.</param>
/// <param name="Volume">The post-synthesis linear volume multiplier.</param>
/// <param name="SentenceSilence">Silence added between sentences in seconds.</param>
public sealed record AudioChatSynthesisSettings(
    int? SpeakerId = null,
    double LengthScale = 1,
    double NoiseScale = 0.5,
    double NoiseWScale = 0.333,
    bool NormalizeAudio = true,
    double Volume = 1,
    double SentenceSilence = 0,
    int InferenceSteps = 4);

/// <summary>Contains one little-endian, signed 16-bit mono PCM microphone chunk.</summary>
/// <param name="SessionId">The active audio-chat session.</param>
/// <param name="Pcm16Mono">Audio sampled at the rate reported by the session.</param>
public sealed record AudioChatAudioChunkRequest(Guid SessionId, byte[] Pcm16Mono);

/// <summary>Requests a synthesized greeting for an already active audio-chat session.</summary>
public sealed record AudioChatGreetingRequest(Guid SessionId, string Text, string? Locale = null);

/// <summary>Describes the audio format and limits for an active session.</summary>
public sealed record AudioChatSessionInfo(
    Guid SessionId,
    int SampleRate,
    string InputFormat,
    int MaximumChunkBytes);

/// <summary>Reports whether the configured speech runtimes and models are available.</summary>
public sealed record AudioChatRuntimeReadiness(
    bool IsReady,
    bool WhisperReady,
    string? WhisperIssue,
    bool TtsReady,
    string? TtsIssue,
    string? ConfigurationIssue,
    int SampleRate,
    int MaximumChunkBytes,
    bool VisemeAnalyzerReady = false,
    string? VisemeAnalyzerIssue = null);

/// <summary>Reports whether a microphone chunk was queued for processing.</summary>
public sealed record AudioChatChunkReceipt(bool Accepted, string? Reason = null);

/// <summary>Reports an audio-chat state transition to the terminal client.</summary>
public sealed record AudioChatStateUpdate(Guid SessionId, string State);

/// <summary>Contains structured multilingual speech-recognition output for one utterance.</summary>
/// <param name="Text">The recognized transcript.</param>
/// <param name="DetectedLanguage">The Whisper ISO language identifier.</param>
/// <param name="LanguageProbability">The model probability for the detected language, when available.</param>
public sealed record AudioChatTranscription(
    string Text,
    string DetectedLanguage,
    double? LanguageProbability = null);

/// <summary>Contains the recognized text and language for one detected speech turn.</summary>
public sealed record AudioChatTranscriptUpdate(
    Guid SessionId,
    Guid TurnId,
    string Text,
    string? DetectedLanguage = null,
    double? LanguageProbability = null);

/// <summary>Signals an accepted conversation-language change.</summary>
/// <param name="SessionId">The active audio-chat session.</param>
/// <param name="Locale">The validated BCP 47 voice locale.</param>
/// <param name="LanguageGeneration">The monotonic generation owning subsequent assistant audio.</param>
public sealed record AudioChatLanguageChanged(Guid SessionId, string Locale, long LanguageGeneration);

/// <summary>Contains an incremental assistant-text update for one speech turn.</summary>
public sealed record AudioChatTextUpdate(Guid SessionId, Guid TurnId, string Delta);

/// <summary>Contains one synthesized WAV chunk and optional playback-relative viseme cues.</summary>
/// <param name="SessionId">The active audio-chat session.</param>
/// <param name="TurnId">The assistant turn that produced the audio.</param>
/// <param name="Sequence">The zero-based order of this chunk within the turn.</param>
/// <param name="ContentType">The audio media type.</param>
/// <param name="Data">The synthesized WAV bytes.</param>
/// <param name="AudioDurationMilliseconds">The WAV duration rounded up to milliseconds.</param>
/// <param name="VisemeCues">Cue intervals relative to this WAV chunk, or null when unavailable.</param>
/// <param name="Locale">The validated locale used to synthesize the chunk.</param>
/// <param name="LanguageGeneration">The session language generation that owns the chunk.</param>
/// <param name="VisemeFrames">Playback-relative Oculus-15 viseme frames, or null for legacy chunks.</param>
public sealed record AudioChatAudioChunk(
    Guid SessionId,
    Guid TurnId,
    int Sequence,
    string ContentType,
    byte[] Data,
    int AudioDurationMilliseconds = 0,
    IReadOnlyList<AudioChatVisemeCue>? VisemeCues = null,
    string? Locale = null,
    long LanguageGeneration = 0,
    IReadOnlyList<AudioChatVisemeFrame>? VisemeFrames = null);

/// <summary>Replaces the viseme timeline for audio that has already started playing.</summary>
public sealed record AudioChatVisemeUpdate(
    Guid SessionId,
    Guid TurnId,
    int Sequence,
    IReadOnlyList<AudioChatVisemeFrame> VisemeFrames);

/// <summary>One normalized mouth-shape interval on an audio-chunk-relative timeline.</summary>
/// <param name="OffsetMilliseconds">The interval start from the associated WAV chunk's beginning.</param>
/// <param name="DurationMilliseconds">The interval length in milliseconds.</param>
/// <param name="VisemeId">A stable renderer-independent mouth-shape identifier.</param>
/// <param name="Weight">The normalized target weight from 0 to 1.</param>
public sealed record AudioChatVisemeCue(
    int OffsetMilliseconds,
    int DurationMilliseconds,
    string VisemeId,
    float Weight);

/// <summary>Describes one validated TTS voice and phoneme-mapping profile.</summary>
/// <param name="Locale">The BCP 47 locale emitted by the profile.</param>
/// <param name="VoiceProfileId">The stable voice/profile identifier.</param>
/// <param name="TtsBackend">The explicitly selected speech-synthesis backend.</param>
/// <param name="PhonemeAlphabet">The phoneme alphabet emitted by the voice.</param>
/// <param name="ModelChecksum">The pinned voice-model checksum.</param>
/// <param name="MappingVersion">The phoneme-normalization and viseme-mapping version.</param>
/// <param name="IsReady">A value indicating whether the complete voice profile is usable.</param>
/// <param name="ReadinessIssue">The blocking readiness issue, when the profile is unavailable.</param>
public sealed record AudioChatLanguageProfile(
    string Locale,
    string VoiceProfileId,
    string TtsBackend,
    string PhonemeAlphabet,
    string ModelChecksum,
    int MappingVersion,
    bool IsReady,
    string? ReadinessIssue = null);

/// <summary>One normalized phoneme interval produced with synthesized audio.</summary>
/// <param name="Phoneme">The source phoneme emitted by the speech model.</param>
/// <param name="NormalizedIpa">The canonical IPA symbol used for viseme mapping.</param>
/// <param name="OffsetMilliseconds">The interval start from the beginning of the WAV chunk.</param>
/// <param name="DurationMilliseconds">The interval duration.</param>
public sealed record AudioChatPhonemeTiming(
    string Phoneme,
    string NormalizedIpa,
    int OffsetMilliseconds,
    int DurationMilliseconds);

/// <summary>One playback-relative frame for the 15 Oculus viseme channels.</summary>
/// <param name="OffsetMilliseconds">The frame start from the beginning of the associated WAV chunk.</param>
/// <param name="DurationMilliseconds">The interval duration.</param>
/// <param name="Weights">Fifteen normalized weights ordered by <see cref="AudioChatOculusVisemeIds.OrderedIds"/>.</param>
public sealed record AudioChatVisemeFrame(
    int OffsetMilliseconds,
    int DurationMilliseconds,
    IReadOnlyList<float> Weights);

/// <summary>Defines the canonical Oculus-15 viseme channel order used by AudioChat.</summary>
public static class AudioChatOculusVisemeIds
{
    /// <summary>Silence and relaxed mouth.</summary>
    public const string Silence = "viseme_sil";
    /// <summary>Bilabial closure.</summary>
    public const string Bilabial = "viseme_PP";
    /// <summary>Labiodental contact.</summary>
    public const string Labiodental = "viseme_FF";
    /// <summary>Interdental contact.</summary>
    public const string Interdental = "viseme_TH";
    /// <summary>Alveolar opening.</summary>
    public const string Alveolar = "viseme_DD";
    /// <summary>Velar opening.</summary>
    public const string Velar = "viseme_kk";
    /// <summary>Postalveolar or affricate shape.</summary>
    public const string Postalveolar = "viseme_CH";
    /// <summary>Sibilant shape.</summary>
    public const string Sibilant = "viseme_SS";
    /// <summary>Nasal or lateral shape.</summary>
    public const string NasalLateral = "viseme_nn";
    /// <summary>Rhotic shape.</summary>
    public const string Rhotic = "viseme_RR";
    /// <summary>Wide-open vowel.</summary>
    public const string WideVowel = "viseme_aa";
    /// <summary>Mid-front vowel.</summary>
    public const string MidVowel = "viseme_E";
    /// <summary>High-front vowel.</summary>
    public const string HighFrontVowel = "viseme_I";
    /// <summary>Mid-round vowel.</summary>
    public const string MidRoundVowel = "viseme_O";
    /// <summary>High-round vowel.</summary>
    public const string HighRoundVowel = "viseme_U";

    /// <summary>Gets the required number of viseme weights per frame.</summary>
    public const int Count = 15;

    /// <summary>Gets the stable channel IDs in serialized weight order.</summary>
    public static IReadOnlyList<string> OrderedIds { get; } = Array.AsReadOnly(
    [
        Silence,
        Bilabial,
        Labiodental,
        Interdental,
        Alveolar,
        Velar,
        Postalveolar,
        Sibilant,
        NasalLateral,
        Rhotic,
        WideVowel,
        MidVowel,
        HighFrontVowel,
        MidRoundVowel,
        HighRoundVowel
    ]);
}

/// <summary>Stable normalized mouth-shape identifiers used by AudioChat viseme cues.</summary>
public static class AudioChatVisemeIds
{
    /// <summary>Relaxed mouth during silence.</summary>
    public const string Neutral = "neutral";
    /// <summary>Closed lips for bilabial sounds.</summary>
    public const string Closed = "closed";
    /// <summary>Slightly open mouth with clenched teeth.</summary>
    public const string TeethClosed = "teethClosed";
    /// <summary>Open mouth for mid-open vowels.</summary>
    public const string Open = "open";
    /// <summary>Wide-open mouth.</summary>
    public const string WideOpen = "wideOpen";
    /// <summary>Slightly rounded mouth.</summary>
    public const string Rounded = "rounded";
    /// <summary>Puckered lips.</summary>
    public const string Pursed = "pursed";
    /// <summary>Upper teeth touch the lower lip.</summary>
    public const string TeethOnLowerLip = "teethOnLowerLip";
    /// <summary>Tongue raised behind the upper teeth.</summary>
    public const string TongueRaised = "tongueRaised";
}

/// <summary>Signals that the assistant response and its audio have completed.</summary>
public sealed record AudioChatTurnCompleted(Guid SessionId, Guid TurnId, PersistedChat Chat);

/// <summary>Signals that the active assistant turn was interrupted.</summary>
/// <param name="SessionId">The active audio-chat session.</param>
/// <param name="TurnId">The assistant turn that was cancelled.</param>
/// <param name="Reason">The deterministic cancellation reason.</param>
public sealed record AudioChatTurnCancelled(Guid SessionId, Guid TurnId, string Reason);

/// <summary>Signals that all audio chunks for one turn have been emitted.</summary>
/// <param name="SessionId">The active audio-chat session.</param>
/// <param name="TurnId">The assistant turn whose queue is complete.</param>
/// <param name="LastSequence">The final audio sequence to play.</param>
public sealed record AudioChatPlaybackReady(Guid SessionId, Guid TurnId, int LastSequence);

/// <summary>Reports an audio-chat failure to the terminal client.</summary>
public sealed record AudioChatError(Guid SessionId, string Message);
