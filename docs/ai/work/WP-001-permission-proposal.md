# WP-001 permission blocker and proposed replacement scope
Status: APPROVED by Michael in conductor chat 2026-10-28; ONE replacement attempt authorized.
Observed: coder runner attempt exit1 at initial CreateDirectory; no preflight/state/native/Job/result created.
Evidence: handoff/WP-001-coder.md and artifacts/ai/WP-001/coder/deadline-attempt-result.json.
Cause: fresh CLI worker only has its workflow checkout writable; pinned runtime paths are outside it.
No automatic-approval rejection reported: this is filesystem access denied. Do not switch executor or disable sandbox.
Proposed Michael decision: approve a narrowly declared additional workspace scope for the unchanged reviewed runner,
and ONE replacement attempt after conductor verifies no native invocation/consumed control and independently checks configuration.
Required runtime paths: C:\Users\Admin\Documents\Codex\2026-10-27\roomflow-kodbyggare-2\work\blocked-control-e4db9c2\Deadline;
C:\Git\RoomFlow\artifacts\containment-evidence (exact new Deadline output/prefix and existing shared .execution.lock only).
All predecessor evidence, source, immutable package and Cancellation remain read-only. No arbitrary evidence deletion/lock reset.
Same reviewed runner9B0929F2 full pin and source e4db9c28 remain mandatory; ordinary token, budgets and all gates unchanged.
No sound/network, no permission bypass, replacement scope explicitly accepted; sandbox and automatic review remain enabled.
