#requires -Version 7.0
param([Parameter(Mandatory)][string]$UpstreamCommit)
$ErrorActionPreference='Stop'
$m=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'research-manifest.json') -Raw|ConvertFrom-Json
$p=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'OpenAir-mf.lock-provenance.json') -Raw|ConvertFrom-Json
$binding=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'windows-0.54.0-source-receipt.json') -Raw|ConvertFrom-Json
if($UpstreamCommit -ne 'f874469faf8228f4620abc3cfd3fecc19907bb0a' -or $m.schemaVersion -ne 1 -or $m.experiment -ne 'MF-C01' -or $m.upstreamCommit -ne $UpstreamCommit -or $p.schemaVersion -ne 1 -or $p.experiment -ne 'MF-C01' -or $p.upstreamCommit -ne $UpstreamCommit){throw 'MF source/provenance schema mismatch.'}
if($m.files.Count -ne 16 -or $m.localResearchCommit -notmatch '^[0-9a-f]{40}$' -or $m.originalLicenseGitBlob -ne 'f288702d2fa16d3cdf0035b15a9fcbc552cd88e7'){throw 'MF source manifest/license mismatch.'}
$seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($file in $m.files){if(-not $file.path -or [IO.Path]::IsPathRooted($file.path) -or $file.path.Contains('\') -or $file.path -match '(^|/)\.\.(/|$)' -or -not $seen.Add($file.path) -or $file.gitBlob -notmatch '^[0-9a-f]{40}$'){throw 'Invalid MF expected source blob/path.'}}
$original=& (Join-Path (Split-Path $PSScriptRoot -Parent) 'Verify-PinnedLock.ps1') -LockPath (Join-Path (Split-Path $PSScriptRoot -Parent) 'OpenAir.Cargo.lock') -ProvenancePath (Join-Path (Split-Path $PSScriptRoot -Parent) 'OpenAir.lock-provenance.json') -Candidate OpenAir -SourceCommit $UpstreamCommit
if($original.lockSha256 -ne $m.originalLockSha256 -or $p.originalLockSha256 -ne $m.originalLockSha256 -or $p.derivedLockSha256 -ne $m.derivedLockSha256 -or $p.patchSha256 -ne $m.patchSha256 -or $p.packages -ne 286 -or $p.changes.Count -ne 1 -or $p.changes[0].package -ne 'openair-audio-codec' -or $p.changes[0].newRegistryPackages -ne 0 -or $p.changes[0].addedDependencies.Count -ne 1 -or $p.changes[0].addedDependencies[0] -ne 'windows 0.54.0' -or $p.allExistingRegistryVersionsSourcesChecksumsUnchanged -ne $true){throw 'MF derived-lock provenance mismatch.'}
foreach($entry in @(@('OpenAir-mf-c01.patch',$m.patchSha256),@('OpenAir-mf.Cargo.lock',$m.derivedLockSha256))){if($entry[1] -notmatch '^[0-9A-Fa-f]{64}$' -or (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $entry[0]) -Algorithm SHA256).Hash -ne $entry[1]){throw 'MF patch/derived-lock bytes mismatch.'}}
if($binding.version -ne '0.54.0' -or $m.bindingVersion -ne '0.54.0' -or $binding.sha256 -ne '9252E5725DBED82865AF151DF558E754E4A3C2C30818359EB17465F1346A1B49' -or $binding.sha256 -ne $m.bindingCrateSha256 -or $binding.checksumVerified -ne $true -or $binding.executed -ne $false){throw 'MF pinned binding receipt mismatch.'}
[pscustomobject]@{manifest=$m;derivedLockSha256=$m.derivedLockSha256;patchSha256=$m.patchSha256;parentLockSha256=$original.lockSha256;
    parentProvenanceSha256=$original.provenanceSha256;derivedProvenanceSha256=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'OpenAir-mf.lock-provenance.json') -Algorithm SHA256).Hash}
