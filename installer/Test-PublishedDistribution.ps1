# Deliberately refuses personal PCs and self-hosted runners.
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Use only a disposable GitHub-hosted Windows runner' }
if ($env:GITHUB_REPOSITORY -ne 'pablohps32-oss/MyTali') { throw 'Unexpected repository' }
$installRoot = Join-Path $env:ProgramFiles 'My Tali'
$sharedData = Join-Path $env:ProgramData 'ProjectThalita'
$localData = Join-Path $env:LOCALAPPDATA 'ProjectThalita'
$registry = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{8D6B4A1E-301F-49D2-9B61-7C3042C5E931}_is1'
if ((Test-Path -LiteralPath $installRoot) -or (Test-Path -LiteralPath $sharedData) -or (Test-Path -LiteralPath $registry)) { throw 'Fresh app/data/registration required' }
# The preceding controlled download test may have created only its empty update staging directory.
if (Test-Path -LiteralPath $localData) {
    $existing = @(Get-ChildItem -LiteralPath $localData -Recurse -File -Force)
    if ($existing.Count) { throw 'Fresh local data required' }
}
$work = Join-Path $env:RUNNER_TEMP ('MyTali-Installer-Test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
New-Item -ItemType Directory -Force 'artifacts/reports' | Out-Null
$report = [ordered]@{
    sourceCommit = $env:GITHUB_SHA
    testedAppCommit = '4cf4a91e092ca3903beb439030a131028704f10e'
    release = 'v3.2.3-beta.2'
    environment = @{ os = [Environment]::OSVersion.VersionString; image = $env:ImageVersion; type = 'Disposable GitHub-hosted Windows Server; not a Windows 11 client or physical sensor test' }
    steps = @()
    scope = 'Real published installer processes and byte preservation of synthetic sentinels; not journal replay or in-app/UAC GUI coverage'
    protectedOptimizationsApplied = $false
    personalDataTouched = $false
    windowsProtectionChanges = $false
    windows11ClientCompatibility = 'Pending'
    physicalCpuComparison = 'Pending'
    inAppSignedUpdateEndToEnd = 'Pending; public Authenticode trust unavailable'
}
function Record-Step($name, $details) { $script:report.steps += @{ name = $name; details = $details }; Write-Host ('VALIDATION ' + $name + ' ' + ($details | ConvertTo-Json -Compress)) }
function Run-Installer($name, $file, $arguments) {
    $process = Start-Process -FilePath $file -ArgumentList $arguments -PassThru -WindowStyle Hidden
    $deadline = [DateTime]::UtcNow.AddMinutes(3)
    while (!$process.WaitForExit(15000)) {
        if ([DateTime]::UtcNow -gt $deadline) { $process.Kill($true); throw ('Installer timeout: ' + $name) }
        Write-Host ('Waiting for ' + $name)
    }
    $code = $process.ExitCode
    Record-Step $name @{ exitCode = $code }
    return $code
}
function Require-Success($name, $code) { if ($code -ne 0) { throw ($name + ' did not finish without reboot/error: ' + $code) } }
function Installed-Version { if (!(Test-Path -LiteralPath $registry)) { return $null }; return (Get-ItemProperty -LiteralPath $registry).DisplayVersion }
function Registered-Uninstaller {
    $text = (Get-ItemProperty -LiteralPath $registry).UninstallString
    if ($text -notmatch '^"([^\"]+)"$') { throw 'Unexpected uninstall command format' }
    $file = [IO.Path]::GetFullPath($Matches[1])
    if (![IO.Path]::GetDirectoryName($file).Equals($script:installRoot, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($file) -notmatch '^unins[0-9]{3}\.exe$' -or !(Test-Path -LiteralPath $file)) { throw 'Uninstaller outside verified app installation' }
    return $file
}
function App-Snapshot {
    $values = [ordered]@{}
    Get-ChildItem -LiteralPath $installRoot -Recurse -File | Where-Object { $_.Name -notlike 'unins*' } | Sort-Object FullName | ForEach-Object {
        $values[$_.FullName.Substring($installRoot.Length + 1)] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }
    return ($values | ConvertTo-Json -Compress -Depth 4)
}
$fixtures = @(
    @{ path = (Join-Path $localData 'update-preferences.json'); content = '{"Channel":"beta","CheckAutomatically":false,"LastCheckUtc":null}' },
    @{ path = (Join-Path $sharedData 'journal\validation-sentinel.txt'); content = 'Synthetic history preservation marker; not an executable journal' },
    @{ path = (Join-Path $sharedData 'quarantine\validation-only\payload.tmp'); content = 'Disposable quarantine preservation marker' }
)
function Check-Fixtures {
    foreach ($item in $script:fixtures) {
        if (!(Test-Path -LiteralPath $item.path) -or (Get-FileHash -LiteralPath $item.path -Algorithm SHA256).Hash -ne $item.hash) { throw 'Synthetic user-data preservation failed' }
    }
}
try {
    $downloads = @(
        @{ name = 'current'; version = 'v3.2.3-beta.2'; hash = '0EA676990600F87A38C89CE925F408F1027EC86D286198B60B40778C4DB87A4A' },
        @{ name = 'previous'; version = 'v3.2.2-beta.1'; hash = '492E30E565F7EBB672505078BCD326419CC3A8EF25B81A22FA4534031B484104' }
    )
    foreach ($download in $downloads) {
        $download.path = Join-Path $work ($download.name + '.exe')
        Invoke-WebRequest -Uri ('https://github.com/pablohps32-oss/MyTali/releases/download/' + $download.version + '/MyTali-Setup-x64.exe') -OutFile $download.path
        if ((Get-FileHash -LiteralPath $download.path -Algorithm SHA256).Hash -ne $download.hash) { throw 'Pinned installer hash mismatch' }
        $signature = Get-AuthenticodeSignature -LiteralPath $download.path
        if ($signature.SignerCertificate.Thumbprint -ne '230A0759F003F862D4196D66291E609011AD1034') { throw 'Installer signer identity mismatch' }
        Record-Step ('download-' + $download.name) @{ sha256 = $download.hash; signatureStatus = $signature.Status.ToString(); publicTrustAssumed = $false }
    }
    $current = $downloads[0].path; $previous = $downloads[1].path
    $trustFile = Join-Path $work 'update-trust.json'
    Invoke-WebRequest -Uri 'https://github.com/pablohps32-oss/MyTali/releases/download/v3.2.3-beta.2/update-trust.json' -OutFile $trustFile
    if ((Get-FileHash -LiteralPath $trustFile -Algorithm SHA256).Hash -ne 'EF493A96E5ECB2E97ED927EF8C06B34CB52CB137AD3978590726A1D3B3FC4525') { throw 'Pinned public trust descriptor mismatch' }
    foreach ($item in $fixtures) {
        New-Item -ItemType Directory -Force ([IO.Path]::GetDirectoryName($item.path)) | Out-Null
        [IO.File]::WriteAllText($item.path, $item.content)
        $item.hash = (Get-FileHash -LiteralPath $item.path -Algorithm SHA256).Hash
    }
    $common = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS'
    Require-Success 'clean-install' (Run-Installer 'clean-install' $current ($common + ' /DIR="' + $installRoot + '" /LOG="' + (Join-Path $work 'clean-install.log') + '"'))
    if ((Installed-Version) -ne '3.2.3') { throw 'Clean install registration mismatch' }
    & dotnet './tools/PackageVerifier/bin/Release/net10.0/PackageVerifier.dll' $installRoot '230A0759F003F862D4196D66291E609011AD1034' './dotnet/tests/Thalita.Tests/Fixtures/OriginalCatalog.json' '3.2.3' $trustFile
    if ($LASTEXITCODE) { throw 'Installed UI/Broker/catalog/update pins mismatch' }
    Check-Fixtures
    Record-Step 'clean-installed-package' @{ verified = $true; numericVersion = '3.2.3'; originalCatalog = 89 }
    Require-Success 'clean-uninstall' (Run-Installer 'clean-uninstall' (Registered-Uninstaller) ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="' + (Join-Path $work 'clean-uninstall.log') + '"'))
    if ((Test-Path -LiteralPath (Join-Path $installRoot 'MyTali.exe')) -or (Installed-Version)) { throw 'Uninstall left app registration/executable' }
    Check-Fixtures
    Record-Step 'clean-uninstall-data-preserved' @{ verified = $true }
    Require-Success 'previous-install' (Run-Installer 'previous-install' $previous ($common + ' /DIR="' + $installRoot + '" /LOG="' + (Join-Path $work 'previous-install.log') + '"'))
    if ((Installed-Version) -ne '3.2.2') { throw 'Previous install version mismatch' }
    $beforeFailure = App-Snapshot
    $blocked = Join-Path $work 'not-a-directory'
    [IO.File]::WriteAllText($blocked, 'Controlled preparation failure')
    $failedCode = Run-Installer 'upgrade-preparation-failure' $current ($common + ' /DIR="' + $blocked + '" /LOG="' + (Join-Path $work 'failed-upgrade.log') + '"')
    if ($failedCode -eq 0 -or $failedCode -eq 3010) { throw 'Expected an aborted installation, not success/reboot' }
    if ((Installed-Version) -ne '3.2.2' -or (App-Snapshot) -ne $beforeFailure) { throw 'Old installed payload changed after preparation failure' }
    Check-Fixtures
    Record-Step 'failure-preserved-old-install' @{ verified = $true; scope = 'Preparation failure before file replacement; not power-loss rollback' }
    Require-Success 'upgrade-3.2.2-to-3.2.3' (Run-Installer 'upgrade-3.2.2-to-3.2.3' $current ($common + ' /DIR="' + $installRoot + '" /LOG="' + (Join-Path $work 'upgrade.log') + '"'))
    if ((Installed-Version) -ne '3.2.3') { throw 'Upgrade registration mismatch' }
    & dotnet './tools/PackageVerifier/bin/Release/net10.0/PackageVerifier.dll' $installRoot '230A0759F003F862D4196D66291E609011AD1034' './dotnet/tests/Thalita.Tests/Fixtures/OriginalCatalog.json' '3.2.3' $trustFile
    if ($LASTEXITCODE) { throw 'Upgraded package verification failed' }
    Check-Fixtures
    Record-Step 'upgrade-data-preserved' @{ verified = $true }
    Require-Success 'final-uninstall' (Run-Installer 'final-uninstall' (Registered-Uninstaller) '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART')
    Check-Fixtures
    if ((Test-Path -LiteralPath (Join-Path $installRoot 'MyTali.exe')) -or (Installed-Version)) { throw 'Final uninstall incomplete' }
    Record-Step 'final-uninstall-data-preserved' @{ verified = $true }
    $report.result = 'Passed within stated scope'
} catch {
    $report.result = 'Failed'
    $report.failure = $_.Exception.Message
    throw
} finally {
    $report | ConvertTo-Json -Depth 8 | Set-Content 'artifacts/reports/installed-distribution.json' -Encoding utf8
    # Setup logs belong only to this disposable hosted runner; no personal host logs are read.
    Get-ChildItem -LiteralPath $work -Filter '*.log' -File | Copy-Item -Destination 'artifacts/reports'
}
