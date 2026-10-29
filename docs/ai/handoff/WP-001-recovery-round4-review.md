# WP-001 independent recovery review - round4 of max5
Verdict: CHANGES_REQUIRED; pre-native recovery proposal only. No execution authority granted.
Requested model/effort: gpt-6.1-sol / medium; actual runtime model/effort: unknown / unknown (not exposed).
Workflow HEAD: 4ea0013e728664bdd69f954dfc8461ee7c05850a; product target: e4db9c28ebffa933b62b3a6732ef69a2a64fdde0.
Reviewed: docs/ai/work/WP-001-recovery-proposal.md, exact original control/dispatch, unchanged R02 runner.
Original control: roomflow-kodbyggare-2\work\blocked-control-e4db9c2\Deadline\blocked-control-result.json.
Control SHA256: 5A19E7A5AFE76C9329B7D57F11498DB9250D847AEEC9BF81509F533145B656E2 (37888 bytes).
Runner: roomflow-kodbyggare-2\outputs\P03-e4db9c2-Deadline-R02-held-runner.ps1.
Runner SHA256: 9B0929F2177A3B47B756FB3F9DA35F7CEFABD093EA6E85AD76710B34ADD8C87C.
Original dispatch: C:\Git\RoomFlow-Coordination\handoffs\P03-20261027-e4db9c2-deadline-actual-dispatch.md.
Dispatch SHA256: DF4953EC4286C2ADCD707572F4D2300D7DA9F8B4416DDD70190D8DE6591398E1.
Manifest pin: 5F92411367199A16C3E46266D67EF4BF8E7D5F55B30EE2617388D45E43D6E9CA.
Exe pin: F796A0111E8B46E3FD92D8C8641B0026F4FFF37EC04EC38002A09CE9E4C19C30; not requalified here.
Recovery DoD/no-launch PASS: original Phase=Preflight, Invoked=false, exit=null, OriginalIndex=[], elevated-token refusal.
Runner lines207-209 throw at that refusal before preflight215, invocation217, Invoked221 and native call222.
Original Deadline output directory, preflight/invocation siblings and blocked-stdout.log are absent; work directory has only control.
These combined facts support NO native invocation by this recorded attempt; no token or process probe executed.
Finding R4-1: proposal lines9-11 removes the active guard while retaining runner line9 fixed :Deadline:one-once identity.
Runner line12 then permits the same assignment/output again; original dispatch explicitly stops on any preflight refusal, no retry.
Proposal lines7/11 promise fresh authority but do not bind a distinct attempt or enforce consumption of that replacement.
Consolidated correction: specify one unique recovery AttemptId, bound to the failed control hash and old dispatch hash,
exact unchanged R02 runner/source/manifest/exe/output pins and a fresh conductor authorization hash.
Use a separately reviewed minimal recovery gate/receipt with CreateNew one-use consumption before entering the runner;
reject old/missing/mismatched authorization and reused attempts, including after another preflight failure.
The gate must explicitly supersede only this failed preflight assignment; the unchanged inner AssignmentId is legacy identity.
Preserve original control bytes with CreateNew/hash verification and unique move destination; collision/refusal stops recovery.
Keep same-terminal ordinary-token gate, no bypass, all existing pins/locks/quarantine/budgets/oracles and Cancellation untouched.
Own command: pwsh -NoProfile -File artifacts/ai/WP-001/reviewer-round4/Review-Recovery.ps1 -> exit0,17 pure checks PASS.
Evidence/harness: artifacts/ai/WP-001/reviewer-round4/review-results.json and Review-Recovery.ps1; no unchanged round3 tests rerun.
Read-only Get-Content/Get-FileHash/Get-ChildItem/Test-Path and git rev-parse/status/diff -> exit0; no product changes.
Code/pre-use: unchanged round3 acceptance retained; artifact integrity: listed original hashes verified; CI: no new claim.
Runtime/hardware: no Deadline qualification; WP DoD5-7 remain held. Two-role/descendant/parent-death/MF/audio/P03 gates remain.
No native/product/token/Job/audio/network execution, control mutation, permission change, archive/coder narrative or cross-chat access.
Next owner: conductor prepares the concrete corrected recovery binding for final round5 review; no retry from this verdict.
