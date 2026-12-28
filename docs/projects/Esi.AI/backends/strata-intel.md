# Strata on Intel Arc

This is the local maintenance reference for the Strata SYCL backend in
Studio. The upstream source is
[Niko1221/Strata/docs/INTEL.md](https://github.com/Niko1221/Strata/blob/main/docs/INTEL.md).
It is authoritative for upstream engine behavior. This document records which
parts Studio uses and which hardware/runtime boundaries must be checked locally.

## Runtime variants

Studio exposes the stable backend variant `strata.intel`. A profile selects:

- `Backend = "intel"`: upstream SYCL container for an Intel GPU visible under
  `/dev/dri` and `/sys/class/drm`.
- `Backend = "nvidia"`: upstream CUDA container for NVIDIA GPUs.

The Docker runtime mounts a model directory at `/models`, stores engine data at
`/data`, passes the Strata context/KV/drafting/vision settings in environment
variables, and connects to the container's authenticated OpenAI API.

The stable runtime contract is implemented by `StrataDockerRuntime`; do not add
a second application API or a direct browser-to-engine connection.

## Supported use

Use an Intel SYCL build for Battlemage (B-series) or Alchemist (A-series).
The upstream port keeps the CUDA engine behind the same OpenAI, Anthropic,
streaming, tools, MCP, and web interfaces.

The current source reports these broad hardware rules:

| Hardware | Build/run behavior |
| --- | --- |
| Arc Battlemage: B570, B580, B60, B70 | BMG AOT build. Use `AOT=bmg-g21` or `AOT=bmg-g31` for the matching device target. |
| Arc Alchemist: A380, A580, A750, A770 | JIT build with SPIR-V on first start. Arc A750 uses the `i915` path; the SYCL build has no matching AOT build. |
| Integrated/UMA Intel Arc | Budget cache against system RAM; follow the upstream UMA switches and reserve settings rather than card-style assumptions. |

Do not infer a graphics card's VRAM or driver from its product name alone.
Confirm `/dev/dri/renderD128`, Level Zero device visibility, the active kernel
driver, and the target BMG/A-series architecture before launching.

## Source quick start

On Ubuntu 24.04 or newer:

```sh
sudo apt install docker.io git
sudo usermod -aG docker,render "$USER"
# Log out and in, then verify:
docker ps
ls /dev/dri
```

Build the upstream development image once:

```sh
cd Strata
docker build --pull -t strata-sycl-dev engine/sycl/tools
H=$(basename "$PWD")
```

Battlemage AOT build:

```sh
docker run --rm -u "$(id -u):$(id -g)" \
  -v "$PWD/..:/work" \
  -e AOT=bmg-g31 \
  -e REPO="/work/$H" \
  -e BUILD_DIR="/work/$H/build-sycl-aot" \
  strata-sycl-dev \
  "cd /work/$H && bash engine/sycl/tools/build.sh strata"
```

Alchemist JIT build:

```sh
docker run --rm -u "$(id -u):$(id -g)" \
  -v "$PWD/..:/work" \
  -e REPO="/work/$H" \
  -e BUILD_DIR="/work/$H/build-sycl" \
  strata-sycl-dev \
  "cd /work/$H && bash engine/sycl/tools/build.sh strata"
```

Use `AOT=bmg-g21` instead of `bmg-g31` for B580, B570, and the B60-family
targets. Use `ocloc ids bmg-g21` inside the image to inspect available device
IDs.

## Setup and container operation

For the upstream source checkout, setup owns model download, pack preparation,
tokenizer, draft configuration, context, and KV selection:

```sh
./setup.sh --backend sycl --model IQ3_S --context 32768 --port 8085
```

Do not run `python3 engine/sycl/setup_intel.py` directly: setup creates and uses
its own `.venv`, and Ubuntu system Python can reject it through
`externally-managed-environment`. Setup and later starts should go through
`./setup.sh --backend sycl`.

Studio's Docker image path is normally simpler: prepare or select the supported
Strata model artifact and profile, then let `StrataDockerRuntime` build the
container request.

Keep these source relationships intact:

- `engine/sycl/setup_intel.py` wraps upstream setup outside shared upstream
  files.
- `engine/sycl/serve/server_intel.py` wraps the upstream server.
- `engine/sycl/tools/build.sh` builds the SYCL engine inside the
  `strata-sycl-dev` image.
- `engine/sycl/serve/strata-sycl.sh` provides the container/runtime wrapper.

## Memory and startup safety

Intel Xe devices require conservative VRAM budgeting. Do not assume that an
out-of-VRAM allocation fails cleanly: the Xe driver can evict buffers into host
RAM and a queue reset or livelock can follow.

The upstream guidance is to:

- calculate KV usage first;
- leave VRAM reserve and free headroom;
- use `--stream-experts` on Xe where the cache should stream from GGUF;
- keep experts covered by VRAM plus a pinned mirror or explicit cache policy;
- size `--parallel` and `--max-context` together;
- avoid forced allocations that exceed the card's measured budget.

Relevant engine variables and defaults from the upstream page include:

| Setting | Purpose |
| --- | --- |
| `STRATA_VERIFY_DEVICE_PLAN=1` | Let the GPU plan its verify/window graph. |
| `STRATA_VERIFY_NO_HOST=1` | Required on Xe for streamed expert configurations; the startup script sets it. |
| `STRATA_MIRROR_MIB` | Pinned host mirror capacity for experts outside VRAM. |
| `STRATA_PREFILL_FIRST` | Short first prompt chunk; 256 with a full cache, otherwise 0 by default. |
| `STRATA_PREFILL_MMQ=auto\|0\|1` | Fused INT8 prompt expert chain on supported Battlemage workloads. |
| `STRATA_COPY_ENGINE=1\|0` | Battlemage expert-copy-engine control. |
| `STRATA_SYCL_CACHE_PERSISTENT=0` | Disables the persistent JIT cache that can segfault Xe2 builds. |
| `STRATA_SYCL_QWEN4_PROMPT_XMX=0` | Restores the previous Qwen4 prompt projection path. |
| `STRATA_SYCL_NO_GRAPH=1` | Disables SYCL graph capture/replay and forces eager execution. |
| `STRATA_AUX_CPUS` | Pins helper threads to dedicated logical CPUs. |
| `STRATA_MIRROR_STATS=1\|2` | Reports VRAM/pinned-mirror/miss expert statistics. |

All environment switches belong in the engine config's `"env"` block or in the
process environment. A value of `0` is presence-sensitive upstream, so Studio
must preserve exact string values and avoid converting or forwarding switches
by presence alone.

## Battlemage, Alchemist, and source-specific caveats

- Persistent JIT cache: keep `SYCL_CACHE_PERSISTENT=0` for Xe2.
- Battlemage: BMG-only AOT builds enable native Qwen4 and routed-expert paths.
- Battlemage: expert-streaming, fused INT8 experts, and native Q4S optimizations
  can change floating-point results. Verify output parity for a changed switch.
- Battlemage: native packs can require speculative decoding settings; do not
  assume `--spec 0` or `--spec 1` is valid for every native IQ pack.
- Alchemist: no FP64 hardware; setup may add FP64 emulation keys and a low
  VRAM reserve. The A750 path uses `i915`, an RAM arena, and
  `STRATA_VERIFY_NO_HOST=0`.
- Alchemist: grouped XMX, GDN sub-group recurrence, and GPU/CPU expert routing
  have card-specific defaults.
- Integrated Arc: use UMA/headroom handling and verify RAM, not discrete-GPU
  assumptions.

Some optimizations are opt-in and can alter generated values or arithmetic
order. Re-run a fixed greedy parity probe before accepting a switch in a
shipped profile.

## Monitoring and failure diagnosis

Check the following in this order:

1. `/dev/dri` and `/sys/class/drm` device/driver visibility.
2. Docker device passthrough and exact container ID.
3. `/v1/models` readiness and container logs.
4. VRAM, host RAM, KV/context, expert-cache, and mirror budgets.
5. Active engine switches and build target.
6. GPU reset, host watchdog, or engine reset evidence.

Root GPU polling can preempt Level Zero compute on Xe. It may reset the
compute engine or produce `UR_RESULT_ERROR_DEVICE_LOST`. Do not run
privileged polling, fan dashboards, or `xpu-smi` while reproducing an inference
failure; prefer unprivileged monitoring or an explicit preemption timeout only
when the host policy allows it.

A 503 from `/health` while loading is not a readiness failure by itself.
Studio should use the runtime's model/readiness checks, not only `/health`.

## Validation matrix

Minimum Intel validation:

- fake/container launch test for `/dev/dri`, environment, and exact-ID cleanup;
- `/v1/models` readiness smoke;
- one short streamed chat and one non-streamed chat;
- one native/Strata prepared artifact;
- context and KV fit check;
- expert cache/mirror check;
- repeated greedy output check after changing an optimization switch;
- exact container stop and watchdog cleanup.

Live hardware measurements are evidence, not defaults. Dated upstream
benchmark tables and personal hardware notes must not be copied into Studio
profiles as stable requirements.
