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
    public void ResolveLanguage_WithGenericEnglish_ReturnsDeterministicUsEnglishProfile()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"piper-en-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var usModel = Path.Combine(directory, "en_US.onnx");
        var gbModel = Path.Combine(directory, "en_GB.onnx");
        File.WriteAllText(usModel, string.Empty);
        File.WriteAllText(gbModel, string.Empty);

        try
        {
            var synthesizer = new PiperTtsSynthesizer(
                Options.Create(new AudioChatOptions
                {
                    DefaultLocale = "en-US",
                    PiperVoices = new Dictionary<string, AudioChatPiperVoiceOptions>
                    {
                        ["en-US"] = new()
                        {
                            ModelPath = usModel,
                            VoiceProfileId = "en-US-female",
                            Locale = "en-US",
                            Gender = "female"
                        },
                        ["en-GB"] = new()
                        {
                            ModelPath = gbModel,
                            VoiceProfileId = "en-GB-female",
                            Locale = "en-GB",
                            Gender = "female"
                        }
                    }
                }),
                new TestHostEnvironment { ContentRootPath = directory },
                NullLogger<PiperTtsSynthesizer>.Instance);

            var profile = synthesizer.ResolveLanguage("en");

            Assert.AreEqual("en-US", profile.Locale);
            Assert.AreEqual("en-US-female", profile.VoiceProfileId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void ResolveLanguage_WithFemaleGender_OverridesSavedMaleProfile()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"piper-gender-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var femaleModel = Path.Combine(directory, "de_female.onnx");
        var maleModel = Path.Combine(directory, "de_male.onnx");
        File.WriteAllText(femaleModel, string.Empty);
        File.WriteAllText(maleModel, string.Empty);

        try
        {
            var synthesizer = new PiperTtsSynthesizer(
                Options.Create(new AudioChatOptions
                {
                    DefaultLocale = "de-DE",
                    PiperVoices = new Dictionary<string, AudioChatPiperVoiceOptions>
                    {
                        ["de-DE-female"] = new()
                        {
                            ModelPath = femaleModel,
                            VoiceProfileId = "de-DE-female",
                            Locale = "de-DE",
                            Gender = "female"
                        },
                        ["de-DE-male"] = new()
                        {
                            ModelPath = maleModel,
                            VoiceProfileId = "de-DE-male",
                            Locale = "de-DE",
                            Gender = "male"
                        }
                    }
                }),
                new TestHostEnvironment { ContentRootPath = directory },
                NullLogger<PiperTtsSynthesizer>.Instance);

            var profile = synthesizer.ResolveLanguage(
                "de",
                "de-DE-male",
                "female");

            Assert.AreEqual("de-DE-female", profile.VoiceProfileId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void ResolveLanguage_WithExplicitEnglishGbProfile_ReturnsBritishLocale()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"piper-gb-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var gbModel = Path.Combine(directory, "en_GB.onnx");
        File.WriteAllText(gbModel, string.Empty);

        try
        {
            var synthesizer = new PiperTtsSynthesizer(
                Options.Create(new AudioChatOptions
                {
                    DefaultLocale = "en-US",
                    PiperVoices = new Dictionary<string, AudioChatPiperVoiceOptions>
                    {
                        ["en-US"] = new()
                        {
                            ModelPath = Path.Combine(directory, "en_US.onnx"),
                            VoiceProfileId = "en-US-female",
                            Locale = "en-US",
                            Gender = "female"
                        },
                        ["en-GB"] = new()
                        {
                            ModelPath = gbModel,
                            VoiceProfileId = "en-GB-female",
                            Locale = "en-GB",
                            Gender = "female"
                        }
                    }
                }),
                new TestHostEnvironment { ContentRootPath = directory },
                NullLogger<PiperTtsSynthesizer>.Instance);

            var profile = synthesizer.ResolveLanguage("en", "en-GB-female");

            Assert.AreEqual("en-GB", profile.Locale);
            Assert.AreEqual("en-GB-female", profile.VoiceProfileId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void ResolveLanguage_WithGenericGerman_ReturnsDeterministicGermanProfile()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"piper-de-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var maleModel = Path.Combine(directory, "de_DE_male.onnx");
        var femaleModel = Path.Combine(directory, "de_DE_female.onnx");
        File.WriteAllText(maleModel, string.Empty);
        File.WriteAllText(femaleModel, string.Empty);

        try
        {
            var synthesizer = new PiperTtsSynthesizer(
                Options.Create(new AudioChatOptions
                {
                    DefaultLocale = "de-DE",
                    PiperVoices = new Dictionary<string, AudioChatPiperVoiceOptions>
                    {
                        ["de-DE"] = new()
                        {
                            ModelPath = maleModel,
                            VoiceProfileId = "de-DE-thorsten-medium",
                            Locale = "de-DE",
                            Gender = "male"
                        },
                        ["de-DE-female"] = new()
                        {
                            ModelPath = femaleModel,
                            VoiceProfileId = "de-DE-eva-k-female",
                            Locale = "de-DE",
                            Gender = "female"
                        }
                    }
                }),
                new TestHostEnvironment { ContentRootPath = directory },
                NullLogger<PiperTtsSynthesizer>.Instance);

            var profile = synthesizer.ResolveLanguage("de");

            Assert.AreEqual("de-DE", profile.Locale);
            Assert.AreEqual("de-DE-thorsten-medium", profile.VoiceProfileId);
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
