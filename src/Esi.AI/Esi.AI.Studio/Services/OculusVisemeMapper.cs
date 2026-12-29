using System.Text;
using System.Globalization;
using Esi.AI.Models;

namespace Esi.AI.Studio.Services;

/// <summary>Maps canonical phonemes to weighted Oculus-15 viseme frames.</summary>
internal static class OculusVisemeMapper
{
    private const float AnticipationWeight = 0.15f;

    /// <summary>Normalizes known phoneme stress, boundary, and length markers.</summary>
    /// <param name="phoneme">The source phoneme symbol.</param>
    /// <returns>The canonical IPA-like phoneme.</returns>
    /// <exception cref="AudioRuntimeException">The phoneme is empty.</exception>
    internal static string Normalize(string phoneme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phoneme);

        var normalized = phoneme.Trim().Normalize(NormalizationForm.FormKC);
        if (normalized == "\u0327")
            return "ç";
        normalized = string.Concat(normalized.Where(character =>
            CharUnicodeInfo.GetUnicodeCategory(character) is not
                UnicodeCategory.NonSpacingMark and
                not UnicodeCategory.SpacingCombiningMark));
        normalized = normalized
            .Replace("ˈ", string.Empty, StringComparison.Ordinal)
            .Replace("ˌ", string.Empty, StringComparison.Ordinal)
            .Replace("ː", string.Empty, StringComparison.Ordinal)
            .Replace("ˑ", string.Empty, StringComparison.Ordinal)
            .Replace("˥", string.Empty, StringComparison.Ordinal)
            .Replace("˦", string.Empty, StringComparison.Ordinal)
            .Replace("˧", string.Empty, StringComparison.Ordinal)
            .Replace("˨", string.Empty, StringComparison.Ordinal)
            .Replace("˩", string.Empty, StringComparison.Ordinal);

        normalized = normalized switch
        {
            "^" or "$" or "_" or "sp" or "spn" or "pau" => "sil",
            "@" => "ə",
            "A" => "ɑ",
            "E" => "ɛ",
            "I" => "ɪ",
            "O" => "ɔ",
            "U" => "ʊ",
            "T" => "θ",
            "D" => "ð",
            "N" => "ŋ",
            "L" => "ɫ",
            "R" => "ɹ",
            "S" => "ʃ",
            "Z" => "ʒ",
            "g" => "ɡ",
            "tS" => "tʃ",
            "dZ" => "dʒ",
            "aI" => "aɪ",
            "aU" => "aʊ",
            "eI" => "eɪ",
            "oI" => "ɔɪ",
            "oU" => "oʊ",
            "ts" => "t͡s",
            "̧" => "ç",
            _ => normalized
        };

        if (normalized.All(character => char.IsPunctuation(character) || char.IsWhiteSpace(character)))
            normalized = "sil";

        if (normalized.Length == 0)
            throw new AudioRuntimeException("Phoneme timing contained a marker that normalized to empty.");

        return normalized;
    }

    /// <summary>Maps normalized phoneme intervals to Oculus-15 weighted frames.</summary>
    /// <param name="phonemes">The normalized phoneme intervals.</param>
    /// <param name="audioDurationMilliseconds">The associated WAV duration.</param>
    /// <returns>The ordered, coarticulated viseme frames.</returns>
    /// <exception cref="AudioRuntimeException">The timing is invalid or a phoneme has no explicit mapping.</exception>
    internal static IReadOnlyList<AudioChatVisemeFrame> CreateFrames(
        IReadOnlyList<AudioChatPhonemeTiming> phonemes,
        int audioDurationMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(phonemes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(audioDurationMilliseconds);
        if (phonemes.Count == 0)
            throw new AudioRuntimeException("At least one phoneme timing is required to create viseme frames.");

        var targets = new float[phonemes.Count][];
        var expectedOffset = 0;
        for (var index = 0; index < phonemes.Count; index++)
        {
            var timing = phonemes[index];
            if (timing is null ||
                timing.OffsetMilliseconds != expectedOffset ||
                timing.DurationMilliseconds <= 0 ||
                timing.OffsetMilliseconds + timing.DurationMilliseconds > audioDurationMilliseconds)
            {
                throw new AudioRuntimeException("Phoneme timings must be non-empty and continuously cover the WAV.");
            }

            targets[index] = MapToWeights(timing.NormalizedIpa);
            expectedOffset += timing.DurationMilliseconds;
        }

        if (expectedOffset != audioDurationMilliseconds)
            throw new AudioRuntimeException("Phoneme timing does not cover the complete WAV duration.");

        var frames = new AudioChatVisemeFrame[phonemes.Count];
        for (var index = 0; index < phonemes.Count; index++)
        {
            var weights = (float[])targets[index].Clone();
            var next = index + 1 < targets.Length ? targets[index + 1] : null;
            if (next is not null &&
                weights[1] < 1f &&
                weights[2] < 1f &&
                weights[0] < 1f)
            {
                BlendAnticipation(weights, next);
            }

            frames[index] = new AudioChatVisemeFrame(
                phonemes[index].OffsetMilliseconds,
                phonemes[index].DurationMilliseconds,
                weights);
        }

        return frames;
    }

    internal static IReadOnlyList<AudioChatVisemeFrame> CreateFramesFromCues(
        IReadOnlyList<AudioChatVisemeCue> cues,
        int audioDurationMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(cues);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(audioDurationMilliseconds);
        var frames = new List<AudioChatVisemeFrame>(cues.Count + 1);
        var offset = 0;
        foreach (var cue in cues.OrderBy(item => item.OffsetMilliseconds))
        {
            if (cue.OffsetMilliseconds < offset ||
                cue.DurationMilliseconds <= 0 ||
                cue.OffsetMilliseconds + cue.DurationMilliseconds > audioDurationMilliseconds)
                throw new AudioRuntimeException("Lip-sync cues overlap or exceed the synthesized audio.");
            if (cue.OffsetMilliseconds > offset)
                frames.Add(CreateFrame(offset, cue.OffsetMilliseconds - offset, AudioChatOculusVisemeIds.Silence));
            frames.Add(CreateFrame(
                cue.OffsetMilliseconds,
                cue.DurationMilliseconds,
                MapCueToOculus(cue.VisemeId)));
            offset = cue.OffsetMilliseconds + cue.DurationMilliseconds;
        }
        if (offset < audioDurationMilliseconds)
            frames.Add(CreateFrame(offset, audioDurationMilliseconds - offset, AudioChatOculusVisemeIds.Silence));
        if (frames.Count == 0)
            throw new AudioRuntimeException("Lip-sync analysis produced no usable frames.");
        return frames;
    }

    private static AudioChatVisemeFrame CreateFrame(
        int offsetMilliseconds,
        int durationMilliseconds,
        string visemeId)
    {
        var weights = AudioChatOculusVisemeIds.OrderedIds
            .Select(id => string.Equals(id, visemeId, StringComparison.Ordinal) ? 1f : 0f)
            .ToArray();
        return new AudioChatVisemeFrame(offsetMilliseconds, durationMilliseconds, weights);
    }

    private static string MapCueToOculus(string cue) => cue switch
    {
        AudioChatVisemeIds.Closed => AudioChatOculusVisemeIds.Bilabial,
        AudioChatVisemeIds.TeethClosed => AudioChatOculusVisemeIds.Sibilant,
        AudioChatVisemeIds.Open => AudioChatOculusVisemeIds.MidVowel,
        AudioChatVisemeIds.WideOpen => AudioChatOculusVisemeIds.WideVowel,
        AudioChatVisemeIds.Rounded => AudioChatOculusVisemeIds.MidRoundVowel,
        AudioChatVisemeIds.Pursed => AudioChatOculusVisemeIds.HighRoundVowel,
        AudioChatVisemeIds.TeethOnLowerLip => AudioChatOculusVisemeIds.Labiodental,
        AudioChatVisemeIds.TongueRaised => AudioChatOculusVisemeIds.Interdental,
        AudioChatVisemeIds.Neutral => AudioChatOculusVisemeIds.Silence,
        _ => throw new AudioRuntimeException($"Unsupported mouth cue '{cue}'.")
    };

    private static float[] MapToWeights(string normalizedPhoneme)
    {
        var weights = new float[AudioChatOculusVisemeIds.Count];
        switch (normalizedPhoneme)
        {
            case "sil":
                weights[0] = 1f;
                break;
            case "p" or "b" or "m" or "ɓ":
                weights[1] = 1f;
                break;
            case "f" or "v" or "ɸ" or "β" or "ʋ":
                weights[2] = 1f;
                break;
            case "θ" or "ð":
                weights[3] = 1f;
                break;
            case "t" or "d" or "ɖ" or "ɗ" or "ʈ" or "ɟ" or "c":
                weights[4] = 1f;
                break;
            case "k" or "ɡ" or "q" or "ɢ" or "x" or "ɣ" or "χ" or "ħ" or "ʕ" or "ʔ":
                weights[5] = 1f;
                break;
            case "tʃ" or "dʒ" or "tɕ" or "dʑ" or "ʃ" or "ʒ" or "ç" or "ʝ":
                weights[6] = 1f;
                break;
            case "s" or "z" or "ɕ" or "ʑ" or "t͡s" or "d͡z" or "ts" or "dz":
                weights[7] = 1f;
                break;
            case "n" or "l" or "ɲ" or "ŋ" or "ɭ" or "ɳ" or "ɴ" or "ɬ" or "ɫ" or "ʎ":
                weights[8] = 1f;
                break;
            case "r" or "ɾ" or "ɽ" or "ʀ" or "ʁ" or "ɹ" or "ɻ":
                weights[9] = 1f;
                break;
            case "j":
                weights[12] = 1f;
                break;
            case "h":
                weights[11] = 1f;
                break;
            case "a" or "ɑ" or "ɒ" or "ɐ" or "ʌ":
                weights[10] = 1f;
                break;
            case "e" or "ɛ" or "æ" or "ə" or "ɜ" or "ɝ" or "ɚ" or "ɞ" or "ɘ":
                weights[11] = 1f;
                break;
            case "i" or "ɪ" or "ɨ":
                weights[12] = 1f;
                break;
            case "o" or "ɔ" or "ø" or "œ" or "ɵ":
                weights[13] = 1f;
                break;
            case "u" or "ʊ" or "ɯ" or "ʉ":
                weights[14] = 1f;
                break;
            case "w":
                weights[14] = 1f;
                break;
            case "y" or "ʏ":
                AddWeightPair(weights, 12, 14, 0.5f, 0.5f);
                break;
            case "aɪ":
                AddWeightPair(weights, 10, 12, 0.6f, 0.4f);
                break;
            case "aʊ":
                AddWeightPair(weights, 10, 14, 0.55f, 0.45f);
                break;
            case "eɪ":
                AddWeightPair(weights, 11, 12, 0.55f, 0.45f);
                break;
            case "ɔɪ":
                AddWeightPair(weights, 13, 12, 0.55f, 0.45f);
                break;
            case "oʊ":
                AddWeightPair(weights, 13, 14, 0.55f, 0.45f);
                break;
            case "yɪ" or "øy" or "uɪ":
                AddWeightPair(weights, 11, 12, 0.5f, 0.5f);
                break;
            default:
                throw new AudioRuntimeException(
                    $"Normalized phoneme '{normalizedPhoneme}' has no Oculus-15 mapping.");
        }

        return weights;
    }

    private static void AddWeightPair(
        float[] weights,
        int firstIndex,
        int secondIndex,
        float firstWeight,
        float secondWeight)
    {
        weights[firstIndex] = firstWeight;
        weights[secondIndex] = secondWeight;
    }

    private static void BlendAnticipation(float[] current, float[] next)
    {
        var nextTotal = next.Sum();
        if (nextTotal <= 0)
            return;

        var currentTotal = current.Sum();
        if (currentTotal <= 0)
            return;

        var currentFactor = 1f - AnticipationWeight;
        for (var index = 0; index < current.Length; index++)
        {
            current[index] =
                (current[index] / currentTotal * currentFactor) +
                (next[index] / nextTotal * AnticipationWeight);
        }
    }
}
