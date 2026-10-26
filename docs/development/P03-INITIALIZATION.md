# Initialization negatives — static source candidate

Manifest v7 extends the exact ten v6 policies with only:

| Case policy | Actual observation | Creation attempts |
|---|---|---|
| AttributeFailure.NoReturnedRoot.v1 | Unknown-attribute UpdateProcThreadAttribute returns FALSE; immediate native87, distinct from sizing probe122. Unexpected acceptance stops before creation. | 0 |
| InheritanceFailure.NoReturnedRoot.v1 | Managed inherited-handle list differs from the verified parent handle; native0, no claimed OS rejection. | 0 |
| CreateFailure.FailedCreation.v1 | CreateProcess with the observed missing owned working directory returns FALSE; immediate native3/267. | 1 |
| ContainmentFailure.FailedAssociation.v1 | CreateProcess with sentinel JOB_LIST returns FALSE; immediate native6/87. Earlier attribute failure cannot substitute. | 1 |

Existing ten policies and root-only grammar remain as specified in P03-ROOT-PROTOCOL.md and P03-BLOCKED-CONTROL.md; their v6 package is historical and immutable. HashMismatch/H01, AclMismatch and NestingFailure/N01 remain excluded.

## I01: unexpected successful creation

A TRUE return authenticates only the original returned process/thread handle origin. Both handles are retained before metadata queries. The child remains suspended: no resume, control exchange or assignment fallback. The existing TerminateProcess import is called on that returned owned process handle, without OpenProcess, PID lookup, rights expansion or another process role. Actual identity/image/creation time and private-Job membership are checked independently; sentinel JOB_LIST never proves membership. Query failure cannot bypass the finally-stop/direct-handle termination path. An earlier watchdog stop before handle publication triggers the same direct cleanup after publication. Interlocked single-attempt termination records actual BOOL/native error; the original cleanup deadline is not reset.

Cleanup requires observed returned-handle signalling, queried exit, Job emptiness, drained work and resource release. Failed termination/wait/query retains quarantine/incomplete evidence; physical cleanup does not qualify the intended case. ExpectedFaultNotInstalled remains the fault DTO reason while an earlier unexpected metadata/accounting cause remains primary. This new native contingency is implemented for independent exact-source/rights review; no native execution or runtime cleanup qualification is claimed. Any unresolved rights/cleanup risk blocks activation and needs a concrete risk decision first.

## I02: measured no-root grammar

InitializationOracle is separate from the unchanged root oracle. It requires measured baseline0, post-rejection1 and final-empty2: successful stable cumulative0/active0/listed0/ledger0, no members, native query errors0, complete independent empty coverage and bound receipts. Failed PROCESS_INFORMATION is unauthenticated and never a lookup target. No returned root is not proof no process ever existed. Owner/observer exit arrays are truthfully empty, marked NotApplicable_NoRecordedIdentity, with actual reference/resource release; no fabricated root-exit milestone or vacuous nonempty-root proof.

## I03: causes and budgets

The actual intended fault observation is separate from the first unexpected typed work/accounting rejection and later final-cleanup rejection. Cumulative association increments remain LifetimeAccountingGap/incomplete even if final active count is zero. Raw status/phase/native errors are preserved; no expected code or later cleanup cause masks them. Standalone initialization-start/fault/transition receipts must match embedded results.

The original monotonic20s setup/work budget, one3s first-stop cleanup (including I/O/timer drains, observer final acknowledgement and resources),30s owner/35s observer limits and existing capacity/acknowledgement limits remain. Stalls, missing evidence, deadline or quarantine cannot qualify. Managed tests use DTOs/fake leases only. Compilation, SkipAppSmoke validation and static packaging do not establish native, MF, LAN, stereo or audio support. Source/package acceptance, subsequent same-SHA handoff, publication/current CI and a separate exact pinned actual assignment remain required.
