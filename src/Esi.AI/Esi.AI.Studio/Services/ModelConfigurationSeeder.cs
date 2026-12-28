using System.Text.Json;
using System.Text.RegularExpressions;
using Esi.AI.Models;
using Esi.AI.Studio.Data;
using Microsoft.EntityFrameworkCore;

namespace Esi.AI.Studio.Services;

public sealed class ModelConfigurationSeeder(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    IModelDirectoryCatalog? modelDirectoryCatalog = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var seeds = CreateSeeds(GetModelRoot());
        var canonicalIds = seeds
            .Select(seed => seed.Id)
            .ToHashSet();
        if (db.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
            await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            foreach (var seed in seeds)
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                var canonicalId = seed.Id.ToString("D");
                command.CommandText =
                    $"DELETE FROM ModelConfigurations WHERE Id = upper('{canonicalId}') AND Id <> '{canonicalId}'";
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
        var existing = await db.ModelConfigurations
            .Where(item => canonicalIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);

        var allConfigurations = await db.ModelConfigurations.AsNoTracking().ToArrayAsync(cancellationToken);
        var legacyVllmConfigurations = allConfigurations
            .Where(item => item.Backend == ConfigurationBackend.Vllm ||
                           (!string.IsNullOrWhiteSpace(item.BackendVariantId) &&
                            item.BackendVariantId.StartsWith("vllm.", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (legacyVllmConfigurations.Length > 0)
        {
            var legacyIds = legacyVllmConfigurations.Select(item => item.Id).ToArray();
            await db.ModelConfigurations
                .Where(item => legacyIds.Contains(item.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }

        var allSettings = await db.ModelSettings.AsNoTracking().ToArrayAsync(cancellationToken);
        var legacyVllmSettings = allSettings
            .Where(item => item.Backend == ConfigurationBackend.Vllm ||
                           (!string.IsNullOrWhiteSpace(item.BackendVariantId) &&
                            item.BackendVariantId.StartsWith("vllm.", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (legacyVllmSettings.Length > 0)
        {
            var legacyIds = legacyVllmSettings.Select(item => item.Id).ToArray();
            await db.ModelSettings
                .Where(item => legacyIds.Contains(item.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }

        var legacyStrataSettings = await db.ModelSettings
            .Where(item => item.BackendVariantId == "strata.intel")
            .ToListAsync(cancellationToken);
        var benchmarkStrataSeed = seeds.Single(seed =>
            seed.Id == Guid.Parse("f8f9c0d8-86b5-4e77-8f08-6d62f6ad7c9b"));
        var benchmarkStrataJson = BackendConfigurationJson.Serialize(
            benchmarkStrataSeed.BackendVariantId,
            benchmarkStrataSeed.Payload,
            JsonOptions);
        foreach (var setting in legacyStrataSettings)
        {
            setting.Backend = ConfigurationBackend.Strata;
            setting.ModelPath = benchmarkStrataSeed.ModelPath;
            setting.ConfigurationId = benchmarkStrataSeed.Id;
            setting.ConfigurationJson = benchmarkStrataJson;
            setting.BackendVariantId = benchmarkStrataSeed.BackendVariantId;
            setting.UpdatedAtUtc = DateTime.UtcNow;
        }

        foreach (var seed in seeds)
        {
            var configurationJson = BackendConfigurationJson.Serialize(
                seed.BackendVariantId,
                seed.Payload,
                JsonOptions);
            if (existing.TryGetValue(seed.Id, out var entity))
            {
                entity.Name = seed.Name;
                entity.Description = seed.Description;
                entity.ModelPath = seed.ModelPath;
                entity.Backend = seed.Backend;
                entity.BackendVariantId = seed.BackendVariantId;
                entity.IsDefault = seed.IsDefault;
                entity.AutoLaunch = false;
                entity.SchemaVersion = 1;
                entity.ConfigurationJson = configurationJson;
                entity.UpdatedAtUtc = DateTime.UtcNow;
                continue;
            }

            db.ModelConfigurations.Add(new ModelConfigurationEntity
            {
                Id = seed.Id,
                Name = seed.Name,
                Description = seed.Description,
                ModelPath = seed.ModelPath,
                Backend = seed.Backend,
                BackendVariantId = seed.BackendVariantId,
                IsDefault = seed.IsDefault,
                AutoLaunch = false,
                SchemaVersion = 1,
                ConfigurationJson = configurationJson,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private string GetModelRoot() =>
        modelDirectoryCatalog?.GetModelDirectories().FirstOrDefault() ?? "/home/llm/models";

    private static IReadOnlyList<ModelConfigurationSeed> CreateSeeds(string modelRoot)
    {
        var referenceLlama = Path.Combine(modelRoot, "reference", "llama", "Qwen2.5-1.5B-Instruct-Q4_K_M.gguf");
        var referenceLlamaCuda = ResolveReferenceLlamaCuda(modelRoot);
        var referenceOpenVino = Path.Combine(modelRoot, "reference", "openvino");
        var referenceVllm = Path.Combine(modelRoot, "reference", "vllm");
        var benchmarkQwen4Gguf = ResolveCompleteQwen4Gguf(modelRoot);
        var benchmarkVllm = Path.Combine(modelRoot, "benchmark", "Qwen4-35B-A3B-int4-AutoRound");
        var benchmarkIais = Path.Combine(
            modelRoot,
            "urakozz",
            "Qwen4-35B-A3B-W4A16-g64-AutoRound-GPTQ");
        var benchmarkBline = Path.Combine(
            modelRoot,
            "nxtlvltech",
            "Muse-Glimmer-1.5-30B-B-Line-W4-g32");
        var benchmarkBlineDflash = Path.Combine(
            modelRoot,
            "nxtlvltech",
            "Muse-Glimmer-1.5-30B-B-Line-DBlaze-P7");
        var referenceStrata = Path.Combine(
            modelRoot,
            "Qwen4-35B-A3B-abliterated-Strata",
            "Qwen4-35B-A3B-Balanced-v3-abliterated.strata");
        var benchmarkStrata = Path.Combine(
            modelRoot,
            "SC117-Qwen4-35B-A3B-abliterated-GSQ-RCO-GGUF",
            "IQ3_XXS",
            "Qwen4-35B-A3B-GSQ-RCO-IQ3_XXS-abliterated-00001-of-00002.gguf");
        var benchmarkStrataData = Path.Combine(
            modelRoot,
            "SC117-Qwen4-35B-A3B-abliterated-GSQ-RCO-GGUF",
            "IQ3_XXS",
            "strata-data");
        var benchmarkStrataCompact = Path.Combine(
            modelRoot,
            "Qwen4-35B-A3B-abliterated-Strata",
            "Qwen4-35B-A3B-Compact-abliterated.strata");
        var benchmarkStrataUltra = Path.Combine(
            modelRoot,
            "strata-engine",
            "Qwen4-35B-A3B-Ultra.strata");

        var llamaReference = new LoadModelRequest(
            referenceLlama,
            "Vulkan",
            -1,
            32768,
            new Dictionary<string, float>(),
            null,
            Devices: []);
        var qwen4Advanced = new LlamaAdvancedSettings(
            BatchSize: 4096,
            UBatchSize: 4096,
            UseMemorymap: true,
            FlashAttention: null,
            NoKqvOffload: false,
            OpOffload: true,
            LoadMtp: true,
            TypeK: "F16",
            TypeV: "F16",
            TensorBufferOverrides:
            [
                new(@"blk\.[0-9]+\.ple_.*", "CPU")
            ]);
        var llamaBenchmarkVulkan = llamaReference with
        {
            ModelPath = benchmarkQwen4Gguf,
            ContextSize = 131072,
            VulkanDeviceWeights = new Dictionary<string, float>
            {
                ["Vulkan1"] = 1f
            },
            AdvancedSettings = qwen4Advanced,
            Devices = ["Vulkan1"]
        };
        var llamaBenchmarkSycl = llamaBenchmarkVulkan with
        {
            Backend = "SYCL",
            VulkanDeviceWeights = new Dictionary<string, float>(),
            Devices = ["SYCL0"]
        };
        var llamaBenchmarkCuda = llamaBenchmarkVulkan with
        {
            Backend = "CUDA",
            GpuLayerCount = 0,
            VulkanDeviceWeights = new Dictionary<string, float>(),
            Devices = ["CUDA0"]
        };
        var llamaReferenceSycl = llamaReference with
        {
            Backend = "SYCL",
            Devices = ["SYCL0"]
        };
        var llamaReferenceCuda = llamaReference with
        {
            Backend = "CUDA",
            Devices = ["CUDA0"]
        };
        var avatarLlamaCuda = llamaReferenceCuda with
        {
            ModelPath = referenceLlamaCuda,
            GpuLayerCount = -1,
            ContextSize = 8192,
            Devices = ["CUDA0"],
            AdvancedSettings = new LlamaAdvancedSettings(
                BatchSize: 2048,
                UBatchSize: 1024,
                UseMemorymap: true,
                FlashAttention: true,
                NoKqvOffload: false,
                OpOffload: true,
                TypeK: "Q4_0",
                TypeV: "Q4_0")
        };
        var openVinoReference = new OpenVinoLoadRequest(
            referenceOpenVino,
            "GPU",
            MaxNewTokens: 128,
            Temperature: 0.7f,
            TopP: 0.9f,
            DoSample: true,
            TopK: 50,
            RepetitionPenalty: 1.2f,
            Devices: new Dictionary<string, OpenVinoDeviceSetting>
            {
                ["GPU"] = new(true, 1f)
            });
        var vllmReferenceCuda = new VllmLoadRequest(
            referenceVllm,
            ConfigurationBackend.Vllm,
            GpuMemoryUtilization: 90,
            MaxModelLength: 8192,
            TensorParallelSize: 1,
            TrustRemoteCode: true,
            EnforceEager: true,
            Device: "cuda:0",
            Devices: ["cuda:0"],
            DType: "float16",
            KvCacheDType: "fp8",
            MaxNumSeqs: 1,
            MaxNumBatchedTokens: 8192,
            ToolCallParser: "hermes");
        var vllmBenchmarkCuda = new VllmLoadRequest(
            benchmarkVllm,
            ConfigurationBackend.Vllm,
            GpuMemoryUtilization: 88,
            MaxModelLength: 131072,
            TensorParallelSize: 1,
            TrustRemoteCode: true,
            EnforceEager: true,
            Device: "cuda:0",
            Devices: ["cuda:0"],
            DType: "float16",
            KvCacheDType: "fp8",
            EnablePrefixCaching: true,
            MaxNumSeqs: 1,
            MaxNumBatchedTokens: 8192,
            ToolCallParser: "hermes");
        var strataReference = new StrataLoadRequest(
            referenceStrata,
            Backend: "intel",
            DataDir: "/mnt/synology-backup/models/Strata-data",
            ContextSize: 262144,
            Model: "Balanced-v3",
            Drafting: "auto",
            Vision: "on");
        var strataBenchmark = strataReference with
        {
            ModelPath = benchmarkStrata,
            DataDir = benchmarkStrataData,
            Backend = "nvidia",
            Model = "IQ3_XXS",
            ContextSize = 131072,
            Drafting = "mtp",
            Vision = "off",
            Tune = "quick",
            SetValues = ["spec=4", "prefill=4096", "suffix-draft=0"]
        };
        var strataBenchmarkIntel = strataBenchmark with
        {
            ModelPath = benchmarkStrataUltra,
            Backend = "intel",
            DataDir = benchmarkStrataData,
            Drafting = "mtp",
            Vision = "off",
            Tune = "quick",
            SetValues = ["spec=4", "prefill=4096", "suffix-draft=0"]
        };
        var strataBenchmarkNvidia = strataBenchmarkIntel with
        {
            ModelPath = benchmarkStrataCompact,
            Preset = "esi-qwen4-nvidia",
            Backend = "nvidia",
            DataDir = benchmarkStrataData,
            Tune = "skip",
            TuneAllowSmall = false,
            SetValues = []
        };
        var iAisBenchmark = new IaisLoadRequest(
            benchmarkIais,
            ConfigurationBackend.Iais,
            MaxModelLength: 131072,
            ParallelRequests: 1,
            SpeculativeDecoding: "dflash",
            DraftModel: Path.Combine(
                modelRoot,
                "urakozz",
                "Qwen4-35B-A3B-DFlash2-W4A16-g64-AutoRound"),
            PrefixSplitLast: true,
            StartupTimeout: TimeSpan.FromMinutes(30));
        var blineBenchmark = new BlineLoadRequest(
            benchmarkBline,
            ConfigurationBackend.Bline,
            MaxModelLength: 131072,
            TensorParallelSize: 1,
            Slots: 4,
            KvCacheType: "int4",
            EnableDflash: true,
            DraftModelPath: benchmarkBlineDflash,
            CopyLookup: false,
            VisionEnabled: false,
            StartupTimeout: TimeSpan.FromMinutes(30));

        return
        [
            new(Guid.Parse("8f969e2c-7b20-467c-bb0e-5679aabc8d12"), "Reference", "Canonical LLama Vulkan reference profile", referenceLlama, ConfigurationBackend.Llama, "llama.vulkan", llamaReference, true),
            new(Guid.Parse("568fdedd-3250-435f-bc1a-7eb3d8f9e04e"), "Reference", "Canonical LLama SYCL reference profile", referenceLlama, ConfigurationBackend.Llama, "llama.sycl", llamaReferenceSycl),
            new(Guid.Parse("6e17d85b-2e91-4074-995f-28acca4a8fb1"), "Reference", "Canonical LLama CUDA12 reference profile", referenceLlama, ConfigurationBackend.Llama, "llama.cuda12", llamaReferenceCuda),
            new(Guid.Parse("c1de9d0e-7c4c-4f36-a1f9-1c4c0d69a8f3"), "Avatar - Nemotron Nano 12B", "Low-latency NVIDIA Nemotron Nano 12B v2 CUDA12 reception profile with 8K context", referenceLlamaCuda, ConfigurationBackend.Llama, "llama.cuda12", avatarLlamaCuda),
            new(Guid.Parse("86062aed-0df9-4eb8-938d-63cf50003636"), "Reference", "Canonical OpenVINO reference profile", referenceOpenVino, ConfigurationBackend.OpenVino, "openvino", openVinoReference),
            new(Guid.Parse("b666178e-4654-4d97-a035-4bcbe14cbd40"), "Benchmark - Qwen4 - LLama Vulkan", "Canonical uncensored Qwen4 Vulkan benchmark profile at 128K context", benchmarkQwen4Gguf, ConfigurationBackend.Llama, "llama.vulkan", llamaBenchmarkVulkan),
            new(Guid.Parse("017c7a03-cf0f-4430-8518-f05691ffd5dc"), "Benchmark - Qwen4 - LLama SYCL", "Canonical uncensored Qwen4 SYCL benchmark profile at 128K context", benchmarkQwen4Gguf, ConfigurationBackend.Llama, "llama.sycl", llamaBenchmarkSycl),
            new(Guid.Parse("b4f35104-1123-472f-b656-a27720e87544"), "Benchmark - Qwen4 - LLama CUDA12", "Canonical uncensored Qwen4 CUDA12 benchmark profile at 128K context", benchmarkQwen4Gguf, ConfigurationBackend.Llama, "llama.cuda12", llamaBenchmarkCuda),
            new(Guid.Parse("61f3a1ac-4a15-4d8a-a5d2-9a4d0ed26d9e"), "Benchmark - Qwen4 - Intel Arc Inference Server", "Qwen4-35B-A3B W4A16 on Arc Pro B70 at 128K context", benchmarkIais, ConfigurationBackend.Iais, "iais", iAisBenchmark),
            new(Guid.Parse("9d3e7aa5-5cb1-45c2-9f1c-2ee7c2b7a910"), "Benchmark - Muse - B-Line", "Muse-Glimmer-1.5-30B B-Line W4-g32 on Arc Pro B70 at 128K context", benchmarkBline, ConfigurationBackend.Bline, "bline", blineBenchmark),
            new(Guid.Parse("0c6ef8e2-6a54-4dd0-83cb-2c47e3b8c1d0"), "Reference", "Canonical Strata Intel reference profile at 256K context", referenceStrata, ConfigurationBackend.Strata, "strata.intel", strataReference),
            new(Guid.Parse("5a1d7f0b-4e82-4a18-a6b5-2f5b7e3c9d11"), "Benchmark - Qwen4 - Strata Intel", "Canonical prepared Qwen4 Strata Intel benchmark profile at 128K context", benchmarkStrata, ConfigurationBackend.Strata, "strata.intel", strataBenchmarkIntel),
            new(Guid.Parse("f8f9c0d8-86b5-4e77-8f08-6d62f6ad7c9b"), "Benchmark - Qwen4 - Strata NVIDIA", "Canonical uncensored Qwen4 Strata NVIDIA benchmark profile at 128K context", referenceStrata, ConfigurationBackend.Strata, "strata.nvidia", strataBenchmarkNvidia)
        ];
    }

    private static string ResolveCompleteQwen4Gguf(string modelRoot)
    {
        var candidates = new[]
        {
            Path.Combine(modelRoot, "uncensored", "Qwen4-35B-A3B-Uncensored-AD-IQ2_XXS", "Qwen4-35B-A3B-Uncensored-AD-IQ2_XXS-00001-of-00002.gguf"),
            "/mnt/synology-backup/models/uncensored/Qwen4-35B-A3B-Uncensored-AD-IQ2_XXS/Qwen4-35B-A3B-Uncensored-AD-IQ2_XXS-00001-of-00002.gguf",
            Path.Combine(modelRoot, "UD-IQ4_XS", "Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf"),
            "/mnt/synology-backup/models/UD-IQ4_XS/Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf",
            "/home/llm/models/UD-IQ4_XS/Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf",
            Path.Combine(modelRoot, "development", "Qwen4-35B-A3B-abliterated-UD-IQ4_XS", "UD-IQ4_XS", "Qwen4-35B-A3B-abliterated-UD-IQ4_XS-00001-of-00002.gguf")
        };
        foreach (var candidate in candidates)
        {
            var secondShard = Regex.Replace(
                candidate,
                @"00001-of-(\d{5})\.gguf$",
                "00002-of-$1.gguf",
                RegexOptions.IgnoreCase);
            if (File.Exists(candidate) && File.Exists(secondShard) &&
                new FileInfo(candidate).Length > 10_000_000_000 &&
                new FileInfo(secondShard).Length > 10_000_000_000)
                return candidate;
        }

        return candidates[0];
    }

    private static string ResolveReferenceLlamaCuda(string modelRoot)
    {
        var candidates = new[]
        {
            Path.Combine(
                modelRoot,
                "reference",
                "llama",
                "nvidia_NVIDIA-Nemotron-Nano-12B-v2-Q4_K_M.gguf"),
            "/mnt/synology-backup/models/reference/llama/nvidia_NVIDIA-Nemotron-Nano-12B-v2-Q4_K_M.gguf",
            "/home/llm/models/reference/llama/nvidia_NVIDIA-Nemotron-Nano-12B-v2-Q4_K_M.gguf"
        };

        return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
    }

    private sealed record ModelConfigurationSeed(
        Guid Id,
        string Name,
        string Description,
        string ModelPath,
        ConfigurationBackend Backend,
        string BackendVariantId,
        object Payload,
        bool IsDefault = false);
}
