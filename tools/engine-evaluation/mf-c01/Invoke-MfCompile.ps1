#requires -Version 7.0
param([Parameter(Mandatory)][string]$CandidatePath,
    [Parameter(Mandatory)][string]$EvidencePath,
    [Parameter(Mandatory)][ValidateSet('alac','aac','mf')][string]$Mode)
$ErrorActionPreference = 'Stop'
$candidate = (Resolve-Path -LiteralPath $CandidatePath).Path
$evidence = [IO.Path]::GetFullPath($EvidencePath)
if (Test-Path -LiteralPath $evidence) { throw 'Use a new evidence directory.' }
New-Item -ItemType Directory -Path $evidence | Out-Null
$manifestPath = Join-Path $PSScriptRoot 'research-manifest.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
$patch = Join-Path $PSScriptRoot 'OpenAir-mf-c01.patch'
if ($manifest.schemaVersion -ne 1 -or $manifest.upstreamCommit -ne 'f874469faf8228f4620abc3cfd3fecc19907bb0a' -or
    (Get-FileHash -LiteralPath $patch -Algorithm SHA256).Hash -ne $manifest.patchSha256) { throw 'Research patch pin mismatch.' }
$target = Join-Path $candidate ('target-roomflow-mf-c01-' + $Mode)
if (Test-Path -LiteralPath $target) { throw 'Fresh target directory required; no previous outputs may be reused.' }
$previousTarget = $env:CARGO_TARGET_DIR
Push-Location -LiteralPath $candidate
try {
    $upstream = (& git rev-parse HEAD).Trim()
    if ($upstream -ne $manifest.upstreamCommit -or (& git status --porcelain)) { throw 'Expected pristine exact upstream checkout.' }
    $inputs = & (Join-Path $PSScriptRoot 'Verify-MfInputs.ps1') -UpstreamCommit $upstream
    & git apply --check --whitespace=error-all $patch
    if ($LASTEXITCODE) { throw 'Research patch cannot be applied cleanly.' }
    & git apply --whitespace=error-all $patch
    if ($LASTEXITCODE) { throw 'Research patch application failed.' }
    foreach ($file in $manifest.files) {
        $actual = (& git hash-object ("--path=" + $file.path) -- $file.path).Trim()
        if ($LASTEXITCODE -or $actual -ne $file.gitBlob) { throw 'Patched source blob mismatch.' }
    }
    if ((& git hash-object --path=LICENSE -- LICENSE).Trim() -ne $manifest.originalLicenseGitBlob) { throw 'Original license changed.' }
    $source = & (Join-Path $PSScriptRoot 'Assert-MfSource.ps1') -CandidatePath $candidate
    $roomFlowRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).Path
    $roomFlowCommit = (& git -C $roomFlowRoot rev-parse HEAD).Trim()
    if ($LASTEXITCODE -or $roomFlowCommit -notmatch '^[0-9a-f]{40}$' -or (& git -C $roomFlowRoot status --porcelain)) { throw 'MF-C01 requires exact clean RoomFlow source.' }
    if ($env:GITHUB_SHA -and $roomFlowCommit -ne $env:GITHUB_SHA) { throw 'MF-C01 checkout differs from event source.' }
    & (Join-Path $PSScriptRoot 'Test-MfGraph.ps1') -CandidatePath $candidate -EvidencePath (Join-Path (Split-Path $evidence -Parent) 'mf-graph-checks')
    $pin = [pscustomobject]@{lockSha256=$inputs.derivedLockSha256}
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'OpenAir-mf.Cargo.lock') -Destination Cargo.lock
    $env:CARGO_TARGET_DIR = $target
    # Official pinned Rust and runner-provided MSVC only. No downloaded candidate program is run.
    & rustup toolchain install 1.99.1 --profile minimal --target x86_64-pc-windows-msvc 2>&1 | Set-Content (Join-Path $evidence 'rustup.log')
    if ($LASTEXITCODE) { throw 'Official pinned Rust installation failed.' }
    & rustc +1.99.1 -vV | Set-Content (Join-Path $evidence 'rustc.txt')
    if ($LASTEXITCODE) { throw 'Unable to inventory compiler.' }
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vsJson = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -format json
    $vsJson | Set-Content (Join-Path $evidence 'cpp-toolchain.json')
    $vs = @($vsJson | ConvertFrom-Json)
    if ($LASTEXITCODE -or $vs.Count -ne 1) { throw 'Verified runner MSVC component missing.' }
    $metadataArgs = @('+1.99.1','metadata','--locked','--format-version','1','--filter-platform','x86_64-pc-windows-msvc')
    $compileArgs = @('+1.99.1','build','--locked','--release','--target','x86_64-pc-windows-msvc','--package','openair-cli')
    $treeArgs = @('+1.99.1','tree','--locked','--target','x86_64-pc-windows-msvc','--package','openair-cli','--edges','normal,build')
    if ($Mode -in @('alac','mf')) { $metadataArgs += '--no-default-features'; $compileArgs += '--no-default-features'; $treeArgs += '--no-default-features' }
    if ($Mode -eq 'mf') { $metadataArgs += @('--features','openair-cli/mf-aac'); $compileArgs += @('--features','openair-cli/mf-aac'); $treeArgs += @('--features','openair-cli/mf-aac') }
    & cargo @metadataArgs 1> (Join-Path $evidence 'metadata.json') 2> (Join-Path $evidence 'metadata-errors.log')
    if ($LASTEXITCODE) { throw 'Locked target metadata failed; do not regenerate dependencies silently.' }
    & cargo @treeArgs 1> (Join-Path $evidence 'target-tree.txt') 2> (Join-Path $evidence 'tree-errors.log')
    if ($LASTEXITCODE) { throw 'Locked target dependency tree failed.' }
    & cargo @compileArgs 2>&1 | Tee-Object -FilePath (Join-Path $evidence 'build.log') | Out-Host
    $buildExit = $LASTEXITCODE
    if ($buildExit) { throw "Actual compile failed ($buildExit); no FDK-absence pass may be claimed." }
    $buildLog = [IO.File]::ReadAllText((Join-Path $evidence 'build.log'))
    if ($buildLog -notmatch 'Finished .*release' -or ($Mode -ne 'aac' -and $buildLog -match '(?i)fdk[-_]aac')) { throw 'Incomplete or FDK-containing compile log in a no-FDK mode.' }
    $binary = Join-Path $target 'x86_64-pc-windows-msvc/release/openair.exe'
    if (-not (Test-Path -LiteralPath $binary)) { throw 'Selected binary missing.' }
    $files = @(Get-ChildItem -LiteralPath $target -Recurse -File | Where-Object { $_.Extension -in @('.exe','.dll','.lib','.a','.rlib','.rmeta','.pdb') -or $_.Name -eq 'output' } | ForEach-Object {
        [ordered]@{ path=[IO.Path]::GetRelativePath($target,$_.FullName).Replace('\','/');bytes=$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    })
    [ordered]@{ freshTarget=$true;target='x86_64-pc-windows-msvc';mode=$Mode;files=$files } | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $evidence 'native-inventory.json')
    # dumpbin reads PE imports; it does not execute the candidate. Static absence also needs graph/build evidence.
    $toolsVersion = (Get-Content -LiteralPath (Join-Path $vs[0].installationPath 'VC/Auxiliary/Build/Microsoft.VCToolsVersion.default.txt') -Raw).Trim()
    $dumpbin = Join-Path $vs[0].installationPath ("VC/Tools/MSVC/$toolsVersion/bin/Hostx64/x64/dumpbin.exe")
    & $dumpbin /DEPENDENTS $binary | Set-Content (Join-Path $evidence 'pe-dependents.txt')
    if ($LASTEXITCODE) { throw 'PE import inventory failed.' }
    $graph = $null
    if ($Mode -eq 'alac') {
        $graph = & (Join-Path (Split-Path $PSScriptRoot -Parent) 'fdk-isolation/Assert-AlacGraph.ps1') -MetadataPath (Join-Path $evidence 'metadata.json') -TreePath (Join-Path $evidence 'target-tree.txt') -InventoryPath (Join-Path $evidence 'native-inventory.json')
    } elseif ($Mode -eq 'mf') {
        $graph = & (Join-Path $PSScriptRoot 'Assert-MfGraph.ps1') -MetadataPath (Join-Path $evidence 'metadata.json') -TreePath (Join-Path $evidence 'target-tree.txt') -InventoryPath (Join-Path $evidence 'native-inventory.json') -CandidatePath $candidate
    } elseif ($buildLog -notmatch 'Compiling fdk-aac-sys') { throw 'Default-feature positive control did not compile FDK.' }
    $after = (Get-FileHash -LiteralPath Cargo.lock -Algorithm SHA256).Hash
    if ($after -ne $pin.lockSha256) { throw 'Research build changed the original dependency lock.' }
    Copy-Item -LiteralPath Cargo.lock -Destination (Join-Path $evidence 'Cargo.lock')
    [ordered]@{ experiment='MF-C01'; roomFlowSourceCommit=$roomFlowCommit; activationAllowed=$false; bindingCrateSha256=$manifest.bindingCrateSha256; retainedSource=$source; parentLockSha256=$inputs.parentLockSha256; parentProvenanceSha256=$inputs.parentProvenanceSha256; derivedProvenanceSha256=$inputs.derivedProvenanceSha256; upstreamCommit=$upstream;researchPatchSha256=$manifest.patchSha256;mode=$Mode;rust='1.99.1';target='x86_64-pc-windows-msvc';buildExitCode=$buildExit;metadataExitCode=0;lockSha256=$after;lockUnchangedAfterBuild=$true;binaryExecuted=$false;graph=$graph;utc=[DateTime]::UtcNow.ToString('o');scope='MF-C01 compile-only. Inactive CLI, genuine buffered source type-check; link optimization may remove imports. No activation, engine/rights/runtime support or full linked SBOM. Parent hard-deadline helper required before any future activation.' } | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $evidence 'result.json')
} finally { $env:CARGO_TARGET_DIR = $previousTarget; Pop-Location }
