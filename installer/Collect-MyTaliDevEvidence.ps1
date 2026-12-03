#Requires -Version 5.1
[CmdletBinding()]
param([switch]$Smoke)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $principal = New-Object Security.Principal.WindowsPrincipal $identity
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run the development evidence collector in a standard PowerShell session.'
    }
} finally { $identity.Dispose() }

$build = [int](Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' 'CurrentBuildNumber')
$os = Get-CimInstance Win32_OperatingSystem -Property ProductType
if ($build -lt 22000 -or $os.ProductType -ne 1 -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    throw 'Windows 11 x64 and a native x64 PowerShell process are required.'
}

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$id = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$run = New-Item -ItemType Directory -Path (Join-Path $root "artifacts\dev-evidence-$id")
$raw = (New-Item -ItemType Directory -Path (Join-Path $run.FullName 'private')).FullName
$target = (New-Item -ItemType Directory -Path (Join-Path $run.FullName 'testdata')).FullName
$payload = Join-Path $run.FullName 'payload'
$checks = [ordered]@{ environment = 'Windows 11 x64'; buildNumber = $build }
$commit = ''
$current = 'preflight'
$oldTestRoot = $env:THALITA_TEST_ROOT
$oldRepo = $env:THALITA_REPO_ROOT
$oldTmp = $env:TMP
$oldTemp = $env:TEMP

function Invoke-LoggedNative {
    param([string]$Log, [string]$Executable, [string[]]$Arguments)
    # Preserve native stderr as evidence on Windows PowerShell 5.1 and check the real exit code.
    $ErrorActionPreference = 'Continue'
    & $Executable @Arguments 2>&1 | Tee-Object -FilePath (Join-Path $raw $Log)
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($code -ne 0) { throw "$Executable exited with code $code. See $Log." }
}

try {
    $commit = (& git rev-parse HEAD | Select-Object -First 1)
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[a-f0-9]{40}$') { throw 'A Git checkout is required.' }
    $changes = @(& git status --porcelain)
    if ($LASTEXITCODE -ne 0) { throw 'Git status failed.' }
    $checks['worktreeClean'] = $changes.Count -eq 0
    $sdk = (& dotnet --version | Select-Object -First 1)
    if ($LASTEXITCODE -ne 0 -or $sdk -ne '10.0.404') { throw "Expected SDK 10.0.404, observed $sdk." }
    $checks['sdk'] = $sdk

    $current = 'strictRestore'
    $solution = 'dotnet/ProjectThalita.sln'
    Invoke-LoggedNative 'restore.log' 'dotnet' @('restore', $solution, '-m:1', '-p:RequireNuGetAudit=true')
    $checks[$current] = 'Passed'

    $current = 'nugetAudit'
    & ./installer/Test-NuGetVulnerabilities.ps1 -ReportPath (Join-Path $raw 'nuget-audit.txt')
    $checks[$current] = 'Passed'

    $current = 'releaseBuild'
    Invoke-LoggedNative 'build.log' 'dotnet' @('build', $solution, '-c', 'Release', '--no-restore', '-m:1', '-warnaserror', '-p:UseSharedCompilation=false')
    $checks[$current] = 'Passed'

    $current = 'nonIntegration'
    $env:THALITA_REPO_ROOT = $root
    $env:THALITA_TEST_ROOT = $target
    $env:TMP = $target
    $env:TEMP = $target
    Invoke-LoggedNative 'tests.log' './dotnet/tests/Thalita.Tests/bin/Release/net10.0-windows/Thalita.Tests.exe' @(
        '-trait-', 'Category=Integration', '-failSkips', '-result-trx', (Join-Path $raw 'Tests.trx'))
    [xml]$trx = Get-Content -LiteralPath (Join-Path $raw 'Tests.trx') -Raw -Encoding UTF8
    $count = $trx.TestRun.ResultSummary.Counters
    if ([int]$count.total -lt 1 -or [int]$count.passed -ne [int]$count.total -or
        [int]$count.failed -ne 0 -or [int]$count.error -ne 0 -or [int]$count.notExecuted -ne 0) {
        throw 'TRX is empty or contains failed or omitted tests.'
    }
    $checks[$current] = 'Passed'

    $current = 'preservedSource'
    & ./installer/Test-PreservedSource.ps1 6>&1 | Tee-Object -FilePath (Join-Path $raw 'preserved-source.log')
    $checks[$current] = 'Passed'

    $current = 'sourceArchive'
    if ($checks['worktreeClean']) {
        & ./installer/Test-SourceArchive.ps1 -ReportDirectory $raw
        $checks[$current] = 'Passed'
    } else { $checks[$current] = 'Pending: worktree has local differences' }

    $current = 'buildTools'
    foreach ($tool in @('PackageVerifier', 'ClockComparison')) {
        Invoke-LoggedNative "$tool-build.log" 'dotnet' @(
            'build', "tools/$tool/$tool.csproj", '-c', 'Release', '-m:1', '-warnaserror', '-p:UseSharedCompilation=false')
    }
    $checks[$current] = 'Passed'

    $current = 'publishDevelopment'
    Invoke-LoggedNative 'publish.log' 'dotnet' @(
        'publish', 'dotnet/src/Thalita.UI/Thalita.UI.csproj', '-c', 'Release', '-r', 'win-x64',
        '--self-contained', 'true', '-m:1', '-warnaserror', '-p:RequireNuGetAudit=true',
        '-p:UseSharedCompilation=false', '-o', $payload)
    & ./installer/Prune-ReleasePayload.ps1 -PackageRoot $payload 6>&1 | Tee-Object -FilePath (Join-Path $raw 'prune.log')
    $checks[$current] = 'Passed'

    $current = 'packageVerifier'
    $version = ([xml](Get-Content -LiteralPath 'ProductVersion.props' -Raw -Encoding UTF8)).Project.PropertyGroup.MyTaliVersion
    Invoke-LoggedNative 'package-verifier.jsonl' 'dotnet' @(
        'tools/PackageVerifier/bin/Release/net10.0/PackageVerifier.dll',
        '--development', $payload, 'dotnet/tests/Thalita.Tests/Fixtures/OriginalCatalog.json',
        $version, 'validation/original-executors.json')
    $checks[$current] = 'Passed'

    $current = 'payloadHashesAndSbom'
    $files = @(Get-ChildItem -LiteralPath $payload -Recurse -File | Sort-Object FullName)
    $files | ForEach-Object {
        (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash + '  ' +
            $_.FullName.Substring($payload.Length + 1).Replace('\', '/')
    } | Set-Content -LiteralPath (Join-Path $raw 'SHA256SUMS.txt') -Encoding UTF8
    $dependencies = @((Join-Path $payload 'MyTali.deps.json'), (Join-Path $payload 'Thalita.Broker.deps.json'))
    & ./installer/New-MyTaliSbom.ps1 -DependencyFile $dependencies -OutputPath (Join-Path $raw 'SBOM.cdx.json')
    $checks[$current] = 'Captured for unsigned development payload'

    $current = 'developmentSmoke'
    if ($Smoke) {
        $smokeOutput = @(& ./installer/Test-DevelopmentWindow.ps1 -PackageRoot $payload)
        $smokeOutput | Set-Content -LiteralPath (Join-Path $raw 'smoke.log') -Encoding UTF8
        # The helper prints verifier JSON and a separate liveness JSON object.
        $observation = ($smokeOutput | Select-Object -Last 1) | ConvertFrom-Json
        if (!$observation.mainWindowDetected -or !$observation.responding) {
            throw 'No responding main window was observed.'
        }
        $checks[$current] = 'Passed: main window responding'
    } else { $checks[$current] = 'Not run: use -Smoke to open the development app briefly' }
} catch {
    $checks[$current] = 'Failed or blocked; inspect local evidence'
    throw
} finally {
    $env:THALITA_TEST_ROOT = $oldTestRoot
    $env:THALITA_REPO_ROOT = $oldRepo
    $env:TMP = $oldTmp
    $env:TEMP = $oldTemp
    & ./installer/Get-ValidationStatus.ps1 -ReportDirectory $raw -SourceCommit $commit -Checks $checks
    Write-Host "Evidence saved locally: $raw"
}
