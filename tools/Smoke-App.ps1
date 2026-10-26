#requires -Version 7.0
param([Parameter(Mandatory)][string]$PublishPath, [Parameter(Mandatory)][string]$EvidencePath,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{40}$')][string]$SourceCommit,
    [switch]$StageOnly)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$runParent = Join-Path $repoRoot 'artifacts/run'
$runRoot = [IO.Path]::GetFullPath((Join-Path $runParent 'win-x64'))
$publishRoot = (Resolve-Path -LiteralPath $PublishPath).Path
$evidenceRoot = (Resolve-Path -LiteralPath $EvidencePath).Path

function Assert-NoRedirect([string]$Path) {
    for ($item = [IO.DirectoryInfo]::new($Path); $null -ne $item; $item = $item.Parent) {
        if ($item.Exists -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Redirected package paths are not accepted.' }
    }
}
function Package-Files([string]$Root) {
    $pending = [Collections.Generic.Stack[string]]::new(); $pending.Push($Root)
    while ($pending.Count) {
        foreach ($item in Get-ChildItem -LiteralPath $pending.Pop() -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected package entries are not accepted.' }
            if ($item.PSIsContainer) { $pending.Push($item.FullName) } else { $item }
        }
    }
}
function Assert-Package([string]$Root, $Expected) {
    $actual = @(Package-Files $Root)
    if ($actual.Count -ne $Expected.Count) { throw 'Package file count differs from verified publish manifest.' }
    foreach ($file in $actual) {
        $relative = [IO.Path]::GetRelativePath($Root, $file.FullName).Replace('\','/')
        if (-not $Expected.ContainsKey($relative) -or $file.Length -ne $Expected[$relative].bytes -or
            (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $Expected[$relative].sha256) {
            throw 'Package hash or path differs from verified publish manifest.'
        }
    }
}
Assert-NoRedirect $runRoot
Assert-NoRedirect $publishRoot
Assert-NoRedirect $evidenceRoot
if ($publishRoot.StartsWith($runParent + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
    $evidenceRoot.StartsWith($runParent + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Publish/evidence must stay outside the mutable run directory.' }
if ((Test-Path (Join-Path $evidenceRoot 'app-smoke.json')) -or (Test-Path (Join-Path $evidenceRoot 'smoke-staging.json'))) { throw 'Use a new evidence directory; previous smoke evidence is immutable.' }
New-Item -ItemType Directory -Path $runParent -Force | Out-Null
$lock = $null; $process = $null
try {
    try { $lock = [IO.File]::Open((Join-Path $runParent '.smoke.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None) }
    catch [IO.IOException] { throw 'Another smoke staging/run owns the fixed run path.' }
    foreach ($running in Get-Process -Name 'RoomFlow.App' -ErrorAction SilentlyContinue) {
        $path = $running.Path
        if (-not $path -or $path.StartsWith($repoRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'A RoomFlow app from this checkout is already running. Close it before staging; no existing process was stopped.'
        }
    }
    $manifestPath = Join-Path $evidenceRoot 'publish-manifest.json'
    $manifest = @(Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json)
    $manifestHash = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash
    $expected = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $manifest) {
        $relative = ([string]$entry.path).Replace('\','/')
        if ([IO.Path]::IsPathRooted($relative) -or @($relative.Split('/') | Where-Object { $_ -in @('','..','.') }).Count -or
            $entry.sha256 -notmatch '^[0-9a-fA-F]{64}$' -or $entry.bytes -lt 0 -or -not $expected.TryAdd($relative,$entry)) {
            throw 'Invalid or duplicate publish manifest entry.'
        }
    }
    if (-not $expected.ContainsKey('RoomFlow.App.exe')) { throw 'Missing apphost in publish manifest.' }
    Assert-Package $publishRoot $expected
    # The exact fixed directory is the only deletion target. Reject links before recursive deletion.
    if ($runRoot -ne [IO.Path]::GetFullPath((Join-Path $repoRoot 'artifacts/run/win-x64'))) { throw 'Unexpected run directory.' }
    if (Test-Path -LiteralPath $runRoot) {
        $null = @(Package-Files $runRoot)
        Remove-Item -LiteralPath $runRoot -Recurse -Force
    }
    New-Item -ItemType Directory -Path $runRoot -Force | Out-Null
    foreach ($entry in $expected.GetEnumerator()) {
        $destination = [IO.Path]::GetFullPath((Join-Path $runRoot $entry.Key))
        if (-not $destination.StartsWith($runRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Package path escapes run directory.' }
        New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $publishRoot $entry.Key) -Destination $destination
    }
    Assert-Package $runRoot $expected
    $exe = Join-Path $runRoot 'RoomFlow.App.exe'
    [ordered]@{ sourceCommit=$SourceCommit; publishPath=$publishRoot; runPath=$runRoot; executable=$exe;
        publishManifestSha256=$manifestHash; fileCount=$expected.Count; allHashesMatch=$true;
        executableSha256=$expected['RoomFlow.App.exe'].sha256; stageOnly=[bool]$StageOnly; utc=[DateTime]::UtcNow.ToString('o');
        scope='Verified file staging. StageOnly never launches an executable and is not an app smoke pass.' } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidenceRoot 'smoke-staging.json') -Encoding utf8
    if ($StageOnly) { return }
    # Only the process created here is ever closed or terminated; the lock stays held until it exits.
    $process = Start-Process -FilePath $exe -WorkingDirectory $runRoot -WindowStyle Hidden -PassThru
    $opened = $false; $closed = $false
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        Start-Sleep -Milliseconds 100
        $process.Refresh()
        if ($process.HasExited) { throw "App exited during startup ($($process.ExitCode))." }
        $opened = $process.MainWindowHandle -ne [IntPtr]::Zero
    } while (-not $opened -and [DateTime]::UtcNow -lt $deadline)
    if (-not $opened) { throw 'No WPF main window was created within 15 seconds.' }
    $title = $process.MainWindowTitle
    if ($title -ne 'RoomFlow') { throw "Unexpected window title: $title" }
    $requestedClose = $process.CloseMainWindow()
    $closed = $process.WaitForExit(5000)
    if (-not $requestedClose -or -not $closed -or $process.ExitCode -ne 0) { throw 'Window close did not exit cleanly within 5 seconds.' }
    [ordered]@{ windowCreated=$opened; title=$title; closeExited=$closed; exitCode=$process.ExitCode;
        sourceCommit=$SourceCommit; executable=$exe; publishPath=$publishRoot; publishManifestSha256=$manifestHash;
        scope='Automated WPF startup/window-close smoke only; not a DPI, screen-reader, tray, network or audio acceptance test.' } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidenceRoot 'app-smoke.json') -Encoding utf8
    Write-Host 'WPF window creation and close from fixed run path: passed.'
} finally {
    try {
        if ($null -ne $process) {
            if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit(5000) | Out-Null }
            $process.Dispose()
        }
    } finally { if ($null -ne $lock) { $lock.Dispose() } }
}
