#requires -Version 7.0
param([Parameter(Mandatory)][string]$EvidencePath)
$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetFullPath($EvidencePath)) ('graph-fixtures-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force|Out-Null
$results=[Collections.Generic.List[object]]::new()
function Case([string]$Name,[bool]$Pass,[scriptblock]$Mutate) {
    $names=@('openair-cli','openair-client','openair-audio-codec','openair-audio-rtp','openair-tui')
    $packages=@($names|ForEach-Object {[pscustomobject]@{id=$_;name=$_;version='0.1.0'}})
    $nodes=@(foreach($packageName in $names){
        $edges=@()
        if($packageName -eq 'openair-cli') { $edges=@($names[1..4]|ForEach-Object{[pscustomobject]@{pkg=$_}}) }
        [pscustomobject]@{id=$packageName;features=@();deps=$edges}
    })
    $m=[pscustomobject]@{packages=$packages;resolve=[pscustomobject]@{nodes=$nodes}}
    $i=[pscustomobject]@{freshTarget=$true;target='x86_64-pc-windows-msvc';mode='alac';files=@([pscustomobject]@{path='x86_64-pc-windows-msvc/release/openair.exe';bytes=10;sha256=('A'*64)})}
    $tree='openair-cli v0.1.0'
    & $Mutate $m $i ([ref]$tree)
    $dir=Join-Path $root $Name
    New-Item -ItemType Directory -Path $dir|Out-Null
    $m|ConvertTo-Json -Depth 12|Set-Content (Join-Path $dir 'metadata.json')
    $i|ConvertTo-Json -Depth 8|Set-Content (Join-Path $dir 'inventory.json')
    $tree|Set-Content (Join-Path $dir 'tree.txt')
    $ok=$true
    try { $null=& (Join-Path $PSScriptRoot 'Assert-AlacGraph.ps1') -MetadataPath (Join-Path $dir 'metadata.json') -TreePath (Join-Path $dir 'tree.txt') -InventoryPath (Join-Path $dir 'inventory.json') } catch { $ok=$false }
    if($ok -ne $Pass){throw "Unexpected graph guard result: $Name"}
    $results.Add([ordered]@{name=$Name;expectedAccepted=$Pass;actualAccepted=$ok;passed=$true})
}
Case 'complete-synthetic-graph' $true {param($m,$i,$t)}
Case 'unreachable-lock-package-is-not-active' $true {param($m,$i,$t) $m.packages += [pscustomobject]@{id='fdk';name='fdk-aac';version='0.8.0'}}
Case 'missing-resolve' $false {param($m,$i,$t) $m.resolve=$null}
Case 'missing-required-input' $false {param($m,$i,$t) $m.resolve.nodes[0].deps=@($m.resolve.nodes[0].deps|Where-Object pkg -NE 'openair-audio-codec')}
Case 'active-fdk' $false {param($m,$i,$t) $m.packages += [pscustomobject]@{id='fdk';name='fdk-aac-sys';version='0.5.0'}; $m.resolve.nodes += [pscustomobject]@{id='fdk';features=@();deps=@()}; $m.resolve.nodes[0].deps += [pscustomobject]@{pkg='fdk'}}
Case 'aac-feature' $false {param($m,$i,$t) $m.resolve.nodes[1].features=@('aac')}
Case 'dangling-edge' $false {param($m,$i,$t) $m.resolve.nodes[0].deps += [pscustomobject]@{pkg='missing'}}
Case 'fdktree' $false {param($m,$i,$t) $t.Value += "`nfdk-aac-sys v0.5.0"}
Case 'native-fdk' $false {param($m,$i,$t) $i.files += [pscustomobject]@{path='release/fdk-aac.lib';bytes=20;sha256=('B'*64)}}
Case 'stale-target' $false {param($m,$i,$t) $i.freshTarget=$false}
Case 'wrong-target' $false {param($m,$i,$t) $i.target='x86_64-unknown-linux-gnu'}
Case 'no-binary' $false {param($m,$i,$t) $i.files=@()}
Case 'empty-binary' $false {param($m,$i,$t) $i.files[0].bytes=0}
Case 'bad-native-hash' $false {param($m,$i,$t) $i.files[0].sha256='bad'}
Case 'empty-build-script-output' $true {param($m,$i,$t) $i.files += [pscustomobject]@{path='x86_64-pc-windows-msvc/release/build/example/output';bytes=0;sha256=('C'*64)}}
Case 'non-numeric-size' $false {param($m,$i,$t) $i.files[0].bytes='not-a-size'}
Case 'inventory-traversal' $false {param($m,$i,$t) $i.files += [pscustomobject]@{path='../unrelated.lib';bytes=20;sha256=('B'*64)}}
$results|ConvertTo-Json -Depth 5|Set-Content (Join-Path ([IO.Path]::GetFullPath($EvidencePath)) 'graph-guard-tests.json')
[pscustomobject]@{cases=$results.Count;passed=$results.Count;scope='Synthetic file-only fixtures; no Cargo/compiler, executable, socket or audio activity.'}
