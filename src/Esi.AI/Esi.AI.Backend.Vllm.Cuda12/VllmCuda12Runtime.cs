using Esi.AI.Backend;
using Esi.AI.Backend.Abstractions;

namespace Esi.AI.Backend.Vllm.Cuda12;

/// <summary>Runs vLLM CUDA 12 through the official OpenAI-compatible Docker image.</summary>
public sealed class VllmCuda12Runtime(
    IDockerContainerHost? containerHost = null,
    HttpClient? httpClient = null)
    : VllmDockerBackendRuntime(
        new BackendVariantDescriptor(
            "vllm.cuda12",
            Esi.AI.Models.ConfigurationBackend.Vllm,
            "vLLM CUDA 12",
            "vLLM CUDA 12 container",
            "CUDA12"),
        "vllm/vllm-openai:v0.28.0",
        usesXpu: false,
        containerHost: containerHost,
        httpClient: httpClient);
