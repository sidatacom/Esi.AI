using Esi.AI.Models;
using Esi.AI.Studio.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class OculusVisemeMapperTests
{
    [TestMethod]
    public void CreateFrames_WithBilabialAndLabiodentalPhonemes_UsesExpectedVisemes()
    {
        var timings = new[]
        {
            new AudioChatPhonemeTiming("p", "p", 0, 50),
            new AudioChatPhonemeTiming("f", "f", 50, 50)
        };

        var frames = OculusVisemeMapper.CreateFrames(timings, 100);

        Assert.AreEqual(1f, frames[0].Weights[1]);
        Assert.AreEqual(1f, frames[1].Weights[2]);
    }

    [TestMethod]
    public void CreateFrames_WithStressAndLengthAliases_NormalizesPhonemes()
    {
        Assert.AreEqual("p", OculusVisemeMapper.Normalize("ˈp"));
        Assert.AreEqual("e", OculusVisemeMapper.Normalize("eː"));
        Assert.AreEqual("tʃ", OculusVisemeMapper.Normalize("tS"));
        Assert.AreEqual("sil", OculusVisemeMapper.Normalize("^"));
        Assert.AreEqual("ç", OculusVisemeMapper.Normalize("̧"));
        Assert.AreEqual("sil", OculusVisemeMapper.Normalize(","));
    }

    [TestMethod]
    public void CreateFrames_WithDiphthong_UsesWeightedVowelTargets()
    {
        var timings = new[]
        {
            new AudioChatPhonemeTiming("aI", "aɪ", 0, 100)
        };

        var frame = Assert.ContainsSingle(OculusVisemeMapper.CreateFrames(timings, 100));

        Assert.AreEqual(0.6f, frame.Weights[10]);
        Assert.AreEqual(0.4f, frame.Weights[12]);
        Assert.AreEqual(0f, frame.Weights[1]);
    }

    [TestMethod]
    public void CreateFrames_WithEnglishApproximant_UsesUViseme()
    {
        var timings = new[]
        {
            new AudioChatPhonemeTiming("w", "w", 0, 50)
        };

        var frames = OculusVisemeMapper.CreateFrames(timings, 50);

        Assert.AreEqual(1f, frames[0].Weights[14]);
    }

    [TestMethod]
    public void CreateFrames_WithEnglishStrutVowel_UsesAaViseme()
    {
        var timings = new[]
        {
            new AudioChatPhonemeTiming("ʌ", "ʌ", 0, 50)
        };

        var frames = OculusVisemeMapper.CreateFrames(timings, 50);

        Assert.AreEqual(1f, frames[0].Weights[10]);
    }

    [TestMethod]
    public void CreateFrames_WithGermanApproximants_UsesNearestOculusVowels()
    {
        var timings = new[]
        {
            new AudioChatPhonemeTiming("j", "j", 0, 50),
            new AudioChatPhonemeTiming("h", "h", 50, 50)
        };

        var frames = OculusVisemeMapper.CreateFrames(timings, 100);

        Assert.IsTrue(frames[0].Weights[12] > 0.8f);
        Assert.IsTrue(frames[0].Weights[11] > 0f);
        Assert.AreEqual(1f, frames[1].Weights[11]);
    }

    [TestMethod]
    public void CreateFrames_WithUpcomingBilabial_AnticipatesClosureWithoutReplacingDominantVowel()
    {
        var timings = new[]
        {
            new AudioChatPhonemeTiming("a", "a", 0, 100),
            new AudioChatPhonemeTiming("p", "p", 100, 50)
        };

        var frames = OculusVisemeMapper.CreateFrames(timings, 150);

        Assert.IsTrue(frames[0].Weights[1] > 0f);
        Assert.IsTrue(frames[0].Weights[10] > frames[0].Weights[1]);
        Assert.AreEqual(1f, frames[1].Weights[1]);
    }

    [TestMethod]
    public void CreateFrames_WithUnknownPhoneme_ThrowsAudioRuntimeException()
    {
        var timings = new[]
        {
            new AudioChatPhonemeTiming("unknown", "unknown", 0, 100)
        };

        Assert.ThrowsExactly<AudioRuntimeException>(
            () => OculusVisemeMapper.CreateFrames(timings, 100));
    }

    [TestMethod]
    public void CreateFrames_WithTimingGap_ThrowsAudioRuntimeException()
    {
        var timings = new[]
        {
            new AudioChatPhonemeTiming("a", "a", 0, 40),
            new AudioChatPhonemeTiming("b", "b", 50, 50)
        };

        Assert.ThrowsExactly<AudioRuntimeException>(
            () => OculusVisemeMapper.CreateFrames(timings, 100));
    }

    [TestMethod]
    public void CreateFramesFromCues_WithRhubarbTimeline_CoversAudioAndMapsOculusChannels()
    {
        var cues = new[]
        {
            new AudioChatVisemeCue(10, 40, AudioChatVisemeIds.TeethOnLowerLip, 1),
            new AudioChatVisemeCue(50, 25, AudioChatVisemeIds.WideOpen, 1)
        };

        var frames = OculusVisemeMapper.CreateFramesFromCues(cues, 100);

        Assert.AreEqual(4, frames.Count);
        Assert.AreEqual(1f, frames[0].Weights[0]);
        Assert.AreEqual(1f, frames[1].Weights[2]);
        Assert.AreEqual(1f, frames[2].Weights[10]);
        Assert.AreEqual(1f, frames[3].Weights[0]);
        Assert.AreEqual(100, frames.Sum(frame => frame.DurationMilliseconds));
    }

    [TestMethod]
    public void AudioChunk_WhenSerializedWithOculusFrames_PreservesLocaleGenerationAndWeights()
    {
        var frame = new AudioChatVisemeFrame(
            0,
            100,
            [0f, 1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f]);
        var chunk = new AudioChatAudioChunk(
            Guid.NewGuid(),
            Guid.NewGuid(),
            0,
            "audio/wav",
            [1, 2, 3],
            100,
            Locale: "de-DE",
            LanguageGeneration: 4,
            VisemeFrames: [frame]);

        var json = System.Text.Json.JsonSerializer.Serialize(chunk);
        var restored = System.Text.Json.JsonSerializer.Deserialize<AudioChatAudioChunk>(json);

        Assert.IsNotNull(restored);
        Assert.AreEqual("de-DE", restored.Locale);
        Assert.AreEqual(4, restored.LanguageGeneration);
        var restoredFrame = Assert.ContainsSingle(restored.VisemeFrames!);
        Assert.AreEqual(frame.OffsetMilliseconds, restoredFrame.OffsetMilliseconds);
        Assert.AreEqual(frame.DurationMilliseconds, restoredFrame.DurationMilliseconds);
        CollectionAssert.AreEqual(frame.Weights.ToArray(), restoredFrame.Weights.ToArray());
    }
}
