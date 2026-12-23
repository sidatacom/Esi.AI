# Qwen benchmark overview

## Model selection policy

Benchmarks must follow the tiered model policy in
[Backend model policy](../models/reference-models.md):

1. use one small, pinned reference set for backend smoke tests;
2. compare backends with one pinned Qwen4 benchmark family and comparable
   artifacts;
3. after quality and speed select a winning backend, validate an uncensored
   model for that backend only.

An older result remains historical evidence and is not a backend winner if it
uses a different checkpoint, revision, quantization, prompt set, or hardware
state.

The intended comparable Qwen4 benchmark family is Qwen4-35B-A3B. The selected
base revision and all backend-specific conversions must be fixed before the
first run. Quality is a gate: a backend that is faster but produces worse or
invalid answers does not win.

## Qwen4 backend benchmark — 2026-12-22

The completed runs used the same prompt, request settings, and Intel Arc Pro
B70. The locally available backend-specific artifacts are both derived from
the selected Qwen4 base family, but use different quantization formats:

- Model:
  `Qwen4-35B-A3B-abliterated-UD-IQ4_XS-00001-of-00002.gguf`
- Split set:
  `/mnt/synology-backup/models/UD-IQ4_XS/Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf`
  and `Qwen4-35B-A3B-UD-IQ4_XS-00002-of-00002.gguf`
- Context: 32,768 tokens
- OpenVINO model:
  `Qwen4-35B-A3B-int4-ov`
- Request: one warm-up plus five measurements and 128 completion tokens;
  temperature `0`, seed `42`, streaming enabled. The stored prompt measured
  571 tokens with the LLama tokenizers and 570 with OpenVINO.
- Docker engines: llama.cpp Intel SYCL, llama.cpp Vulkan, and OpenVINO Model
  Server weekly pinned by digest

| Backend | Client decode median | Measured TTFT range | Result |
| --- | ---: | ---: | --- |
| LLama SYCL 16 | 26.91 tok/s | 388.00-428.10 ms | repeated on complete UD-IQ4_XS split set |
| OpenVINO GenAI GPU | 36.89 tok/s | 439.30-471.60 ms | 37.18 tok/s server median; repeated complete check |
| LLama Vulkan | 20.29 tok/s | 665.60-728.50 ms | repeated on complete UD-IQ4_XS split set |
| XeServe XPU native XeBit4.9 | 30.10 tok/s | 214.00-298.00 ms | native Docker chat and benchmark; PLE table loaded |

All repeated runs completed six of six samples, reached the 128-token
completion limit, and passed the 32k input-fit check. OpenVINO is the fastest
completed Qwen4 route in this matrix, while LLama SYCL and Vulkan remain
Docker-backed comparison routes. All repeated results use the final split-set
and configuration structure. Artifact conversion and quality comparison must
still be standardized before this becomes a production winner.

The OpenVINO run also validates the complete Studio Docker path: Qwen4 emitted
reasoning-only deltas, the shared SSE adapter preserved them, the benchmark
received the final usage chunk, and the browser Chat showed non-zero token
rate and timing metrics. The OpenVINO adapter treats the Studio `none` sentinel
as omission of `reasoning_effort`, avoiding incompatible engine-specific value
validation.

The uncensored deployment tier remains closed. A backend can become the final
winner only after every intended backend has a compatible equivalent artifact
and passes the same quality and speed suite. Existing Qwen4 uncensored artifacts
must not be selected merely because they are already available for one runtime.

### Docker backend audit — 2026-12-22

| Backend | Docker result | Evidence |
| --- | --- | --- |
| LLama.cpp SYCL | Working | Split GGUF chat and 26.91 tok/s short benchmark |
| LLama.cpp Vulkan | Working | Split GGUF chat and 20.29 tok/s short benchmark |
| OpenVINO GPU | Working | Docker chat and 36.89 tok/s short benchmark |
| XeServe Intel XPU | Working | Native XeBit4.9 Docker chat and 30.10 tok/s short benchmark |
| vLLM CUDA 12 | Working | NVIDIA Docker chat passed with Qwen2.5 reference; scheduler limit corrected |
| LLama.cpp CUDA | Working | NVIDIA Docker chat passed with 20 GPU layers and CPU offload |
| vLLM Intel XPU | Working via XeServe | Native XeServe is used for XeBit4.9; public vLLM-XPU Qwen4-MoE image alone remains an upstream limitation |
| Strata Intel | Host blocked | Host is NVIDIA-only; Strata Intel files are prepared but the host card is unsupported for this Intel image |
| Strata NVIDIA | VRAM/model block | NVIDIA engine starts, but the 12 GB NVIDIA GPU cannot load the prepared 24+ GB model cleanly |

The NVIDIA runtime is now installed and Docker has confirmed GPU access with
`nvidia-smi`. CUDA LLama, vLLM CUDA, and NVIDIA Container Toolkit are therefore
no longer blocked. The reference NVIDIA setup can be repeated with:

```bash
sudo apt-get install -y nvidia-container-toolkit
sudo nvidia-ctk runtime configure --runtime=docker
sudo systemctl restart docker
docker run --rm --gpus all nvidia/cuda:12.6.0-base-ubuntu22.04 nvidia-smi
```

The repository also provides
`scripts/install-nvidia-container-toolkit.sh`, which performs the same setup
and invokes the Docker GPU test.

Docker itself is running and the Intel `/dev/dri` route is available. NVIDIA
hardware, driver and Container Toolkit are installed; Docker GPU access is
verified with `nvidia-smi`. Strata NVIDIA and vLLM CUDA now reach their Docker
runtimes, while large-model VRAM/preset limits remain runtime-specific.
SGLang, dotLLM, and EsiLLM have no active runtime modules and are therefore
not backend Docker candidates in the current application.

### Qwen4 vLLM XPU artifact and blocker

The public vLLM-XPU Qwen4-MoE image limitation is not the only valid Intel
Docker route. The native XeServe/XeBit4.9 container is now a verified alternative
for Intel Arc: it serves the native XeBit checkpoint through `/v1/chat/completions`
and completed the short benchmark with 30.10 tok/s client median.

The benchmark Safetensors artifact is
`Pilcothink/Qwen4-35B-A3B-int4-AutoRound`, based on
`Qwen/Qwen4-35B-A3B` revision `c06f0c1`, in AutoRound GPTQ-packed W4A16
group-128 form. The full 59 GiB local artifact is available under
`/mnt/synology-backup/models/benchmark/Qwen4-35B-A3B-int4-AutoRound`.

The pinned `vllm/vllm-openai-xpu:v0.28.0` image does not recognize
`qwen4_moe` in its Transformers installation. The current public Intel preview
`intel/vllm:0.35.0-torch2.16.0-omix0.6.0-ubuntu26.04-downstream_preview-20261219`
also reports the architecture as unknown. The vLLM XPU benchmark remains
blocked until an Intel XPU image with Qwen4 MoE support is available; do not
hide the incompatibility with profile or model-name substitutions.

## Historical Qwen3.8-27B results

Hardware: one Intel Arc Pro B70 32 GB.

Model: `Qwen3.8-27B-GPTQ-Int4-sym-G128-MTP-BF16`.

| Test | Model | Backend / runtime | KV | MTP | Graph | Scheduler | Shape | Result |
|---|---|---|---|---|---|---|---|---:|
| [Initial warmed bridge](tests/01-initial-warmed-bridge.md) | Qwen3.8-27B GPTQ INT4 G128 | vLLM XPU 0.28.0 | FP8 | MTP4 | Not fully recorded | Not fully recorded | 576 / 128 | 44.81 tok/s |
| [Exact local p512/g128](tests/02-exact-local-p512-g128.md) | Qwen3.8-27B GPTQ INT4 G128 | vLLM XPU | FP8 | MTP4 | Not fully recorded | `max_num_seqs=1`, batch 8192 | 512 / 128 | 55.02 tok/s |
| [Scheduler comparison](tests/03-scheduler-comparison.md) | Qwen3.8-27B GPTQ INT4 G128 | vLLM XPU | FP8 | MTP4 | Eager | `max_num_seqs=64`, batch 8192 | 512 / 128 | 25.28 tok/s |
| [Scheduler without prefix cache](tests/04-scheduler-no-prefix-cache.md) | Qwen3.8-27B GPTQ INT4 G128 | vLLM XPU | FP8 | MTP4 | Eager | `max_num_seqs=64`, batch 8192 | 512 / 128 | 24.15 tok/s |
| [Graph MTP4](tests/05-graph-mtp4.md) | Qwen3.8-27B GPTQ INT4 G128 | vLLM XPU 0.28.0 | FP8 | MTP4 | Enabled | `max_num_seqs=1`, batch 8192 | 132 output tokens | 46.862 tok/s |
| [Eager MTP4](tests/06-eager-mtp4.md) | Qwen3.8-27B GPTQ INT4 G128 | vLLM XPU 0.28.0 | FP8 | MTP4 | Disabled | `max_num_seqs=1`, batch 8192 | 132 output tokens | 21.765 tok/s |
| [Graph MTP2](tests/07-graph-mtp2.md) | Qwen3.8-27B GPTQ INT4 G128 | vLLM XPU 0.28.0 | FP8 | MTP2 | Enabled | `max_num_seqs=1`, batch 8192 | 132 output tokens | 51.857 tok/s |

## External references and optimization notes

These reports are not local Studio measurements and are not directly comparable to the table above.

| Report | Evidence | Result |
|---|---|---:|
| [Reddit reference](tests/08-reddit-reference.md) | External vLLM XPU reference, five measured runs | 84.65 tok/s median |
| [Optimization lab FP8 KV](tests/09-optimization-lab-fp8.md) | External result; quality-rejected checkpoint | 83.7019 tok/s |
| [Optimization lab native KV](tests/10-optimization-lab-native-kv.md) | External result; quality-rejected checkpoint | 87.6054 tok/s |

## Shared local parameters

- GPU memory utilization: `0.88`
- Maximum context: `131072`
- Prefix caching: disabled for the local direct runs
- Temperature: `0`
- Target dtype: FP16
- MTP draft: BF16 tensors on disk, loaded as FP16 at runtime
- Local model path: `/home/llm/.cache/esi-ai/models/Qwen3.8-27B-GPTQ-Int4-sym-G128-MTP-BF16`

Only local measurements from this Esi.AI session are listed above. External reference measurements are intentionally excluded from this overview. Studio was not running during the recorded local tests.

## Archived backend test evidence

The backend test record is historical evidence, not an active execution plan. It preserves the recorded provenance checks, runtime outcomes, and blockers.

- [Backend test evidence archive](backend-test-plan.md)
- [Qwen3.8 backend benchmark results and provenance](../../../../benchmarks/qwen38-backend-benchmark.md)
