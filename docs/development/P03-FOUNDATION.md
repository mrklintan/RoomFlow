# P03 nonactivating foundation

Base: merged P02 `88b98447b8602ced6c9e280d26689d3d3af1de0a`.
Stage entry: conductor handoff `P03-20261026T0730-conductor-stage-entry.md`.
Status: local implementation/design for independent review, not working HomePod audio.

[ADR0010](../decisions/0010-owned-helper-preuse-design.md) proposes the owned native-helper,
parent-enforced deadline and specific qualification sequence. It is not independently accepted
yet. No helper/native/COM/MF/device/capture/audio execution is included in this first assignment.

`RoomFlow.AirPlay.Helper` contains a strict bounded pre-native inspection packet codec, shared
ownership reservation and single-use parent-side preflight seam. `IContainedHelperLease` has
only in-memory implementations in tests. Inspection has no native permit or audio opcode;
it always terminates/reaps its lease. Timeout/cancel does not wait forever for an exchange
ignoring cancellation. Failed cleanup keeps ownership blocked until explicit reap succeeds.
There is no real launcher, pipe stream framing, OS Job implementation or actual kill proof.

`StereoPreparationBarrier` admits a complete current-generation pair only after both member
acknowledgements match authentication/encryption, full peer map, exact common 44.1k stereo AAC
profile, timeline and anchor-validation state. Partial failure invalidates the generation;
stale callbacks cannot satisfy or poison another generation. These are policy checks on
synthetic facts, not evidence of actual authentication, clocks, format support or L/R sound.

Existing app composition/unavailable engine and all runtime capability flags are unchanged.
No production path creates a helper or uses these seams. No dependency/lock/native patch change.
Tests are marked/structured as synthetic checks and must not satisfy hardware acceptance.

Validation: locked restore, Release solution build/tests and nonactivating self-contained
publish checks under `tools/Validate.ps1 -SkipAppSmoke`. Do not run the app smoke or LAN/audio
test in this assignment. Exact commands/results and full source SHA are in the external coder
work note; this document intentionally contains no invented test totals or final-stage PASS.

Next: conductor routes exact source and the proposed design to independent review. Fix findings
locally; a final publication handoff follows only actual exact-source approval. Native/helper
qualification still needs accepted design and a subsequent specific assignment. P03 acceptance
remains real encrypted system-audio stereo, DPAPI, ten minutes and repeated cleanup.
