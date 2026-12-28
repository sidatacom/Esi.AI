using System.Text.Json;
using Esi.AI.Models;
using Esi.AI.Studio.Client.Services;
using Esi.AI.Studio.Client.State;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class PageStateTests
{
    [TestMethod]
    public void DockerBenchmarkRunner_LongContextUsesFixedTemplateAndMinimumPrompt()
    {
        var settings = DockerBenchmarkRunner.CreateSettings(
            "long",
            DockerBenchmarkRunner.LongContextRepeatCount,
            0,
            1);
        var prompt = DockerBenchmarkRunner.CreatePrompt(
            DockerBenchmarkRunner.LongContextRepeatCount,
            "DOCKER-BENCH-V1-01");

        Assert.AreEqual("ESI-Docker-Backend-Bench-128K-V1", settings.PromptVersion);
        Assert.AreEqual(DockerBenchmarkRunner.LongContextRepeatCount, settings.RepeatCount);
        Assert.IsTrue(prompt.Contains("Repository context padding", StringComparison.Ordinal));
        Assert.IsFalse(DockerBenchmarkRunner.FitsContextLimit("long", 127999, 128));
        Assert.IsFalse(DockerBenchmarkRunner.FitsContextLimit("256k", 262017, 128));
        Assert.IsTrue(DockerBenchmarkRunner.FitsContextLimit("256k", 262016, 128));
    }

    [TestMethod]
    public void BackendPageState_StrataContainerSettings_RoundTripThroughLoadRequest()
    {
        var state = new BackendPageState();
        var strata = state.GetParameters<StrataParameterCollection>(BackendTab.StrataIntel);

        Assert.AreSame(strata, state.Python.Strata);
        strata.Set("model", "Balanced");
        strata.Set("backend", "nvidia");
        strata.Set("contextSize", 262144);
        strata.Set("vision", "on");
        strata.Set("drafting", "mtp");
        strata.Set("containerDataDirectory", "/tmp/strata-data");
        strata.Set("setValues", "spec=4");

        var serialized = state.Python.ToStrataRequest("/models/qwen4-35b-a3b.strata");
        Assert.AreEqual("nvidia", serialized.Backend);
        Assert.AreEqual(262144u, serialized.ContextSize);
        Assert.AreEqual("mtp", serialized.Drafting);
        Assert.AreEqual("/tmp/strata-data", serialized.ContainerDataDirectory);
        var restored = new PythonState(strata);
        restored.Load(serialized);

        Assert.AreEqual("Balanced", restored.Strata.Get<string>("model"));
        Assert.AreEqual("nvidia", restored.Strata.Get<string>("backend"));
        Assert.AreEqual(262144, restored.Strata.Get<int>("contextSize"));
        Assert.AreEqual("on", restored.Strata.Get<string>("vision"));
        Assert.AreEqual("mtp", restored.Strata.Get<string>("drafting"));
        Assert.AreEqual("/tmp/strata-data", restored.Strata.Get<string>("containerDataDirectory"));
        Assert.AreEqual("spec=4", restored.Strata.Get<string>("setValues"));
    }

    [TestMethod]
    public void StrataParameterCollection_ContextBelowMinimum_RejectsInputAndPreservesCurrentValue()
    {
        var parameters = new StrataParameterCollection();
        var contextSize = parameters.Definitions.Single(definition => definition.Key == "contextSize");

        var exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            parameters.SetFromInput(contextSize, "131071"));

        StringAssert.Contains(exception.Message, "at least 131072");
        Assert.AreEqual(262144, parameters.Get<int>("contextSize"));
    }

    [TestMethod]
    public void ChatPageState_SelectedChatId_IsJsonPersistent()
    {
        var selectedChatId = Guid.NewGuid();
        var state = new ChatPageState { SelectedChatId = selectedChatId };

        var json = JsonSerializer.Serialize(state);
        var restored = JsonSerializer.Deserialize<ChatPageState>(json);

        Assert.IsNotNull(restored);
        Assert.AreEqual(selectedChatId, restored.SelectedChatId);
    }

    [TestMethod]
    public void BackendPageState_SelectedProfilePerTab_IsJsonPersistent()
    {
        var profileId = Guid.NewGuid();
        var state = new BackendPageState();
        state.SelectProfile(BackendTab.StrataIntel, profileId);

        var json = JsonSerializer.Serialize(state);
        var restored = JsonSerializer.Deserialize<BackendPageState>(json);

        Assert.IsNotNull(restored);
        Assert.AreEqual(profileId, restored.SelectedProfileIds[BackendTab.StrataIntel]);
    }
}
