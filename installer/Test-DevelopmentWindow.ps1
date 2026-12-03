[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageRoot)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$package = (Resolve-Path -LiteralPath $PackageRoot).Path
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'ProductVersion.props') -Raw -Encoding UTF8)).Project.PropertyGroup.MyTaliVersion
$verifier = Join-Path $root 'tools/PackageVerifier/bin/Release/net10.0/PackageVerifier.dll'
$catalog = Join-Path $root 'dotnet/tests/Thalita.Tests/Fixtures/OriginalCatalog.json'
$executors = Join-Path $root 'validation/original-executors.json'
& dotnet $verifier --development $package $catalog $version $executors
if ($LASTEXITCODE -ne 0) { throw 'The development package failed verification.' }
$exe = Join-Path $package 'MyTali.exe'
$signature = Get-AuthenticodeSignature -LiteralPath $exe
if ($signature.Status -ne 'NotSigned') { throw "Expected an unsigned development program: $($signature.Status)" }

$process = Start-Process -FilePath $exe -WorkingDirectory $package -WindowStyle Hidden -PassThru
try {
    Start-Sleep -Seconds 10
    $process.Refresh()
    if ($process.HasExited) { throw "The development process exited with code $($process.ExitCode)." }
    @{
        check = 'development-process-liveness'
        responding = $process.Responding
        mainWindowDetected = ($process.MainWindowHandle -ne 0)
        version = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
        exeSha256 = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    } | ConvertTo-Json
    if (!$process.Responding) { throw 'The development process is not responding.' }
} finally {
    if (!$process.HasExited) {
        [void]$process.CloseMainWindow()
        if (!$process.WaitForExit(3000)) { $process.Kill(); $process.WaitForExit() }
    }
    $process.Dispose()
}
