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
        var referenceOpenVino = Path.Combine(modelRoot, "reference", "openvino");
        var referenceVllm = Path.Combine(modelRoot, "reference", "vllm");
        var benchmarkQwen4Gguf = ResolveCompleteQwen4Gguf(modelRoot);
        var benchmarkOpenVino = Path.Combine(
            modelRoot,
            "benchmark",
            "Qwen4-35B-A3B-int4-ov");
        var benchmarkVllm = Path.Combine(modelRoot, "benchmark", "Qwen4-35B-A3B-int4-AutoRound");
        var benchmarkXeServe = Path.Combine(modelRoot, "native", "Qwen4-35B-A3B-XeBit4.9");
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
        var xpuSettings = new VllmXpuRuntimeSettings();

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
            ContextSize = 32768,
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
            GpuLayerCount = 20,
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
        var openVinoBenchmark = openVinoReference with
        {
            ModelPath = benchmarkOpenVino,
            Temperature = 0f,
            TopP = 1f,
            DoSample = false,
            TopK = 1,
            RepetitionPenalty = 1f
        };
        var vllmReferenceXpu = new VllmLoadRequest(
            referenceVllm,
            ConfigurationBackend.Vllm,
            GpuMemoryUtilization: 90,
            MaxModelLength: 32768,
            TensorParallelSize: 1,
            TrustRemoteCode: true,
            EnforceEager: false,
            Device: "xpu:0",
            Devices: ["xpu:0"],
            DType: "float16",
            KvCacheDType: "fp8",
            EnableXpuGraph: true,
            MaxNumSeqs: 1,
            MaxNumBatchedTokens: 8192,
            ToolCallParser: "hermes",
            XpuRuntimeSettings: xpuSettings);
        var vllmReferenceCuda = vllmReferenceXpu with
        {
            Device = "cuda:0",
            Devices = ["cuda:0"],
            EnforceEager = true,
            MaxModelLength = 8192,
            MaxNumBatchedTokens = 8192,
            XpuRuntimeSettings = null
        };
        var vllmBenchmarkXpu = vllmReferenceXpu with
        {
            ModelPath = benchmarkVllm,
            GpuMemoryUtilization = 88,
            MaxModelLength = 32768,
            EnforceEager = false,
            Quantization = "",
            SpeculativeConfigJson = "",
            EnablePrefixCaching = true,
            EnableXpuGraph = true,
            EnableBf16MtpDraft = false,
            SafetensorsLoadStrategy = "lazy",
            LanguageModelOnly = true,
            EnableChunkedPrefill = true,
            CompilationConfigJson = "{\"cudagraph_mode\":\"NONE\"}"
        };
        var vllmBenchmarkCuda = vllmBenchmarkXpu with
        {
            Device = "cuda:0",
            Devices = ["cuda:0"],
            EnforceEager = true,
            SpeculativeConfigJson = "",
            EnableXpuGraph = false,
            EnableBf16MtpDraft = false,
            XpuRuntimeSettings = null,
            SafetensorsLoadStrategy = "",
            LanguageModelOnly = false,
            EnableChunkedPrefill = true,
            CompilationConfigJson = ""
        };
        var xeServeBenchmarkXpu = vllmBenchmarkXpu with
        {
            ModelPath = benchmarkXeServe,
            Device = "xpu:0",
            Devices = ["xpu:0"],
            GpuMemoryUtilization = 90,
            MaxModelLength = 32768,
            EnforceEager = true,
            SafetensorsLoadStrategy = "",
            LanguageModelOnly = false,
            EnableChunkedPrefill = true,
            SupportsImageInput = false,
            CompilationConfigJson = ""
        };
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
            Drafting = "mtp",
            Vision = "off",
            Tune = "quick",
            SetValues = ["spec=4", "prefill=4096", "suffix-draft=0"]
        };
        var strataBenchmarkIntel = strataBenchmark with
        {
            Backend = "intel",
            DataDir = benchmarkStrataData,
            Drafting = "mtp",
            Vision = "off",
            Tune = "quick",
            SetValues = ["spec=4", "prefill=4096", "suffix-draft=0"]
        };
        var strataBenchmarkNvidia = strataBenchmarkIntel with
        {
            ModelPath = referenceStrata,
            Preset = "esi-qwen4-nvidia",
            Backend = "nvidia",
            DataDir = benchmarkStrataData,
            Tune = "skip",
            TuneAllowSmall = false,
            SetValues = []
        };

        return
        [
            new(Guid.Parse("8f969e2c-7b20-467c-bb0e-5679aabc8d12"), "Reference", "Canonical LLama Vulkan reference profile", referenceLlama, ConfigurationBackend.Llama, "llama.vulkan", llamaReference, true),
            new(Guid.Parse("568fdedd-3250-435f-bc1a-7eb3d8f9e04e"), "Reference", "Canonical LLama SYCL reference profile", referenceLlama, ConfigurationBackend.Llama, "llama.sycl", llamaReferenceSycl),
            new(Guid.Parse("6e17d85b-2e91-4074-995f-28acca4a8fb1"), "Reference", "Canonical LLama CUDA12 reference profile", referenceLlama, ConfigurationBackend.Llama, "llama.cuda12", llamaReferenceCuda),
            new(Guid.Parse("86062aed-0df9-4eb8-938d-63cf50003636"), "Reference", "Canonical OpenVINO reference profile", referenceOpenVino, ConfigurationBackend.OpenVino, "openvino", openVinoReference),
            new(Guid.Parse("d6f3ec55-35b2-4913-b8b8-9262516786ce"), "Reference", "Canonical vLLM XPU reference profile", referenceVllm, ConfigurationBackend.Vllm, "vllm.xpu", vllmReferenceXpu),
            new(Guid.Parse("9be22f17-0b45-4769-9f5f-22b3d0134716"), "Reference", "Canonical vLLM CUDA12 reference profile", referenceVllm, ConfigurationBackend.Vllm, "vllm.cuda12", vllmReferenceCuda),
            new(Guid.Parse("b666178e-4654-4d97-a035-4bcbe14cbd40"), "Benchmark - Qwen4 - LLama Vulkan", "Canonical uncensored Qwen4 Vulkan benchmark profile", benchmarkQwen4Gguf, ConfigurationBackend.Llama, "llama.vulkan", llamaBenchmarkVulkan),
            new(Guid.Parse("017c7a03-cf0f-4430-8518-f05691ffd5dc"), "Benchmark - Qwen4 - LLama SYCL", "Canonical uncensored Qwen4 SYCL benchmark profile", benchmarkQwen4Gguf, ConfigurationBackend.Llama, "llama.sycl", llamaBenchmarkSycl),
            new(Guid.Parse("b4f35104-1123-472f-b656-a27720e87544"), "Benchmark - Qwen4 - LLama CUDA12", "Canonical uncensored Qwen4 CUDA12 benchmark profile", benchmarkQwen4Gguf, ConfigurationBackend.Llama, "llama.cuda12", llamaBenchmarkCuda),
            new(Guid.Parse("0ed09ad3-1030-46d1-bdbe-5e72924d2f41"), "Benchmark - Qwen4 - OpenVINO", "Canonical Qwen4-35B-A3B INT4 OpenVINO benchmark profile", benchmarkOpenVino, ConfigurationBackend.OpenVino, "openvino", openVinoBenchmark),
            new(Guid.Parse("cea2f591-8134-4f95-8777-97f8a5c02ee2"), "Benchmark - Qwen4 - vLLM XPU", "Canonical Qwen4-35B-A3B INT4 AutoRound vLLM XPU benchmark profile; requires an Intel XPU image with qwen4_moe support", benchmarkVllm, ConfigurationBackend.Vllm, "vllm.xpu", vllmBenchmarkXpu),
            new(Guid.Parse("22848e29-e47a-43dc-a99b-7f29001b6371"), "Benchmark - Qwen4 - vLLM CUDA12", "Canonical Qwen4-35B-A3B INT4 AutoRound vLLM CUDA12 benchmark profile", benchmarkVllm, ConfigurationBackend.Vllm, "vllm.cuda12", vllmBenchmarkCuda),
            new(Guid.Parse("7a1b8c20-6e4d-4f20-ae61-0d2c8f7b6a11"), "Benchmark - Qwen4 - XeServe XPU", "Native XeBit4.9 Qwen4-35B-A3B Docker profile for Intel Arc Xe2", benchmarkXeServe, ConfigurationBackend.Vllm, "vllm.xpu", xeServeBenchmarkXpu),
            new(Guid.Parse("0c6ef8e2-6a54-4dd0-83cb-2c47e3b8c1d0"), "Reference", "Canonical Strata Intel reference profile at 256K context", referenceStrata, ConfigurationBackend.Strata, "strata.intel", strataReference),
            new(Guid.Parse("5a1d7f0b-4e82-4a18-a6b5-2f5b7e3c9d11"), "Benchmark - Qwen4 - Strata Intel", "Canonical prepared Qwen4 Strata Intel benchmark profile", benchmarkStrata, ConfigurationBackend.Strata, "strata.intel", strataBenchmarkIntel),
            new(Guid.Parse("f8f9c0d8-86b5-4e77-8f08-6d62f6ad7c9b"), "Benchmark - Qwen4 - Strata NVIDIA", "Canonical uncensored Qwen4 Strata NVIDIA benchmark profile at 256K context", referenceStrata, ConfigurationBackend.Strata, "strata.intel", strataBenchmarkNvidia)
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
            var secondShard = Regex.Replace(
                candidate,
                @"00001-of-(\d{5})\.gguf$",
                "00002-of-$1.gguf",
                RegexOptions.IgnoreCase);
            if (File.Exists(candidate) && File.Exists(secondShard) &&
                new FileInfo(candidate).Length > 0 &&
                new FileInfo(secondShard).Length > 0)
                return candidate;
        }

        return candidates[0];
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
