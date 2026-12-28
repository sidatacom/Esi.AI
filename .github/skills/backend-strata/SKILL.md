---
name: backend-strata
description: 'Use when working on the Esi.AI Strata backend, upstream SYCL/CUDA containers, Intel Arc hardware, Strata packs, or Strata launch configuration.'
---

# Backend Strata

Use this skill for Strata runtime, documentation, configuration, debugging,
and live-validation work.

## Source of Truth

- Local guide: `docs/projects/Esi.AI/backends/strata-intel.md`
- Upstream Intel guide: https://github.com/Niko1221/Strata/blob/main/docs/INTEL.md
- Runtime: `src/Esi.AI/Esi.AI.Backend/Strata/StrataRuntime.cs`
- Registration: `src/Esi.AI/Esi.AI.Backend/Strata/StrataBackendModule.cs`
- DTO: `StrataLoadRequest` in `src/Esi.AI/Esi.AI.Models/ApiContracts.cs`
- Tests: `tests/Esi.AI.Studio.Tests/StrataRuntimeTests.cs`

Stable variant: `strata.intel`.

Pinned Docker release: `0.2.38` with separate `-sycl` and `-cuda12`
images. Strata 0.2.38 includes out-of-the-box Muse-Glimmer-1.5 support;
Muse-Glimmer-1.5-30B is therefore a benchmark candidate for both Intel and
NVIDIA Strata variants.

## Architecture

- Keep chat through `IBackendRuntime`, `DataHub`/`IDataService`, and the existing
  OpenAI-compatible middleware/controller path.
- Keep DTOs in `Esi.AI.Models`.
- A profile selects Intel SYCL or NVIDIA CUDA through `Backend`.
- Mount model data read-only at `/models`; use writable persistent data at
  `/data`.
- Pass `STRATA_*`, `ONEAPI_*`, `UR_*`, `IGC_*`, `SYCL_*`, and `ZES_*`
  switches exactly. A value of `0` can be presence-sensitive upstream.

## Hardware and Launch

- Check `/dev/dri`, `/sys/class/drm`, xe versus i915, BMG versus Alchemist,
  VRAM/RAM, selected GPU indices, and prepared `.strata` artifacts.
- Use the SYCL image for Intel and the CUDA image for NVIDIA. Never substitute
  one host family for the other.
- Battlemage uses BMG AOT; Alchemist uses JIT SPIR-V. Use the matching
  `AOT=bmg-g21` or `AOT=bmg-g31` target.
- Preserve Xe streaming and mirrored expert coverage. Budget KV, context,
  expert cache, mirror, draft head, reserve, and parallel slots together.
- Native speculative packs may require `--spec >= 2`.

## Optimization and Diagnosis

Treat engine switches and build targets as output-changing choices:

1. reproduce with the current profile and unmodified engine;
2. change one switch or target;
3. run greedy/parity probes;
4. check context/prefill/decode, not startup only;
5. roll back a switch that changes output unexpectedly.

Before changing code, confirm container ID, `/v1/models`, engine logs,
device/driver visibility, memory budgets, build target, and environment.
Preserve native load failures and exact-ID cleanup. Do not hide Xe reset or
VRAM-livelock behavior with a fallback runtime.

## Validation

- `StrataRuntimeTests` for launch, environment, authentication, and cleanup.
- Catalog integration for profile/runtime registration.
- `/v1/models`, streamed chat, non-streamed chat, repeated greedy parity,
  and exact container stop.
