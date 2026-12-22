# Third-party notices

Esi.AI is distributed under the Apache License, Version 2.0. This license applies only to original Esi.AI code and documentation. The components below remain under their own licenses.

## Direct source dependencies

| Component | Location | License | Attribution and source |
| --- | --- | --- | --- |
| MS-Access-mcp | `origins/brickly26/MS-Access-mcp` | See upstream repository | Microsoft Access MCP server source and license terms are included in the component. Source: https://github.com/brickly26/MS-Access-mcp |

## Optional external engines

The active llama.cpp, OpenVINO GenAI, vLLM, and Strata integrations orchestrate external inference-engine containers and communicate through OpenAI-compatible HTTP APIs. The engine implementations are not copied into Esi.AI; their images and dependencies remain subject to their respective project licenses:

- llama.cpp: MIT — https://github.com/ggml-org/llama.cpp
- OpenVINO Model Server: Apache-2.0 — https://github.com/openvinotoolkit/model_server
- vLLM: https://github.com/vllm-project/vllm
- Strata: https://github.com/Niko1221/Strata
- SGLang: https://github.com/sgl-project/sglang

## NuGet packages

The NuGet dependencies declared by the Esi.AI projects retain their respective package licenses and notices. A distribution must include the notices required by those packages. The authoritative package metadata is available from NuGet.org for each package listed in the project files.

## Models and native runtimes

Model files, model weights, CUDA runtimes, OpenVINO runtimes, and other native binaries are not licensed by the Apache-2.0 license for Esi.AI. Each must be obtained and distributed under its own applicable terms.

This file is an attribution record, not a relicensing of third-party software.
