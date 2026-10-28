param(
 [Parameter(Mandatory)][ValidateSet('coder','reviewer')][string]$Role,
 [Parameter(Mandatory)][ValidatePattern('^WP-[0-9]{3}$')][string]$WorkId,
 [Parameter(Mandatory)][string]$Checkout,
 [Parameter(Mandatory)][ValidateSet('gpt-6.1-sol','gpt-6.1-terra','gpt-6-astra','gpt-6-luna')][string]$Model,
 [Parameter(Mandatory)][ValidateSet('low','medium','high')][string]$Effort,
 [switch]$ApprovedDeadlinePaths,
 [ValidateSet('actual-result','diagnostic','package-preuse','diagnostic-consumer')][string]$Phase
)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($Checkout)
if($root -ne 'C:\Git\RoomFlow-Workflow'){throw 'Unapproved workflow checkout'}
$ai=Join-Path $root 'docs\ai'
$work=Join-Path $ai ('work\'+$WorkId+'.md')
if(-not(Test-Path -LiteralPath $work)){throw 'Missing work package'}
$jobSuffix=if($Phase){$Role+'-'+$Phase}else{$Role}
$job=Join-Path $root ('artifacts\ai\'+$WorkId+'\'+$jobSuffix)
[IO.Directory]::CreateDirectory($job)|Out-Null
$receipt=Join-Path $job 'dispatch.json'
if(Test-Path -LiteralPath $receipt){throw 'Existing worker dispatch: inspect its state before any restart'}
$handoffSuffix=if($Role -eq 'reviewer'){'review'}else{'coder'}
if($Phase){$handoffSuffix+='-'+$Phase}
$handoff=Join-Path $ai ('handoff\'+$WorkId+'-'+$handoffSuffix+'.md')
if(Test-Path -LiteralPath $handoff){throw 'Existing handoff must be reconciled, never silently overwritten on restart'}
$state=[ordered]@{workId=$WorkId;role=$Role;requestedModel=$Model;requestedEffort=$Effort;runtimeModel=$null;runtimeEffort=$null;pid=$PID;startedUtc=[DateTime]::UtcNow.ToString('o');status='starting';exitCode=$null;handoff=$handoff;log=(Join-Path $job 'events.jsonl');lastMessage=(Join-Path $job 'last-message.txt')}
function Save-Receipt { $state|ConvertTo-Json -Depth 5|Set-Content -LiteralPath $receipt -Encoding UTF8 }
Save-Receipt
$promptText="You are the $Role for $WorkId. Read docs/ai/STATE.md first, then docs/ai/roles/$Role.md and docs/ai/work/$WorkId.md; execute only its CURRENT phase. Michael approved this file-based workflow, explicit per-task model/effort and reading its listed private local evidence; no pre-test. Do not read archive, old chats or coder narrative/handoff as a reviewer. Save your <=40-line own handoff at exact path $handoff at every real stop (exact phase path overrides generic role naming) and return one completion line. Do not send cross-chat messages. Only the exact CURRENT WP phase and reviewed dispatch may authorize native execution; audio/network remain forbidden. Requested model=$Model effort=$Effort; report actual runtime configuration only if exposed, otherwise unknown. Hard effort cap high."
$promptText|Set-Content -LiteralPath (Join-Path $job 'prompt.txt') -Encoding UTF8
$exe=(Get-Command codex -ErrorAction Stop).Source
$arguments=@('exec','--cd',$root,'--model',$Model,'-c',('model_reasoning_effort="'+$Effort+'"'),'--approve-for-me','--json','--output-last-message',$state.lastMessage,'-')
if($Phase -in @('diagnostic','package-preuse')){
 if($WorkId -ne 'WP-001'){throw 'Diagnostic checkout authorized only for WP-001 explicit extra cycle'}
 $diagnosticRoot='C:\Git\RoomFlow-Diagnostic'
 if(-not(Test-Path -LiteralPath $diagnosticRoot)){throw 'Missing isolated diagnostic checkout'}
 $arguments+=@('--add-dir',$diagnosticRoot)
 $state['sourceCheckout']=$diagnosticRoot;Save-Receipt
}
if($ApprovedDeadlinePaths){
 if($Role -ne 'coder' -or $WorkId -ne 'WP-001'){throw 'Additional paths authorized only for WP-001 coder Deadline replacement'}
 $approvedPaths=@('C:\Users\Admin\Documents\Codex\2026-10-27\roomflow-kodbyggare-2\work\blocked-control-e4db9c2\Deadline','C:\Git\RoomFlow\artifacts\containment-evidence')
 foreach($approvedPath in $approvedPaths){$arguments+=@('--add-dir',$approvedPath)}
 $state['approvedWritablePaths']=$approvedPaths;Save-Receipt
}
try {
 $state.status='running';Save-Receipt
 $promptText|& $exe @arguments 2> (Join-Path $job 'stderr.log') | Tee-Object -FilePath $state.log
 $state.exitCode=$LASTEXITCODE
 $state.status=if(Test-Path -LiteralPath $handoff){'handoff_ready'}elseif($LASTEXITCODE -eq 0){'completed_missing_handoff'}else{'failed'}
} catch {
 $state.status='failed';$state.exitCode=-1
 $_.Exception.Message|Set-Content -LiteralPath (Join-Path $job 'launcher-error.txt') -Encoding UTF8
} finally {
 $state['finishedUtc']=[DateTime]::UtcNow.ToString('o');Save-Receipt
 if(-not(Test-Path -LiteralPath $handoff)){
  @("# $WorkId - $Role handoff","Status: BLOCKED - launcher exit $($state.exitCode); worker produced no handoff.","Requested: $Model / $Effort. Runtime model/effort: unknown.","Execution log: $($state.log)","No runtime approval or automatic retry inferred. Conductor must inspect the exact failure.")|Set-Content -LiteralPath $handoff -Encoding UTF8
 }
}
