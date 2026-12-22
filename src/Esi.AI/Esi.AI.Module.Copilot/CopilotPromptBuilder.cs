namespace Esi.AI.Module.Copilot;

/// <summary>Provides Copilot prompt construction for the Monaco script editor.</summary>
public static class CopilotPromptBuilder
{
    public static string Build(
        string prompt,
        string? fileName,
        string? language,
        string? editorContent,
        string? selection)
    {
        var context = new System.Text.StringBuilder();
        context.AppendLine("You are assisting inside the Esi.AI Studio Monaco editor.");
        context.AppendLine("Stay focused on the requested code change or explanation.");
        context.AppendLine("Do not claim that files were changed unless the Studio file tools actually performed the change.");
        if (!string.IsNullOrWhiteSpace(fileName))
            context.AppendLine($"File: {fileName.Trim()}");
        if (!string.IsNullOrWhiteSpace(language))
            context.AppendLine($"Language: {language.Trim()}");
        if (!string.IsNullOrWhiteSpace(selection))
        {
            context.AppendLine("Selected text:");
            context.AppendLine("```");
            context.AppendLine(selection);
            context.AppendLine("```");
        }
        if (!string.IsNullOrWhiteSpace(editorContent))
        {
            context.AppendLine("Current editor content:");
            context.AppendLine("```");
            context.AppendLine(editorContent);
            context.AppendLine("```");
        }
        context.AppendLine("User request:");
        context.Append(prompt.Trim());
        return context.ToString();
    }
}
