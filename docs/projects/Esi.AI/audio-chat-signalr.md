# Esi.AI Studio Audio Chat

The audio-chat API is exposed through the existing SignalR hub at `/hubs/data`. The terminal owns microphone capture, playback, and avatar rendering. Studio owns VAD, Whisper transcription, chat generation, and Piper synthesis.

## Runtime configuration

Configure these environment variables for the Studio host:

```text
AudioChat__WhisperExecutablePath=/path/to/whisper-cli
AudioChat__WhisperModelPath=/path/to/ggml-large-v3-turbo.bin
AudioChat__PiperExecutablePath=/path/to/piper
AudioChat__PiperModelPath=/path/to/de_DE-thorsten-medium.onnx
AudioChat__DefaultLocale=de-DE
```

`whisper-cli` must be built with Vulkan support to use a supported NVIDIA or Intel GPU. Piper runs as a local CPU process. Studio does not download either executable or model; `AudioChat_Readiness` reports missing configuration before a session starts.

Current production viseme generation uses timing emitted by the same Piper/VITS run that produces the WAV. Piper must support `--output-timing`; the Studio adapter validates cumulative phoneme timing against WAV sample duration, normalizes IPA markers, and emits 15 Oculus viseme weights with coarticulation. Rhubarb remains a diagnostic-only comparison tool and is not in the production audio path.

The selected Piper executable must support phoneme timing output. A voice model that synthesizes WAV but cannot emit timing is not ready for the avatar path. The flat `PiperModelPath` remains the explicit profile for `DefaultLocale`. Multiple locales can be configured through `AudioChat:PiperVoices`, keyed by BCP 47 locale; each entry supplies `ModelPath`, `VoiceProfileId`, `ModelChecksum`, `PhonemeAlphabet`, and `MappingVersion`. If Whisper detects a language without one exact profile, audio chat reports an error and does not switch to the default voice.

## Terminal protocol

1. Invoke `AudioChat_Readiness`; start only when `isReady` is `true`.
2. Invoke `AudioChat_Start` with `chatId`, `modelPath`, `backend`, and optional `backendVariantId`. The reply gives a `sessionId`, `sampleRate` (16000), input format (`pcm_s16le_mono`), and the maximum accepted chunk size.
3. While the radar is enabled, invoke `AudioChat_AudioChunk` with the `sessionId` and a `pcm16Mono` byte array. Send signed little-endian PCM16, mono, 16 kHz audio in short chunks (about 100 ms).
4. Handle `AudioChat_State`, `AudioChat_Transcript`, `AudioChat_Text`, `AudioChat_AudioChunk`, `AudioChat_PlaybackReady`, `AudioChat_TurnCancelled`, `AudioChat_TurnCompleted`, and `AudioChat_Error`. Microphone chunks remain accepted while the assistant speaks; sustained visitor speech cancels the active assistant turn. Synthesized chunks are WAV audio, emitted per sentence. Each audio event includes `audioDurationMilliseconds` and 15-channel `visemeFrames`; legacy `visemeCues` remains additive for older consumers.
5. After all queued chunks for a turn have finished playing, invoke `AudioChat_PlaybackCompleted(sessionId, turnId)`. This lets the server resume listening only after playback, reducing speaker-to-microphone feedback.
6. Invoke `AudioChat_Stop(sessionId)` when the radar is disabled. The server flushes the final detected utterance before stopping.

States are `listening`, `transcribing`, `responding`, `speaking`, `awaiting-playback`, and `stopped`. Input remains live while the assistant speaks. Visitor activity can cancel the active generation; clients must stop playback and ignore chunks for a cancelled turn.

Whisper runs with `-l auto` and must be configured with a multilingual model. `AudioChat_Transcript` includes the detected ISO language and an optional language probability. English-only `.en` models are rejected by readiness because automatic language switching requires a multilingual model.

Audio is kept in memory during VAD and chat orchestration. Whisper's temporary WAV and transcript files are removed after each transcription.

Audio-runtime and SignalR failures are logged and reported through `AudioChat_Error` without stopping Studio. Backend inference failures continue to use Studio's existing fatal inference-failure handling.

## Viseme cue contract

Studio emits one atomic `AudioChat_AudioChunk` containing the WAV bytes and 15-channel `visemeFrames`. Both are derived from the same Piper/VITS synthesis call. If timing, WAV duration, or phoneme mapping is invalid, Studio reports `AudioChat_Error` and does not send a success-shaped audio chunk.

`audioDurationMilliseconds` is the WAV duration rounded up to the nearest millisecond. Each `visemeFrame` has:

- `offsetMilliseconds`: start offset from the beginning of this specific WAV chunk.
- `durationMilliseconds`: interval length; its end is offset plus duration.
- `weights`: exactly 15 normalized weights in Oculus channel order: silence, PP, FF, TH, DD, kk, CH, SS, nn, RR, aa, E, I, O, U.

Cues are ordered, non-overlapping intervals whose bounds are validated against the WAV duration. The terminal schedules them against `AudioContext.currentTime` for the decoded WAV, keyed by `sessionId`, `turnId`, and `sequence`; it never uses SignalR arrival time or the server clock. When playback stops or a turn/session ends, the client returns all GLB morphs to neutral. Legacy `visemeCues` remains nullable for older consumers.

The avatar renderer accepts the canonical Oculus names or the explicit GNM alias set for the bundled model. Missing required channels are a configuration error, not an energy/jaw fallback.

## Avatar body-pose invariant

Avatar body poses must come from assets already embedded in and validated for the loaded GLB. The renderer must not replace or invent shoulder, clavicle, upper-arm, forearm, hand, spine, neck, or head rotations with hand-tuned Euler offsets or with values from a different rig. This includes poses documented for Mixamo, Ready Player Me, or other skeletons: their local axes and bind rotations are not directly compatible with Rocketbox Bip01.

For a Rocketbox model, a body animation is permitted only when the animation tracks are present in the same GLB and every target has been matched and validated against that GLB's skeleton. The bundled female and male Rocketbox models contain their matching native `idle` clip; the renderer selects that embedded clip by name, duration, and non-empty tracks. Models without a valid embedded idle clip remain in their bind pose. Facial morphs, lip sync, and audio playback continue independently.
