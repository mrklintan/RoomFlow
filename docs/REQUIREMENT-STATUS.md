# RoomFlow requirement status - source29 checkpoint

This matrix records implementation and bounded evidence, not full acceptance.
Source19/20 adds daily-use settings/diagnostics/UI/docs over preserved source18.
Source21/22 adds explicit individual endpoint alternatives, non-overlap selection,
Start-integrated capability-based PIN and bounded preparation-clock diagnostics.
Source23 corrects explicit HTTP authentication framing and observed per-peer
PTP source-to-grandmaster binding; adds scalar pre-PIN and clock-traffic diagnosis.
Source24 fixes explicit Announce-binding freshness and current PIN-request
generation in scalar diagnostics; these corrections have pure lifecycle regressions.
Source25 corrects standard bounded HTTP response framing/status parsing, exports
scalar rejection categories and saves Normal/Maximized window mode across tray/exit.
Source26 supports only the established header-only HTTP200 PinStart trigger ACK,
retains strict challenge/proof framing, classifies managed target recheck failures,
and prevents retained pre-playback telemetry from claiming an active stopped room.
Sony25 user export proves PinStart200/no length/open connection timeout. The Right
speaker25 export proves qualified clock then UnsupportedReceiver, not its exact
changed input; new anonymous checkpoint/category diagnostics narrow that next test.
Source27 fixes pre-coordinator failure checkpoints and keeps the latest explicit
Start diagnosis through the actual view-model export path, without mixing older
coordinator frames/errors into a new authorization attempt.
Source28 fixes the loss of early preparation stages/exception causes before rooms
exist and preserves the last actual explicit pairing observation across a later
Start that reuses credentials. The new bounded native stage stream also survives
negative ACK, peer EOF and caller deadline in memory-protocol regressions. A failure
exports only allowed stage/outcome/ordinal/status/cause enums, never error text,
raw HRESULT, credentials, PIN, addresses or response bodies. Protocol/security gates
and receiver/codec/timing behavior are unchanged. User-facing PIN verification text
no longer highlights HTTP200 as if pairing succeeded; saved-authorization success
explicitly says playback has not started.
Source29 corrects the strict control reader's rejection of standard RTSP1.0
zero-body responses without Content-Length (RFC2326 §§4.4/12.14) and legal opaque
header values. Mandatory CSeq, AEAD/tag/counter/length/capacity checks stay intact;
HTTP control replies still require explicit length. Required SETUP plist fields
are unchanged. Typed preparation errors now include parsed protocol/framing/CSeq
presence for decisive receiver rejection reports. Sony28 export001806 proves
PeerSetup/InvalidFraming after stored auth, not a precise response variant or crash.
No real GUI/audio/network/DPAPI probe was performed during source25 through29 coding.
Source23 native changes bounded authentication HTTP framing and PTP packet
association/correction handling. HAP proof checks, fresh-three timing qualification,
anchor scheduling, codecs and media transports remain required and unchanged. Independent review and
exact package verification are required for each candidate.

Trusted user feedback for18/18b: ATV music was heard; room volume, master and live
delay worked; later normal Start/Stop mute/unmute worked. The earlier muted-laptop
report remains with unknown cause and was not reproduced in the later run. It is
not proven that its original baseline was already muted. This feedback is not a
fixed25%/one-Start/timing-meter/long-duration qualification. See canonical note
09-production18-user-feedback-acceptance.md, AD758C6C229BEEDF91B51AB129245390564ACCB12DA45A7BC7196FCD54750E89.

| Requirements | Implemented / relevant automated evidence | Actual evidence and remaining limits |
|---|---|---|
| PLAT-01, DIST-01 | Windows x64 .NET10 WPF; self-contained publish/runtime/native manifests | Prior local package ran for user; fresh candidate inspection required. Clean-machine test pending. |
| SRC-01/02 | Process-loopback system capture; own sender tree excluded; no source-file/app picker | Earlier bounded capture and user-heard ATV music. Exclusive/offload and full signal-fidelity qualification pending. |
| DISC-01/02 | mDNS/DNS-SD, service deduplication and stable identity; synthetic fixtures | Earlier inventory evidence; fresh rename identity and multi-interface behavior not fully hardware-qualified. |
| DISC-03/04 | Separate bounded60s discovery actor; tray pause/resume; deterministic lifetime tests | Real rapid tray/network lifecycle and all display environments pending. |
| PAIR-01, SEC-01 | Protected persistent credentials, verified encrypted persistent/session selection, strict denial handling; crypto/memory policy tests | User TV PIN and ATV playback feedback from earlier source. Source21 Start/PIN flow, visible PIN and Sony compatibility are not hardware-qualified. Other security modes and real DPAPI migration/crash scenarios pending. No secret/audio capture log/export. |
| STEREO-01, GROUP-01 | Logical advertised pair plus stable physical alternatives; atomic current catalog/non-overlap and stale-target gates; one encoder/timeline per logical selection; synthetic selection/native-wire tests | HomePod L/R not verified; user deferred HomePod attempts today. No stereo acceptance inferred from ATV. |
| MULTI-01/02, FAIL-01 | Multiple logical selections; bounded per-logical workers, common physical anchors, group loss isolation; fake fanout/status tests | Real multiroom synchronization, room-loss isolation and recovery pending. |
| VOL-01/02/03 | Requested/effective/confirmed values; independent/master controls; saved preview without auto-selection | User reported ATV controls working. No controlled fixed25% or multiroom-level acceptance. |
| DELAY-01/02/03/04 |0-1000/5ms, persistent encoder/history/crossfade; pure stereo/delay/cancel tests; source19 stable-ID local persistence | User ATV delay feedback. Quantified L/R/timing/transparency/rapid-change multiroom proof pending. |
| ROUTE-01/02 | Hardware-mute coverage, write-ahead journal, conditional restore and original-owner cleanup; fake endpoint tests | Independently accepted normal guarded-mute API baseline/cleanup; user later Start/Stop confirmation. Acoustic silence/all fault cases pending. Earlier anomaly retained, no invented cause. |
| ROUTE-03 | Original-process guardian and live UI witness; retained tasks/unknown ownership; fake fault races | Actual hard UI/engine/guardian death, simultaneous failure and unavailable RPC remain unproven. |
| LIFE-01/02/03/04 | Tray; explicit Start; serialized Stop/Close; bounded Exit; no autostart/connect/reconnect | Local user interaction/close observations only. Full rapid-control/tray/process/DPI matrix pending. |
| UX-01 | English labels, keyboard sliders, accessibility names; source19 text-encoding and truthful status corrections |100-200%DPI, screen-reader and complete rendered layouts pending. |
| OBS-01 | Source19/21 bounded typed-error ring and preparation-clock member scalars and manually saved scalar JSON; privacy/size/cancellation tests | Source20 user feedback confirms local diagnostics export and persisted settings; source23 setup/clock export remains source-tested only. Export is local and contains no raw identifiers, messages, keys or audio. |
| LIC-01 | Pinned inputs/notices; private-use scope and GPL OpenAir notices retained | Exact candidate audit required; no outside-recipient/public redistribution rights or release claimed. |
| QUAL-01 | Bounded queues and deterministic tests | Two-hour real playback and measured multiroom stability pending. |

Source30 removes the unknown-model clock bypass, validates the buffered/PTP
capability plan against authenticated info, and adds measured local-sender probe
readiness alongside unchanged fresh foreign-offset qualification. Pure packet,
role/binding,64-bit actual plist and producer→reader diagnostics tests cover the
source contract. Sony Anchor/HTTP400 and HomePod playback remain unqualified on
this new source; no receiver operation was performed during implementation.

Historical failed/consumed trials, refused calls and immutable old candidates are
preserved. Source review, package inspection, API state, user listening and final
hardware acceptance are different claims. No upload/CI/publication was performed.

Source33 adds the common advertised HomePod pair name and anonymous per-member
actual TX/raw RX/filter/probe-response observations, independent of the unchanged
clock qualification gates. Focused pure and memory-reader tests verify only those
source contracts. No HomePod pair playback, correct L/R, sync or other hardware
acceptance is claimed; a user-owned paired Start/export remains pending.

Source34 corrects a generally proven AirPlay extended-format ordinal parser defect
and retains explicit Start failure through successful Stop with current Ready and
cleanup state. Actual HomePod response/root cause and playback remain unverified;
source/build/package checks do not establish readiness, sound or L/R.

Source35 fixes activity-status-only preparation invalidation while preserving
other status/security/capability/identity/endpoint and conflicting-advertisement
guards. Source34 user evidence reached both foreign clocks qualified, then failed
the managed catalog guard before PCM/routing. No exact changed bit or acoustic
acceptance is inferred. No source35 receiver operation was performed here.

Source36 adds bounded anonymous guard-rejection property differences retained
through Stop/export. Guard/mask/native/transport/readiness behavior is unchanged.
Source35 user still failed AfterReceiverPrepare after both clocks qualified;
actual changed property/bit and HomePod sound/LR remain unverified. Source36 is
a required diagnostic checkpoint, not an assumed playback fix.

Source37 addresses coupled volume-induced fanout stalls and Stop/fresh-session
cleanup. Runtime RTSP control is isolated from PCM and all owned cleanup paths are
attempted/joined; remote ACK and local reaping are distinct facts. Source36 user
confirmed both pair members audible; separate multiroom flow counters exist, with
pair fault1 during a volume adjustment. No source37 hardware/LR/sync or earlier
clock-error root-cause acceptance follows from pure/memory tests.

Source38 corrects source37 reviewP2: completed runtime-watch faults are not replayed
as permanent cleanup ownership. A routing-failure/throwing-callback memory test
confirms first Stop cleanup permits direct fresh multiroom Start. Native37 control
and deadline code unchanged; no source38 hardware acceptance is claimed.

Source39 is a targeted Sony investigation checkpoint. Capture3 establishes early
PTP port-unreachable before encrypted SETUP, not the TV's later timing contract.
No clock, auth, routing, cleanup or wire-request policy is changed. Local bounded
XML response subsets and retained attempt directory references support the next
user-owned test; Sony compatibility remains unqualified. Source38 HomePod user
stability evidence is separate; source37 HOLD remains preserved.

Release 1.0.39: automatic negotiation investigation dumps are disabled. Manual
diagnostic export remains available. Version/icon/installer changes do not
establish Sony playback support or change the retained hardware results.
