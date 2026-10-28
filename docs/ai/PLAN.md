# RoomFlow delivery plan
Status vocabulary: todo / doing / review / done. A WP is one coherent deliverable; DoD is its checkable acceptance list.
Workflow activated by Michael's plan OK on 2026-10-28; WP-001 starts with an independent review of completed R02.

| WP | Deliverable | Status | Completion boundary |
|---|---|---|---|
| WP-000 | Adopt concise repository workflow and preserve transition evidence | review | Active locally; governance changes still require review before publication |
| WP-001 | Finish current blocked Deadline verification, including R02 consumer fix and actual evidence | review | independent full-scope verdict; consumed Cancellation never rerun |
| WP-002 | Complete retained two-role/descendant and instrumented parent-death prerequisite | todo | implementation, adverse tests, independent review and bounded actual qualification |
| WP-003 | Offline MF qualification and minimal real system-audio/HomePod stereo feasibility | todo | applicable prerequisites + actual codec proof + user-ready audible L/R/clean-stop proof |
| WP-004 | Complete P03 production stereo acceptance | todo | encrypted existing L/R pair, DPAPI, 10-minute audio, repeated Start/Stop |
| WP-005 | P04 silent laptop and reliable routing recovery | todo | actual normal/failure/crash restoration evidence |
| WP-006 | P05 multiroom and independent/master volume | todo | real multi-receiver/session/sync/volume evidence |
| WP-007 | P05D live receiver delay | todo | 0..1000ms/5ms changes both directions without pause/FLUSH/new session |
| WP-008 | P06 English UI, tray and discovery lifecycle | todo | minimize pauses discovery only; close exits; max60s scans |
| WP-009 | P07 robustness and P08 portable acceptance | todo | two-hour/fault/privacy checks and self-contained package |

P00/P01/P02 are historical completed milestones; never reopen them just to migrate documentation.
WP-001 is a bounded inherited verification unit, not a separate PR for a one-line typo.
Existing P03 PR4 stays draft until its real stage gates pass; no merge merely to close a WP.
New implementation WPs get one branch/PR each; a WP may contribute to P03 without claiming P03 complete.
After adoption, conductor resolves this staging split in the WP before any source edits.
WIP limit 2 independent doing packages, default 1; no overlapping source ownership.
Use one implementation/test assignment, one independent package review, one consolidated correction list.
Avoid separate planning/parser/preparation/review tasks for every function or script edit.
Native execution still follows reviewed package/preflight, fresh bounded dispatch and actual-result review.
Rounds: visible progress required; at most one round without progress, hard stop at five rounds per WP.
Escalation: raise model/effort within high cap, then split scope, then ask Michael; never launch an automatic sixth round.
New WPs start after predecessor gates without asking Michael to say next; exceptions are expensive irreversible choices and explicit human boundaries.
After done: compress to one line, archive only WP/handoffs, preserve immutable raw evidence in place.
Every five completed WPs: cost/context/duplicate-test/dead-code review; no fabricated per-WP credit accounting.

## Dispatch log
date | WP | role | model | effort | round | outcome
2026-10-28 | WP-000 | conductor | current session unchanged | current session unchanged | 1 | migration prepared; awaiting plan OK; no worker dispatch

2026-10-28 | WP-001 | reviewer | gpt-6.1-sol | medium | 3 | launched PID 20672; pre-use R02 review only; runtime model unexposed; initial CLI argument failure preserved
2026-10-28 | WP-001 | coder | gpt-6.1-sol | medium | 3 | pre-use approved; exact one-once Deadline dispatched; no audio/network
2026-10-28 | WP-001 | conductor | unchanged | unchanged | 3 | coder STOPPED: initial filesystem denial before native call; replacement permission proposal prepared; no retry
2026-10-28 | WP-001 | coder | gpt-6.1-sol | medium | 3 | Michael approved exact paths and ONE replacement; initial denied attempt preserved; unchanged runner
2026-10-28 | WP-001 | conductor | unchanged | unchanged | 3 | replacement STOP before native; turn_context confirms BOTH writable roots, Sol medium and network false; backend logged policy_denied. Leaf Deadline absent. Root cause not proven; no retry or worker active.
2026-10-28 | WP-001 | reviewer | gpt-6.1-sol | medium | 4 | independently review pre-native recovery proposal; preserve elevated human STOP control, no runtime/retry
2026-10-28 | WP-001 | coder | gpt-6.1-sol | medium | 4 | R4-1 consolidated correction dispatched: distinct one-use recovery gate and pure tests only; no runtime
2026-10-28 | WP-001 | reviewer | gpt-6.1-sol | medium | 5 FINAL | exact recovery gate/core/draft pinned; neutral fresh review dispatched, no native authority
2026-10-28 | WP-001 | conductor | unchanged | unchanged | 5 complete | recovery gate pre-use approved72 checks; final authority pending exact ordinary shell PID; no AI worker active
2026-10-28 | WP-001 | conductor | no AI worker | n/a | 5 approved | final one-use recovery authority issued for Michael ordinary PID9128,2h window,SHA256=5670F76F15123B8E4B3706052CBCD50A0AD169400EF14B55560EB9092ED3E36C; awaiting operator result
2026-10-28 | WP-001 | reviewer | gpt-6.1-sol | medium | actual-result acceptance | FAILED observer4/464ms;15 original refs frozen; no retry or implementation review budget reset
2026-10-28 | WP-001 | reviewer | gpt-6.1-sol | medium | actual-result acceptance | prior worker usage-limit failed; current ordinary usage allowed, single safe restart; no native retry, no code review loop reset
2026-10-28 | WP-001 | conductor | unchanged | unchanged |5 exhausted | independent actual result REJECTED; exact originating exception discarded; diagnostic correction proposal prepared; Michael decision required, no sixth automatic code round
2026-10-28 | WP-001 | coder | gpt-6.1-sol | medium | explicit extra cycle1 | Michael approved measured diagnostic improvement; isolated source branch; pure tests only, no native
2026-10-28 | WP-001 | reviewer | gpt-6.1-sol | medium | approved extra cycle1 | source718351f98cacf6c078f7787b1a18483ea369e049; fresh independent before/after diagnostics review; no native
2026-10-28 | WP-001 | reviewer | gpt-6.1-sol | medium | approved extra cycle1 same review | initial Git ownership blocked before assessment; exact per-command trust clarified; one context-safe continuation, no source/runtime change
2026-10-28 | WP-001 | reviewer same thread | gpt-6.1-sol | medium | same extra review | 25 focused tests pass; own controls paused at private NuGet read; local offline config prepared and same reviewer actively finishing remaining controls
2026-10-28 | WP-001 | conductor | no worker | n/a | approved extra cycle COMPLETE |718351f independently APPROVED;9 invalid cases0->3 safe fields,31 own controls,25 focused tests; Deadline still REJECTED; package/CI/runtime gates open
2026-10-28 | WP-001 | coder | gpt-6.1-sol | medium | package-preuse gate | exact approved718351f immutable package+pure consumer checks; no source change/new coding round/native authority
2026-10-28 | WP-001 | reviewer | gpt-6.1-sol | medium | package-preuse gate | immutable718351f manifestC8F16928 prepared, fresh independent inventory/consumer review; no native
2026-10-28 | WP-001 | reviewer | gpt-6.1-sol | medium | package-preuse same scope | provider capacity failure, no verdict; single same-model safe restart, no native retry
2026-10-28 | WP-001 | conductor | no AI worker | n/a | package approved, CI pending | independent42pure checks/196files accepted; source718351f98cacf6c078f7787b1a18483ea369e049 pushed fast-forward to private draftPR4; remoteSHA verified; CI push40752861685/PR40752870336 in_progress; NO merge/native authority
2026-10-28 | WP-001 | conductor | no AI worker | n/a | current CI COMPLETE | exact718351f bothCI SUCCESS(push40752861685,PR40752870336); PR4 staysdraft/no merge; concrete fresh diagnostic scope prepared, requires Michael decision before native renewal
2026-10-28 | WP-001 | coder | gpt-6.1-sol | medium | new diagnostic step explicitly approved | held718351f consumer+pure tests now; fresh independent review then exact ONE diagnostic observation; no current native execution
2026-10-28 | WP-001 | reviewer | gpt-6.1-sol | medium | approved new diagnostic step/preuse | held consumer516C376C/indexF7495E91 ready; fresh independent exact artifact review, no native
2026-10-28 | WP-001 | conductor | no AI worker | n/a | held diagnostic consumer F1 | independent synchronized directory collision reproduced; CHANGES_REQUIRED; bounded correction proposal ready, Michael decision needed per approved stop/consolidate scope
2026-10-28 | WP-001 | reviewer same thread | gpt-6.1-sol | medium | diagnostic consumer same preuse | Michael declined F1 correction for private/single-user case; residual risk explicit, no code change; finish other independent controls, no native
2026-10-28 | WP-001 | conductor | no AI worker | n/a | held diagnostic preuse APPROVED | consumer516C376C,review6F22A06B,142 independent controls; F1 explicitly accepted; current718351f clean; new shell context required for ONE approved diagnostic run
2026-10-28 | WP-001 | conductor | operator context13720 | no AI | approved ONE718351f diagnostic | exact final authoritySHA=842656273C4C23650FE37DEF0AEC60DB68F0BFBA82E63350BF0746AE902F9EC6; pwsh7.6.7 ordinaryFalse; source/pins/fresh paths reverified, no native launch by conductor
