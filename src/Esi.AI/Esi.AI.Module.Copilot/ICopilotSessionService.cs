using Esi.AI.Models;

namespace Esi.AI.Module.Copilot;

/// <summary>Defines the server-owned Copilot script session orchestration.</summary>
public interface ICopilotSessionService
{
    Task<CopilotSessionStatus> CopilotSession_CreateAsync(CopilotSessionCreateRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CopilotSessionStatus>> CopilotSession_ReadAsync(CancellationToken cancellationToken = default);
    Task<CopilotSessionStatus?> CopilotSession_ReadAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CopilotSessionStatus?> CopilotSession_UpdateAsync(Guid id, CopilotSessionUpdateRequest request, CancellationToken cancellationToken = default);
    Task CopilotSession_DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CopilotAuthStatus> CopilotAuth_ReadAsync(CancellationToken cancellationToken = default);
    Task<CopilotAuthLoginBeginResult> CopilotAuth_LoginBeginAsync(CopilotAuthLoginBeginRequest request, CancellationToken cancellationToken = default);
    Task<CopilotAuthLoginBeginResult> CopilotAuth_LoginAdvanceAsync(CopilotAuthLoginAdvanceRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CopilotModelOption>> CopilotModel_ReadAsync(CancellationToken cancellationToken = default);
}
