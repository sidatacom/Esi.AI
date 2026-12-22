# Backend reference models

These models are intentionally small enough for smoke and integration tests. The model files are not committed to the repository.

## Active browser-test reference family

The active browser smoke-test plan uses the lightweight Qwen2.5 Instruct family. A single physical file may not serve every runtime: LLama uses GGUF, OpenVINO uses OpenVINO IR, and vLLM uses Transformers/Safetensors. Every artifact must derive from the same source checkpoint, model variant, and exact revision, and use the same quantization method with the same material parameters. Backend-specific format conversion is allowed only when its provenance demonstrates that these invariants are preserved.

### Artifact provenance and quantization

For each backend artifact, record the source checkpoint/repository, model variant, exact revision, quantization method and material parameters, format, and SHA-256 for each file. For converted artifacts, also record the conversion tool and version, exact options, and evidence that the conversion preserved the source model identity and quantization. If conversion requantizes the weights, it qualifies only when the same quantization procedure and material parameters are demonstrated. Equal bit width alone (such as INT4) is insufficient. For directory artifacts, record a hash per file or a manifest of relative paths and file hashes.

The current GGUF, OpenVINO IR, and Transformers/Safetensors entries below are candidates only; their published names do not establish a common checkpoint revision or equivalent quantization. Do not report them as one verified reference set until the required provenance is pinned.

| Backend variant | Required format | Test setting |
| --- | --- | --- |
| LLama Vulkan, CUDA 12, SYCL 16 | Qwen2.5 Instruct GGUF | `ESI_LLAMA_MODEL_PATH` |
| OpenVINO configured device | Qwen2.5 Instruct OpenVINO IR | `ESI_OPENVINO_MODEL_PATH` |
| vLLM NVIDIA / CUDA, Intel / XPU | Qwen2.5 Instruct Transformers/Safetensors | `ESI_VLLM_REFERENCE_MODEL` |

The existing backend-specific entries below are legacy/native reference-test defaults. They must not be reported as the common browser-test reference family until the Qwen2.5 artifacts above are available and pinned. SGLang and dotLLM remain deferred in the browser plan.

| Backend | Reference model | Format | Test setting |
| --- | --- | --- | --- |
| LLama | [SmolLM2-135M-Instruct-GGUF](https://huggingface.co/bartowski/SmolLM2-135M-Instruct-GGUF), `SmolLM2-135M-Instruct-Q4_K_M.gguf` | GGUF | `ESI_LLAMA_MODEL_PATH` |
| OpenVINO | [OpenVINO/Qwen2.5-1.5B-Instruct-int4-ov](https://huggingface.co/OpenVINO/Qwen2.5-1.5B-Instruct-int4-ov) | OpenVINO IR directory | `ESI_OPENVINO_MODEL_PATH` |
| vLLM | [Qwen/Qwen2.5-0.5B-Instruct](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct) | Transformers / Safetensors | `ESI_VLLM_REFERENCE_MODEL` |
| SGLang | [Qwen/Qwen2.5-0.5B-Instruct](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct) | Transformers / Safetensors | `ESI_SGLANG_REFERENCE_MODEL` |
| dotLLM | [SmolLM2-135M-Instruct-GGUF](https://huggingface.co/bartowski/SmolLM2-135M-Instruct-GGUF), `SmolLM2-135M-Instruct-Q4_K_M.gguf` | GGUF | `ESI_DOTLLM_MODEL_PATH` |

## Model files and container caches

```bash
mkdir -p "$HOME/.cache/esi-ai/reference-models"

huggingface-cli download bartowski/SmolLM2-135M-Instruct-GGUF \
  --include 'SmolLM2-135M-Instruct-Q4_K_M.gguf' \
  --local-dir "$HOME/.cache/esi-ai/reference-models/smollm2"

huggingface-cli download OpenVINO/Qwen2.5-1.5B-Instruct-int4-ov \
  --local-dir "$HOME/.cache/esi-ai/reference-models/qwen2.5-openvino"
```

The vLLM variants use the pinned official Docker images `vllm/vllm-openai:v0.28.0`
and `vllm/vllm-openai-xpu:v0.28.0`. A local model directory is mounted
read-only into the container. A Hugging Face model ID is downloaded by vLLM
into its persistent container cache, which Studio mounts from the host.

## Container reference tests

The real-model WebAPI and browser smoke test is opt-in. Start Studio through the
repository's supported debug workflow, make sure Docker and the selected host
accelerator are ready, then run:

```bash
ESI_BACKEND_CHAT_E2E=1 \
ESI_VLLM_REFERENCE_MODEL="Qwen/Qwen2.5-0.5B-Instruct" \
dotnet test tests/Esi.AI.Backend.E2E.Tests/Esi.AI.Backend.E2E.Tests.csproj \
  --filter 'TestCategory=EndToEnd'
```

Set `ESI_STUDIO_BASE_URL` when Studio is not listening at its default loopback
address. LLama and OpenVINO require their local artifacts; vLLM accepts a local
model path or downloads a Hugging Face model into its persistent host cache.
The normal unit tests use fake Docker and HTTP services and do not pull images
or weights. SGLang and dotLLM remain deferred.
