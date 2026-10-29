# Dormant offline MF proof host

The separate `tools/offline-mf/RoomFlow.OfflineMf` .NET supervisor and
`tools/offline-mf/rust` helper compile a real Windows MF AAC encode/decode path.
They are not composed into RoomFlow.App. No capability flag is enabled. Building,
pure tests, file inspection and static package creation never execute either CLI.
This is not a sender, system capture, receiver connection or audio qualification.

## Inputs, provenance and default denial

The helper is GPL-3.0-only and reuses three approved OpenAir/MF source files at
research9446d2ce42680a39443c3876a56e3869f82e7019 over upstream
f874469faf8228f4620abc3cfd3fecc19907bb0a. Original Git blobs/SHA256 and the small
typed-HRESULT/decoder/session lifecycle extensions are recorded in rust/UPSTREAM-PROVENANCE.json;
original license/notices remain. No original private archive is copied. The new
Cargo.lock derives only existing registry versions/sources/checksums from the
approved MF lock; windows0.54.0, sha2 0.10.9 and thiserror1.0.69 are exact. No FDK
dependency or alternate backend exists. Compile guards reject missing MF, FDK
selection and non-Windows targets. No OS codec DLL is copied.

Both CLIs reject default/unknown arguments. A future explicit supervisor invocation
requires a fully pinned local package; file locks prevent payload substitution.
It reserves ownership and the shared cross-process execution lock. Before any child
creation, it durably writes an owner marker into that exclusively held lock file.
Only the same live scope can clear its marker after confirmed owned cleanup.
Exception, process death and Dispose leave quarantine intact across fresh CLI
invocations; both proof CLIs reject any nonempty marker, including partial writes.
There is no automatic reset or PID-based recovery. Recovery needs separate review. Creation uses
the original detached x64 profile and creation-time JOB_LIST/handle allowlist,
never create-then-assign. Returned process/thread handles are retained before
metadata queries; failures clean up only owned handles/Job. No PID cleanup or
rights expansion is introduced. Normal and failed paths retain ownership unless
root/tree exit, final cumulative accounting, I/O/reference/resource release and
the one cleanup clock are confirmed. Local observations are not independent
runtime qualification.

## Separate authority and bounded data

The new binary control vocabulary cannot parse or upgrade Inspect. OfflineMf is
a single-use permit bound to retained child PID/creation time, inherited parent
identity, generation, nonce, source, manifest, input hash/length, mode and original
QPC deadline/frequency. Parent authenticates both pipe peers by retained identity,
session and impersonated user SID. The helper first writes public fixed eight-byte
RFMF-C01/RFMF-D01 discriminators on control/data respectively. The parent reads and
validates BOTH before either peer/SID check, Hello admission or permit. No PCM or
permit is needed to make these client-originated reads possible. Helper checks pipe server PID and inherited
live parent identity/session. Stale, foreign, replayed, wrong-mode, malformed or
cancelled messages fail closed. Binding/nonces are not printed or saved raw.

The parent arms its independent watchdog before creation. Work is20s; first stop
starts exactly one3s reap budget and cannot reset it. A short graceful stop window
precedes owned Job termination. Control remains independent of PCM and synchronous
COM/MF. Cancellation cannot interrupt MF; parent termination/confirmed cleanup is
the hard containment mechanism, still requiring separately assigned actual proof.

PCM is deterministic low-amplitude synthetic stereo, not private music/capture.
Wire frames include a24-byte sequence/origin/format/length header and are at most
64KiB; payloads are multiples of4096 up to61440bytes, with at most8 frames/491520
input bytes. Sequence/origin/format/credit/length failures poison the queue.
Writes with uncertain acceptance are never retried. Helper validates the complete
input SHA256 before the first codec operation. Its control thread can observe Stop
while a codec call is blocked. Native work ends before Completed is sent.

## Real codec path and candidate numerical criteria

WP-003 adds the [schema2 three-lifecycle and held execution contract](P03-WP003-MF-EXECUTION.md)
and frozen `tools/offline-mf/probe-contract.json`. All three complete codec sessions
share the original20s work budget. Manifest v3 pins the exact synthetic input hash.
The published signal thresholds below are retained; actual native timestamp/frame
accounting and complete repeated lifecycle checks are additional pre-execution gates.

The retained encoder negotiates actual44100Hz stereo S16LE,160kbit/s AAC-LC raw
access units/1024frames and validates actual HEAAC/ASC metadata. The extension
retains/drains encoded tail units, configures the OS AAC decoder from the actual
encoder output media type and validates decoded S16LE stereo44100Hz. Bounds are
128 access units/8MiB encoded,1MiB decoded,64 pump steps per submission/drain.
Encoder/decoder errors retain their stage and raw HRESULT separately from cleanup.
The actual probe borrows a separate MF/COM session; decoder, encoder and media
objects drop before explicit checked MFShutdown. Success is returned only after
shutdown succeeds. Failure reports retain primary stage/HRESULT and independent
shutdownHresult together; a shutdown-only failure has stage PlatformShutdown.
Drop is a one-attempt fallback for unwinding, never a retry of checked shutdown.
COM uninitialization follows shutdown; parent Job cleanup remains independent.

Only measured counts, negotiated-type checks, correlations, lag and candidate
criteria are reported; AudioQualified remains false. Candidate thresholds are
same-channel correlation>=0.80, margin over opposite-channel correlation>=0.20,
L/R lag difference<=1frame, measured lag within+/-8192frames and decoded count
within input-8192 through input+16384. Search is bounded and scores are recomputed
over ALL overlapping samples at the final selected lag for both same-channel and
cross-channel scores. Coarse sampling is only a bounded search hint; refinement
also uses all samples. The overlap is the intersection of 0 <= i < inputFrames
and 0 <= i + lag < decodedFrames: start=max(0,-lag), end=min(inputFrames,
decodedFrames-lag), calculated with signed bounds before indexing. The same
interval determines support and every search/refinement/final score, including
shorter decoded output at negative lag. Minimum support remains max(1024,
min(inputFrames,decodedFrames)/2). Periodic 75-percent inversion cannot alias into a pass. These proposed probe criteria need independent review
before an actual assignment; no codec/priming PASS is inferred from compilation.

The codec/decoder mapping follows Microsoft's [AAC encoder](https://learn.microsoft.com/en-us/windows/win32/medfound/aac-encoder),
[AAC decoder](https://learn.microsoft.com/en-us/windows/win32/medfound/aac-decoder) and
[AAC media types](https://learn.microsoft.com/en-us/windows/win32/medfound/aac-media-types)
contracts. Runtime interoperability remains untested.

The [mf-r02 inert delta contract](P03-WP003-INERT-DELTA.md) defines ten
held affected-path cases and the real pinned35s observer. It adds no activation
authority. Old18-case scopes stay consumed; unchanged shared primitives confer
no actual acceptance on this different offline supervisor/helper.

## Static build and remaining gates

`tools/offline-mf/Build-Package.ps1 -ToolchainReceipt <approved local receipt>` uses
Rust1.99.1/MSVC and VSDevCmd in child-process environment only. It builds the helper,
runs inspected pure Rust library tests, checks the locked no-FDK graph, publishes
the .NET supervisor, inspects actual PE imports/encoder+decoder CLSIDs/source and
creates one immutable source-bound manifest/inventory under artifacts/run/offline-mf.
It never launches a product executable. A new package requires full independent
integrity/source review and a subsequent same-SHA handoff/current CI.

Before activation, retain ADR0010's remaining initialization/ownership/descendant/
parent-death/cleanup prerequisites, separately review this implementation and exact
probe criteria, then obtain a bounded no-network/no-capture/no-audio-output actual
assignment. Later system-capture/direct-pair implementation and particular audible
readiness remain separate. The20s diagnostic permit cannot become streaming authority.
