# vLLM Docker runtime

The vLLM CUDA and Intel XPU variants run the official OpenAI-compatible server
images. Studio owns only the container lifecycle and engine arguments; it does
not create a host Python environment or start a local gRPC bridge.

| Variant | Pinned image | Device configuration |
| --- | --- | --- |
| `vllm.cuda12` | `vllm/vllm-openai:v0.28.0` | NVIDIA Container Toolkit, selected CUDA devices, host IPC |
| `vllm.xpu` | `vllm/vllm-openai-xpu:v0.28.0` | `/dev/dri`, `/dev/dri/by-path`, privileged access, host IPC |

Both images serve the OpenAI-compatible API on container port `8000`. Studio
binds a dynamically allocated host port to loopback, waits for `/v1/models`,
and sends normalized chat requests to `/v1/chat/completions` using the shared
SSE client. Unloading or stopping a model stops and removes its container.

For local model paths, Studio mounts the model read-only at `/models`. Hugging
Face model IDs use a persistent cache directory under the user's local
application data; set `CacheDirectory` in the vLLM profile to select another
host directory. Model length, tensor parallelism, memory utilization,
quantization, dtype, KV cache dtype, speculative configuration, prefix caching,
tool-call parser and selected accelerator routes are forwarded as vLLM server
arguments or container environment values.

XPU profiles may pass the typed Level Zero, allocator, CCL and worker settings
through the container environment. The former host-side Python bridge and its
BF16 MTP source patch are not part of the runtime. The stock XPU image rejects
profiles that still request that unsupported patch so the option cannot appear
to work without affecting the engine.

Tests use a fake Docker host and an in-memory OpenAI-compatible HTTP server.
They verify generated container requests, readiness, streamed responses,
failure handling and stop cleanup without pulling multi-gigabyte images or
downloading model weights. A live model run additionally requires Docker and
the matching host GPU drivers.