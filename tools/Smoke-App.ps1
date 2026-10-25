#requires -Version 7.0
param([Parameter(Mandatory)][string]$PublishPath, [Parameter(Mandatory)][string]$EvidencePath)
$ErrorActionPreference = 'Stop'
$exe = Join-Path (Resolve-Path -LiteralPath $PublishPath).Path 'RoomFlow.App.exe'
# Only the process created here is ever closed or terminated by this smoke check.
$process = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden -PassThru
$opened = $false
$closed = $false
try {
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
    [ordered]@{ windowCreated = $opened; title = $title; closeExited = $closed; exitCode = $process.ExitCode;
        scope = 'Automated WPF startup/window-close smoke only; not a DPI, screen-reader, tray, network or audio acceptance test.' } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidencePath 'app-smoke.json') -Encoding utf8
    Write-Host 'WPF window creation and close: passed.'
} finally {
    if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit(5000) | Out-Null }
    $process.Dispose()
}
