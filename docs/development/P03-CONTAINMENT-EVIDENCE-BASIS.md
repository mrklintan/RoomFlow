# P03 R05 evidence-basis submission — actual results still required

Current unexecuted manifestv6/root-protocol candidate: [active seven-case contract](P03-ROOT-PROTOCOL.md). Existing v5/three-case descriptions below retain their historical scope; they do not limit the new explicit ten-policy candidate or grant execution authority.

## Current Cancellation/Deadline implementation candidate

The later34bf ordinary Inspection was independently accepted at164756Z for its observed
scope only; its original v4 package/evidence remain immutable. This revision is a new
unexecuted manifestv5 candidate following the restricted171812Z plan review. See
[the active blocked-control contract](P03-BLOCKED-CONTROL.md). Only Inspection, Cancellation
and Deadline are admitted by the new compiled case policies; no new execution is authorized.
Earlier candidate/pending descriptions below are historical context, not the current verdict.
The full prerequisite retains22 candidate labels:20 non-death plus2 instrumented death.
Without Descendant the count is19 non-death plus2=21; this is not an accepted MF waiver.
Descendant and the historical two-child before-permit death evidence remain REQUIRED before MF.


The earlier bounded engineering basis was accepted externally at6ce by actual independent
104254Z review; that is not actual-result qualification. The single6ce Inspection was NOT
ACCEPTED under actual110934Z review because of unexplained membership/incomplete observer
coverage. R05 remains OPEN. Its exact accounting correction plan was independently accepted
at120629Z (SHA256 E34D0A99915087CE29E5DA84E5E6C8361B3749B88D2FD794707FE020D96EEF48).

The later single781 Inspection was independently accepted only for observed fail-closed
accounting/cleanup, and rejected for positive qualification because of an unexpected member.
That run's assignment is consumed. The primary detached-helper plan1349Z was accepted at
140144Z for separately assigned implementation only; source/package and actual results remain
unaccepted. The helper-only mask0x0008040C and mandatory bound launch receipt are described in
the current package contract. They do not establish that extra processes cannot appear.

This new candidate uses manifestv4/accounting-schema2/Inspection.RootHelperOnly.v1 and compiled
DetachedConsoleHelper.v1 with precise typed accounting causes, complete
bounded Job/ledger records, independent observer coverage and final-empty/reference-release
evidence as described in the [current package contract](P03-CONTAINMENT-PACKAGE.md). Unknown
or missing identities/images/relationships/exits cannot qualify. The observer closes its
process references while the owner is alive, before the owner's final accounting, with no
Job handle or dependency cycle. Cleanup and qualification remain separate. No auxiliary role
or cap/privilege expansion is inferred. This new source/package is unaccepted/unexecuted.

Only future ordinary Inspection is a candidate for renewed pre-use review. Other cases remain
held; the two literal kernel intervals remain INDETERMINATE, not PASS. No MF advancement,
self-waiver or actual-result acceptance follows from compile/model tests. The original basis
below is historical submission text and retains its limited API-contract reasoning; it does
not supply the new R05 evidence or restore old22-case execution scope.
## Original bounded engineering basis submission (historical)

Requested in `P03-20261026T0951-5c3b499-conductor-R02-R04-correction.md` after the actual
`P03-20261026T094712Z-5c3b499-pre-use-review.md` (SHA256
`FFAB6F4411ACC36051A8C847AE16F0821AA44FF689AC85812CEF84740ECC0DEB`).

This proposes what evidence could be sufficient for the inert containment prerequisite. It
does not accept itself, authorize an OS case, close containment or permit MF. Source/package
review, explicit independent sufficiency acceptance, a separate conductor execution assignment
and actual acceptable results remain required. Current allowed OS case set is EMPTY.

## Claim to submit for independent sufficiency review

Propose relying on the documented creation-time Job-list API contract together with direct
runtime checks of the invariants below on one exact Windows build/source/payload. This would
support a bounded engineering decision to qualify the subsequent offline MF sandbox, without
claiming observation/fault injection inside an arbitrary kernel instruction or the literal
zero-parent-instruction interval. Reviewer must explicitly decide whether this evidence basis
satisfies the accepted pre-use requirement before any MF advancement. No silent waiver.

Windows documents `PROC_THREAD_ATTRIBUTE_JOB_LIST` as Job handles associated with the child
through process-creation attributes. RoomFlow selects that mechanism with suspended extended
startup and no create-then-assign fallback. This is an API-contract argument, not a measured
guarantee about every internal abnormal-termination instruction. The two literal intervals
remain INDETERMINATE, never PASS. If this revised claim is insufficient, containment stays open;
any more capable observation mechanism needs its own proposal/review/assignment. No invasive
ETW/debugger/driver, installation or elevation requirement is presumed.

Primary API: [creation attributes](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute),
[Job limits/kill-on-close](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_basic_limit_information).

## Directly measurable invariants, not just green exit statuses

| Invariant | Concrete evidence required from the corrected package |
|---|---|
| Exact environment | Manifest v2 pins full source, all immutable payload hashes and the actual Windows build string. Runtime rejects another build before owner/helper launch; results record actual build. No cross-build inference. |
| Creation-time association | Independently inspected JOB_LIST attribute and required creation flags; real successful `CreateProcess` followed by retained process identity and actual `IsProcessInJob` before resume. `before-resume` checkpoint explicitly records verified membership, exact PID/creation-time and handle invariants. |
| Job lifetime ownership | Actual Job handle inheritance flags checked noninheritable; separate inherited list exactly the retained query/synchronize parent handle, verified by the child. Observer has process handles and a read-only file mapping only, no Job owner handle. Job limits/breakaway configuration and no duplicate owner handle are reviewed with actual OS results. |
| Authenticated bounded IPC | Real client-first fixed public prefix read before SID impersonation; successful OS live retained-PID/session/SID checks before any nonce; Hello then Inspect. Prefix/identity/impersonation failure is never accepted or ignored. Nonce/secret values are not logged. |
| Intended failure cause | Shared pure oracle requires exact sanitized reason/stage/native error/installed fault and required milestones. Wrong-cause setup or peer failures cannot pass packet cases. ChildCrash requires real Inspect, actual retained exit17 and PeerExited; ACL negative requires actual client Connect denial exit23. |
| Qualifying parent death | Exact checkpoint owner and expected child PID+creation identities; all required child waits return Alive immediately before injection, <=25 ms from every sample through kill-call return, phase age<=500 ms, >=1 s remaining to 20 s Job watchdog AND 30 s owner failsafe. Wait failure/missing/dead/stale/extra/mismatched identity is incomplete/failure. |
| Exclude prior owner stop | Owner marks a monotonic file-backed termination latch BEFORE every owned Job termination call. Observer reads zero before and after injected owner death. A nonzero/missing/unreadable latch or a checkpoint already in termination/deadline cannot qualify. Coherence and ordering of this actual implementation are runtime qualification conditions, not established by pure data tests. |
| Bounded post-kill observation | Retained exact required processes are observed Exited within3 s of the recorded kill request, not from a later reset clock. Record pre/post states/ticks, exact identities, owner-kill-injected flag, kill-request/kill-return ticks and both latch readings. Forced cleanup never changes failure to PASS. |
| Fail closed and cleanup | Exact invalid-attribute/inheritance/working-directory/Job-list and incompatible-host-nesting faults fail at their intended API boundary with no fallback. Root/descendant exits, complete observable Job emptiness, bounded IPC disposal, no parallel replacement and explicit quarantined reap retry must be observed. |
| Independent deadline | Dedicated parent watchdog stays runnable during intentionally blocked control/ignored cancellation; measured termination/reap within package bounds. Managed timeouts alone are not proof of killing a native process. |

Source/model regression success only shows that the shared admission/oracle code rejects its
counterexamples. It cannot prove actual impersonation, Windows containment, latch visibility,
scheduling, native exit or hardware behavior. The corrected package is not executed now.

## Limits on interpreting the two literal kernel cases

`ParentDeathDuringCreation` has only a pre-call marker with no exact child identity. The
corrected observer refuses a supposedly qualified parent kill unless the live-identity oracle
can be satisfied; that pre-call marker cannot satisfy it. Report no qualifying injection and
INDETERMINATE_KERNEL_BOUNDARY/exit4, not a synthetic success.

`ParentDeathAfterCreation` can observe a suspended child at an instrumented post-return point,
but parent instructions have already run. Even if exact-live cleanup is observed there, its
literal pre-continuation claim remains INDETERMINATE_KERNEL_BOUNDARY/exit4. Do not rename the
point to imply an earlier observation. The proposed API-contract basis changes the asserted
evidence scope; it does not relabel either case PASS or pretend direct kernel injection.

Actual before-resume and before-would-be-permit observations can establish those named,
instrumented checkpoints only. No native permit exists; the latter case includes a finite
inert descendant. All waits/timing/latch/identity checks and absence of unrelated owner stop
must pass before treating their cleanup observations as evidence for their stated scope.

## Review/decision requested

Independent reviewer should decide source/package corrections and this proposed sufficiency
basis separately. If accepted, record the exact source/payload manifest/Windows build, precise
allowed case set, expected limited conclusions and remaining conditions. Conductor then gives
the separate specific execution assignment; none is inferred from this document or an approval
of managed code. After actual results, independently assess the measured invariants and decide
whether containment is qualified for a separately reviewed/assigned offline MF package.

Until those decisions/results exist, no MF/codec, device/LAN, capture or audio execution follows.
P03 still needs DPAPI/encrypted system-audio L/R/>=10min/repeated cleanup; all five stereo
conditions and subsequent stages remain. Current use stays personal/private; no engine/license
or public-distribution choice is introduced. Questions and decisions go through conductor.

Related contracts: [current package/case plan](P03-CONTAINMENT-PACKAGE.md),
[accepted design submission](../decisions/0010-owned-helper-preuse-design.md).
Implementation references: [pipe impersonation](https://learn.microsoft.com/en-us/windows/win32/api/namedpipeapi/nf-namedpipeapi-impersonatenamedpipeclient),
[.NET10 RunAsClient source](https://raw.githubusercontent.com/dotnet/runtime/v10.0.0/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeServerStream.Windows.cs),
[memory-mapped views](https://learn.microsoft.com/en-us/dotnet/standard/io/memory-mapped-files).
