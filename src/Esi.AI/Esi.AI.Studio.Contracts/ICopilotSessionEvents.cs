using Esi.AI.Models;

namespace Esi.AI.Studio.Contracts;

public interface ICopilotSessionEvents
{
    event Func<IReadOnlyList<CopilotSessionStatus>, Task>? CopilotSession_Read;
    event Func<CopilotSessionStatus, Task>? CopilotSession_Create;
    event Func<CopilotSessionStatus, Task>? CopilotSession_Update;
    event Func<CopilotSessionStatus, Task>? CopilotSession_Delete;
    event Func<CopilotSessionStreamUpdate, Task>? CopilotSession_Stream;
}

public interface ICopilotSessionPublisher
{
    Task PublishReadAsync(IReadOnlyList<CopilotSessionStatus> sessions, CancellationToken cancellationToken = default);
    Task PublishCreateAsync(CopilotSessionStatus session, CancellationToken cancellationToken = default);
    Task PublishUpdateAsync(CopilotSessionStatus session, CancellationToken cancellationToken = default);
    Task PublishDeleteAsync(CopilotSessionStatus session, CancellationToken cancellationToken = default);
    Task PublishStreamAsync(CopilotSessionStreamUpdate update, CancellationToken cancellationToken = default);
}
