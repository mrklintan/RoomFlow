# P03 nonactivating foundation

Base: merged P02 `88b98447b8602ced6c9e280d26689d3d3af1de0a`.
Stage entry: conductor handoff `P03-20261026T0730-conductor-stage-entry.md`.
Status: local implementation/design for independent review, not working HomePod audio.

[ADR0010](../decisions/0010-owned-helper-preuse-design.md) proposes the owned native-helper,
parent-enforced deadline and specific qualification sequence. The external canonical report
`P03-20261026T083123Z-4df0450-R01-re-review.md` accepts that scoped design at 4df0450;
it authorizes no execution. The subsequent inert package candidate needs its own pre-use review.
No helper/native/COM/MF/device/capture/audio execution is performed by this delivery.

`RoomFlow.AirPlay.Helper` contains a strict bounded pre-native inspection packet codec, shared
ownership reservation and single-use parent-side preflight seam. The initial submission used only
in-memory `IContainedHelperLease` implementations in tests. Inspection has no native permit or audio opcode;
it always terminates/reaps its lease. Timeout/cancel does not wait forever for an exchange
ignoring cancellation. Failed cleanup keeps ownership blocked until explicit reap succeeds.
The initial submission contained no real launcher, pipe stream framing or OS Job implementation.
The subsequent [inert containment candidate](P03-CONTAINMENT-PACKAGE.md) now supplies those
components for independent pre-use package review; actual OS kill/containment remains unproved.

`StereoPreparationBarrier` admits a complete current-generation pair only after both member
acknowledgements match authentication/encryption, full peer map, exact common 44.1k stereo AAC
profile, timeline and anchor-validation state. Partial failure invalidates the generation;
stale callbacks cannot satisfy or poison another generation. These are policy checks on
synthetic facts, not evidence of actual authentication, clocks, format support or L/R sound.

Existing app composition/unavailable engine and all runtime capability flags are unchanged.
The app does not create a helper or use these seams. The new inert console package only adds
project-reference lock entries; existing dependency locks/native patches remain unchanged.
Tests are marked/structured as synthetic checks and must not satisfy hardware acceptance.

Validation: locked restore, Release solution build/tests and nonactivating self-contained
publish checks under `tools/Validate.ps1 -SkipAppSmoke`. Do not run the app smoke or LAN/audio
test in this assignment. Exact commands/results and full source SHA are in the external coder
work note; this document intentionally contains no invented test totals or final-stage PASS.

Next: conductor routes exact source and the proposed design to independent review. Fix findings
locally; a final publication handoff follows only actual exact-source approval. Native/helper
qualification still needs accepted design and a subsequent specific assignment. P03 acceptance
remains real encrypted system-audio stereo, DPAPI, ten minutes and repeated cleanup.
