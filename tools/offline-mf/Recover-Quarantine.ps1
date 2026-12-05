# HELD: no caller in product, observer or builder. No native calls or process cleanup.
# Separately reviewed exact source/run recovery and conductor one-use authority required.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Authorization, [Parameter(Mandatory)][string]$AuthorizationSha256)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Require([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Shape($Value, [string]$Fields) {
    Require ($null -ne $Value -and (($Value.PSObject.Properties.Name | Sort-Object) -join ',') -ceq (($Fields.Split(' ') | Sort-Object) -join ',')) 'Recovery schema mismatch.'
}
function LocalPath([string]$Path, [string]$Root) {
    $resolved = [IO.Path]::GetFullPath($Path)
    Require ($resolved.StartsWith($Root + '\', [StringComparison]::OrdinalIgnoreCase)) 'Recovery path outside assigned evidence root.'
    for ($part = $resolved; $part; $part = [IO.Path]::GetDirectoryName($part)) {
        if (Test-Path -LiteralPath $part) { Require (((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) 'Reparse recovery path rejected.' }
    }
    $resolved
}
$workspace = 'C:\Git\RoomFlow-WP003'
$evidenceRoot = Join-Path $workspace 'artifacts\offline-mf-evidence'
Require ($AuthorizationSha256 -cmatch '^[A-F0-9]{64}$' -and (Hash $Authorization) -ceq $AuthorizationSha256) 'Authorization pin mismatch.'
$auth = Get-Content -LiteralPath $Authorization -Raw | ConvertFrom-Json
Shape $auth 'schema scope source run case manifestSha256 markerSha256 acceptancePath acceptanceSha256 output allowRecovery attempts'
Require ($auth.schema -eq 1 -and $auth.allowRecovery -is [bool] -and $auth.allowRecovery -and $auth.attempts -eq 1) 'No one-use recovery authority.'
Require ($auth.source -cmatch '^[a-f0-9]{40}$' -and $auth.manifestSha256 -cmatch '^[A-F0-9]{64}$' -and $auth.markerSha256 -cmatch '^[A-F0-9]{64}$') 'Invalid recovery binding.'
$runId = [Guid]::ParseExact($auth.run, 'D'); Require ($runId -ne [Guid]::Empty) 'Empty recovery run.'
Require ($auth.scope -ceq ('WP003.mf-r03.Recovery.' + $auth.run + '.' + $auth.source)) 'Wrong recovery scope.'
Require ($auth.case -cin @('UncertainCleanup','OwnerDeathAfterCreation','OwnerDeathBeforeResume','OwnerDeathPrePermit')) 'Case cannot recover.'
Require ((Hash $auth.acceptancePath) -ceq $auth.acceptanceSha256) 'Independent acceptance changed.'
$accepted = Get-Content -LiteralPath $auth.acceptancePath -Raw | ConvertFrom-Json
Shape $accepted 'schema verdict source run case manifestSha256 markerSha256 outerIdentity processes originals allObservationsSettled parallelOwnerExcluded'
Require ($accepted.schema -eq 1 -and $accepted.verdict -ceq 'APPROVED_EXACT_QUARANTINE_RECOVERY_PREUSE' -and
    $accepted.allObservationsSettled -is [bool] -and $accepted.allObservationsSettled -and
    $accepted.parallelOwnerExcluded -is [bool] -and $accepted.parallelOwnerExcluded) 'No independent settled acceptance.'
foreach ($field in @('source','run','case','manifestSha256','markerSha256')) { Require ($auth.$field -ceq $accepted.$field) 'Acceptance binding mismatch.' }
$manifestPath = Join-Path $workspace ('artifacts\run\offline-mf\' + $auth.source + '\win-x64\offline-mf-manifest.json')
Require ((Hash $manifestPath) -ceq $auth.manifestSha256) 'Source package mismatch.'
$roles = @('Outer','Owner','Root'); if ($auth.case -ceq 'OwnerDeathPrePermit') { $roles += 'Leaf' }
Require ((($accepted.processes.Role | Sort-Object) -join ',') -ceq (($roles | Sort-Object) -join ',')) 'Incomplete retained identity set.'
foreach ($process in $accepted.processes) {
    Shape $process 'Role ProcessId CreationTime Signalled ExitCode ExitTime ReleasedAt'
    Require ($process.ProcessId -gt 0 -and $process.CreationTime -gt 0 -and $process.Signalled -is [bool] -and $process.Signalled -and
        $null -ne $process.ExitCode -and $process.ExitTime -gt $process.CreationTime -and $process.ReleasedAt -gt 0) 'Retained exit/release incomplete.'
}
Require (@($accepted.processes | ForEach-Object { $_.ProcessId }).Count -eq @($accepted.processes.ProcessId | Select-Object -Unique).Count) 'Duplicate process role.'
# The independent report must use the conductor retained OUTER launch handle, not PID absence.
$outerProcess = $accepted.processes | Where-Object Role -CEQ 'Outer'
Shape $accepted.outerIdentity 'ProcessId CreationTime'
Require ($outerProcess.ProcessId -eq $accepted.outerIdentity.ProcessId -and $outerProcess.CreationTime -eq $accepted.outerIdentity.CreationTime -and $outerProcess.ExitCode -eq 0) 'Outer process not settled.'
$originals = @{}
foreach ($original in $accepted.originals) {
    Shape $original 'Name Path Bytes Sha256'
    $path = LocalPath $original.Path $evidenceRoot
    Require (-not $originals.ContainsKey($original.Name) -and (Get-Item -LiteralPath $path).Length -eq $original.Bytes -and (Hash $path) -ceq $original.Sha256) 'Original pin changed.'
    $originals[$original.Name] = $path
}
foreach ($name in @('request.json','launch.json','outer-result.json','coverage-0.json')) { Require ($originals.ContainsKey($name)) 'Missing original.' }
$request = Get-Content -LiteralPath $originals['request.json'] -Raw | ConvertFrom-Json
$result = Get-Content -LiteralPath $originals['outer-result.json'] -Raw | ConvertFrom-Json
$launch = Get-Content -LiteralPath $originals['launch.json'] -Raw | ConvertFrom-Json
foreach ($bound in @($request,$result,$launch)) {
    Require ($bound.Run.Run -ceq $auth.run -and $bound.Run.Case -ceq $auth.case -and $bound.Run.Source -ceq $auth.source -and
        $bound.Run.Manifest -ceq $auth.manifestSha256 -and $bound.Run.Observer.ProcessId -eq $outerProcess.ProcessId -and
        $bound.Run.Observer.CreationTime -eq $outerProcess.CreationTime) 'Original run/observer mismatch.'
}
$ownerProcess = $accepted.processes | Where-Object Role -CEQ 'Owner'
Require ($launch.Owner.ProcessId -eq $ownerProcess.ProcessId -and $launch.Owner.CreationTime -eq $ownerProcess.CreationTime -and
    $result.OwnerCode -eq $ownerProcess.ExitCode -and $result.OwnerExitTime -eq $ownerProcess.ExitTime) 'Owner retained exit mismatch.'
Require ($result.AcceptedObservedScopeOnly -is [bool] -and $result.AcceptedObservedScopeOnly -and -not $result.ForcedCleanup -and
    $result.ExclusionMarkerBytes -eq 32 -and $result.ExclusionMarkerSha256 -ceq $auth.markerSha256 -and $result.ReplacementRejectedAfter) 'Quarantine original not independently recoverable.'
$childProcesses = @($accepted.processes | Where-Object { $_.Role -cin @('Root','Leaf') })
Require ($result.Children.Count -eq $childProcesses.Count) 'Retained child gap.'
foreach ($child in $result.Children) {
    $match = @($childProcesses | Where-Object { $_.ProcessId -eq $child.Identity.ProcessId -and $_.CreationTime -eq $child.Identity.CreationTime -and $_.ExitCode -eq $child.Code -and $_.ExitTime -eq $child.ExitTime -and $_.ReleasedAt -eq $child.ReleasedAt })
    Require ($match.Count -eq 1) 'Child retained original mismatch.'
}
$output = LocalPath $auth.output $evidenceRoot
Require (-not (Test-Path -LiteralPath $output)) 'Recovery output already exists; no retry.'
[void][IO.Directory]::CreateDirectory($output)
# Consumes only when explicitly executed later with the reviewed authority. Never executed by preparation/tests.
$claim = [IO.FileStream]::new((Join-Path $output 'consumed.json'), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try { $claimBytes = [Text.Encoding]::UTF8.GetBytes(($auth | ConvertTo-Json -Depth 12)); $claim.Write($claimBytes, 0, $claimBytes.Length); $claim.Flush($true) } finally { $claim.Dispose() }
$markerPath = Join-Path $workspace 'artifacts\containment-evidence\.execution.lock'
[void](LocalPath $markerPath (Join-Path $workspace 'artifacts'))
$marker = [IO.FileStream]::new($markerPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
try {
    Require ($marker.Length -eq 32) 'Marker length changed.'
    $bytes = [byte[]]::new(32); $marker.ReadExactly($bytes, 0, 32)
    Require ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ceq $auth.markerSha256) 'Marker owner changed.'
    $pre = [IO.FileStream]::new((Join-Path $output 'pre-marker.bin'), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $pre.Write($bytes, 0, $bytes.Length); $pre.Flush($true) } finally { $pre.Dispose() }
    # Same exclusively held file object; never delete/recreate it or erase a different owner.
    $marker.SetLength(0); $marker.Flush($true)
    Require ($marker.Length -eq 0) 'Post-marker uncertain.'
    [IO.File]::WriteAllBytes((Join-Path $output 'post-marker.bin'), [byte[]]::new(0))
    [IO.File]::WriteAllText((Join-Path $output 'recovery-result.json'), (@{ Schema=1; Source=$auth.source; Run=$auth.run; AuthorizationSha256=$AuthorizationSha256; AcceptanceSha256=$auth.acceptanceSha256; PreMarkerSha256=$auth.markerSha256; PostMarkerBytes=0; NextExecutionAuthorized=$false } | ConvertTo-Json))
} finally { $marker.Dispose() }
# Independent recovery-result acceptance is STILL required before any later case/Codec.
