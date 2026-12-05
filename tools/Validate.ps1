#requires -Version 7.0
param([switch]$SkipAppSmoke)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
try {
    $runName = 'validation-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
    $runRoot = Join-Path $repoRoot ('artifacts/' + $runName)
    $evidence = Join-Path $runRoot 'evidence'
    $publish = Join-Path $runRoot 'publish/win-x64'
    New-Item -ItemType Directory -Path $evidence -Force | Out-Null
    $commands = [Collections.Generic.List[object]]::new()
    function Invoke-Dotnet([string]$Name, [string[]]$Arguments) {
        Write-Host "dotnet $($Arguments -join ' ')"
        & dotnet @Arguments 2>&1 | Tee-Object -FilePath (Join-Path $evidence ($Name + '.log')) | Out-Host
        $code = $LASTEXITCODE
        $commands.Add([ordered]@{ command = 'dotnet ' + ($Arguments -join ' '); exitCode = $code })
        $commands | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $evidence 'commands.json') -Encoding utf8
        if ($code -ne 0) { throw "dotnet $Name failed ($code)." }
    }
    $sdk = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^10\.0\.4\d{2}$' -or [version]$sdk -lt [version]'10.0.402') {
        throw "Expected .NET SDK 10.0.402 or newer 10.0.4xx patch, found $sdk"
    }
    Invoke-Dotnet 'environment' @('--info')
    Invoke-Dotnet 'restore' @('restore', 'RoomFlow.slnx', '--locked-mode')
    Invoke-Dotnet 'build' @('build', 'RoomFlow.slnx', '-c', 'Release', '--no-restore')
    Invoke-Dotnet 'test' @('test', 'RoomFlow.slnx', '-c', 'Release', '--no-build', '--no-restore',
        '--logger', 'trx;LogFileName=roomflow.trx', '--results-directory', (Join-Path $evidence 'test-results'))
    Invoke-Dotnet 'publish' @('publish', 'src/RoomFlow.App/RoomFlow.App.csproj', '-c', 'Release',
        '-r', 'win-x64', '--self-contained', 'true', '--no-restore', '--output', $publish)
    Invoke-Dotnet 'packages' @('list', 'RoomFlow.slnx', 'package', '--include-transitive', '--format', 'json', '--no-restore')
    & (Join-Path $PSScriptRoot 'Verify-Publish.ps1') -PublishPath $publish -EvidencePath $evidence
    $commit = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Unable to record source commit.' }
    & (Join-Path $PSScriptRoot 'Test-SmokeStaging.ps1') -EvidencePath $evidence
    if (-not $SkipAppSmoke) { & (Join-Path $PSScriptRoot 'Smoke-App.ps1') -PublishPath $publish -EvidencePath $evidence -SourceCommit $commit }
    $dirty = [bool](& git status --porcelain)
    [ordered]@{ sourceCommit = $commit; dirtyWorkingTree = $dirty; sdk = $sdk; runPath = $runRoot;
        utc = [DateTime]::UtcNow.ToString('o'); appSmokeSkipped = [bool]$SkipAppSmoke;
        scope = 'Managed development validation and file inspection; unsigned build. Native/device/audio support requires separate stage evidence.' } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidence 'build-provenance.json') -Encoding utf8
    [ordered]@{ runPath = $runRoot; evidencePath = $evidence; publishPath = $publish } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $repoRoot 'artifacts/latest-validation.json') -Encoding utf8
    Write-Host "RoomFlow validation passed. Evidence: $evidence"
} finally { Pop-Location }
