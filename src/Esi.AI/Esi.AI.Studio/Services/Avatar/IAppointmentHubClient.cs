using Esi.AI.Models;

namespace Esi.AI.Studio.Services.Avatar;

/// <summary>Confirms visitor appointments through the authenticated Esi.Web hub.</summary>
public interface IAppointmentHubClient
{
    /// <summary>Requests one correlated appointment confirmation.</summary>
    /// <param name="request">The validated appointment confirmation request.</param>
    /// <param name="cancellationToken">A token that cancels waiting.</param>
    /// <returns>The correlated result.</returns>
    Task<AppointmentConfirmResult> ConfirmAsync(
        AppointmentConfirmRequest request,
        CancellationToken cancellationToken = default);
}
