namespace Esi.AI.Models;

public sealed record CopilotSessionCreateRequest(
    string? Title = null,
    string? Model = null,
    string? WorkingDirectory = null,
    string? Provider = null);

public sealed record CopilotSessionSendRequest(
    string Prompt,
    string? FileName = null,
    string? Language = null,
    string? EditorContent = null,
    string? Selection = null);

public sealed record CopilotSessionUpdateRequest(
    CopilotSessionUpdateAction Action,
    string? Prompt = null,
    string? FileName = null,
    string? Language = null,
    string? EditorContent = null,
    string? Selection = null);

public enum CopilotSessionUpdateAction
{
    Send,
    Abort
}

public enum CopilotSessionState
{
    Ready,
    Sending,
    Completed,
    Aborted,
    Error
}

public sealed record CopilotSessionMessage(
    string Role,
    string Content,
    DateTimeOffset CreatedAtUtc,
    int? TokenCount = null,
    double? TokensPerSecond = null,
    double? TimeToFirstTokenMs = null,
    double? PrefillDurationMs = null,
    double? DecodeDurationMs = null);

public sealed record CopilotSessionStatus(
    Guid Id,
    string SdkSessionId,
    string Title,
    string? Model,
    CopilotSessionState State,
    string? Error,
    IReadOnlyList<CopilotSessionMessage> Messages,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? Provider = null);

public sealed record CopilotSessionStreamUpdate(
    Guid SessionId,
    string Delta,
    bool IsCompleted,
    CopilotSessionStatus? Session = null);

public sealed record CopilotAuthStatus(
    bool IsAuthenticated,
    string? AuthType,
    string? Host,
    string? Login,
    string? StatusMessage);

public sealed record CopilotAuthLoginBeginRequest(string? Host = null);

public sealed record CopilotAuthLoginBeginResult(
    string FlowId,
    string Kind,
    string? UserCode,
    string? VerificationUri,
    string? Message);

public sealed record CopilotAuthLoginAdvanceRequest(
    string FlowId,
    bool? AllowPlaintext = null);

public sealed record CopilotModelOption(
    string Id,
    string Name,
    string? Provider);
