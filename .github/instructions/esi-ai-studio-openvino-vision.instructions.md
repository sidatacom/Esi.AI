---
name: Esi.AI Studio OpenVINO Vision
description: "Guidance for OpenVINO GenAI container inference and OpenAI-compatible image capability in Esi.AI Studio."
applyTo: 'src/Esi.AI/Esi.AI.Backend/OpenVinoDockerBackendModule.cs'
---

# OpenVINO GenAI Container Inference

## Runtime ownership

- OpenVINO inference runs through OpenVINO GenAI Model Server in the `openvino/model_server:latest-gpu` Docker image.
- Keep container lifecycle, readiness, chat completions, streaming, and cleanup in the shared `DockerOpenAiBackendRuntime` path.
- Do not add LLamaSharp-style native loaders, `OpenVinoSharp` bindings, or in-process GenAI pipelines for this backend.
- The runtime supports GPU, `MULTI:GPU`, and NPU device selections. GPU/NPU access requires the host device mounts validated by the runtime.

## Model and capability contract

- Mount local OpenVINO IR or supported GGUF model assets into the container; pass engine arguments as Docker launch configuration.
- Mark image capability only for a model directory containing `openvino_vision_embeddings_model.xml`.
- A loaded runtime's reported capability is authoritative for image requests. Catalog metadata is only a discovery hint for unloaded models.
- Keep image URL validation and transport-neutral `ChatImage` parsing in the controller/middleware boundary; the backend receives normalized chat content through the OpenAI-compatible API.

## Validation

- Test launch argument mapping, model mounts, GPU/NPU devices, image capability detection, API readiness, streamed generation, and container cleanup with fake Docker and HTTP services.
- Do not add native tensor construction or C# GenAI unit tests; those are not part of this backend architecture.
- A real semantic image test requires the correct OpenVINO GenAI container, a compatible VLM artifact, and a supported accelerator.
