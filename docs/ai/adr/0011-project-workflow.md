# 0011 - One conductor, cohesive packages and file-based independent reviews
Date: 2026-10-28. Status: accepted by Michael on 2026-10-28; locally active, not yet published.

## Context
Long shared context, repeated handoffs, microscopic tasks and cross-chat return permission failures consumed credits.
Michael supplied a replacement workflow, authorized dynamic worker model selection, waived dispatch pre-tests,
and capped effort at high, reserved for the largest/most complex work.

## Decision
Keep one project conductor; create fresh coder and reviewer contexts per coherent WP. Reuse the coder for corrections.
Reviewer receives neutral WP/branch/exact revision/DoD and necessary original evidence, never coder reasoning/handoff.
Both roles report through repository handoff files; conductor reads them directly and owns the loop/PRs.
STATE.md <=60 lines, handoffs <=40 lines; detailed logs remain linked artifacts, not prompt payloads.
Conductor can read a needed diff/reproduction when findings or ambiguity require it; no routine second full review.
Conductor selects explicit model and effort per assignment; maximum high, no xhigh/max/ultra.
Initial plan approval precedes the first new dispatch. Afterwards advance automatically within accepted scope.
Michael's 2026-10-28 completion mandate includes necessary tests in a directly verified ordinary non-elevated terminal.
Native work still needs exact CURRENT WP authority and reviewed bounded dispatch; no implicit retry after unexpected results.
Monitor current worker receipts/CI every five minutes, quiet when unchanged; avoid duplicate workers/unaffected retests.
For a new unsatisfied human-action boundary, confirmed local approval-alert.wav plays twice, 250ms apart, once per new request.
No dispatch pre-test; inspect help/metadata only. CLI commands must retain workspace sandbox and automatic approval review.
If an actual tool refuses an action, preserve result and report it; no changed account/tool/executor to bypass that refusal.
File-based handoffs are the newly requested standard workflow, not a retry of a denied cross-chat message.

## Publication and transition
New workflow: coder result with exact source -> independent review/corrections -> conductor verifies unchanged approved SHA,
handoff, tests/current CI and applicable gates -> PR/merge. No extra acknowledgement-only coder turn after approval.
This intentionally replaces the old mandatory separate post-approval metadata handoff for NEW WPs.
The continuation mandate's inherited handoff wording does not add acknowledgement-only turns to new WPs.
Exact phase handoff paths override generic role names. Requested model/effort and exposed runtime values stay separate;
unexposed runtime values are unknown. Never infer them from CLI arguments or metadata availability.
In-flight PR4 retains its accepted source/history and all remaining actual P03 gates; no duplicate PR or premature merge.
Future implementation WPs use one branch/PR each; verification-only subtasks stay within their parent unit.
All product/privacy/audible/native once-only boundaries survive the orchestration change.
Old reports/receipts stay immutable in place. Legacy coordination becomes a frozen bridge, not a second current state.
Historical claims are imported with exact scope; no rerun merely because sessions or filenames changed.
Existing ADRs keep their technical content; conflicting orchestration/read-everything clauses yield to this workflow after approval.

## Alternatives and consequences
Rejected: a conductor per PR, inheriting the whole chat into each reviewer, or bypassing sandbox to avoid permissions.
Fresh sessions reduce inherited bias/context, but may need relevant source/evidence discovery beyond the initial 5-8 file list.
Read such files only for an explained dependency or verification need; the list is a starting budget, not blindfolding.
Raw LAN identifiers/secrets/music/native evidence stay ignored/local; repo docs carry neutral references only.
Archive is never automatically read; retain a neutral active evidence pointer for an unresolved gate.
