---
name: Esi.AI Studio vLLM Vision
description: "Guidance for vLLM image capability through Docker and its OpenAI-compatible API."
applyTo: 'src/Esi.AI/Esi.AI.Backend/VllmDockerBackendRuntime.cs'
---

# vLLM Container Vision

## Current capability

- The vLLM CUDA and XPU integrations run the upstream OpenAI server in Docker.
- Route requests through `DockerOpenAiBackendRuntime`; do not add a local Python process or gRPC bridge.
- Advertise image input only when the selected model/runtime supports it. Text-only models must reject image requests.
- Use a local Base64 data URL with an `image/*` media type. Remote URLs are rejected before reaching the bridge.
- Keep the WebAPI's per-image size limit and preserve text/image ordering in normalized chat messages sent through the OpenAI-compatible API.

## Change boundary

- Do not forward local Base64 data URLs as arbitrary text and do not silently discard `ChatMessage.Images`.
- Do not add a separate HTTP route, local vLLM server process, or generated gRPC contracts.
- Preserve device selection, startup readiness, streaming, cancellation, and container cleanup behavior.
- Keep model capability checks in the central API/runtime path; do not infer support from a model name alone.

## Validation

- Verify Docker launch parameter mapping, model capability detection, text-only model rejection, OpenAI API readiness, streamed response handling, and cleanup with fakes.
- A real semantic image request requires a loaded vision-capable model and the corresponding Docker image.
