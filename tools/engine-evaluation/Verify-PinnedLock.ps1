#requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$LockPath,
    [Parameter(Mandatory)][string]$ProvenancePath,
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$SourceCommit
)
$ErrorActionPreference = 'Stop'
$pin = Get-Content -LiteralPath $ProvenancePath -Raw | ConvertFrom-Json
if ($pin.schemaVersion -ne 1 -or $pin.candidate -cne $Candidate -or $pin.sourceCommit -cne $SourceCommit -or
    $pin.rust -cne '1.99.1' -or $pin.target -cne 'x86_64-pc-windows-msvc' -or
    $pin.lockSha256 -notmatch '^[A-Fa-f0-9]{64}$') { throw 'Pinned lock provenance does not match the requested source/toolchain.' }
$hash = (Get-FileHash -LiteralPath $LockPath -Algorithm SHA256).Hash
if ($hash -ne $pin.lockSha256) { throw 'Pinned lock hash differs from the reviewed artifact.' }
[pscustomobject]@{ lockSha256=$hash; provenanceSha256=(Get-FileHash -LiteralPath $ProvenancePath -Algorithm SHA256).Hash }
