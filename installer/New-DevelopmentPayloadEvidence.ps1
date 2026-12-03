#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageRoot,
    [Parameter(Mandatory)][string]$ReportDirectory
)

$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $PackageRoot).Path
$prefix = $package.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
$reports = [IO.Path]::GetFullPath($ReportDirectory)
if ($reports.Equals($package, [StringComparison]::OrdinalIgnoreCase) -or
    $reports.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Place evidence outside the payload being hashed.'
}

$dependencies = @(
    (Join-Path $package 'MyTali.deps.json'),
    (Join-Path $package 'Thalita.Broker.deps.json')
)
foreach ($name in @('MyTali.exe', 'Thalita.Broker.exe', 'MyTali.deps.json', 'Thalita.Broker.deps.json')) {
    if (-not (Test-Path -LiteralPath (Join-Path $package $name) -PathType Leaf)) {
        throw "Missing payload file: $name"
    }
}

New-Item -ItemType Directory -Path $reports -Force | Out-Null
& (Join-Path $PSScriptRoot 'New-MyTaliSbom.ps1') -DependencyFile $dependencies -OutputPath (Join-Path $reports 'SBOM.cdx.json')
$files = @(Get-ChildItem -LiteralPath $package -Recurse -File | Sort-Object FullName)
$files | ForEach-Object {
    (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash + '  ' +
        $_.FullName.Substring($prefix.Length).Replace('\', '/')
} | Set-Content -LiteralPath (Join-Path $reports 'SHA256SUMS.txt') -Encoding UTF8
Write-Host "Recorded SHA-256 for $($files.Count) development payload files."
