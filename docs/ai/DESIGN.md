# RoomFlow design and project brief
RoomFlow is Michael's private Windows 11 x64 app for sending Windows system audio to selected AirPlay receivers.
The first hardware target is the existing Vardagsrum / Högtalare Par HomePod left/right pair.
Preserve the stereo pair as one logical receiver and preserve its L/R channels and common timeline.
Then support multiple logical receivers, independent/master volume and per-receiver extra delay.
The laptop must be silent while streaming and recover routing on stop, failure and crash.
Ship the .NET runtime; app/code/new docs/commits/PRs are English, Michael's dialogue Swedish.
No autostart, automatic connection or automatic reconnection. Selection/start require user action.
Minimize to tray; closing the window exits. Discovery has an independent cancellation/lifetime.
Each scan stops after max60s; one spinner-stop/restart button; no automatic minimize or duplicate loops.
Delay: 0..1000ms in 5ms steps, live in both directions, no pause/FLUSH/restart/new session.

## Existing implementation
C#/.NET 10, WPF UI; Core contracts, Application orchestration, WindowsAudio capture/routing and AirPlay adapters.
Pinned OpenAir/Microsoft Media Foundation Rust path is the selected private engine route; do not substitute FDK/another CLI.
The real offline MF helper/supervisor compiles but actual codec qualification is still open.
Current application composition remains unavailable for end-to-end system-audio streaming; UI/build evidence is not hardware proof.
Owned native helper lifetime, exact identities, independent control and bounded PCM/backpressure precede activation.
Existing detailed design/contracts are referenced by each WP, never reread globally on every turn.

## Acceptance layers
Source/managed tests, package integrity, CI, native runtime, protocol/hardware and listening are separate facts.
Source approval is exact-SHA; a source change invalidates affected approval, not unrelated historical facts.
Native execution uses an exact reviewed package, frozen original oracle, fresh context and bounded assignment.
Unexpected native output stops the assigned batch; never change expected results or rerun to obtain PASS.
Particular audible-test readiness is Michael's decision and remains required when the exact test is runnable.
No public release, redistribution, new license choice or copied private music/evidence archive.

## Existing detailed references (open only if the WP needs them)
- ../contracts/REQUIREMENTS.md and ../contracts/STAGES.md: product/stage acceptance.
- ../decisions/0008-private-openair-mf-engine.md: pinned engine/provenance choice.
- ../decisions/0010-owned-helper-preuse-design.md: actual helper prerequisites and incomplete kernel intervals.
- ../testing/HARDWARE.md: receiver and listening evidence.
- adr/0011-project-workflow.md: new orchestration authority and transition.
