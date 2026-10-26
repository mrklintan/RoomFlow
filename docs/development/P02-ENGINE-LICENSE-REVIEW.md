# P02 — bounded engine dependency and license review

Current disposition, 2026-10-26: [ADR 0008](../decisions/0008-private-openair-mf-engine.md)
records the actual conditional OpenAir/MF decision and LIC-01 incorporation/use analysis for
the user alone, personal/private use. It requires new exact-source review and final stage
assessment; no general legal clearance or runtime/hardware acceptance is claimed. Earlier
unresolved external-distribution analysis below remains historical reference, not a requirement
to buy rights, contact third parties or choose a public/root license for today's scope.

GPL-3.0-only source/modification terms and notices remain. No FDK-positive control or OS encoder
DLL is selected for packaging; no engine has been integrated/run. If another recipient is later
intended, reassess actual GPL/combined/helper/source, native/runtime and material OS/patent duties
before delivery. Possible MIT for own code (QuickPlay as the user's reference) does not make
OpenAir/GPL code or a covered combined delivery MIT. No root license is changed.

Accepted artifact-specific .NET10.0.13 evidence: core-runtime nupkg SHA256
`C66885D464697BE75676B4D1FBCA38B8806F3AF01D65D27205B3F06ADD094444` and desktop-runtime
`AF044758D6BC23ECA96B60C9CE13B38F211C3E736EEF9458DE3CADBBD3E20FF2` carry MIT metadata/license
text; core third-party notices are present. This qualifies the generic Windows product-license
page, not every future apphost/native package. Preserve accompanying terms; no signature or
final shipped-file audit is claimed. Exact review IDs/hashes and private-use disposition are
in ADR0008; no fee/contact/professional-opinion requirement is established by those reviews.

## Historical exact-input and lock audit

[Bootstrap run 40226348957](https://github.com/mrklintan/RoomFlow/actions/runs/40226348957) built
pinned sources on RoomFlow `ff52899f4a796b734d9e5d60f6fe2e4f538eaf1d`. The original
[OpenAir lock provenance](../../tools/engine-evaluation/OpenAir.lock-provenance.json) remains
unchanged so the subsequent evaluation's recorded provenance hash remains reproducible.

[Committed-lock run 40229298843](https://github.com/mrklintan/RoomFlow/actions/runs/40229298843)
used RoomFlow `460309fed875b3370efa53111cf7ab3874a193de`, Rust 1.99.1 and
`cargo build --locked --release --target x86_64-pc-windows-msvc --package openair-cli`.
OpenAir `f874469faf8228f4620abc3cfd3fecc19907bb0a` recorded metadata/build=0/0 at
20:13:22.0153067Z, `lockOrigin=RoomFlow pinned`, `lockUnchangedAfterBuild=true`,
`pinnedLockProvenanceSha256=6C2B6D691B99F9DC9C2460D078D3B6C4F07D3F6D96343E0CD85D29F68759FA23`.
Its lock is byte-identical to the committed 66,998-byte lock and bootstrap artifact, SHA-256
`7566E5501E5BF24E892CA6A1F00F198A5DE3ED5AE2BC8B5FB4783BD5D75D4F86`.
Thus the build-with-committed-lock evidence gap is closed for this source/configuration.

The [locked-run audit receipt](P02-ENGINE-LOCKED-RUN.json) records original artifact hashes.
The lock has 286 packages: 13 workspace packages and 273 crates.io entries with checksums,
unique package keys and resolvable dependency references. All name/version/source tuples match
the captured metadata and every metadata package declares a license. The metadata graph includes
platform/development dependencies; it is not a target-filtered or linked-binary SBOM.

airplay2-rs `f824007798f71605307384829800273a4dbbcee2` again recorded metadata/build=0/101
at 20:12:49.4631512Z, with unchanged upstream lock
`C0C38719DB55529A3E7EB1C9D961022437BED8DC2D646C2DCB073E2831E20F9E`.
The ten Unix socket API/type errors remain in airplay-audio/src/rtp.rs. Its 405-package lock
contains 394 registry and 11 workspace entries; metadata covers 362 packages. The 43 lock-only
entries were not assigned licenses from missing metadata. Both candidate results explicitly say
`binaryExecuted=false`. Build tools ran; the candidate programs did not.

Windows CI [40229304408](https://github.com/mrklintan/RoomFlow/actions/runs/40229304408) and
[40229298783](https://github.com/mrklintan/RoomFlow/actions/runs/40229298783) succeeded on that
exact RoomFlow SHA. Neither those runs nor the previous source approval approve subsequent
documentation/source revisions; renewed independent review, subsequent final handoff and
current-head CI remain required.

## Concrete license findings

| Component | Observed evidence | Remaining gate |
|---|---|---|
| OpenAir workspace | Pinned Cargo.toml declares GPL-3.0-only; LICENSE contains GPLv3 | Document the intended helper/combined distribution, corresponding source/build instructions, notices and compatible dependency choices. A separate process does not itself settle the obligations. |
| airplay2-rs workspace | GPL-3.0-or-later declared; Windows build fails | Porting is unresolved and this build also compiles fdk-aac 0.6.0 / fdk-aac-sys 0.5.0; changing candidate is not an established FDK remedy. |
| OpenAir fdk-aac 0.8.0 → fdk-aac-sys 0.5.0 | MIT metadata covers Rust bindings; the sys archive embeds separately licensed native FDK sources and a NOTICE | Resolve GPL-3.0-only compatibility, native source/notice delivery and applicable patent permissions before incorporation or packaging. |
| Other native/transitive dependencies | Metadata declares MIT/Apache alternatives, BSD/ISC/Zlib and Unicode terms; non-Windows entries also occur | Produce a target/features/linked-output inventory, select permitted alternatives and preserve license/NOTICE texts; review MSVC runtime/native redistribution. |

The checksum-verified [fdk-aac-sys 0.5.0 source archive](https://static.crates.io/crates/fdk-aac-sys/fdk-aac-sys-0.5.0.crate)
has SHA-256 `24516D2611506D5CB1833555ADC75F6BAF9FE2706B9C13E6FC33A6B22C51CA83`.
Its `aac/NOTICE` hash is `95EC80DA40B4AF12AD4C4F3158C9CFB80F2479F3246E4260CB600827CC8C7836`;
`build.rs` hash is `C0A1D406C37C4BF4F67CE0DB067402F83B811A105AA6F68FC54320695F10B19B`.
The notice has source/notice conditions, restrictions concerning copyright license fees and
modified versions, and explicitly does not grant patent rights. It conditions use on appropriate
patent authorization. These clauses must be assessed alongside the pinned GPLv3 terms; no
compatibility or patent determination is made here. The moving
[upstream FDK notice](https://github.com/mstorsjo/fdk-aac/blob/master/NOTICE) is context only;
the exact archive bytes are the version-specific evidence.

## Mandatory FDK and existing codec paths

The following findings refer only to OpenAir `f874469faf8228f4620abc3cfd3fecc19907bb0a`.

1. The normal, non-optional dependency chain is openair-cli → openair-client →
   openair-audio-codec → fdk-aac 0.8.0 → fdk-aac-sys 0.5.0. openair-audio-rtp also depends
   on openair-audio-codec. None of these manifests exposes a codec feature or marks these edges
   optional/target-specific. Captured metadata agrees. See the pinned
   [CLI](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/apps/cli/Cargo.toml),
   [client](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/client/Cargo.toml),
   [RTP](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/audio-rtp/Cargo.toml) and
   [codec manifests](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/audio-codec/Cargo.toml).
2. The checksum-verified [fdk-aac 0.8.0 archive](https://static.crates.io/crates/fdk-aac/fdk-aac-0.8.0.crate),
   SHA-256 `7BB67E142688083CB9AFB63F2424203FC98C4E7AFB494BF912B60B55513B177E`, confirms the
   unconditional sys dependency. Sys `build.rs:191–217` unconditionally passes vendored C/C++
   sources to cc, compiles the native library and emits its link directive. The locked OpenAir
   build log explicitly compiles sys 0.5.0 (line 75), binding 0.8.0 (141), codec (142) and CLI
   (185), then finishes release compilation (186). This is observed build inclusion, not a
   claim that an independent final binary/link-map audit has been completed.
3. [codec/lib.rs:63–145](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/audio-codec/src/lib.rs#L63)
   implements an uncompressed ALAC frame writer from stereo i16 input. In the same unconditional
   module AacEncoder wraps FDK, configured for raw AAC-LC, stereo 44100 Hz, 256 kbps and
   1024 samples/channel. ALAC frames carrying PCM samples are still ALAC, not a raw PCM sender.
4. [client/lib.rs:362–480](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/client/src/lib.rs#L362)
   sets up realtime ALAC for one target. The CLI's
   [dispatch at 1296–1324](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/apps/cli/src/main.rs#L1296)
   sends multiple targets or --buffered into the AAC multiroom path. That path negotiates
   AacBuffered at client/lib.rs:1522, creates AacEncoder at 1652 and encodes at 1943. Its
   per-receiver SetOffset handler is in this buffered path (1321–1339). Runtime ALAC choice
   therefore neither removes the build dependency nor preserves the existing buffered
   multiroom/offset architecture by itself. No real HomePod L/R path is verified for either mode.
5. [rtsp/stream.rs:37–44,239–266](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/rtsp/src/stream.rs#L37)
   contains PcmRealtime and its SETUP dictionary (type96, ct1, audioFormat0x800). A source search
   finds no client/CLI call selecting it: this is a negotiation seam, not a wired/tested PCM
   sending pipeline. Relabelling buffered AAC packets as PCM/ALAC is not a remedy.

**Inference from these manifests and code:** FDK is mandatory in the evaluated upstream Windows
CLI/client build. No supported existing codec feature disables it. --no-default-features cannot
remove a non-optional dependency; see [Cargo's optional dependency semantics](https://doc.rust-lang.org/stable/cargo/reference/features.html#optional-dependencies).
Changing a runtime flag or relying on link-time dead-code removal is not evidence of an FDK-free
build/distribution. No feature-off build was run or claimed in this investigation.

## Smallest bounded follow-up and actual user decisions

The smallest useful technical probe is a separately assigned **compile-only codec isolation**
change in a pinned research fork: make the FDK dependency optional, gate all AAC types/imports,
buffered functions and CLI/TUI call sites (including the RTP → codec edge), then expose an
explicit ALAC-only helper configuration. Preserve the upstream license and change notices.
Verify a new locked Windows build, target/feature dependency tree and native output inventory
contain no FDK; disabling AAC must fail explicitly if its buffered path is requested. A new
pin/lock/review is required. The concrete compile-only patch below is uncompiled and supplies no multiroom/live-delay
solution, and does not make remaining GPL/native obligations disappear.

| Follow-up route | Concrete work still needed | User decision, if it becomes actionable |
|---|---|---|
| FDK-free realtime ALAC/PCM research fork | Prove dependency removal first; implement any missing transport, common timing, logical stereo, bounded live-offset transitions and receiver compatibility. PCM needs a sender, not only SETUP. | Conductor may present a bounded research scope/time tradeoff after review. Existing stereo/multiroom/delay requirements remain binding. |
| Preserve buffered AAC architecture with another encoder | Select and audit an actual compatible encoder/backend, raw AAC-LC framing/priming, timing, Windows build and distribution rights; retest receivers and continuity. No replacement is selected or proven here. | Approve concrete distribution terms/cost or licensing procurement if required, after evidence is available. |
| Retain native FDK | Obtain a documented resolution for GPL/FDK compatibility, notices/source delivery and any required patent authorization, plus a native redistribution inventory. | Accept the proposed GPL/helper distribution model and any cost/rights process if appropriate. User consent cannot create missing third-party rights. |

Technical source checks and documentation need no new user decision. There is no basis yet for
a forced binary choice or a request to waive LIC-01. Any actual terms/cost/scope decision goes
through the conductor; no rights holder has been contacted and no purchase has been made.

## Current compile-only follow-up

The original two-mode [isolation experiment](../../tools/engine-evaluation/fdk-isolation/README.md)
has independent bounded compile-only acceptance on98dad781d50ff10d3ea88ce7ee51c6c0b3345955:
[run40235143442](https://github.com/mrklintan/RoomFlow/actions/runs/40235143442) compiled ALAC
without active FDK and default AAC with FDK, using the unchanged original lock. No candidate ran.
It is a disabled CLI, not accepted sender functionality or LIC-01 resolution. That historical
acceptance does not approve the new MF-C01 patch or its actual graph/native behavior.

The separately assigned [MF-C01 compile-only backend](../../tools/engine-evaluation/mf-c01/README.md)
retains real buffered/fanout source with an exclusive MF encoder and the original FDK256-kbit
control, using documented MF160-kbit format and already locked windows0.54.0. Its new derived
research lock adds one workspace edge, no registry versions. Source and binding receipts are
prepared. Actual MF/AAC/ALAC compilation is now independently accepted for RoomFlow
1da9ccd09acc9eb1eded2b7350b85f4c74097669 in run40243688946 (metadata/build0/0 each, unchanged
derived lock; MF buffered/MF enabled, no FDK in examined active graph/tree/build inventory).
Activation/framing/priming remain NOT_RUN. No OS DLL is redistributed. Native activation needs
a separately accepted owned-helper/parent-hard-deadline design and explicit assignment.
All five conditions of the accepted bounded proposal are mapped in the experiment README.

## Current acceptance and later gates

The actual scoped motor/adapter/LIC-01 decision is ADR0008, for independent review of this
new source revision. Earlier planning blockers are not runtime prerequisites invented for P02:
the accepted stereo contract closes B-STEREO for planning only; delay planning is sufficient;
the minimum adapter contract is accepted; codec activation is not automatically required in P02.
No old source approval or prior CI approves the new documentation head. Final P02 still needs
its independent gate decision and ordinary conductor publication/current-CI/merge sequence.

Before relying on MF at runtime, separately accept the native-helper/deadline design and the
specific pre-use qualification assignment. Actual framing/priming/channels/backpressure/cleanup
are unproved. P03 retains fresh appropriate local targets, encrypted/DPAPI system-audio L/R,
ten-minute playback and repeated cleanup, with explicit readiness for each concrete audible test.
Routing, multiroom, continuous 0–1000–0ms delay and final package acceptance remain in their
assigned stages. The new explicit user continuation in
[ADR 0009](../decisions/0009-continue-p03-after-p02.md) supersedes the former pause/nighttime rule:
complete all P02 gates and actual merge, then the conductor transitions to P03. This documentation
revision itself does not activate native/helper, pairing, capture or playback.
