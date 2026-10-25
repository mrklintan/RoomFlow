#requires -Version 7.0
param([Parameter(Mandatory)][string]$EvidencePath)
$ErrorActionPreference='Stop'
$base=Split-Path $PSScriptRoot -Parent
$root=Join-Path ([IO.Path]::GetFullPath($EvidencePath)) ('mf-input-fixtures-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force|Out-Null
$results=[Collections.Generic.List[object]]::new()
foreach($case in @('valid','patch-bytes','derived-lock-bytes','wrong-source','missing-provenance','schema','binding-sha','new-registry-package','wrong-parent','missing-parent-provenance')){
    $parent=Join-Path $root $case;$dir=Join-Path $parent 'mf-c01'
    New-Item -ItemType Directory -Path $dir -Force|Out-Null
    foreach($name in @('Verify-PinnedLock.ps1','OpenAir.Cargo.lock','OpenAir.lock-provenance.json')){Copy-Item -LiteralPath (Join-Path $base $name) -Destination (Join-Path $parent $name)}
    foreach($name in @('Verify-MfInputs.ps1','research-manifest.json','OpenAir-mf.lock-provenance.json','OpenAir-mf-c01.patch','OpenAir-mf.Cargo.lock','windows-0.54.0-source-receipt.json')){Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $dir $name)}
    $upstream='f874469faf8228f4620abc3cfd3fecc19907bb0a'
    if($case -eq 'patch-bytes'){[IO.File]::AppendAllText((Join-Path $dir 'OpenAir-mf-c01.patch'),'tamper')}
    if($case -eq 'derived-lock-bytes'){[IO.File]::AppendAllText((Join-Path $dir 'OpenAir-mf.Cargo.lock'),'tamper')}
    if($case -eq 'wrong-source'){$upstream='0'*40}
    if($case -eq 'missing-provenance'){Rename-Item -LiteralPath (Join-Path $dir 'OpenAir-mf.lock-provenance.json') -NewName 'missing.json'}
    if($case -eq 'missing-parent-provenance'){Rename-Item -LiteralPath (Join-Path $parent 'OpenAir.lock-provenance.json') -NewName 'missing.json'}
    if($case -in @('schema','new-registry-package','wrong-parent')){
        $p=Join-Path $dir 'OpenAir-mf.lock-provenance.json';$v=Get-Content $p -Raw|ConvertFrom-Json
        if($case -eq 'schema'){$v.schemaVersion=2}
        if($case -eq 'new-registry-package'){$v.changes[0].newRegistryPackages=1}
        if($case -eq 'wrong-parent'){$v.originalLockSha256='0'*64}
        $v|ConvertTo-Json -Depth 8|Set-Content $p
    }
    if($case -eq 'binding-sha'){$p=Join-Path $dir 'windows-0.54.0-source-receipt.json';$v=Get-Content $p -Raw|ConvertFrom-Json;$v.sha256='0'*64;$v|ConvertTo-Json -Depth 8|Set-Content $p}
    $accepted=$true
    try{$null=& (Join-Path $dir 'Verify-MfInputs.ps1') -UpstreamCommit $upstream}catch{$accepted=$false}
    if($accepted -ne ($case -eq 'valid')){throw "Unexpected MF input result: $case"}
    $results.Add([ordered]@{name=$case;accepted=$accepted;passed=$true})
}
$results|ConvertTo-Json -Depth 5|Set-Content (Join-Path ([IO.Path]::GetFullPath($EvidencePath)) 'mf-input-guard-tests.json')
[pscustomobject]@{cases=$results.Count;passed=$results.Count;scope='File-only source/patch/lock/provenance/binding guards; no tool install or native activation.'}
