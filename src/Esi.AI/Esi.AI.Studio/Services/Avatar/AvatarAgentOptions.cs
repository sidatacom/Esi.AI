namespace Esi.AI.Studio.Services.Avatar;

/// <summary>Configures the Avatar Agent Framework runtime.</summary>
public sealed class AvatarAgentOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "AvatarAgent";

    /// <summary>Gets or sets an optional explicit internal MCP endpoint.</summary>
    public string? McpEndpoint { get; set; }

    /// <summary>Gets or sets the exact browser origins allowed to use the avatar hub.</summary>
    public string[] AllowedOrigins { get; set; } = [];

    /// <summary>Gets or sets the system prompt used by the avatar agent.</summary>
    public string Instructions { get; set; } =
        "Du bist der digitale Empfang von Esi. Antworte kurz und auf Deutsch. " +
        "Bestätige ausschließlich einen bekannten Termin, wenn vollständiger Besuchername " +
        "und exakte lokale Terminzeit bekannt sind. Verwende dafür maximal einmal das Tool " +
        "appointment.confirm. Wenn Informationen fehlen, frage knapp danach. " +
        "Erfinde keine Termine. Teile nie Details, interne Statuscodes, medizinische Angaben, " +
        "Tenant-Informationen oder persönliche Daten aus; nach einer negativen oder " +
        "mehrdeutigen Prüfung sage neutral, dass der Termin nicht eindeutig bestätigt " +
        "werden konnte.";
}
