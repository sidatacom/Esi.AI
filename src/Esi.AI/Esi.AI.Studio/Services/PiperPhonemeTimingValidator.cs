using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using Esi.AI.Models;

namespace Esi.AI.Studio.Services;

/// <summary>Parses and validates Piper phoneme timing output against its synthesized WAV.</summary>
internal static class PiperPhonemeTimingValidator
{
    /// <summary>
    /// Parses a Piper timing document and verifies that it exactly covers the supplied WAV.
    /// </summary>
    /// <param name="timingJson">The Piper phoneme-timing JSON.</param>
    /// <param name="wavAudio">The synthesized WAV bytes.</param>
    /// <returns>The normalized, playback-relative phoneme intervals.</returns>
    /// <exception cref="AudioRuntimeException">The timing document or WAV is malformed or inconsistent.</exception>
    public static IReadOnlyList<AudioChatPhonemeTiming> ParseAndValidate(
        string timingJson,
        ReadOnlySpan<byte> wavAudio)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(timingJson);
        var wave = ParseWave(wavAudio);
        var toleranceMilliseconds = 1000d / wave.SampleRate;

        try
        {
            using var document = JsonDocument.Parse(timingJson);
            var root = document.RootElement;
            var sampleRate = ReadRequiredPositiveInt32(root, "sample_rate");
            var statedDuration = ReadRequiredFiniteDouble(root, "total_duration_ms");
            if (sampleRate != wave.SampleRate)
            {
                throw new AudioRuntimeException(
                    $"Piper timing sample rate {sampleRate} does not match WAV sample rate {wave.SampleRate}.");
            }

            if (!root.TryGetProperty("phonemes", out var phonemesElement) ||
                phonemesElement.ValueKind is not JsonValueKind.Array ||
                phonemesElement.GetArrayLength() == 0)
            {
                throw new AudioRuntimeException("Piper timing output did not contain phonemes.");
            }

            var actualDuration = wave.SampleCount * 1000d / wave.SampleRate;
            var actualDurationMilliseconds = checked((int)Math.Ceiling(actualDuration));
            if (Math.Abs(statedDuration - actualDuration) > toleranceMilliseconds)
            {
                throw new AudioRuntimeException(
                    $"Piper timing duration {statedDuration:F6} ms does not match WAV duration {actualDuration:F6} ms.");
            }

            var timings = new List<AudioChatPhonemeTiming>(phonemesElement.GetArrayLength());
            double previousEnd = 0;
            foreach (var phonemeElement in phonemesElement.EnumerateArray())
            {
                if (!phonemeElement.TryGetProperty("phoneme", out var phonemeProperty) ||
                    phonemeProperty.ValueKind is not JsonValueKind.String)
                {
                    throw new AudioRuntimeException("Piper timing output contained a phoneme without a string value.");
                }

                var phoneme = phonemeProperty.GetString();
                if (string.IsNullOrWhiteSpace(phoneme))
                    throw new AudioRuntimeException("Piper timing output contained an empty phoneme.");

                var start = ReadRequiredFiniteDouble(phonemeElement, "start_ms");
                var end = ReadRequiredFiniteDouble(phonemeElement, "end_ms");
                var duration = ReadRequiredFiniteDouble(phonemeElement, "duration_ms");
                if (phoneme.Length == 1 &&
                    CharUnicodeInfo.GetUnicodeCategory(phoneme[0]) is
                        UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
                {
                    if (timings.Count > 0)
                    {
                        var previous = timings[^1];
                        timings[^1] = new AudioChatPhonemeTiming(
                            previous.Phoneme,
                            phoneme == "\u0327" ? "ç" : previous.NormalizedIpa,
                            previous.OffsetMilliseconds,
                            previous.DurationMilliseconds + checked((int)Math.Ceiling(duration)));
                        previousEnd = end;
                    }
                    continue;
                }
                if (start < 0 ||
                    end <= start ||
                    duration <= 0 ||
                    end > statedDuration + toleranceMilliseconds)
                {
                    throw new AudioRuntimeException(
                        $"Piper timing phoneme '{phoneme}' has an invalid interval.");
                }

                if (Math.Abs((end - start) - duration) > toleranceMilliseconds)
                {
                    throw new AudioRuntimeException(
                        $"Piper timing phoneme '{phoneme}' has inconsistent interval duration.");
                }

                if (timings.Count == 0)
                {
                    if (start > toleranceMilliseconds)
                    {
                        throw new AudioRuntimeException(
                            "Piper timing does not cover the beginning of the WAV.");
                    }
                }
                else if (Math.Abs(start - previousEnd) > toleranceMilliseconds)
                {
                    throw new AudioRuntimeException(
                        $"Piper timing phoneme '{phoneme}' is overlapping or leaves an audio gap.");
                }

                var normalized = OculusVisemeMapper.Normalize(phoneme);
                var startMilliseconds = MillisecondsToInteger(start);
                var endMilliseconds = timings.Count == phonemesElement.GetArrayLength() - 1
                    ? actualDurationMilliseconds
                    : MillisecondsToInteger(end);
                if (timings.Count > 0)
                    startMilliseconds = timings[^1].OffsetMilliseconds + timings[^1].DurationMilliseconds;
                if (endMilliseconds <= startMilliseconds)
                    endMilliseconds = startMilliseconds + 1;

                timings.Add(new AudioChatPhonemeTiming(
                    phoneme,
                    normalized,
                    startMilliseconds,
                    endMilliseconds - startMilliseconds));
                previousEnd = end;
            }

            if (Math.Abs(previousEnd - actualDuration) > toleranceMilliseconds)
            {
                throw new AudioRuntimeException(
                    "Piper timing does not cover the end of the WAV.");
            }

            return timings;
        }
        catch (JsonException exception)
        {
            throw new AudioRuntimeException(
                $"Piper timing JSON could not be parsed: {exception.Message}");
        }
    }

    private static WaveTimingMetadata ParseWave(ReadOnlySpan<byte> wave)
    {
        if (wave.Length < 12 ||
            !wave[..4].SequenceEqual("RIFF"u8) ||
            !wave.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            throw new AudioRuntimeException("Piper produced an invalid RIFF/WAVE file.");
        }

        int? sampleRate = null;
        int? blockAlign = null;
        int? audioFormat = null;
        int? channels = null;
        int? bitsPerSample = null;
        uint? dataSize = null;
        var offset = 12;
        while (offset <= wave.Length - 8)
        {
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(wave.Slice(offset + 4, 4));
            var chunkStart = offset + 8;
            var chunkEnd = (long)chunkStart + chunkSize;
            if (chunkEnd > wave.Length)
                throw new AudioRuntimeException("The Piper WAV contains a truncated chunk.");

            if (wave.Slice(offset, 4).SequenceEqual("fmt "u8))
            {
                if (chunkSize < 16)
                    throw new AudioRuntimeException("The Piper WAV format chunk is incomplete.");

                audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(wave.Slice(chunkStart, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(wave.Slice(chunkStart + 2, 2));
                sampleRate = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(wave.Slice(chunkStart + 4, 4)));
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(wave.Slice(chunkStart + 12, 2));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(wave.Slice(chunkStart + 14, 2));
            }
            else if (wave.Slice(offset, 4).SequenceEqual("data"u8))
            {
                dataSize = chunkSize;
            }

            var nextChunk = chunkEnd + (chunkSize & 1);
            if (nextChunk > int.MaxValue)
                break;
            offset = (int)nextChunk;
        }

        if (audioFormat is not 1 ||
            channels is not 1 ||
            bitsPerSample is not 16 ||
            sampleRate is null or <= 0 ||
            blockAlign is not 2 ||
            dataSize is null)
        {
            throw new AudioRuntimeException(
                "Piper timing requires a 16-bit PCM mono WAV with a valid sample rate and data chunk.");
        }

        if (dataSize.Value % (uint)blockAlign.Value != 0)
            throw new AudioRuntimeException("The Piper WAV data is not aligned to complete PCM samples.");

        var sampleCount = dataSize.Value / (uint)blockAlign.Value;
        if (sampleCount == 0 || sampleCount > int.MaxValue)
            throw new AudioRuntimeException("The Piper WAV has no usable samples or is too large.");

        return new WaveTimingMetadata(sampleRate.Value, (int)sampleCount);
    }

    private static int ReadRequiredPositiveInt32(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var value) ||
            !value.TryGetInt32(out var result) ||
            result <= 0)
        {
            throw new AudioRuntimeException(
                $"Piper timing JSON requires a positive integer '{propertyName}'.");
        }

        return result;
    }

    private static double ReadRequiredFiniteDouble(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var value) ||
            !value.TryGetDouble(out var result) ||
            !double.IsFinite(result))
        {
            throw new AudioRuntimeException(
                $"Piper timing JSON requires a finite number '{propertyName}'.");
        }

        return result;
    }

    private static int MillisecondsToInteger(double milliseconds)
    {
        var rounded = Math.Round(milliseconds, MidpointRounding.AwayFromZero);
        if (rounded < 0 || rounded > int.MaxValue)
            throw new AudioRuntimeException("Piper timing is outside the supported millisecond range.");

        return (int)rounded;
    }

    private sealed record WaveTimingMetadata(int SampleRate, int SampleCount);
}
