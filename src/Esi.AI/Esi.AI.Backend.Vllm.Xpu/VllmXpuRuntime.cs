using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;

namespace Esi.AI.Backend.Vllm.Xpu;

/// <summary>Runs vLLM Intel XPU through the official OpenAI-compatible Docker image.</summary>
public sealed class VllmXpuRuntime(
    IDockerContainerHost? containerHost = null,
    HttpClient? httpClient = null)
    : VllmDockerBackendRuntime(
        new BackendVariantDescriptor(
            "vllm.xpu",
            Esi.AI.Models.ConfigurationBackend.Vllm,
            "vLLM Intel XPU",
            "vLLM Intel XPU container",
            "XPU"),
        "vllm/vllm-openai-xpu:v0.28.0",
        usesXpu: true,
        containerHost: containerHost,
        httpClient: httpClient);
