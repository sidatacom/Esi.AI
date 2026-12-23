# Backend model policy

Studio uses three distinct model tiers. They must not be confused:

1. **Reference**: one small, lightweight checkpoint for smoke, integration, and
   regression tests on every active backend.
2. **Benchmark**: one Qwen4 base family with comparable quality across all
   backends, used to measure prefill, decode speed, memory use, and answer
   quality.
3. **Uncensored production candidate**: selected only for the backend that wins
   the benchmark by the required combination of answer quality and speed.

The model files are not committed to the repository.

## Tier 1: shared reference model

The reference checkpoint must be small enough for repeatable automated testing,
but large enough to exercise chat, instructions, streaming, context handling,
and tool calls. A preferred range is 0.5B-1.5B parameters. The first candidate
family is Qwen2.5 Instruct; a candidate is not active until it has been loaded
and tested through every active backend.

A single physical file cannot serve every runtime: LLama uses GGUF, OpenVINO
uses OpenVINO IR, vLLM uses Transformers/Safetensors, and Strata requires a
runtime-compatible prepared artifact. The artifacts therefore form one
reference **set**, not one shared file.

Every reference artifact must derive from the same source checkpoint, model
variant, exact revision, tokenizer, and template. Backend-specific conversion is
allowed only when the provenance proves that model identity is preserved.
Quantization must use the same method and material parameters where the format
supports it. Equal bit width alone is insufficient.

The reference model is ready only when all of these pass:

- load, unload, and clean shutdown;
- OpenAI-compatible readiness and `/v1/chat/completions`;
- non-streaming and SSE streaming chat;
- an identical instruction-following smoke prompt;
- a bounded tool-calling smoke test;
- context and token-count checks;
- no manual, backend-specific prompt rewrite.

## Tier 2: shared Qwen4 benchmark model

The benchmark uses one Qwen4 base family, not an arbitrary set of similarly
sized Qwen4-like files. The intended family is Qwen4-35B-A3B. Choose one exact
base checkpoint revision and retain it for the complete comparison. A different
revision or derivative is a new benchmark, not another row in the same result
table.

The current vLLM Qwen4 artifact is the AutoRound INT4 derivative
`Pilcothink/Qwen4-35B-A3B-int4-AutoRound`, sourced from revision `c06f0c1`.
It is a benchmark artifact, not the shared small reference model and not the
uncensored production model. Its required XPU runtime must explicitly support
`qwen4_moe`.

As in the reference tier, each backend may use a different physical format.
The accepted benchmark artifacts must:

- derive from the same Qwen4 checkpoint revision and tokenizer;
- use the same model variant and MoE/expert configuration;
- document the conversion, quantization method, group size, scale format, and
  any speculative/MTP settings;
- use the same benchmark prompt corpus, context length, output token target,
  sampling seed, and warm-up count;
- pass the same quality checks before speed is compared.

For a fair runtime comparison, do not use an uncensored derivative as the base
benchmark unless that exact derivative is available with equivalent artifacts
for every backend. The base benchmark establishes the backend ranking; it must
not select a backend because it happens to have a different model artifact.

Record at least:

- load time and peak host/device memory;
- time to first token;
- prefill and decode throughput;
- total answer latency;
- instruction and correctness scores on the fixed prompt set;
- tool-call success rate;
- image-input result only when all compared variants use the same multimodal
  source model.

## Tier 3: uncensored model for the selected backend

Do not download, convert, or assign an uncensored model to a backend before
the Qwen4 benchmark identifies a winner. The winner is selected by a stated
quality-and-speed rule, not by throughput alone:

1. Reject artifacts that fail the shared quality gate.
2. Reject unstable runs, unacceptable memory pressure, or broken tool calling.
3. Among the remaining backends, compare throughput, time to first token, and
   total latency on the same hardware and benchmark workload.
4. Use the highest combined quality/speed score as the only deployment target
   for the uncensored derivative.

The uncensored candidate must preserve the winning backend's compatible base
architecture and quantization format. It is then validated with the same smoke
suite plus a regression set for the intended deployment. Other backends do not
need a matching uncensored conversion.

## Artifact provenance and quantization

For every artifact, record the tier, source checkpoint/repository, model
variant, exact revision, tokenizer, chat template, format, quantization method
and material parameters, conversion tool/version/options, and SHA-256 for each
file. Converted or requantized artifacts require evidence that the source model
identity and quantization invariants were preserved. For directory artifacts,
record one hash per file or a manifest of relative paths and hashes.

The current GGUF, OpenVINO IR, Transformers/Safetensors, and Strata entries are
candidates only. Published names do not establish a common checkpoint revision
or equivalent quantization. Do not report them as a verified set until the
provenance and per-backend smoke tests are complete.

| Backend variant | Required format | Current selection input |
| --- | --- | --- |
| LLama Vulkan, CUDA 12, SYCL 16 | Qwen2.5 Instruct GGUF | `ESI_LLAMA_MODEL_PATH` |
| OpenVINO configured device | Qwen2.5 Instruct OpenVINO IR | `ESI_OPENVINO_MODEL_PATH` |
| vLLM NVIDIA / CUDA, Intel / XPU | Qwen2.5 Instruct Transformers/Safetensors | `ESI_VLLM_REFERENCE_MODEL` |
| Strata Intel / NVIDIA | Qwen2.5-compatible prepared Strata artifact, subject to upstream model support verification | Strata model/profile path |

The existing backend-specific entries below are legacy smoke-test defaults.
They are not the common reference family until their source revision and
quantization provenance match. SGLang and dotLLM are not active backends and
must not be part of the required matrix.

| Backend | Reference model | Format | Test setting |
| --- | --- | --- | --- |
| LLama | [SmolLM2-135M-Instruct-GGUF](https://huggingface.co/bartowski/SmolLM2-135M-Instruct-GGUF), `SmolLM2-135M-Instruct-Q4_K_M.gguf` | GGUF | `ESI_LLAMA_MODEL_PATH` |
| OpenVINO | [OpenVINO/Qwen2.5-1.5B-Instruct-int4-ov](https://huggingface.co/OpenVINO/Qwen2.5-1.5B-Instruct-int4-ov) | OpenVINO IR directory | `ESI_OPENVINO_MODEL_PATH` |
| vLLM | [Qwen/Qwen2.5-0.5B-Instruct](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct) | Transformers / Safetensors | `ESI_VLLM_REFERENCE_MODEL` |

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
or weights.
