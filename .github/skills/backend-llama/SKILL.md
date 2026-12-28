---
name: backend-llama
description: 'Use when working on Esi.AI llama.cpp backends, GGUF launch configuration, CUDA/SYCL/Vulkan variants, multimodal projects, or llama.cpp container diagnostics.'
---

# Backend llama.cpp

Use this skill for LLama.cpp runtime, GPU routing, GGUF loading, advanced
engine settings, multimodal models, and container diagnostics.

## Source of Truth

- Runtime and modules: `src/Esi.AI/Esi.AI.Backend/LlamaDockerBackendModules.cs`
- Shared Docker runtime: `src/Esi.AI/Esi.AI.Backend/DockerOpenAiBackendRuntime.cs`
- DTO: `LoadModelRequest` and `LlamaAdvancedSettings` in
  `src/Esi.AI/Esi.AI.Models/ApiContracts.cs`
- Vulkan tests: `tests/Esi.AI.Backend.Llama.Vulkan.Tests/LlamaVulkanBackendTests.cs`
- Catalog tests: `tests/Esi.AI.Studio.Tests/BackendCatalogIntegrationTests.cs`

Stable variants:

- `llama.cuda12`
- `llama.sycl`
- `llama.vulkan`

## Architecture

- Require GGUF model files and preserve complete split-GGUF sets.
- Keep variant identity and module descriptors separate from launch arguments.
- Resolve a complete model directory, model ID, and mmproj path before launch.
- Mount model files read-only under `/models`.
- Preserve CUDA container toolkit routing, Intel `/dev/dri` passthrough, or
  Vulkan host devices according to the variant.
- Use the existing shared Docker watchdog and exact-ID cleanup.

## Configuration

The runtime owns server arguments, including:

- `--model`, `--host`, `--port`, `--alias`, `--ctx-size`, `--n-gpu-layers`
- batch/thread/offload/ROPE/KV/cache settings
- tensor buffer overrides and MoE cache settings
- tensor split weights for Vulkan
- `--mmproj` only for supported Vulkan image input

Validate model paths, split files, cache types, context, GPU layer count,
devices, and advanced settings at the runtime boundary. Do not infer image
support for CUDA or SYCL; only the matching configured variant advertises the
supported multimodal contract.

## Diagnosis

Before changing a launch, confirm:

1. exact variant and container image;
2. model format and complete split set;
3. context and GPU offload fit;
4. selected device routes and host passthrough;
5. mmproj path and variant image support;
6. `/v1/models`, server logs, and exact container state.

LLama readiness and watchdog behavior belong in the shared Docker runtime.
Preserve native server errors and test a fresh exact-ID container after
cleanup instead of changing engine arguments as a silent fallback.

## Qwen4-35B-A3B on Intel Arc B70

The following field-tested guidance applies to one 32 GB Intel Arc Pro B70
with llama.cpp SYCL. Treat exact performance as hardware-dependent, but
preserve the model, tensor-layout, memory, and launch constraints.

### Artifact and tensor selection

- Prefer the Unsloth `UD-Q4_K_XL` split GGUF for Qwen4-35B-A3B on SYCL.
  Keep the complete two-shard set, including the n-gram/PLE shard.
- Avoid GGUF quants that retain the hyper-connection (`hc_*`) tensors in BF16.
  On SYCL those tensors can dominate decode and reduce throughput dramatically.
  On field-tested B70 hardware, the Q4_K_M route reached about 9 tok/s decode,
  while `UD-Q4_K_XL` reached about 85 tok/s in a llama-bench warm run.
- If a candidate quant is slow, inspect tensor types before changing runtime
  flags. Fix the artifact first; launcher tuning cannot compensate for a bad
  BF16 tensor layout.
- Preserve complete split sets and use the main shard as `--model`.

### Proven SYCL launch shape

A field-tested 384K launch shape uses:

```bash
llama-server \
  -m Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf \
  --mmproj mmproj-Qwen4-35B-A3B-Q8_0.gguf \
  --no-mmproj-offload \
  -ngl 99 \
  --load-mode mmap \
  --lazy-mode auto \
  -c 393216 \
  --parallel 3 \
  --kv-unified \
  -fa on \
  --cache-type-k q8_0 \
  --cache-type-v q8_0 \
  -b 2048 \
  -ub 512 \
  --jinja \
  --temp 1.0 \
  --top-p 0.95 \
  --top-k 20 \
  --min-p 0 \
  --presence-penalty 0 \
  --repeat-penalty 1.0 \
  --reasoning-budget 32768 \
  --cache-ram 10240 \
  --metrics
```

Use only the minimal environment needed for routing and SYCL diagnostics:

```text
ONEAPI_DEVICE_SELECTOR=level_zero:0
ZES_ENABLE_SYSMAN=1
SYCL_CACHE_PERSISTENT=0
```

Do not add historical Arc workarounds unless a model-specific test proves they
help. In particular, `SYCL_UR_USE_LEVEL_ZERO_V2=0` and
`GGML_SYCL_XMX_GATHER_TYPES=0` may reduce prompt throughput for Qwen4 by about
30 percent.

### SYCL graph and batch behavior

- Leave SYCL graph mode off for `UD-Q4_K_XL`. Graph mode may help GGUF files
  with slow BF16 tensor layouts, but is slower on the `UD-Q4_K_XL` quant.
- Start with `-ub 512` on a 32 GB B70. Larger values of `-ub`, especially 1024
  or above, may trigger SYCL integer-range crashes in affected llama.cpp builds.
- A `-ub` of 1023 can improve prompt throughput but may exceed 32 GB VRAM
  limits. Do not raise it unless a complete fresh launch and sustained load test
  prove that the build and VRAM budget remain stable.
- The n-gram/PLE shard is read from disk on demand. Preserve `--load-mode mmap`
  and `--lazy-mode auto`; `--load-mode none` may keep the large shard in RAM
  instead of using the mmap path.
- Keep `-b 2048` and `-ub 512` as a 32 GB B70 starting point, then adjust only
  for measured memory pressure and prompt-throughput regressions.

### Context and multimodal behavior

- A 384K context (`393216` tokens) is a stable field-tested target on one 32 GB
  B70 with `UD-Q4_K_XL`, q8 KV cache, and `-ub 512`. A 512K launch may leave
  insufficient VRAM or fail under load.
- Keep mmproj encoding on the CPU with `--no-mmproj-offload` unless a
  variant-specific memory test proves GPU mmproj execution is safe.
- Treat very long cold prompts as slower than incremental conversation growth.
  Prompt-cache reuse can make follow-up requests substantially faster.
- Warm the server after every start. SYCL kernel compilation can make the first
  request take approximately 57 seconds.
- MTP did not improve the field-tested 384K `UD-Q4_K_XL` route because VRAM
  is too constrained. Consider MTP only with enough VRAM for the draft model,
  and benchmark it against the same warm prompt and context.

### Field reference measurements

These are reference values, not correctness or portability guarantees:

- Decode prose: approximately 77 tok/s.
- Decode code: approximately 81 tok/s.
- Prompt processing: approximately 2143 tok/s at 4.9K, 2015 at 19K,
  and 1738 at 39K.
- Decode after a 39K prompt: approximately 66 tok/s.
- Cached 39K prompt, new question: approximately 0.45 seconds to first token.
- Tool call: approximately 0.44 seconds to first token and 117 tok/s.
- Image question: approximately 2.2 seconds total with the encoder on CPU.

Every benchmark must verify `/v1/models`, streamed and non-streamed chat,
container state, peak host/device memory, exact cleanup, warm-up, and the
same prompt, seed, completion limit, context, and quantization family before
comparing results.

## Validation

- Vulkan launch and GGUF/mmproj tests.
- CUDA/SYCL catalog and launch tests.
- `/v1/models`, streamed chat, non-streamed chat, image smoke where supported,
  and exact stop cleanup.
