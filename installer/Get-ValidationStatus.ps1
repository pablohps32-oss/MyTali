[CmdletBinding()]
param(
    [string]$ReportDirectory = 'artifacts/reports',
    [string]$SourceCommit = $env:GITHUB_SHA,
    [string]$RunUrl,
    [System.Collections.IDictionary]$Checks = @{}
)

$ErrorActionPreference = 'Stop'
$directory = New-Item -ItemType Directory -Force $ReportDirectory
$trxPath = Join-Path $directory.FullName 'Tests.trx'
$tests = $null
$contracts = [ordered]@{}
if (Test-Path -LiteralPath $trxPath -PathType Leaf) {
    [xml]$trx = Get-Content -LiteralPath $trxPath -Raw -Encoding UTF8
    $counters = $trx.TestRun.ResultSummary.Counters
    if (!$counters) { throw 'The TRX file does not have test counters.' }
    $tests = [ordered]@{
        total = [int]$counters.total
        executed = [int]$counters.executed
        passed = [int]$counters.passed
        failed = [int]$counters.failed
        skipped = [int]$counters.notExecuted
        errors = [int]$counters.error
        sha256 = (Get-FileHash -LiteralPath $trxPath -Algorithm SHA256).Hash
    }
    $contractPatterns = [ordered]@{
        BrokerDependencyBoundary = '^Thalita\.Tests\.BrokerDependencyBoundaryTests\.'
        InstallerContractStatic = '^Thalita\.Tests\.InstallerContractTests\.'
        UpdateManifestContract = '^Thalita\.Tests\.(SignedUpdateManifestTests|GitHubUpdateTests)\.'
        ReleaseGateEvidenceValidation = '^Thalita\.Tests\.ReleaseGateContractTests\.'
        BrokerTrustAutomatedChecks = '^Thalita\.Tests\.BrokerExecutableTrustVerifierTests\.'
        LegacyJournalReadOnlyCopy = '^Thalita\.Tests\.SecurityStorageSanitizerTests\.LegacyJournalMigration_'
        LogSanitization = '^Thalita\.Tests\.SecurityStorageSanitizerTests\.LogSanitizer_'
        SfcCbsConflictHandling = '^Thalita\.Tests\.CoreSecurityAndStatsTests\.IntegrityClassifier_'
        PrivacyTaskAllowlist = '^Thalita\.Tests\.WindowsCeipTaskSchedulerTests\.'
        DiskBenchmarkStatistics = '^Thalita\.Tests\.WindowsDiskBenchmarkTests\.'
        LimitedCpuStabilityPolicy = '^Thalita\.Tests\.StabilityTestEngineTests\.'
    }
    foreach ($name in $contractPatterns.Keys) {
        $cases = @($trx.TestRun.Results.UnitTestResult | Where-Object { $_.testName -match $contractPatterns[$name] })
        $passed = @($cases | Where-Object outcome -EQ 'Passed').Count
        $contracts[$name] = [ordered]@{
            observed = $cases.Count
            passed = $passed
            otherOutcomes = $cases.Count - $passed
        }
    }
}
$fileHashes = [ordered]@{}
foreach ($name in @('restore.log', 'build.log', 'nuget-audit.txt', 'archive-verification.txt',
        'preserved-source.log', 'prune.log', 'package-verifier.jsonl', 'development-smoke.log',
        'smoke.log', 'SHA256SUMS.txt', 'SBOM.cdx.json')) {
    $file = Join-Path $directory.FullName $name
    if (Test-Path -LiteralPath $file -PathType Leaf) {
        $fileHashes[$name] = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    }
}
$record = [ordered]@{
    sourceCommit = $SourceCommit
    runUrl = $RunUrl
    scope = 'Non-integration source validation'
    tests = $tests
    contractTests = $contracts
    evidenceSha256 = $fileHashes
    checks = $Checks
    separateEvidenceRequired = @('Windows11Integration', 'UiDpiSmoke', 'HardwareCompatibility', 'PublicAuthenticode', 'UpdateSecurity')
}
$jsonPath = Join-Path $directory.FullName 'validation.json'
$record | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $jsonPath -Encoding UTF8
$state = Get-Content -LiteralPath $jsonPath -Raw -Encoding UTF8 | ConvertFrom-Json

$lines = @(
    ('# Estado de valida' + [char]0xE7 + [char]0xE3 + 'o')
    ''
    "Commit: $($state.sourceCommit)"
    "CI: $($state.runUrl)"
    ''
)
if ($null -eq $state.tests) {
    $lines += 'TRX ausente. Resultado indisponivel.'
} else {
    $lines += ('TRX: {0} total, {1} executados, {2} aprovados, {3} falhas, {4} ignorados, {5} erros.' -f
        $state.tests.total, $state.tests.executed, $state.tests.passed, $state.tests.failed, $state.tests.skipped, $state.tests.errors)
}
$lines += ''
$lines += '| Etapa | Resultado |', '| --- | --- |'
foreach ($check in $state.checks.PSObject.Properties) {
    $lines += "| $($check.Name) | $($check.Value) |"
}
$lines += '', '## Testes de contrato observados', '', '| Contrato | Aprovados | Observados | Outros resultados |', '| --- | ---: | ---: | ---: |'
foreach ($contract in $state.contractTests.PSObject.Properties) {
    $counts = $contract.Value
    $lines += "| $($contract.Name) | $($counts.passed) | $($counts.observed) | $($counts.otherOutcomes) |"
}
$lines += '', ('Evidencia separada exigida: ' + ($state.separateEvidenceRequired -join ', ') + '.')
$lines | Set-Content -LiteralPath (Join-Path $directory.FullName 'Estado-de-validacao.md') -Encoding UTF8
