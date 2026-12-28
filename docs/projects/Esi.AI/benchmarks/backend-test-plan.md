# Docker benchmark execution plan

This plan defines the current Docker backend matrix.

## Required matrix

Run and record these variants:

1. LLama Vulkan with uncensored AD-IQ2_XXS GGUF.
2. LLama CUDA with uncensored AD-IQ2_XXS GGUF.
3. LLama SYCL with a complete uncensored GGUF split.
4. vLLM CUDA with the pinned digest and uncensored/benchmark artifact.
5. Intel Arc inference server with the B70 W4A16 Qwen4 snapshot and DFlash-2 drafter.
6. Strata NVIDIA with Compact.
7. Strata Intel with Ultra.
8. Strata NVIDIA and Intel with Muse-Glimmer-1.5-30B after the `0.2.38`
   native support probe; each host variant requires a separate live result.

For each card and supported backend, execute the reference suite in 32k, 64k,
128k, and 256k contexts. LLama Vulkan is a separate special-case reference
suite. A 256k result is valid only if the backend advertises and completes
within at least 262144 context tokens.

## Required Docker evidence

For every variant record:

- Docker image/digest.
- exact model path or repository/revision.
- GGUF split or Strata pack checksum.
- context length.
- accelerator route and visible device.
- container ID, state, health, exit code, OOM flag.
- `/v1/models` HTTP result.
- `/v1/chat/completions` streaming/non-streaming result.
- TTFT.
- prefill tok/s.
- decode tok/s.
- wall time.
- peak host, GPU, and container memory.
- exact-ID stop/remove result.

## Current result policy

- LLama Vulkan, LLama CUDA CPU-offload, and uncensored LLama CUDA are the
  only currently measured direct 128k chat rows.
- Intel Arc inference server passed on one Arc Pro B70: MTP3 produced
  75.32 prompt tok/s and 57.05 decode tok/s with 131072 context. DFlash-2
  produced 47.84 prompt tok/s and 68.05 decode tok/s.
- IAIS DFlash-2 live 32k/64k/128k engine timings are 7961/30.0,
  8873/78.8, and 7828/62.7 prefill/decode tok/s.
- LLama SYCL SSD-backed live 32k/64k/128k timings are
  443.46/10.37, 1406.43/41.14, and 927.24/28.10 prefill/decode tok/s.
- Muse-Glimmer-1.5-30B IQ2_XS loaded on Intel B70 through LLama SYCL.
  The 32k prompt/decode result was 236.75/21.40 tok/s.
- Strata SYCL on Intel B70 passed Qwen4 UD-IQ4_XS at 32k/64k/128k:
  1571.2/56.2, 2962.7/105.8, and 2650.8/103.7 prompt/decode engine tok/s.
- LLama CUDA with 20 GPU layers on RTX 4070 live 32k/64k/128k timings are
  480.61/19.07, 449.48/18.09, and 394.23/16.57 prefill/decode tok/s.
- Strata NVIDIA 0.2.38-cuda12 live 32k/64k/128k timings on RTX 4070 are
  4608.8/53.5, 4194.8/73.2, and 4009.7/78.9 prefill/decode tok/s.
- CUDA GPU 20-layer runs are CUDA-OOM results.
- SYCL hung 503 readiness for 180 seconds.
- vLLM 0.28.0/0.31.0 and XPU did not establish a successful Qwen4 load.
- Strata NVIDIA and Intel remain hardware/preset-validation cases, not
  performance winners.

No N/A or blocked row may be represented as a speed result.
