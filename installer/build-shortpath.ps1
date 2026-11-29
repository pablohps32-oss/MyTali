<#
.SYNOPSIS
  Executa build-desktop.ps1 por uma letra temporária para manter caminhos NuGet/Windows abaixo do limite legado.
.DESCRIPTION
  A unidade SUBST aponta somente para a raiz deste repositório e é removida no bloco finally.
  O script original continua responsável por testes, publicação e gates de release.
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [string]$OutputFolder = 'win-x64-dev',
    [switch]$SelfContained,
    [switch]$PackageRelease,
    [string]$ReleaseGateReport,
    [string]$SigningCertificateThumbprint,
    [string]$TimestampServer
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$substExe = Join-Path $env:WINDIR 'System32\subst.exe'
if (-not (Test-Path -LiteralPath $substExe -PathType Leaf)) {
    throw "SUBST não está disponível; nenhum build foi iniciado."
}

$occupiedLetters = @([System.IO.DriveInfo]::GetDrives() | ForEach-Object { $_.Name.Substring(0, 1).ToUpperInvariant() })
$driveLetter = @('Z', 'Y', 'X', 'W', 'V', 'U', 'T', 'S', 'R', 'Q') |
    Where-Object { $_ -notin $occupiedLetters } |
    Select-Object -First 1
if (-not $driveLetter) {
    throw 'Não há letra de unidade livre para o mapeamento temporário; nenhum build foi iniciado.'
}

$drive = $driveLetter + ':'
& $substExe $drive $root
if ($LASTEXITCODE -ne 0) {
    throw "Não foi possível criar o mapeamento temporário $drive."
}

$oldPath = $env:PATH
$buildExitCode = 0
try {
    $shortRoot = "$drive\"
    $buildScript = Join-Path $shortRoot 'installer\build-desktop.ps1'
    $buildArgs = @{
        Configuration = $Configuration
        Runtime = $Runtime
        OutputFolder = $OutputFolder
    }
    if ($SelfContained.IsPresent) { $buildArgs.SelfContained = $true }
    if ($PackageRelease.IsPresent) { $buildArgs.PackageRelease = $true }
    if (-not [string]::IsNullOrWhiteSpace($SigningCertificateThumbprint)) { $buildArgs.SigningCertificateThumbprint = $SigningCertificateThumbprint }
    if (-not [string]::IsNullOrWhiteSpace($TimestampServer)) { $buildArgs.TimestampServer = $TimestampServer }
    if (-not [string]::IsNullOrWhiteSpace($ReleaseGateReport)) {
        $gatePath = [System.IO.Path]::GetFullPath($ReleaseGateReport)
        $rootPrefix = $root.TrimEnd([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
        if ($gatePath.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            $gatePath = Join-Path $shortRoot $gatePath.Substring($rootPrefix.Length)
        }
        $buildArgs.ReleaseGateReport = $gatePath
    }

    $workRoot = Split-Path -Parent (Split-Path -Parent $root)
    $bundledInno = Join-Path $workRoot 'tools\innosetup-7.1.1'
    if (Test-Path -LiteralPath (Join-Path $bundledInno 'ISCC.exe') -PathType Leaf) {
        $env:PATH = "$bundledInno;$oldPath"
    }

    Write-Host "Executando build em $drive para reduzir o comprimento dos caminhos."
    & $buildScript @buildArgs
    $buildExitCode = $LASTEXITCODE
} finally {
    $env:PATH = $oldPath
    & $substExe $drive '/d'
}

if ($buildExitCode -ne 0) {
    throw "A build falhou com exit code $buildExitCode."
}
