using Esi.AI.Models;
using Esi.AI.Studio.Contracts;
using Esi.AI.Studio.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace Esi.AI.Studio.Services;

/// <summary>Publishes Copilot script session changes to connected Studio clients.</summary>
public sealed class SignalRCopilotSessionPublisher(IHubContext<DataHub> hubContext) : ICopilotSessionPublisher
{
    public Task PublishReadAsync(IReadOnlyList<CopilotSessionStatus> sessions, CancellationToken cancellationToken = default) =>
        hubContext.Clients.All.SendAsync("CopilotSession_Read", sessions, cancellationToken);

    public Task PublishCreateAsync(CopilotSessionStatus session, CancellationToken cancellationToken = default) =>
        hubContext.Clients.All.SendAsync("CopilotSession_Create", session, cancellationToken);

    public Task PublishUpdateAsync(CopilotSessionStatus session, CancellationToken cancellationToken = default) =>
        hubContext.Clients.All.SendAsync("CopilotSession_Update", session, cancellationToken);

    public Task PublishDeleteAsync(CopilotSessionStatus session, CancellationToken cancellationToken = default) =>
        hubContext.Clients.All.SendAsync("CopilotSession_Delete", session, cancellationToken);

    public Task PublishStreamAsync(CopilotSessionStreamUpdate update, CancellationToken cancellationToken = default) =>
        hubContext.Clients.All.SendAsync("CopilotSession_Stream", update, cancellationToken);
}
