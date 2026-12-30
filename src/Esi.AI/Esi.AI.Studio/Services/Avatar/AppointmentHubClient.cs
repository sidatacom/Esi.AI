using System.Collections.Concurrent;
using Esi.AI.Models;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;

namespace Esi.AI.Studio.Services.Avatar;

/// <summary>Maintains the Studio-to-Esi.Web SignalR connection for appointment checks.</summary>
public sealed class AppointmentHubClient :
    BackgroundService,
    IAppointmentHubClient,
    IAsyncDisposable
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<AppointmentConfirmResult>> pending =
        new();
    private readonly AppointmentHubOptions options;
    private readonly ILogger<AppointmentHubClient> logger;
    private readonly HubConnection? connection;

    /// <summary>Initializes a new appointment hub client.</summary>
    /// <param name="options">The configured Esi.Web hub settings.</param>
    /// <param name="logger">The structured logger.</param>
    public AppointmentHubClient(
        IOptions<AppointmentHubOptions> options,
        ILogger<AppointmentHubClient> logger)
    {
        this.options = options?.Value
            ?? throw new ArgumentNullException(nameof(options));
        this.logger = logger
            ?? throw new ArgumentNullException(nameof(logger));

        if (!this.options.Enabled)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(this.options.AccessToken))
        {
            throw new InvalidOperationException(
                "AvatarAppointmentHub:AccessToken is required when appointment confirmation is enabled.");
        }

        if (this.options.RequestTimeoutSeconds is < 1 or > 120)
        {
            throw new InvalidOperationException(
                "AvatarAppointmentHub:RequestTimeoutSeconds must be between 1 and 120.");
        }

        var endpoint = GetEndpoint(this.options.HubUrl);
        connection = new HubConnectionBuilder()
            .WithUrl(endpoint, connectionOptions =>
            {
                connectionOptions.AccessTokenProvider = () =>
                    Task.FromResult<string?>(this.options.AccessToken);
            })
            .WithAutomaticReconnect()
            .Build();
        connection.On<AppointmentCheckTransportEvent>(
            "AppointmentCheckCompleted",
            CompleteAsync);
        connection.On<AppointmentCheckTransportEvent>(
            "AppointmentCheckFailed",
            CompleteFailedAsync);
    }

    /// <inheritdoc />
    public async Task<AppointmentConfirmResult> ConfirmAsync(
        AppointmentConfirmRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        if (!options.Enabled || connection is null)
        {
            throw new InvalidOperationException(
                "Avatar appointment confirmation is not configured.");
        }

        var completion = new TaskCompletionSource<AppointmentConfirmResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!pending.TryAdd(request.OperationId, completion))
        {
            throw new InvalidOperationException(
                "The appointment operation is already pending.");
        }

        try
        {
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            await connection.InvokeAsync(
                "Appointment_Confirm",
                request,
                cancellationToken).ConfigureAwait(false);
            return await completion.Task
                .WaitAsync(
                    TimeSpan.FromSeconds(options.RequestTimeoutSeconds),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            pending.TryRemove(request.OperationId, out _);
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled || connection is null)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (connection.State == HubConnectionState.Disconnected)
                {
                    await connection.StartAsync(stoppingToken).ConfigureAwait(false);
                }

                await Task.Delay(
                    TimeSpan.FromSeconds(5),
                    stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (HttpRequestException exception)
            {
                logger.LogWarning(
                    exception,
                    "Could not connect to the Esi.Web appointment hub; retrying.");
                await Task.Delay(
                    TimeSpan.FromSeconds(5),
                    stoppingToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        FailPending("unavailable");
        if (connection is not null
            && connection.State != HubConnectionState.Disconnected)
        {
            await connection.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        FailPending("unavailable");
        if (connection is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        Dispose();
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (connection is null)
        {
            throw new InvalidOperationException(
                "Avatar appointment confirmation is not configured.");
        }

        if (connection.State == HubConnectionState.Connected)
        {
            return;
        }

        if (connection.State == HubConnectionState.Disconnected)
        {
            await connection.StartAsync(cancellationToken).ConfigureAwait(false);
        }

        if (connection.State != HubConnectionState.Connected)
        {
            throw new InvalidOperationException(
                "The Esi.Web appointment hub is reconnecting.");
        }
    }

    private Task CompleteAsync(AppointmentCheckTransportEvent transportEvent)
    {
        if (transportEvent.Result is not { } result)
        {
            return Task.CompletedTask;
        }

        if (pending.TryGetValue(transportEvent.OperationId, out var completion)
            && result.OperationId == transportEvent.OperationId)
        {
            completion.TrySetResult(result);
        }

        return Task.CompletedTask;
    }

    private Task CompleteFailedAsync(AppointmentCheckTransportEvent transportEvent)
    {
        var status = transportEvent.Result?.Status ?? transportEvent.Status;
        if (pending.TryGetValue(transportEvent.OperationId, out var completion))
        {
            completion.TrySetResult(
                new AppointmentConfirmResult(
                    transportEvent.OperationId,
                    status));
        }

        return Task.CompletedTask;
    }

    private void FailPending(string status)
    {
        foreach (var operation in pending)
        {
            operation.Value.TrySetResult(
                new AppointmentConfirmResult(operation.Key, status));
        }
    }

    private static void ValidateRequest(AppointmentConfirmRequest request)
    {
        if (request.OperationId == Guid.Empty)
        {
            throw new ArgumentException(
                "The appointment operation identifier is required.",
                nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.VisitorName)
            || request.VisitorName.Length > 200)
        {
            throw new ArgumentException(
                "The visitor name is required and must not exceed 200 characters.",
                nameof(request));
        }

        if (request.LocalAppointmentTime == default)
        {
            throw new ArgumentException(
                "The local appointment time is required.",
                nameof(request));
        }
    }

    private static Uri GetEndpoint(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeHttps
                && !(endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback))
        {
            throw new InvalidOperationException(
                "AvatarAppointmentHub:HubUrl must be HTTPS or loopback HTTP.");
        }

        return endpoint;
    }
}
