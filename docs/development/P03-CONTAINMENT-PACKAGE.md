# P03 inert Windows containment package — PRE-USE REVIEW CANDIDATE

Assignment: `P03-20261026T0842-4df0450-conductor-publication-and-containment-assignment.md`.
Design authority: exact-source external `P03-20261026T083123Z-4df0450-R01-re-review.md`,
SHA256 `5F09BB71C2FC8A98C71E67A5B126A1DAB19BFDB17DFEFD1A62691398DDB6C19F`.
Retains [ADR0010](../decisions/0010-owned-helper-preuse-design.md), including all five stereo conditions.

Status: implemented/compiled and managed/file-tested only. **NO HELPER, LAUNCHER OR OS HARNESS
EXECUTION in this delivery.** This candidate needs independent exact-source/package acceptance
and a subsequent specific conductor execution assignment. The execution flag below records
operator intent; it is not a substitute for that human/workflow authority. No COM/MF/codec,
capture, network/device/audio, routing or native permit exists in the inert executable.
The app's composition/unavailable engine/capabilities remain unchanged. R02–R04 corrections
are submitted for independent re-review; the allowed OS case set remains EMPTY. See the explicitly
[proposed evidence-sufficiency basis](P03-CONTAINMENT-EVIDENCE-BASIS.md), which is not accepted yet.

## Components and ownership

- `tools/containment/RoomFlow.Containment`: one self-contained win-x64 inert executable with
  observer, disposable owner, helper/bootstrap and finite leaf roles. No role runs by default.
- `PinnedContainmentPackage`: exact externally pinned manifest SHA256/source, bounded file
  inventory/paths, no UNC/reparse escape, every payload open without write/delete sharing for
  its owned lifetime. Payload and manifest must remain in their exact source-bound runpath.
  Read-only file tests use clearly synthetic nonexecuted files, not runnable runtime proof.
- `WindowsContainedHelperLease`: unnamed configured Job, `STARTUPINFOEX` Job-list association
  at creation, suspended/extended/unicode/no-window flags. The separate inherited-handle list
  contains only a query/synchronize handle to the parent process. Job handle is checked non-
  inheritable and never transferred to helper/observer. No helper create-then-assign fallback.
- The parent watchdog is a dedicated thread armed before creation, using a monotonic total
  budget, independent of pipe/native/control stalls. It terminates only its Job. On any error,
  cancellation or even inspection success, confirmed root exit plus complete bounded Job
  emptiness and bounded IPC disposal precede releasing the reservation and file locks.
  Unconfirmed reap retains ownership; no automatic replacement or reconnect.
- `ControlFrame`: uint32LE length, 1..4096 bytes, exact reads/cancellation/EOF, strict existing
  JSON vocabulary/depth/version/identity checks. One outstanding request, no waiting command
  queue. Pipe has explicit current-user DACL, remote-client rejection, one instance and overlapped
  I/O. Before packets, verify OS peer PID against retained live process, same Windows session
  and impersonated user SID. Helper first verifies the server against its inherited retained
  live parent, writes a fixed bounded PUBLIC admission prefix, and waits. Server reads that
  prefix BEFORE calling RunAsClient; SID failure is propagated, never ignored. Only after SID
  verification does Hello expose a fresh nonce inside the verified pipe, never command line/logs.
- Helper only echoes Hello and acknowledges Inspect. It never sends or accepts a native/audio
  permit. Fault modes deliberately stall, alter a packet, exit or start one inert child in its
  inherited Job. Parent/descendant launches are hidden. The caller environment is allowlisted;
  startup hooks, plaintext/reconnect overrides, secrets and broad handle inheritance are absent.

There are no new third-party packages: the console project only references the existing
AirPlay/Core projects; its new lockfile records those project edges. Existing locks, native
research pins/notices, root-license status and personal/private scope remain unchanged.

## Resource and timing limits selected for this candidate

| Resource / observation | Bound |
|---|---|
| Diagnostic owner work | 20 seconds from watchdog arming; progress never resets it. |
| Deadline case measurement | First termination request at 19,500..20,500 ms; reap <=3,000 ms. The 500 ms window is measurement/scheduling tolerance, not permission to postpone the timer. Record actual metrics; never treat unmeasured timing as PASS. |
| Reap / explicit fault retry | 3 seconds each, at most one explicit fault-case retry; no replacement launch. |
| Disposable owner failsafe | 30 seconds, terminates ONLY itself; closing its Job handle is last-resort containment, never relabelled confirmed reap. |
| Observer | 35 seconds plus <=5 s owner wait and <=3 s process observation; serialize observers with an exclusive artifacts lock. |
| Parent-death checkpoint | Exact checkpoint/retained PID+creation-time set; all waits Alive with <=25 ms from each sample through kill-call return, marker age<=500 ms, <=19 s from Job arming /<=29 s from owner start. Zero stop-latch before AND after death; required exits within3 s of kill request. |
| Owned Job | <=2 processes, <=512 MiB Job memory, no breakaway flags; no CPU limit substituted for wall time. |
| Payload | <=512 files /512 MiB total; manifest <=128 KiB, bounded enumeration <=1024 entries. |
| Pipe | One local instance, 8192-byte input/output buffers, <=4096-byte JSON frame, depth<=4, one outstanding request. |
| Inert child behaviors | Helper connection <=5 s, ordinary bootstrap <=25 s; intentional ignored-cancel stall <=30 s; leaf <=10 s even if containment fails. |

These are proposed concrete test-package bounds, NOT measured Windows guarantees, streaming
budgets or a DSP compromise. Every actual OS result below is NOT_RUN in this submission.

## Build without execution

From a clean exact local source, PowerShell 7:

```powershell
pwsh -File tools/Validate.ps1 -SkipAppSmoke
pwsh -File tools/containment/Build-Package.ps1
```

The first command restores/builds/tests/publishes managed products and inspects files; its
staging fixtures never run an app. Tests only use memory streams/synthetic files and the
previous in-memory helper/stereo doubles. They never instantiate the native lease or call
the launcher/CLI. The second command only restores/publishes and hashes files; it does not
invoke the package or even `--help`. Existing package paths are immutable, never overwritten.

Output: `artifacts/run/containment/<full-SHA>/win-x64/containment-manifest.json`, exact manifest
hash/source/file receipts in `artifacts/latest-containment-package.json` and the metadata work
note. Manifest v2 also pins the actual Windows build string; observer/owner reject another build
before launch. Existing5c payload is preserved; this correction produces a new source-bound path. The actual current source SHA, manifest hash, payload path and exact ready-to-copy case
commands are in that work note's package index. Do not substitute an unreviewed rebuilt bundle.

## Later execution — forbidden until accepted and specifically assigned

The concrete command for EACH allowed case, from the repository root, is:

```powershell
$p = Get-Content artifacts/latest-containment-package.json -Raw | ConvertFrom-Json
& (Join-Path $p.payload 'RoomFlow.Containment.exe') --observe $p.manifest $p.manifestSha256 $p.sourceCommit Inspection (Join-Path (Get-Location) 'artifacts/containment-evidence/inspection-unique') --execute-reviewed-inert-package
```

The actual pin values must be checked against the independent package review, not accepted
merely because a mutable latest-pointer file supplies them. Replace `Inspection` and the fresh
evidence directory with the exact case names below. Run one case at a time; do not run any now.
Never invoke owner/helper/leaf roles directly. No GUI/audio test or firewall rule is needed.

## Exact case matrix and allowed conclusions

All ordinary cases additionally require `Reaped=true`, `KillError=0`, a current pinned package,
and no retained live process at observation end. Negative cases must fail at the correct
recorded stage/native error boundary; an unrelated setup failure is not PASS. Their exit0/
`PASS_OBSERVED_SCOPE_ONLY` is limited evidence, never blanket native/MF qualification.

| Case | Fault / expectation |
|---|---|
| Inspection | Hello+Inspect only; Inspected; unconditional Job termination/confirmed empty tree and handles closed. |
| Deadline | Helper ignores control/cancel after Inspect; independent parent deadline/recorded timing bounds above; forced Job exit. |
| Cancellation | After Inspect, 500 ms injected cancellation; child ignores it; parent stops/reaps without waiting for child cooperation; not a deadline result. |
| MalformedControl | Actual peer/prefix/SID admission and HelloSent; ProtocolRejected/InvalidControlFrame at Control before HelloAccepted/Inspect. |
| WrongNonce / WrongRequest / WrongPid | Actual admission and HelloSent; matching ReplyNonceMismatch/ReplyRequestMismatch/ReplyProcessMismatch at Control before HelloAccepted/Inspect. Generic ProtocolRejected or peer failure does not qualify. |
| PeerPidMismatch / PeerSessionMismatch | Obtain actual OS peer facts, reject with exact PeerPidMismatch/PeerSessionMismatch at PipePeer before admission/Hello. This does not claim a second user's/session's process was run. |
| AclMismatch | Negative DACL allows SYSTEM instead of ordinary user. The real helper must encounter UnauthorizedAccessException specifically at client Connect and exit23; retained actual exit23, PipePeer deadline with no admission/Hello/Inspect are required. Server setup failure/impersonation error or another exit cannot pass. Running as SYSTEM cannot qualify this case. Other-account/session/remote penetration is not inferred. |
| ChildCrash | All admission+validated Hello+InspectSent milestones; Failed/PeerExited at Control; actual exit17 queried from the retained root identity after signalled exit. No Inspect, another code or generic Failed cannot pass. |
| Descendant | One hidden finite leaf; actual Job inventory contains two processes before teardown, then root signalled and Job empty. |
| AttributeFailure | Installed unknown attribute rejected at its UpdateProcThreadAttribute boundary: Attributes/UnknownCreationAttributeRejected/native87, no created helper or admission. |
| CreateFailure | Confirm missing working directory inside package; CreateProcess/MissingWorkingDirectoryRejected/native3 or267, no helper. An existing fault directory or unrelated error cannot qualify. |
| ContainmentFailure | Installed invalid Job handle: CreateProcess/JobListRejected/native6 or87 with no created helper, no fallback. |
| NestingFailure | Actual UI-restricted host setup then genuine Job-list creation: require setup marker, CreateProcess/RestrictedNestingRejected/native5, no created helper/admission. Separate AssignProcessToJobObject is OWNER setup only, never helper fallback. Unrelated setup error is not PASS. |
| InheritanceFailure | Installed invalid inherited list fails at Attributes/InvalidInheritedHandleList/native0 before any child; no unapproved handle passed. |
| HashMismatch | Valid package gate establishes output scope, wrong manifest pin then yields PackageRejected/ManifestPinMismatch with zero helper identity/milestones. |
| CleanupTimeout | Inject missing reap confirmation (explicitly a policy fault); retain slot and reject replacement, then one explicit retry verifies actual exit/Job empty. Not a claim that the OS actually hung. |
| NoParallel | Attempt second reservation while child exists; rejected; first child completes inspection/stops; no extra helper. |
| ParentDeathDuringCreation | Pre-call marker has no exact live child set and cannot admit a qualifying kill. Record no qualifying injection /INDETERMINATE_KERNEL_BOUNDARY, always exit4; do not claim an in-kernel injection. |
| ParentDeathAfterCreation | An exact-live/latch-admitted post-return checkpoint can record limited cleanup, but ALWAYS exit4 /INDETERMINATE_KERNEL_BOUNDARY for the literal zero-parent-instruction interval. Missing/dead/stale set means no qualifying injection. |
| ParentDeathBeforeResume | Retain suspended child, validate checkpoint age <=500 ms, kill only owner; child must exit within3s. No observer Job handle. |
| ParentDeathBeforeNativePermit | Helper and leaf exist after Inspect, no permit ever exists; retain BOTH within500 ms checkpoint, kill owner and observe both exit within3s. No observer Job handle. |

The two literal intervals stay INDETERMINATE, not PASS. A separate PROPOSED evidence basis
uses documented creation-time API semantics plus directly measurable invariants for independent
sufficiency review; it changes the claim, not these case dispositions. No basis is self-accepted
and no MF advancement follows. If that basis is insufficient and literal interval injection
remains required, a more capable observation mechanism needs separate review before use. No
invasive ETW/debugger/driver/install/elevation is assumed or authorized by this package.

## Evidence and cleanup

Each fresh directory under `artifacts/containment-evidence/` contains atomically completed phase
JSONs, actual monotonic ticks, local process identities, owner result and observer observation.
No nonce, SID, secret, control payload, raw LAN ID or audio is logged. A partial file is not a
completed checkpoint. Existing output is never reused or overwritten.

Observer retains process handles from its created owner and filtered same-image children,
with creation times bounded by the retained parent's lifetime. Checkpoints carry exact expected
PID+creation identities and measured membership/handle invariants; matching counts are insufficient.
Immediately before a qualified owner kill, all exact required identities must return Alive in
fresh samples and the phase/owner/deadline margins must hold. A file-backed monotonic latch is
marked BEFORE every owner Job termination API; zero readings before AND after injected owner
death exclude a prior/racing owner stop. Missing/unreadable/nonzero latch or failed wait rejects
the observation. It is a read-only file mapping at the observer, not another Job handle.
It never opens/duplicates the Job handle. Owner queries complete bounded Job inventory while
it can still be observed; after parent death, retained-process exit and scoped process snapshots
are observations, not a query of a destroyed unnamed Job. Lack of observation is INCOMPLETE,
not proof that a child never existed. Forced cleanup never converts a failed result to PASS.

On any observed orphan, the observer records failed containment before attempting cleanup of
ONLY its retained matching-image/exact-creation-time process handles. It never kills a process
by name or a fresh PID lookup; owner cleanup kills only its Job. A stuck owner has a self-only
30s failsafe. Preserve failed artifacts, stop the case sequence, and route failure through
conductor; do not automatically retry, widen permissions, delete evidence or advance to MF.
If cancellation stops the observer, allow its bounded owner to exit, then report and inspect
the retained case artifacts before any new run. No global process-kill command is provided.

## Open stage gates

Source/package acceptance does not itself authorize execution. Actual containment/ACL/identity/
deadline/cleanup qualification remains OPEN, including the explicit observation gaps. Only after
accepted real containment evidence may separately assigned reviewed offline MF encode/decode
qualification run. All DPAPI/security/stereo conditions remain; this package stores no credentials.
Real encrypted system audio/LR/>=10min/repeated cleanup still gates P03. Routing/multiroom/live
delay/tray/package acceptance remain in their assigned stages; no engine/license switch or
public delivery follows. Questions and execution requests go through conductor.

Primary Windows references: [creation attributes](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute),
[Job inventory](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_basic_process_id_list),
[nested Jobs](https://learn.microsoft.com/en-us/windows/win32/procthread/nested-jobs),
[pipe security](https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights).
