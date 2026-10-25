#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = (Get-Location).Path
$evidence = Join-Path $root 'evidence'
New-Item -ItemType Directory -Path $evidence -Force | Out-Null
& rustup toolchain install 1.99.1 --profile minimal --target x86_64-pc-windows-msvc 2>&1 | Tee-Object (Join-Path $evidence 'rustup.log')
if ($LASTEXITCODE -ne 0) { throw 'Pinned official Rust toolchain installation failed.' }
& rustc +1.99.1 -vV | Set-Content (Join-Path $evidence 'rustc.txt')
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
& $vswhere -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -format json |
    Set-Content (Join-Path $evidence 'cpp-toolchain.json')
Push-Location (Join-Path $root 'candidate')
try {
    $sha = (& git rev-parse HEAD).Trim()
    if ($sha -ne $env:CANDIDATE_SHA) { throw 'Candidate source pin mismatch.' }
    $savedLock = Join-Path $root ('roomflow/tools/engine-evaluation/' + $env:CANDIDATE_NAME + '.Cargo.lock')
    $lockOrigin = 'upstream'
    $pinnedProvenanceHash = $null
    if (Test-Path -LiteralPath $savedLock) {
        $provenancePath = Join-Path $root ('roomflow/tools/engine-evaluation/' + $env:CANDIDATE_NAME + '.lock-provenance.json')
        $pin = & (Join-Path $PSScriptRoot 'Verify-PinnedLock.ps1') -LockPath $savedLock -ProvenancePath $provenancePath -Candidate $env:CANDIDATE_NAME -SourceCommit $sha
        $pinnedProvenanceHash = $pin.provenanceSha256
        Copy-Item -LiteralPath $savedLock -Destination Cargo.lock
        $lockOrigin = 'RoomFlow pinned'
    }
    elseif (-not (Test-Path Cargo.lock)) {
        $lockOrigin = 'bootstrap; must be committed before final evaluation'
        & cargo +1.99.1 generate-lockfile 2>&1 | Tee-Object (Join-Path $evidence 'lock-generation.log')
        if ($LASTEXITCODE -ne 0) { throw 'Lockfile generation failed.' }
    }
    Copy-Item Cargo.lock (Join-Path $evidence 'Cargo.lock')
    $lockBeforeBuild = (Get-FileHash Cargo.lock -Algorithm SHA256).Hash
    & cargo +1.99.1 metadata --locked --format-version 1 1> (Join-Path $evidence 'dependencies.json') 2> (Join-Path $evidence 'metadata-errors.log')
    $metadataExit = $LASTEXITCODE
    & cargo +1.99.1 build --locked --release --target x86_64-pc-windows-msvc --package $env:CANDIDATE_PACKAGE 2>&1 |
        Tee-Object (Join-Path $evidence 'build.log')
    $buildExit = $LASTEXITCODE
    $lockAfterBuild = (Get-FileHash Cargo.lock -Algorithm SHA256).Hash
    if ($lockAfterBuild -ne $lockBeforeBuild) { throw 'Candidate lock changed during locked evaluation.' }
    [ordered]@{ candidate = $env:CANDIDATE_NAME; sourceCommit = $sha; rust = '1.99.1';
        target = 'x86_64-pc-windows-msvc'; lockOrigin = $lockOrigin;
        lockSha256 = $lockAfterBuild; lockUnchangedAfterBuild = $true;
        pinnedLockProvenanceSha256 = $pinnedProvenanceHash;
        metadataExitCode = $metadataExit; buildExitCode = $buildExit; binaryExecuted = $false;
        utc = [DateTime]::UtcNow.ToString('o');
        interpretation = 'Workflow success means evidence was captured. Read buildExitCode for candidate buildability.' } |
        ConvertTo-Json | Set-Content (Join-Path $evidence 'result.json')
    # A failed candidate is a valid research result; it is NOT a successful engine build.
    $global:LASTEXITCODE = 0
} finally { Pop-Location }
