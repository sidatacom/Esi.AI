using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Esi.AI.Models;

namespace Esi.AI.Studio.Services;

internal interface IAudioTranscriber
{
    AudioRuntimeComponentStatus GetStatus();
    Task<AudioChatTranscription> TranscribeAsync(ReadOnlyMemory<byte> pcm16Mono, CancellationToken cancellationToken);
}

internal interface IAudioSpeechSynthesizer
{
    AudioRuntimeComponentStatus GetStatus();
    AudioChatLanguageProfile ResolveLanguage(
        string detectedLanguage,
        string? voiceProfileId = null,
        string? voiceGender = null);
    Task<AudioSpeechSynthesisResult> SynthesizeAsync(
        string text,
        string locale,
        string? voiceProfileId,
        AudioChatSynthesisSettings? synthesisSettings,
        CancellationToken cancellationToken);
}

internal sealed record AudioSpeechSynthesisResult(
    byte[] Audio,
    int AudioDurationMilliseconds,
    IReadOnlyList<AudioChatPhonemeTiming> Phonemes,
    IReadOnlyList<AudioChatVisemeFrame> VisemeFrames);

internal sealed class WhisperCppTranscriber(
    IOptions<AudioChatOptions> options,
    IHostEnvironment environment,
    ILogger<WhisperCppTranscriber> logger) : IAudioTranscriber
{
    public AudioRuntimeComponentStatus GetStatus()
    {
        var executable = AudioRuntimePathResolver.ResolveExecutable(options.Value.WhisperExecutablePath, environment.ContentRootPath);
        if (executable is null)
            return new(false, "whisper-cli was not found. Configure AudioChat:WhisperExecutablePath.");

        var model = AudioRuntimePathResolver.ResolveModel(options.Value.WhisperModelPath, environment.ContentRootPath);
        if (model is null)
            return new(false, "The Whisper model file was not found. Configure AudioChat:WhisperModelPath.");
        if (options.Value.WhisperUseVad &&
            AudioRuntimePathResolver.ResolveModel(
                options.Value.WhisperVadModelPath,
                environment.ContentRootPath) is null)
            return new(false, "The Whisper VAD model file was not found. Configure AudioChat:WhisperVadModelPath.");

        if (Path.GetFileName(model).Contains(".en.", StringComparison.OrdinalIgnoreCase))
            return new(false, "Avatar audio chat requires a multilingual Whisper model, not an English-only .en model.");

        return new(true, null);
    }

    public async Task<AudioChatTranscription> TranscribeAsync(
        ReadOnlyMemory<byte> pcm16Mono,
        CancellationToken cancellationToken)
    {
        var status = GetStatus();
        if (!status.IsReady)
            throw new InvalidOperationException(status.Issue);
        if (pcm16Mono.IsEmpty || pcm16Mono.Length % sizeof(short) != 0)
            throw new ArgumentException("Whisper input must contain non-empty PCM16 audio.", nameof(pcm16Mono));

        var executable = AudioRuntimePathResolver.ResolveExecutable(options.Value.WhisperExecutablePath, environment.ContentRootPath)!;
        var model = AudioRuntimePathResolver.ResolveModel(options.Value.WhisperModelPath, environment.ContentRootPath)!;
        var temporaryDirectory = CreateTemporaryDirectory();
        var inputPath = Path.Combine(temporaryDirectory, "utterance.wav");
        var outputPrefix = Path.Combine(temporaryDirectory, "transcript");
        var outputPath = $"{outputPrefix}.txt";
        var jsonOutputPath = $"{outputPrefix}.json";

        try
        {
            var wave = PcmAudio.CreateWave(pcm16Mono.Span, options.Value.SampleRate);
            await File.WriteAllBytesAsync(inputPath, wave, cancellationToken).ConfigureAwait(false);

            var startInfo = CreateProcessStartInfo(executable);
            if (!string.IsNullOrWhiteSpace(options.Value.WhisperVulkanDevice))
                startInfo.Environment["GGML_VK_VISIBLE_DEVICES"] = options.Value.WhisperVulkanDevice;
            startInfo.ArgumentList.Add("-m");
            startInfo.ArgumentList.Add(model);
            startInfo.ArgumentList.Add("-f");
            startInfo.ArgumentList.Add(inputPath);
            startInfo.ArgumentList.Add("-l");
            startInfo.ArgumentList.Add("auto");
            startInfo.ArgumentList.Add("-t");
            startInfo.ArgumentList.Add(options.Value.WhisperThreads.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("-bs");
            startInfo.ArgumentList.Add(options.Value.WhisperBeamSize.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("-bo");
            startInfo.ArgumentList.Add(options.Value.WhisperBestOf.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("-et");
            startInfo.ArgumentList.Add(options.Value.WhisperEntropyThreshold.ToString("R", CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("-lpt");
            startInfo.ArgumentList.Add(options.Value.WhisperLogProbabilityThreshold.ToString("R", CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("-nth");
            startInfo.ArgumentList.Add(options.Value.WhisperNoSpeechThreshold.ToString("R", CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("-sns");
            if (options.Value.WhisperUseVad)
            {
                var vadModel = AudioRuntimePathResolver.ResolveModel(
                    options.Value.WhisperVadModelPath,
                    environment.ContentRootPath)!;
                startInfo.ArgumentList.Add("--vad");
                startInfo.ArgumentList.Add("-vm");
                startInfo.ArgumentList.Add(vadModel);
                startInfo.ArgumentList.Add("-vt");
                startInfo.ArgumentList.Add(options.Value.WhisperVadThreshold.ToString("R", CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("-vspd");
                startInfo.ArgumentList.Add(options.Value.WhisperVadMinimumSpeechMilliseconds.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("-vsd");
                startInfo.ArgumentList.Add(options.Value.WhisperVadMinimumSilenceMilliseconds.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("-vp");
                startInfo.ArgumentList.Add(options.Value.WhisperVadSpeechPaddingMilliseconds.ToString(CultureInfo.InvariantCulture));
            }
            startInfo.ArgumentList.Add("-otxt");
            startInfo.ArgumentList.Add("-oj");
            startInfo.ArgumentList.Add("-of");
            startInfo.ArgumentList.Add(outputPrefix);

            var result = await AudioProcessRunner.RunAsync(startInfo, null, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
                throw new AudioRuntimeException($"whisper-cli exited with code {result.ExitCode}: {result.StandardError}");
            if (!File.Exists(outputPath) || !File.Exists(jsonOutputPath))
                throw new AudioRuntimeException("whisper-cli completed without producing transcript and language JSON files.");

            var transcript = (await File.ReadAllTextAsync(outputPath, cancellationToken).ConfigureAwait(false)).Trim();
            var metadata = await File.ReadAllTextAsync(jsonOutputPath, cancellationToken).ConfigureAwait(false);
            return ParseTranscription(transcript, metadata);
        }
        finally
        {
            DeleteTemporaryDirectory(temporaryDirectory);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "esi-ai-audio", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private void DeleteTemporaryDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException exception)
        {
            logger.LogWarning(exception, "Could not remove temporary Whisper audio directory {Path}.", path);
        }
        catch (UnauthorizedAccessException exception)
        {
            logger.LogWarning(exception, "Could not remove temporary Whisper audio directory {Path}.", path);
        }
    }

    private static ProcessStartInfo CreateProcessStartInfo(string executable) => new(executable)
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true
    };

    internal static AudioChatTranscription ParseTranscription(string transcript, string metadataJson)
    {
        if (string.IsNullOrWhiteSpace(transcript))
            return new AudioChatTranscription(string.Empty, "unknown");

        try
        {
            using var document = JsonDocument.Parse(metadataJson);
            var root = document.RootElement;
            var languageElement = TryGetProperty(root, "result", "language")
                ?? TryGetProperty(root, "detected_language")
                ?? TryGetProperty(root, "language_detection", "language")
                ?? TryGetProperty(root, "language");
            if (languageElement is not { ValueKind: JsonValueKind.String })
                throw new AudioRuntimeException("Whisper JSON did not contain the detected language.");

            var detectedLanguage = languageElement.Value.GetString()?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(detectedLanguage) ||
                detectedLanguage is "auto" or "unknown" ||
                detectedLanguage.Any(character => character is < 'a' or > 'z') ||
                detectedLanguage.Length is < 2 or > 3)
            {
                throw new AudioRuntimeException(
                    $"Whisper returned an invalid detected language '{detectedLanguage}'.");
            }

            double? probability = null;
            var probabilityElement = TryGetProperty(root, "language_detection", "probability")
                ?? TryGetProperty(root, "detected_language_probability");
            if (probabilityElement is { ValueKind: JsonValueKind.Number } &&
                probabilityElement.Value.TryGetDouble(out var detectedProbability) &&
                double.IsFinite(detectedProbability) &&
                detectedProbability is >= 0 and <= 1)
            {
                probability = detectedProbability;
            }

            return new AudioChatTranscription(transcript.Trim(), detectedLanguage, probability);
        }
        catch (JsonException exception)
        {
            throw new AudioRuntimeException($"Whisper language JSON could not be parsed: {exception.Message}");
        }
    }

    private static JsonElement? TryGetProperty(
        JsonElement root,
        string objectName,
        string? propertyName = null)
    {
        if (!root.TryGetProperty(objectName, out var value))
            return null;
        if (propertyName is null)
            return value;
        return value.ValueKind is JsonValueKind.Object && value.TryGetProperty(propertyName, out var nested)
            ? nested
            : null;
    }
}

internal sealed class PiperTtsSynthesizer(
    IOptions<AudioChatOptions> options,
    IHostEnvironment environment,
    ILogger<PiperTtsSynthesizer> logger) : IAudioSpeechSynthesizer
{
    public AudioRuntimeComponentStatus GetStatus()
    {
        var executable = AudioRuntimePathResolver.ResolveExecutable(options.Value.PiperExecutablePath, environment.ContentRootPath);
        if (executable is null)
            return new(false, "piper was not found. Configure AudioChat:PiperExecutablePath.");

        try
        {
            ResolveLanguage(options.Value.DefaultLocale);
            return new(true, null);
        }
        catch (InvalidOperationException exception)
        {
            return new(false, exception.Message);
        }
    }

    public AudioChatLanguageProfile ResolveLanguage(
        string detectedLanguage,
        string? voiceProfileId = null,
        string? voiceGender = null)
    {
        if (string.IsNullOrWhiteSpace(detectedLanguage))
            throw new InvalidOperationException("A detected language is required for TTS selection.");

        var language = detectedLanguage.Trim().ToLowerInvariant();
        var configuredProfiles = GetConfiguredProfiles();
        var targetLocale = language switch
        {
            "de" or "de-de" => "de-DE",
            "en" or "en-us" => "en-US",
            "en-gb" => "en-GB",
            "nl" or "nl-nl" => "nl-NL",
            "da" or "da-dk" => "da-DK",
            "no" or "no-no" => "no-NO",
            "sv" or "sv-se" => "sv-SE",
            "is" or "is-is" => "is-IS",
            "fr" or "fr-fr" => "fr-FR",
            "es" or "es-es" => "es-ES",
            "ca" or "ca-es" => "ca-ES",
            "pt" or "pt-pt" => "pt-PT",
            "it" or "it-it" => "it-IT",
            "ro" or "ro-ro" => "ro-RO",
            "pl" or "pl-pl" => "pl-PL",
            "cs" or "cs-cz" => "cs-CZ",
            "sk" or "sk-sk" => "sk-SK",
            "sl" or "sl-si" => "sl-SI",
            "hr" or "hr-hr" => "hr-HR",
            "sr" or "sr-rs" => "sr-RS",
            "bg" or "bg-bg" => "bg-BG",
            "ru" or "ru-ru" => "ru-RU",
            "uk" or "uk-ua" => "uk-UA",
            "fi" or "fi-fi" => "fi-FI",
            "hu" or "hu-hu" => "hu-HU",
            "el" or "el-gr" => "el-GR",
            "tr" or "tr-tr" => "tr-TR",
            _ => language.Replace('_', '-')
        };

        AudioChatPiperVoiceOptions? requestedProfile = null;
        if (!string.IsNullOrWhiteSpace(voiceProfileId))
        {
            requestedProfile = configuredProfiles
                .Select(profile => profile.Value)
                .FirstOrDefault(profile =>
                    string.Equals(profile.VoiceProfileId, voiceProfileId, StringComparison.OrdinalIgnoreCase));
        }
        if (requestedProfile is not null &&
            !string.IsNullOrWhiteSpace(requestedProfile.Locale) &&
            string.Equals(
                requestedProfile.Locale.Split('-', 2)[0],
                targetLocale.Split('-', 2)[0],
                StringComparison.OrdinalIgnoreCase))
        {
            targetLocale = requestedProfile.Locale;
        }

        var matches = configuredProfiles
            .Where(profile => string.Equals(
                string.IsNullOrWhiteSpace(profile.Value.Locale) ? profile.Key : profile.Value.Locale,
                targetLocale,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length == 0)
        {
            var languagePrefix = targetLocale.Split('-', 2)[0];
            matches = configuredProfiles
                .Where(profile =>
                {
                    var locale = string.IsNullOrWhiteSpace(profile.Value.Locale)
                        ? profile.Key
                        : profile.Value.Locale;
                    return string.Equals(locale.Split('-', 2)[0], languagePrefix, StringComparison.OrdinalIgnoreCase);
                })
                .ToArray();
        }
        if (matches.Length == 0)
            throw new InvalidOperationException(
                $"No Piper voice profile is configured for detected language '{detectedLanguage}'.");

        var effectiveGender = voiceGender;
        if (string.IsNullOrWhiteSpace(effectiveGender) &&
            requestedProfile is not null &&
            !string.IsNullOrWhiteSpace(requestedProfile.Gender))
            effectiveGender = requestedProfile.Gender;
        if (!string.IsNullOrWhiteSpace(effectiveGender))
        {
            var genderMatches = matches.Where(match =>
                string.Equals(match.Value.Gender, effectiveGender, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (genderMatches.Length > 0)
                matches = genderMatches;
        }
        if (!string.IsNullOrWhiteSpace(voiceProfileId))
        {
            var explicitProfile = matches.FirstOrDefault(match =>
                string.Equals(match.Value.VoiceProfileId, voiceProfileId, StringComparison.OrdinalIgnoreCase));
            if (explicitProfile.Value is not null)
                matches = [explicitProfile];
        }

        var (localeKey, voice) = matches[0];
        var locale = string.IsNullOrWhiteSpace(voice.Locale) ? localeKey : voice.Locale;
        var model = AudioRuntimePathResolver.ResolveModel(
            voice.ModelPath,
            environment.ContentRootPath);
        if (model is null)
            throw new InvalidOperationException(
                $"The Piper voice model for locale '{locale}' was not found at '{voice.ModelPath}'.");

        return new AudioChatLanguageProfile(
            locale,
            string.IsNullOrWhiteSpace(voice.VoiceProfileId) ? locale : voice.VoiceProfileId,
            "piper",
            voice.PhonemeAlphabet,
            voice.ModelChecksum,
            voice.MappingVersion,
            true);
    }

    public async Task<AudioSpeechSynthesisResult> SynthesizeAsync(
        string text,
        string locale,
        string? voiceProfileId,
        AudioChatSynthesisSettings? synthesisSettings,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var status = GetStatus();
        if (!status.IsReady)
            throw new InvalidOperationException(status.Issue);

        var executable = AudioRuntimePathResolver.ResolveExecutable(options.Value.PiperExecutablePath, environment.ContentRootPath)!;
        var configuredProfiles = GetConfiguredProfiles();
        var voice = string.IsNullOrWhiteSpace(voiceProfileId)
            ? configuredProfiles.Single(item =>
                string.Equals(item.Key, locale, StringComparison.OrdinalIgnoreCase)).Value
            : configuredProfiles
                .Where(item => string.Equals(item.Value.VoiceProfileId, voiceProfileId, StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Value)
                .SingleOrDefault()
            ?? throw new InvalidOperationException(
                $"The Piper voice profile '{voiceProfileId}' is not configured.");
        var model = AudioRuntimePathResolver.ResolveModel(
            voice.ModelPath,
            environment.ContentRootPath)
            ?? throw new InvalidOperationException(
                $"The Piper voice model for locale '{locale}' is no longer available.");
        var temporaryDirectory = Path.Combine(Path.GetTempPath(), "esi-ai-audio", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryDirectory);
        var outputPath = Path.Combine(temporaryDirectory, "speech.wav");
        var timingPath = Path.Combine(temporaryDirectory, "speech-timing.json");

        try
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--model");
            startInfo.ArgumentList.Add(model);
            startInfo.ArgumentList.Add("-f");
            startInfo.ArgumentList.Add(outputPath);
            startInfo.ArgumentList.Add("--output-timing");
            startInfo.ArgumentList.Add(timingPath);
            startInfo.ArgumentList.Add("--timing-format");
            startInfo.ArgumentList.Add("json");
            var settings = synthesisSettings ?? new AudioChatSynthesisSettings();
            if (settings.SpeakerId is int speakerId)
            {
                startInfo.ArgumentList.Add("--speaker-id");
                startInfo.ArgumentList.Add(speakerId.ToString(CultureInfo.InvariantCulture));
            }
            startInfo.ArgumentList.Add("--length-scale");
            startInfo.ArgumentList.Add(settings.LengthScale.ToString("R", CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--noise-scale");
            startInfo.ArgumentList.Add(settings.NoiseScale.ToString("R", CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--noise-w-scale");
            startInfo.ArgumentList.Add(settings.NoiseWScale.ToString("R", CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--normalize-audio");
            startInfo.ArgumentList.Add(settings.NormalizeAudio ? "true" : "false");
            startInfo.ArgumentList.Add("--volume");
            startInfo.ArgumentList.Add(settings.Volume.ToString("R", CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--sentence-silence");
            startInfo.ArgumentList.Add(settings.SentenceSilence.ToString("R", CultureInfo.InvariantCulture));

            var result = await AudioProcessRunner.RunAsync(startInfo, text, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
                throw new AudioRuntimeException($"piper exited with code {result.ExitCode}: {result.StandardError}");
            if (!File.Exists(outputPath))
                throw new AudioRuntimeException("piper completed without producing its WAV output.");
            if (!File.Exists(timingPath))
                throw new AudioRuntimeException("piper completed without producing phoneme timing output.");

            var audio = await File.ReadAllBytesAsync(outputPath, cancellationToken).ConfigureAwait(false);
            if (audio.Length < 44 || !audio.AsSpan(0, 4).SequenceEqual("RIFF"u8))
                throw new AudioRuntimeException("piper produced an invalid WAV file.");

            var timingJson = await File.ReadAllTextAsync(timingPath, cancellationToken).ConfigureAwait(false);
            var phonemes = PiperPhonemeTimingValidator.ParseAndValidate(timingJson, audio);
            var audioDurationMilliseconds = WaveAudioMetadata.GetDurationMilliseconds(audio);
            var visemeFrames = OculusVisemeMapper.CreateFrames(phonemes, audioDurationMilliseconds);
            return new AudioSpeechSynthesisResult(
                audio,
                audioDurationMilliseconds,
                phonemes,
                visemeFrames);
        }
        finally
        {
            try
            {
                Directory.Delete(temporaryDirectory, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (IOException exception)
            {
                logger.LogWarning(exception, "Could not remove temporary Piper audio directory {Path}.", temporaryDirectory);
            }
            catch (UnauthorizedAccessException exception)
            {
                logger.LogWarning(exception, "Could not remove temporary Piper audio directory {Path}.", temporaryDirectory);
            }
        }
    }

    internal IReadOnlyList<KeyValuePair<string, AudioChatPiperVoiceOptions>> GetConfiguredProfiles()
    {
        if (options.Value.PiperVoices.Count > 0)
            return options.Value.PiperVoices.ToArray();

        var locale = string.IsNullOrWhiteSpace(options.Value.DefaultLocale)
            ? "de-DE"
            : options.Value.DefaultLocale;
        return
        [
            new KeyValuePair<string, AudioChatPiperVoiceOptions>(
                locale,
                new AudioChatPiperVoiceOptions
                {
                    ModelPath = options.Value.PiperModelPath,
                    VoiceProfileId = locale,
                    PhonemeAlphabet = "piper",
                    MappingVersion = 1
                })
        ];
    }
}

internal sealed record AudioProcessResult(int ExitCode, string StandardOutput, string StandardError);

internal sealed class AudioRuntimeException(string message) : InvalidOperationException(message);

internal static class AudioProcessRunner
{
    public static async Task<AudioProcessResult> RunAsync(
        ProcessStartInfo startInfo,
        string? standardInput,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new AudioRuntimeException($"Could not start audio runtime '{startInfo.FileName}'.");

        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = process.StandardError.ReadToEndAsync();
        try
        {
            if (standardInput is not null)
            {
                await process.StandardInput.WriteLineAsync(standardInput.AsMemory(), cancellationToken).ConfigureAwait(false);
                process.StandardInput.Close();
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(standardOutputTask, standardErrorTask).ConfigureAwait(false);
            throw;
        }

        var standardOutput = await standardOutputTask.ConfigureAwait(false);
        var standardError = await standardErrorTask.ConfigureAwait(false);
        return new AudioProcessResult(process.ExitCode, standardOutput, standardError.Trim());
    }
}
