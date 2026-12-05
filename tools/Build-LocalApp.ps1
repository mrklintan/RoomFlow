#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$SourceRoot = (Split-Path $PSScriptRoot -Parent),
    [Parameter(Mandatory)][string]$OutputRoot,
    [Parameter(Mandatory)][string]$CargoExecutable,
    [Parameter(Mandatory)][string]$CargoHome,
    [Parameter(Mandatory)][string]$RustCompiler,
    [Parameter(Mandatory)][string]$RustupHome
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceRoot).Path
$output = [IO.Path]::GetFullPath($OutputRoot)
if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or $output.StartsWith('\\')) {
    throw 'OutputRoot must be a new absolute local directory.'
}
if (Test-Path -LiteralPath $output) { throw 'OutputRoot already exists; prior candidates are never overwritten.' }
if ($output.Equals($source, [StringComparison]::OrdinalIgnoreCase) -or
    $output.StartsWith($source.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputRoot must be outside the source tree so generated files cannot become source inputs.'
}
foreach ($inputFile in @($CargoExecutable, $RustCompiler)) {
    if (-not (Test-Path -LiteralPath $inputFile -PathType Leaf)) { throw 'A requested compiler executable is missing.' }
}
foreach ($inputDirectory in @($CargoHome, $RustupHome)) {
    if (-not (Test-Path -LiteralPath $inputDirectory -PathType Container)) { throw 'A requested private toolchain/cache directory is missing.' }
}
foreach ($path in @($output, $source)) {
    for ($part = $path; $part; $part = Split-Path -Path $part -Parent) {
        if ((Test-Path -LiteralPath $part) -and ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Build source and output ancestors must not be reparse points.'
        }
    }
}
$excluded = '(^|/)(\.git|artifacts|bin|obj|target|node_modules|__pycache__)(/|$)|\.pyc$'
function Get-SourceManifest {
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($source)
    $files = [Collections.Generic.List[object]]::new()
    while ($pending.Count) {
        foreach ($entry in Get-ChildItem -LiteralPath $pending.Pop() -Force) {
            $relative = [IO.Path]::GetRelativePath($source, $entry.FullName).Replace('\', '/')
            if ($relative -match $excluded) { continue }
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Source inputs must be ordinary files and directories.' }
            if ($entry.PSIsContainer) { $pending.Push($entry.FullName); continue }
            $files.Add([ordered]@{ Path = $relative; Bytes = $entry.Length; Sha256 = (Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash })
        }
    }
    @($files.ToArray() | Sort-Object { $_.Path })
}
function Write-Json([object]$Value, [string]$Path) {
    $json = ConvertTo-Json -InputObject $Value -Depth 8
    [IO.File]::WriteAllText($Path, ($json.Replace("`r`n", "`n") + "`n"), [Text.UTF8Encoding]::new($false))
}
function Assert-X64Pe([string]$Path) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.ReadUInt16() -ne 0x5a4d) { throw 'Executable has no DOS header.' }
        $reader.BaseStream.Position = 0x3c
        $offset = $reader.ReadInt32()
        if ($offset -lt 64 -or $offset -gt $reader.BaseStream.Length - 24) { throw 'Invalid PE header offset.' }
        $reader.BaseStream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) { throw 'Expected a PE x64 executable.' }
    } finally { $reader.Dispose() }
}
$commands = [Collections.Generic.List[object]]::new()
$evidence = Join-Path $output 'evidence'
$publish = Join-Path $output 'publish/win-x64'
New-Item -ItemType Directory -Path $evidence | Out-Null
function Invoke-BuildCommand([string]$Name, [string]$Executable, [string[]]$Arguments) {
    $log = Join-Path $evidence ($Name + '.log')
    & $Executable @Arguments 2>&1 | Tee-Object -FilePath $log | Out-Host
    $code = $LASTEXITCODE
    $commands.Add([ordered]@{ Executable = $Executable; Arguments = $Arguments; ExitCode = $code })
    Write-Json @($commands.ToArray()) (Join-Path $evidence 'commands.json')
    if ($code -ne 0) { throw "$Name failed with exit code $code. Candidate is incomplete." }
}
$environmentNames = @('CARGO_HOME', 'CARGO_TARGET_DIR', 'RUSTC', 'RUSTUP_HOME', 'RUSTFLAGS', 'DOTNET_CLI_TELEMETRY_OPTOUT')
$saved = @{}
foreach ($name in $environmentNames) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
Push-Location $source
try {
    $env:CARGO_HOME = (Resolve-Path -LiteralPath $CargoHome).Path
    $env:CARGO_TARGET_DIR = Join-Path $output 'native-target'
    $env:RUSTC = (Resolve-Path -LiteralPath $RustCompiler).Path
    $env:RUSTUP_HOME = (Resolve-Path -LiteralPath $RustupHome).Path
    $env:RUSTFLAGS = '-C target-feature=+crt-static'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    Invoke-BuildCommand 'cargo-version' $CargoExecutable @('--version')
    Invoke-BuildCommand 'rustc-version' $RustCompiler @('--version', '--verbose')
    Invoke-BuildCommand 'dotnet-environment' 'dotnet' @('--info')
    $before = Get-SourceManifest
    Write-Json $before (Join-Path $evidence 'source-manifest.json')
    $sourceHash = (Get-FileHash -LiteralPath (Join-Path $evidence 'source-manifest.json') -Algorithm SHA256).Hash
    $manifest = Join-Path $source 'native/openair/Cargo.toml'
    $nativeArguments = @('--manifest-path', $manifest, '-p', 'roomflow-host', '--locked', '--offline')
    Invoke-BuildCommand 'native-dependencies' $CargoExecutable (@('tree') + $nativeArguments + @('-e', 'normal', '--prefix', 'none'))
    $tree = Get-Content -LiteralPath (Join-Path $evidence 'native-dependencies.log') -Raw
    if ($tree -match '(?im)^fdk(?:-aac(?:-sys)?)?\s+v') { throw 'FDK must not be selected in the RoomFlow host dependency tree.' }
    if ($tree -notmatch '(?im)^openair-audio-codec\s+v') { throw 'The selected audio-codec dependency was not recorded.' }
    Invoke-BuildCommand 'native-build' $CargoExecutable (@('build') + $nativeArguments + @('--release'))
    Invoke-BuildCommand 'managed-restore' 'dotnet' @('restore', 'RoomFlow.slnx', '--locked-mode')
    Invoke-BuildCommand 'managed-publish' 'dotnet' @('publish', 'src/RoomFlow.App/RoomFlow.App.csproj', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '--no-restore', '--output', $publish)
    $qualification = Join-Path $output 'qualification/win-x64'
    Invoke-BuildCommand 'qualification-publish' 'dotnet' @('publish', 'tools/app-qualification/RoomFlow.AppQualification.csproj', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '--no-restore', '--output', $qualification)
    Assert-X64Pe (Join-Path $qualification 'RoomFlow.AppQualification.exe')
    $qualificationManifest = @(Get-ChildItem -LiteralPath $qualification -Recurse -File | Sort-Object FullName | ForEach-Object {
        [ordered]@{ Path = [IO.Path]::GetRelativePath($qualification, $_.FullName).Replace('\', '/'); Bytes = $_.Length; Sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    })
    Write-Json $qualificationManifest (Join-Path $evidence 'qualification-manifest.json')
    $hostSource = Join-Path $env:CARGO_TARGET_DIR 'release/roomflow-host.exe'
    Assert-X64Pe $hostSource
    Copy-Item -LiteralPath $hostSource -Destination (Join-Path $publish 'roomflow-host.exe')
    New-Item -ItemType Directory -Path (Join-Path $publish 'notices') | Out-Null
    Copy-Item -LiteralPath (Join-Path $source 'native/openair/LICENSE') -Destination (Join-Path $publish 'notices/OpenAir-LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $source 'native/openair/Cargo.lock') -Destination (Join-Path $evidence 'Cargo.lock')
    Write-Json ([ordered]@{
        Schema = 1; Executable = 'roomflow-host.exe'
        Sha256 = (Get-FileHash -LiteralPath (Join-Path $publish 'roomflow-host.exe') -Algorithm SHA256).Hash
        Protocol = 1; Backend = 'mf-aac'; SourceManifestSha256 = $sourceHash
    }) (Join-Path $publish 'roomflow-host-manifest.json')
    $after = Get-SourceManifest
    Write-Json $after (Join-Path $evidence 'source-manifest-after.json')
    if ((Get-FileHash -LiteralPath (Join-Path $evidence 'source-manifest-after.json') -Algorithm SHA256).Hash -ne $sourceHash) {
        throw 'Source changed during compilation. This candidate cannot establish an exact source build.'
    }
    & (Join-Path $source 'tools/Verify-Publish.ps1') -PublishPath $publish -EvidencePath $evidence
    Write-Json ([ordered]@{
        Schema = 1; SourceManifestSha256 = $sourceHash; Backend = 'mf-aac'; StaticCrtRequested = $true
        NativeExecutableStarted = $false; AppStarted = $false; AudioTested = $false; Uploaded = $false
        Scope = 'Private local compile and package inspection only. No native, capture, routing, protocol or listening acceptance.'
    }) (Join-Path $evidence 'local-build-result.json')
    Write-Host "Local candidate built without activation: $publish"
} finally {
    Pop-Location
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
