# Full-Duplex Avatar Browser PoC

## Request

Continue the approved avatar implementation with the Three.js/AudioContext proof of concept.

## Plan

- [complete] Replace synthetic sine-wave mouth animation with 15 Oculus morph-channel discovery.
- [complete] Schedule WAV playback and viseme frames from `AudioContext.currentTime`.
- [complete] Add generation-aware synchronous cancellation and neutral reset.
- [complete] Add focused Node tests for frame interpolation, clock scheduling, and incomplete morph sets.
- [complete] Build the avatar runtime and run its JS tests.

## Constraints

- Keep SignalR as the only transport.
- Do not add runtime fallback animation.
- Keep the C# page integration unchanged until the browser runtime contract is verified.

## Summary

- Added strict Oculus-15 model discovery and fail-fast incomplete-morph handling.
- Added audio-clock interpolation, generation-stable playback, audio unlock, and synchronous stop/reset APIs.
- Replaced Rhubarb execution in the live AudioChat server path with Piper timing -> IPA mapping -> Oculus-15 frames.
- Added a checked-in Meshoptimizer license required by the existing bundled decoder build.
- Avatar JavaScript tests pass 6/6, backend PoC tests pass 12/12, and the integrated Studio build succeeds.
