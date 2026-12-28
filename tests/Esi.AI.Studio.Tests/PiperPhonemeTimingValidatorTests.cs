using Esi.AI.Models;
using Esi.AI.Studio.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class PiperPhonemeTimingValidatorTests
{
    [TestMethod]
    public void ParseAndValidate_WithExactPiperTiming_ReturnsNormalizedIntervals()
    {
        const int sampleRate = 16000;
        var wav = PcmAudio.CreateWave(new byte[3200 * 2], sampleRate);
        const string timingJson = """
            {
              "phonemes": [
                { "phoneme": "^", "start_ms": 0, "end_ms": 25, "duration_ms": 25 },
                { "phoneme": "ˈp", "start_ms": 25, "end_ms": 100, "duration_ms": 75 },
                { "phoneme": "aː", "start_ms": 100, "end_ms": 200, "duration_ms": 100 }
              ],
              "total_duration_ms": 200,
              "sample_rate": 16000
            }
            """;

        var timings = PiperPhonemeTimingValidator.ParseAndValidate(timingJson, wav);

        Assert.HasCount(3, timings);
        Assert.AreEqual(new AudioChatPhonemeTiming("^", "sil", 0, 25), timings[0]);
        Assert.AreEqual(new AudioChatPhonemeTiming("ˈp", "p", 25, 75), timings[1]);
        Assert.AreEqual(new AudioChatPhonemeTiming("aː", "a", 100, 100), timings[2]);
    }

    [TestMethod]
    public void ParseAndValidate_WithMismatchedWavDuration_ThrowsAudioRuntimeException()
    {
        var wav = PcmAudio.CreateWave(new byte[3202 * 2], 16000);
        const string timingJson = """
            {
              "phonemes": [
                { "phoneme": "a", "start_ms": 0, "end_ms": 200, "duration_ms": 200 }
              ],
              "total_duration_ms": 200,
              "sample_rate": 16000
            }
            """;

        Assert.ThrowsExactly<AudioRuntimeException>(
            () => PiperPhonemeTimingValidator.ParseAndValidate(timingJson, wav));
    }

    [TestMethod]
    public void ParseAndValidate_WithTimingGap_ThrowsAudioRuntimeException()
    {
        var wav = PcmAudio.CreateWave(new byte[800 * 2], 16000);
        const string timingJson = """
            {
              "phonemes": [
                { "phoneme": "a", "start_ms": 0, "end_ms": 40, "duration_ms": 40 },
                { "phoneme": "b", "start_ms": 50, "end_ms": 100, "duration_ms": 50 }
              ],
              "total_duration_ms": 100,
              "sample_rate": 16000
            }
            """;

        Assert.ThrowsExactly<AudioRuntimeException>(
            () => PiperPhonemeTimingValidator.ParseAndValidate(timingJson, wav));
    }

    [TestMethod]
    public void ParseAndValidate_WithInconsistentPhonemeDuration_ThrowsAudioRuntimeException()
    {
        var wav = PcmAudio.CreateWave(new byte[4000], 16000);
        const string timingJson = """
            {
              "phonemes": [
                { "phoneme": "a", "start_ms": 0, "end_ms": 100, "duration_ms": 90 }
              ],
              "total_duration_ms": 100,
              "sample_rate": 16000
            }
            """;

        Assert.ThrowsExactly<AudioRuntimeException>(
            () => PiperPhonemeTimingValidator.ParseAndValidate(timingJson, wav));
    }

    [TestMethod]
    public void ParseAndValidate_WithPiperCombiningMarkers_SkipsDecorativeIntervals()
    {
        var wav = PcmAudio.CreateWave(new byte[4000], 16000);
        const string timingJson = """
            {
              "phonemes": [
                { "phoneme": "c", "start_ms": 0, "end_ms": 50, "duration_ms": 50 },
                { "phoneme": "\u0327", "start_ms": 50, "end_ms": 75, "duration_ms": 25 },
                { "phoneme": "s", "start_ms": 75, "end_ms": 100, "duration_ms": 25 },
                { "phoneme": "\u0329", "start_ms": 100, "end_ms": 125, "duration_ms": 25 }
              ],
              "total_duration_ms": 125,
              "sample_rate": 16000
            }
            """;

        var timings = PiperPhonemeTimingValidator.ParseAndValidate(timingJson, wav);

        Assert.HasCount(2, timings);
        Assert.AreEqual("ç", timings[0].NormalizedIpa);
        Assert.AreEqual("s", timings[1].NormalizedIpa);
    }

    [TestMethod]
    public void ParseAndValidate_WithMismatchedSampleRate_ThrowsAudioRuntimeException()
    {
        var wav = PcmAudio.CreateWave(new byte[3200 * 2], 16000);
        const string timingJson = """
            {
              "phonemes": [
                { "phoneme": "a", "start_ms": 0, "end_ms": 200, "duration_ms": 200 }
              ],
              "total_duration_ms": 200,
              "sample_rate": 22050
            }
            """;

        Assert.ThrowsExactly<AudioRuntimeException>(
            () => PiperPhonemeTimingValidator.ParseAndValidate(timingJson, wav));
    }
}
