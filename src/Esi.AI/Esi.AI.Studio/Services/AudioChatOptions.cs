namespace Esi.AI.Studio.Services;

/// <summary>Configures the external Whisper.cpp, Supertonic, and lip-sync runtimes.</summary>
public sealed class AudioChatOptions
{
    public const string SectionName = "AudioChat";

    public string WhisperExecutablePath { get; set; } = "whisper-cli";
    public string WhisperModelPath { get; set; } = string.Empty;
    public string WhisperVadModelPath { get; set; } = string.Empty;
    public string WhisperVulkanDevice { get; set; } = string.Empty;
    public bool WhisperUseVad { get; set; } = true;
    public float WhisperVadThreshold { get; set; } = 0.5f;
    public int WhisperVadMinimumSpeechMilliseconds { get; set; } = 180;
    public int WhisperVadMinimumSilenceMilliseconds { get; set; } = 450;
    public int WhisperVadSpeechPaddingMilliseconds { get; set; } = 120;
    public int WhisperThreads { get; set; } = 8;
    public int WhisperBeamSize { get; set; } = 5;
    public int WhisperBestOf { get; set; } = 5;
    public float WhisperEntropyThreshold { get; set; } = 2.4f;
    public float WhisperLogProbabilityThreshold { get; set; } = -1.0f;
    public float WhisperNoSpeechThreshold { get; set; } = 0.6f;
    public string SupertonicPythonPath { get; set; } =
        "/home/llm/.local/share/esi-avatar/supertonic-venv/bin/python";
    public string SupertonicServerScriptPath { get; set; } =
        "/home/llm/.local/share/esi-avatar/supertonic-server.py";
    public string SupertonicModelDirectory { get; set; } =
        "/home/llm/.local/share/esi-avatar/supertonic-3";
    public string SupertonicBaseAddress { get; set; } = "http://127.0.0.1:7897/";
    public int SupertonicPort { get; set; } = 7897;
    public int SupertonicSteps { get; set; } = 4;
    public string SupertonicFemaleVoice { get; set; } = "F1";
    public string SupertonicMaleVoice { get; set; } = "M1";
    public string DefaultLocale { get; set; } = "de-DE";
    public string VisemeAnalyzerExecutablePath { get; set; } = "rhubarb";
    public int VisemeAnalyzerTimeoutSeconds { get; set; } = 30;
    public int VisemeAnalyzerThreadCount { get; set; } = 1;
    public int SampleRate { get; set; } = 16000;
    public int VoiceThresholdRms { get; set; } = 550;
    public int BargeInThresholdRms { get; set; } = 2200;
    public int EndOfSpeechSilenceMilliseconds { get; set; } = 700;
    public int PreRollMilliseconds { get; set; } = 200;
    public int MinimumSpeechMilliseconds { get; set; } = 250;
    public int MaximumUtteranceSeconds { get; set; } = 30;
    public int MaximumChunkBytes { get; set; } = 32 * 1024;
    public int BufferedChunkCapacity { get; set; } = 32;
    public int PlaybackAcknowledgementTimeoutSeconds { get; set; } = 120;
}

internal sealed record AudioRuntimeComponentStatus(bool IsReady, string? Issue);

internal static class AudioRuntimePathResolver
{
    public static string? ResolveExecutable(string? executablePath, string contentRootPath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return null;

        if (Path.IsPathRooted(executablePath) ||
            executablePath.Contains(Path.DirectorySeparatorChar) ||
            executablePath.Contains(Path.AltDirectorySeparatorChar))
        {
            var resolvedPath = Path.IsPathRooted(executablePath)
                ? executablePath
                : Path.Combine(contentRootPath, executablePath);
            return File.Exists(resolvedPath) ? Path.GetFullPath(resolvedPath) : null;
        }

        var pathEntries = Environment.GetEnvironmentVariable("PATH")?
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            ?? [];
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [string.Empty];

        foreach (var directory in pathEntries)
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory, executablePath + extension);
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public static string? ResolveModel(string? modelPath, string contentRootPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
            return null;

        var resolvedPath = Path.IsPathRooted(modelPath)
            ? modelPath
            : Path.Combine(contentRootPath, modelPath);
        return File.Exists(resolvedPath) ? Path.GetFullPath(resolvedPath) : null;
    }
}
