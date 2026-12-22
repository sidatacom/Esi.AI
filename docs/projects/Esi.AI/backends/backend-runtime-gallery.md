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
| `vllm.cuda12` | `vllm/vllm-openai:v0.28.0` | Official vLLM OpenAI server; NVIDIA Container Toolkit |
| `vllm.xpu` | `vllm/vllm-openai-xpu:v0.28.0` | Official vLLM OpenAI server; host `/dev/dri` |
| `strata.intel` | `ghcr.io/niko1221/strata:0.2.24-sycl` or `:0.2.24-cuda12` | Upstream Strata OpenAI server; Intel SYCL or NVIDIA CUDA |

Studio binds container APIs to loopback, waits for `/v1/models`, forwards chat
requests through the shared SSE client, and stops/removes each container on
unload. Local model directories are mounted read-only where supported; writable
model and engine caches are mounted to persistent host directories.

Docker must be installed and its daemon available. Accelerator containers also
require the corresponding host driver/runtime and device passthrough. Model
weights are not included in the container images. vLLM may download a
Hugging Face model into its persistent cache; Strata Intel/SYCL models require
their prepared model files and pack.

The current tests use a fake Docker host and an in-memory OpenAI-compatible API
to verify launch configuration, readiness, streamed generation, authentication
where required, failure cleanup, and container stop behavior. They do not pull
engine images or download model weights. A live inference check requires the
matching Docker image, host driver, model artifact, and accelerator.

SGLang has no active runtime registration in Studio and remains deferred. It is
not part of the current packaged backend gallery.
