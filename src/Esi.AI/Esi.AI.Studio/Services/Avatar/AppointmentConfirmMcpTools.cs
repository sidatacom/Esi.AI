using System.ComponentModel;
using Esi.AI.Models;
using ModelContextProtocol.Server;

namespace Esi.AI.Studio.Services.Avatar;

/// <summary>Exposes the single Esi appointment tool to the avatar agent.</summary>
[McpServerToolType]
public sealed class AppointmentConfirmMcpTools(
    IAppointmentHubClient appointmentHub,
    IHttpContextAccessor httpContextAccessor,
    AvatarMcpToolGuard toolGuard)
{
    /// <summary>Confirms one exact visitor appointment through Esi.Web.</summary>
    [McpServerTool(
        Name = "appointment.confirm",
        UseStructuredContent = true,
        ReadOnly = true,
        OpenWorld = false)]
    [Description(
        "Confirms whether a named visitor has the stated local appointment date and time. " +
        "Do not call this tool until both visitor name and exact local date/time are known.")]
    public async Task<AppointmentConfirmResult> ConfirmAsync(
        [Description("The visitor's full name exactly as supplied.")] string visitorName,
        [Description("The exact local appointment date and time supplied by the visitor.")] DateTime localAppointmentTime,
        CancellationToken cancellationToken)
    {
        var operationId = ReadOperationId();
        if (!toolGuard.TryBegin(operationId))
        {
            throw new InvalidOperationException(
                "The appointment tool may be called only once per avatar operation.");
        }

        var normalizedName = NormalizeName(visitorName);
        ValidateAppointmentTime(localAppointmentTime);
        return await appointmentHub.ConfirmAsync(
            new AppointmentConfirmRequest(
                operationId,
                normalizedName,
                localAppointmentTime),
            cancellationToken).ConfigureAwait(false);
    }

    private Guid ReadOperationId()
    {
        var value = httpContextAccessor.HttpContext?
            .Request.Headers["X-Esi-Avatar-Operation"].ToString();
        return Guid.TryParse(value, out var id) && id != Guid.Empty
            ? id
            : throw new InvalidOperationException(
                "The avatar operation identifier is missing.");
    }

    private static string NormalizeName(string visitorName)
    {
        if (string.IsNullOrWhiteSpace(visitorName))
        {
            throw new ArgumentException(
                "The visitor name is required.",
                nameof(visitorName));
        }

        var normalized = string.Join(
            ' ',
            visitorName.Split(
                [' ', '\t', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length > 200)
        {
            throw new ArgumentException(
                "The visitor name must not exceed 200 characters.",
                nameof(visitorName));
        }

        return normalized;
    }

    private static void ValidateAppointmentTime(DateTime localAppointmentTime)
    {
        if (localAppointmentTime == default || localAppointmentTime.Kind != DateTimeKind.Unspecified)
        {
            throw new ArgumentException(
                "The appointment time must be a valid local wall-clock value.",
                nameof(localAppointmentTime));
        }
    }
}
