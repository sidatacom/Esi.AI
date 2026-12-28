using Esi.AI.Models;
using Esi.AI.Studio.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class AudioChatServiceTests
{
    [TestMethod]
    public void CreateLocaleInstruction_WithGerman_UsesNativeGermanContract()
    {
        var instruction = InferenceService.CreateLocaleInstruction("de-DE");

        StringAssert.Contains(instruction, "ausschließlich auf Deutsch");
    }

    [TestMethod]
    public void ResolveConversationLanguage_WithShortEnglishMisclassification_KeepsGerman()
    {
        var language = AudioChatService.ResolveConversationLanguage(
            "de-DE",
            new AudioChatTranscription("Guten Morgen", "en", 0.998));

        Assert.AreEqual("de-DE", language);
    }

    [TestMethod]
    public void ResolveConversationLanguage_WithLongConfidentEnglishUtterance_SwitchesToEnglish()
    {
        var language = AudioChatService.ResolveConversationLanguage(
            "de-DE",
            new AudioChatTranscription("Hello, can you help me", "en", 0.998));

        Assert.AreEqual("en-US", language);
    }

    [TestMethod]
    public void TryResolveCredibleLanguageChange_WithLongEnglishUtterance_RequiresConfirmation()
    {
        var candidate = AudioChatService.TryResolveCredibleLanguageChange(
            "de-DE",
            new AudioChatTranscription("Hello, I would like to speak English", "en", 0.998));

        Assert.AreEqual("en-US", candidate);
        StringAssert.Contains(AudioChatService.BuildLanguageQuestion("de-DE", candidate!), "bestätigen");
    }

    [TestMethod]
    public void ShouldSuppressAssistantEcho_WhenPlaybackIsBusyAndLevelIsBelowBargeInThreshold_ReturnsTrue()
    {
        Assert.IsTrue(AudioChatService.ShouldSuppressAssistantEcho(true, 800, 2200));
        Assert.IsFalse(AudioChatService.ShouldSuppressAssistantEcho(true, 2400, 2200));
        Assert.IsFalse(AudioChatService.ShouldSuppressAssistantEcho(false, 800, 2200));
    }

    [TestMethod]
    public void BuildLowLatencySystemPrompt_WithNemotron_DisablesReasoningTrace()
    {
        var prompt = AudioChatService.BuildLowLatencySystemPrompt(
            "/models/nvidia_NVIDIA-Nemotron-Nano-12B-v2-Q4_K_M.gguf",
            "Sei freundlich und kurz.");

        StringAssert.StartsWith(prompt!, "/no_think");
        StringAssert.Contains(prompt!, "IMMUTABLE RECEPTION POLICY");
        StringAssert.Contains(prompt!, "Sei freundlich und kurz.");
    }

    [TestMethod]
    public async Task StartAsync_WithInvalidPiperSynthesisSettings_ThrowsArgumentException()
    {
        var service = new AudioChatService(
            Options.Create(new AudioChatOptions()),
            null!,
            null!,
            null!,
            null!,
            NullLogger<AudioChatService>.Instance);

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.StartAsync(
            "connection",
            new AudioChatStartRequest(
                Guid.NewGuid(),
                "model.gguf",
                "CUDA",
                SynthesisSettings: new AudioChatSynthesisSettings(LengthScale: 0)),
            CancellationToken.None));
    }

    [TestMethod]
    public async Task WriteAudioAsync_WhenSessionIsInactive_ReturnsRejectedReceipt()
    {
        var service = new AudioChatService(
            Options.Create(new AudioChatOptions()),
            null!,
            null!,
            null!,
            null!,
            NullLogger<AudioChatService>.Instance);
        var pcm = new byte[3200];

        var receipt = await service.WriteAudioAsync(
            "inactive-connection",
            new AudioChatAudioChunkRequest(Guid.NewGuid(), pcm),
            CancellationToken.None);

        Assert.IsFalse(receipt.Accepted);
        StringAssert.Contains(receipt.Reason, "inactive");
    }
}
