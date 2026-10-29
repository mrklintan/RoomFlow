# WP-003 offline MF implementation and held execution contract

This is a candidate for independent source/package review. Building runs only pure
Rust library and managed tests: neither CLI, MF/COM, native Job, TokenProof Capture,
system capture, networking nor speaker output. Generated `held-execution.json` has
`allowNativeExecution=false`; it reserves/consumes nothing and is not a dispatch.

## Numerical and lifecycle contract

`tools/offline-mf/probe-contract.json` freezes numerical/resource criteria. Manifest
v3 binds measurement schema2, three lifecycles and the exact synthetic input hash.
Input is491520bytes/122880 stereo frames: independent filtered deterministic L/R
sequences, silence and isolated low-amplitude opposite-channel impulses. No capture,
private music or signal payload is written to package/evidence.

Each cycle creates a new MTA/MF session, encoder and decoder, submits all input in
1024-frame blocks while preserving transform state, drains both, releases media
objects/transforms, and performs ONE checked MFShutdown before COM release. All
three ordered cycles must succeed. First failure stops repetition, retaining its
zero-based cycle, stage, primary HRESULT and independent shutdown HRESULT. Numerical
failures use stage Metrics and retain the complete bounded failedCycleMetrics object;
other failures require that field to be null. Exactly ONE checked shutdown runs
for the failed numerical cycle BEFORE repetition stops; subsequent sessions cannot
replace that original. Parent independently validates the failed-cycle fields and
recomputes the verdict; no success flag or label can replace measured evidence. No
cycle is retried/replaced. The same parent20s covers transport, all cycles and metrics.

Actual encoder input/output and decoder input/output types are queried/validated:
44100Hz/stereo/S16LE, raw AAC-LC/1024 framing,160kbit/s and actual canonical ASC1210.
No ADTS/48k/profile relabeling. Decoder input is the actual encoder output type.
One native encoder output sample is one access unit. Native timestamps/durations
must agree with cumulative rational frame positions within TWO100ns ticks; decoder
byte counts independently determine decoded frames. Missing timing, duplicate/
reordered/missing frames or invalid durations fail; no synthesized timing repair.

Published signal thresholds remain: same-channel correlation>=0.80; margin over
absolute opposite-channel correlation>=0.20; L/R lag difference<=1frame; lag within
[-8192,+8192]; decoded length within[input-8192,input+16384]. Final same/cross scores
use ALL overlapping samples with support>=max(1024,min(input,decoded)/2). Coarse
sampling is only a bounded search hint. Each cycle reports support, missing input,
unmatched output, lag, native time spans and encoder/decoder drain counts. Lag is
the combined codec path, not an assumed encoder-only priming constant. Unmatched
output includes prefix/tail; signed lag and lengths reproduce exact overlap bounds.
No per-channel trimming or independent L/R presentation offset is applied.

Timestamp/accounting/lifecycle checks strengthen the candidate because correlation
alone can conceal missing/reordered frames or one failed restart. These checks are
frozen BEFORE actual execution. Reports<=4096bytes; `audioQualified=false` always.

## Resource and failure contract

Retain creation-time JOB_LIST/handle allowlist, detached x64 console profile0x8040C,
current-user/remote-rejecting two-pipe authentication and single-use192-byte binding.
Control remains independent of PCM/MF. Work20s and ONE3s reap cannot reset. Separate
owner30s failsafe terminates its own process; private Job kill-on-close then applies.
The [mf-r02 inert delta and outer observer](P03-WP003-INERT-DELTA.md) implement
the held observer and affected prerequisite contracts; they remain unexecuted.
The separately reviewed outer observer must enforce35s, retain exact supervisor
identity/handle and record its exit. A launcher alone supplies neither authority nor
observation. No observer runs or receives execution authority in this phase.

Caps:2active Job processes/512MiB;8wire frames<=64KiB/491520input bytes;
64pump steps/submission or drain;16silent encoder submissions;8units/pull batch;
128units/8MiB encoded;1MiB decoded. Unknown acceptance poisons without resubmission.
No arbitrary PID cleanup, breakaway, rights expansion, retry or parallel replacement.
Only retained handles/Job are used. Final cumulative accounting must confirm the
one created helper and zero active members. Failed/unconfirmed cleanup retains the
ownership slot and durable cross-process marker, including after process death.

Success requires all metrics AND natural helper exit0 with no attempted forced
termination. Safe cleanup of a codec failure may release exclusion but cannot make
the run successful. Save original bounded measurements even when rejected. Keep
codec and cleanup failures separate. Supervisor evidence includes source/manifest,
retained child identity/binding digest, actual exit, baseline/creation/final accounting,
stop/reference/resource times and work/reap spans. No negative result is retried.

## Held ordinary-context execution package

`Build-Package.ps1 -ToolchainReceipt <approved receipt>` requires clean exact source
and refuses an existing source-bound payload. Use pinned Rust1.99.1/MSVC and original
Cargo.lock. Copy only locked crates/metadata into this checkout's ignored Cargo cache;
original toolchain/evidence is unchanged. Offline Cargo build/pure tests, .NET publish
and static PE/import/CLSID checks produce the package. Include GPL/provenance/lock,
.NET notices, frozen contract and these instructions. No compiled CLI is invoked.

The receipt pins source/payload/manifest/helper/supervisor/AirPlay DLL, contract,
held execution JSON and original toolchain receipt. Held arguments are an exact
array and source-bound original-evidence destination. They invoke the pinned observer for a FUTURE reviewed
35s dispatch; do not run any held command now. No authority/reservation/consumption
or TokenProof Capture occurs. Conductor must pin/review the actual outer runner and
dispatch, and directly verify an ordinary non-elevated terminal/context before use.

Next: fresh independent exact-source/package/numerical review; consolidated fixes;
conductor affected-prerequisite decision/publication/exact current CI; then ONE
separately reviewed offline dispatch. Preserve original launch/context/identity/exit,
codec and supervisor records at its immutable local destination. Independent actual
acceptance must reconcile all three cycles, native type/time checks, metrics, natural
exit and cleanup budgets. Unexpected result/timeout/failure: stop, preserve originals,
no retry/repair/reclassification. No self-approval or authority is provided here.

## Affected prerequisite analysis

WP-002 containment owner/observer/protocol/accounting source and its tests are
unchanged. Its18 accepted originals at a285d4acec09e5b7207f1c77ce6048bda1f23d9d remain
immutable consumed evidence of that exact package. CURRENT WP-003 records baseline
merge tree equality to accepted WP-002 source. This imports that bounded fact, not
raw logs or new native qualification.

This delivery changes the separate Rust MF helper/offline supervisor/CLI, package
reader, metrics and synthetic input, so its AirPlay assembly/package hashes change.
WP-002 acceptance does NOT automatically transfer to this different owner/helper,
including revised cleanup and new owner failsafe. Independent review/conductor must
decide affected new prerequisite evidence before any MF dispatch. Coder neither
resets18 scopes nor authorizes reruns. Literal kernel/zero-parent-instruction
intervals stay INDETERMINATE; no post-death Job/owner-resource receipt is fabricated.

Product capture/engine/stereo seams are unmodified and unavailable. Existing pair
remains one logical receiver/common stereo timeline. Offline acceptance cannot prove
Windows system-audio transfer, real speaker L/R or P03 completion. Later work follows
actual prerequisite acceptance and its own reviewed implementation/dispatch.


mf-r03 preserves all numerical thresholds/input and F1 first-failure semantics.
Its complete owner schema2, authenticated stop receipt, absolute independent outer
clock and HELD exact recovery sequence are in P03-WP003-INERT-DELTA.md. No codec
activation precedes affected inert actual acceptance and four independently accepted
recoveries. Missing original retained observer-exit evidence blocks recovery.

mf-r04 requires every qualifying owner LastPhase to equal its last retained
checkpoint phase; Codec must end at pre-permit. Null, empty, unknown and contradictory
phases cannot qualify. The terminal check adds no execution or recovery authority.
For this managed-only correction, invoke Build-Package.py with
`--reuse-reviewed-rust-tests-from 885ae4a90f7390db3905e5281f1cd446c79e9c4d`
and `--toolchain-receipt <approved receipt>` to avoid repeating unaffected Rust tests.
The builder checks ancestry and an unchanged Rust/probe/measurements tree, records
the reused source explicitly and still compiles a new source-bound helper/package.
This reuse is pure-test scope only, with no native qualification inherited.
