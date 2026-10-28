# Dispatch through installed Codex CLI
No model pre-test: waived by Michael. `codex exec --help` inspected 2026-10-28; no worker executed for migration.
Primary executable is installed Codex; use Get-Command codex rather than hardcoding versioned installation path.
CLI accepts --model, --config, --sandbox, --approve-for-me, --cd, --json, --output-last-message and stdin prompt.
Explicit effort uses model_reasoning_effort config. Allow-list ONLY low, medium, high.
Do not use --dangerously-bypass-approvals-and-sandbox, danger-full-access, --ignore-rules or alternate accounts.
Keep workspace-write and automatic approval review. No --add-dir outside the approved checkout/artifact scope.
If effective permissions would be broader than the WP, stop and report; do not silently widen them.

## Invocation pattern (not executed during setup)
Prepare exact WP branch/worktree without overwriting changes; fresh coder context per WP.
Run from the assigned checkout; max two independent doing packages, default one.
```powershell
$selectedModel = 'gpt-6.1-sol'
$selectedEffort = 'medium'
if ($selectedEffort -notin @('low','medium','high')) { throw 'Michael effort cap: high' }
$promptText = 'Read docs/ai/STATE.md, docs/ai/roles/coder.md and docs/ai/work/WP-001.md; execute only the assigned scope. Save the handoff at every real stop.'
# Use argument arrays and an explicit per-WP working directory; redirect logs to ignored artifacts/ai/WP-001/.
$promptText | codex exec --cd $checkout --model $selectedModel -c "model_reasoning_effort=$selectedEffort" --approve-for-me --json --output-last-message $lastMessage -
```
This is a verified-help command pattern, not a tested successful dispatch or runtime-model proof.
After approval conductor creates a bounded launcher that captures PID/exit/JSONL/final path and role configuration.
Use --worktree only when an isolated checkout is needed; never have coder/reviewer mutate the same checkout.
Reviewer gets a NEW `codex exec` invocation with reviewer.md/WP/exact branch+revision; no `resume`, `fork` or coder transcript.
Corrections may resume the coder context only when scope/revision and five-round budget still match.
Reviewer gets the complete neutral package/WP and own tests, never coder handoff/reasoning.
Record requested model/effort immediately and observed runtime values only if exposed in session events.
Polling: inspect saved process/last-message/handoff, not full JSONL every turn; 15-minute watchdog retained.
No cross-chat sends are necessary for returns. A rejected prior chat message stays recorded as rejected.
On worker crash/hang/missing handoff: one context-safe restart only; consumed native calls are never rerun.
Native WP workers that cannot obtain required permissions stop with a handoff; no unsandboxed retry workaround.
Conductor owns the launch and receives file handoffs; Michael need not transfer text between sessions.

## Active bounded launcher
Run roles/Run-Worker.ps1 with Role, WorkId, Checkout C:\Git\RoomFlow-Workflow, Model and Effort.
It rejects effort above high, captures requested configuration/PID/exit/log/handoff, and never starts a product/native runner.
This is the real WP dispatch, not a model pre-test. The first WP-001 reviewer uses gpt-6.1-sol / medium.
Michael requested visible worker terminals on 2026-10-28. NEXT launches use Start-Process -WindowStyle Normal (no hidden window); worker stdout is shown and logged. Do not restart an active worker for visibility. Conductor reads receipt/handoff routinely.

Michael 2026-10-28: future worker terminals remain visible but MUST omit -NoExit. Close automatically after launcher finishes; preserve file logs/receipt/handoff. Do not append exit to worker prompts. Completed older idle terminal windows can be closed safely.

Michael2026-10-28: when a NEW concrete approval/action is required from Michael, play one short local Windows system alert with System.Media.SystemSounds.Exclamation.Play(). Do not beep on every unchanged watchdog tick or retry repeatedly. Report only that playback was requested unless Michael confirms hearing it. This permission is only for approval notifications, never product/music/native audio qualification.

Updated notification preference: Michael confirmed outputs/approval-alert.wav is audible. For each NEW approval request, use SoundPlayer.PlaySync() on C:\Users\Admin\Documents\Codex\2026-10-25\ap\outputs\approval-alert.wav exactly TWICE with250ms between. Use ordinary Windows context if sandbox playback is inaudible. No volume/device changes. Do not repeat on unchanged watchdog ticks; Windows Exclamation scheme was inaudible and is superseded.
