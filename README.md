# Esi.AI

Esi.AI is a local-first C# AI workspace for VS Code and GitHub Copilot. It combines Esi.AI Studio, a central backend assembly, OpenAI-compatible inference APIs, SignalR application services, and MCP tooling in one development environment.

Esi.AI is licensed under the Apache License, Version 2.0. See [LICENSE](LICENSE). Third-party components retain their original licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Support the hardware test lab

Esi.AI is building an open, local-first C# AI workspace for VS Code and GitHub Copilot. Development now runs successfully on an Intel system with 32 GB RAM and an Intel Arc Pro B70, including measured local-inference benchmarks.

The next phase requires independent compatibility and performance testing across NVIDIA and AMD hardware. The public hardware goal is **EUR 50,000** for:

- NVIDIA and AMD accelerator comparisons comparable in scope to the Intel Arc Pro B70;
- dual-GPU workstation platforms for each accelerator family;
- NVIDIA Spark and AMD Halo class systems, when available and suitable for the test matrix;
- workstation components, storage, cooling, networking, taxes, and shipping needed to keep the systems operational.

Every purchase and milestone will be documented through public invoices or receipts where permitted, benchmark reports, and reproducible test notes. Funding will not create closed features or restrict community access: Esi.AI remains licensed under Apache-2.0.

Support the project through [GitHub Sponsors](https://github.com/sponsors/sidatacom).

## What is included

- **Esi.AI Studio**: .NET 10 Blazor Web App with Interactive Auto, GPU/backend discovery, model loading, device routing, OpenAI-compatible endpoints, OpenAPI, Swagger, and SignalR.
- **VS Code integration**: The Esi.AI Studio language-model provider and the DebugMCP/Terminal MCP tooling live under [`src/vscode`](src/vscode).
- **Inference backends**: llama.cpp/GGUF, OpenVINO GenAI, vLLM, and Strata are available through the Studio backend surface. SGLang remains deferred.

## Esi.AI Studio

The Studio backend page brings together model configuration, GPU routing, backend compatibility, and runtime diagnostics. The current setup exposes CUDA, Vulkan, SYCL, OpenVINO GenAI, vLLM, and Strata routes where the required drivers and runtimes are available.

<p align="center">
	<img src="docs/projects/Esi.AI/assets/images/esi-ai-studio-backends.png" alt="Current Esi.AI Studio backend overview with runtime status, model catalog, and device routing" width="960" />
</p>
<p align="center"><em>Current backend overview, runtime status, model catalog, and device routing.</em></p>

<p align="center">
	<img src="docs/projects/Esi.AI/assets/images/esi-ai-studio-sycl-config.png" alt="Current Esi.AI Studio SYCL device selection and model loading configuration" width="960" />
</p>
<p align="center"><em>Current OpenVINO device selection and model loading configuration.</em></p>

## Documentation

- [Documentation index](docs/README.md)
- [Studio layer design: Backend, Flow, Request](docs/projects/Esi.AI/studio-layers-design.md)
- [Reference models and native load/generate checks](docs/projects/Esi.AI/models/reference-models.md)
- [Backend runtime gallery](docs/projects/Esi.AI/backends/backend-runtime-gallery.md)
- [OpenVINO GenAI and GGUF notes](docs/projects/Esi.AI/backends/openvino-genai-gguf.md)
- [vLLM Docker runtime](docs/projects/Esi.AI/backends/vllm-docker.md)
- [Esi.AI Studio debugging and Hot Reload](docs/projects/Esi.AI/development/studio-development.md)
- [Third-party notices and license boundaries](THIRD-PARTY-NOTICES.md)

## Repository structure

- `src/Esi.AI/`: Esi.AI Studio, shared models and contracts, central backend orchestration, and tests.
- `src/vscode/vscode-esi-ai-studio/`: VS Code language-model provider for Esi.AI Studio.
- `src/vscode/vscode-esi-mcp/`: VS Code extension and MCP server components for debugging, terminal control, and the Microsoft Access wrapper.
- `origins/brickly26/MS-Access-mcp/`: Microsoft Access MCP server source submodule wrapped by EsiMCP.
- `origins/sidatacom/fluentui-blazor/`: Fluent UI Blazor source used by the Studio client.
- `origins/sidatacom/WorkflowEngine.NET/`: WorkflowEngine.NET SQLite provider used by Studio.

## Referenced projects and greetings

A warm hello and sincere thanks to every project that makes this workspace possible. Esi.AI keeps the local source relationship, fork relationship, or external runtime boundary explicit for each reference.

| Project | How Esi.AI uses it | Local or upstream reference |
| --- | --- | --- |
| [sidatacom/Esi.AI](https://github.com/sidatacom/Esi.AI) | Upstream project and public home of this workspace. | [GitHub repository](https://github.com/sidatacom/Esi.AI) |
| [Microsoft Fluent UI Blazor](https://github.com/microsoft/fluentui-blazor) | Blazor UI components and charts used by Esi.AI Studio. | Local fork: [`origins/sidatacom/fluentui-blazor`](origins/sidatacom/fluentui-blazor) |
| [ggml-org/llama.cpp](https://github.com/ggml-org/llama.cpp) | OpenAI-compatible GGUF inference server used by the LLama container backend. | External upstream project and container image |
| [OpenVINO Model Server](https://github.com/openvinotoolkit/model_server) | OpenAI-compatible OpenVINO GenAI inference server used by the OpenVINO container backend. | External upstream project and container image |
| [elsa-workflows/elsa-core](https://github.com/elsa-workflows/elsa-core) | MIT-licensed .NET workflow engine used for flow routing. | NuGet packages referenced by Esi.AI.Workflow |
| [elsa-workflows/elsa-studio](https://github.com/elsa-workflows/elsa-studio) | MIT-licensed Blazor workflow designer and studio modules. | NuGet packages referenced by Esi.AI.Workflow |
| [vLLM](https://github.com/vllm-project/vllm) | OpenAI-compatible inference engine orchestrated in Docker. | Official CUDA and Intel XPU images |
| [Niko1221/Strata](https://github.com/Niko1221/Strata) | OpenAI-compatible inference engine orchestrated in Docker. | Pinned upstream CUDA 12 and SYCL images |
| [SGLang](https://github.com/sgl-project/sglang) | Deferred backend family; no active Studio runtime is registered. | External project reference |

The original licenses and attribution requirements remain with these projects and their dependencies. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) before redistributing a build.

## Development

Build the Studio project with:

```bash
dotnet build src/Esi.AI/Esi.AI.Studio/Esi.AI.Studio.csproj
```

Start Esi.AI Studio with C# Dev Kit using **Start New Instance** on the server project. C# Dev Kit uses a dynamic in-memory debug configuration, so the normal workflow does not require `.vscode/launch.json` or `.vscode/tasks.json`. The standard Microsoft Blazor lifecycle is used for server debugging, WebAssembly debugging, and Hot Reload; no custom watchdog is required.

