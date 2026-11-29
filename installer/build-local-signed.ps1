<#
.SYNOPSIS
  My Tali â€” build local/DEV ASSINADA + CONFIÃVEL, SEM afrouxar nenhuma proteÃ§Ã£o.

.DESCRIPTION
  Preserva intacto: BrokerExecutableTrustVerifier, WinVerifyTrust, MyTali.PublisherThumbprint,
  MyTali.BrokerExpectedSha256, MyTali.PublisherThumbprint em MyTali.dll + Thalita.Broker.dll,
  ACL/caminho protegido em %ProgramFiles%, BLK-01..24, Broker, Modo SimulaÃ§Ã£o, confirmaÃ§Ã£o,
  ponto de restauraÃ§Ã£o, BeforeState/Revert, log HMAC. SECURITY_MODEL.md NÃƒO Ã© alterado.

  Ordem EXATA:
    1) Aceita -SigningCertificateThumbprint OU cria/reusa cert CodeSigningCert CN="MyTali Local Dev"
       e instala em Cert:\LocalMachine\Root + Cert:\LocalMachine\TrustedPublisher (REQUER ADMIN).
    2) Publica Thalita.Broker.csproj Release win-x64 com -p:BrokerSignerThumbprint=<THUMBPRINT_40_HEX>.
    3) Assina Thalita.Broker.exe Set-AuthenticodeSignature -HashAlgorithm SHA256; verifica Status=Valid;
       NÃƒO recompila o Broker depois da assinatura.
    4) Calcula SHA-256 final do Thalita.Broker.exe jÃ¡ assinado.
    5) Publica Thalita.UI.csproj com -p:BrokerSignerThumbprint=<THUMBPRINT_40_HEX>
       -p:BrokerExpectedSha256=<SHA256_DO_BROKER_ASSINADO>.
    6) Re-copia o Thalita.Broker.exe assinado (+ saÃ­das do Broker) por cima SEM sobrescrever com build
       nÃ£o assinado; assina MyTali.exe / MyTali.dll / MyTali-single.exe; assina instalador se -PackageRelease;
       instala em %ProgramFiles%\MyTali (com -Install) ou produz MyTali_Setup.exe (com -PackageRelease).

.PARAMETER SigningCertificateThumbprint
  Thumbprint (40 hex) de um certificado CodeSigning confiÃ¡vel jÃ¡ existente. Se omitido, cria/reusa
  certificado self-signed CN="MyTali Local Dev" e o adiciona a LocalMachine\Root + LocalMachine\TrustedPublisher.

.PARAMETER OutputFolder
  Pasta de saÃ­da autocontida. PadrÃ£o: dist\win-x64-signed. (App completa pra Program Files.)

.PARAMETER PackageRelease
  TambÃ©m compila instalador Inno Setup (MyTali_Setup.exe) a partir da pasta assinada e assina o instalador.

.PARAMETER Install
  Copia a build assinada para %ProgramFiles%\MyTali (REQUER ADMIN). NÃ£o remove dados do usuÃ¡rio.

.PARAMETER UseExistingRestore
  Passa --no-restore ao dotnet (offline com cache de pacotes).

.EXAMPLE
  # Comando Ãºnico (admin): gerar + instalar build assinada local
  powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build-local-signed.ps1 -PackageRelease -Install

.EXAMPLE
  # Usar certificado real do titular
  powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build-local-signed.ps1 `
      -SigningCertificateThumbprint A1B2C3...40HEX -PackageRelease -Install
#>
[CmdletBinding()]
param(
    [string]$SigningCertificateThumbprint,
    [string]$OutputFolder = 'win-x64-signed',
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$PackageRelease,
    [switch]$Install,
    [switch]$UseExistingRestore,
    [string]$AppVersion = '3.2.0',
    [string]$DotnetRoot,
    [string]$InnoSetupCompiler,
    [string]$InstallDirectory = (Join-Path $env:ProgramFiles 'MyTali')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# ---------- Helpers ----------
function Write-Step($m) { Write-Host "`n==> $m" -ForegroundColor Cyan }
function Write-Ok($m)   { Write-Host "    OK $m" -ForegroundColor Green }
function Write-Warn($m) { Write-Host "    !  $m" -ForegroundColor Yellow }

function Assert-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p = New-Object Security.Principal.WindowsPrincipal($id)
    if (-not $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "REQUER ADMIN. Adicionar cert a Cert:\LocalMachine\Root + Cert:\LocalMachine\TrustedPublisher + instalar em %ProgramFiles% exige elevaÃ§Ã£o. Rode como Administrador (nÃ£o eleva silenciosamente)."
    }
}

function Normalize-Thumbprint([string]$t) {
    if ([string]::IsNullOrWhiteSpace($t)) { return $null }
    $n = ($t.Trim() -replace '[\s\-:]', '').ToUpperInvariant()
    if ($n.Length -ne 40 -or $n -notmatch '^[0-9A-F]{40}$') { throw "Thumbprint invÃ¡lido (precisa 40 hex): '$t'" }
    return $n
}

function Resolve-Dotnet([string]$root) {
    if ($root) {
        $cand = Join-Path $root 'dotnet.exe'
        if (Test-Path $cand) { return $cand }
    }
    $local = Join-Path $PSScriptRoot '..\.dotnet\dotnet.exe'
    if (Test-Path $local) { return (Resolve-Path $local).Path }
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw "dotnet SDK nÃ£o encontrado. Use -DotnetRoot."
}

function Invoke-Dotnet($exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet falhou ($LASTEXITCODE): dotnet $($arguments -join ' ')" }
}

function Get-CodeSigningCert([string]$thumbprint) {
    $norm = Normalize-Thumbprint $thumbprint
    if ($norm) {
        $c = Get-Item "Cert:\LocalMachine\My\$norm" -ErrorAction SilentlyContinue
        if (-not $c) { $c = Get-Item "Cert:\CurrentUser\My\$norm" -ErrorAction SilentlyContinue }
        if (-not $c) { throw "Certificado com thumbprint $norm nÃ£o encontrado em LocalMachine\My / CurrentUser\My." }
        # garante confianÃ§a sem remover proteÃ§Ã£o
        $certFile = Join-Path $env:TEMP "mytali-cert-$norm.cer"
        $c.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert) | Set-Content $certFile -Encoding Byte
        Import-Certificate -FilePath $certFile -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
        Import-Certificate -FilePath $certFile -CertStoreLocation Cert:\LocalMachine\TrustedPublisher | Out-Null
        Remove-Item $certFile -Force -ErrorAction SilentlyContinue
        return @{ Cert = $c; Thumbprint = $norm }
    }

    # criar/reusar self-signed CN=MyTali Local Dev
    $subject = 'CN=MyTali Local Dev'
    $existing = Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.Subject -eq $subject -and $_.NotAfter -gt (Get-Date) } |
        Sort-Object NotAfter -Descending | Select-Object -First 1
    if (-not $existing) {
        $existing = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $subject -and $_.NotAfter -gt (Get-Date) } |
            Sort-Object NotAfter -Descending | Select-Object -First 1
    }
    if (-not $existing) {
        Write-Warn "Criando certificado CodeSigningCert self-signed '$subject'. Requer confianÃ§a; adicionando a Root + TrustedPublisher. NÃƒO afrouxa WinVerifyTrust."
        $existing = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject `
            -CertStoreLocation Cert:\LocalMachine\My -KeyUsage DigitalSignature -KeyExportPolicy Exportable `
            -NotAfter (Get-Date).AddYears(3) -KeyLength 3072
    }
    $norm = Normalize-Thumbprint $existing.Thumbprint
    $certFile = Join-Path $env:TEMP "mytali-cert-$norm.cer"
    $existing.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert) | Set-Content $certFile -Encoding Byte
    Import-Certificate -FilePath $certFile -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
    Import-Certificate -FilePath $certFile -CertStoreLocation Cert:\LocalMachine\TrustedPublisher | Out-Null
    Remove-Item $certFile -Force -ErrorAction SilentlyContinue
    return @{ Cert = $existing; Thumbprint = $norm }
}

function Invoke-Sign([string]$path, $cert) {
    if (-not (Test-Path $path)) { throw "Arquivo a assinar nÃ£o encontrado: $path" }
    $sig = Set-AuthenticodeSignature -FilePath $path -Certificate $cert -HashAlgorithm SHA256 -TimestampServer 'http://timestamp.digicert.com' -ErrorAction Stop
    # alguns ambientes offline nÃ£o tÃªm timestamp server; refaz sem timestamp, sem enfraquecer (sÃ³ carimbo de tempo Ã© omitido)
    if ($sig.Status -ne 'Valid') {
        $sig = Set-AuthenticodeSignature -FilePath $path -Certificate $cert -HashAlgorithm SHA256 -ErrorAction Stop
    }
    $check = Get-AuthenticodeSignature -FilePath $path
    if ($check.Status -ne 'Valid') {
        throw "Assinatura NÃƒO VÃ¡lida em '$path': Status=$($check.Status). (WinVerifyTrust confiÃ¡vel + cert em Root/TrustedPublisher + Program Files sÃ£o exigidos.)"
    }
    Write-Ok "assinado + Status=Valid: $(Split-Path $path -Leaf)  cert=$($check.SignerCertificate.Thumbprint)"
}

# ---------- Admin ----------
Assert-Admin
$dotnet = Resolve-Dotnet $DotnetRoot
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$restoreArgs = @(); if ($UseExistingRestore) { $restoreArgs = @('--no-restore') }

$brokerProj = Join-Path $root 'dotnet\src\Thalita.Broker\Thalita.Broker.csproj'
$uiProj     = Join-Path $root 'dotnet\src\Thalita.UI\Thalita.UI.csproj'
$iss        = Join-Path $root 'installer\ThalitaSetup.iss'

$distRoot = Join-Path $root 'dist'
$stageBroker = Join-Path $distRoot '_broker-stage'
$out = Join-Path $distRoot $OutputFolder
foreach ($d in @($stageBroker, $out)) { if (Test-Path $d) { Remove-Item -Recurse -Force $d }; New-Item -ItemType Directory -Force $d | Out-Null }

# ---------- 1) certificado ----------
Write-Step "1) Certificado CodeSigning confiÃ¡vel (nÃ£o afrouxa proteÃ§Ã£o)"
$info = Get-CodeSigningCert $SigningCertificateThumbprint
$thumb = $info.Thumbprint
$cert  = $info.Cert
Write-Ok "thumbprint=$thumb  subject=$($cert.Subject)"

# ---------- 2) publicar Broker PRIMEIRO ----------
Write-Step "2) dotnet publish Thalita.Broker Release $Runtime -p:BrokerSignerThumbprint=$thumb"
Invoke-Dotnet $dotnet (@('publish', $brokerProj, '-c', $Configuration, '-r', $Runtime, '--self-contained', 'true',
    '-p:PublishSingleFile=false', "-p:BrokerSignerThumbprint=$thumb", '-o', $stageBroker) + $restoreArgs)
$brokerExeStage = Join-Path $stageBroker 'Thalita.Broker.exe'
if (-not (Test-Path $brokerExeStage)) { throw "Thalita.Broker.exe nÃ£o gerado em $stageBroker" }

# ---------- 3) assinar Broker; verificar Valid; NÃƒO recompilar ----------
Write-Step "3) Assinar Thalita.Broker.exe SHA256; verificar Status=Valid; NÃƒO recompila Broker"
Invoke-Sign $brokerExeStage $cert

# ---------- 4) SHA-256 final do Broker ASSINADO ----------
Write-Step "4) SHA-256 final do Thalita.Broker.exe assinado"
$brokerSha256 = (Get-FileHash -Algorithm SHA256 $brokerExeStage).Hash.ToUpperInvariant()
Write-Ok "MyTali.BrokerExpectedSha256=$brokerSha256"

# ---------- 5) publicar UI ----------
Write-Step "5) dotnet publish Thalita.UI -p:BrokerSignerThumbprint=$thumb -p:BrokerExpectedSha256=$brokerSha256"
Invoke-Dotnet $dotnet (@('publish', $uiProj, '-c', $Configuration, '-r', $Runtime, '--self-contained', 'true',
    '-p:PublishSingleFile=false', "-p:BrokerSignerThumbprint=$thumb", "-p:BrokerExpectedSha256=$brokerSha256", '-o', $out) + $restoreArgs)

# ---------- 6) re-copiar Broker ASSINADO por cima; NÃƒO sobrescrever com nÃ£o-assinado ----------
Write-Step "6) Re-copiar Thalita.Broker.exe ASSINADO + saÃ­das do Broker por cima; nÃ£o reconstruir"
Get-ChildItem -LiteralPath $stageBroker -Filter 'Thalita.Broker*' -File |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $out $_.Name) -Force }
$brokerExeOut = Join-Path $out 'Thalita.Broker.exe'
$recheck = (Get-FileHash -Algorithm SHA256 $brokerExeOut).Hash.ToUpperInvariant()
if ($recheck -ne $brokerSha256) { throw "SHA-256 do Broker no output ($recheck) != pinned ($brokerSha256). NÃƒO reconstruir apÃ³s assinar." }
if ((Get-AuthenticodeSignature $brokerExeOut).Status -ne 'Valid') { throw "Thalita.Broker.exe no output nÃ£o estÃ¡ Valid apÃ³s re-copy." }
Write-Ok "Broker assinado no output; SHA-256 confere."

# copiar conhecimento + docs
$kb = Join-Path $root 'knowledge-base\knowledge-base.json'; if (Test-Path $kb) { Copy-Item $kb (Join-Path $out 'knowledge-base.json') -Force }
foreach ($doc in 'MANUAL_DO_USUARIO.md','README.md','UNINSTALL.md','CHANGELOG.md','SECURITY_MODEL.md') {
    $p = Join-Path $root $doc; if (Test-Path $p) { Copy-Item $p $out -Force }
}

# ---------- assinar MyTali.exe / MyTali.dll / MyTali-single.exe ----------
Write-Step "Assinar MyTali.exe / MyTali.dll / MyTali-single.exe"
$uiExe = Join-Path $out 'MyTali.exe'; if (Test-Path $uiExe) { Invoke-Sign $uiExe $cert }
$uiDll = Join-Path $out 'MyTali.dll'; if (Test-Path $uiDll) { Invoke-Sign $uiDll $cert }
$single = Join-Path $out 'MyTali-single.exe'; if (Test-Path $single) { Invoke-Sign $single $cert }

# ---------- instalador opcional ----------
if ($PackageRelease) {
    Write-Step "PackageRelease: Inno Setup + assinar instalador"
    $iscc = $InnoSetupCompiler
    if (-not $iscc) {
        $cands = @(
            (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
            'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
            'C:\Program Files\Inno Setup 6\ISCC.exe')
        $iscc = $cands | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if (-not $iscc -or -not (Test-Path $iscc)) { throw "ISCC.exe (Inno Setup) nÃ£o encontrado. Use -InnoSetupCompiler." }
    $installerOut = Join-Path $distRoot 'installer'; New-Item -ItemType Directory -Force $installerOut | Out-Null
    & $iscc "/DMyAppVersion=$AppVersion" "/DMyDistDir=$out" "/DMyOutputBaseFilename=MyTali_Setup" $iss
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup falhou ($LASTEXITCODE)." }
    $setup = Join-Path $installerOut 'MyTali_Setup.exe'
    if (Test-Path $setup) { Invoke-Sign $setup $cert }
}

# ---------- instalar em %ProgramFiles%\MyTali ----------
if ($Install) {
    Write-Step "Instalar em $InstallDirectory (admin; nÃ£o remove dados do usuÃ¡rio; ACL protegida)"
    New-Item -ItemType Directory -Force $InstallDirectory | Out-Null
    Copy-Item -Path (Join-Path $out '*') -Destination $InstallDirectory -Recurse -Force
    # Program Files + ACL sÃ³ Administrators/SYSTEM/TrustedInstaller pra escrita (exigido por CheckProtectedFileAcl/CheckWriteRules)
    try {
        $acl = Get-Acl $InstallDirectory
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($r in @($acl.Access)) { [void]$acl.RemoveAccessRule($r) }
        $admins = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)
        $system = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::LocalSystemSid, $null)
        $users  = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinUsersSid, $null)
        $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit'
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($admins,'FullControl',$inherit,'None','Allow')))
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($system,'FullControl',$inherit,'None','Allow')))
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($users,'ReadAndExecute',$inherit,'None','Allow')))
        Set-Acl $InstallDirectory $acl
    } catch { Write-Warn "Ajuste de ACL nÃ£o confirmado: $($_.Exception.Message). Confira ACL pra sÃ³ Administrators/SYSTEM/TrustedInstaller terem escrita." }
    Write-Ok "Instalado em $InstallDirectory"
}

Write-Host "`n============================================================" -ForegroundColor Green
Write-Host "Build ASSINADA + CONFIÃVEL pronta." -ForegroundColor Green
Write-Host "SaÃ­da portÃ¡til : $out"
Write-Host "ExecutÃ¡vel     : $out\MyTali.exe   (rodar 'MyTali.exe'; 'MyTali-single.exe' tambÃ©m aceito; mesma pasta/sessÃ£o)"
Write-Host "Broker         : $out\Thalita.Broker.exe  (assinado; SHA-256=$brokerSha256)"
Write-Host "MyTali.PublisherThumbprint=$thumb  (MyTali.dll + Thalita.Broker.dll)"
Write-Host "MyTali.BrokerExpectedSha256=$brokerSha256"
if ($PackageRelease) { Write-Host "Instalador     : $distRoot\installer\MyTali_Setup.exe (assinado)" }
if ($Install)        { Write-Host "Instalado em   : $InstallDirectory" }
Write-Host "UAC: aceitar 'runas' admin. Aceitar Termos. NÃƒO reconstruir/re-assinar Broker depois de fixar SHA-256." -ForegroundColor Green
Write-Host "SeguranÃ§a INTACTA: BrokerExecutableTrustVerifier + WinVerifyTrust + MyTali.PublisherThumbprint + MyTali.BrokerExpectedSha256 + %ProgramFiles% + ACL + BLK-01..24 + Broker + SimulaÃ§Ã£o + confirmaÃ§Ã£o + restauraÃ§Ã£o + log HMAC. SECURITY_MODEL.md inalterado." -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green

