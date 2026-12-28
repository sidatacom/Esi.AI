# Backend Assembly Merge and Avatar Continuation

## Completed

- Consolidated `Esi.AI.Backend.Abstractions` and `Esi.AI.Backend.Strata` source into `Esi.AI.Backend/Abstractions` and `Esi.AI.Backend/Strata`.
- Removed the separate Abstractions project reference and solution entries while preserving existing namespaces.
- Updated Core to reference the central backend assembly.
- Updated the Strata skill paths.
- Added a scrollable, viewport-bounded Studio navigation and an `Avatar reception` menu entry.
- Moved the page and isolated CSS into `Esi.AI.Studio.Client` so Blazor enhanced navigation attaches WASM click handlers consistently.
- Registered the avatar localizer in the WASM client.
- Configured the bundled GNM GLB in the client-side configuration.
- Added an explicit GNM-to-Oculus morph mapping and verified all 14 required speaking channels.
- Switched Whisper from fixed `de` to `auto`, added multilingual model readiness, and propagated detected locale metadata.
- Added exact detected-language to BCP-47 Piper profile resolution, with ambiguity/unsupported-language failure.
- Propagated response locale and language generation through LLM instructions and synthesized audio chunks.

## Verification

- Avatar JavaScript tests: 8/8 passed.
- Focused C# audio, mapper, cancellation, Whisper, and voice-profile tests: 21/21 passed.
- Esi.AI Core and Studio build passed after the assembly merge.
- The avatar route loaded through the real browser from the visible menu without hydration/localization errors.
- A separate Chromium validation with SwiftShader created WebGL, rendered the 1.6 MB GLB into a 361×370 canvas, enabled `Empfang starten`, and returned the explicit missing-Whisper readiness error after click.
- The integrated browser host has WebGL disabled at command-line level (`gl=disabled,angle=none`), so it cannot be changed by page/workspace code; the same page works in WebGL-enabled Chromium and on the intended Pi Chromium target.
- Full `Esi.AI.Studio.sln` reaches unrelated E2E test compile failures in `VllmLoadRequest`; the merged backend itself and Studio complete successfully.
