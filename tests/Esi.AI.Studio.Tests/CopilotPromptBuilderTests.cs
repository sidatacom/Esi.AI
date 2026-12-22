using Esi.AI.Module.Copilot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class CopilotPromptBuilderTests
{
    [TestMethod]
    public void BuildPrompt_EditorContext_IncludesFileLanguageSelectionAndRequest()
    {
        var prompt = CopilotPromptBuilder.Build(
            "Explain this method",
            "src/Example.cs",
            "csharp",
            "public class Example { }",
            "public class Example");

        StringAssert.Contains(prompt, "Esi.AI Studio Monaco editor");
        StringAssert.Contains(prompt, "File: src/Example.cs");
        StringAssert.Contains(prompt, "Language: csharp");
        StringAssert.Contains(prompt, "Selected text:");
        StringAssert.Contains(prompt, "public class Example");
        StringAssert.Contains(prompt, "Current editor content:");
        StringAssert.Contains(prompt, "User request:");
        StringAssert.Contains(prompt, "Explain this method");
    }

    [TestMethod]
    public void BuildPrompt_OnlyPrompt_OmitsEmptyContext()
    {
        var prompt = CopilotPromptBuilder.Build(
            "Summarize this",
            null,
            null,
            null,
            null);

        Assert.IsFalse(prompt.Contains("File:", StringComparison.Ordinal));
        Assert.IsFalse(prompt.Contains("Language:", StringComparison.Ordinal));
        Assert.IsFalse(prompt.Contains("Selected text:", StringComparison.Ordinal));
        Assert.IsFalse(prompt.Contains("Current editor content:", StringComparison.Ordinal));
        StringAssert.EndsWith(prompt, "Summarize this");
    }

    [TestMethod]
    public void BuildPrompt_WhitespaceEditorContext_OmitsEditorSections()
    {
        var prompt = CopilotPromptBuilder.Build(
            "Help",
            "   ",
            " ",
            " ",
            " ");

        Assert.IsFalse(prompt.Contains("File:", StringComparison.Ordinal));
        Assert.IsFalse(prompt.Contains("Language:", StringComparison.Ordinal));
        Assert.IsFalse(prompt.Contains("Selected text:", StringComparison.Ordinal));
        Assert.IsFalse(prompt.Contains("Current editor content:", StringComparison.Ordinal));
        StringAssert.EndsWith(prompt, "Help");
    }
}
