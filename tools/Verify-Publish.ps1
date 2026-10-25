#requires -Version 7.0
param([Parameter(Mandatory)][string]$PublishPath, [Parameter(Mandatory)][string]$EvidencePath)
$ErrorActionPreference = 'Stop'
$publishRoot = (Resolve-Path -LiteralPath $PublishPath).Path
New-Item -ItemType Directory -Path $EvidencePath -Force | Out-Null
$required = @('RoomFlow.App.exe', 'RoomFlow.App.dll', 'RoomFlow.App.runtimeconfig.json',
    'RoomFlow.App.deps.json', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll',
    'System.Private.CoreLib.dll', 'PresentationFramework.dll', 'PresentationCore.dll', 'WindowsBase.dll')
foreach ($file in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $publishRoot $file) -PathType Leaf)) { throw "Missing runtime file: $file" }
}
$config = Get-Content -LiteralPath (Join-Path $publishRoot 'RoomFlow.App.runtimeconfig.json') -Raw | ConvertFrom-Json
if ($config.runtimeOptions.framework -or $config.runtimeOptions.frameworks) { throw 'Framework-dependent runtimeconfig is not accepted.' }
$frameworks = @($config.runtimeOptions.includedFrameworks)
foreach ($name in @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')) {
    $framework = @($frameworks | Where-Object name -EQ $name)
    if ($framework.Count -ne 1 -or $framework[0].version -notmatch '^10\.0\.\d+$') { throw "Missing .NET 10 included framework: $name" }
}
$exe = Join-Path $publishRoot 'RoomFlow.App.exe'
$stream = [IO.File]::OpenRead($exe)
$reader = [IO.BinaryReader]::new($stream)
try {
    $stream.Position = 0x3c
    $stream.Position = $reader.ReadInt32()
    if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) { throw 'Apphost is not a PE x64 executable.' }
} finally { $reader.Dispose() }
$manifest = @(Get-ChildItem -LiteralPath $publishRoot -Recurse -File | Sort-Object FullName | ForEach-Object {
    [ordered]@{ path = [IO.Path]::GetRelativePath($publishRoot, $_.FullName).Replace('\', '/'); bytes = $_.Length;
        sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
})
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $EvidencePath 'publish-manifest.json') -Encoding utf8
[ordered]@{ platform = 'win-x64'; selfContained = $true; includedFrameworks = $frameworks;
    requiredFiles = $required; fileCount = $manifest.Count; signed = $false;
    scope = 'P01 file inspection only; clean-machine acceptance remains P08.' } |
    ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $EvidencePath 'publish-verification.json') -Encoding utf8
Write-Host "Verified self-contained win-x64 publish: $($manifest.Count) files."
