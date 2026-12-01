$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$manifest = Get-Content -LiteralPath (Join-Path $root 'validation/preserved-source.json') -Raw | ConvertFrom-Json
foreach ($entry in $manifest.files) {
    $actual = (Get-FileHash -LiteralPath (Join-Path $root $entry.path) -Algorithm SHA256).Hash
    if ($actual -ne $entry.sha256) { throw ('Protected baseline changed: ' + $entry.path) }
}
Write-Host ('Preserved catalog, collectors, executors and quarantine baseline: ' + $manifest.files.Count + ' files')
