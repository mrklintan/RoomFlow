param(
    [Parameter(Mandatory)][ValidateSet('coder','reviewer')][string]$Role,
    [Parameter(Mandatory)][ValidatePattern('^WP-[0-9]{3}$')][string]$WorkId,
    [Parameter(Mandatory)][string]$Checkout,
    [Parameter(Mandatory)][ValidateSet('gpt-6.1-sol','gpt-6.1-terra','gpt-6-sol','gpt-6-astra','gpt-6-luna')][string]$Model,
    [Parameter(Mandatory)][ValidateSet('low','medium','high')][string]$Effort,
    [Parameter(Mandatory)][ValidatePattern('^[a-z][a-z0-9-]*$')][string]$Phase,
    [switch]$ApprovedDeadlinePaths
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($Checkout).TrimEnd('\')
if ($root -ne 'C:\Git\RoomFlow-Workflow') { throw 'Unapproved workflow checkout' }
if ($ApprovedDeadlinePaths) { throw 'Legacy Deadline replacement is consumed; no renewed writable paths' }
$ai = Join-Path $root 'docs\ai'
$work = Join-Path $ai ('work\' + $WorkId + '.md')
if (-not (Test-Path -LiteralPath $work -PathType Leaf)) { throw 'Missing work package' }
$workText = Get-Content -LiteralPath $work -Raw
$current = @([regex]::Matches($workText, '(?m)^## CURRENT[^\r\n]*'))
if ($current.Count -eq 0 -or $current[-1].Value -notmatch ('^## CURRENT phase override: ' + [regex]::Escape($Role + ' ' + $Phase) + '(?:\s|$)')) {
    throw 'Role/phase does not match the last CURRENT phase override'
}
$sourceRoot = $root
if ($WorkId -eq 'WP-000') {
    # Bounded workflow family; the last CURRENT override still authorizes the exact role/phase.
    if ($Phase -notmatch '^workflow-(?:completion|publication|r0[2-5])$') { throw 'WP-000 only permits completion, publication or workflow correction rounds r02-r05' }
    $sourceRoot = 'C:\Git\RoomFlow-Workflow-Audit'
} elseif ($WorkId -eq 'WP-002') {
    $sourceRoot = 'C:\Git\RoomFlow-WP002'
} elseif ($WorkId -eq 'WP-001' -and $Phase -in @('diagnostic','package-preuse')) {
    $sourceRoot = 'C:\Git\RoomFlow-Diagnostic'
}
if (-not (Test-Path -LiteralPath $sourceRoot -PathType Container)) { throw 'Missing assigned source checkout' }
$roleFile = Join-Path $ai ('roles\' + $Role + '.md')
if (-not (Test-Path -LiteralPath $roleFile -PathType Leaf)) { throw 'Missing role instructions' }
$handoffSuffix = if ($Role -eq 'reviewer') { 'review' } else { 'coder' }
$handoff = Join-Path $ai ('handoff\' + $WorkId + '-' + $handoffSuffix + '-' + $Phase + '.md')
if (Test-Path -LiteralPath $handoff) { throw 'Existing handoff must be reconciled, never silently overwritten on restart' }
$job = Join-Path $root ('artifacts\ai\' + $WorkId + '\' + $Role + '-' + $Phase)
$receipt = Join-Path $job 'dispatch.json'
if (Test-Path -LiteralPath $receipt) { throw 'Existing worker dispatch: inspect its state before any restart' }
$exe = (Get-Command codex -ErrorAction Stop).Source
[IO.Directory]::CreateDirectory($job) | Out-Null
# Exclusive reservation prevents two simultaneous dispatches of this role/phase.
$reservation = [IO.File]::Open($receipt, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
$reservation.Dispose()
$state = [ordered]@{
    workId=$WorkId; role=$Role; phase=$Phase; requestedModel=$Model; requestedEffort=$Effort
    runtimeModel=$null; runtimeEffort=$null; sourceCheckout=$sourceRoot
    workSha256=(Get-FileHash -LiteralPath $work -Algorithm SHA256).Hash
    pid=$PID; startedUtc=[DateTime]::UtcNow.ToString('o'); status='starting'; exitCode=$null
    handoff=$handoff; log=(Join-Path $job 'events.jsonl'); lastMessage=(Join-Path $job 'last-message.txt')
}
function Save-Receipt { $state | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $receipt -Encoding UTF8 }
$promptText = "You are the $Role for $WorkId. Read $ai\STATE.md first, then $roleFile and $work; execute only its CURRENT phase $Phase. Assigned source checkout: $sourceRoot. Michael approved this file-based workflow, explicit per-task model/effort and reading its listed private local evidence; no pre-test. Do not read archive, old chats or coder narrative/handoff as a reviewer. Save your <=40-line own handoff at exact path $handoff at every real stop (exact phase path overrides generic role naming) and return one completion line. Do not send cross-chat messages. Only the exact CURRENT WP phase and reviewed dispatch may authorize native execution; audio/network remain forbidden. Requested model=$Model effort=$Effort; report actual runtime configuration only if exposed, otherwise unknown. Hard effort cap high."
# --approve-for-me selects workspace-write plus automatic review; explicit --sandbox conflicts in the installed CLI.
$arguments = @('exec','--cd',$root,'--model',$Model,'-c',('model_reasoning_effort="' + $Effort + '"'),'--approve-for-me','--json','--output-last-message',$state.lastMessage)
if ($sourceRoot -ne $root) { $arguments += @('--add-dir',$sourceRoot) }
$arguments += '-'
try {
    Save-Receipt
    $promptText | Set-Content -LiteralPath (Join-Path $job 'prompt.txt') -Encoding UTF8
    $state.status = 'running'; Save-Receipt
    $promptText | & $exe @arguments 2> (Join-Path $job 'stderr.log') | Tee-Object -FilePath $state.log
    $state.exitCode = $LASTEXITCODE
    if ($LASTEXITCODE -ne 0) { $state.status = 'failed' }
    elseif (-not (Test-Path -LiteralPath $handoff)) { $state.status = 'completed_missing_handoff' }
    elseif (@(Get-Content -LiteralPath $handoff).Count -gt 40 -or (Get-Item -LiteralPath $handoff).Length -eq 0) { $state.status = 'invalid_handoff' }
    else { $state.status = 'handoff_ready' }
} catch {
    $state.status = 'failed'; $state.exitCode = -1
    $_.Exception.Message | Set-Content -LiteralPath (Join-Path $job 'launcher-error.txt') -Encoding UTF8
} finally {
    $state['finishedUtc'] = [DateTime]::UtcNow.ToString('o'); Save-Receipt
    if (-not (Test-Path -LiteralPath $handoff)) {
        @("# $WorkId - $Role handoff", "Status: BLOCKED - launcher status $($state.status), exit $($state.exitCode); worker produced no handoff.",
          "Requested: $Model / $Effort. Runtime model/effort: unknown.", "Execution log: $($state.log)",
          'No runtime approval or automatic retry inferred. Conductor must inspect the exact failure.') |
            Set-Content -LiteralPath $handoff -Encoding UTF8
    }
}
if ($state.status -ne 'handoff_ready') { throw "Worker stopped: $($state.status); inspect $receipt" }
