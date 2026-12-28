using System.Collections.Concurrent;
using Esi.AI.Models;
using Esi.AI.Studio.Contracts;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;
using Microsoft.Extensions.Logging;
using System.Reflection;
using System.Diagnostics;

namespace Esi.AI.Module.Copilot;

public sealed class CopilotSessionService : ICopilotSessionService, ICopilotSessionEvents, IAsyncDisposable
{
    private readonly ILogger<CopilotSessionService> logger;
    private readonly ICopilotSessionPublisher publisher;
    private readonly ConcurrentDictionary<Guid, CopilotSessionEntry> entries = new();
    private readonly ConcurrentDictionary<Guid, CopilotSessionStatus> localSessions = new();
    private readonly SemaphoreSlim startSync = new(1, 1);
    private readonly SemaphoreSlim loginSync = new(1, 1);
    private string? activeLoginFlowId;
    private bool loginAdvancePending;
    private CopilotClient? client;

    public event Func<IReadOnlyList<CopilotSessionStatus>, Task>? CopilotSession_Read;
    public event Func<CopilotSessionStatus, Task>? CopilotSession_Create;
    public event Func<CopilotSessionStatus, Task>? CopilotSession_Update;
    public event Func<CopilotSessionStatus, Task>? CopilotSession_Delete;
    public event Func<CopilotSessionStreamUpdate, Task>? CopilotSession_Stream;

    public CopilotSessionService(
        ILogger<CopilotSessionService> logger,
        ICopilotSessionPublisher publisher)
    {
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        this.publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
    }

    public async Task<CopilotSessionStatus> CopilotSession_CreateAsync(
        CopilotSessionCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var model = string.IsNullOrWhiteSpace(request.Model) ? null : request.Model.Trim();
        var provider = string.IsNullOrWhiteSpace(request.Provider) ? "GitHub" : request.Provider.Trim();
        if (provider.Equals("Local", StringComparison.OrdinalIgnoreCase))
        {
            var localStatus = new CopilotSessionStatus(
                id,
                string.Empty,
                string.IsNullOrWhiteSpace(request.Title) ? "Lokaler Script-Agent" : request.Title.Trim(),
                model,
                CopilotSessionState.Ready,
                null,
                [],
                now,
                now,
                "Local");
            localSessions.TryAdd(id, localStatus);
            await PublishUpdateAsync("CopilotSession_Create", localStatus, cancellationToken);
            await PublishReadAsync(cancellationToken);
            return localStatus;
        }
        var clientInstance = await GetOrStartClientAsync(cancellationToken);
        var options = new CreateSessionOptions
        {
            SessionId = id.ToString("N"),
            Model = model,
            Events = new SessionEventOptions
            {
                Streaming = true
            },
            Tools = new SessionToolOptions
            {
                AvailableTools = new ToolSet()
            }
        };

        var sdkSession = await clientInstance.CreateSessionAsync(options);
        var status = new CopilotSessionStatus(
            id,
            sdkSession.SessionId,
            string.IsNullOrWhiteSpace(request.Title) ? "Copilot workbench" : request.Title.Trim(),
            model,
            CopilotSessionState.Ready,
            null,
            [],
            now,
            now);
        var entry = new CopilotSessionEntry(id, sdkSession, status);
        entry.Subscription = sdkSession.On<SessionEvent>(evt => HandleSessionEvent(entry, evt));

        if (!entries.TryAdd(id, entry))
            throw new InvalidOperationException("The Copilot session could not be registered.");

        await PublishUpdateAsync("CopilotSession_Create", status, cancellationToken);
        await PublishReadAsync(cancellationToken);
        return status;
    }

    public Task<IReadOnlyList<CopilotSessionStatus>> CopilotSession_ReadAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<CopilotSessionStatus> statuses = entries.Values
            .Select(entry => entry.Status)
            .Concat(localSessions.Values)
            .OrderByDescending(status => status.UpdatedAtUtc)
            .ToArray();
        return Task.FromResult(statuses);
    }

    public Task<CopilotSessionStatus?> CopilotSession_ReadAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        entries.TryGetValue(id, out var entry);
        localSessions.TryGetValue(id, out var localStatus);
        return Task.FromResult(entry?.Status ?? localStatus);
    }

    public async Task<CopilotSessionStatus?> CopilotSession_UpdateAsync(
        Guid id,
        CopilotSessionUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!entries.TryGetValue(id, out var entry))
            return null;

        if (request.Action == CopilotSessionUpdateAction.Abort)
        {
            await entry.SdkSession.AbortAsync();
            var aborted = entry.Update(
                CopilotSessionState.Aborted,
                null,
                appendMessage: null);
            await PublishUpdateAsync("CopilotSession_Update", aborted, cancellationToken);
            return aborted;
        }

        if (string.IsNullOrWhiteSpace(request.Prompt))
            throw new ArgumentException("A Copilot prompt is required.", nameof(request));

        var prompt = CopilotPromptBuilder.Build(request.Prompt, request.FileName, request.Language, request.EditorContent, request.Selection);
        var now = DateTimeOffset.UtcNow;
        var userMessage = new CopilotSessionMessage("user", request.Prompt.Trim(), now);
        var sending = entry.Update(CopilotSessionState.Sending, null, userMessage);
        await PublishUpdateAsync("CopilotSession_Update", sending, cancellationToken);

        try
        {
            var authStatus = await CopilotAuth_ReadAsync(cancellationToken);
            if (!authStatus.IsAuthenticated)
            {
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(authStatus.StatusMessage)
                        ? "GitHub Copilot ist nicht authentifiziert."
                        : $"GitHub Copilot ist nicht authentifiziert: {authStatus.StatusMessage}");
            }

            entry.StartResponseTiming();
            var sendTask = entry.SdkSession.SendAsync(new MessageOptions
            {
                Prompt = prompt
            });
            var timeoutTask = Task.Delay(TimeSpan.FromMinutes(2), cancellationToken);
            var completedTask = await Task.WhenAny(sendTask, timeoutTask);
            if (completedTask == timeoutTask)
                throw new TimeoutException("GitHub Copilot hat innerhalb von zwei Minuten keine Antwort bestätigt.");
            await sendTask;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Copilot SDK session {SessionId} failed to send a prompt.", id);
            var errored = entry.Update(
                CopilotSessionState.Error,
                exception.Message,
                appendMessage: null);
            await PublishUpdateAsync("CopilotSession_Update", errored, cancellationToken);
            await PublishStreamAsync(
                new CopilotSessionStreamUpdate(id, string.Empty, true, errored),
                cancellationToken);
        }

        return entry.Status;
    }

    public async Task CopilotSession_DeleteAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!entries.TryRemove(id, out var entry))
        {
            if (localSessions.TryRemove(id, out var localStatus))
            {
                await PublishDeleteAsync(localStatus with
                {
                    State = CopilotSessionState.Aborted,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                }, cancellationToken);
                await PublishReadAsync(cancellationToken);
            }
            return;
        }

        entry.Subscription?.Dispose();
        await entry.SdkSession.DisposeAsync();

        if (client is not null)
            await client.DeleteSessionAsync(entry.SdkSession.SessionId);

        await PublishDeleteAsync(entry.Status with
        {
            State = CopilotSessionState.Aborted,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        }, cancellationToken);
        await PublishReadAsync(cancellationToken);
    }

    public async Task<CopilotAuthStatus> CopilotAuth_ReadAsync(CancellationToken cancellationToken = default)
    {
        var clientInstance = await GetOrStartClientAsync(cancellationToken);
        var status = await clientInstance.GetAuthStatusAsync(cancellationToken);
        return new CopilotAuthStatus(
            status.IsAuthenticated,
            status.AuthType,
            status.Host,
            status.Login,
            status.StatusMessage);
    }

    public async Task<CopilotAuthLoginBeginResult> CopilotAuth_LoginBeginAsync(
        CopilotAuthLoginBeginRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        await loginSync.WaitAsync(cancellationToken);
        try
        {
            if (!string.IsNullOrWhiteSpace(activeLoginFlowId))
            {
                var clientInstance = await GetOrStartClientAsync(cancellationToken);
                var loginApi = clientInstance.Rpc.Account.DeviceCodeLogin;
                await InvokeRpcAsync(loginApi, "CancelAsync", activeLoginFlowId, cancellationToken);
            }

            var host = string.IsNullOrWhiteSpace(request.Host)
                ? "https://github.com"
                : NormalizeGitHubLoginHost(request.Host);
            var clientInstanceToUse = await GetOrStartClientAsync(cancellationToken);
            var loginApiToUse = clientInstanceToUse.Rpc.Account.DeviceCodeLogin;
            var begun = await InvokeRpcAsync(loginApiToUse, "BeginAsync", host, cancellationToken);
            if (begun is null)
                throw new InvalidOperationException("Der Copilot-SDK-Anmeldeflow wird von dieser Runtime nicht angeboten.");

            var flowId = GetStringProperty(begun, "FlowId")
                ?? throw new InvalidOperationException("Der Copilot-SDK-Anmeldeflow hat keine Flow-ID geliefert.");
            var step = GetObjectProperty(begun, "Step");
            if (step is null)
                throw new InvalidOperationException("Der Copilot-SDK-Anmeldeflow hat keinen ersten Schritt geliefert.");
            activeLoginFlowId = flowId;
            loginAdvancePending = false;
            return ReadLoginStep(flowId, step);
        }
        finally
        {
            loginSync.Release();
        }
    }

    public async Task<CopilotAuthLoginBeginResult> CopilotAuth_LoginAdvanceAsync(
        CopilotAuthLoginAdvanceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await loginSync.WaitAsync(cancellationToken);
        try
        {
            if (loginAdvancePending)
                return new CopilotAuthLoginBeginResult(request.FlowId, "awaiting", null, null, "GitHub-Anmeldung wird geprüft...");
            if (!string.Equals(activeLoginFlowId, request.FlowId, StringComparison.Ordinal))
                throw new InvalidOperationException("Der GitHub-Anmeldeflow ist abgelaufen oder wurde ersetzt.");

            loginAdvancePending = true;
            try
            {
                var clientInstance = await GetOrStartClientAsync(cancellationToken);
                var loginApi = clientInstance.Rpc.Account.DeviceCodeLogin;
                var step = await InvokeRpcAsync(
                    loginApi,
                    "AdvanceAsync",
                    request.FlowId,
                    request.AllowPlaintext,
                    cancellationToken);
                if (step is null)
                    throw new InvalidOperationException("Der Copilot-SDK-Anmeldeflow konnte nicht fortgesetzt werden.");
                var result = ReadLoginStep(request.FlowId, step);
                if (result.Kind is "authenticated" or "error")
                    activeLoginFlowId = null;
                return result;
            }
            finally
            {
                loginAdvancePending = false;
            }
        }
        finally
        {
            loginSync.Release();
        }
    }

    public async Task<IReadOnlyList<CopilotModelOption>> CopilotModel_ReadAsync(CancellationToken cancellationToken = default)
    {
        var clientInstance = await GetOrStartClientAsync(cancellationToken);
        try
        {
            var modelList = await clientInstance.ListModelsAsync(cancellationToken);
            var result = new Dictionary<string, CopilotModelOption>(StringComparer.OrdinalIgnoreCase);
            foreach (var model in modelList)
            {
                var type = model.GetType();
                var id = GetModelStringProperty(type, model, "Id", "ModelId");
                var name = GetModelStringProperty(type, model, "Name", "DisplayName") ?? id;
                var provider = GetModelStringProperty(type, model, "Provider", "ProviderName");
                if (!string.IsNullOrWhiteSpace(id))
                    result[id] = new CopilotModelOption(
                        id,
                        GetCopilotModelDisplayName(id, name),
                        provider ?? "GitHub Copilot");
            }

            if (result.Count > 0)
                return result.Values
                    .OrderBy(model => GetAccountModelOrder(model.Id))
                    .ThenBy(model => model.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "GitHub Copilot models are unavailable for the current account.");
        }
        return
        [
            new CopilotModelOption("mai-code-2", "MAI Code 2", "GitHub Copilot"),
            new CopilotModelOption("mai-code-2-flash", "MAI Code 2 Flash", "GitHub Copilot"),
            new CopilotModelOption("claude-haiku-5.5", "Claude Haiku 5.5", "GitHub Copilot"),
            new CopilotModelOption("claude-opus-5.5", "Claude Opus 5.5", "GitHub Copilot"),
            new CopilotModelOption("claude-sonnet-5.5", "Claude Sonnet 5.5", "GitHub Copilot"),
            new CopilotModelOption("gemini-4-argon", "Gemini 4 Argon", "GitHub Copilot"),
            new CopilotModelOption("gemini-4-carbon", "Gemini 4 Carbon", "GitHub Copilot"),
            new CopilotModelOption("gemini-4-hydrogen", "Gemini 4 Hydrogen", "GitHub Copilot"),
            new CopilotModelOption("gemini-4-neon", "Gemini 4 Neon", "GitHub Copilot"),
            new CopilotModelOption("gpt-6.2-astra", "GPT 6.2 Astra", "GitHub Copilot"),
            new CopilotModelOption("gpt-6.2-sol", "GPT 6.2 Sol", "GitHub Copilot"),
            new CopilotModelOption("gpt-6.1-terra", "GPT 6.1 Terra", "GitHub Copilot"),
            new CopilotModelOption("gpt-6-luna", "GPT 6 Luna", "GitHub Copilot"),
            new CopilotModelOption("grok-4.7", "Grok 4.7", "GitHub Copilot"),
            new CopilotModelOption("kimi-k3", "Kimi K3", "GitHub Copilot")
        ];
    }

    private static string GetCopilotModelDisplayName(string id, string? name)
    {
        return id.ToLowerInvariant() switch
        {
            "mai-code-2" => "MAI Code 2",
            "mai-code-2-flash" => "MAI Code 2 Flash",
            "claude-haiku-5.5" => "Claude Haiku 5.5",
            "claude-opus-5.5" => "Claude Opus 5.5",
            "claude-sonnet-5.5" => "Claude Sonnet 5.5",
            "gemini-4-argon" => "Gemini 4 Argon",
            "gemini-4-carbon" => "Gemini 4 Carbon",
            "gemini-4-hydrogen" => "Gemini 4 Hydrogen",
            "gemini-4-neon" => "Gemini 4 Neon",
            "gpt-6.2-astra" => "GPT 6.2 Astra",
            "gpt-6.2-sol" => "GPT 6.2 Sol",
            "gpt-6.1-terra" => "GPT 6.1 Terra",
            "gpt-6-luna" => "GPT 6 Luna",
            "gpt-6.1-luna" => "GPT 6 Luna",
            "grok-4.7" => "Grok 4.7",
            "kimi-k3" => "Kimi K3",
            _ => string.IsNullOrWhiteSpace(name) ? id : name
        };
    }

    private static int GetAccountModelOrder(string id)
    {
        return id.ToLowerInvariant() switch
        {
            "mai-code-2" => 0,
            "mai-code-2-flash" => 1,
            "claude-haiku-5.5" => 2,
            "claude-opus-5.5" => 3,
            "claude-sonnet-5.5" => 4,
            "gemini-4-argon" => 5,
            "gemini-4-carbon" => 6,
            "gemini-4-hydrogen" => 7,
            "gemini-4-neon" => 8,
            "gpt-6.2-astra" => 9,
            "gpt-6.2-sol" => 10,
            "gpt-6.1-terra" => 11,
            "gpt-6-luna" or "gpt-6.1-luna" => 12,
            "grok-4.7" => 13,
            "kimi-k3" => 14,
            _ => 15
        };
    }

    private static CopilotAuthLoginBeginResult ReadLoginStep(string flowId, object step)
    {
        var kind = GetStringProperty(step, "Kind") ?? step.GetType().Name;
        var userCode = GetStringProperty(step, "UserCode");
        var verificationUri = GetStringProperty(step, "VerificationUri");
        var message = GetStringProperty(step, "Message");
        if (kind == "completed")
        {
            var result = GetObjectProperty(step, "Result");
            var status = result is null ? null : GetStringProperty(result, "Status");
            var login = result is null ? null : GetStringProperty(result, "Login");
            kind = "authenticated";
            message = status == "authenticated"
                ? (string.IsNullOrWhiteSpace(login) ? "GitHub-Anmeldung abgeschlossen." : $"GitHub-Anmeldung abgeschlossen: {login}")
                : "GitHub-Anmeldung wird fortgesetzt.";
        }
        if (kind == "error")
            message ??= "GitHub-Anmeldung konnte nicht abgeschlossen werden.";
        return new CopilotAuthLoginBeginResult(flowId, kind, userCode, verificationUri, message);
    }

    private static object? GetObjectProperty(object value, string name)
    {
        return value.GetType().GetProperty(name)?.GetValue(value);
    }

    private static string NormalizeGitHubLoginHost(string host)
    {
        var trimmed = host.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute))
            return absolute.GetLeftPart(UriPartial.Authority);

        return $"https://{trimmed.TrimStart('/')}";
    }

    private static string? GetModelStringProperty(Type type, object value, params string[] names)
    {
        foreach (var name in names)
        {
            var property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (property?.GetValue(value) is string text && !string.IsNullOrWhiteSpace(text))
                return text;
        }
        return null;
    }

    private static string? GetStringProperty(object value, string name)
    {
        return value.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)?.GetValue(value)?.ToString();
    }

    private static async Task<object?> InvokeRpcAsync(object rpcObject, string methodName, params object?[] arguments)
    {
        var method = rpcObject.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(candidate => candidate.Name == methodName);
        if (method is null)
            return null;

        var parameters = method.GetParameters();
        var invocationArguments = new object?[parameters.Length];
        var argumentIndex = 0;
        for (var index = 0; index < parameters.Length; index++)
        {
            var parameterType = parameters[index].ParameterType;
            if (parameterType == typeof(CancellationToken))
            {
                invocationArguments[index] = arguments.LastOrDefault() is CancellationToken cancellationToken
                    ? cancellationToken
                    : CancellationToken.None;
            }
            else if (argumentIndex < arguments.Length)
            {
                invocationArguments[index] = arguments[argumentIndex++];
            }
        }

        var result = method.Invoke(rpcObject, invocationArguments);
        if (result is not Task task)
            return result;

        await task;
        var resultProperty = task.GetType().GetProperty("Result");
        return resultProperty?.GetValue(task);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var entry in entries.Values)
        {
            entry.Subscription?.Dispose();
            await entry.SdkSession.DisposeAsync();
        }

        entries.Clear();
        if (client is not null)
        {
            await client.StopAsync();
            await client.DisposeAsync();
            client = null;
        }

        startSync.Dispose();
    }

    private async Task<CopilotClient> GetOrStartClientAsync(CancellationToken cancellationToken)
    {
        await startSync.WaitAsync(cancellationToken);
        try
        {
            if (client is not null)
                return client;

            var githubToken = await GetGitHubCliTokenAsync(cancellationToken);
            client = new CopilotClient(new CopilotClientOptions
            {
                Mode = CopilotClientMode.CodingAgent,
                GitHub = new ClientGitHubOptions
                {
                    Token = githubToken,
                    UseLoggedInUser = true
                }
            });
            await client.StartAsync();
            return client;
        }
        finally
        {
            startSync.Release();
        }
    }

    private static async Task<string?> GetGitHubCliTokenAsync(CancellationToken cancellationToken)
    {
        try
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "gh",
                    Arguments = "auth token",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            if (!process.Start())
                return null;

            var token = (await process.StandardOutput.ReadToEndAsync(cancellationToken)).Trim();
            await process.WaitForExitAsync(cancellationToken);
            var exitCode = process.ExitCode;
            process.Dispose();
            return exitCode == 0 && !string.IsNullOrWhiteSpace(token) ? token : null;
        }
        catch
        {
            return null;
        }
    }

    private void HandleSessionEvent(CopilotSessionEntry entry, SessionEvent evt)
    {
        switch (evt)
        {
            case AssistantMessageDeltaEvent delta:
                entry.ObserveResponseDelta(delta.Data.DeltaContent);
                _ = PublishStreamAsync(
                    new CopilotSessionStreamUpdate(entry.Id, delta.Data.DeltaContent, false),
                    CancellationToken.None);
                break;
            case AssistantMessageEvent message:
                var metrics = entry.CompleteResponseMetrics(message.Data.Content);
                var assistantMessage = new CopilotSessionMessage(
                    "assistant",
                    message.Data.Content,
                    DateTimeOffset.UtcNow,
                    metrics.TokenCount,
                    metrics.TokensPerSecond,
                    metrics.TimeToFirstTokenMs,
                    metrics.PrefillDurationMs,
                    metrics.DecodeDurationMs);
                var completed = entry.Update(
                    CopilotSessionState.Completed,
                    null,
                    appendMessage: assistantMessage);
                _ = PublishUpdateAsync("CopilotSession_Update", completed, CancellationToken.None);
                _ = PublishStreamAsync(
                    new CopilotSessionStreamUpdate(entry.Id, message.Data.Content, true, completed),
                    CancellationToken.None);
                break;
            case SessionErrorEvent error:
                var errored = entry.Update(
                    CopilotSessionState.Error,
                    error.Data.Message,
                    appendMessage: null);
                _ = PublishUpdateAsync("CopilotSession_Update", errored, CancellationToken.None);
                _ = PublishStreamAsync(
                    new CopilotSessionStreamUpdate(entry.Id, string.Empty, true, errored),
                    CancellationToken.None);
                break;
            case SessionIdleEvent:
                if (entry.Status.State == CopilotSessionState.Sending)
                {
                    var idle = entry.Update(CopilotSessionState.Completed, null, appendMessage: null);
                    _ = PublishUpdateAsync("CopilotSession_Update", idle, CancellationToken.None);
                    _ = PublishStreamAsync(
                        new CopilotSessionStreamUpdate(entry.Id, string.Empty, true, idle),
                        CancellationToken.None);
                }
                break;
        }
    }

    private async Task PublishReadAsync(CancellationToken cancellationToken)
    {
        var statuses = await CopilotSession_ReadAsync(cancellationToken);
        await publisher.PublishReadAsync(statuses, cancellationToken);
        if (CopilotSession_Read is { } handler)
            await handler(statuses);
    }

    private async Task PublishUpdateAsync(
        string eventName,
        CopilotSessionStatus status,
        CancellationToken cancellationToken)
    {
        var handler = eventName switch
        {
            "CopilotSession_Create" => CopilotSession_Create,
            "CopilotSession_Update" => CopilotSession_Update,
            _ => null
        };
        if (eventName == "CopilotSession_Create")
            await publisher.PublishCreateAsync(status, cancellationToken);
        else if (eventName == "CopilotSession_Update")
            await publisher.PublishUpdateAsync(status, cancellationToken);
        if (handler is not null)
            await handler(status);
    }

    private async Task PublishDeleteAsync(
        CopilotSessionStatus status,
        CancellationToken cancellationToken)
    {
        await publisher.PublishDeleteAsync(status, cancellationToken);
        if (CopilotSession_Delete is { } handler)
            await handler(status);
    }

    private async Task PublishStreamAsync(
        CopilotSessionStreamUpdate update,
        CancellationToken cancellationToken)
    {
        await publisher.PublishStreamAsync(update, cancellationToken);
        if (CopilotSession_Stream is { } handler)
            await handler(update);
    }

    private sealed class CopilotSessionEntry
    {
        private readonly object sync = new();
        private Stopwatch? responseStopwatch;
        private double? responseTimeToFirstTokenMs;

        public CopilotSessionEntry(Guid id, CopilotSession sdkSession, CopilotSessionStatus status)
        {
            Id = id;
            SdkSession = sdkSession;
            this.status = status;
        }

        public Guid Id { get; }
        public CopilotSession SdkSession { get; }
        public IDisposable? Subscription { get; set; }
        public CopilotSessionStatus Status
        {
            get
            {
                lock (sync)
                    return status;
            }
        }

        private CopilotSessionStatus status;

        public void StartResponseTiming()
        {
            responseStopwatch = Stopwatch.StartNew();
            responseTimeToFirstTokenMs = null;
        }

        public void ObserveResponseDelta(string? delta)
        {
            if (!string.IsNullOrEmpty(delta) && responseTimeToFirstTokenMs is null)
                responseTimeToFirstTokenMs = responseStopwatch?.Elapsed.TotalMilliseconds;
        }

        public (int TokenCount, double? TokensPerSecond, double? TimeToFirstTokenMs, double? PrefillDurationMs, double? DecodeDurationMs)
            CompleteResponseMetrics(string content)
        {
            var wallTimeMs = responseStopwatch?.Elapsed.TotalMilliseconds;
            responseStopwatch?.Stop();
            var ttft = responseTimeToFirstTokenMs;
            var tokenCount = Math.Max(1, (content.Length + 3) / 4);
            double? decodeDurationMs = wallTimeMs is double wall && ttft is double first
                ? Math.Max(0, wall - first)
                : wallTimeMs;
            var tokensPerSecond = tokenCount > 0 && decodeDurationMs is double decode && decode > 0
                ? tokenCount / (decode / 1000d)
                : (double?)null;
            var prefillDurationMs = ttft;
            return (tokenCount, tokensPerSecond, ttft, prefillDurationMs, decodeDurationMs);
        }

        public CopilotSessionStatus Update(
            CopilotSessionState state,
            string? error,
            CopilotSessionMessage? appendMessage)
        {
            lock (sync)
            {
                var messages = appendMessage is null
                    ? status.Messages
                    : status.Messages.Append(appendMessage).ToArray();
                status = status with
                {
                    State = state,
                    Error = error,
                    Messages = messages,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
                return status;
            }
        }
    }
}
