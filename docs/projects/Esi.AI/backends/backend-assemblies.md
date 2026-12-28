# Backend assembly architecture

Esi.AI uses one central inference runtime assembly, `Esi.AI.Backend`. It
contains the backend modules and Docker/OpenAI adapters for llama.cpp,
OpenVINO GenAI, vLLM CUDA/XPU, and Strata. The engine implementations and
weights are supplied by their upstream container images; Esi.AI does not load
LLamaSharp or OpenVINO C# native runtimes in-process.

```text
Esi.AI.Studio
  -> Esi.AI.Core (runtime selection, lifecycle, status)
  -> Esi.AI.Backend.Abstractions
  -> Esi.AI.Backend (registered backend modules)
      -> DockerContainerHost
      -> DockerOpenAiBackendRuntime
      -> engine-specific image and launch parameters

Esi.AI.Backend
  -> Esi.AI.Backend.Abstractions
  -> Esi.AI.Models
```

`IBackendRuntime` is the shared boundary for load, unload, status, image
capability, and normalized chat generation. `DockerOpenAiBackendRuntime`
owns container lifecycle and OpenAI-compatible readiness and SSE requests.
Each engine module supplies only the image, model mounts, device access,
environment, and engine arguments.

## Shared Docker watchdog

`DockerContainerHost` owns Docker CLI identity and container cleanup:

- exact container ID inspection through `docker inspect`;
- Docker health and state for running, exited, dead, zombie, paused,
  restarting, OOM-killed, removal, and error states;
- Docker `stats --no-stream` for CPU, memory, and PID pressure;
- host load and `/proc/meminfo` pressure checks;
- bounded Docker CLI commands;
- exact-ID stop and force-remove for the affected Esi.AI container only.

`DockerOpenAiBackendRuntime` owns the shared protection for every Docker
backend:

- container and health verification before startup, during generation, and
  after generation;
- bounded `/v1/models` readiness requests;
- consecutive readiness-failure tolerance;
- active SSE-generation inactivity monitoring;
- container cleanup and state reset after Docker/API/generation failure;
- explicit `DockerContainerWatchdogException` instead of silent fallback.

Docker watch failures reach the existing central inference fatal path. The
fatal coordinator unloads every model runtime, publishes unloaded state, and
requests Studio host shutdown once. It must not be invoked repeatedly for the
same failure.

## Packaged variants

| Backend family | Variants |
| --- | --- |
| LLama | `llama.cuda12`, `llama.sycl`, `llama.vulkan` |
| OpenVINO GenAI | `openvino` |
| vLLM | `vllm.cuda12` |
| Strata | `strata.intel` (selects Intel SYCL or NVIDIA CUDA from its profile) |
| Intel Arc Inference Server | `iais` |
| B-Line | `bline` |

Studio registers these modules through `AddEsiAiBackendModules`. Persisted
profiles retain their `BackendVariantId`; `ModelRuntime` resolves lifecycle
and generation operations by that stable identifier. SignalR chat and the
OpenAI-compatible WebAPI converge on `IBackendRuntime.GenerateAsync`.

SGLang, dotLLM, and EsiLLM do not have active runtime modules. Legacy enum
values are retained only to read old persisted data; they are not registered
or offered as current inference backends.

## Validation boundary

Unit and integration tests use a fake `IDockerContainerHost` and a fake
OpenAI-compatible HTTP endpoint. This verifies parameter mapping, loopback
binding, authentication, readiness, streamed responses, and cleanup without
pulling multi-gigabyte images or model weights. A live inference run still
requires the matching Docker image, model artifact, host driver, and accelerator.

Live backend validation and benchmark selection follow the
[backend model policy](../models/reference-models.md). Every active backend
first receives the same small reference checkpoint in its required physical
format. The subsequent backend benchmark uses one pinned Qwen4 base family
with comparable artifacts. Only after the quality/speed winner is established
is an uncensored model selected for that winning backend.
