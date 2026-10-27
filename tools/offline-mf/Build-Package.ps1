#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ToolchainReceipt)
$ErrorActionPreference='Stop'
& python (Join-Path $PSScriptRoot 'Build-Package.py') --toolchain-receipt $ToolchainReceipt
if($LASTEXITCODE){throw "Offline MF static package build failed ($LASTEXITCODE)."}
