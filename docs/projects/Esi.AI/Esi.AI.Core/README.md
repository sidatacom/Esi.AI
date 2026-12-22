# Esi.AI.Core

## Zweck

`Esi.AI.Core` ist die zentrale .NET-Bibliothek fuer Runtime-Auswahl und Inferenzorchestrierung. Sie enthaelt `ModelRuntime`, das Backendmodule ueber `IBackendRuntimeResolver` aufloest und den serverseitigen Modellstatus verwaltet. Die Container- und OpenAI-Implementierungen liegen gemeinsam in `Esi.AI.Backend`; die Engine-Ausfuehrung erfolgt nicht in lokalen LLamaSharp-/OpenVINO-/vLLM-Python-Prozessen.

## Technologie

- SDK: `Microsoft.NET.Sdk`
- Target Framework: `net10.0`
- Projektpfad: `src/Esi.AI/Esi.AI.Core`
- Solution: `src/Esi.AI/Esi.AI.Studio.sln`
- Root-Namespace: `Esi.AI.Core`

## Build

```bash
dotnet restore src/Esi.AI/Esi.AI.Core/Esi.AI.Core.csproj
dotnet build src/Esi.AI/Esi.AI.Core/Esi.AI.Core.csproj
```

`Esi.AI.Core` enthaelt keine vLLM gRPC-Bridge oder engine-spezifischen Python-Abhaengigkeiten mehr. Containerparameter und OpenAI-API-Lifecycle werden vom zentralen Backend-Assembly verwaltet.

## Aktueller Stand

Die Runtime-Grenzen und gepackten Backendvarianten sind im [Backend-Assembly-Design](../backends/backend-assemblies.md) beschrieben.

## Naechste Integrationsschritte

1. Neue Inferenz-Engines als Module im zentralen Backend-Assembly integrieren.
2. Docker/API-Lifecycle und Parameterabbildung mit Fake-Container- und HTTP-Tests abdecken.
3. Echte Modell-Smoke-Tests gezielt auf geeigneter Hardware ausfuehren.
