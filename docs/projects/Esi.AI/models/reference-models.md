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

## Selected uncensored 128k candidates

For the RTX 4070 / Intel Arc Matrix, use these hardware-matched candidates:

| Route | Candidate | Size / format | Selection |
| --- | --- | ---: | --- |
| LLama Vulkan/SYCL/CUDA | [AtomicChat/Qwen4-35B-A3B-Uncensored-GGUF](https://huggingface.co/AtomicChat/Qwen4-35B-A3B-Uncensored-GGUF), v6 AD-IQ2_XXS split | 23.1 GB GGUF | First uncensored fallback for 12-32 GB graphics cards |
| Strata NVIDIA | [strata-engine/Qwen4-35B-A3B-Strata](https://huggingface.co/strata-engine/Qwen4-35B-A3B-Strata), Compact pack | 11.49 GB `.strata` | NVIDIA 12 GB recommendation |
| Strata Intel | Same Strata repository, Ultra pack | 28.08 GB `.strata` | Intel 32 GB recommendation |
| Strata NVIDIA / Intel | Meta Muse-Glimmer-1.5-30B through Strata `0.2.38` native support | Native Strata model support; live artifact/checksum pending | Benchmark candidate for both host variants |

The GGUF AD-IQ2_XXS pair is not a Strata pack and must not be substituted for
Strata `.strata` files. Strata Compact and Ultra are separate quantized packs;
choose Compact for NVIDIA 12 GB and Ultra for Intel 32 GB.
For Intel source builds, Docker setup, SYCL switches, and Battlemage/Alchemist
constraints, use the
[Strata on Intel Arc maintenance guide](../backends/strata-intel.md).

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

## Qwen4-35B-A3B 128k Docker validation matrix

The Docker main validation uses a Qwen4-35B-A3B candidate and a 131072-token
context setting. The current local candidate paths include:

- NVIDIA LLama GGUF: `/mnt/synology-backup/models/UD-IQ4_XS`
- NVIDIA/vLLM safetensors: `/mnt/synology-backup/models/benchmark/vllm`
- Intel native/XeServe: `/mnt/synology-backup/models/native/Qwen4-35B-A3B-XeBit4.9`
- Strata prepared artifact: `/mnt/synology-backup/models/Qwen4-35B-A3B-abliterated-Strata`
- OpenVINO/other Intel format: verify a matching Qwen4 artifact before claiming
  cross-backend equivalence

These paths are candidate inputs, not a proven cross-format model identity.
Before a matrix result is published, record source repository/revision,
quantization/provenance, tokenizer/template, format conversion, exact 128k
context setting, and runtime-specific MTP/speculative settings. Run load,
`/v1/models`, streaming generation, unload, Docker state/health, watchdog
recovery, and exact-ID cleanup on NVIDIA and Intel.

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

The vLLM variants use the pinned official nightly Docker digests
`vllm/vllm-openai@sha256:d4d8a98813b8d517e2fb826ca58ca73021be93c485b36428db15b956ae691cc3`
and `vllm/vllm-openai-xpu@sha256:57584e03b7cb1933ae821efdf85631ca0a2e59c7847cb90956a018385ae9990a`.
A local model directory is mounted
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

## Recorded Qwen4 128k Docker matrix

On 2026-12-23, the seeders and `/v1/models` were updated to publish
`context_length=131072` for LLama, vLLM, XeServe, and Strata benchmark
profiles.

Real results:

- LLama Vulkan loaded the 56B-parameter IQ4_XS GGUF, reported
  `n_ctx=131072`, passed `/v1/models`, and returned an SSE-compatible chat
  completion.
- LLama CUDA loaded the same GGUF with `n-gpu-layers=0`, reported
  `n_ctx=131072`, passed `/v1/models`, and generated text. A 20-layer GPU
  probe exited with CUDA out of memory.
- LLama SYCL remained in 503 `Loading model` readiness for 180 seconds and
  was cleaned up as a Hung Docker container.
- vLLM CUDA and vLLM XPU exited with the pinned 0.28.0 Transformers stack not
  recognizing `qwen4_moe`.
- XeServe XPU remained running for 120 seconds, reset API connections, and
  was cleaned up as Hung.
- OpenVINO GPU found no supported devices. OpenVINO CPU loaded the Qwen4
  INT4-OV model, reported `max_model_len=1048576`, passed `/v1/models`, and
  generated text.
- Strata NVIDIA prepared the 0.1.83 CUDA engine and exited at engine load with
  code 1 for `--max-context 131072`; its exact container was removed.
- Strata Intel identified the NVIDIA host as incompatible with the SYCL
  engine image and exited with an explicit card/image mismatch.
