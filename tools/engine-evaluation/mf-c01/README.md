# MF-C01 — isolated buffered AAC type-check experiment

Status: PREPARED_FOR_LOCAL_SOURCE_REVIEW / ACTUAL_WINDOWS_BUILD_PENDING. No COM/MF activation,
candidate execution, Rust test execution, capture, device, network, pairing or audio is permitted.
This is outside RoomFlow runtime; no production engine or distribution clearance is selected.

## Binding conditions

This implements the five conditions in the independent MF proposal assessment dated
2026-10-25T21:50:44.5776621Z, APPROVED_FOR_BOUNDED_EXPERIMENT. That proposal verdict is not source
publication approval. A new exact-source review and subsequent coder final handoff remain required.

1. Separate research checkout/patch from exact OpenAir f874469faf8228f4620abc3cfd3fecc19907bb0a;
   preserve pristine upstream, LICENSE and previous ALAC/FDK experiment files. MF CLI/TUI start
   commands reject before activation. No initializer calls COM/MF; compiler-only operations remain.
2. `aac` is buffered protocol capability; `mf-aac` and `fdk-aac` are explicit exclusive backends.
   Neither/both selections fail compilation. MF is Windows-only; there is no fallback. Real buffered
   codec/RTP/client/TUI/fanout bodies compile with MF, while ALAC has AAC off and original stubs.
   Default FDK keeps256 kbit/s; MF prototype uses documented160 kbit/s,raw LC,44100/stereo/i16.
3. Assert-MfGraph requires all five buffered workspace inputs with aac+mf-aac and without fdk-aac,
   the exact Windows binding/features, retained source contracts and no reachable/log/native FDK.
   It does not weaken/reuse the AAC-rejecting ALAC acceptance rule. Original ALAC guard is unchanged.
4. One owned MTA worker with one queued request,4096-byte PCM blocks, at most8 separate64-KiB
   units per submission,64 pump steps,4 no-progress retries and16 input-only priming accepts.
   Submitted PCM, accepted PCM and compressed unit positions are separate. No resubmission after
   acceptance; NOTACCEPTING retains the identical input sample. Timeouts poison the interface.
5. New reviewed patch/blob/derived-lock/source receipts, three actual locked Windows builds and
   mode-specific metadata/tree/log/native-output/PE checks are required. No green actual result
   is written after a compile/graph/input/output failure. Nothing is run by this source preparation.

## Ownership, format and timing

The checksummed windows0.54.0 source archive matches the existing lock checksum; its MF/COM API
and license declaration were inspected without execution. [Binding receipt](windows-0.54.0-source-receipt.json)
records selected source hashes. No Windows encoder DLL is copied or redistributed. Missing OS
capability is an error; no codec-pack installation or FDK fallback exists.

Native owns transform references before platform/apartment guards, so its field destruction
releases COM objects before MFShutdown and CoUninitialize, including S_FALSE initialization.
Output sample/event references use an owning ManuallyDrop guard with one take/release; output
records are never bitwise-cloned. Allocation size/alignment flags are queried. Multiple buffers
of one sample may consolidate; distinct encoded samples never concatenate. Unknown output events,
format/stream changes,lazy-read dropping and unsupported layouts fail explicitly.

Input times use T(n)=floor(n*10,000,000/44,100), duration T(n+1024)-T(n), with checked conversion.
Negotiated header suffix/ASC is length checked; this prototype accepts only canonical raw LC/
44100/stereo/1024. MF-specific metadata is not put in payloads. Native output timestamps and
accepted-through counts are retained; audible priming remains None,not an invented0/2112 value.
The client fans out each unit using shared RTP/PTP and per-receiver encryption, advancing once
per unit. This type-check change does not validate real sample/clock/priming behavior.

No flush/reset/drain is introduced for volume/offset changes. Bounded drain exists only for Stop;
normal error/cancel paths release ownership. Synchronous native calls can still block. Frontend
response limits and cooperative cancellation DO NOT establish hard cleanup deadlines. A blocked
worker retains its objects; dropping the join handle does not kill it. **Before any activation**,
a separately accepted owned disposable helper with parent hard deadline is mandatory. This
compile-only source provides no activation probe and no claim of bounded native termination.

## Exact patch and lock inputs

[Manifest](research-manifest.json) binds original upstream, local research commit, patch SHA and
16 expected normalized Git blobs, including dated GPL research notices. The original license is
unchanged. [Derived lock provenance](OpenAir-mf.lock-provenance.json) records one deliberate change:
openair-audio-codec gains a dependency edge to already locked windows0.54.0. All286 packages and
registry versions/sources/checksums remain unchanged. The original OpenAir lock/provenance stay
byte-identical. The derived lock was prepared deterministically,not generated/accepted by Cargo;
actual --locked metadata/build verification is pending. No new encoder dependency was fetched.

## Hosted compile workflow and limits

[mf-c01.yml](../../../.github/workflows/mf-c01.yml) has a restricted stage-branch/path push trigger,
stage-ref guard,read-only permissions,pinned actions and three fresh isolated25-minute jobs:
mf(--no-default-features --features openair-cli/mf-aac), default aac(FDK positive), alac(AAC off).
Previous codec-isolation workflow/patch/guards are preserved. Source/blob/license/lock checks
precede official pinned Rust1.99.1 and runner MSVC. No local SDK/native tools were installed.

Invoke-MfCompile captures target-filtered metadata, selected normal/build tree, actual Release
compile, hashes/sizes of fresh compiler/native outputs and dumpbin PE imports. MF requires the
new MF graph/source gate; ALAC uses the old gate; AAC must really compile FDK. Both no-FDK modes
reject FDK build log entries/outputs. All require unchanged derived lock. It exports only logs,
JSON/text/lock and graph result summaries; never candidate/target binaries or fixture directories.

The CLI is deliberately inactive for MF; optimization may remove native imports and sender code
from the final executable. A successful build can establish compilation of retained source/types
and the selected feature graph,not full code retention,activation,complete linked SBOM or sender
functionality. Real activation,bitstream/ASC/priming/channel/timing checks and stop behavior require
a separate later synthetic-memory probe assignment AFTER the parent-hard-deadline design gate.
No device/capture/network/audio output belongs in such a probe. Hardware remains another gate.

LIC-01 stays BLOCKED: OS use/patents,GPL/helper/system-library applicability and distribution
obligations need accepted analysis. MF does not solve receiver delay decrease,HomePod L/R,
multiroom,no-reconnect/DPAPI lifecycle,routing or release. P02 final approval/P03 entry stay open.
Latest explicit continuation decision: finish all P02 gates and actual merge, then the conductor
transitions to P03 under [ADR 0009](../../../docs/decisions/0009-continue-p03-after-p02.md).
The former mandatory pause/nighttime restriction is superseded. Concrete audible tests still need
readiness for that particular test. This decision does not activate or extend this compile-only
experiment; native/helper qualification still requires its separately accepted design and assignment.

Primary references: [AAC encoder](https://learn.microsoft.com/en-us/windows/win32/medfound/aac-encoder),
[MFT pump](https://learn.microsoft.com/en-us/windows/win32/medfound/basic-mft-processing-model),
[AAC metadata](https://learn.microsoft.com/en-us/windows/win32/medfound/aac-media-types),
[COM/MF](https://learn.microsoft.com/en-us/windows/win32/medfound/media-foundation-and-com).
