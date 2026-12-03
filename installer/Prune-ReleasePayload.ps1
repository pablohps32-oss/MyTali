[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageRoot)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$packagePath = [System.IO.Path]::GetFullPath($PackageRoot)
$allowedRoots = @('dist', 'artifacts') | ForEach-Object {
    [System.IO.Path]::GetFullPath((Join-Path $repoRoot $_)).TrimEnd('\') + '\'
}
$isAllowed = $false
foreach ($allowedRoot in $allowedRoots) {
    if ($packagePath.StartsWith($allowedRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        $isAllowed = $true
        break
    }
}
if (-not $isAllowed) { throw "A saída não está dentro de dist ou artifacts: $packagePath" }
if (-not (Test-Path -LiteralPath $packagePath -PathType Container)) { throw "Pasta de publicação ausente: $packagePath" }
$rootItem = Get-Item -LiteralPath $packagePath -Force
for ($ancestor = $rootItem; $null -ne $ancestor; $ancestor = $ancestor.Parent) {
    if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point no caminho do pacote: $($ancestor.FullName)" }
}
foreach ($required in @('MyTali.exe', 'Thalita.Broker.exe')) {
    if (-not (Test-Path -LiteralPath (Join-Path $packagePath $required) -PathType Leaf)) {
        throw "O caminho não parece um pacote My Tali: falta $required"
    }
}

$packagePrefix = $packagePath.TrimEnd('\') + '\'
# LibreHardwareMonitor loads the managed Mono.Posix assembly on Windows. Keep it.
$excludedNames = @('MonoPosixHelper.dll', 'libMonoPosixHelper.dll', 'msquic.dll')
$directoriesToInspect = [System.Collections.Generic.Queue[System.IO.DirectoryInfo]]::new()
$directoriesToInspect.Enqueue($rootItem)
$packageEntries = @(
    while ($directoriesToInspect.Count -gt 0) {
        $currentDirectory = $directoriesToInspect.Dequeue()
        foreach ($entry in Get-ChildItem -LiteralPath $currentDirectory.FullName -Force) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point no pacote: $($entry.FullName)" }
            if ($entry.PSIsContainer) { $directoriesToInspect.Enqueue($entry) }
            $entry
        }
    }
)
$filesToRemove = @($packageEntries | Where-Object { -not $_.PSIsContainer } | Where-Object {
    $fullPath = [System.IO.Path]::GetFullPath($_.FullName)
    $underPackage = $fullPath.StartsWith($packagePrefix, [System.StringComparison]::OrdinalIgnoreCase)
    $underPackage -and ($_.Name -in $excludedNames -or $_.Extension -ieq '.pdb')
})
foreach ($file in $filesToRemove) {
    $fullPath = [System.IO.Path]::GetFullPath($file.FullName)
    if (-not $fullPath.StartsWith($packagePrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Recusa de remoção fora da pasta do pacote: $fullPath"
    }
    Remove-Item -LiteralPath $fullPath -Force
}

$allowedCultures = @('pt-BR', 'en')
$culturePattern = '^[a-z]{2}(?:-[A-Za-z0-9]{2,8})*$'
$cultureDirectories = @($packageEntries | Where-Object PSIsContainer |
    Where-Object { $_.Name -match $culturePattern -and $_.Name -notin $allowedCultures } |
    Sort-Object { $_.FullName.Length } -Descending)
foreach ($directory in $cultureDirectories) {
    if (-not (Test-Path -LiteralPath $directory.FullName -PathType Container)) { continue }
    $fullPath = [System.IO.Path]::GetFullPath($directory.FullName)
    if (-not $fullPath.StartsWith($packagePrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Recusa de remoção de idioma fora da pasta do pacote: $fullPath"
    }
    if ((Get-Item -LiteralPath $fullPath -Force).Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
        throw "Diretório de idioma é um link/reparse point; remoção cancelada: $fullPath"
    }
    Remove-Item -LiteralPath $fullPath -Recurse -Force
}

$remainingForbidden = @(Get-ChildItem -LiteralPath $packagePath -Recurse -File -Force | Where-Object {
    $_.Name -in $excludedNames -or $_.Extension -ieq '.pdb'
})
if ($remainingForbidden.Count -gt 0) {
    throw "Higiene incompleta; arquivos vedados ainda presentes: $($remainingForbidden.Name -join ', ')"
}
Write-Host "Payload higienizado em $packagePath; removidos $($filesToRemove.Count) arquivos e $($cultureDirectories.Count) diretórios de idioma." -ForegroundColor Green
