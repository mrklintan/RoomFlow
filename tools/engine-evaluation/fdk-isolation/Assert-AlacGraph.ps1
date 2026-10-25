#requires -Version 7.0
param([Parameter(Mandatory)][string]$MetadataPath,
    [Parameter(Mandatory)][string]$TreePath,
    [Parameter(Mandatory)][string]$InventoryPath)
$ErrorActionPreference = 'Stop'
$metadata = Get-Content -LiteralPath $MetadataPath -Raw | ConvertFrom-Json
$tree = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $TreePath))
$inventory = Get-Content -LiteralPath $InventoryPath -Raw | ConvertFrom-Json
if (-not $metadata.resolve -or -not $metadata.packages -or -not $metadata.resolve.nodes) { throw 'Missing resolved dependency graph.' }
$packages = @{}
foreach ($package in $metadata.packages) {
    if (-not $package.id -or $packages.ContainsKey($package.id)) { throw 'Missing/duplicate package identity.' }
    $packages[$package.id] = $package
}
$nodes = @{}
foreach ($node in $metadata.resolve.nodes) {
    if (-not $node.id -or $nodes.ContainsKey($node.id)) { throw 'Missing/duplicate resolve node.' }
    $nodes[$node.id] = $node
}
$roots = @($metadata.packages | Where-Object name -EQ 'openair-cli')
if ($roots.Count -ne 1 -or $roots[0].version -ne '0.1.0') { throw 'Unexpected selected root.' }
$queue = [Collections.Generic.Queue[string]]::new()
$queue.Enqueue($roots[0].id)
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
while ($queue.Count) {
    $id = $queue.Dequeue()
    if (-not $seen.Add($id)) { continue }
    if (-not $packages.ContainsKey($id) -or -not $nodes.ContainsKey($id)) { throw 'Dependency edge lacks a package/resolve node.' }
    $package = $packages[$id]
    if ($package.name -match '^fdk-aac(?:-sys)?$') { throw 'FDK is reachable in the selected target graph.' }
    if ($package.name -in @('openair-cli','openair-client','openair-tui','openair-audio-rtp','openair-audio-codec') -and 'aac' -in $nodes[$id].features) { throw 'AAC feature remains active.' }
    foreach ($dependency in $nodes[$id].deps) {
        if (-not $dependency.pkg) { throw 'Missing dependency package ID.' }
        $queue.Enqueue($dependency.pkg)
    }
}
foreach ($required in @('openair-client','openair-audio-codec','openair-audio-rtp','openair-tui')) {
    if (-not @($seen | Where-Object { $packages[$_].name -eq $required }).Count) { throw 'Expected compile input is absent from the active graph.' }
}
if ($tree -notmatch '^openair-cli v0\.1\.0' -or $tree -match '(?i)fdk[-_]aac') { throw 'Target dependency tree is missing or contains FDK.' }
if ($inventory.freshTarget -ne $true -or $inventory.target -ne 'x86_64-pc-windows-msvc' -or $inventory.mode -ne 'alac' -or -not $inventory.files.Count) { throw 'Missing/wrong fresh Windows output inventory.' }
if (-not @($inventory.files | Where-Object { $_.path -eq 'x86_64-pc-windows-msvc/release/openair.exe' -and $_.bytes -gt 0 }).Count) { throw 'Selected binary was not inventoried.' }
foreach ($file in $inventory.files) {
    if (-not $file.path -or [IO.Path]::IsPathRooted($file.path) -or $file.path.Contains('\') -or $file.path -match '(^|/)\.\.(/|$)|(?i)fdk[-_]aac' -or $file.sha256 -notmatch '^[0-9A-Fa-f]{64}$' -or $file.bytes -isnot [long] -and $file.bytes -isnot [int] -or $file.bytes -lt 0) { throw 'FDK or malformed native/build output inventory.' }
}
[pscustomobject]@{ activePackages = $seen.Count; fdkReachable = $false; aacFeatureActive = $false;
    target = $inventory.target; inventoryFiles = $inventory.files.Count;
    scope = 'Selected target graph/tree and fresh output inventory only; actual compile exit and log checks belong to Invoke-AlacProbe. Not a license clearance or full linked SBOM.' }
