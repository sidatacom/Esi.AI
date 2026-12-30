using Esi.AI.Models;
using Esi.AI.Studio.Contracts;

namespace Esi.AI.Studio.Services;

/// <summary>Creates server-owned avatar chat and audio sessions for Studio hubs.</summary>
public interface IAvatarStudioSessionService
{
    /// <summary>Creates a persisted chat, loads the selected model, and starts audio processing.</summary>
    /// <param name="connectionId">The caller's Studio SignalR connection identifier.</param>
    /// <param name="request">Validated client voice preferences.</param>
    /// <param name="useAvatarHub">Whether responses must use the restricted avatar hub.</param>
    /// <param name="cancellationToken">A token that cancels startup.</param>
    /// <returns>The created audio session.</returns>
    Task<AvatarStudioStartResult> StartAsync(
        string connectionId,
        AvatarStudioStartRequest request,
        bool useAvatarHub,
        CancellationToken cancellationToken = default);
}

/// <summary>Creates and starts server-owned avatar chat sessions.</summary>
internal sealed class AvatarStudioSessionService(
    IDataService dataService,
    AudioChatService audioChatService,
    IConfiguration configuration) : IAvatarStudioSessionService
{
    private readonly IDataService dataService = dataService
        ?? throw new ArgumentNullException(nameof(dataService));
    private readonly AudioChatService audioChatService = audioChatService
        ?? throw new ArgumentNullException(nameof(audioChatService));
    private readonly IConfiguration configuration = configuration
        ?? throw new ArgumentNullException(nameof(configuration));

    /// <inheritdoc />
    public async Task<AvatarStudioStartResult> StartAsync(
        string connectionId,
        AvatarStudioStartRequest request,
        bool useAvatarHub,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        var readiness = audioChatService.Readiness();
        if (!readiness.IsReady)
        {
            throw new InvalidOperationException(
                readiness.WhisperIssue
                ?? readiness.TtsIssue
                ?? readiness.ConfigurationIssue
                ?? "The avatar audio runtime is not ready.");
        }

        var loaded = await dataService.LoadedModel_ReadAsync(cancellationToken).ConfigureAwait(false);
        var configurationId = request.ModelConfigurationId ?? ReadDefaultConfigurationId();
        if (configurationId.HasValue && !IsLoadedConfiguration(loaded, await ReadConfigurationPathAsync(
            configurationId.Value,
            cancellationToken).ConfigureAwait(false)))
        {
            loaded = await LoadConfigurationAsync(
                configurationId.Value,
                cancellationToken).ConfigureAwait(false);
        }

        if (!loaded.IsModelLoaded
            || string.IsNullOrWhiteSpace(loaded.ModelPath)
            || string.IsNullOrWhiteSpace(loaded.Backend))
        {
            throw new InvalidOperationException(
                configurationId.HasValue
                    ? "The configured Studio avatar model could not be loaded."
                    : "No Studio avatar model is loaded and no default configuration is set.");
        }

        var chat = await dataService.Chat_CreateAsync(
            new CreateChatRequest("Avatar reception"),
            cancellationToken).ConfigureAwait(false);
        var systemPrompt = configuration["Avatar:SystemPrompt"];
        var audioRequest = new AudioChatStartRequest(
                chat.Id,
                loaded.ModelPath,
                loaded.Backend,
                loaded.BackendVariantId,
                systemPrompt,
                request.VoiceProfileId,
                request.VoiceGender,
                request.DefaultLocale,
                request.SynthesisSettings);
        var session = useAvatarHub
            ? await audioChatService.StartForAvatarHubAsync(
                    connectionId,
                    audioRequest,
                    cancellationToken)
                .ConfigureAwait(false)
            : await audioChatService.StartAsync(
                    connectionId,
                    audioRequest,
                    cancellationToken)
                .ConfigureAwait(false);
        return new AvatarStudioStartResult(session);
    }

    private static void ValidateRequest(AvatarStudioStartRequest request)
    {
        if (request.VoiceProfileId?.Length > 200)
        {
            throw new ArgumentException(
                "The voice profile identifier is too long.",
                nameof(request));
        }

        if (request.VoiceGender?.Length > 50)
        {
            throw new ArgumentException(
                "The voice gender is too long.",
                nameof(request));
        }

        if (request.DefaultLocale?.Length > 35)
        {
            throw new ArgumentException(
                "The locale is too long.",
                nameof(request));
        }

        if (!double.IsFinite(request.SynthesisSettings.Volume)
            || request.SynthesisSettings.Volume <= 0
            || request.SynthesisSettings.Volume > 2)
        {
            throw new ArgumentException(
                "The synthesis volume must be finite and between zero and two.",
                nameof(request));
        }
    }

    private Guid? ReadDefaultConfigurationId()
    {
        var value = configuration["Avatar:ConfigurationId"];
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Guid.TryParse(value, out var id)
            ? id
            : throw new InvalidOperationException(
                "Avatar:ConfigurationId must be a valid identifier.");
    }

    private async Task<ModelConfiguration?> ReadConfigurationPathAsync(
        Guid configurationId,
        CancellationToken cancellationToken)
    {
        return await dataService.ModelConfiguration_ReadAsync(
            configurationId,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<ModelLoadStatus> LoadConfigurationAsync(
        Guid configurationId,
        CancellationToken cancellationToken)
    {
        var modelConfiguration = await ReadConfigurationPathAsync(
            configurationId,
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "The selected avatar model configuration was not found.");
        var model = (await dataService.Model_ReadAsync(cancellationToken).ConfigureAwait(false))
            .SingleOrDefault(item => string.Equals(
                item.Path,
                modelConfiguration.ModelPath,
                StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                "The configured avatar model was not found in Studio.");

        return await dataService.LoadConfiguredModelAsync(
            new ApplicationModelLoadRequest(model.Id, modelConfiguration.Id),
            cancellationToken).ConfigureAwait(false);
    }

    private static bool IsLoadedConfiguration(
        ModelLoadStatus loaded,
        ModelConfiguration? configuration)
    {
        if (configuration is null || !loaded.IsModelLoaded)
        {
            return false;
        }

        return string.Equals(
                   loaded.ModelPath,
                   configuration.ModelPath,
                   StringComparison.OrdinalIgnoreCase)
               && string.Equals(
                   loaded.BackendVariantId,
                   configuration.BackendVariantId,
                   StringComparison.OrdinalIgnoreCase);
    }
}
