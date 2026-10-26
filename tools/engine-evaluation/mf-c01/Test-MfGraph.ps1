#requires -Version 7.0
param([Parameter(Mandatory)][string]$EvidencePath,[Parameter(Mandatory)][string]$CandidatePath)
$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetFullPath($EvidencePath)) ('mf-graph-fixtures-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force|Out-Null
$results=[Collections.Generic.List[object]]::new()
function Case([string]$CaseName,[bool]$Pass,[scriptblock]$Mutate,[string]$SourceFault=''){
    $names=@('openair-cli','openair-client','openair-tui','openair-audio-rtp','openair-audio-codec','windows')
    $packages=@($names|ForEach-Object {[pscustomobject]@{id=$_;name=$_;version=if($_ -eq 'windows'){'0.54.0'}else{'0.1.0'}}})
    $nodes=@(foreach($packageName in $names){
        $features=@('aac','mf-aac');if($packageName -eq 'windows'){$features=@('Win32_Foundation','Win32_System_Com','Win32_Media_MediaFoundation')}
        $deps=@();if($packageName -eq 'openair-cli'){$deps=@($names[1..5]|ForEach-Object{[pscustomobject]@{pkg=$_}})}
        [pscustomobject]@{id=$packageName;features=$features;deps=$deps}
    })
    $m=[pscustomobject]@{packages=$packages;resolve=[pscustomobject]@{nodes=$nodes}}
    $i=[pscustomobject]@{freshTarget=$true;target='x86_64-pc-windows-msvc';mode='mf';files=@([pscustomobject]@{path='x86_64-pc-windows-msvc/release/openair.exe';bytes=10;sha256=('A'*64)})}
    $tree='openair-cli v0.1.0'
    &$Mutate $m $i ([ref]$tree)
    $dir=Join-Path $root $CaseName
    New-Item -ItemType Directory -Path $dir|Out-Null
    $source=$CandidatePath
    if($SourceFault){
        $source=Join-Path $dir 'source'
        foreach($file in @('crates/client/src/lib.rs','crates/audio-codec/src/lib.rs','crates/audio-codec/src/mf_native.rs','crates/audio-codec/src/mf_backend.rs','apps/cli/src/main.rs')){
            $destination=Join-Path $source $file
            New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force|Out-Null
            Copy-Item -LiteralPath (Join-Path $CandidatePath $file) -Destination $destination
        }
        if($SourceFault -eq 'stub'){[IO.File]::WriteAllText((Join-Path $source 'crates/client/src/lib.rs'),'pub fn stream_audio_buffered_multi() { /* disabled */ }')}
        if($SourceFault -eq 'active-cli'){[IO.File]::WriteAllText((Join-Path $source 'apps/cli/src/main.rs'),'fn main() { /* guard absent */ }')}
        if($SourceFault -in @('early-close-return','first-receiver-only','missing-ended-state')){
            $clientPath=Join-Path $source 'crates/client/src/lib.rs'
            $client=[IO.File]::ReadAllText($clientPath)
            $old= switch($SourceFault){
                'early-close-return' {'let encoder_close_result = encoder.close();'}
                'first-receiver-only' {'for r in &mut group {'}
                'missing-ended-state' {'s.mark_ended();'}
            }
            $new= switch($SourceFault){
                'early-close-return' {'let encoder_close_result = encoder.close()?;'}
                'first-receiver-only' {'for r in group.iter_mut().take(1) {'}
                'missing-ended-state' {'/* end state skipped */'}
            }
            if(-not $client.Contains($old)){throw 'R03 fixture mutation did not match the reviewed source.'}
            [IO.File]::WriteAllText($clientPath,$client.Replace($old,$new))
        }
    }
    $m|ConvertTo-Json -Depth 12|Set-Content (Join-Path $dir 'metadata.json')
    $i|ConvertTo-Json -Depth 8|Set-Content (Join-Path $dir 'inventory.json')
    $tree|Set-Content (Join-Path $dir 'tree.txt')
    $accepted=$true
    try{$null=& (Join-Path $PSScriptRoot 'Assert-MfGraph.ps1') -MetadataPath (Join-Path $dir 'metadata.json') -TreePath (Join-Path $dir 'tree.txt') -InventoryPath (Join-Path $dir 'inventory.json') -CandidatePath $source}catch{$accepted=$false}
    if($accepted -ne $Pass){throw "Unexpected MF graph result: $CaseName"}
    $results.Add([ordered]@{name=$CaseName;expectedAccepted=$Pass;actualAccepted=$accepted;passed=$true})
}
Case 'retained-mf-buffered-positive' $true {param($m,$i,$t)}
Case 'optional-unreachable-fdk' $true {param($m,$i,$t) $m.packages += [pscustomobject]@{id='fdk';name='fdk-aac';version='0.8.0'}}
Case 'reachable-fdk' $false {param($m,$i,$t) $m.packages += [pscustomobject]@{id='fdk';name='fdk-aac-sys';version='0.5.0'};$m.resolve.nodes += [pscustomobject]@{id='fdk';features=@();deps=@()};$m.resolve.nodes[0].deps += [pscustomobject]@{pkg='fdk'}}
Case 'wrong-backend' $false {param($m,$i,$t) $m.resolve.nodes[4].features=@('aac','fdk-aac')}
Case 'both-backends' $false {param($m,$i,$t) $m.resolve.nodes[1].features += 'fdk-aac'}
Case 'disabled-stub-feature' $false {param($m,$i,$t) $m.resolve.nodes[1].features=@('mf-aac')}
Case 'missing-rtp-input' $false {param($m,$i,$t) $m.resolve.nodes[0].deps=@($m.resolve.nodes[0].deps|Where-Object pkg -NE 'openair-audio-rtp')}
Case 'missing-client-input' $false {param($m,$i,$t) $m.resolve.nodes[0].deps=@($m.resolve.nodes[0].deps|Where-Object pkg -NE 'openair-client')}
Case 'missing-mf-binding-feature' $false {param($m,$i,$t) $m.resolve.nodes[5].features=@('Win32_Foundation','Win32_System_Com')}
Case 'wrong-binding-version' $false {param($m,$i,$t) $m.packages[5].version='0.61.0'}
Case 'dangling-edge' $false {param($m,$i,$t) $m.resolve.nodes[0].deps += [pscustomobject]@{pkg='absent'}}
Case 'missing-resolve' $false {param($m,$i,$t) $m.resolve=$null}
Case 'fdk-tree' $false {param($m,$i,$t) $t.Value += "`nfdk-aac-sys v0.5.0"}
Case 'fdk-native-output' $false {param($m,$i,$t) $i.files += [pscustomobject]@{path='release/fdk_aac.lib';bytes=100;sha256=('B'*64)}}
Case 'wrong-mode' $false {param($m,$i,$t) $i.mode='alac'}
Case 'stale-target' $false {param($m,$i,$t) $i.freshTarget=$false}
Case 'empty-binary' $false {param($m,$i,$t) $i.files[0].bytes=0}
Case 'bad-inventory-hash' $false {param($m,$i,$t) $i.files[0].sha256='bad'}
Case 'disabled-stub-source' $false {param($m,$i,$t)} 'stub'
Case 'missing-inactive-cli' $false {param($m,$i,$t)} 'active-cli'
Case 'close-error-before-cleanup' $false {param($m,$i,$t)} 'early-close-return'
Case 'not-every-receiver-finished' $false {param($m,$i,$t)} 'first-receiver-only'
Case 'missing-final-statistics-state' $false {param($m,$i,$t)} 'missing-ended-state'
$results|ConvertTo-Json -Depth 5|Set-Content (Join-Path ([IO.Path]::GetFullPath($EvidencePath)) 'mf-graph-guard-tests.json')
[pscustomobject]@{cases=$results.Count;passed=$results.Count;scope='Synthetic file/source graph fixtures only. No Rust,COM,MF or candidate execution.'}
