using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Esi.AI.Module.Avatar
{
    /// <summary>
    /// Identifies a message in an avatar conversation.
    /// </summary>
    public enum AvatarConversationRole
    {
        /// <summary>A message entered by the visitor.</summary>
        User,

        /// <summary>A message returned by the receptionist assistant.</summary>
        Assistant
    }

    /// <summary>
    /// Represents one visitor or assistant message.
    /// </summary>
    /// <param name="Role">The message author.</param>
    /// <param name="Content">The message text.</param>
    public sealed record AvatarConversationMessage(AvatarConversationRole Role, string Content);

    /// <summary>
    /// Sends receptionist conversations to an OpenAI-compatible chat completions endpoint.
    /// </summary>
    public interface IAvatarConversationService
    {
        /// <summary>
        /// Gets the assistant's reply for the supplied conversation.
        /// </summary>
        /// <param name="conversation">Recent user and assistant messages ending with a user message.</param>
        /// <param name="cancellationToken">A token that cancels the HTTP request.</param>
        /// <returns>The assistant's reply.</returns>
        Task<string> GetReplyAsync(
            IReadOnlyList<AvatarConversationMessage> conversation,
            CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Configuration for the receptionist chat endpoint.
    /// </summary>
    public sealed class AvatarOptions
    {
        /// <summary>The configuration section used by Esi.Terminal.</summary>
        public const string SectionName = "Avatar";

        /// <summary>Gets or sets the full chat completions endpoint URI.</summary>
        public string Endpoint { get; set; } = string.Empty;

        /// <summary>Gets or sets the model name accepted by the endpoint.</summary>
        public string Model { get; set; } = string.Empty;

        /// <summary>Gets or sets the optional bearer token for the endpoint.</summary>
        public string? ApiKey { get; set; }
    }

    /// <inheritdoc />
    public sealed class AvatarConversationService : IAvatarConversationService
    {
        /// <summary>The maximum number of characters accepted in a visitor message.</summary>
        public const int MaximumUserMessageLength = 500;

        /// <summary>The maximum number of characters accepted in an assistant reply.</summary>
        public const int MaximumAssistantMessageLength = 1200;

        /// <summary>The maximum number of conversation messages sent to the endpoint.</summary>
        public const int MaximumConversationMessages = 8;

        private const string ReceptionistInstructions =
            "Du bist ein freundlicher digitaler Empfang. Antworte kurz und auf Deutsch. " +
            "Begrüße Besucher und beantworte nur allgemeine, bereitgestellte Rezeptionsfragen. " +
            "Bitte niemals um persönliche, medizinische oder vertrauliche Daten. " +
            "Gib keine medizinische Beratung und erfinde keine Öffnungszeiten, Adressen oder Termine. " +
            "Wenn du etwas nicht sicher beantworten kannst, bitte den Besucher, mit einem Mitarbeitenden zu sprechen.";

        private readonly HttpClient _httpClient;
        private readonly AvatarOptions _options;

        /// <summary>
        /// Initializes a new instance of the <see cref="AvatarConversationService"/> class.
        /// </summary>
        /// <param name="httpClient">The HTTP client used for the configured chat endpoint.</param>
        /// <param name="options">The receptionist endpoint configuration.</param>
        public AvatarConversationService(HttpClient httpClient, IOptions<AvatarOptions> options)
        {
            ArgumentNullException.ThrowIfNull(httpClient);
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.Value);

            _httpClient = httpClient;
            _options = options.Value;
        }

        /// <inheritdoc />
        public async Task<string> GetReplyAsync(
            IReadOnlyList<AvatarConversationMessage> conversation,
            CancellationToken cancellationToken = default)
        {
            ValidateConversation(conversation);

            if (string.IsNullOrWhiteSpace(_options.Model))
            {
                throw new InvalidOperationException("The avatar model is not configured.");
            }

            var endpoint = GetEndpoint();
            var requestMessages = new List<object>
            {
                new { role = "system", content = ReceptionistInstructions }
            };

            requestMessages.AddRange(conversation.Select(message => (object)new
            {
                role = message.Role == AvatarConversationRole.User ? "user" : "assistant",
                content = message.Content
            }));

            // References: https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(new
                {
                    model = _options.Model,
                    messages = requestMessages
                })
            };

            if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            {
                if (_options.ApiKey.Any(char.IsControl))
                {
                    throw new InvalidOperationException("The avatar API key contains unsupported characters.");
                }

                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
            }

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    "The avatar chat endpoint returned an unsuccessful status code.",
                    null,
                    response.StatusCode);
            }

            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var result = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken);
            return ReadReply(result.RootElement);
        }

        private static void ValidateConversation(IReadOnlyList<AvatarConversationMessage> conversation)
        {
            ArgumentNullException.ThrowIfNull(conversation);

            if (conversation.Count is < 1 or > MaximumConversationMessages)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(conversation),
                    $"A conversation must contain between 1 and {MaximumConversationMessages} messages.");
            }

            foreach (var message in conversation)
            {
                if (message is null || !Enum.IsDefined(message.Role))
                {
                    throw new ArgumentException("The conversation contains an invalid message.", nameof(conversation));
                }

                var maximumLength = message.Role == AvatarConversationRole.User
                    ? MaximumUserMessageLength
                    : MaximumAssistantMessageLength;

                if (string.IsNullOrWhiteSpace(message.Content) || message.Content.Length > maximumLength)
                {
                    throw new ArgumentException("A conversation message is empty or too long.", nameof(conversation));
                }
            }

            if (conversation[^1].Role != AvatarConversationRole.User)
            {
                throw new ArgumentException("The conversation must end with a user message.", nameof(conversation));
            }
        }

        private Uri GetEndpoint()
        {
            if (!Uri.TryCreate(_options.Endpoint, UriKind.Absolute, out var endpoint)
                || !string.IsNullOrEmpty(endpoint.UserInfo)
                || !(endpoint.Scheme == Uri.UriSchemeHttps
                    || endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback))
            {
                throw new InvalidOperationException(
                    "The avatar endpoint must be an absolute HTTPS URI or a loopback HTTP URI.");
            }

            return endpoint;
        }

        private static string ReadReply(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                throw new InvalidDataException("The avatar chat endpoint returned no choices.");
            }

            var firstChoice = choices[0];
            if (firstChoice.ValueKind != JsonValueKind.Object
                || !firstChoice.TryGetProperty("message", out var message)
                || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("content", out var content)
                || content.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("The avatar chat endpoint returned an invalid message.");
            }

            var reply = content.GetString();
            if (string.IsNullOrWhiteSpace(reply) || reply.Length > MaximumAssistantMessageLength)
            {
                throw new InvalidDataException("The avatar chat endpoint returned an empty or oversized reply.");
            }

            return reply.Trim();
        }
    }
}
