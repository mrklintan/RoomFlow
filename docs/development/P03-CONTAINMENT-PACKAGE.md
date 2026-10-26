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
The app's composition/unavailable engine/capabilities remain unchanged.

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
  and impersonated user SID. Helper verifies server PID against its inherited retained live
  parent handle. Fresh nonce travels inside the verified pipe, never command line or logs.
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
| Parent-death checkpoint | Retain expected live process(es), observe marker within 500 ms, kill only the retained owner, observe child exit within 3 s. |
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
hash/source/file receipts in `artifacts/latest-containment-package.json` and the external work
note. The actual current source SHA, manifest hash, payload path and exact ready-to-copy case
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
| MalformedControl | Invalid UTF-8 framed reply; ProtocolRejected, no second operation/fallback. |
| WrongNonce / WrongRequest / WrongPid | Real helper changes one reply field; ProtocolRejected before Inspect. |
| PeerPidMismatch / PeerSessionMismatch | Obtain actual OS peer facts, deliberately mismatch expected admission; reject before sending packets. This does not claim a second user's/session's process was run. |
| AclMismatch | Negative pipe DACL allows SYSTEM instead of the ordinary user; no Inspect. Require PipeAcl access-denied or PipePeer timeout. Running as SYSTEM cannot qualify this case. Other user/session/remote ACL penetration remains a later explicitly authorized environment test, not inferred here. |
| ChildCrash | Inert helper exits17 on Inspect; Failed plus complete cleanup, no retry. |
| Descendant | One hidden finite leaf; actual Job inventory contains two processes before teardown, then root signalled and Job empty. |
| AttributeFailure | Invalid creation attribute rejected at Attributes with actual native error; no helper success/fallback. |
| CreateFailure | Nonexistent working directory inside the package tree; CreateProcess-stage native failure; no fallback. |
| ContainmentFailure | Invalid Job handle in creation list; CreateProcess-stage native rejection; no uncontained fallback. |
| NestingFailure | Disposable OWNER first joins a UI-limited host Job, then attempts genuine helper Job-list creation. Require host-setup marker and CreateProcess native rejection with no created helper. The only separate AssignProcessToJobObject call is THIS OWNER test setup, never helper fallback. Unexpected success/setup failure is not PASS. |
| InheritanceFailure | Corrupt the separate allowed inherited-handle list; fail before creation at Attributes, without passing an unapproved handle. |
| HashMismatch | Valid admission establishes output scope, then wrong manifest pin must be rejected before any helper creation. |
| CleanupTimeout | Inject missing reap confirmation (explicitly a policy fault); retain slot and reject replacement, then one explicit retry verifies actual exit/Job empty. Not a claim that the OS actually hung. |
| NoParallel | Attempt second reservation while child exists; rejected; first child completes inspection/stops; no extra helper. |
| ParentDeathDuringCreation | Race owner death from pre-call marker. Record process handles/exit, but ALWAYS exit4 /INDETERMINATE_KERNEL_BOUNDARY; marker alone does not establish a kill while kernel creation was in flight. |
| ParentDeathAfterCreation | Kill at first instrumented post-return checkpoint while helper is suspended. Record actual cleanup, but ALWAYS exit4 /INDETERMINATE_KERNEL_BOUNDARY for the literal zero-parent-instruction interval. This is not proof of a point before parent continuation. |
| ParentDeathBeforeResume | Retain suspended child, validate checkpoint age <=500 ms, kill only owner; child must exit within3s. No observer Job handle. |
| ParentDeathBeforeNativePermit | Helper and leaf exist after Inspect, no permit ever exists; retain BOTH within500 ms checkpoint, kill owner and observe both exit within3s. No observer Job handle. |

The two kernel-boundary cases are honest qualification gaps, not failures to be waived and
not managed fakes masquerading as Windows evidence. To close their literal intervals, an
independently reviewed supplementary OS trace/debug observation plan must correlate process
creation/parent death and the creation call boundary on the actual Windows build. This package
does not install/start a trace provider, driver, debugger or elevation workaround. Its race/
checkpoint evidence may be collected later if assigned but cannot close those intervals or
permit MF. No additional question/overnight pause is required just to review this source.

## Evidence and cleanup

Each fresh directory under `artifacts/containment-evidence/` contains atomically completed phase
JSONs, actual monotonic ticks, local process identities, owner result and observer observation.
No nonce, SID, secret, control payload, raw LAN ID or audio is logged. A partial file is not a
completed checkpoint. Existing output is never reused or overwritten.

Observer retains only process handles from its own created owner and filtered same-image
children, with creation times bounded by the retained parent's lifetime (PID reuse excluded).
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
