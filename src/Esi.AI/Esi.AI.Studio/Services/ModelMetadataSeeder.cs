using System.Text.Json;
using Esi.AI.Models;
using Esi.AI.Studio.Data;
using Microsoft.EntityFrameworkCore;

namespace Esi.AI.Studio.Services;

public sealed class ModelMetadataSeeder(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    IModelDirectoryCatalog? modelDirectoryCatalog = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var modelRoot = modelDirectoryCatalog?.GetModelDirectories().FirstOrDefault() ?? "/home/llm/models";
        foreach (var seed in CreateSeeds(modelRoot))
        {
            var entity = await db.ModelMetadata
                .SingleOrDefaultAsync(item => item.ModelPath == seed.ModelPath, cancellationToken);
            if (entity is null)
            {
                db.ModelMetadata.Add(new ModelMetadataEntity
                {
                    Id = Guid.NewGuid(),
                    ModelPath = seed.ModelPath,
                    CompatibleBackendsJson = JsonSerializer.Serialize(seed.CompatibleBackends, JsonOptions),
                    CapabilitiesJson = JsonSerializer.Serialize(seed.Capabilities, JsonOptions),
                    HuggingFaceModelId = seed.HuggingFaceModelId,
                    HuggingFaceRevision = seed.HuggingFaceRevision,
                    HuggingFaceSynchronizedAtUtc = seed.HuggingFaceSynchronizedAtUtc,
                    IsManuallyConfigured = true,
                    UpdatedAtUtc = DateTime.UtcNow
                });
                continue;
            }

            var compatibleBackendsJson = JsonSerializer.Serialize(seed.CompatibleBackends, JsonOptions);
            var capabilitiesJson = JsonSerializer.Serialize(seed.Capabilities, JsonOptions);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                 UPDATE ModelMetadata
                 SET CompatibleBackendsJson = {compatibleBackendsJson},
                     CapabilitiesJson = {capabilitiesJson},
                     HuggingFaceModelId = {seed.HuggingFaceModelId},
                     HuggingFaceRevision = {seed.HuggingFaceRevision},
                     HuggingFaceSynchronizedAtUtc = {seed.HuggingFaceSynchronizedAtUtc},
                     IsManuallyConfigured = 1,
                     UpdatedAtUtc = {DateTime.UtcNow}
                 WHERE ModelPath = {seed.ModelPath}
                 """,
                cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static IReadOnlyList<ModelMetadataSeed> CreateSeeds(string modelRoot)
    {
        var now = DateTime.UtcNow;
        var textOnly = new ModelCapabilities(
            ToolCalling: false,
            ImageInput: false,
            AgentMode: false,
            Thinking: false);
        var vllmQwen = new ModelCapabilities(
            ToolCalling: true,
            ImageInput: false,
            AgentMode: true,
            Thinking: true);
        var qwen4 = new ModelCapabilities(
            ToolCalling: true,
            ImageInput: false,
            AgentMode: true,
            Thinking: true);
        var benchmarkQwen4Gguf = ResolveCompleteQwen4Gguf(modelRoot);

        return
        [
            new("/home/llm/models/reference/llama/Qwen2.5-1.5B-Instruct-Q4_K_M.gguf",
                "bartowski/Qwen2.5-1.5B-Instruct-GGUF",
                [ConfigurationBackend.Llama],
                textOnly,
                now),
            new("/home/llm/models/reference/openvino",
                "OpenVINO/Qwen2.5-1.5B-Instruct-int4-ov",
                [ConfigurationBackend.OpenVino],
                textOnly,
                now),
            new("/home/llm/models/benchmark/openvino/Qwen3.8-27B-Uncensored-int4-awq-g128-ov",
                "Wondernutts/Qwen3.8-27B-Uncensored-int4-awq-g128-ov",
                [ConfigurationBackend.OpenVino],
                textOnly,
                now),
            new("/home/llm/models/reference/vllm",
                "Qwen/Qwen2.5-1.5B-Instruct",
                [ConfigurationBackend.Vllm],
                textOnly,
                now),
            new("/home/llm/models/benchmark/vllm",
                "kernelogic/Qwen3.8-27B-Uncensored-GPTQ-Int4-sym-G128-MTP-BF16",
                [ConfigurationBackend.Vllm],
                vllmQwen,
                now),
            new(Path.Combine(modelRoot, "Qwen4-35B-A3B-abliterated-Strata", "Qwen4-35B-A3B-Balanced-v3-abliterated.strata"),
                "SC117/Qwen4-35B-A3B-abliterated-Strata",
                [ConfigurationBackend.Strata],
                qwen4,
                now),
            new(benchmarkQwen4Gguf,
                "unsloth/Qwen4-35B-A3B-GGUF",
                [ConfigurationBackend.Llama, ConfigurationBackend.Vllm],
                qwen4,
                now)
        ];
    }

    private static string ResolveCompleteQwen4Gguf(string modelRoot)
    {
        var candidates = new[]
        {
            Path.Combine(modelRoot, "UD-IQ4_XS", "Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf"),
            "/mnt/synology-backup/models/UD-IQ4_XS/Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf",
            "/home/llm/models/UD-IQ4_XS/Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf",
            Path.Combine(modelRoot, "development", "Qwen4-35B-A3B-abliterated-UD-IQ4_XS", "UD-IQ4_XS", "Qwen4-35B-A3B-abliterated-UD-IQ4_XS-00001-of-00002.gguf")
        };
        foreach (var candidate in candidates)
        {
            var secondShard = candidate.Replace(
                "00001-of-00002.gguf",
                "00002-of-00002.gguf",
                StringComparison.OrdinalIgnoreCase);
            if (File.Exists(candidate) && File.Exists(secondShard) &&
                new FileInfo(candidate).Length > 0 &&
                new FileInfo(secondShard).Length > 0)
                return candidate;
        }

        return candidates[0];
    }

    private sealed record ModelMetadataSeed(
        string ModelPath,
        string HuggingFaceModelId,
        IReadOnlyList<ConfigurationBackend> CompatibleBackends,
        ModelCapabilities Capabilities,
        DateTime? HuggingFaceSynchronizedAtUtc,
        string? HuggingFaceRevision = null);
}
