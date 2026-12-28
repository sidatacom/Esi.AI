# Backend runtime gallery

The active inference backends share one runtime assembly, `Esi.AI.Backend`.
`Esi.AI.Backend.Abstractions` defines the engine-neutral lifecycle and chat
contracts, `Esi.AI.Models` owns the transport-neutral requests and results, and
`Esi.AI.Core` coordinates runtime selection and model status.

| Backend variant | Container image | API / device access |
| --- | --- | --- |
| `llama.cuda12` | `ghcr.io/ggml-org/llama.cpp:server-cuda` | OpenAI API; NVIDIA Container Toolkit |
| `llama.sycl` | `ghcr.io/ggml-org/llama.cpp:server-intel` | OpenAI API; host `/dev/dri` |
| `llama.vulkan` | `ghcr.io/ggml-org/llama.cpp:server-vulkan` | OpenAI API; host Vulkan devices |
| `openvino` | `openvino/model_server:latest-gpu` | OpenVINO GenAI `text_generation`; GPU/NPU device mounts |
| `vllm.cuda12` | `vllm/vllm-openai@sha256:d4d8a98813b8d517e2fb826ca58ca73021be93c485b36428db15b956ae691cc3` | Official Qwen4-capable nightly OpenAI server; NVIDIA Container Toolkit |
| `strata.intel` | `ghcr.io/niko1221/strata:0.2.38-sycl` or `:0.2.38-cuda12` | Upstream Strata OpenAI server; Intel SYCL or NVIDIA CUDA |
| `iais` | `urakozz/intel-arc-inference-server@sha256:0ec702f201972e9b630fcb26604c4fabc63cfefb21174b4325e72a66e088c1c3` | Intel Arc B70/B65/B60 OpenAI/Messages server |
| `bline` | `ghcr.io/nxtlvlyt/b-line:v1.5.1` | Intel Arc B70/B65/B60 C++20/SYCL/XMX OpenAI server |

Studio binds container APIs to loopback, waits for `/v1/models`, forwards chat
requests through the shared SSE client, and stops/removes each container on
unload. Local model directories are mounted read-only where supported; writable
model and engine caches are mounted to persistent host directories.

Docker must be installed and its daemon available. Accelerator containers also
require the corresponding host driver/runtime and device passthrough. Model
weights are not included in the container images. vLLM may download a
Hugging Face model into its persistent cache; Strata Intel/SYCL models require
their prepared model files and pack.

The [Strata on Intel Arc maintenance guide](strata-intel.md) describes the
SYCL build, Battlemage and Alchemist configurations, memory/streaming rules,
engine switches, and validation matrix. The upstream
[INTEL.md](https://github.com/Niko1221/Strata/blob/main/docs/INTEL.md) remains
the detailed upstream source.

Backend maintenance is grouped by engine: `backend-strata`,
`backend-llama`, `backend-vllm`, `backend-openvino`, `backend-iais`, and
`backend-bline`. These skills route runtime changes to the matching
implementation, configuration, and test scope.
IAIS-specific hardware, launch, and API notes are in
[Intel Arc Inference Server](iais.md).

The current tests use a fake Docker host and an in-memory OpenAI-compatible API
to verify launch configuration, readiness, streamed generation, authentication
where required, failure cleanup, and container stop behavior. They do not pull
engine images or download model weights. A live inference check requires the
matching Docker image, host driver, model artifact, and accelerator.

## Docker watchdog and validation

All Docker variants share the same `DockerContainerHost` and
`DockerOpenAiBackendRuntime` protection. Studio validates Docker state, Docker
health, Docker resource statistics, host memory/load pressure, `/v1/models`
readiness, and active SSE progress. A running but unresponsive, zombie, hung,
dead, exited, OOM-killed, paused, restarting, or host-constrained container is
reported explicitly and cleaned up by exact container ID.

The Docker load and generation paths route watchdog failures to the central
`InferenceFailureCoordinator`. It unloads all model runtimes once and requests
host shutdown once. Cleanup never enumerates foreign containers for removal.

The required real validation matrix uses a comparable Qwen4-35B-A3B artifact
where a 128k context is supported: NVIDIA CUDA for LLama and vLLM, Intel
SYCL/XPU for LLama/vLLM and XeServe-XPU, OpenVINO on the available Intel
target, and Strata Intel/NVIDIA according to its prepared model profile.

## Recorded 128k Docker evidence

The real probe matrix on 2026-12-23 recorded:

| Backend | Qwen4 128k result |
| --- | --- |
| LLama Vulkan | Pass: `/v1/models` and chat completion, `n_ctx=131072` |
| LLama CUDA 12 | Pass in CPU-offload probe with `n-gpu-layers=0`; `/v1/models` and chat completion succeeded with `n_ctx=131072`; GPU 20-layer probe failed with CUDA out of memory |
| LLama SYCL | Hung readiness: remained running and returned 503 `Loading model` for 180 seconds, then exact-ID cleanup |
| vLLM CUDA 12 | Blocked before load: pinned vLLM 0.28.0 Transformers stack does not recognize `qwen4_moe`; container exited and was removed |
| Intel Arc Inference Server | Passed on one Arc Pro B70 with W4A16 Qwen4 and DFlash 2; 47.84 prompt tok/s, 68.05 decode tok/s, 131072 context |
| Strata NVIDIA | Engine prepared, then failed to load with engine exit code 1 at `--max-context 131072`; exact-ID cleanup |
| Strata Intel | Blocked: Intel SYCL image detected an NVIDIA host and exited with a card/image mismatch |

These results do not prove that every backend variant has equal quality or
speed. They prove readiness, failure isolation, exact-ID cleanup, and where
each runtime currently stops for the checked Qwen4 128k artifact.

SGLang has no active runtime registration in Studio and remains deferred. It is
not part of the current packaged backend gallery.
