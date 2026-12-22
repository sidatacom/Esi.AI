# Structured tool calling

Esi.AI keeps `tools` and `tool_choice` as structured OpenAI-compatible request
data until the selected runtime adapter. A backend is responsible for applying
its model-native chat template and for parsing the model output back into
structured tool calls. Esi.AI does not inject a universal `# Tools` system
prompt.

| Backend | Tool definitions | Tool-choice handling | Output handling |
| --- | --- | --- | --- |
| OpenVINO | `ChatHistory.SetTools` | `none` removes the native tool context; a specific function narrows the tool list | OpenVINO response is parsed into OpenAI tool calls |
| vLLM | OpenAI-compatible container receives `tools` and `tool_choice`; the configured `tool_call_parser` must match the model | `--enable-auto-tool-choice` and the selected parser are applied at container startup | Structured `tool_calls` are returned in SSE deltas |
| Strata | OpenAI-compatible container receives `tools` and `tool_choice` | Upstream Strata handles its model-native tool format | Structured `tool_calls` are returned in SSE deltas |
| SGLang / dotLLM | Deferred; no active Studio runtime is registered | Not available in the current runtime gallery | Legacy persisted values are rejected rather than sent to an inactive engine |
| llama.cpp | OpenAI-compatible container receives `tools` and `tool_choice` | Depends on the model's supported tool template | Structured calls are preserved by the shared SSE adapter |

## Request lifecycle

1. The OpenAI-compatible controller validates and preserves the incoming
   messages, images, tools, and `tool_choice`.
2. The selected adapter maps those values to the runtime's native interface.
3. The selected engine applies its model-native chat template or parser.
4. The runtime parser returns structured calls. The controller emits them as
   `assistant.tool_calls` with `finish_reason: "tool_calls"`.

The model YAML `system_prompt` remains a normal system message. It may provide
instructions, but it is not the tool transport and must not be used as a
backend-independent replacement for `tools`.