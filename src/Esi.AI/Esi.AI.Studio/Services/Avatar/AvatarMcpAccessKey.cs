using System.Security.Cryptography;

namespace Esi.AI.Studio.Services.Avatar;

/// <summary>Owns the per-process key used for the internal avatar MCP endpoint.</summary>
public sealed class AvatarMcpAccessKey
{
    /// <summary>Gets the process-local bearer key.</summary>
    public string Value { get; } =
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
