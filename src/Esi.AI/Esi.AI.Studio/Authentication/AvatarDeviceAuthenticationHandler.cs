using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Esi.AI.Studio.Authentication;

/// <summary>Authenticates a Raspberry Pi against the dedicated avatar hub.</summary>
public sealed class AvatarDeviceAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IConfiguration configuration)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    /// <summary>The registered authentication scheme.</summary>
    public const string SchemeName = "AvatarDevice";

    /// <inheritdoc />
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Path.StartsWithSegments("/hubs/avatar"))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var expected = configuration["AvatarAgent:DeviceAccessToken"];
        var provided = Request.Headers.Authorization
            .ToString()
            .Replace("Bearer ", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(provided))
        {
            provided = Request.Query["access_token"].ToString();
        }

        if (string.IsNullOrWhiteSpace(expected)
            || !FixedTimeEquals(expected, provided))
        {
            return Task.FromResult(AuthenticateResult.Fail(
                "The avatar device credential is invalid."));
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "esi-avatar-device")],
            SchemeName);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(
                new ClaimsPrincipal(identity),
                SchemeName)));
    }

    private static bool FixedTimeEquals(string expected, string provided)
    {
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(
            expectedHash,
            providedHash);
    }
}
