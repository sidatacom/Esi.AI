using Esi.AI.Models;
using Esi.AI.Studio.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Esi.AI.Studio.Services;

/// <summary>Owns the persisted application-wide settings used by server runtime policies.</summary>
public sealed class ApplicationSettingsService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    IOptions<InferenceTimeoutOptions>? timeoutOptions = null,
    IOptions<ModelLibraryOptions>? modelLibraryOptions = null)
{
    private readonly InferenceTimeoutOptions defaults = timeoutOptions?.Value ?? new();
    private readonly ModelLibraryOptions modelLibraryDefaults = modelLibraryOptions?.Value ?? new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Reads the current application settings or returns configured defaults on first use.</summary>
    public async Task<ApplicationSettings> ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.ApplicationSettings.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (entity is null || string.IsNullOrWhiteSpace(entity.InferenceTimeoutsJson))
            return CreateDefaults();

        try
        {
            return JsonSerializer.Deserialize<ApplicationSettings>(entity.InferenceTimeoutsJson, JsonOptions)
                ?? CreateDefaults();
        }
        catch (JsonException)
        {
            return CreateDefaults();
        }
    }

    /// <summary>Validates and persists application settings as the single global settings record.</summary>
    public async Task<ApplicationSettings> UpdateAsync(ApplicationSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Validate(settings);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.ApplicationSettings.SingleOrDefaultAsync(cancellationToken)
            ?? new ApplicationSettingsEntity { Id = 1 };
        entity.InferenceTimeoutsJson = JsonSerializer.Serialize(settings, JsonOptions);
        entity.UpdatedAtUtc = DateTime.UtcNow;
        if (db.Entry(entity).State == EntityState.Detached)
            db.ApplicationSettings.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return settings;
    }

    /// <summary>Seeds the central settings record once without overwriting existing user settings.</summary>
    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var defaults = CreateDefaults();
        var entity = await db.ApplicationSettings.SingleOrDefaultAsync(cancellationToken)
            ?? new ApplicationSettingsEntity { Id = 1 };

        ApplicationSettings settings;
        if (string.IsNullOrWhiteSpace(entity.InferenceTimeoutsJson))
        {
            settings = defaults;
        }
        else
        {
            try
            {
                settings = JsonSerializer.Deserialize<ApplicationSettings>(entity.InferenceTimeoutsJson, JsonOptions) ?? defaults;
            }
            catch (JsonException)
            {
                settings = defaults;
            }
        }

        var modelLibrary = settings.ModelLibrary ?? new ModelLibrarySettings();
        var enabledBackendIds = settings.EnabledBackendIds is { Count: > 0 }
            ? settings.EnabledBackendIds
                .Where(id => !id.StartsWith("vllm.", StringComparison.OrdinalIgnoreCase))
                .Concat(["strata.nvidia", "iais", "bline"])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : [
                "llama.vulkan",
                "llama.cuda12",
                "llama.sycl",
                "openvino",
                "strata.intel",
                "strata.nvidia",
                "iais",
                "bline"
            ];
        settings = settings with
        {
            EnabledBackendIds = enabledBackendIds,
            LastSelectedBackend = settings.LastSelectedBackend == ConfigurationBackend.Vllm
                ? ConfigurationBackend.Llama
                : settings.LastSelectedBackend,
            LastSelectedBackendId = settings.LastSelectedBackendId?.StartsWith("vllm.", StringComparison.OrdinalIgnoreCase) == true
                ? "llama.vulkan"
                : settings.LastSelectedBackendId,
            ModelLibrary = modelLibrary with
            {
                Directories = modelLibrary.Directories is { Count: > 0 }
                    ? modelLibrary.Directories
                    : ["/home/llm/models"]
            }
        };

        entity.InferenceTimeoutsJson = JsonSerializer.Serialize(settings, JsonOptions);
        entity.UpdatedAtUtc = DateTime.UtcNow;
        if (db.Entry(entity).State == EntityState.Detached)
            db.ApplicationSettings.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
    }

    private ApplicationSettings CreateDefaults() => new ApplicationSettings(
        InferenceTimeoutPolicy.BackendNames
            .Select(backend => defaults.Backends.TryGetValue(backend, out var configured)
                ? new InferenceTimeoutSettings(backend, configured.BaseSeconds, configured.SecondsPerTool, configured.SecondsPerPrefillToken)
                : new InferenceTimeoutSettings(backend, defaults.BaseSeconds, defaults.SecondsPerTool, defaults.SecondsPerPrefillToken))
            .ToArray(),
            BackendSandbox: new BackendSandboxSettings(),
            ModelLibrary: new ModelLibrarySettings(
                ["/home/llm/models"],
                modelLibraryDefaults.SearchLimit,
                modelLibraryDefaults.MaxParallelDownloads,
                modelLibraryDefaults.MaxParallelFileDownloads,
                modelLibraryDefaults.HuggingFaceToken),
            EnabledBackendIds:
            [
                "llama.vulkan",
                "llama.cuda12",
                "llama.sycl",
                "openvino",
                "strata.intel",
                "strata.nvidia",
                "iais",
                "bline"
            ]);

    private static void Validate(ApplicationSettings settings)
    {
        if (settings.InferenceTimeouts is null || settings.InferenceTimeouts.Count == 0 ||
            settings.InferenceTimeouts.Any(setting => string.IsNullOrWhiteSpace(setting.Backend) ||
                !double.IsFinite(setting.BaseSeconds) || setting.BaseSeconds < 0 ||
                !double.IsFinite(setting.SecondsPerTool) || setting.SecondsPerTool < 0 ||
                !double.IsFinite(setting.SecondsPerPrefillToken) || setting.SecondsPerPrefillToken < 0))
            throw new ArgumentException("Every backend requires finite, non-negative inference timeout values.", nameof(settings));

        if (settings.EnabledBackendIds is { } enabledBackendIds &&
            (enabledBackendIds.Count == 0 ||
                enabledBackendIds.Any(string.IsNullOrWhiteSpace) ||
                enabledBackendIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() != enabledBackendIds.Count))
            throw new ArgumentException("At least one valid, unique backend ID must be enabled.", nameof(settings));

        var sandbox = settings.BackendSandbox ?? new BackendSandboxSettings();
        if (sandbox.CpuQuotaPercent <= 0 ||
            sandbox.TaskLimit <= 0 ||
            sandbox.DiagnosticTimeoutSeconds <= 0 ||
            sandbox.WorkerTimeoutSeconds <= 0 ||
            string.IsNullOrWhiteSpace(sandbox.MemoryLimitBytes))
            throw new ArgumentException("Backend sandbox limits must be positive and include a memory limit.", nameof(settings));

        var modelDirectories = settings.ModelLibrary?.Directories?.Where(directory => !string.IsNullOrWhiteSpace(directory)).ToArray() ?? [];
        if (modelDirectories.Length != 1)
            throw new ArgumentException("Exactly one local model directory must be configured.", nameof(settings));
    }
}