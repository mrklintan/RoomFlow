#requires -Version 7.0
param([Parameter(Mandatory)][string]$MetadataPath,[Parameter(Mandatory)][string]$TreePath,
    [Parameter(Mandatory)][string]$InventoryPath,[Parameter(Mandatory)][string]$CandidatePath)
$ErrorActionPreference='Stop'
$source=& (Join-Path $PSScriptRoot 'Assert-MfSource.ps1') -CandidatePath $CandidatePath
$m=Get-Content -LiteralPath $MetadataPath -Raw|ConvertFrom-Json
$inventory=Get-Content -LiteralPath $InventoryPath -Raw|ConvertFrom-Json
$tree=[IO.File]::ReadAllText((Resolve-Path -LiteralPath $TreePath))
if(-not $m.packages -or -not $m.resolve.nodes){throw 'MF target graph missing.'}
$packages=@{};$nodes=@{}
foreach($p in $m.packages){if(-not $p.id -or $packages.ContainsKey($p.id)){throw 'Invalid/duplicate package.'};$packages[$p.id]=$p}
foreach($n in $m.resolve.nodes){if(-not $n.id -or $nodes.ContainsKey($n.id)){throw 'Invalid/duplicate node.'};$nodes[$n.id]=$n}
$roots=@($m.packages|Where-Object name -EQ 'openair-cli')
if($roots.Count -ne 1 -or $roots[0].version -ne '0.1.0'){throw 'Unexpected MF root.'}
$queue=[Collections.Generic.Queue[string]]::new();$queue.Enqueue($roots[0].id)
$seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
while($queue.Count){
    $id=$queue.Dequeue();if(-not $seen.Add($id)){continue}
    if(-not $packages.ContainsKey($id) -or -not $nodes.ContainsKey($id)){throw 'MF dangling dependency edge.'}
    if($packages[$id].name -match '^fdk-aac(?:-sys)?$'){throw 'MF target reaches FDK.'}
    foreach($d in $nodes[$id].deps){if(-not $d.pkg){throw 'Missing edge package.'};$queue.Enqueue($d.pkg)}
}
foreach($required in @('openair-cli','openair-client','openair-tui','openair-audio-rtp','openair-audio-codec')){
    $active=@($seen|Where-Object {$packages[$_].name -eq $required})
    if($active.Count -ne 1){throw 'MF is missing a required real buffered compile input.'}
    $features=$nodes[$active[0]].features
    if('aac' -notin $features -or 'mf-aac' -notin $features -or 'fdk-aac' -in $features){throw 'Wrong MF/backend feature state; disabled stubs are not accepted.'}
}
$windows=@($seen|Where-Object {$packages[$_].name -eq 'windows'})
if($windows.Count -ne 1 -or $packages[$windows[0]].version -ne '0.54.0'){throw 'Wrong MF binding version.'}
foreach($feature in @('Win32_Foundation','Win32_System_Com','Win32_Media_MediaFoundation')){if($feature -notin $nodes[$windows[0]].features){throw 'MF/COM binding feature absent.'}}
if($tree -notmatch '^openair-cli v0\.1\.0' -or $tree -match '(?i)fdk[-_]aac'){throw 'MF tree missing or includes FDK.'}
if($inventory.mode -ne 'mf' -or $inventory.freshTarget -ne $true -or $inventory.target -ne 'x86_64-pc-windows-msvc' -or -not $inventory.files.Count){throw 'Wrong/missing MF fresh output inventory.'}
if(-not @($inventory.files|Where-Object {$_.path -eq 'x86_64-pc-windows-msvc/release/openair.exe' -and $_.bytes -gt 0}).Count){throw 'MF compile binary missing/empty.'}
foreach($file in $inventory.files){
    if(-not $file.path -or [IO.Path]::IsPathRooted($file.path) -or $file.path.Contains('\') -or $file.path -match '(^|/)\.\.(/|$)|(?i)fdk[-_]aac' -or $file.sha256 -notmatch '^[0-9a-fA-F]{64}$' -or ($file.bytes -isnot [long] -and $file.bytes -isnot [int]) -or $file.bytes -lt 0){throw 'Malformed/FDK MF output inventory.'}
}
[pscustomobject]@{activePackages=$seen.Count;mode='mf';bufferedAacEnabled=$true;mfBackendEnabled=$true;fdkReachable=$false;source=$source;
    scope='Selected graph/source/fresh compiler outputs only; inactive entry/LTO may remove imports. No activation, complete linked SBOM or runtime support claimed.'}
