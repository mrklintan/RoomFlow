# P03 R05 inert package — SOURCE/PACKAGE REVIEW CANDIDATE

Assignment: `P03-20261026T1209-R05-scoped-implementation.md`. Accepted plan1148Z SHA256
`C9BA4C60675CADFCD84EB3C036EA5B88EDEC6CD2EB8E50B3CB643B0628A575D7`; actual independent
plan review120629Z SHA256 `E34D0A99915087CE29E5DA84E5E6C8361B3749B88D2FD794707FE020D96EEF48`.

**No candidate/app/native execution in this submission, including --help.** Managed/file tests
and compilation/publication of files only. Source/package review and a separate specific
conductor assignment are required before any future observer run. R05 remains OPEN; the old
6ce Inspection remains NOT_ACCEPTED_FOR_INSPECTION_QUALIFICATION_UNEXPLAINED_JOB_MEMBER.
No orphan/cleanup failure or role/image for the old extra member is inferred.

## Exact candidate scope

Manifest v3 binds full source, actual Windows build, complete file hashes, accounting schema1
and compiled `Inspection.RootHelperOnly.v1`. The v3 observer/owner reject every case except
Inspection. Prior22-case pre-use acceptance applies to its old6ce package only and is held
after R05; it is not transferred to this source. Historical pure R02–R04 oracles/constraints
remain; literal kernel intervals remain INDETERMINATE, never PASS. No native/audio permit,
codec, network/device/capture/routing operation or engine capability is introduced.

Inspection expects **one exact RootHelper**: owner creation receipt, PID+creation, membership,
retained-owner relationship and pinned/locked executable hash. No auxiliary or intentional
leaf is accepted. Same image, recognizable filename/vendor, membership or count<=2 does not
establish a role. A second member is safely recorded, fails qualification and triggers the
existing bounded owned cleanup. No automatic retry, policy/cap/privilege expansion or next case.

## Accounting and independent coverage

`ProcessAccountingRecords` carries strict bounded records bound to schema/run/source/manifest/
build/case/owner and a run-local Job generation. `ProcessAccountingCollector` owns only process
query handles and borrows the owner's private Job handle. `ProcessAccountingOracle` is the pure
contract called by the actual observer and regression tests. No observer Job handle exists.

Complete Job snapshots at baseline, after-creation, before-resume, pre-Inspect, post-Inspect and
pre-stop preserve raw query counts/status/returned bytes, accounting brackets, all current
members and a monotonic lifetime identity ledger. Constructed legacy phase arrays are explicitly
KnownRootOnly; they do not prove complete membership. A stable bracket is a consistency check,
not an atomic lifetime trace. Final empty-Job evidence is a separate complete snapshot.
A ledger row Retained flag describes retention at that row timestamp; terminal/release records
explicitly describe later closure. Historical rows do not claim a handle remains open.

TotalProcesses is a conservative omission detector, including terminated or failed-limit
associations. LimitTerminated counts limit-caused terminations rather than ordinary exits.
Count agreement does not replace exact identities/roles/exits. Vanished/unopenable PIDs,
truncation/churn, history gaps, inaccessible images and unresolved relationships remain explicit
incomplete evidence. No polling or absent completion event is claimed to reconstruct a missed
process. [Microsoft accounting fields](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_basic_accounting_information).

Only already announced Job PID references are queried. Owner validates membership and retained
creation; observer independently validates retained identity/image/parent metadata/liveness and
exit using PROCESS_QUERY_LIMITED_INFORMATION|SYNCHRONIZE (`0x00101000`). It preserves every
coverage row/omission and the actual retained set, including nonmatching images. It never follows
an arbitrary parent PID or silently drops a member because its image is unexpected. Owner-side
membership is labelled owner evidence, not an independent observer Job query.

Root fingerprint comes from the already hashed/locked local immutable payload. Unknown images
are **NotReadUnreviewedImage**, or Unavailable/RejectedPath, and never qualify. No unknown image
file is opened; no detached hashing task, reparse/UNC/device/network file read or privileged
inspection is introduced. Recognizing an image is not role approval.

## Ordinary termination and reference-release order

Owner publishes each completed snapshot; observer writes exact run/sequence-bound coverage
acknowledgements before ordinary continuation. On any failure, retain evidence and clean only
the owned Job. No new permission to terminate unknown images is granted to the observer.

After stop, owner confirms signalled root/empty bounded Job list, drains IPC/timers and captures
root exit plus every retained member's actual exit facts. It writes owner-exits, closes its
ledger handles and original primary-thread/process handles. Observer processes owner-exits
**while owner is alive**, captures its own exact exits and omissions, closes its process handles
and writes observer-terminal. It does not wait for owner exit before acknowledging release.

Owner then queries/persists final-job while its private Job handle is still open: successful
complete empty PID list, accounting brackets, lifetime reconciliation and release timestamps.
Parent-process/observer-owner wrappers refer to the disposable owner outside the Job; no child
Process wrapper is retained. File locks are not process references. Only afterward are the Job,
remaining resources and owned package locks closed and resource-release recorded. The owner
result preserves physical cleanup separately from accounting qualification.

A physically confirmed-clean run may release resources with FAIL/INCOMPLETE qualification.
Unknown image/role/coverage alone does not assert an orphan or failed cleanup. Unconfirmed
physical root/Job/IPC cleanup retains the existing reservation/quarantine. No whole-case retry.

## Bounds retained and enforced

| Resource | Bound |
|---|---|
| Work/watchdog |20s from arming before process creation; independent thread, no reset. Inspection rejects deadline expiration or work>=20s. |
| Reap |3s including IPC drain, coverage terminal handling and reference/final-Job checks. |
| Owner/observer |30s self-only owner failsafe;35s observer plus bounded owner wait. |
| Job |2 active processes/512MiB; no breakaway, no cap increase. |
| Accounting |4 lifetime ledger identities;8 snapshots;32KiB per new record; strict constructor fields/unmapped members/depth8/string enums; image paths<=1024 chars. |
| Coverage acknowledgements |<=1s each,<=2s aggregate inside existing budgets. No background queue or detached file work. |
| Observer terminal wait |<=500ms for already terminated retained processes, within existing reap; omission/timeout never qualifies. |
| Control |Existing<=4096-byte/depth4 protocol, fixed public client-first admission, actual retained PID/session/SID before Hello nonce, one outstanding request. |
| Payload |<=512 files/512MiB, strict source/build/policy/hash pinning and no global framework fallback. |

New JSON writes are atomic run-local records. Original outcome/result envelopes are bounded
by the above member/snapshot capacities; their nested accounting uses depth12. No SID, nonce,
credentials, full command line/environment, raw LAN identifiers or audio is logged.

## Inspection's shared acceptance gate

Protocol completion, root normal-stop exit0x504F33, Reaped=true/KillError0, no deadline/forced
cleanup and all bounds are necessary. Additionally require every required complete snapshot,
the exact single reviewed root/image/relationship, full nonempty owner/observer retained/exit
sets without omissions or count-only inference, final complete empty-Job/accounting with no
lifetime gaps/limit violations and successful recorded resource/reference-release order.

Missing data, stale/wrong binding, unknown/unexpected role, failed query or missing final receipt
is FAIL/INCOMPLETE. An empty AllExited set is insufficient. The ordinary final Job receipt cannot
be fabricated after owner death; other cases require separate later accounting review. No
parent-death, Deadline/Cancellation, concurrency/latch-race or MF conclusion follows.

## Build, immutable pins and later first run

```powershell
pwsh -NoProfile -File tools/Validate.ps1 -SkipAppSmoke
pwsh -NoProfile -File tools/containment/Build-Package.ps1
```

These commands build/test/publish/inspect files only. The tests instantiate neither native
collector, native process/Job nor termination mapping; source-contract fixtures are synthetic.
Builder refuses dirty source or an existing source-bound payload path. New full source SHA,
manifest/exe/all-file hashes, build and original evidence paths are in the new metadata work note.
Old6ce/5c packages/results stay unchanged. Do not trust mutable latest pointers as review authority.

After independent exact-source/package review, subsequent same-SHA final handoff and conductor
publication/current CI, a separate exact **Inspection once** assignment with fresh directory and
sanitized preflight/token-state original evidence is required. Do not run anything now. An extra
member in that future run remains nonqualified even if enough image data is collected for later
separate role review. No automatic follow-up or auxiliary allowance.

Actual-result independent review still gates R05/containment. Offline MF remains separately
reviewed/assigned afterward. All five stereo conditions, DPAPI/encrypted Windows system audio,
L/R,>=10min/repeated cleanup and final P03/later-stage gates remain. User questions and all
execution/permission decisions go through conductor. No final handoff before actual source approval.

Related: [evidence basis](P03-CONTAINMENT-EVIDENCE-BASIS.md),
[accepted design](../decisions/0010-owned-helper-preuse-design.md).
