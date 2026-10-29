# P03 blocked-control implementation candidate

Current unexecuted manifestv6/root-protocol candidate: [active seven-case contract](P03-ROOT-PROTOCOL.md). Existing v5/three-case descriptions below retain their historical scope; they do not limit the new explicit ten-policy candidate or grant execution authority.

Baseline34bf95667861cfb51216ea1a228ac93d573bc005 has independently accepted ordinary
Inspection evidence only (164756Z). This candidate implements only the restricted171812Z
Cancellation/Deadline plan. It is **unexecuted and awaiting exact-source/package review**.
No app/helper/OS case or MF/audio/LAN execution follows from compile/pure-test success.

## Explicit package and case agreement

New manifestv5 adds the exact ordered CasePolicies array:

1. Inspection.RootHelperOnly.v1
2. Cancellation.RootHelperOnly.v1
3. Deadline.RootHelperOnly.v1

Accounting schema remains2 with explicit Request.CasePolicy and optional negative-case
BlockedControl evidence. The manifest reader rejects absent/extra/reordered/duplicate policies
and older manifests. Original v4 package/evidence remain unchanged in their source-bound paths.
The compiled observer, owner, helper and lease admit only those three enum values; requests
must match the policy and actual launched case. --leaf and every other enum remain held;
the legacy observer is never dispatched. No descendant/death route or new app capability.

DetachedConsoleHelper.v1, mask0x0008040C, subsystem3, same immutable native launch descriptor
and bound launch receipt, suspended identity/membership validation, JOB_LIST, exact inherited
parent-only HANDLE_LIST, private noninheritable Job, rights/caps and sanitized environment stay.
The helper receives its owned evidence-directory argument; no extra native handle is inherited.

## Installed blocked fault and first stop

After real admission/Hello and actual Inspect write, owner records write start/completion ticks.
For either negative case the pinned helper validates the actual Inspect frame before writing
one bounded atomic helper-fault-entry.json, bound to accounting run/schema/source/manifest/
build/case/policy/owner/Job generation and its own queried creation identity. It records validated
Inspect and blocked-path-entry ticks and30000ms, then deliberately sleeps30s ignoring pipe and
cancellation. This separate file is not an Inspected reply, acknowledgement or InspectAccepted.
Missing/partial/wrong/late fault evidence fails qualification. No nonce/SID/secret is logged.

Cancellation schedules its one-shot injection for exactly500ms after completed Inspect write
(remaining delay is computed against that fixed due tick), records scheduled/actual fired ticks,
and requests Job termination. Deadline installs no cancellation timer. Dedicated watchdog stays
independent of control/JSON/observer acknowledgements with its original20s arm before creation;
wait rounding goes upward to avoid firing before the fixed due tick. Session construction does
not start another work timer for this independent-clock lease.

A pure atomic first-stop record wins once across injected cancellation, original watchdog,
caller cancellation and explicit cleanup. It never resets; loser callbacks cannot rewrite the
trigger, DeadlineExpired, termination/latch timestamp or reap clock. The winning path marks the
existing memory latch, terminates only the owned Job, cancels lifetime and aborts pipe I/O; it
does no JSON/observer wait. Cleanup drains pending I/O and the cancellation timer before recording
termination-transition.json with original arm/due, write, schedule/fire, first trigger/latch,
helper entry and drain ticks. The observer checks both standalone fault records against embedded
records. Configuration alone or timing alone is insufficient. The observer also compares original arm ticks
across creation/resume/Inspect checkpoints. Pipe-close/token-callback scheduling races consult the
immutable expected first stop; explicit packet/raw accounting exceptions retain priority and the
full fault/lifetime oracle is still mandatory. Cancellation delay rounds upward to its fixed due.

## Case-specific qualification

Inspection retains baseline/after-creation/before-resume/pre-inspect/post-inspect/pre-stop and
finalseq6. It rejects negative-case accounting/fault evidence. Cancellation and Deadline require
exactly baseline/after-creation/before-resume/pre-inspect, complete independent coverage for each,
and finalseq4. No fake post-Inspect/pre-stop phase is emitted. All three require one root lifetime
identity, stable complete brackets/list/ledger/role/image/parent, bound successful launch, actual
owner+observer matching exit0x504F33, no omissions, both reference sets released before final
empty Job, total1/active0/assigned0/listed0/ledger1 and complete resource release.

Negative cases require admission+HelloSent/Accepted+InspectSent+RootExited, forbid InspectAccepted,
and require Control stage/no protocol/native/kill error/no primary or secondary accounting cause.
Cancellation requires Cancelled, DeadlineExpired=false, injected cancellation first, schedule/
fire after write and before original deadline. Deadline requires Cancelled or DeadlineExceeded,
DeadlineExpired=true, genuine original watchdog first, no cancellation installation/fire/drain.
Its19.5–20.5s observed request window is diagnostic tolerance, never a configured extension;
source uses fixed20s and rejects early request before due. Reported work duration must match
the original arm/first request. Contradictory helper entry, wrong trigger/latch, absent fault,
wrong policy/case, incomplete prefix/terminal evidence or reached accounting failure rejects.

R06 raw-primary and secondary-final cause code is preserved. A prior raw accounting error remains
primary across cancellation; expected negative labels cannot erase it. A later cleanup accounting
error remains separate and nonqualifying even if physical cleanup succeeds. Unconfirmed physical
cleanup keeps reservation/quarantine. No retry is exposed for an independent-budget session.

## R07/R08 correction candidate

Independent180914Z review of a0ec398 required two corrections. The collector now atomically
publishes its immutable first WorkAccountingRejection before asynchronous coverage delivery;
the native lease exposes this read-only value without another query. The supervisor reconciles
it both before cleanup and after the bounded pending-I/O drain. An already faulted pending
exchange can also supply its single typed raw rejection when no read-only source is available;
this only inspects completed state and never waits for a callback or starts another budget.
Cancellation/generic failure cannot erase captured raw native5; an existing delivered typed
packet/native/accounting primary is retained, and final native87 stays independent secondary.
Initialization cleanup uses the same reconciliation and labels the recovered accounting phase.
No first-trigger, watchdog, reap-clock, native launch or held-case path changes.

The common qualifier now requires baseline before/after total0/active0, assigned/listed/PID0,
member0/ledger0 and matching independent rows0/retained0/omissions0 for EVERY admitted case,
including Inspection. Later one-root lifetime/final reconciliation and all strict case grammars
remain. Synthetic asynchronous supervisor races cover both ExpectedBlockedStop values, delivery
only during drain, expired/failing/release-overrun cleanup and earlier typed cause priority.
Positive Inspection and both negative controls reject prior/stale/retained baseline histories.
Original34bf actual baseline was empty; its narrow observed acceptance remains historical.
This corrected candidate still needs independent exact-source/package re-review; no execution.

## One cleanup clock and retained bounds

One3s reap starts at immutable first termination request, not when supervisor catches cancellation.
Both session and initialization cleanup use only remaining time, drain I/O/timer, release resources
and recheck remaining budget before confirming ownership reaped. No reap retry/reset/new3s interval.
Observed release after3s fails even if native exit was already confirmed. Synchronous bounded file
operations can overrun under a stalled filesystem; they cannot delay the independent termination
path and do not turn an overrun into acceptance. The30s owner failsafe/35s observer remain.

Other bounds stay2active/512MiB/no breakaway,4identities/8snapshots/32KiB records/1024pathchars,
<=1s per metadata acknowledgement/<=2s aggregate, <=500ms terminal inside reap, existing control
limits. Pure negative oracle conservatively bounds acknowledgements from recorded phase envelopes;
runtime waits also enforce their actual budgets. Extra/unexplained members never qualify.

## Validation, later assignment and remaining full matrix

Focused tests use only synthetic records, pure atomic state/memory leases and inert file fixtures;
no native lease, collector, mapping or CLI activation. Necessary validation uses locked restore,
Release build, managed tests, file-only staging and self-contained publication with SkipAppSmoke.
Building the separately pinned inert package never executes it. Exact full SHA/pins/commands are
recorded in the external work note after local commit; no final handoff before actual approval.

Shared changed paths include CLI/manifest, collector/oracle, lease watchdog/stop/cleanup and managed
session budget. Therefore a **new explicitly assigned ordinary Inspection regression is needed**
after independent source/package approval, finalhandoff and current CI;34bf actual evidence does
not qualify the changed package. No run is authorized now. Recommended new fault order remains
Cancellation once then stop for independent review; Deadline only under another assignment.
Conductor decides the position of the required ordinary regression in that separately reviewed order.

The full matrix has24 enum names:20non-death+4death. Excluding the two literal indeterminate kernel
intervals leaves22 historical candidate labels. Without Descendant:19non-death+2instrumenteddeath=21.
No reduced root-only waiver is accepted: Descendant and historical root+leaf before-permit owner
death remain REQUIRED before MF, deferred only. Neither is implemented here. Both literal kernel
intervals remain INDETERMINATE, never PASS. Offline MF needs the complete independently accepted
containment prerequisite and its own later package/pre-use/assignment. NativeAudioQualified=false;
DPAPI/pairing, encrypted Windows system audio, five stereo conditions, L/R,>=10min/repeated cleanup
and finalP03 remain open. Conductor owns publication, execution assignments and subsequent gates.
