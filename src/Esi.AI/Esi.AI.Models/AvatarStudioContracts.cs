namespace Esi.AI.Models;

/// <summary>Starts one server-owned avatar conversation session.</summary>
/// <param name="ModelConfigurationId">The preferred Studio model configuration, when one was selected on this client.</param>
/// <param name="VoiceProfileId">The preferred speech voice profile.</param>
/// <param name="VoiceGender">The preferred voice gender.</param>
/// <param name="DefaultLocale">The preferred conversation locale.</param>
/// <param name="SynthesisSettings">The client speech synthesis settings.</param>
public sealed record AvatarStudioStartRequest(
    Guid? ModelConfigurationId,
    string? VoiceProfileId,
    string? VoiceGender,
    string? DefaultLocale,
    AudioChatSynthesisSettings SynthesisSettings);

/// <summary>Identifies the audio session created by Studio.</summary>
/// <param name="Session">The active audio session.</param>
public sealed record AvatarStudioStartResult(
    AudioChatSessionInfo Session);

/// <summary>Requests one exact appointment confirmation through the Esi.Web boundary.</summary>
/// <param name="OperationId">The caller-generated correlation identifier.</param>
/// <param name="VisitorName">The normalized visitor name.</param>
/// <param name="LocalAppointmentTime">The visitor-provided local appointment time.</param>
public sealed record AppointmentConfirmRequest(
    Guid OperationId,
    string VisitorName,
    DateTime LocalAppointmentTime);

/// <summary>Defines the internal result of one appointment confirmation.</summary>
/// <param name="OperationId">The correlation identifier from the request.</param>
/// <param name="Status">The internal appointment confirmation status.</param>
public sealed record AppointmentConfirmResult(
    Guid OperationId,
    string Status);

/// <summary>Describes a correlated Esi.Web appointment-check SignalR event.</summary>
/// <param name="OperationId">The correlation identifier.</param>
/// <param name="Status">The transport status.</param>
/// <param name="MessageCode">The non-sensitive transport message code.</param>
/// <param name="Result">The minimized appointment result.</param>
public sealed record AppointmentCheckTransportEvent(
    Guid OperationId,
    string Status,
    string? MessageCode,
    AppointmentConfirmResult? Result);
