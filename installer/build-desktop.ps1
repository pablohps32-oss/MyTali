<#
.SYNOPSIS
  Compila o aplicativo Windows My Tali usando a versão central do projeto; release exige evidências aprovadas.
.DESCRIPTION
  Usa o SDK .NET 10 local do repositório, quando disponível. Sem -PackageRelease, gera somente uma build de desenvolvimento.
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [string]$OutputFolder = 'win-x64-dev',
    [switch]$SelfContained,
    [string]$SdkInstallerPath,
    [switch]$CreateZip,
    [switch]$UseExistingRestore,
    [switch]$PackageRelease,
    [switch]$ReleaseCandidate,
    [string]$InstallerOutputBaseFilename,
    [string]$ReleaseGateReport,
    [string]$SigningCertificateThumbprint,
    [string]$TimestampServer,
    [string]$UpdateManifestUrl,
    [string]$UpdateAllowedHosts,
    [string]$UpdatePrimaryKeyId,
    [string]$UpdatePrimaryPublicKeySpki,
    [string]$UpdateRotationKeyId,
    [string]$UpdateRotationPublicKeySpki,
    [string]$UpdateInstallerThumbprint
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$root = $root.Path
$script:EarlySignedBrokerExe = $null
$sln  = Join-Path $root 'dotnet\ProjectThalita.sln'
$uiProj = Join-Path $root 'dotnet\src\Thalita.UI\Thalita.UI.csproj'
$brokerProj = Join-Path $root 'dotnet\src\Thalita.Broker\Thalita.Broker.csproj'
$localDotnet = Join-Path $root '.tools\dotnet10\dotnet.exe'
$dotnetCliHome = Join-Path $root '.tools\dotnet-home'
$productVersionPath = Join-Path $root 'ProductVersion.props'
if (-not (Test-Path -LiteralPath $productVersionPath -PathType Leaf)) {
    throw "Arquivo central de versão não encontrado: $productVersionPath"
}
[xml]$productVersionXml = Get-Content -LiteralPath $productVersionPath -Raw
$productVersion = [string]$productVersionXml.Project.PropertyGroup.MyTaliVersion
if ($productVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw "Versão central inválida em ProductVersion.props: '$productVersion'"
}
$shortProductVersion = ($productVersion -split '\.')[0..1] -join '.'
# Keep the global package cache under a short path. WPF satellite assemblies in
# Microsoft.WindowsDesktop.App.Runtime can otherwise exceed the Win32 path
# limit when the repository itself lives in a deeply nested workspace.
$nugetPackages = Join-Path $root '.n'
if ($Runtime -ne 'win-x64') {
    throw "Runtime '$Runtime' não está validado. Esta versão publica somente win-x64."
}
if ($OutputFolder -notmatch '^win-x64(?:-[A-Za-z0-9]+)*$') {
    throw "Nome de pasta de saída inválido: $OutputFolder"
}
if ($PackageRelease -and -not $SelfContained) {
    throw 'A compilação de release exige publicação autocontida; informe -SelfContained.'
}
if ($ReleaseCandidate -and $PackageRelease) {
    throw 'Use -ReleaseCandidate ou -PackageRelease, nunca ambos.'
}
if ($ReleaseCandidate -and -not $SelfContained) {
    throw 'O candidato de instalador exige publicação autocontida; informe -SelfContained.'
}
if ($PackageRelease -and $UseExistingRestore) {
    throw 'Release não pode usar restauração anterior: a auditoria NuGet atual é obrigatória.'
}
$updateBaseValues = @($UpdateManifestUrl, $UpdateAllowedHosts, $UpdatePrimaryKeyId,
    $UpdatePrimaryPublicKeySpki, $UpdateInstallerThumbprint)
$anyUpdateValue = @($updateBaseValues | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count -gt 0
$allUpdateValuesPresent = @($updateBaseValues | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count -eq $updateBaseValues.Count
if ($anyUpdateValue -and -not $allUpdateValuesPresent) {
    throw 'A configuração do atualizador está incompleta. Informe URL, hosts permitidos, chave P-256 principal, thumbprint do instalador e seus valores correspondentes; use [PREENCHER] antes de habilitar.'
}
if (-not [string]::IsNullOrWhiteSpace($UpdateRotationKeyId) -xor
    -not [string]::IsNullOrWhiteSpace($UpdateRotationPublicKeySpki)) {
    throw 'Chave de rotação incompleta: informe ID e SPKI juntos ou deixe ambos vazios.'
}
foreach ($updateValue in @($UpdateManifestUrl, $UpdateAllowedHosts, $UpdatePrimaryKeyId,
    $UpdatePrimaryPublicKeySpki, $UpdateRotationKeyId, $UpdateRotationPublicKeySpki, $UpdateInstallerThumbprint)) {
    if ($updateValue -match '[;\r\n]') { throw 'Parâmetros do atualizador não podem conter ponto e vírgula ou quebras de linha.' }
}
if (-not [string]::IsNullOrWhiteSpace($InstallerOutputBaseFilename) -and
    (-not $ReleaseCandidate -or $InstallerOutputBaseFilename -notmatch '^MyTali_Setup_RC_[A-Za-z0-9_]+$')) {
    throw 'Nome alternativo permitido somente para candidato RC e deve começar com MyTali_Setup_RC_. O pacote final conserva MyTali_Setup.'
}

$distRoot = [System.IO.Path]::GetFullPath((Join-Path $root 'dist'))
$devRoot = [System.IO.Path]::GetFullPath((Join-Path $distRoot 'dev'))
$outDir = [System.IO.Path]::GetFullPath((Join-Path $devRoot $OutputFolder))
$deliveryDir = [System.IO.Path]::GetFullPath((Join-Path $distRoot 'release'))
$distPrefix = $distRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
$devPrefix = $devRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
if (-not $outDir.StartsWith($devPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Pasta de desenvolvimento fora do destino permitido: $outDir"
}
if (-not $deliveryDir.StartsWith($distPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Pasta de entrega fora do destino permitido: $deliveryDir"
}

$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
if (Test-Path -LiteralPath $localDotnet -PathType Leaf) {
    $dotnetExe = $localDotnet
} elseif ($dotnetCommand) {
    $dotnetExe = $dotnetCommand.Source
} else {
    throw 'SDK .NET 10 não encontrado. Instale o .NET 10 SDK com suporte a WPF.'
}

function Invoke-ProjectDotnet {
    param([Parameter(Mandatory)][string[]]$Arguments)
    $previousLocation = Get-Location
    $previousCliHome = $env:DOTNET_CLI_HOME
    $previousNugetPackages = $env:NUGET_PACKAGES
    $previousCliTelemetryOptOut = $env:DOTNET_CLI_TELEMETRY_OPTOUT
    try {
        Set-Location -LiteralPath $root
        $env:DOTNET_CLI_HOME = $dotnetCliHome
        $env:NUGET_PACKAGES = $nugetPackages
        $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        $effectiveArguments = @($Arguments)
        if ($UseExistingRestore -and $effectiveArguments.Count -gt 0 -and $effectiveArguments[0] -in @('build', 'publish')) {
            $effectiveArguments += '--no-restore'
        }
        if ($PackageRelease) { $effectiveArguments += '-p:RequireNuGetAudit=true' }
        if ($PackageRelease) { $effectiveArguments += "-p:BrokerSignerThumbprint=$SigningCertificateThumbprint" }
        & $dotnetExe @effectiveArguments
        $commandExitCode = $LASTEXITCODE
    } finally {
        Set-Location -LiteralPath $previousLocation.Path
        if ($null -eq $previousCliHome) { Remove-Item Env:DOTNET_CLI_HOME -ErrorAction SilentlyContinue } else { $env:DOTNET_CLI_HOME = $previousCliHome }
        if ($null -eq $previousNugetPackages) { Remove-Item Env:NUGET_PACKAGES -ErrorAction SilentlyContinue } else { $env:NUGET_PACKAGES = $previousNugetPackages }
        if ($null -eq $previousCliTelemetryOptOut) { Remove-Item Env:DOTNET_CLI_TELEMETRY_OPTOUT -ErrorAction SilentlyContinue } else { $env:DOTNET_CLI_TELEMETRY_OPTOUT = $previousCliTelemetryOptOut }
    }
    if ($commandExitCode -ne 0) {
        throw "Comando .NET falhou (exit code $commandExitCode): $($Arguments -join ' ')"
    }
}

$previousLocation = Get-Location
$previousCliHome = $env:DOTNET_CLI_HOME
$previousNugetPackages = $env:NUGET_PACKAGES
$previousCliTelemetryOptOut = $env:DOTNET_CLI_TELEMETRY_OPTOUT
try {
    Set-Location -LiteralPath $root
    $env:DOTNET_CLI_HOME = $dotnetCliHome
    $env:NUGET_PACKAGES = $nugetPackages
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $sdkVersion = & $dotnetExe --version
    $versionExitCode = $LASTEXITCODE
} finally {
    Set-Location -LiteralPath $previousLocation.Path
    if ($null -eq $previousCliHome) { Remove-Item Env:DOTNET_CLI_HOME -ErrorAction SilentlyContinue } else { $env:DOTNET_CLI_HOME = $previousCliHome }
    if ($null -eq $previousNugetPackages) { Remove-Item Env:NUGET_PACKAGES -ErrorAction SilentlyContinue } else { $env:NUGET_PACKAGES = $previousNugetPackages }
    if ($null -eq $previousCliTelemetryOptOut) { Remove-Item Env:DOTNET_CLI_TELEMETRY_OPTOUT -ErrorAction SilentlyContinue } else { $env:DOTNET_CLI_TELEMETRY_OPTOUT = $previousCliTelemetryOptOut }
}
if ($versionExitCode -ne 0 -or $sdkVersion -notmatch '^10\.') {
    throw "O build requer o SDK .NET 10; encontrado: '$sdkVersion'."
}

if (-not [string]::IsNullOrWhiteSpace($SdkInstallerPath)) {
    $SdkInstallerPath = [System.IO.Path]::GetFullPath($SdkInstallerPath)
    if (-not (Test-Path -LiteralPath $SdkInstallerPath -PathType Leaf) -or
        [System.IO.Path]::GetFileName($SdkInstallerPath) -notmatch '^dotnet-sdk-10\.\d+\.\d+-win-x64\.exe$') {
        throw 'O SDK incluído deve ser um instalador .NET 10 x64 com nome de arquivo reconhecido.'
    }
    $sdkSignature = Get-AuthenticodeSignature -LiteralPath $SdkInstallerPath
    if ($sdkSignature.Status -ne 'Valid' -or $sdkSignature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw 'O instalador do SDK não passou na verificação Authenticode da Microsoft; não será incluído.'
    }
}

if ($PackageRelease) {
    if ([string]::IsNullOrWhiteSpace($ReleaseGateReport) -or -not (Test-Path -LiteralPath $ReleaseGateReport -PathType Leaf)) {
        throw 'Empacotamento de release exige -ReleaseGateReport apontando para evidências aprovadas.'
    }
    $gateReport = Get-Content -LiteralPath $ReleaseGateReport -Raw | ConvertFrom-Json
    if ($gateReport.schemaVersion -ne 1 -or $gateReport.product -ne 'My Tali' -or $null -eq $gateReport.gates) {
        throw 'Relatório de gates inválido; esperado RELEASE_GATES.json schemaVersion=1 com uma lista gates.'
    }
    $gateMap = @{}
    foreach ($gate in $gateReport.gates) {
        if ([string]::IsNullOrWhiteSpace([string]$gate.id) -or $gateMap.ContainsKey([string]$gate.id) -or
            [string]$gate.type -notin @('auto', 'manual')) {
            throw 'Relatório de gates contém id vazio ou duplicado.'
        }
        $gateMap[[string]$gate.id] = $gate
        if ($gate.status -eq $true) {
            $relativeEvidence = [string]$gate.evidence
            if ([string]::IsNullOrWhiteSpace($relativeEvidence) -or [System.IO.Path]::IsPathRooted($relativeEvidence) -or
                ($relativeEvidence.Replace('/', '\') -split '\\' | Where-Object { $_ -eq '..' }).Count -gt 0) {
                throw "Gate '$($gate.id)' foi marcado verdadeiro sem caminho de evidência relativo seguro."
            }
            $evidencePath = [System.IO.Path]::GetFullPath((Join-Path $root $relativeEvidence))
            $rootPrefix = $root.TrimEnd([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
            if (-not $evidencePath.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
                -not (Test-Path -LiteralPath $evidencePath -PathType Leaf)) {
                throw "Gate '$($gate.id)' foi marcado verdadeiro, mas a evidência não existe dentro do repositório: $relativeEvidence"
            }
            $evidenceItem = Get-Item -LiteralPath $evidencePath -Force
            if ($evidenceItem.Length -eq 0 -or ($evidenceItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Gate '$($gate.id)' exige um arquivo de evidência não vazio e sem redirecionamento."
            }
            for ($parent = $evidenceItem.Directory; $parent -and $parent.FullName.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase); $parent = $parent.Parent) {
                if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                    throw "Gate '$($gate.id)' tem redirecionamento na pasta de evidência."
                }
            }
        }
    }
    $requiredGates = @(
        'SourceRestore', 'ReleaseBuild', 'AutomatedTests', 'NuGetVulnerabilityAudit', 'PayloadHygiene', 'BrokerDependencyBoundary', 'Sbom', 'SourceArchiveIntegrity',
        'ProtectedAclRuntime',
        'UiDpiSmoke', 'BrokerSecurity', 'InstallUpgradeUninstall', 'Authenticode', 'PerformanceBaseline',
        'HardwareCompatibility', 'ResearchReviewed', 'UpdateSecurity',
        'UpdateManifestContract', 'BrokerTrustAutomatedChecks', 'PipeFuzzIntegration', 'LegacyJournalReadOnlyCopy',
        'LogSanitization', 'SfcCbsConflictHandling', 'InstallerContractStatic', 'ReleaseGateEvidenceValidation',
        'DxgiVideoMemoryRead', 'DiskBenchmarkStatistics', 'LimitedCpuStabilityPolicy', 'PrivacyTaskAllowlist'
    )
    $unpassedGates = @($requiredGates | Where-Object {
        -not $gateMap.ContainsKey($_) -or $gateMap[$_].status -isnot [bool] -or $gateMap[$_].status -ne $true
    })
    if ($unpassedGates.Count -gt 0) {
        throw "Release bloqueado; estes gates não estão aprovados: $($unpassedGates -join ', ')"
    }

    if ([string]::IsNullOrWhiteSpace($SigningCertificateThumbprint) -or [string]::IsNullOrWhiteSpace($TimestampServer)) {
        throw 'Release exige -SigningCertificateThumbprint e -TimestampServer; assinatura Authenticode não pode ser ignorada.'
    }

    $SigningCertificateThumbprint = $SigningCertificateThumbprint.Replace(' ', '').ToUpperInvariant()
    $TimestampUri = $null
    if (-not [Uri]::TryCreate($TimestampServer, [UriKind]::Absolute, [ref]$TimestampUri) -or $TimestampUri.Scheme -notin @('https', 'http')) {
        throw 'TimestampServer precisa ser uma URL HTTP/HTTPS absoluta de uma autoridade de carimbo de tempo confiável.'
    }

    $signingStores = @(
        @{ Location = 'CurrentUser'; Path = "Cert:\CurrentUser\My\$SigningCertificateThumbprint"; Machine = $false },
        @{ Location = 'LocalMachine'; Path = "Cert:\LocalMachine\My\$SigningCertificateThumbprint"; Machine = $true }
    )
    $script:SigningCertificateLocation = $null
    foreach ($store in $signingStores) {
        $candidate = Get-Item -LiteralPath $store.Path -ErrorAction SilentlyContinue
        if ($candidate) {
            if (-not $candidate.HasPrivateKey -or $candidate.NotAfter.ToUniversalTime() -le [DateTime]::UtcNow -or
                $candidate.EnhancedKeyUsageList.ObjectId.Value -notcontains '1.3.6.1.5.5.7.3.3') {
                throw 'O certificado encontrado está expirado, sem chave privada acessível ou sem uso estendido para assinatura de código.'
            }
            $script:SigningCertificateLocation = $store
            break
        }
    }
    if (-not $script:SigningCertificateLocation) {
        throw "Certificado de assinatura de código $SigningCertificateThumbprint não encontrado nos repositórios pessoais do usuário nem do computador. Nenhum certificado foi criado ou exportado."
    }

    $signToolCommand = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($signToolCommand) {
        $script:SignToolPath = $signToolCommand.Source
    } else {
        $windowsKitsBin = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
        $signTool = Get-ChildItem -LiteralPath $windowsKitsBin -Filter signtool.exe -File -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.Directory.Name -eq 'x64' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if (-not $signTool) { throw 'SignTool.exe não foi encontrado no Windows SDK; a assinatura Authenticode é obrigatória para release.' }
        $script:SignToolPath = $signTool.FullName
    }
}

function Invoke-ProjectAuthenticodeSign {
    param([Parameter(Mandatory)][string]$Path)

    $signArguments = @('sign', '/sha1', $SigningCertificateThumbprint, '/fd', 'SHA256', '/tr', $TimestampServer, '/td', 'SHA256')
    if ($script:SigningCertificateLocation.Machine) { $signArguments += '/sm' }
    $signArguments += $Path
    & $script:SignToolPath @signArguments
    if ($LASTEXITCODE -ne 0) { throw "SignTool não conseguiu assinar: $Path" }

    & $script:SignToolPath verify /pa /v $Path
    if ($LASTEXITCODE -ne 0) { throw "A verificação Authenticode não passou: $Path" }
}

Write-Host '[1/5] Compilando a solução e executando a suíte xUnit v3...' -ForegroundColor Cyan
Invoke-ProjectDotnet @('build', $sln, '-c', $Configuration, '-m:1')
$testExe = Join-Path $root "dotnet\tests\Thalita.Tests\bin\$Configuration\net10.0-windows\Thalita.Tests.exe"
if (-not (Test-Path -LiteralPath $testExe -PathType Leaf)) {
    throw "Executável autônomo de testes não foi gerado: $testExe"
}
$previousDotnetRoot = $env:DOTNET_ROOT
$previousTestRoot = $env:THALITA_TEST_ROOT
$previousTestTelemetryOptOut = $env:TESTINGPLATFORM_TELEMETRY_OPTOUT
try {
    $env:DOTNET_ROOT = Split-Path -Parent $dotnetExe
    if ([string]::IsNullOrWhiteSpace($env:THALITA_TEST_ROOT)) {
        $env:THALITA_TEST_ROOT = Join-Path $root '.tools\testdata'
    }
    $env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'
    if ($ReleaseCandidate) {
        $testLogPath = Join-Path $devRoot "$OutputFolder-test-results.log"
        if (Test-Path -LiteralPath $testLogPath) {
            throw "O log de testes já existe; escolha outro OutputFolder para preservar a evidência: $testLogPath"
        }
        $testOutput = & $testExe 2>&1
        $testExitCode = $LASTEXITCODE
        $testOutputText = ($testOutput | Out-String -Width 4096)
        [System.IO.File]::WriteAllText($testLogPath, $testOutputText, (New-Object System.Text.UTF8Encoding($false)))
        $testOutput | ForEach-Object { Write-Output $_ }
    } else {
        & $testExe
        $testExitCode = $LASTEXITCODE
    }
} finally {
    if ($null -eq $previousDotnetRoot) { Remove-Item Env:DOTNET_ROOT -ErrorAction SilentlyContinue } else { $env:DOTNET_ROOT = $previousDotnetRoot }
    if ($null -eq $previousTestRoot) { Remove-Item Env:THALITA_TEST_ROOT -ErrorAction SilentlyContinue } else { $env:THALITA_TEST_ROOT = $previousTestRoot }
    if ($null -eq $previousTestTelemetryOptOut) {
        Remove-Item Env:TESTINGPLATFORM_TELEMETRY_OPTOUT -ErrorAction SilentlyContinue
    } else {
        $env:TESTINGPLATFORM_TELEMETRY_OPTOUT = $previousTestTelemetryOptOut
    }
}
if ($testExitCode -ne 0) { throw "Falha na suíte xUnit v3 (exit code $testExitCode)." }

if (Test-Path -LiteralPath $distRoot) {
    $distItem = Get-Item -LiteralPath $distRoot -Force
    if ($distItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
        throw "Pasta de distribuição é um link/reparse point; limpeza cancelada: $distRoot"
    }
}
if (Test-Path -LiteralPath $outDir) {
    $outItem = Get-Item -LiteralPath $outDir -Force
    if ($outItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
        throw "Pasta de saída é um link/reparse point; limpeza cancelada: $outDir"
    }
    Remove-Item -LiteralPath $outDir -Recurse -Force
}
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

$publishMode = if ($SelfContained) { "Autocontida $Runtime" } else { 'Dependente do runtime .NET 10 (somente desenvolvimento)' }
$publishOptions = if ($SelfContained) {
    @('-r', $Runtime, '--self-contained', 'true')
} else {
    @('--self-contained', 'false', '-p:AppHostRelativeDotNet=../../../.tools/dotnet10')
}
$symbolOptions = if ($PackageRelease -or $ReleaseCandidate) {
    @('-p:DebugType=none', '-p:DebugSymbols=false')
} else {
    @()
}

Write-Host "[3/5] Publicando Thalita.Broker (Thalita.Broker.exe, $publishMode)..." -ForegroundColor Cyan
$brokerTrustBuildProperties = @()
if (-not $PackageRelease) { $brokerTrustBuildProperties += '-p:BrokerSignerThumbprint=' }
Invoke-ProjectDotnet (@('publish', $brokerProj, '-c', $Configuration) + $publishOptions + $symbolOptions + $brokerTrustBuildProperties + @('-p:PublishSingleFile=false', '-m:1', '-o', $outDir))

$brokerExePath = Join-Path $outDir 'Thalita.Broker.exe'
if (-not (Test-Path -LiteralPath $brokerExePath -PathType Leaf)) {
    throw 'Publicação não gerou Thalita.Broker.exe; a UI não será compilada com um pin ausente.'
}
if ($PackageRelease) {
    Write-Host '[3a/5] Assinando e verificando o Broker antes de fixar seu hash na UI...' -ForegroundColor Cyan
    Invoke-ProjectAuthenticodeSign -Path $brokerExePath
    $script:EarlySignedBrokerExe = [System.IO.Path]::GetFullPath($brokerExePath)
}
$expectedBrokerSha256 = (Get-FileHash -LiteralPath $brokerExePath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($expectedBrokerSha256 -notmatch '^[0-9a-f]{64}$') {
    throw 'Não foi possível calcular um SHA-256 válido para o Broker publicado.'
}

Write-Host "[2/5] Publicando My Tali UI com o hash fixado do Broker ($publishMode)..." -ForegroundColor Cyan
$uiTrustBuildProperties = @("-p:BrokerExpectedSha256=$expectedBrokerSha256")
if (-not $PackageRelease) { $uiTrustBuildProperties += '-p:BrokerSignerThumbprint=' }
$uiUpdateBuildProperties = @(
    "-p:MyTaliUpdateManifestUrl=$UpdateManifestUrl",
    "-p:MyTaliUpdateAllowedHosts=$UpdateAllowedHosts",
    "-p:MyTaliUpdatePrimaryKeyId=$UpdatePrimaryKeyId",
    "-p:MyTaliUpdatePrimaryPublicKeySpki=$UpdatePrimaryPublicKeySpki",
    "-p:MyTaliUpdateRotationKeyId=$UpdateRotationKeyId",
    "-p:MyTaliUpdateRotationPublicKeySpki=$UpdateRotationPublicKeySpki",
    "-p:MyTaliUpdateInstallerThumbprint=$UpdateInstallerThumbprint"
)
Invoke-ProjectDotnet (@('publish', $uiProj, '-c', $Configuration) + $publishOptions + $symbolOptions + $uiTrustBuildProperties + $uiUpdateBuildProperties + @('-p:PublishSingleFile=false', '-m:1', '-o', $outDir))
$publishedBrokerHash = (Get-FileHash -LiteralPath $brokerExePath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($publishedBrokerHash -ne $expectedBrokerSha256) {
    throw 'A publicação da UI alterou Thalita.Broker.exe depois da assinatura/hash; o pacote foi recusado para evitar um pin desatualizado.'
}

Write-Host '[3a/5] Removendo arquivos e culturas fora do pacote Windows suportado...' -ForegroundColor Cyan
& (Join-Path $PSScriptRoot 'Prune-ReleasePayload.ps1') -PackageRoot $outDir
if ($LASTEXITCODE -ne 0) { throw 'A higiene da pasta publicada falhou.' }

$brokerDepsPath = Join-Path $outDir 'Thalita.Broker.deps.json'
$protectedDataPath = Join-Path $outDir 'System.Security.Cryptography.ProtectedData.dll'
if (-not (Test-Path -LiteralPath $brokerDepsPath)) {
    throw 'Pacote incompleto: Thalita.Broker.deps.json não foi publicado.'
}
$brokerDepsText = Get-Content -LiteralPath $brokerDepsPath -Raw
if (-not $brokerDepsText.Contains('System.Security.Cryptography.ProtectedData/')) {
    throw 'Pacote incompleto: a dependência DPAPI ProtectedData não consta no manifesto do Broker.'
}
$brokerDeps = $brokerDepsText | ConvertFrom-Json
$forbiddenBrokerPackages = @(
    'LibreHardwareMonitorLib', 'DiskInfoToolkit', 'HidSharp',
    'Mono.Posix.NETStandard', 'RAMSPDToolkit-NDD', 'System.IO.Ports'
)
$forbiddenBrokerDependencies = @(
    $brokerDeps.libraries.PSObject.Properties.Name | Where-Object {
        $libraryName = ($_ -split '/', 2)[0]
        $forbiddenBrokerPackages -contains $libraryName
    }
)
if ($forbiddenBrokerDependencies.Count -gt 0) {
    throw "Thalita.Broker contém dependências exclusivas de sensores/UI: $($forbiddenBrokerDependencies -join ', ')."
}
if (-not (Test-Path -LiteralPath $protectedDataPath)) {
    throw 'Pacote incompleto: System.Security.Cryptography.ProtectedData.dll está ausente. O Broker não poderá usar DPAPI.'
}
Write-Host 'Fronteira do Broker verificada: nenhuma biblioteca de sensores/UI no deps.json publicado.' -ForegroundColor Green

Write-Host '[4/5] Copiando recursos necessários e gerando SHA256_MANIFEST.txt...' -ForegroundColor Cyan
Copy-Item -LiteralPath (Join-Path $root 'knowledge-base\knowledge-base.json') -Destination $outDir -Force
foreach ($supportDocument in @('MANUAL_DO_USUARIO.md', 'THIRD_PARTY_NOTICES.md')) {
    Copy-Item -LiteralPath (Join-Path $root $supportDocument) -Destination $outDir -Force
}
$sensorLicenseDir = Join-Path $outDir 'licenses'
New-Item -ItemType Directory -Path $sensorLicenseDir -Force | Out-Null
foreach ($licenseFile in @('MPL-2.0.txt', 'LibreHardwareMonitor-THIRD-PARTY-NOTICES.txt', 'Vortice.Windows-MIT.txt')) {
    Copy-Item -LiteralPath (Join-Path $root "licenses\$licenseFile") -Destination $sensorLicenseDir -Force
}
if (-not [string]::IsNullOrWhiteSpace($SdkInstallerPath)) {
    Copy-Item -LiteralPath $SdkInstallerPath -Destination $outDir
}

if (-not $PackageRelease) {
    $runtimeNote = if ($SelfContained) { 'Esta pasta inclui o runtime .NET 10 para Windows x64.' } else { 'Esta build exige o runtime .NET 10 para Windows x64 instalado.' }
    $sdkNote = if (-not [string]::IsNullOrWhiteSpace($SdkInstallerPath)) { "`n- Instalador opcional para desenvolvedores: $([System.IO.Path]::GetFileName($SdkInstallerPath)). O app autocontido não precisa dele para abrir." } else { '' }
    $devBuildTitle = if ($ReleaseCandidate) {
        "MY TALI $shortProductVersion — CANDIDATO DEV — SEM ASSINATURA / NÃO VALIDADO PARA LANÇAMENTO"
    } else {
        "MY TALI $shortProductVersion — BUILD DE DESENVOLVIMENTO"
    }
    $devReadme = @"
$devBuildTitle

Estado: build DEV para avaliação; não é edição homologada para lançamento público.
Arquitetura: Windows x64. $runtimeNote
Autoria: Pablo H. P. Silva (Sable), criador e titular. Thalita Azevedo d M é a inspiração do projeto.
Créditos e licenças de dependências estão em THIRD_PARTY_NOTICES.md; esta autoria não substitui os créditos de terceiros.

Como abrir
1. Extraia a pasta inteira do pacote para um local de sua escolha.
2. Execute MyTali.exe.
3. Mantenha os arquivos ao lado do executável; o Broker e os recursos locais são necessários.

Segurança e privacidade
- O aplicativo inicia em Simulação. Uma alteração real exige escolha explícita no aplicativo e as autorizações do Windows aplicáveis.
- O My Tali não transmite o inventário do computador automaticamente.
- O My Tali não tem telas de pagamento, cobrança, conta comercial ou validação de acesso remoto. Os recursos locais funcionam offline.
- A tela Inicialização lista serviços Win32; somente serviços de terceiros identificáveis podem ter o modo alterado. A operação exige confirmação, tenta criar ponto de restauração obrigatório e registra os valores para reversão no diário HMAC. Serviços essenciais, drivers e executáveis da pasta do Windows são protegidos.
- A tela também lista tarefas agendadas; somente tarefas de terceiros com uma ação executável identificada em Program Files podem ser habilitadas/desabilitadas. Cada mudança exige confirmação, ponto de restauração e registro para reversão no diário HMAC.
- O overlay pode mostrar FPS aproximados e frametime quando a opção PresentMon é habilitada e um executável externo confiável é selecionado. A coleta pode depender do ETW do Windows; não há injeção nem elevação automática.
- Não use a limpeza ou as alterações reais em arquivos/sistema que você não possa recuperar.

Integridade e assinatura
- SHA256_MANIFEST.txt lista hashes locais dos arquivos deste pacote, exceto o próprio manifesto.
- O manifesto ajuda a detectar corrupção quando comparado a uma cópia confiável; ele não autentica o publicador.
- Assinatura Authenticode: não assinada nesta build.
$sdkNote

Esta pasta é portátil e não inclui instalador. Para suporte, consulte MANUAL_DO_USUARIO.md.
"@
    [System.IO.File]::WriteAllText((Join-Path $outDir 'README.txt'), $devReadme, (New-Object System.Text.UTF8Encoding($false)))
}

if ($PackageRelease) {
    $requiredSignedFiles = @('MyTali.exe', 'MyTali.dll', 'Thalita.Broker.exe', 'Thalita.Broker.dll')
    foreach ($name in $requiredSignedFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $outDir $name) -PathType Leaf)) {
            throw "Binário principal exigido para assinatura não encontrado: $name"
        }
    }

    $applicationBinaries = @(Get-ChildItem -LiteralPath $outDir -Recurse -File | Where-Object {
        $_.Name -match '^(MyTali\.(exe|dll)|Thalita\.[A-Za-z0-9_.-]+\.(exe|dll))$'
    })
    if ($applicationBinaries.Count -lt $requiredSignedFiles.Count) {
        throw 'A lista de binários próprios para assinatura está incompleta.'
    }
    foreach ($binary in $applicationBinaries) {
        if ($script:EarlySignedBrokerExe -and
            [System.IO.Path]::GetFullPath($binary.FullName).Equals($script:EarlySignedBrokerExe, [System.StringComparison]::OrdinalIgnoreCase)) {
            continue
        }
        Invoke-ProjectAuthenticodeSign -Path $binary.FullName
    }
    Write-Host "Assinatura Authenticode verificada em $($applicationBinaries.Count) binários próprios." -ForegroundColor Green
}

$manifest = New-Object System.Collections.Generic.List[string]
$manifest.Add("# SHA-256 MANIFEST — My Tali $shortProductVersion Distribution")
$manifest.Add("# Gerado em: $((Get-Date).ToUniversalTime().ToString('O'))")
$manifest.Add('')
Get-ChildItem -LiteralPath $outDir -Recurse -File | Sort-Object FullName | ForEach-Object {
    $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $rel  = $_.FullName.Substring($outDir.Length + 1).Replace('\', '/')
    $manifest.Add("$hash  $rel")
}
[System.IO.File]::WriteAllLines((Join-Path $outDir 'SHA256_MANIFEST.txt'), $manifest, (New-Object System.Text.UTF8Encoding($false)))

$manifestPath = Join-Path $outDir 'SHA256_MANIFEST.txt'
$manifestEntries = @{}
foreach ($line in Get-Content -LiteralPath $manifestPath) {
    if ([string]::IsNullOrWhiteSpace($line) -or $line.StartsWith('#')) { continue }
    if ($line -notmatch '^([0-9A-Fa-f]{64})  (.+)$') {
        throw "Linha inválida no manifesto SHA-256: $line"
    }
    $expectedHash = $Matches[1].ToLowerInvariant()
    $relativePath = $Matches[2].Replace('/', [System.IO.Path]::DirectorySeparatorChar)
    if ([System.IO.Path]::IsPathRooted($relativePath) -or $relativePath.Split([System.IO.Path]::DirectorySeparatorChar) -contains '..') {
        throw "Caminho inválido no manifesto SHA-256: $relativePath"
    }
    if ($manifestEntries.ContainsKey($relativePath)) {
        throw "Arquivo duplicado no manifesto SHA-256: $relativePath"
    }
    $manifestEntries[$relativePath] = $expectedHash
    $publishedFile = Join-Path $outDir $relativePath
    if (-not (Test-Path -LiteralPath $publishedFile -PathType Leaf)) {
        throw "Arquivo listado no manifesto não existe: $relativePath"
    }
    $actualHash = (Get-FileHash -LiteralPath $publishedFile -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $expectedHash) {
        throw "Hash SHA-256 divergente após a publicação: $relativePath"
    }
}
$publishedFiles = @(Get-ChildItem -LiteralPath $outDir -Recurse -File | Where-Object { $_.FullName -ne $manifestPath })
if ($manifestEntries.Count -ne $publishedFiles.Count) {
    throw "Manifesto incompleto: $($manifestEntries.Count) entradas para $($publishedFiles.Count) arquivos publicados."
}
Write-Host "Manifesto SHA-256 verificado: $($manifestEntries.Count) arquivos." -ForegroundColor Green

if ($CreateZip) {
    if ($PackageRelease) { throw 'A opção -CreateZip está disponível somente para pacotes DEV.' }
    $zipPath = Join-Path $devRoot "MyTali-$productVersion-DEV-$OutputFolder.zip"
    if (Test-Path -LiteralPath $zipPath) {
        throw "O ZIP já existe; escolha outro OutputFolder para preservar o arquivo existente: $zipPath"
    }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem -LiteralPath $outDir -Recurse -File) {
            $relativePath = $file.FullName.Substring($outDir.Length).TrimStart([char[]]@('\', '/'))
            $entryName = $relativePath.Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive, $file.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal
            ) | Out-Null
        }
    } finally {
        $archive.Dispose()
    }

    $archiveForVerification = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    $archiveSha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        $archiveManifestEntry = $archiveForVerification.GetEntry('SHA256_MANIFEST.txt')
        if (-not $archiveManifestEntry) { throw 'O ZIP não contém SHA256_MANIFEST.txt.' }

        $archiveManifest = @{}
        $manifestReader = New-Object System.IO.StreamReader($archiveManifestEntry.Open())
        try {
            while ($null -ne ($manifestLine = $manifestReader.ReadLine())) {
                if ([string]::IsNullOrWhiteSpace($manifestLine) -or $manifestLine.StartsWith('#')) { continue }
                if ($manifestLine -notmatch '^([0-9A-Fa-f]{64})  (.+)$') {
                    throw "Entrada inválida no manifesto interno do ZIP: $manifestLine"
                }
                $entryPath = $Matches[2]
                if ($entryPath.Contains('\') -or [System.IO.Path]::IsPathRooted($entryPath) -or $entryPath.Split('/') -contains '..') {
                    throw "Caminho inseguro no manifesto interno do ZIP: $entryPath"
                }
                if ($archiveManifest.ContainsKey($entryPath)) { throw "Caminho duplicado no manifesto interno do ZIP: $entryPath" }
                $archiveManifest[$entryPath] = $Matches[1].ToLowerInvariant()
            }
        } finally { $manifestReader.Dispose() }

        $archiveFileCount = 0
        foreach ($entry in $archiveForVerification.Entries) {
            if ($entry.FullName -eq 'SHA256_MANIFEST.txt') { continue }
            if ($entry.FullName.Contains('\')) { throw "Separador de caminho inválido no ZIP: $($entry.FullName)" }
            if (-not $archiveManifest.ContainsKey($entry.FullName)) { throw "Arquivo ausente do manifesto interno do ZIP: $($entry.FullName)" }
            $entryStream = $entry.Open()
            try { $actualEntryHash = ([System.BitConverter]::ToString($archiveSha256.ComputeHash($entryStream))).Replace('-', '').ToLowerInvariant() }
            finally { $entryStream.Dispose() }
            if ($actualEntryHash -ne $archiveManifest[$entry.FullName]) { throw "Hash divergente dentro do ZIP: $($entry.FullName)" }
            $archiveFileCount++
        }
        if ($archiveFileCount -ne $archiveManifest.Count) {
            throw "Manifesto interno não corresponde ao ZIP: $($archiveManifest.Count) arquivos listados e $archiveFileCount entradas."
        }
    } finally {
        $archiveSha256.Dispose()
        $archiveForVerification.Dispose()
    }

    $zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $zipHashSidecar = $zipPath + '.sha256'
    $zipHashText = "$zipHash  $([System.IO.Path]::GetFileName($zipPath))$([System.Environment]::NewLine)"
    [System.IO.File]::WriteAllText($zipHashSidecar, $zipHashText, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "Manifesto conferido dentro do ZIP: $archiveFileCount arquivos." -ForegroundColor Green
    Write-Host "SHA-256 lateral criado: $zipHashSidecar" -ForegroundColor Green
    Write-Host "Pacote ZIP DEV criado: $zipPath" -ForegroundColor Green
}

Write-Host '[5/5] Verificando Inno Setup (ISCC.exe)...' -ForegroundColor Cyan
if (-not ($PackageRelease -or $ReleaseCandidate)) {
    Write-Host "[DESENVOLVIMENTO] Artefatos $publishMode em $outDir. Nenhum instalador ou pacote de release foi criado." -ForegroundColor Yellow
    return
}
$iscc = Get-Command iscc -ErrorAction SilentlyContinue
if (-not $iscc) {
    foreach ($defaultIscc in @(
        'C:\Program Files (x86)\Inno Setup 7\ISCC.exe',
        'C:\Program Files\Inno Setup 7\ISCC.exe',
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe',
        (Join-Path $root '..\..\tools\innosetup-7.1.1\ISCC.exe')
    )) {
        if (Test-Path -LiteralPath $defaultIscc) { $iscc = Get-Item -LiteralPath $defaultIscc; break }
    }
}
if ($iscc) {
    $issPath = Join-Path $PSScriptRoot 'ThalitaSetup.iss'
    $isccPath = if ($iscc -is [System.IO.FileInfo]) { $iscc.FullName } else { $iscc.Source }
    $installerBaseName = if ($ReleaseCandidate) {
        if ([string]::IsNullOrWhiteSpace($InstallerOutputBaseFilename)) { 'MyTali_Setup_RC' } else { $InstallerOutputBaseFilename }
    } else { 'MyTali_Setup' }
    $installerPath = Join-Path $distRoot "installer\$installerBaseName.exe"
    $installerArguments = @("/DMyAppVersion=$productVersion", "/DMyDistDir=$outDir", "/DMyOutputBaseFilename=$installerBaseName")
    if ($ReleaseCandidate) { $installerArguments += '/DMyReleaseCandidate=1' }
    if (Test-Path -LiteralPath $installerPath) {
        throw "O instalador já existe; nenhum arquivo foi sobrescrito: $installerPath"
    }
    & $isccPath @installerArguments $issPath
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o instalador Inno Setup.' }
    if (-not (Test-Path -LiteralPath $installerPath -PathType Leaf)) { throw "Instalador esperado não encontrado: $installerPath" }
    if ($PackageRelease) {
        Invoke-ProjectAuthenticodeSign -Path $installerPath
        if (Test-Path -LiteralPath $deliveryDir) {
            $deliveryItem = Get-Item -LiteralPath $deliveryDir -Force
            if ($deliveryItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
                throw "Pasta de entrega é um link/reparse point; limpeza cancelada: $deliveryDir"
            }
            Remove-Item -LiteralPath $deliveryDir -Recurse -Force
        }
        New-Item -ItemType Directory -Path $deliveryDir -Force | Out-Null
        Copy-Item -LiteralPath $installerPath -Destination (Join-Path $deliveryDir 'MyTali_Setup.exe')
        $setupHash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
        $readme = @"
MY TALI $shortProductVersion — INSTALAÇÃO

Arquivos deste pacote:
- MyTali_Setup.exe: instalador Windows x64.
- README.txt: estas instruções e o hash SHA-256 do instalador.

Instalação
1. Abra MyTali_Setup.exe.
2. Revise o destino e confirme no Controle de Conta de Usuário quando solicitado.
3. Inicie o My Tali pelo atalho criado.

O aplicativo inicia em modo Simulação. Operações reais exigem confirmação explícita no aplicativo. O inventário permanece local e não é enviado automaticamente.

Compatibilidade: Windows 11 x64 (build 22000 ou posterior).
SHA-256: $setupHash
Assinatura Authenticode: verificada com o certificado de assinatura de código configurado.
"@
        [System.IO.File]::WriteAllText((Join-Path $deliveryDir 'README.txt'), $readme, (New-Object System.Text.UTF8Encoding($false)))
        $unexpected = @(Get-ChildItem -LiteralPath $deliveryDir -Force | Where-Object { $_.Name -notin @('MyTali_Setup.exe', 'README.txt') })
        if ($unexpected.Count -gt 0) { throw 'A pasta de entrega contém arquivos além do instalador e README.txt.' }
        Write-Host '[OK] Pacote assinado em dist\release: MyTali_Setup.exe e README.txt' -ForegroundColor Green
    } else {
        $signature = Get-AuthenticodeSignature -LiteralPath $installerPath
        if ($signature.Status -ne 'NotSigned') {
            throw "O candidato deve permanecer sem assinatura; estado inesperado: $($signature.Status)"
        }
        $setupHash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
        $candidateReadme = @"
CANDIDATO DEV — SEM ASSINATURA / NÃO VALIDADO PARA LANÇAMENTO

My Tali $shortProductVersion, Windows x64.
Este instalador serve para avaliação controlada. Não é uma edição final.
O aplicativo inicia em Simulação. A instalação, atualização, desinstalação, UAC/Broker e alterações reais do Windows não foram validadas por este build.
Não distribua publicamente. A assinatura Authenticode depende de certificado legítimo do titular.

SHA-256: $setupHash
"@
        [System.IO.File]::WriteAllText((Join-Path (Split-Path -Parent $installerPath) "${installerBaseName}_README.txt"), $candidateReadme, (New-Object System.Text.UTF8Encoding($false)))
        $candidateGateReport = [ordered]@{
            AutomatedTests = ($testExitCode -eq 0 -and (Test-Path -LiteralPath $testLogPath -PathType Leaf))
            UiSmoke = $false
            BrokerSecurity = $false
            InstallUpgradeUninstall = $false
            Authenticode = $false
            PerformanceBaseline = $false
            HardwareCompatibility = $false
            ResearchReviewed = $false
            Evidence = [ordered]@{
                AutomatedTests = if ($testLogPath) { "dist/dev/$OutputFolder-test-results.log" } else { $null }
                Installer = "dist/installer/$installerBaseName.exe"
                InstallerSha256 = $setupHash
                InstallerSignature = $signature.Status.ToString()
            }
        }
        $gateReportPath = Join-Path (Split-Path -Parent $installerPath) "${installerBaseName}_GATES.json"
        [System.IO.File]::WriteAllText($gateReportPath, ($candidateGateReport | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))
        Write-Host "[CANDIDATO DEV] Instalador sem assinatura: $installerPath" -ForegroundColor Yellow
        Write-Host "[CANDIDATO DEV] SHA-256: $setupHash; gates manuais permanecem false em $gateReportPath" -ForegroundColor Yellow
    }
} else {
    Write-Host "[Aviso] ISCC.exe não encontrado. Binários prontos em $outDir; instale Inno Setup 6 para gerar o instalador .exe." -ForegroundColor Yellow
}
