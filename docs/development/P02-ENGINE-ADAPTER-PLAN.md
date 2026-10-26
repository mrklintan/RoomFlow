# P02 — bounded engine and adapter plan

Current decision, 2026-10-26: [ADR 0008](../decisions/0008-private-openair-mf-engine.md)
selects the pinned OpenAir/MF buffered route conditionally for the user's personal/private use,
for new exact-source review. Windows compilation/graph evidence is accepted on1da9ccd; source
inspection supports the direct-pair contract below, not working stereo/runtime. No engine is
integrated or active. The original upstream/default controls and historical candidate findings
remain reference material. All five direct-pair conditions and scoped rights/evidence receipts
are binding in ADR0008. No external-delivery/root-license or activation choice is assumed.

| Area | Concrete source seam | Bounded next work and acceptance/blocker |
|---|---|---|
| Process ownership | OpenAir `openair-client` API exists; CLI/TUI is not the RoomFlow IPC contract | Implement a small versioned helper adapter using the approved sources. User-scoped named pipe, bounded messages, explicit Prepare/Start/Stop/Close, process ownership and sanitised errors. Capability defaults remain false until measured. Never scrape TUI output or accept arbitrary file playback commands. |
| HomePod stereo | Reviewed logical/stable-member model; upstream sessions and complete-frame fanout; pinned coordinated-member reference in ADR0008 | One logical direct pair, two separately authenticated sessions, identical stereo units/output positions on one physical presentation line, per-session encryption and preserved Home L/R roles. Prepare/register both before complete cross-member peer lists and pair success; exact common format, supported anchors/wire validation, strict partial-failure/security/control policy. All five ADR0008 conditions apply. Leader-only/TV-proxy routing and actual L/R are not inferred; STEREO-01 remains P03. |
| Authentication | `crates/pairing/src/normal.rs`, `transient.rs`, `client/src/lib.rs::pair_device` and pair-verify seam | Expose cancellable PIN/verification through IPC; scope credentials to stable IDs. Replace `client/src/pairings.rs`'s plaintext JSON/hex signing-seed persistence with RoomFlow DPAPI CurrentUser storage or an equally scoped protected helper store. Never log PIN/seeds. Verify real HomePod/Apple TV behavior; API presence is not authentication acceptance. |
| Windows system audio | `capture::SystemCapture::start_on` uses cpal WASAPI output-loopback; `AudioSource::fill` expects stereo interleaved i16 at 44100 Hz | Choose one capture owner under RoomFlow.WindowsAudio/adapter, pass format, endpoint identity, frame positions and bounded PCM through the agreed seam; support native-rate conversion. Do not expose WAV/tone as the v1 source. Validate real system capture/channel mapping after authorisation. The upstream name-substring endpoint selector is not a sufficient stable endpoint contract. |
| Local silence/recovery | Upstream optional `capture::handoff` changes devices/volume | Keep it disabled in the RoomFlow adapter until routing ownership, transactional journal, rollback and crash recovery are designed/tested under P04. A successful loopback capture is not evidence of a silent laptop. No routing/drivers are changed in P02. |
| Session policy | `client/src/lib.rs` derives `reconnect = live`; live silence can pause/resume streaming | Make reconnect explicitly false under RoomFlow policy, separate capture liveness from reconnect and from user Stop. Audit silence/pause transitions against continuous timing. Test cancellation and receiver loss without automatic repair/reconnection. |
| Runtime delay | `StreamCommand::SetOffset` changes offset then synchronously reanchors via SETRATEANCHORTIME; mailbox is `Mutex<Vec<StreamCommand>>` | Add bounded latest-target-per-logical-receiver commands, exact 0–1000 ms/5 ms validation and requested/applied/transition status. Move slow control work off the common audio pacing path. Preserve member channels and the shared timeline. TUI's ±500/10 ms control is not the RoomFlow contract. |
| Delay decrease and continuity | Current anchor setter does not establish continuous transitions; accepted planning model uses bounded per-logical common-history read trajectories and persistent encoding | Commit to the substantial fork in ADR0008, shared pair trajectory, latest-target bounded control and honest rendered/queued/heard state. Algorithm/license, numerical capacity/acceleration/transition-quality budgets need later qualification. No settling-time or quality compromise accepted. Actual 0→1000→0/rapid-target tests with no FLUSH, pause, restart, new session or intentional gap remain P05D; no P05D implementation/test is a new P02 prerequisite. |

Source anchors are pinned in the [matrix](P02-ENGINE-MATRIX.md). PCM and command/telemetry channels
must have explicit capacities and shutdown ownership. A single capture/common timeline feeds selected
logical receivers; discovery pause remains independent of RTSP/RTP/PTP/keepalive. No candidate may
auto-connect simply because it was discovered or because credentials exist.

airplay2-rs is a fallback research path requiring a Windows port of `airplay-audio/src/rtp.rs`:
the actual compiler reports E0433 (`std::os::unix`), E0425 (Unix libc constants/types), E0599
(`as_raw_fd`) and E0308 (Windows setsockopt pointer type), ten errors total. Use platform-specific
socket APIs/a supported socket abstraction, then compile with the same lock before claiming further
buildability. Fixing these errors would not prove there are no later errors, stereo or live delay.
Its deprecated transient-pairing warnings also need audit; do not select the deprecated Ed25519 path
instead of the source's recommended SRP flow. No port or motor implementation is included in P02.

The accepted minimum planning contract does not authorize its implementation/activation now.
Use ADR0008's scoped rights and stage disposition; native/helper qualification requires separate
accepted ownership/deadline design and explicit assignment before use. P03 needs fresh appropriate
local identity, then actual L/R, system-audio and repeated-cleanup acceptance; concrete audible
tests need readiness for that particular test. Under the new explicit continuation decision in
[ADR 0009](../decisions/0009-continue-p03-after-p02.md), complete all P02 gates and actual merge
before the conductor transitions to P03. The earlier mandatory pause/nighttime rule is superseded.
This P02 documentation revision does not implement or activate the adapter.
