using System.Collections.Concurrent;

namespace Esi.AI.Studio.Services.Avatar;

/// <summary>Prevents parallel or repeated appointment-tool calls in one avatar operation.</summary>
public sealed class AvatarMcpToolGuard
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> operations = new();

    /// <summary>Attempts to own the single tool invocation for an operation.</summary>
    public bool TryBegin(Guid operationId)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var expired in operations.Where(item =>
                     now - item.Value > TimeSpan.FromMinutes(15)))
        {
            operations.TryRemove(expired.Key, out _);
        }

        return operations.TryAdd(operationId, now);
    }
}
