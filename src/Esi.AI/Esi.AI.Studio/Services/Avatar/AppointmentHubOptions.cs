namespace Esi.AI.Studio.Services.Avatar;

/// <summary>Configures the server-to-server Esi.Web appointment hub connection.</summary>
public sealed class AppointmentHubOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "AvatarAppointmentHub";

    /// <summary>Gets or sets whether the appointment integration is enabled.</summary>
    public bool Enabled { get; set; }

    /// <summary>Gets or sets the absolute Esi.Web appointment hub URL.</summary>
    public string HubUrl { get; set; } = string.Empty;

    /// <summary>Gets or sets the service bearer token used for the hub connection.</summary>
    public string? AccessToken { get; set; }

    /// <summary>Gets or sets the maximum correlated request duration.</summary>
    public int RequestTimeoutSeconds { get; set; } = 30;
}
