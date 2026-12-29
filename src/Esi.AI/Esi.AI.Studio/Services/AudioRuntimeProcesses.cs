using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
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
    IReadOnlyList<AudioChatVisemeFrame> VisemeFrames,
    Task<IReadOnlyList<AudioChatVisemeFrame>>? VisemeFramesTask = null);

internal sealed class SupertonicTtsSynthesizer(
    IOptions<AudioChatOptions> options,
    IHostEnvironment environment,
    IAudioVisemeAnalyzer visemeAnalyzer,
    ILogger<SupertonicTtsSynthesizer> logger)
    : IAudioSpeechSynthesizer, IHostedService, IAsyncDisposable
{
    private readonly SemaphoreSlim startGate = new(1, 1);
    private readonly HttpClient httpClient = new();
    private Process? serverProcess;
    private bool disposed;

    public AudioRuntimeComponentStatus GetStatus()
    {
        var settings = options.Value;
        var python = AudioRuntimePathResolver.ResolveExecutable(
            settings.SupertonicPythonPath,
            environment.ContentRootPath);
        var script = Path.GetFullPath(
            Path.IsPathRooted(settings.SupertonicServerScriptPath)
                ? settings.SupertonicServerScriptPath
                : Path.Combine(environment.ContentRootPath, settings.SupertonicServerScriptPath));
        var modelDirectory = Path.GetFullPath(
            Path.IsPathRooted(settings.SupertonicModelDirectory)
                ? settings.SupertonicModelDirectory
                : Path.Combine(environment.ContentRootPath, settings.SupertonicModelDirectory));
        if (python is null)
            return new(false, "Supertonic Python runtime was not found.");
        if (!File.Exists(script))
            return new(false, "Supertonic server script was not found.");
        if (!Directory.Exists(modelDirectory) ||
            !File.Exists(Path.Combine(modelDirectory, "onnx", "duration_predictor.onnx")) ||
            !File.Exists(Path.Combine(modelDirectory, "onnx", "vocoder.onnx")))
            return new(false, "Supertonic 3 model assets are incomplete.");
        var visemeStatus = visemeAnalyzer.GetStatus();
        return visemeStatus.IsReady
            ? new(true, null)
            : visemeStatus;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var status = GetStatus();
        if (!status.IsReady)
            throw new InvalidOperationException(status.Issue);
        await startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await IsHealthyAsync(cancellationToken).ConfigureAwait(false))
                return;

            var settings = options.Value;
            var processStart = new ProcessStartInfo(
                AudioRuntimePathResolver.ResolveExecutable(
                    settings.SupertonicPythonPath,
                    environment.ContentRootPath)!)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            processStart.ArgumentList.Add(Path.GetFullPath(
                Path.IsPathRooted(settings.SupertonicServerScriptPath)
                    ? settings.SupertonicServerScriptPath
                    : Path.Combine(environment.ContentRootPath, settings.SupertonicServerScriptPath)));
            processStart.Environment["SUPERTONIC_MODEL_DIR"] = Path.GetFullPath(
                Path.IsPathRooted(settings.SupertonicModelDirectory)
                    ? settings.SupertonicModelDirectory
                    : Path.Combine(environment.ContentRootPath, settings.SupertonicModelDirectory));
            processStart.Environment["SUPERTONIC_HOST"] = "127.0.0.1";
            processStart.Environment["SUPERTONIC_PORT"] =
                settings.SupertonicPort.ToString(CultureInfo.InvariantCulture);
            serverProcess = Process.Start(processStart)
                ?? throw new InvalidOperationException("Supertonic server process did not start.");
            serverProcess.OutputDataReceived += (_, eventArgs) =>
            {
                if (!string.IsNullOrWhiteSpace(eventArgs.Data))
                    logger.LogInformation("Supertonic: {Message}", eventArgs.Data);
            };
            serverProcess.ErrorDataReceived += (_, eventArgs) =>
            {
                if (!string.IsNullOrWhiteSpace(eventArgs.Data))
                    logger.LogWarning("Supertonic: {Message}", eventArgs.Data);
            };
            serverProcess.BeginOutputReadLine();
            serverProcess.BeginErrorReadLine();

            var deadline = DateTime.UtcNow.AddMinutes(2);
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (serverProcess.HasExited)
                    throw new InvalidOperationException(
                        $"Supertonic exited during startup with code {serverProcess.ExitCode}.");
                if (await IsHealthyAsync(cancellationToken).ConfigureAwait(false))
                    return;
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }

            throw new TimeoutException("Supertonic did not become ready within two minutes.");
        }
        finally
        {
            startGate.Release();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) =>
        StopServerAsync(cancellationToken);

    public AudioChatLanguageProfile ResolveLanguage(
        string detectedLanguage,
        string? voiceProfileId = null,
        string? voiceGender = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(detectedLanguage);
        var locale = NormalizeLocale(detectedLanguage);
        var gender = string.Equals(voiceGender, "male", StringComparison.OrdinalIgnoreCase)
            ? "male"
            : "female";
        var profile = SelectVoiceProfile(voiceProfileId, gender);
        return new AudioChatLanguageProfile(
            locale,
            profile,
            "supertonic",
            "unicode",
            string.Empty,
            1,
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
        await StartAsync(cancellationToken).ConfigureAwait(false);
        var settings = synthesisSettings ?? new AudioChatSynthesisSettings();
        var language = SupertonicLanguage(locale);
        var speed = 1d / Math.Clamp(settings.LengthScale, 0.1, 3);
        var steps = Math.Clamp(
            settings.InferenceSteps > 0 ? settings.InferenceSteps : options.Value.SupertonicSteps,
            1,
            100);
        var voice = SelectVoiceProfile(voiceProfileId, "female");
        var response = await httpClient.PostAsJsonAsync(
            new Uri(new Uri(options.Value.SupertonicBaseAddress), "v1/tts"),
            new
            {
                text,
                voice,
                lang = language,
                speed,
                steps,
                silence_duration = settings.SentenceSilence,
                response_format = "wav"
            },
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var issue = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new AudioRuntimeException(
                $"Supertonic failed with status {(int)response.StatusCode}: {issue}");
        }

        var audio = ProcessWave(
            await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false),
            settings.Volume,
            settings.NormalizeAudio);
        var duration = WaveAudioMetadata.GetDurationMilliseconds(audio);
        var initialFrames = new[]
        {
            new AudioChatVisemeFrame(
                0,
                duration,
                [1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f])
        };
        var visemeFramesTask = AnalyzeVisemesAsync(audio, cancellationToken);
        return new AudioSpeechSynthesisResult(
            audio,
            duration,
            [],
            initialFrames,
            visemeFramesTask);
    }

    private async Task<IReadOnlyList<AudioChatVisemeFrame>> AnalyzeVisemesAsync(
        byte[] audio,
        CancellationToken cancellationToken)
    {
        var analysis = await visemeAnalyzer
            .AnalyzeAsync(audio, cancellationToken)
            .ConfigureAwait(false);
        return OculusVisemeMapper.CreateFramesFromCues(
            analysis.Cues,
            analysis.AudioDurationMilliseconds);
    }

    private string SelectVoiceProfile(string? requested, string fallbackGender)
    {
        if (!string.IsNullOrWhiteSpace(requested) &&
            requested.Length == 2 &&
            (requested[0] is 'F' or 'M') &&
            requested[1] is >= '1' and <= '5')
            return requested.ToUpperInvariant();
        return fallbackGender == "male"
            ? options.Value.SupertonicMaleVoice
            : options.Value.SupertonicFemaleVoice;
    }

    private static string NormalizeLocale(string language) => language.Trim().ToLowerInvariant() switch
    {
        "de" or "de-de" => "de-DE",
        "en" or "en-us" => "en-US",
        "en-gb" => "en-GB",
        var value => value.Replace('_', '-')
    };

    private static string SupertonicLanguage(string locale)
    {
        var language = locale.Split('-', 2)[0].ToLowerInvariant();
        return language switch
        {
            "bg" or "hr" or "cs" or "da" or "nl" or "en" or "fi" or "fr" or "de" or
            "el" or "hu" or "it" or "pl" or "pt" or "ro" or "ru" or "sk" or "sl" or
            "es" or "sv" or "tr" or "uk" => language,
            _ => "na"
        };
    }

    private async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.GetAsync(
                new Uri(new Uri(options.Value.SupertonicBaseAddress), "v1/health"),
                cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task StopServerAsync(CancellationToken cancellationToken)
    {
        if (serverProcess is null || serverProcess.HasExited)
            return;
        serverProcess.Kill(entireProcessTree: true);
        await serverProcess.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        serverProcess.Dispose();
        serverProcess = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
            return;
        disposed = true;
        await StopServerAsync(CancellationToken.None).ConfigureAwait(false);
        httpClient.Dispose();
        startGate.Dispose();
    }

    private static byte[] ProcessWave(byte[] audio, double volume, bool normalize)
    {
        var wave = audio.ToArray();
        var offset = 12;
        while (offset <= wave.Length - 8)
        {
            var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(offset + 4, 4));
            if (wave.AsSpan(offset, 4).SequenceEqual("data"u8))
            {
                var dataStart = offset + 8;
                var dataLength = Math.Min(chunkSize, wave.Length - dataStart);
                var peak = 1d;
                if (normalize)
                {
                    peak = 1;
                    for (var index = 0; index <= dataLength - 2; index += 2)
                    {
                        var sample = BinaryPrimitives.ReadInt16LittleEndian(
                            wave.AsSpan(dataStart + index, 2));
                        peak = Math.Max(peak, Math.Abs((double)sample));
                    }
                    peak = peak == 0 ? 1 : 32767d / peak;
                }
                var gain = peak * Math.Clamp(volume, 0, 2);
                if (Math.Abs(gain - 1) > double.Epsilon)
                {
                    for (var index = 0; index <= dataLength - 2; index += 2)
                    {
                        var sample = BinaryPrimitives.ReadInt16LittleEndian(
                            wave.AsSpan(dataStart + index, 2));
                        BinaryPrimitives.WriteInt16LittleEndian(
                            wave.AsSpan(dataStart + index, 2),
                            (short)Math.Clamp((int)Math.Round(sample * gain), short.MinValue, short.MaxValue));
                    }
                }
                return wave;
            }
            offset += 8 + chunkSize + (chunkSize & 1);
        }
        throw new AudioRuntimeException("Supertonic produced a WAV without a data chunk.");
    }

    internal static byte[] ProcessWaveForTesting(byte[] audio, double volume, bool normalize) =>
        ProcessWave(audio, volume, normalize);
}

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
