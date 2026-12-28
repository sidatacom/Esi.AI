---
name: backend-iais
description: 'Use when working on the Intel Arc Inference Server (IAIS/b70-serve), Intel Arc B70/B65/B60 hardware, its Docker or Kubernetes deployment, or its OpenAI and Anthropic-compatible API.'
---

# Backend IAIS

Use this skill for the upstream `urakozz/intel-arc-inference-server` project,
also named IAIS or `b70-serve`, and for any future Esi.AI integration.

## Source of Truth

- Repository: https://github.com/urakozz/intel-arc-inference-server
- README: https://github.com/urakozz/intel-arc-inference-server/blob/main/README.md
- Hardware: https://github.com/urakozz/intel-arc-inference-server/blob/main/docs/01-hardware.md
- Running models and flags: https://github.com/urakozz/intel-arc-inference-server/blob/main/docs/17-running-models.md
- Supported model architectures: https://github.com/urakozz/intel-arc-inference-server/blob/main/docs/03-models.md
- Environment variables: https://github.com/urakozz/intel-arc-inference-server/blob/main/docs/environment-variables.md
- Kubernetes: https://github.com/urakozz/intel-arc-inference-server/blob/main/docs/kubernetes.md
- Local maintenance guide: `docs/projects/Esi.AI/backends/iais.md`

IAIS is separate from llama.cpp, vLLM, OpenVINO, and Strata. It is a
hand-written Level Zero inference server with its own kernels and OpenAI-/
Anthropic-compatible routes.

## Architecture and API

- Main server binary: `b70-serve`.
- Benchmark/decode binary: `b70-decode`.
- Default container port: `8000`.
- Docker image:
  `urakozz/intel-arc-inference-server:<version>`
- B60 image:
  `urakozz/intel-arc-inference-server:<version>-bmg-g21`
- Crescent Island/D270 image:
  `urakozz/intel-arc-inference-server:<version>-cri`
- OpenAI routes include `/v1/chat/completions`, `/v1/completions`,
  `/v1/models`, `/tokenize`, and `/detokenize`.
- Anthropic-compatible route: `/v1/messages`.
- Health: `/health` returns 503 while loading and 200 when ready.
- Readiness: `/ready` returns 503 while the request queue is full.
- Status: `/v1/status` exposes running/waiting requests and KV pool state.
- A running server can reconfigure selected settings through
  `POST /v1/control/reconfigure`; it only accepts loopback requests.

The server never downloads models. A Hugging Face cache or snapshot directory
must already exist on the host.

## Hardware Requirements

Supported cards are:

| Card | Device ID | Build |
|---|---|---|
| Arc Pro B70 | `0xE223`, `bmg-g31`, 32 GB | default image |
| Arc Pro B65 | `0xE222`, `bmg-g31`, 32 GB | default image |
| Arc Pro B60 | `0xE211`, `bmg-g21`, 24 GB | `-bmg-g21` image/tarball |
| Intel D270/Crescent Island | experimental | `-cri` image/tarball |

Minimum and multi-card requirements:

- Linux with the `xe` kernel driver.
- The kernel should be 7.4 or newer for two-card peer-to-peer.
- GuC firmware 70.83.0 or newer for two cards.
- Driver packages: compute runtime 26.44.40734.11, IGC 2.43.10,
  Level Zero loader 1.34, and matching graphics packages.
- Two cards need peer access and should expose both cards through one PCIe
  root complex.
- Resizable BAR should cover the model memory.
- Mixed card models are refused. Use `ZE_AFFINITY_MASK` to select a card.
- A three-card host uses the fastest peer pair; more than four cards is refused.

A headless Docker launch generally needs `/dev/dri`, the render supplementary
group, and the Hugging Face cache mount.

```sh
docker run --rm --device /dev/dri \
  --group-add "$(getent group render | cut -d: -f3)" \
  -v "$HOME/.cache/huggingface:/root/.cache/huggingface" \
  -p 8000:8000 \
  urakozz/intel-arc-inference-server:1.13.0 \
  urakozz/Qwen4-35B-A3B-W4A16-g64-AutoRound-GPTQ \
  --prefix-split-last
```

Never assume host VRAM or card compatibility from the model name alone.
Validate the exact card, die, device ID, firmware, and peer setup first.

## Supported Models

IAIS recognizes a fixed set of checkpoints and refuses unknown model names.

| Model | Cards | Context | Drafter |
|---|---|---|---|
| Qwen4-35B-A3B | 1, 2, 4 | up to 524k on one with INT8 KV; 1M on two | DFlash 2, MTP |
| Qwen3.8-Flash-Next | 2, 4 | 64k to 262k | DFlash 2, MTP |
| Qwen3.8-27B | 1, 2, 4 | 262k | DFlash 2 or DSpine, MTP |
| Inkling 2 Mini | 1, 2, 4 | up to 1M | DFlash 2 or DSpark |
| d1-Omni-2B | 1 | 64k text pass | none |
| d1-2B | 1 | 64k text pass | none |

Image input is supported for Qwen4-35B-A3B, Qwen3.8-Flash-Next,
Qwen3.8-27B, and Inkling 2 Mini. Enable it explicitly with `--vision on`.
d1 models are text-only.

Model-specific memory and checkpoint requirements are in
`docs/17-running-models.md`. In particular:

- Qwen3.8-Flash-Next needs at least 64 GB host RAM and a fast NVMe.
- Qwen3.8-27B's full context uses INT8 KV on one card.
- Qwen4-35B-A3B and Flash-Next require n-gram tables/PLE assets.
- Inkling 2 Mini includes DSpark but can use DFlash 2.
- d1-Omni-2B answers a prompt in one pass and does not generate text.

## Launch and Sizing

The key sizing option is `--max-num-seqs N`. The engine sizes context, card
layout, caches, and request capacity from it:

- `1`: largest context for one conversation.
- `8`: coding agent/subagent-style sharing.
- `16`: high concurrent throughput on supported models/cards.

Card parallelism:

- `--parallel 1`: one card.
- `--parallel tp`: tensor parallel across two cards; fastest single session,
  longest combined context.
- `--parallel replica`: one model copy per card; highest throughput for several
  independent requests.
- `--parallel replica-tp`: two tensor-parallel pairs across four cards.
- `--parallel auto`: IAIS selects the supported layout for the model.

`tp` requires peer-to-peer memory access. `replica-tp` also requires card pairing
by peer access and bandwidth.

## Important Flags

| Flag | Meaning |
|---|---|
| `--max-len auto\|L` | Maximum context; use the model limit or a tested explicit value. |
| `--max-num-seqs N` | Shared request/KV pool size. |
| `--parallel auto\|1\|tp\|replica\|replica-tp` | Card layout. |
| `--spec auto\|off\|mtp\|dflash` | Speculative decoding selection. |
| `--spec-max K` | Maximum draft guesses per step. |
| `--draft-model PATH` | Separate DFlash 2/DSpine drafter model. |
| `--kv-cache bf16\|int8` | KV cache precision. INT8 halves KV memory. |
| `--prefill-backend l0\|l0-int8` | BF16 or INT8 prompt pass. INT8 can be faster but lossy. |
| `--prefill-chunk auto\|4k\|8k\|16k\|N` | Prompt chunk width. |
| `--prefix-cache-gb auto\|N\|0` | Pinned host prefix cache. |
| `--prefix-cache-disk DIR` | Persistent disk prefix-cache tier. |
| `--prefix-split-last` | Agentic prefix-cache split; useful for clients that remove reasoning. |
| `--served-model-name NAME` | Model name returned by `/v1/models`. |
| `--vision off\|on\|PATH` | Vision tower selection. |
| `--n-gram-location ssd\|ram\|auto` | N-gram table placement. |
| `--host-experts auto\|gpu\|cpu` | Host-resident expert serving mode. |
| `--weights-cache DIR` | Cache repacked Flash-Next/Qwen4 weights for faster restarts. |
| `--deterministic` | Extend reproducibility across additional paths. |
| `--api-key KEY` | One shared API key. |
| `--api-keys FILE` | Named keys, hashes, concurrency, and token-rate limits. |
| `--request-timeout S` | Per-request timeout. |
| `--max-queued-requests N` | Queue limit; overflow returns HTTP 429. |
| `--metrics` | Prometheus `/metrics`. |

Every command-line flag also has documented reconfigure constraints.
Memory-plan flags such as `--kv-cache`, `--max-len`, `--parallel`,
`--prefill-backend`, and `--max-num-seqs` require restart.

## Environment Variables

Important user-facing variables:

| Variable | Purpose |
|---|---|
| `HF_HOME` | Hugging Face cache root. |
| `B70_API_KEY` | Shared API key without placing it in the process list. |
| `B70_API_KEYS_FILE` | Named-key file. |
| `ZE_AFFINITY_MASK` | Card selection passed to Level Zero. |
| `B70_HOST_MARGIN_GB` | Host memory left free for n-gram/expert/prefix-cache planning. |
| `B70_LOOP_GUARD` | Repetition guard; set `off` to disable. |
| `B70_KV_CACHE` | Default KV cache precision. |

Diagnostic variables include `B70_PREFILL_PROFILE`, `B70_Q4_PROFILE`,
`B70_STEP_LOG`, `B70_MOE_COUNTS`, `B70_Q4_LOAD_HASH`, and
`B70_PF_GDN_DUMP`. Development variables include `B70_CONFIDENCE_CUT`,
`B70_SPEC_LOOKUP_ROWS`, `B70_FP32_OPS`, `B70_TP_I8_SUMS`,
`B70_Q4_RESIDENT`, and `B70_REQUIRE_GPU_LOCK`.

Production use should leave diagnostic/development variables unset unless a
known test or diagnosis requires them. A command-line flag overrides the same
environment setting.

## Reconfiguration, Health, and Queueing

- `/health` is for process/model loading state.
- `/ready` is for queue saturation.
- `/v1/status` reports running/waiting requests and KV pool pages.
- `/metrics` requires `--metrics`.
- Queue overflow returns 429 and `Retry-After: 1`.
- A request timeout ends a running request with `finish_reason: "timeout"` or
  Anthropic `stop_reason: "max_tokens"`.
- `/v1/control/reconfigure` can switch speculative decoding and selected
  cache/host-expert/prefill scheduling settings without reload.
- `/v1/control/reset` resets sessions, prefix cache, and lookup history.

## Sampling and Repeatability

- A request with `temperature: 0` is greedy.
- Missing sampling fields come from `generation_config.json` plus upstream
  defaults.
- `--override-generation-config` overrides model defaults.
- Request fields override server defaults.
- The server provides a built-in repetition-presence penalty unless the request
  or server settings replace it.
- Greedy requests repeat token IDs across concurrent, drafter-on, drafter-off,
  cold, and prefix-cache-hit paths for supported configurations.
- `--deterministic` extends repeatability to additional follow-up and fast
  paths.
- Responses contain `system_fingerprint: b70-<version>-<digest>`.

## Kubernetes

The upstream chart mounts the Hugging Face cache, creates one model per release,
and exposes port 8000. It requires:

- Arc node support through `gpu.intel.com/xe`.
- One pod per card share by default.
- Persistent host or PVC Hugging Face cache.
- `/health` startup/liveness and `/ready` readiness probes.
- Recreate deployment strategy when pods hold cards.
- a memory limit-aware `--prefix-cache-gb` setting.

Named API-key secrets and ServiceMonitor metrics are supported. A two-card
pod uses `--parallel tp` by default.

## Investigation Workflow

Before changing code or configuration:

1. Confirm Linux `xe`, exact card/die, driver, firmware, and peer access.
2. Confirm the model is in the supported set and its Hugging Face cache exists.
3. Select the image/tarball matching B70/B65, B60, or D270.
4. Use `/health` to distinguish loading from ready, and `/ready` for queue load.
5. Inspect `/v1/status`, `/v1/models`, container logs, and the startup memory
   plan.
6. Size `--max-num-seqs`, `--parallel`, context/KV, prefill, drafter, and cache
   settings together.
7. Reproduce with a clean process/model load before changing engine flags.

Do not hide a card mismatch, missing peer access, unsupported model, memory
plan refusal, or queue saturation with another backend fallback.

## Validation

Minimum live validation:

- Docker card passthrough and exact container ID.
- `/health`, `/ready`, `/v1/models`, and `/v1/status`.
- One streamed chat and one non-streamed chat.
- Anthropic `/v1/messages` if the integration claims it.
- One model supported by the chosen card/die.
- KV/context and parallel-seat sizing.
- Drafter enable/disable and reconfiguration behavior.
- Prefix-cache and prefix-split behavior for agentic clients.
- Vision smoke where `--vision on` is advertised.
- Queue 429, timeout, API-key, and exact container stop behavior.

Speed numbers are hardware, model, context, drafter, and configuration-specific.
Do not copy benchmark numbers into defaults.
