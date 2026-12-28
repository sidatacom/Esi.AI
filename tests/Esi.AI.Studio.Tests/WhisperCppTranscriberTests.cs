using Esi.AI.Studio.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class WhisperCppTranscriberTests
{
    [TestMethod]
    public void ParseTranscription_WithWhisperCliResult_ReturnsDetectedLanguage()
    {
        const string metadata = """
            {
              "params": { "language": "auto" },
              "result": { "language": "pl" },
              "transcription": [{ "text": "Dzień dobry" }]
            }
            """;

        var result = WhisperCppTranscriber.ParseTranscription("Dzień dobry", metadata);

        Assert.AreEqual("Dzień dobry", result.Text);
        Assert.AreEqual("pl", result.DetectedLanguage);
        Assert.IsNull(result.LanguageProbability);
    }

    [TestMethod]
    public void ParseTranscription_WithServerLanguageDetection_ReturnsProbability()
    {
        const string metadata = """
            {
              "language_detection": {
                "language": "de",
                "probability": 0.94
              }
            }
            """;

        var result = WhisperCppTranscriber.ParseTranscription("Guten Morgen", metadata);

        Assert.AreEqual("de", result.DetectedLanguage);
        Assert.AreEqual(0.94, result.LanguageProbability);
    }

    [TestMethod]
    public void ParseTranscription_WithAutoLanguage_ThrowsAudioRuntimeException()
    {
        const string metadata = """{ "result": { "language": "auto" } }""";

        Assert.ThrowsExactly<AudioRuntimeException>(
            () => WhisperCppTranscriber.ParseTranscription("text", metadata));
    }

    [TestMethod]
    public void ParseTranscription_WithMissingLanguage_ThrowsAudioRuntimeException()
    {
        Assert.ThrowsExactly<AudioRuntimeException>(
            () => WhisperCppTranscriber.ParseTranscription("text", """{ "transcription": [] }"""));
    }
}
