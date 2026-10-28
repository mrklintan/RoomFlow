# ADR 0010 — owned helper and pre-use qualification design

## WP-002 instrumented-scope clarification

The current [retained-tree contract](../development/P03-WP002-RETAINED-TREE.md) implements
bounded root/descendant observation and instrumented post-creation, pre-resume and pre-permit
points. Literal kernel-during-creation and zero-parent-instruction intervals remain
INDETERMINATE. Job emptiness is measured only while the owner can query its private Job;
owner death produces retained-exit observations, not an invented final Job/resource receipt.
This clarification is not native/MF acceptance or permission to execute the held candidate.

Date: 2026-10-26. Status: PROPOSED FOR INDEPENDENT DESIGN REVIEW; not permission to execute.
Base: merged P02 `88b98447b8602ced6c9e280d26689d3d3af1de0a`.
Assignment: `P03-20261026T0730-conductor-stage-entry.md` in the external coordination handoffs.
Retains [ADR0008](0008-private-openair-mf-engine.md) and [ADR0009](0009-continue-p03-after-p02.md).

## Scope and authority

This first P03 delivery contains managed, nonactivating policy seams and in-memory tests.
It includes no process launcher, helper executable, COM/MF/PInvoke, named-pipe connection,
credential backend, device contact, system capture or application wiring. Existing unavailable
engine/pipeline and all capability flags remain unchanged. The tests are not native/hardware proof.

Independent acceptance of this design is required before a later, specifically assigned native
qualification implementation/execution. Each later implementation still receives exact-source
review before conductor publication/use. No code transplant, engine switch, root license choice
or public/external recipient is introduced. Final P03 needs its actual original hardware gates.

## Concrete future process owner and activation order

The future Windows adapter host owns one shared reservation gate and one lifetime actor. It
must reserve before process creation; no second helper while launching/running/terminating or
while cleanup is uncertain. Current `HelperOwnershipGate`/`HelperPreflightSession` model the
attached-lease policy only. Atomic launcher integration and pre-attachment failure handling are
not implemented or proven by those tests and must be reviewed with the later Windows host.

The proposed host sequence, all before COM/MF activation:

1. Validate explicit assignment mode, absolute stable runpath, exact executable SHA256/source
   provenance and same-user session. Do not resolve a helper from PATH/current directory. No
   activation at app startup or from discovering a receiver. Use an allowlisted environment;
   remove `OPENAIR_PLAINTEXT_AUDIO`, handoff/reconnect overrides and unapproved inherited handles.
   Secrets never appear in arguments, environment, log text or filenames.
2. Create unnamed Job with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, no breakaway flags, and parent-
   only noninheritable Job handle. Create user-restricted named-pipe server with current-user SID
   ACL and reject remote clients. Prepare all host cleanup state and arm the independent parent
   monotonic wall-clock timer BEFORE creating/resuming the child, never from inside MF.
3. Create only the verified helper using `STARTUPINFOEX` with `PROC_THREAD_ATTRIBUTE_JOB_LIST`
   naming the already configured kill-on-close Job, and
   `CREATE_SUSPENDED | EXTENDED_STARTUPINFO_PRESENT`. Job association must take effect AS PART OF
   process creation, before successful creation can expose a suspended child to parent code.
   Keep the parent-only noninheritable Job owner handle and attribute storage valid through
   creation. Use a SEPARATE `PROC_THREAD_ATTRIBUTE_HANDLE_LIST` for allowlisted inheritable IPC
   handles; never inherit/duplicate the Job owner handle into the helper or another process.
   Attribute setup, creation or containment failure is fail-closed: no uncontained
   create-then-`AssignProcessToJobObject` fallback, ordinary create retry or resume. This also
   applies if the host's existing Job/nesting constraints prevent the required creation-time
   association. Terminate/reap any created contained child on later pipe/timer/provenance failure.
   Hold ownership if exit cannot be established. A launch failure without a child may release
   its reservation only after the launch actor proves no owned process was created.
4. Resume into a small pre-native bootstrap. Bootstrap must not initialize COM/MF, load codec
   modules, start networking/capture or create children while awaiting a permit. Authenticate the
   pipe client by OS-reported client PID matching the retained process handle identity, current
   user/session and a fresh 128-bit session nonce. PID/nonce inside JSON alone is insufficient.
5. Exchange versioned Hello and nonactivating inspection. Verify exact build identity/pins and
   requested mode. Only after accepted design, current qualified source and specific conductor
   assignment may a separately reviewed future protocol add a native permit. Current protocol
   deliberately has no permit/activation/audio opcode, so inspection cannot authorize MF.
6. On permit, the child may run COM/MF on its owned worker thread. Parent deadline was already
   armed and cannot be extended by progress/heartbeats. Timeout, user cancel, lost parent pipe,
   malformed reply, child exit or any setup failure revoke the session and terminate the whole
   Job from the parent without waiting for cooperative child shutdown/native returns.

Creation-time association closes the proposed design's separate-assignment crash window: a
parent crash immediately after child creation must not leave an unassociated suspended orphan.
`CREATE_SUSPENDED` alone provides no lifetime ownership. On loss of the last parent-owned Job
handle, the contained child/tree is subject to kill-on-close even before parent continuation,
resume or native permit. This is the selected design based on documented semantics, not an
executed OS proof; later inert qualification must verify the actual failure windows below.

For the first future offline MF probe, propose a 20 s total wall-clock execution budget and
3 s parent reap budget. These bound a diagnostic probe, not streaming or a DSP settling-time
allowance. A runtime streaming owner needs separately assigned phase budgets before use.
An independent timer/owner path must remain runnable while the native worker or control pipe
is stuck. `WaitAsync`/cancelling a managed task does not kill a native process. The real launcher,
Job termination, parent-crash containment and scheduler tolerance must be qualified before any
native probe is relied upon. Do not use Job CPU-time limits as a wall-clock deadline.

After termination, wait on retained process identity AND confirm the Job has no active descendants;
drain bounded IPC tasks, close handles, then release ownership. Do not identify/reap by PID lookup
alone (PID reuse). An exit/kill error or expired reap budget marks cleanup blocked and retains the
slot; report a sanitized failure and allow only explicit reap retry, never parallel replacement or
autoreconnect. A successful inspection is also terminated/reaped; no inspected child is reused as
an implicitly authorized sender. A later launch always has a new generation and assignment.

Microsoft references: [Job objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects),
[process creation flags](https://learn.microsoft.com/en-us/windows/win32/procthread/process-creation-flags),
[creation-time Job/handle attributes](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute),
[named-pipe security](https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights).
The ownership/timeout values and admission policy above are RoomFlow design choices, not OS guarantees.

## Bounded IPC and immutable session identity

Two channels: bounded control and separately bounded binary PCM; no localhost TCP listener.
Control framing will be little-endian uint32 length plus exactly that many UTF-8 JSON bytes.
Reject length zero/>4096 BEFORE allocation/read, EOF mid-frame, invalid UTF-8, trailing payload,
depth>4, duplicate/unknown/missing fields and unknown version/opcodes. Limit concurrent requests
to one; at most one response per request, no unbounded unsolicited event queue. Cancellation is
owned by the session generation, not a caller that can suppress required cleanup.

Current pure packet codec implements the bounded JSON payload and strict five-field vocabulary:
`version`, `sessionId`, `requestId`, `processId`, `kind`. Requests use strictly increasing positive
IDs; replies must match immutable expected PID, nonce, request ID and exact response kind. No
network identity, raw diagnostic text or secret payload belongs in this inspection protocol.
`Hello`, `Inspect`, `Inspected` are the only current kinds. Length-prefix stream parsing, pipe
ACL/PID checks, actual backpressure and OS handle ownership are later implementation gates.

Future PCM transport: single capture owner; explicit format/endpoint generation, common sample
position, monotonically increasing frame sequence, exact payload length and discontinuity flags.
Propose <=64 KiB per frame and <=8 frames queued (reject incompatible negotiated blocks rather
than truncate). Never silently change sample type/endian/channel layout, drop an arbitrary block
or grow buffers. Overflow/sequence loss stops the affected transaction with explicit failure.
Those capacities need later measured capture/encoder load qualification; no capture exists here.
Keep control/cancel actors separate from pacing and slow encoding. No audio bytes in diagnostics.

## Offline MF qualification, before relying on the encoder

The pinned source remains OpenAir `f874469faf8228f4620abc3cfd3fecc19907bb0a`, MF research
`9446d2ce42680a39443c3876a56e3869f82e7019`; exact patch/lock/binding receipts remain ADR0008's.
No prototype binary is executed by this delivery. The future reviewed probe is a separate,
no-network/no-capture/no-audio-output mode; built artifacts remain local with source/input hashes.

Within the parent-owned deadline, qualify installed Windows encoder availability and exact media
type negotiation: 44,100 Hz, signed 16-bit little-endian interleaved L/R PCM; AAC-LC two-channel
raw payload (`MF_MT_AAC_PAYLOAD_TYPE=0`), one access unit per 1024 sample frames. Retrieve actual
negotiated input/output and AudioSpecificConfig; reject mismatched profile/rate/channels/framing.
Never relabel a 48 kHz/ADTS or different-profile payload as the selected 44.1 kHz transport.

Use deterministic synthetic PCM in the isolated probe, not private music: different low-amplitude
sequences on L/R, impulses and silence. This is qualification input only; v1 source remains system
audio. Exercise bounded ProcessInput/ProcessOutput, NOTACCEPTING/NEED_MORE_INPUT, chunk boundaries,
output allocation, timestamps, long-enough blocks to pass priming, drain/end-of-stream and repeated
create/stop cycles. Count access units and frame positions independently; preserve encoder state
across blocks. No busy loop or unbounded output queue, no flush as a substitute for continuation.

Decode output with the installed OS decoder inside the same owned offline scope; record decoder
identity/types and account for its own delay. Verify finite output, correct stereo/channel order,
duration/frame count, per-channel correlation and measured priming/tail alignment. Lossy PCM need
not equal input byte-for-byte. Measure alignment from the known signals, report missing/tail samples
and tolerance; do not assume fixed priming or remove samples independently per pair member.
Encoded metadata must distinguish input origin, encoded-output position and scheduled presentation.
No encode success/byte count alone is a decode, framing, timing or stereo PASS. Before executing,
the specific test package must contain numerical correlation/alignment acceptance bounds and
resource caps reviewed with its implementation; this ADR does not invent passing measurements.

Before any native MF activation, independently qualify parent timeout/containment using a small
reviewed inert helper mode: stuck bootstrap/control reply, cancellation ignored, crash, descendant
process, attribute/creation/containment failures, partial launch failure and cleanup timeout.
Fault-inject parent death DURING creation, immediately AFTER creation BEFORE parent continuation,
BEFORE resume and BEFORE native permit. Verify creation-time association and actual child/tree
exit, Job emptiness where the Job remains observable, and absence of any stale suspended or
parallel child. The fault harness must not retain another Job handle that would defeat last-
handle kill-on-close. Unsupported attributes, nesting/containment failure or invalid inheritance
must fail closed with no create-then-assign fallback. Those helpers are NOT run in this assignment.
These are future actual OS qualification cases; analytical traces and passing managed fakes below
do not close that prerequisite.

Primary format references: [Microsoft AAC encoder](https://learn.microsoft.com/en-us/windows/win32/medfound/aac-encoder),
[MFT processing](https://learn.microsoft.com/en-us/windows/win32/medfound/basic-mft-processing-model),
[Apple AAC priming explanation](https://developer.apple.com/documentation/quicktime-file-format/background_aac_encoding).

## Existing direct stereo pair: five conditions retained

1. Transaction: fresh correct stable members of the existing advertised pair; prepare and
   authenticate BOTH before pair-level success. A bounded initial barrier must hold all initial
   delivery until both are ready. If either fails, revoke the generation, clean both, report
   unavailable/degraded. Never accept standalone success or claim physically atomic network I/O.
2. Complete peers: register both sessions before constructing/updating bounded cross-member lists
   for both, then Start. One group timing owner; no visible-leader shortcut, name/order/igl/gid-
   suffix channel inference or Home regrouping. Actual wire peer mapping is pending implementation.
3. Common pipeline: one persistent full-stereo encode/content trajectory and identical complete
   access units/sample positions delivered to both; per-member encryption keys/nonces. Qualify the
   same exact 44.1k/type103/bit22 `0x400000`/1024/selector `0x16000000` profile for both. Explicit
   failure or separately reviewed true adaptation if unsupported; no per-member format fallback.
4. Anchors: validate supported timing fields/widths, RTSP status AND complete in-band response;
   same physical presentation line with per-peer clock translation. No blind field transplant,
   default-zero malformed-body success or assumption that observed reference fields are mandatory.
5. Security/control: common controller identity, distinct member records/session keys, DPAPI
   CurrentUser persistence keyed by stable member identity, explicit PIN cancellation/errors,
   bounded secret handling/zeroing, no plaintext/auth fallback, auto-connect or reconnect. One
   logical volume/delay/stop trajectory; no independent left/right offset. Existing Home roles
   govern channels. Actual L/R remains a test, not a consequence of an acknowledgement boolean.

The pure `StereoPreparationBarrier` checks two current-generation synthetic acknowledgements,
complete identical peers/common timeline/profile/authentication/encryption/validated-anchor flags.
It cannot authenticate a speaker, validate raw RTSP/plist, synchronize clocks or establish correct
wire audio. The real adapter must produce those acknowledgements only after checked operations,
and invalidate the barrier/stop both on later member loss. No actual sender or credential store
is implemented here. Future DPAPI backend must reject corrupt/wrong-user blobs without plaintext
fallback and atomically persist per-member entries; genuine DPAPI/cancel/reload tests remain open.

## Review and later gates

Meaningful managed checks here cover malformed/unbounded payloads; wrong version/opcode/session/
PID/request; a stuck cancellation-ignoring exchange; total deadline not reset by progress;
pre-cancel/explicit Stop cleanup; failed reaping quarantine/explicit retry/no owner overlap;
stale stereo generations, one-member readiness, mismatched profiles/peers and partial failure.

Independent design/source acceptance does not authorize native execution. Conductor must assign
the concrete OS containment test package, then codec qualification, then correct-target pair work
as applicable. Device use needs fresh local endpoints and existing stable-runpath/provenance/
firewall checks. Audible testing requires explicit readiness for the particular test, an exact
package/command, expected L/R result, conservative level and cancel/cleanup instructions.
No native probe or extra LAN scan is retroactively a P02 prerequisite.

P03 remains open until encrypted pairing/DPAPI, real Windows system audio to the existing pair,
correct L/R, >=10 minutes and repeated Start/Stop without abandoned sessions are independently
accepted. Routing P04, multiroom/volume P05, continuous 0–1000 ms/5 ms live delay P05D and later
tray/recovery/package gates remain. This design accepts no DSP quality/settling-time compromise.
