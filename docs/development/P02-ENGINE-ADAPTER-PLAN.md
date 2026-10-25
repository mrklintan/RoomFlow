# P02 — bounded engine and adapter plan

Date: 2026-10-25. OpenAir is the first **investigation candidate** because its pinned CLI compiled
for Windows. No production engine is selected. This is an implementation plan for later assigned
stages, not P03 code or proof of speaker support. The committed-lock compilation gate is now
evidenced by [run 40229298843](https://github.com/mrklintan/RoomFlow/actions/runs/40229298843)
on RoomFlow 460309fed875b3370efa53111cf7ab3874a193de. The
[license/codec resolution](P02-ENGINE-LICENSE-REVIEW.md#mandatory-fdk-and-existing-codec-paths),
actual stereo transport and adapter implementation remain entry gates. FDK cannot be removed by
an existing Cargo feature or runtime ALAC choice. A compile-only isolation probe is a proposed
follow-up, not an approved or functioning replacement for buffered multiroom/live delay.

| Area | Concrete source seam | Bounded next work and acceptance/blocker |
|---|---|---|
| Process ownership | OpenAir `openair-client` API exists; CLI/TUI is not the RoomFlow IPC contract | Implement a small versioned helper adapter using the approved sources. User-scoped named pipe, bounded messages, explicit Prepare/Start/Stop/Close, process ownership and sanitised errors. Capability defaults remain false until measured. Never scrape TUI output or accept arbitrary file playback commands. |
| HomePod stereo | RoomFlow already retains full group fields/member identities; OpenAir TXT/DeviceSet lacks verified tsid/pgid grouping | Carry the complete group/membership evidence into one logical selection. Establish whether a verified leader or coordinated member sessions preserve L/R; do not choose from names or send independent mono. Actual pair protocol traces and user-authorised L/R listening are missing: STEREO-01 is blocked until demonstrated. |
| Authentication | `crates/pairing/src/normal.rs`, `transient.rs`, `client/src/lib.rs::pair_device` and pair-verify seam | Expose cancellable PIN/verification through IPC; scope credentials to stable IDs. Replace `client/src/pairings.rs`'s plaintext JSON/hex signing-seed persistence with RoomFlow DPAPI CurrentUser storage or an equally scoped protected helper store. Never log PIN/seeds. Verify real HomePod/Apple TV behavior; API presence is not authentication acceptance. |
| Windows system audio | `capture::SystemCapture::start_on` uses cpal WASAPI output-loopback; `AudioSource::fill` expects stereo interleaved i16 at 44100 Hz | Choose one capture owner under RoomFlow.WindowsAudio/adapter, pass format, endpoint identity, frame positions and bounded PCM through the agreed seam; support native-rate conversion. Do not expose WAV/tone as the v1 source. Validate real system capture/channel mapping after authorisation. The upstream name-substring endpoint selector is not a sufficient stable endpoint contract. |
| Local silence/recovery | Upstream optional `capture::handoff` changes devices/volume | Keep it disabled in the RoomFlow adapter until routing ownership, transactional journal, rollback and crash recovery are designed/tested under P04. A successful loopback capture is not evidence of a silent laptop. No routing/drivers are changed in P02. |
| Session policy | `client/src/lib.rs` derives `reconnect = live`; live silence can pause/resume streaming | Make reconnect explicitly false under RoomFlow policy, separate capture liveness from reconnect and from user Stop. Audit silence/pause transitions against continuous timing. Test cancellation and receiver loss without automatic repair/reconnection. |
| Runtime delay | `StreamCommand::SetOffset` changes offset then synchronously reanchors via SETRATEANCHORTIME; mailbox is `Mutex<Vec<StreamCommand>>` | Add bounded latest-target-per-logical-receiver commands, exact 0–1000 ms/5 ms validation and requested/applied/transition status. Move slow control work off the common audio pacing path. Preserve member channels and the shared timeline. TUI's ±500/10 ms control is not the RoomFlow contract. |
| Delay decrease and continuity | Current reanchor path has no demonstrated smooth read-position/rate transition and no measured acoustic applied state | Prototype a bounded per-receiver transition compatible with the selected protocol: account for consumed/queued frames while preserving the common clock; analyse continuous interpolation/rate correction if needed. Cannot promise feasibility from the setter. Require 0→1000→0 and rapid-target signal/receiver tests with no FLUSH, new session, restart, pause or intentional gap. If this fails, record a concrete engine blocker or change candidate; do not weaken DELAY-02/03. |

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

Before P03 hardware activity: committed-lock Windows result, acceptable license/adapter scope,
fresh local target identity and explicit user readiness for pairing/listening. P03 acceptance still
requires actual L/R playback and independent final review. The latest user stop instruction requires
completed, independently final-approved P02 to be merged, then PAUSE BEFORE P03. No automatic
resume tomorrow or hardware activity without explicit readiness; see [ADR 0007](../decisions/0007-pause-before-p03.md).
