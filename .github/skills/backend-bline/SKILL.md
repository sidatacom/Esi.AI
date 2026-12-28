---
name: backend-bline
description: 'Use when working on the Esi.AI B-Line Docker backend, B-Line upstream C++20/SYCL/XMX containers, Intel Arc B70/B65/B60 hardware, Muse-Glimmer packs, or B-Line launch configuration.'
---

# Backend B-Line

Use this skill for B-Line runtime, Docker, configuration, documentation,
debugging, benchmarks, and live validation.

## Source of Truth

- Upstream repository: https://github.com/nxtlvlyt/b-line
- Docker guide: https://github.com/nxtlvlyt/b-line/blob/main/docs/docker.md
- Muse GPU guide: https://github.com/nxtlvlyt/b-line/blob/main/docs/muse-gpu-preview.md
- Source/Docker: `ghcr.io/nxtlvlyt/b-line:<version>` is not assumed public
- Local Esi.AI build: `esi-ai/bline:v1.5.1-local`
- Local Esi.AI build: `esi-ai/bline:v1.5.1-local`
- Runtime: `src/Esi.AI/Esi.AI.Backend/BlineDockerBackendModule.cs`
- DTO: `BlineLoadRequest` in `src/Esi.AI/Esi.AI.Models/ApiContracts.cs`
- Tests: `src/Esi.AI/Esi.AI.Backend.Tests/BlineDockerWatchdogTests.cs`

Stable variant: `bline`.

## Architecture

- B-Line is a separate native C++20/SYCL/ESIMD/XMX Docker backend.
- Keep the engine-specific work in `BlineDockerRuntime.CreateLaunch`.
- Keep Docker lifecycle, container state, health, readiness, hung-generation
  detection, exact-ID cleanup, and fatal coordination in
  `DockerContainerHost` and `DockerOpenAiBackendRuntime`.
- Keep DTOs in `Esi.AI.Models`.
- Keep chat and model orchestration in `IBackendRuntime`, `IDataService`,
  `DataService`, and `DataHub`.
- Do not add B-Line-specific watchdog or host-shutdown logic.

## Hardware and Docker Launch

- Supported targets are Intel Arc B70, B65, B60, B50, and Arc B580.
- Use `/dev/dri`, `IPC: host`, and bounded shared memory for Docker.
- Mount model snapshots read-only; mount separate drafter and vision snapshots
  only when the profile enables those features.
- Verify exact GPU card count, Level Zero/oneAPI visibility, host free memory,
  container state, health, and `/v1/models` readiness.
- Never infer B60/B70 memory behavior from a card name alone.
- Never remove containers by image or name. Clean up only the exact container
  handle returned for the active load.

## Launch Contract

The primary B-Line server flags are:

| Flag | Meaning |
|---|---|
| `--model PATH` | Primary model pack directory. |
| `--served-model-name NAME` | Model ID returned by `/v1/models`. |
| `--tp N` | Tensor-parallel card count. |
| `--slots N` | Concurrent request/KV slots. |
| `--context N` | Maximum model context. |
| `--kv int4\|int8\|fp16` | KV-cache precision. |
| `--drafter-model PATH` | Optional separate DFlash/DBlaze drafter. |
| `--copy-lookup 0\|1` | Opt-in lossless copy lookup. |
| `--vision 0\|1` | Vision tower enablement. |
| `--vision-model PATH` | Optional vision snapshot. |

Default Esi.AI launch port: container `8000`, bound to an available host port.

## Models and Benchmarking

- Muse-Glimmer-1.5-30B base pack:
  `nxtlvltech/Muse-Glimmer-1.5-30B-B-Line-W4-g32`
- Muse DBlaze drafter:
  `nxtlvltech/Muse-Glimmer-1.5-30B-B-Line-DBlaze-P7`
- Benchmark context: 131072 unless an explicit live probe establishes another
  supported limit.
- Record prompt/decode token counts, prompt/decode tok/s, TTFT, wall time,
  peak VRAM, host memory, container state, health, and `/v1/models`.
- A real benchmark row requires `/v1/models` and successful streamed chat.

## Validation

Use `BlineDockerWatchdogTests` for:

- snapshot and drafter path validation;
- Docker request image, mounts, devices, arguments, and ports;
- missing snapshot rejection before container start;
- missing DFlash drafter rejection;
- shared watchdog readiness and exact-container cleanup.

Live validation must also confirm:

- the pinned GHCR image is reachable and usable;
- the exact card and driver are visible;
- model load completes without host freeze or GPU fault;
- `/v1/models` and chat generation remain responsive;
- a hung or exited container follows shared fatal cleanup exactly once.
