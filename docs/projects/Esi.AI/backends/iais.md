# Intel Arc Inference Server

`backend-iais` covers the upstream
[urakozz/intel-arc-inference-server](https://github.com/urakozz/intel-arc-inference-server)
project. It is a separate Intel Arc inference backend: hand-written Level Zero
kernels, no PyTorch or vLLM runtime underneath, and an OpenAI- and
Anthropic-compatible API.

The upstream guide is at
[INTEL README](https://github.com/urakozz/intel-arc-inference-server/blob/main/README.md).
This page records the facts needed to maintain an Esi.AI integration.

## Hardware

| Card | Device ID | Build |
|---|---|---|
| Arc Pro B70 | `0xE223`, `bmg-g31`, 32 GB | default |
| Arc Pro B65 | `0xE222`, `bmg-g31`, 32 GB | default |
| Arc Pro B60 | `0xE211`, `bmg-g21`, 24 GB | `-bmg-g21` |
| Intel D270/Crescent Island | experimental | `-cri` |

The Linux `xe` driver is required. Two cards require peer-to-peer, Linux 7.4 or
newer, and GuC firmware 70.83.0 or newer. Four cards run as two peer pairs.
Mixed card models are refused.

Docker needs `/dev/dri` and the render group. Models remain in the local
Hugging Face cache; the engine never downloads them.

## Server

The binary is `b70-serve`, normally listening on port 8000. It exposes:

- `/v1/chat/completions`
- `/v1/completions`
- `/v1/models`
- `/v1/messages`
- `/tokenize`
- `/detokenize`
- `/health`
- `/ready`
- `/v1/status`
- `/metrics` when enabled
- loopback-only reconfigure/reset control routes

The model is fixed for one server process.

## Launch sizing

The one top-level sizing choice is `--max-num-seqs`:

- `1` optimizes for one session and the longest fitting context.
- `8` targets a coding-agent/subagent workload.
- `16` targets high concurrency on supported two-card layouts.

Card modes are `1`, `tp`, `replica`, `replica-tp`, and `auto`. `tp` splits
every layer across two cards and needs peer-to-peer. `replica` keeps a model
copy per card for higher aggregate throughput.

## Models

- Qwen4-35B-A3B: 1/2/4 cards, DFlash 2/MTP, up to 1M context on two cards.
- Qwen3.8-Flash-Next: 2/4 cards, DFlash 2/MTP, up to 262k context.
- Qwen3.8-27B: 1/2/4 cards, DFlash 2/DSpine/MTP.
- Inkling 2 Mini: 1/2/4 cards, DFlash 2/DSpark.
- d1-Omni-2B/d1-2B: one-card text pass with no generation.

Qwen4, Flash-Next, Qwen3.8-27B, and Inkling support image input through
`--vision on`; d1 is text-only.

## Memory and performance controls

Important settings are:

- `--kv-cache bf16|int8`
- `--prefill-backend l0|l0-int8`
- `--prefill-chunk`
- `--prefix-cache-gb`
- `--prefix-cache-disk`
- `--n-gram-location ssd|ram|auto`
- `--host-experts auto|gpu|cpu`
- `--weights-cache`
- `--spec auto|off|mtp|dflash`
- `--spec-max`

INT8 KV halves KV memory. The INT8 prefill pass is faster but lossy.
Flash-Next needs a 51.8 GB n-gram table and at least 64 GB host RAM.
Its host placement and routed expert tier must be included in memory planning.

Memory-plan flags require a restart: context, KV cache, card layout,
prefill backend, request capacity, and model selection.

## Environment

`B70_API_KEY` and `B70_API_KEYS_FILE` keep authentication out of the process
list or provide named rate-limited keys. `ZE_AFFINITY_MASK` selects visible
cards. `B70_HOST_MARGIN_GB` controls host memory left free.

Diagnostic variables include `B70_PREFILL_PROFILE`, `B70_Q4_PROFILE`,
`B70_STEP_LOG`, `B70_MOE_COUNTS`, and `B70_Q4_LOAD_HASH`. Development variables
must remain unset in normal production.

## Kubernetes

The upstream Helm chart mounts a Hugging Face cache, uses the Intel GPU device
plugin resource `gpu.intel.com/xe`, runs one model per release, and exposes port
8000. Two cards use tensor parallel by default.

Memory limits require an explicit `--prefix-cache-gb` below the pod limit.
`/health` distinguishes loading; `/ready` distinguishes queue saturation.

## Integration rules

If IAIS becomes a registered Esi.AI backend:

- add a stable variant descriptor and runtime module;
- keep transport-neutral DTOs in `Esi.AI.Models`;
- use `IDataService` and `DataHub` for application orchestration;
- mount the Hugging Face cache read/write as required;
- pass `/dev/dri` and selected devices according to the card layout;
- check `/health`, `/ready`, `/v1/models`, and `/v1/status`;
- preserve exact-ID container cleanup;
- surface unsupported cards, peer access, models, and memory plans directly;
- do not silently fall back to llama.cpp, vLLM, OpenVINO, or Strata.
