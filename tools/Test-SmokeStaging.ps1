#requires -Version 7.0
param([Parameter(Mandatory)][string]$EvidencePath)
$ErrorActionPreference = 'Stop'
$root = Join-Path (Split-Path $PSScriptRoot -Parent) ('artifacts/staging-tests-' + [guid]::NewGuid().ToString('N'))
$fakeRepo = Join-Path $root 'fixture'
$publish = Join-Path $root 'publish'
$fakeTools = Join-Path $fakeRepo 'tools'
$runRoot = Join-Path $fakeRepo 'artifacts/run/win-x64'
New-Item -ItemType Directory -Path $fakeTools,$publish,(Join-Path $publish 'nested') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Smoke-App.ps1') -Destination $fakeTools
$script = Join-Path $fakeTools 'Smoke-App.ps1'
[IO.File]::WriteAllText((Join-Path $publish 'RoomFlow.App.exe'), 'Synthetic fixture. Never executed.')
[IO.File]::WriteAllText((Join-Path $publish 'nested/data.txt'), 'expected')
$manifest = @(Get-ChildItem -LiteralPath $publish -Recurse -File | ForEach-Object {
    [ordered]@{ path=[IO.Path]::GetRelativePath($publish,$_.FullName); bytes=$_.Length;
        sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
})
$results = [Collections.Generic.List[object]]::new()
function New-Case([string]$Name) {
    $path = Join-Path $root $Name
    New-Item -ItemType Directory -Path $path | Out-Null
    $manifest | ConvertTo-Json | Set-Content (Join-Path $path 'publish-manifest.json') -Encoding utf8
    return $path
}
function Stage([string]$Evidence) { & $script -PublishPath $publish -EvidencePath $Evidence -SourceCommit ('0' * 40) -StageOnly }
function Expect-Failure([string]$Name,[string]$Evidence,[string]$Message) {
    $failure = $null
    try { Stage $Evidence } catch { $failure = $_.Exception.Message }
    if (-not $failure -or $failure -notlike $Message) { throw "Negative staging case failed: $Name" }
    $results.Add([ordered]@{case=$Name; passed=$true})
}
Stage (New-Case 'exact-copy')
$report = Get-Content (Join-Path $root 'exact-copy/smoke-staging.json') -Raw | ConvertFrom-Json
if (-not $report.stageOnly -or -not $report.allHashesMatch -or $report.fileCount -ne 2 -or
    (Test-Path (Join-Path $root 'exact-copy/app-smoke.json'))) { throw 'Stage-only incorrectly reports app smoke.' }
$results.Add([ordered]@{case='exact_manifest_copy_without_launch'; passed=$true})
[IO.File]::WriteAllText((Join-Path $runRoot 'old.dll'),'stale')
Stage (New-Case 'remove-stale')
if (Test-Path (Join-Path $runRoot 'old.dll')) { throw 'Old runtime file survived staging.' }
$results.Add([ordered]@{case='stale_files_removed'; passed=$true})
$tampered = New-Case 'tampered-source'
[IO.File]::WriteAllText((Join-Path $publish 'nested/data.txt'),'wrong---')
Expect-Failure 'tampered_source_rejected' $tampered '*hash or path differs*'
[IO.File]::WriteAllText((Join-Path $publish 'nested/data.txt'),'expected')
$extra = New-Case 'extra-source'
[IO.File]::WriteAllText((Join-Path $publish 'extra.dll'),'extra')
Expect-Failure 'unmanifested_file_rejected' $extra '*file count differs*'
Remove-Item -LiteralPath (Join-Path $publish 'extra.dll')
$escape = New-Case 'escaping-manifest'
@([ordered]@{path='../escape.exe'; bytes=1; sha256=('0' * 64)}) | ConvertTo-Json -AsArray |
    Set-Content (Join-Path $escape 'publish-manifest.json') -Encoding utf8
Expect-Failure 'escaping_manifest_rejected' $escape '*Invalid or duplicate*'
$parallel = New-Case 'parallel-lock'
$lock = [IO.File]::Open((Join-Path $fakeRepo 'artifacts/run/.smoke.lock'),[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
try { Expect-Failure 'concurrent_staging_rejected' $parallel '*Another smoke staging/run*' } finally { $lock.Dispose() }
Expect-Failure 'previous_evidence_preserved' (Join-Path $root 'exact-copy') '*previous smoke evidence is immutable*'
[ordered]@{tests=$results; passed=$results.Count; failed=0; fixtureRoot=$root;
    scope='Synthetic file/locking tests only; StageOnly never executes the synthetic apphost or opens network sockets.'} |
    ConvertTo-Json -Depth 5 | Set-Content (Join-Path $EvidencePath 'smoke-staging-tests.json') -Encoding utf8
Write-Host "Smoke staging: $($results.Count) file/locking cases passed without app launch."
