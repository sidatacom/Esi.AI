# Full-Duplex Avatar Client Integration

## Request

Continue the approved plan with the typed SignalR client, microphone AudioWorklet, playback queue, and per-turn barge-in.

## Completed

- Added `IAudioChatClientService` and registered its WASM implementation.
- Added typed handlers for state, transcript, text, audio, playback-ready, cancellation, completion, and error events.
- Added the 16 kHz mono PCM16 microphone AudioWorklet with AEC/NS/AGC constraints and bounded 100 ms chunks.
- Converted the avatar page to Interactive WebAssembly without prerendering and removed direct conversation/browser-TTS behavior.
- Added persisted-chat/model selection and a server-owned audio session start.
- Added final-sequence acknowledgement so the server waits for the complete audio queue, not the first chunk.
- Replaced busy-audio rejection with queued microphone chunks and one-shot assistant-turn cancellation on visitor speech.
- Added generation-safe cancellation and neutral reset in the browser renderer.

## Verification

- Avatar client JS tests: 7/7 passed.
- Avatar backend PoC tests: 15/15 passed.
- Avatar runtime bundle build passed.
- Esi.AI Studio build passed through the active-session and port-7010 build gate.

## Remaining plan work

- Structured Whisper language detection and per-locale voice profiles.
- Generated-response language validation.
- Physical 26-locale Piper/GLB acceptance corpus and Raspberry Pi 5 benchmark.
