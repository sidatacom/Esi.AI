using System.Runtime.CompilerServices;
using System.Net;
using System.Text;
using Esi.AI.Core.ModelLoading;
using Esi.AI.Models;
using Esi.AI.Studio.Contracts;
using Microsoft.Agents.AI;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using AgentChatMessage = Microsoft.Extensions.AI.ChatMessage;
using EsiChatMessage = Esi.AI.Models.PersistedChatMessage;

namespace Esi.AI.Studio.Services.Avatar;

/// <summary>Runs avatar turns through Microsoft Agent Framework and one allowed MCP tool.</summary>
public sealed class AgentFrameworkAvatarRuntime(
    OpenAiBackendBridgeServer bridge,
    ModelRuntime modelRuntime,
    IInferenceScheduler scheduler,
    DataService dataService,
    IServer server,
    AvatarMcpAccessKey mcpAccessKey,
    IOptions<AvatarAgentOptions> options,
    ILoggerFactory loggerFactory) : IAvatarAgentRuntime
{
    private readonly AvatarAgentOptions options = options?.Value
        ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatStreamUpdate> RunAsync(
        Guid operationId,
        Guid chatId,
        ChatExchangeRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (operationId == Guid.Empty || chatId == Guid.Empty)
        {
            throw new ArgumentException(
                "Avatar operation and chat identifiers are required.");
        }

        if (string.IsNullOrWhiteSpace(request.Content)
            || string.IsNullOrWhiteSpace(request.ModelPath)
            || string.IsNullOrWhiteSpace(request.Backend))
        {
            throw new ArgumentException(
                "A user message, model path, and backend are required.",
                nameof(request));
        }

        var chat = await dataService.Chat_ReadAsync(
            chatId,
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "The selected avatar chat no longer exists.");
        var mcpEndpoint = ResolveMcpEndpoint();
        await using var mcpClient = await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = mcpEndpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["X-Esi-Avatar-Mcp-Key"] = mcpAccessKey.Value,
                    ["X-Esi-Avatar-Operation"] = operationId.ToString("D")
                }
            }),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var tools = await mcpClient.ListToolsAsync(
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (tools.Count != 1
            || !string.Equals(
                tools[0].Name,
                "appointment.confirm",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The avatar MCP catalog must expose only appointment.confirm.");
        }

        using var chatClient = new StudioLocalChatClient(
            bridge,
            modelRuntime,
            scheduler,
            request.ModelPath,
            request.Backend,
            request.BackendVariantId);
        var agent = new ChatClientAgent(
            chatClient,
            instructions: options.Instructions,
            name: "EsiAvatar",
            description: "Esi reception appointment confirmation agent",
            tools: [tools[0]],
            loggerFactory: loggerFactory);
        var session = await agent.CreateSessionAsync(
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var messages = chat.Messages
            .Select(ToAgentMessage)
            .Append(new AgentChatMessage(
                ChatRole.User,
                request.Content.Trim()))
            .ToArray();
        var response = new StringBuilder();
        await foreach (var update in agent.RunStreamingAsync(
                           messages,
                           session,
                           cancellationToken: cancellationToken)
                           .WithCancellation(cancellationToken)
                           .ConfigureAwait(false))
        {
            if (string.IsNullOrEmpty(update.Text))
            {
                continue;
            }

            response.Append(update.Text);
            yield return new ChatStreamUpdate(chatId, update.Text);
        }

        var text = response.ToString().Trim();
        if (text.Length == 0)
        {
            throw new InvalidOperationException(
                "The avatar agent returned an empty response.");
        }

        var persisted = await dataService.PersistAgentChatUpdateAsync(
            chatId,
            request.Content.Trim(),
            new GenerationResult(text, 0, TimeSpan.Zero, 0),
            request.ModelPath,
            request.Backend,
            cancellationToken).ConfigureAwait(false);
        if (persisted is null)
        {
            throw new InvalidOperationException(
                "The avatar chat could not be persisted.");
        }

        yield return new ChatStreamUpdate(
            chatId,
            string.Empty,
            true,
            persisted);
    }

    private Uri ResolveMcpEndpoint()
    {
        if (!string.IsNullOrWhiteSpace(options.McpEndpoint))
        {
            return ValidateEndpoint(options.McpEndpoint);
        }

        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var address = addresses?
            .Select(NormalizeAddress)
            .Where(item => item is not null)
            .OrderBy(item =>
                item!.StartsWith(
                    "http:",
                    StringComparison.OrdinalIgnoreCase)
                    ? 0
                    : 1)
            .FirstOrDefault();
        if (address is null)
        {
            throw new InvalidOperationException(
                "The internal avatar MCP endpoint could not be resolved.");
        }

        return new Uri(
            $"{address.TrimEnd('/')}/mcp/avatar",
            UriKind.Absolute);
    }

    private static Uri ValidateEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
                && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        {
            throw new InvalidOperationException(
                "AvatarAgent:McpEndpoint must be HTTPS or loopback HTTP.");
        }

        return uri;
    }

    private static string? NormalizeAddress(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("[::]", StringComparison.Ordinal)
            || uri.Host.Equals("0.0.0.0", StringComparison.Ordinal))
        {
            var builder = new UriBuilder(uri)
            {
                Host = IPAddress.Loopback.ToString()
            };
            return builder.Uri.GetLeftPart(UriPartial.Authority);
        }

        return uri.IsLoopback
            ? uri.GetLeftPart(UriPartial.Authority)
            : null;
    }

    private static AgentChatMessage ToAgentMessage(EsiChatMessage message) =>
        string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)
            ? new AgentChatMessage(ChatRole.Assistant, message.Content)
            : new AgentChatMessage(ChatRole.User, message.Content);
}
