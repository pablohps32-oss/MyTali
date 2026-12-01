[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$DependencyFile,
    [Parameter(Mandatory)][string]$OutputPath,
    [string]$ProductVersion
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ProductVersion)) {
    [xml]$versionProps = Get-Content -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'ProductVersion.props') -Raw
    $ProductVersion = [string]$versionProps.Project.PropertyGroup.MyTaliVersion
}
$componentMap = [System.Collections.Generic.SortedDictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($path in $DependencyFile) {
    $fullPath = [System.IO.Path]::GetFullPath($path)
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) { throw "Manifesto de dependências ausente: $fullPath" }
    $document = Get-Content -LiteralPath $fullPath -Raw | ConvertFrom-Json
    foreach ($entry in $document.libraries.PSObject.Properties) {
        if ($entry.Value.type -ne 'package') { continue }
        $parts = $entry.Name.Split('/', 2)
        if ($parts.Count -ne 2) { throw "Identificador de pacote inválido em ${fullPath}: $($entry.Name)" }
        $id = $parts[0]
        $version = $parts[1]
        $purl = "pkg:nuget/$id@$version"
        if (-not $componentMap.ContainsKey($purl)) {
            $componentMap.Add($purl, [ordered]@{
                type = 'library'
                name = $id
                version = $version
                'bom-ref' = $purl
                purl = $purl
            })
        }
    }
}

$outputFullPath = [System.IO.Path]::GetFullPath($OutputPath)
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $outputFullPath) | Out-Null
$bom = [ordered]@{
    bomFormat = 'CycloneDX'
    specVersion = '1.5'
    serialNumber = "urn:uuid:$([Guid]::NewGuid().ToString())"
    version = 1
    metadata = [ordered]@{
        timestamp = [DateTimeOffset]::UtcNow.ToString('O')
        component = [ordered]@{
            type = 'application'
            name = 'My Tali'
            version = $ProductVersion
            'bom-ref' = ('MyTali-' + $ProductVersion)
        }
    }
    components = @($componentMap.Values)
}
$json = ConvertTo-Json -InputObject $bom -Depth 12
[System.IO.File]::WriteAllText($outputFullPath, $json + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))

$verified = Get-Content -LiteralPath $outputFullPath -Raw | ConvertFrom-Json
if ($verified.bomFormat -ne 'CycloneDX' -or $verified.specVersion -ne '1.5' -or $verified.components.Count -lt 1) {
    throw "SBOM CycloneDX inválido ou sem componentes: $outputFullPath"
}
Write-Host "SBOM CycloneDX 1.5 gerado e conferido: $outputFullPath ($($verified.components.Count) componentes NuGet)." -ForegroundColor Green
