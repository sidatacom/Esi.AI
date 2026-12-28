# Full-Duplex Avatar PoC 1 and 2

## Request

Start the approved full-duplex avatar implementation with the C# backend proof of concept: define multilingual audio/phoneme/viseme contracts, parse and validate Piper timing data against WAV duration, and map normalized IPA phonemes to the Oculus-15 viseme set with coarticulation.

## Plan

- [complete] Add transport-independent audio language, phoneme timing, and viseme-frame DTOs.
- [complete] Add Piper timing JSON parsing and WAV sample-accurate validation.
- [complete] Add IPA normalization and Oculus-15 mapping with deterministic coarticulation.
- [complete] Add focused MSTest coverage for valid, boundary, and invalid timing/mapping cases.
- [complete] Build Esi.AI Studio and run the focused avatar backend tests in isolation.

## Constraints

- Keep current audio transport and avatar rendering behavior unchanged during the spike.
- No WebRTC, browser fallback, or alternate runtime implementation.
- Preserve unrelated worktree changes.

## Summary

- Added locale/language-generation and Oculus-15 frames to the additive SignalR audio chunk contract.
- Added parser/validator for Piper `start_ms`, `end_ms`, `duration_ms`, and WAV sample-rate/data coverage with one-sample tolerance.
- Added deterministic IPA/eSpeak normalization, explicit 15-channel mapping, diphthong weights, and anticipatory coarticulation.
- Added 12 focused tests; Studio builds with zero errors and the isolated PoC test run passes 12/12.

The repository's existing Studio test project still has an unrelated missing `Esi.AI.Copilot` project reference from the dirty worktree, so focused tests were run through an isolated session test project without changing that project.
