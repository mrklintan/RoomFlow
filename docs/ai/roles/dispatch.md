# Dispatch through installed Codex CLI
Michael waived worker pre-tests. Inspect installed `codex exec --help` or metadata only when needed.
Use Get-Command codex; do not hardcode a versioned installation path.
One project conductor owns dispatch, corrections, publication and merge; max two independent WPs, default one.
Explicit model and effort per task: low/medium/high only, high for substantial tasks with a recorded reason.
Requested configuration and exposed runtime configuration are separate; unexposed runtime values stay unknown.
No automatic worker restart/retest for visibility or metadata. No duplicate active worker.

## Bounded launcher
Run `docs/ai/roles/Run-Worker.ps1` with Role, WorkId, Checkout, Model, Effort and Phase.
Checkout is exactly C:\Git\RoomFlow-Workflow; the last CURRENT phase override must name the exact role and phase.
Earlier CURRENT headings are historical. Conductor updates the neutral CURRENT dispatch before a new role/phase.
The launcher pins the work-file hash, records requested configuration/PID/log/exit/handoff, and reserves its receipt exclusively.
It passes --approve-for-me, which the installed CLI describes as workspace-write with automatic approval review;
effort is a quoted TOML string. Do not also pass --sandbox: the actual installed CLI rejected that combination
before AI execution (WP-002 reviewer-native-preuse stderr.log, exit 2). Help lists options but does not validate
their coexistence. Preserve that failure; argument fixtures are inert checks, not proof of runtime permissions.
Requested flags do not establish effective runtime configuration; inspect exposed permissions and stop on excess.
Its only extra writable source roots are WP-000 Workflow-Audit, WP-002 RoomFlow-WP002, and the WP-001
Diagnostic checkout for diagnostic/package-preuse phases. They must exist and the WP must authorize their use.
The launcher is an AI dispatch tool, never independent product/native/test authority. No paths supplied by callers.
ApprovedDeadlinePaths is retained only to reject consumed legacy replacement scopes; it never adds paths.
Future scopes outside this mapping require a reviewed launcher change, not an improvised --add-dir.
Do not use bypass flags, danger-full-access, --ignore-rules, alternate accounts or broader effective permissions.
If actual effective permissions exceed the WP, stop and report. A tool refusal is evidence, never a bypass invitation.

Use a visible ordinary PowerShell terminal: Start-Process -WindowStyle Normal, WITHOUT -NoExit; auto-close on finish.
Preserve logs, receipt and handoff. Do not append exit to worker prompts or restart active workers for visibility.
The launcher reads canonical STATE, role and WP; assigned source checkout is explicit. Runtime snapshots in an
isolated governance candidate may lag live WP status. They are not current policy or product acceptance evidence.
Reviewers get a NEW invocation, exact branch/revision/DoD and neutral original evidence; no resume/fork/coder transcript.
Coders implement AND test. Corrections may reuse the coder only within the explicit scope and round budget.
For NEW WPs: coder result -> independent review/corrections -> conductor verifies unchanged exact SHA, handoff,
tests/current CI and applicable gates -> publication/merge. No acknowledgement-only coder turn after approval.
Legacy immutable approvals, reports and consumed scopes remain unchanged.

## Return and monitoring
Exact phase handoff path overrides generic role naming. Handoffs must be nonempty and <=40 lines.
A nonzero CLI exit remains failed even with a handoff; missing/invalid handoffs require conductor reconciliation.
Fallback BLOCKED handoff never means worker acceptance. Inspect receipt as well as the handoff.
Returns are files, never cross-chat sends. On crash/hang/missing handoff, at most one context-safe restart after
conductor reconciliation; do not overwrite a receipt/handoff or renew a consumed native call.
Poll current receipt/process/final/handoff and current CI every FIVE minutes; stay quiet when unchanged.
Do not reread full JSONL or repeat unaffected checks routinely. No automatic sixth review round.

For each NEW concrete Michael approval/action, use the confirmed local approval-alert.wav with SoundPlayer.PlaySync()
exactly TWICE, 250ms apart, no volume/device changes. The confirmed path is
C:\Users\Admin\Documents\Codex\2026-10-25\ap\outputs\approval-alert.wav.
Do not repeat while unchanged/pending. This supersedes Windows Exclamation; no playback during static workflow tests.
Notification permission supplies no product/audio/native qualification or executor-refusal bypass.
