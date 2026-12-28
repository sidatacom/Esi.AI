using Esi.AI.Studio.Services;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class PiperTtsSynthesizerTests
{
    [TestMethod]
    public void ResolveLanguage_WithExplicitProfile_ReturnsConfiguredLocale()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"piper-profile-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var modelPath = Path.Combine(directory, "pl_PL.onnx");
        File.WriteAllText(modelPath, string.Empty);

        try
        {
            var synthesizer = new PiperTtsSynthesizer(
                Options.Create(new AudioChatOptions
                {
                    DefaultLocale = "pl-PL",
                    PiperVoices = new Dictionary<string, AudioChatPiperVoiceOptions>
                    {
                        ["pl-PL"] = new()
                        {
                            ModelPath = modelPath,
                            VoiceProfileId = "pl-gosia",
                            ModelChecksum = "sha256:test",
                            MappingVersion = 3
                        }
                    }
                }),
                new TestHostEnvironment { ContentRootPath = directory },
                NullLogger<PiperTtsSynthesizer>.Instance);

            var profile = synthesizer.ResolveLanguage("pl");

            Assert.AreEqual("pl-PL", profile.Locale);
            Assert.AreEqual("pl-gosia", profile.VoiceProfileId);
            Assert.AreEqual("sha256:test", profile.ModelChecksum);
            Assert.AreEqual(3, profile.MappingVersion);
            Assert.IsTrue(profile.IsReady);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void ResolveLanguage_WithUnsupportedLanguage_ThrowsInvalidOperationException()
    {
        var synthesizer = new PiperTtsSynthesizer(
            Options.Create(new AudioChatOptions
            {
                DefaultLocale = "de-DE",
                PiperVoices = new Dictionary<string, AudioChatPiperVoiceOptions>
                {
                    ["de-DE"] = new() { ModelPath = "not-used.onnx" }
                }
            }),
            new TestHostEnvironment(),
            NullLogger<PiperTtsSynthesizer>.Instance);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => synthesizer.ResolveLanguage("pl"));
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Avatar.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
