# Esi.AI Docker benchmark matrix

This is the current Docker-only benchmark matrix.

## Reference context suite

Every backend/card comparison uses the same four prompt templates:

| Template | Synthetic repeat target | Minimum prompt size |
| --- | ---: | ---: |
| 32k | 32768 | 32000 |
| 64k | 65536 | 64000 |
| 128k | 127850 | 128000 |
| 256k | 262144 | 256000 |

The 256k template is valid only when the backend reports and serves that context.
LLama Vulkan is tracked as a separate backend/reference case, not as a member
of the Intel or NVIDIA card matrix.

| Backend variant | Docker runtime | 128k model candidate | Readiness | Performance |
| --- | --- | --- | --- | --- |
| LLama Vulkan | `llama.cpp server-vulkan` | uncensored AD-IQ2_XXS GGUF split or base Qwen4 GGUF | Passed for base/candidate | 7.74/7.95 tok/s prefill/decode in the 32k base probe |
| LLama CUDA | `llama.cpp server-cuda` | uncensored AD-IQ2_XXS GGUF split or base Qwen4 GGUF | 128k CPU-offload passed; GPU 20-layer route exhausted 12 GB VRAM | 18.10/6.60 tok/s base; 14.39/6.67 tok/s uncensored |
| LLama SYCL | `llama.cpp server-intel` | Unsloth `Qwen4-35B-A3B-UD-Q4_K_XL` split GGUF | 503 after 180 seconds; marked hung | N/A |
| Strata NVIDIA | `strata:0.2.38-cuda12` | Compact pack 11.49 GB or Muse-Glimmer-1.5-30B | Live benchmark pending | N/A |
| Strata Intel | `strata:0.2.38-sycl` | Ultra pack 28.08 GB or Muse-Glimmer-1.5-30B | Engine-card mismatch fixed in runtime; live benchmark pending | N/A |
| Intel Arc inference server (`iais`) | `urakozz/intel-arc-inference-server:1.13.0` | `urakozz/Qwen4-35B-A3B-W4A16-g64-AutoRound-GPTQ` + DFlash 2 | Passed on one Arc Pro B70, 131072 context, `/health` and `/v1/models` 200 | 47.84 prompt tok/s, 68.05 decode tok/s |
| B-Line (`bline`) | local build `esi-ai/bline:v1.5.1-local` | Muse-Glimmer-1.5-30B B-Line W4-g32 + DBlaze-P7 | Source build attempted; image was not produced | N/A until a live 128k run is recorded |

## Live card matrix

Values are engine-reported prefill/decode measurements unless explicitly marked
as client measurements. A blank 256k entry means the backend/container did not
advertise or complete a 256k context.

### Intel B70

| Backend | Model | 32k prefill / decode | 64k prefill / decode | 128k prefill / decode | 256k |
| --- | --- | ---: | ---: | ---: | --- |
| IAIS | Qwen4 W4A16 + DFlash 2 | 7961 / 30.0 tok/s | 8873 / 78.8 tok/s | 7828 / 62.7 tok/s | N/A, advertised 131072 |
| LLama SYCL | uncensored AD-IQ2_XXS split | 443.46 / 10.37 tok/s | 1406.43 / 41.14 tok/s | 927.24 / 28.10 tok/s | N/A, container set 131072 |
| Strata Intel | Qwen4 UD-IQ4_XS split GGUF | 1571.2 prompt / 56.2 decode (32k); client 110.27 | 2962.7 prompt / 105.8 decode (64k); client 108.06 | 2650.8 prompt / 103.7 decode (128k); client 105.84 | N/A, model served 131072 |
| LLama SYCL | Muse-Glimmer-1.5-30B IQ2_XS GGUF | 236.75 / 21.40 tok/s (32k) | N/A, 64k request incomplete | N/A, 128k request incomplete | N/A |
| LLama SYCL | Muse-Glimmer-1.5-30B IQ2_XS GGUF, SSD copy | N/A, readiness tolerance exceeded while model loading | N/A | N/A | N/A |
| B-Line | Muse-Glimmer-1.5-30B | N/A, source build was not completed | N/A | N/A | N/A |

Strata Intel `0.2.38-sycl` previously rejected mixed NVIDIA/Intel hosts due to
auto-detection. The runtime now rewrites engine inspection to
`strata components engine --backend sycl --output json`.

B-Line `v1.5.1` is not pulled from GHCR by the runtime. A local source build
was attempted, but no local image was produced, so B-Line is not counted as a
live result.

### NVIDIA RTX 4070

| Backend | Model | 32k prefill / decode | 64k prefill / decode | 128k prefill / decode | 256k |
| --- | --- | ---: | ---: | ---: | --- |
| LLama CUDA | uncensored AD-IQ2_XXS split, 20 GPU layers | 480.61 / 19.07 tok/s | 449.48 / 18.09 tok/s | 394.23 / 16.57 tok/s | N/A, container set 131072 |
| LLama CUDA | UD-IQ4_XS split, 32k temp probe | N/A, no CUDA route detected and no container started | N/A | N/A | N/A |
| LLama CUDA | Muse-Glimmer-1.5-30B IQ2_XS GGUF, SSD copy | N/A, container health remained starting and shared watchdog recovered it | N/A | N/A | N/A |
| Strata NVIDIA | Qwen4 Compact .strata + PLE | 4608.8 / 53.5 tok/s | 4194.8 / 73.2 tok/s | 4009.7 / 78.9 tok/s | N/A, engine reported 131072 |
| LLama CUDA | Muse-Glimmer-1.5-30B IQ2_XS GGUF, SSD copy 32k probe | N/A, container health remained starting and watchdog recovered it | N/A | N/A | N/A |
| Strata NVIDIA | Muse-Glimmer Compact .strata 32k probe | N/A, no CUDA device route in final live session; no container started | N/A | N/A | N/A |

## 2026-12-24 live follow-up

| Backend/card | Model | Result |
| --- | --- | --- |
| LLama SYCL / Intel B70 | Muse-Glimmer-1.5-30B IQ2_XS GGUF, local SSD 32k probe | Blocked: OpenAI readiness tolerance exceeded after the model load thread reached initialization |
| LLama CUDA / NVIDIA RTX 4070 | Muse-Glimmer-1.5-30B IQ2_XS GGUF, local SSD 32k probe | Blocked: container remained `health=starting`; shared watchdog recovered it and NVIDIA memory returned to 39 MiB |
| LLama CUDA / NVIDIA RTX 4070 | Qwen4 UD-IQ4_XS split, local SSD 32k probe | Blocked: final device route count was zero; load remained disabled and no container started |
| Strata NVIDIA / NVIDIA RTX 4070 | Qwen4 Compact `.strata`, local SSD 32k probe | Blocked: no CUDA route in the final live UI session; no container started |
| IAIS / Intel Arc B70 | Qwen4 W4A16 snapshot | Blocked: no IAIS/B70 device route was available and load remained disabled |
| B-Line / Intel Arc B70 | Muse-Glimmer-1.5-30B B-Line pack | Blocked: GHCR manifest `ghcr.io/nxtlvlyt/b-line:v1.5.1` returned anonymous `denied`; no local image |
| Strata NVIDIA | Muse-Glimmer Compact .strata 32k temp probe | N/A, no CUDA device routing and no container started | N/A | N/A | N/A |

Strata NVIDIA `0.2.38-cuda12` used the RTX 4070 with 11.362 GiB reported VRAM
and completed all 32k/64k/128k chat runs. No Docker container or temporary
`/home/llm/models/tmp` data remained after the benchmark.

### LLama Vulkan special case

LLama Vulkan remains a separate backend family and must not be mixed into
Intel or NVIDIA card columns. Its local material, prompt, and completion
samples must be recorded independently for 32k, 64k, 128k, and, if advertised,
256k.

## Hardware-matched uncensored candidates

- NVIDIA LLama: `AtomicChat/Qwen4-35B-A3B-Uncensored-GGUF` v6 AD-IQ2_XXS,
  two shards totaling approximately 23.1 GB.
- NVIDIA Strata: `strata-engine/Qwen4-35B-A3B-Strata` Compact, 11.49 GB.
- Intel Strata: `strata-engine/Qwen4-35B-A3B-Strata` Ultra, 28.08 GB.
- Intel Arc B70: `urakozz/Qwen4-35B-A3B-W4A16-g64-AutoRound-GPTQ`,
  W4A16 41 GB, one 32 GB B70, MTP3, 131072 context, DFlash-2 drafter
  `urakozz/Qwen4-35B-A3B-DFlash2-W4A16-g64-AutoRound`.

Do not use the GGUF uncensored candidate as a Strata `.strata` artifact.

## Measurement rules

- Context length must be 131072 unless the engine cannot advertise that length.
- Record prompt count, completion count, TTFT, prefill tok/s, decode tok/s,
  wall time, peak host/device memory, container state, health, API readiness,
  and exact container cleanup.
- Compare only warm runs using the same prompt, seed, completion limit, context,
  and quantization family.
- A row is not a passing backend until `/v1/models` and chat generation pass.
- CUDA OOM, 503 loading, hung API ports, architecture mismatches, and card
  mismatches are N/A performance rows, not speed samples.
