#requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$head = (& git -C $repo rev-parse HEAD).Trim()
if ($LASTEXITCODE -or $head -notmatch '^[a-f0-9]{40}$' -or (& git -C $repo status --porcelain)) {
    throw 'Build the reviewed inert package only from an exact clean local source.'
}
$payload = Join-Path $repo ('artifacts/run/containment/' + $head + '/win-x64')
if (Test-Path -LiteralPath $payload) { throw 'Existing source-bound package is immutable; use its receipts or investigate before rebuilding.' }
$evidence = Join-Path $repo ('artifacts/containment-build-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ'))
New-Item -ItemType Directory -Path $evidence -Force | Out-Null
$commands = [Collections.Generic.List[object]]::new()
function Build-Step([string]$Name, [string[]]$Arguments) {
    & dotnet @Arguments *>&1 | Tee-Object -FilePath (Join-Path $evidence ($Name + '.log')) | Out-Host
    $code = $LASTEXITCODE
    $commands.Add([ordered]@{ command = 'dotnet ' + ($Arguments -join ' '); exitCode = $code })
    $commands | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $evidence 'commands.json') -Encoding utf8
    if ($code) { throw "Inert package $Name failed ($code)." }
}
Push-Location -LiteralPath $repo
try {
    Build-Step 'restore' @('restore','RoomFlow.slnx','--locked-mode')
    Build-Step 'publish' @('publish','tools/containment/RoomFlow.Containment/RoomFlow.Containment.csproj','-c','Release',
        '-r','win-x64','--self-contained','true','--no-restore','--output',$payload)
    if ((& git rev-parse HEAD).Trim() -ne $head -or (& git status --porcelain)) { throw 'Source moved during inert package build.' }
    foreach($name in @('RoomFlow.Containment.exe','RoomFlow.Containment.dll','RoomFlow.AirPlay.dll','coreclr.dll',
        'hostfxr.dll','hostpolicy.dll','RoomFlow.Containment.runtimeconfig.json','RoomFlow.Containment.deps.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $payload $name) -PathType Leaf)) { throw "Missing inert payload file $name" }
    }
    $config = Get-Content -LiteralPath (Join-Path $payload 'RoomFlow.Containment.runtimeconfig.json') -Raw | ConvertFrom-Json
    if ($config.runtimeOptions.framework -or $config.runtimeOptions.frameworks -or
        @($config.runtimeOptions.includedFrameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' -and $_.version -match '^10\.0\.\d+$' }).Count -ne 1) {
        throw 'Inert package must contain its .NET10 runtime, without a global framework fallback.'
    }
    $pe = [IO.BinaryReader]::new([IO.File]::OpenRead((Join-Path $payload 'RoomFlow.Containment.exe')))
    try {
        $pe.BaseStream.Position = 0x3c
        $imageHeaderOffset = $pe.ReadInt32()
        $pe.BaseStream.Position = $imageHeaderOffset
        if ($pe.ReadUInt32() -ne 0x4550 -or $pe.ReadUInt16() -ne 0x8664) { throw 'Inert apphost must be PE x64.' }
        $pe.BaseStream.Position = $imageHeaderOffset + 24
        if ($pe.ReadUInt16() -ne 0x20b) { throw 'Inert apphost must be PE32+.' }
        $pe.BaseStream.Position = $imageHeaderOffset + 92
        if ($pe.ReadUInt16() -ne 3) { throw 'Detached helper contract requires console subsystem3.' }
    } finally { $pe.Dispose() }
    $files = @(Get-ChildItem -LiteralPath $payload -Recurse -File | Sort-Object FullName | ForEach-Object {
        if ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse point in payload.' }
        [ordered]@{ Path=[IO.Path]::GetRelativePath($payload,$_.FullName).Replace('\','/'); Bytes=$_.Length;
            Sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    })
    if ($files.Count -gt 512 -or ($files | Measure-Object Bytes -Sum).Sum -gt 512MB) { throw 'Payload exceeds reviewed capacity.' }
    $manifestPath = Join-Path $payload 'containment-manifest.json'
    [ordered]@{ Version=9; CasePolicies=@('Inspection.RootHelperOnly.v1','Cancellation.RootHelperOnly.v1','Deadline.RootHelperOnly.v1','ChildCrash.RootHelperOnly.v1','MalformedControl.RootHelperOnly.v1','WrongNonce.RootHelperOnly.v1','WrongRequest.RootHelperOnly.v1','WrongPid.RootHelperOnly.v1','PeerPidMismatch.RootHelperOnly.v1','PeerSessionMismatch.RootHelperOnly.v1','AttributeFailure.NoReturnedRoot.v2','InheritanceFailure.NoReturnedRoot.v2','CreateFailure.FailedCreation.v2','ContainmentFailure.FailedAssociation.v2','Descendant.RetainedTwoRole.v1','ParentDeathAfterCreation.InstrumentedRoot.v1','ParentDeathBeforeResume.InstrumentedRoot.v1','ParentDeathBeforeNativePermit.InstrumentedTwoRole.v1'); AccountingSchema=2; InspectionPolicy='Inspection.RootHelperOnly.v1'; LaunchProfile='DetachedConsoleHelper.v1'; HelperCreationFlags=0x0008040C; HelperSubsystem=3; SourceCommit=$head; WorkspaceRoot=$repo; WindowsBuild=[Environment]::OSVersion.VersionString; Executable='RoomFlow.Containment.exe'; Files=$files } |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    $manifestHash = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash
    $receipt = [ordered]@{ sourceCommit=$head; sourceClean=$true; manifest=$manifestPath; manifestSha256=$manifestHash;
        payload=$payload; files=$files.Count; evidence=$evidence; windowsBuild=[Environment]::OSVersion.VersionString; helperExecuted=$false; nativeContainmentRun=$false;
        executionStatus='NOT_RUN_REQUIRES_INDEPENDENT_PREUSE_PACKAGE_ACCEPTANCE_AND_SEPARATE_CONDUCTOR_ASSIGNMENT';
        utc=[DateTime]::UtcNow.ToString('o') }
    $receipt | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $evidence 'package-receipt.json') -Encoding utf8
    $receipt | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $repo 'artifacts/latest-containment-package.json') -Encoding utf8
    $receipt | ConvertTo-Json -Depth 4
} finally { Pop-Location }
