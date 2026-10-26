# Root-only protocol negatives — unexecuted source/package candidate

Assignment implement:7f53ebecab5f4d34118138765b2e87c954ac92be:root-protocol-negatives admits exactly seven new cases below. Existing Inspection/Cancellation/Deadline semantics remain. Original7f53 actual acceptances stay exact-source/observed-scope only; this new package requires independent review, subsequent handoff, publication/current CI and separate actual assignments. No execution authority is granted here.

Manifestv6 has an exact ordered ten-policy set: Inspection, Cancellation, Deadline, ChildCrash, MalformedControl, WrongNonce, WrongRequest, WrongPid, PeerPidMismatch, PeerSessionMismatch, each suffixed `.RootHelperOnly.v1`. Observer/owner/helper/lease/request agree. Every other enum, --leaf, descendants/death and legacy observer remain held; old v5 payload remains immutable.

| Case | Actual fault proof and intended outcome | Prefix / final | Required milestones |
|---|---|---|---|
| ChildCrash | Helper validates actual Inspect, records entry, self-exits17; Failed/Control/PeerExited; actual retained exit17 | baseline/after-creation/before-resume/pre-inspect /4 | Admission+HelloSent/Accepted+InspectSent+RootExited; no InspectAccepted |
| MalformedControl | Validated Hello, fixed one-byte invalid JSON frame; ProtocolRejected/Control/InvalidControlFrame | baseline/after-creation/before-resume /3 | Admission+HelloSent+RootExited; no HelloAccepted/InspectSent/Accepted |
| WrongNonce | Only response SessionId changed by deterministic one-bit flip; ReplyNonceMismatch | same /3 | same |
| WrongRequest | Only response RequestId changed to5; ReplyRequestMismatch | same /3 | same |
| WrongPid | Only response ProcessId changed to rootPID+1; ReplyProcessMismatch | same /3 | same |
| PeerPidMismatch | Actual existing OS peer/root/session/liveness checks succeed, only expected PID perturbed; ProtocolRejected/PipePeer/PeerPidMismatch | same /3 | RootExited; no Admission/Hello/Inspect |
| PeerSessionMismatch | Same actual checks, only expected session perturbed; ProtocolRejected/PipePeer/PeerSessionMismatch | same /3 | same |

Helper `protocol-fault-entry.json` binds existing launch receipt/root creation identity to actual validated Hello/Inspect and isolated mutation predicate; it logs no nonce/SID/packet bytes. No new helper native query is needed: existing owner launch identity is read and actual self PID checked. Helper reply fault entry is prepared before writing; **preparation alone never qualifies**. Owner independently records the actual caught decode/reply-validation reason/stage/tick. Entry plus observed matching rejection, reached milestones and lifetime/exit proof establish installed fault. Peer entry uses already queried OS facts and actual comparison result, not a configured reason; naturally wrong/dead peers mean ExpectedFaultNotInstalled. No new query API, rights or enumeration.

ChildCrash uses self-only Environment.Exit(17) after validated Inspect/entry. Returning through pipe disposal could otherwise let owner cleanup race and replace17 with Job-stop code. Only actual owner+observer exit17 qualifies; entry/EOF alone is insufficient. Other six require exit0x504F33. No auxiliary role or external kill right.

Cleanup writes bound `protocol-fault-observation.json` and `protocol-transition.json`; standalone/embedded equality and original-arm agreement across existing reached checkpoints are mandatory. Transition freezes actual Hello/Inspect writes, original20s due, first ExplicitStop/latch, drained I/O and absent cancellation timer. Protocol errors must precede stop; no watchdog/cancellation/setup/other reason can qualify. Missing/contradictory proof fails even when physically reaped.

All cases retain R06/R07 primary-work/final-secondary cause fidelity and R08 empty baseline. Exact one pinned RootHelper lifetime, stable complete prefix inventories/independent coverage/no omissions, matching actual owner/observer exits, both reference sets released before final empty Job(total1/active0/listed0/ledger1), and all resources are required. No unreached phase is invented. Inspection still requires six/final6; blocked cases four/final4 and their existing proof. Protocol traces cannot substitute across policies.

No change to detached native descriptor/handles/rights/caps, independent original20s work/no reset, one3s first-stop reap/no retry,30s owner/35s observer,2active/512MiB,4identities/8snapshots/32KiB/1024path,1s individual/2s aggregate ack and500ms terminal. Fault file work runs on helper/control/cleanup paths, never watchdog; overruns reject. Pure/file tests and compile/package validation do not establish actual behavior.

Shared CLI/policy/accounting/admission changes require separately reviewed regression assignments for affected existing cases on the new package; none run now. Descendant and historical two-child before-permit death remain required before MF; literal kernel intervals remain INDETERMINATE. Full containment/MF/audio/hardware/finalP03 gates remain open.
