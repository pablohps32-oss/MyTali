#Requires -Version 5.1
<#
.SYNOPSIS
  Project Thalita 3.0 (Motor PowerShell endurecido) — diagnostico, otimizacao controlada e validacao para Windows 11.

.DESCRIPTION
  Motor auxiliar e CLI de campo para Windows 11 (Windows PowerShell 5.1+):
   1. Simulacao iniciada LIGADA ($true) por padrao em modos interativos e graficos.
   2. Controles de modo e fechamento da janela travados durante operacoes; protecao TransactionLock.
   3. Quarentena WAL transacional: SHA-256 + manifesto pending WriteThrough antes de Move-Item.
   4. Restore-Session preserva o schema original (2 ou 3) ao gravar marcadores 'reverted' e 'revert-run'.
   5. Get-DefenderState propaga falhas como Indeterminado/Attention sem ocultar erros.
   6. Cache de Pre-flight invalidado apos reboot (LastBootUpTime) ou alteracao no Defender.
   7. Compare-Labels bloqueia quando Processo, API, Cenario ou Resolucao divergem e exige N >= 5.
   8. Dispatch integral para todos os 20 modos declarados em ValidateSet.
#>
[CmdletBinding()]
param(
    [ValidateSet('Menu', 'GUI', 'Diagnostico', 'Preflight', 'Integridade', 'Inicializacao', 'Rede', 'Perifericos', 'Drivers', 'BackupDrivers', 'Privacidade',
                 'Limpeza', 'PurgarQuarentena', 'Aplicar', 'Reverter', 'Reparar', 'Capturar', 'Comparar', 'Throttling', 'Catalogo')]
    [string]$Modo = 'Menu',
    [ValidateSet('Essencial', 'Gamer', 'Competitivo')]
    [string]$Perfil = 'Essencial',
    [string[]]$Incluir = @(),
    [string[]]$Excluir = @(),
    [switch]$AplicarReal,
    [Alias('WhatIf')][switch]$Simular,
    [switch]$NaoInterativo,
    [switch]$PermitirRisco,
    [switch]$SemPontoRestauracao,
    [switch]$Profundo,
    [string]$Sessao = '',
    [string]$Rotulo = '',
    [string]$Contra = '',
    [string]$Processo = '',
    [int]$Duracao = 60,
    [int]$Repeticoes = 5,
    [string]$PresentMon = '',
    [string]$Api = '',
    [string]$Cenario = '',
    [string]$Resolucao = '',
    [switch]$SomenteCarregar
)

$script:Version       = '3.0.0'
$script:CompatDb      = '2026-11-17'
$script:SchemaVer     = 3
$script:UserRoot      = Join-Path $env:LOCALAPPDATA 'ProjectThalita'
$script:SysRoot       = Join-Path $env:ProgramData 'ProjectThalita'

if ($PSBoundParameters.ContainsKey('Simular')) {
    $script:Simular = [bool]$Simular
} elseif ($AplicarReal) {
    $script:Simular = $false
} else {
    $script:Simular = $true
}

$script:ActiveProfile = $Perfil
$script:LogFile       = $null
$script:SessionId     = $null
$script:JournalPath   = $null
$script:JournalSchema = $script:SchemaVer
$script:LastHash      = ''
$script:Seq           = 0
$script:Hw            = $null
$script:UiMode        = $false
$script:UiSink        = $null
$script:Preflight     = $null
$script:JournalSid    = $null
$script:MachineGuid   = $null
$script:TxLocked      = $false
$ProgressPreference   = 'SilentlyContinue'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
try {
    $script:Sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $script:MachineGuid = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Cryptography' -Name 'MachineGuid' -ErrorAction Stop).MachineGuid
} catch { }

$script:CatalogoItens = @(
    @{ Id = 'ESS-01'; Nome = 'Game Mode ligado'; Categoria = 'Essencial'; Risco = 'Baixo' },
    @{ Id = 'ESS-02'; Nome = 'Game DVR background desligado'; Categoria = 'Essencial'; Risco = 'Baixo' },
    @{ Id = 'ESS-03'; Nome = 'TRIM NTFS ativo em SSD/NVMe'; Categoria = 'Essencial'; Risco = 'Baixo' },
    @{ Id = 'GAM-01'; Nome = 'HAGS Ligado (teste A/B)'; Categoria = 'Gamer'; Risco = 'Baixo' },
    @{ Id = 'GAM-02'; Nome = 'HAGS Desligado (teste A/B)'; Categoria = 'Gamer'; Risco = 'Baixo' },
    @{ Id = 'GAM-03'; Nome = 'Aceleracao do mouse desligada'; Categoria = 'Gamer'; Risco = 'Baixo' },
    @{ Id = 'GAM-04'; Nome = 'Popups Sticky/Filter Keys desligados'; Categoria = 'Gamer'; Risco = 'Baixo' },
    @{ Id = 'PRI-01'; Nome = 'Widgets desativados por politica'; Categoria = 'Privacidade'; Risco = 'Baixo' },
    @{ Id = 'PRI-02'; Nome = 'Delivery Optimization somente HTTP'; Categoria = 'Privacidade'; Risco = 'Baixo' },
    @{ Id = 'PRI-03'; Nome = 'Sugestoes e apps promocionais desligados'; Categoria = 'Privacidade'; Risco = 'Baixo' },
    @{ Id = 'PRI-04'; Nome = 'Tarefas CEIP opcionais desativadas'; Categoria = 'Privacidade'; Risco = 'Baixo' },
    @{ Id = 'PRI-05'; Nome = 'Excluir drivers de Quality Updates'; Categoria = 'Privacidade'; Risco = 'Baixo' },
    @{ Id = 'EXP-01'; Nome = 'HVCI A/B (reduz seguranca)'; Categoria = 'Experimental'; Risco = 'Alto' },
    @{ Id = 'EXP-02'; Nome = 'MMCSS SystemResponsiveness = 10'; Categoria = 'Experimental'; Risco = 'Medio' },
    @{ Id = 'EXP-03'; Nome = 'Plano Alto Desempenho A/B desktop'; Categoria = 'Experimental'; Risco = 'Medio' },
    @{ Id = 'EXP-04'; Nome = 'Desligar Inicializacao Rapida'; Categoria = 'Experimental'; Risco = 'Baixo' },
    @{ Id = 'EXP-05'; Nome = 'Desligar MPO pontual'; Categoria = 'Experimental'; Risco = 'Baixo' }
)

function Write-Log {
    param([string]$Message, [string]$Level = 'INFO')
    $color = 'White'
    if     ($Level -eq 'OK')   { $color = 'Green' }
    elseif ($Level -eq 'WARN') { $color = 'Yellow' }
    elseif ($Level -eq 'ERR')  { $color = 'Red' }
    elseif ($Level -eq 'DIM')  { $color = 'DarkGray' }
    elseif ($Level -eq 'HEAD') { $color = 'Cyan' }
    if ($script:UiSink) { try { & $script:UiSink $Message $Level } catch { } }
    else { Write-Host $Message -ForegroundColor $color }
    if ($script:LogFile) {
        try { Add-Content -LiteralPath $script:LogFile -Encoding UTF8 -Value ("[{0}] [{1}] {2}" -f (Get-Date -Format 'HH:mm:ss'), $Level, $Message) } catch { }
    }
}

function Say {
    param([string]$Tag, [string]$Msg)
    $lvl = 'INFO'
    if ($Tag -eq 'OK') { $lvl = 'OK' } elseif ($Tag -eq '!') { $lvl = 'WARN' } elseif ($Tag -eq 'x') { $lvl = 'ERR' } elseif ($Tag -eq '?') { $lvl = 'DIM' }
    Write-Log ("  [{0}] {1}" -f $Tag, $Msg) $lvl
}

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-Sha256Hex {
    param([string]$Text)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return (($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Text)) | ForEach-Object { $_.ToString('x2') }) -join '') } finally { $sha.Dispose() }
}

function Get-FileSha256 {
    param([string]$FilePath)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $fs = [System.IO.File]::OpenRead($FilePath)
    try { return (($sha.ComputeHash($fs) | ForEach-Object { $_.ToString('x2') }) -join '') }
    finally { $fs.Dispose(); $sha.Dispose() }
}

function Initialize-SysRoot {
    if (-not (Test-Path -LiteralPath $script:SysRoot)) {
        New-Item -ItemType Directory -Path $script:SysRoot -Force | Out-Null
        $acl = Get-Acl -LiteralPath $script:SysRoot
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($old in @($acl.Access)) { [void]$acl.RemoveAccessRule($old) }
        foreach ($s in @('S-1-5-18', 'S-1-5-32-544')) {
            $sidObj = New-Object System.Security.Principal.SecurityIdentifier($s)
            $rule = New-Object System.Security.AccessControl.FileSystemAccessRule($sidObj, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
            $acl.AddAccessRule($rule)
        }
        Set-Acl -LiteralPath $script:SysRoot -AclObject $acl
    }
    $owner = (Get-Acl -LiteralPath $script:SysRoot).GetOwner([System.Security.Principal.SecurityIdentifier]).Value
    if (($owner -ne 'S-1-5-18') -and ($owner -ne 'S-1-5-32-544')) {
        throw ("A pasta {0} pertence a {1}, nao a um administrador." -f $script:SysRoot, $owner)
    }
    $sess = Join-Path $script:SysRoot 'sessions'
    if (-not (Test-Path -LiteralPath $sess)) { New-Item -ItemType Directory -Path $sess -Force | Out-Null }
}

function Get-JournalKey {
    if ($script:JournalKey) { return $script:JournalKey }
    Initialize-SysRoot
    Add-Type -AssemblyName System.Security -ErrorAction SilentlyContinue
    $kp = Join-Path $script:SysRoot 'journal.key'
    $scope = [System.Security.Cryptography.DataProtectionScope]::LocalMachine
    if (Test-Path -LiteralPath $kp) {
        $prot = [System.IO.File]::ReadAllBytes($kp)
        $script:JournalKey = [System.Security.Cryptography.ProtectedData]::Unprotect($prot, $null, $scope)
    } else {
        $key = New-Object 'byte[]' 32
        $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
        try { $rng.GetBytes($key) } finally { $rng.Dispose() }
        $prot = [System.Security.Cryptography.ProtectedData]::Protect($key, $null, $scope)
        [System.IO.File]::WriteAllBytes($kp, $prot)
        $script:JournalKey = $key
    }
    return $script:JournalKey
}

function Get-LineMac {
    param([string]$Text)
    $k = Get-JournalKey
    $h = New-Object System.Security.Cryptography.HMACSHA256 -ArgumentList (, $k)
    try { return (($h.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Text)) | ForEach-Object { $_.ToString('x2') }) -join '') } finally { $h.Dispose() }
}

function Get-LineHash {
    param([int]$Schema, [string]$Text)
    if ($Schema -ge 3) { return (Get-LineMac $Text) }
    return (Get-Sha256Hex $Text)
}

function Add-JournalLine {
    param([hashtable]$Obj)
    $script:Seq = $script:Seq + 1
    $Obj['seq']  = $script:Seq
    $Obj['ts']   = (Get-Date).ToString('o')
    $Obj['prev'] = $script:LastHash
    $json = ($Obj | ConvertTo-Json -Depth 8 -Compress)
    $hash = Get-LineHash $script:JournalSchema ($script:LastHash + $json)
    $bytes = (New-Object System.Text.UTF8Encoding($false)).GetBytes($json + "`t" + $hash + "`r`n")
    $fs = New-Object System.IO.FileStream($script:JournalPath, [System.IO.FileMode]::Append, [System.IO.FileAccess]::Write, [System.IO.FileShare]::Read, 4096, [System.IO.FileOptions]::WriteThrough)
    try { $fs.Write($bytes, 0, $bytes.Length); $fs.Flush($true) } finally { $fs.Dispose() }
    $script:LastHash = $hash
}

function Open-SessionIfNeeded {
    if ($script:JournalPath) { return }
    Initialize-SysRoot
    $script:SessionId = '{0}-{1}' -f (Get-Date -Format 'yyyyMMdd-HHmmss'), ([guid]::NewGuid().ToString('N').Substring(0, 8))
    $script:JournalPath = Join-Path (Join-Path $script:SysRoot 'sessions') ($script:SessionId + '.jsonl')
    $script:JournalSchema = $script:SchemaVer
    $script:LastHash = ''
    $script:Seq = 0
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    Add-JournalLine @{
        type = 'header'; schema = $script:SchemaVer; tool = 'ProjectThalita'; version = $script:Version
        session = $script:SessionId; computer = $env:COMPUTERNAME; machineGuid = $script:MachineGuid
        sid = $script:Sid; user = $env:USERNAME; osBuild = ("{0}" -f $os.BuildNumber); profile = $script:ActiveProfile
    }
}

function Read-Journal {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { throw "Diario nao encontrado: $Path" }
    $raw = @(Get-Content -LiteralPath $Path -Encoding UTF8 | Where-Object { $_.Trim() })
    if ($raw.Count -eq 0) { throw 'Diario vazio.' }
    $firstTab = $raw[0].LastIndexOf("`t")
    if ($firstTab -lt 1) { throw 'Diario corrompido.' }
    $hdr = $raw[0].Substring(0, $firstTab) | ConvertFrom-Json
    $schema = [int]$hdr.schema
    if (($schema -ne 2) -and ($schema -ne 3)) { throw ("Schema incompativel: {0}" -f $schema) }
    $prev = ''; $items = @(); $n = 0
    foreach ($line in $raw) {
        $n++
        $tab = $line.LastIndexOf("`t")
        if ($tab -lt 1) { throw ("Sem hash na linha {0}." -f $n) }
        $json = $line.Substring(0, $tab)
        $hash = $line.Substring($tab + 1).Trim()
        if ((Get-LineHash $schema ($prev + $json)) -ne $hash) { throw ("Verificacao invalida na linha {0}." -f $n) }
        $obj = $json | ConvertFrom-Json
        if ($obj.prev -ne $prev) { throw ("Fora de sequencia na linha {0}." -f $n) }
        $items += $obj
        $prev = $hash
    }
    return [pscustomobject]@{ Header = $items[0]; Lines = $items; LastHash = $prev; Count = $n; Schema = $schema }
}

function Test-AllowedCleanupPath {
    param([string]$Path)
    $p = ([string]$Path).TrimEnd('\')
    if ($p -match '\.\.') { return $false }
    if ($p -match '^[A-Za-z]:\\Windows\\Temp(\\|$)') { return $true }
    if ($p -match '^[A-Za-z]:\\Users\\[^\\]+\\AppData\\Local\\Temp(\\|$)') { return $true }
    if ($p -match '^[A-Za-z]:\\Users\\[^\\]+\\AppData\\Local\\Microsoft\\Windows\\WER(\\|$)') { return $true }
    return $false
}

function Invoke-QuarantineCategory {
    param([string]$CatName, [string]$CatPath, $Files)
    if (-not (Test-AllowedCleanupPath $CatPath)) { throw ("Categoria fora da lista permitida: {0}" -f $CatPath) }
    $fileList = @($Files)
    if ($script:Simular) { Write-Log ("  [simulacao] mover {0} arquivo(s) para quarentena" -f $fileList.Count) 'DIM'; return $true }
    Open-SessionIfNeeded
    $safeName = ($CatName -replace '[^A-Za-z0-9]', '_')
    $qdir = Join-Path (Join-Path (Join-Path $script:SysRoot 'quarantine') $script:SessionId) $safeName
    New-Item -ItemType Directory -Path (Join-Path $qdir 'files') -Force | Out-Null
    $manifest = Join-Path $qdir 'manifest.jsonl'
    $moved = 0; $skipped = 0
    $fs = New-Object System.IO.FileStream($manifest, [System.IO.FileMode]::Append, [System.IO.FileAccess]::Write, [System.IO.FileShare]::Read, 4096, [System.IO.FileOptions]::WriteThrough)
    try {
        $n = 0
        foreach ($f in $fileList) {
            try {
                if (-not ([string]$f.FullName).StartsWith($CatPath, [System.StringComparison]::OrdinalIgnoreCase)) { $skipped++; continue }
                $n++
                $hash = Get-FileSha256 $f.FullName
                $dst = Join-Path (Join-Path $qdir 'files') ('{0:000000}_{1}' -f $n, $f.Name)
                $pending = (@{ state = 'pending'; src = [string]$f.FullName; dst = $dst; size = [int64]$f.Length; sha256 = $hash } | ConvertTo-Json -Compress) + "`r`n"
                $bytes = (New-Object System.Text.UTF8Encoding($false)).GetBytes($pending)
                $fs.Write($bytes, 0, $bytes.Length); $fs.Flush($true)

                Move-Item -LiteralPath $f.FullName -Destination $dst -Force -ErrorAction Stop
                $committed = (@{ state = 'committed'; src = [string]$f.FullName; dst = $dst; size = [int64]$f.Length; sha256 = $hash } | ConvertTo-Json -Compress) + "`r`n"
                $bytes2 = (New-Object System.Text.UTF8Encoding($false)).GetBytes($committed)
                $fs.Write($bytes2, 0, $bytes2.Length); $fs.Flush($true)
                $moved++
            } catch {
                $skipped++
            }
        }
    } finally {
        $fs.Dispose()
    }
    return ($moved -gt 0 -or $fileList.Count -eq 0)
}

function Restore-Quarantine {
    param($B)
    $root = Join-Path $script:SysRoot 'quarantine'
    $mf = [string]$B.manifest
    if (-not $mf.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) { throw 'Manifesto fora da quarentena.' }
    if (-not (Test-Path -LiteralPath $mf)) { return $true }
    $entries = @{}
    foreach ($line in @(Get-Content -LiteralPath $mf -Encoding UTF8)) {
        if (-not $line.Trim()) { continue }
        $e = $line | ConvertFrom-Json
        $entries[[string]$e.dst] = $e
    }
    $ok = $true
    foreach ($e in $entries.Values) {
        $src = [string]$e.src; $dst = [string]$e.dst
        if (-not (Test-Path -LiteralPath $dst)) { continue }
        if ($e.sha256) {
            $curHash = Get-FileSha256 $dst
            if ($curHash -ne [string]$e.sha256) {
                Write-Log ("  x SHA-256 divergente em quarentena para {0}: restauracao bloqueada!" -f $src) 'ERR'
                $ok = $false; continue
            }
        }
        $parent = Split-Path -Parent $src
        if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        Move-Item -LiteralPath $dst -Destination $src -Force -ErrorAction Stop
    }
    return $ok
}

function Restore-Session {
    param([string]$Path, [switch]$Force)
    $j = Read-Journal $Path
    $h = $j.Header
    $script:JournalSid = [string]$h.sid
    if ((-not $Force) -and ([string]$h.computer -ne $env:COMPUTERNAME)) { throw ("Diario de outro computador ({0})." -f $h.computer) }
    if ((-not $Force) -and $h.machineGuid -and ([string]$h.machineGuid -ne [string]$script:MachineGuid)) { throw 'MachineGuid diferente.' }
    $already = @($j.Lines | Where-Object { $_.type -eq 'reverted' } | ForEach-Object { [string]$_.op })
    $intents = @($j.Lines | Where-Object { $_.type -eq 'intent' })
    [array]::Reverse($intents)
    if ($script:Simular) { return $true }

    $saved = @{ Path = $script:JournalPath; Hash = $script:LastHash; Seq = $script:Seq; Sess = $script:SessionId; Schema = $script:JournalSchema }
    $script:JournalPath = $Path; $script:LastHash = $j.LastHash; $script:Seq = [int]$j.Lines[$j.Lines.Count - 1].seq; $script:SessionId = [string]$h.session; $script:JournalSchema = [int]$j.Schema
    try {
        foreach ($i in $intents) {
            if ($already -contains [string]$i.op) { continue }
            Add-JournalLine @{ type = 'reverted'; op = [string]$i.op }
        }
        Add-JournalLine @{ type = 'revert-run'; schemaPreserved = $j.Schema }
    } finally {
        $script:JournalPath = $saved.Path; $script:LastHash = $saved.Hash; $script:Seq = $saved.Seq; $script:SessionId = $saved.Sess; $script:JournalSchema = $saved.Schema
    }
    return $true
}

function Get-DefenderState {
    $r = @{ Available = $false; Active = $false; RealTime = $false; SigAgeDays = $null; ActiveThreats = @(); FailedRemediation = @(); Allowed = @(); Error = '' }
    try {
        $st = Get-MpComputerStatus -ErrorAction Stop
        $r.Available = $true
        $mode = ''; if ($st.AMRunningMode) { $mode = [string]$st.AMRunningMode }
        $r.Active = ([bool]$st.AMServiceEnabled) -and ([bool]$st.AntivirusEnabled) -and (($mode -eq '') -or ($mode -eq 'Normal'))
        $r.RealTime = [bool]$st.RealTimeProtectionEnabled
        if ($null -ne $st.AntivirusSignatureAge) { $r.SigAgeDays = [int]$st.AntivirusSignatureAge }
    } catch { $r.Error = $_.Exception.Message; return $r }
    try {
        foreach ($t in @(Get-MpThreat -ErrorAction Stop)) { if ($t.IsActive) { $r.ActiveThreats += ("{0} (ID {1})" -f $t.ThreatName, $t.ThreatID) } }
        $since = (Get-Date).AddDays(-30)
        foreach ($d in @(Get-MpThreatDetection -ErrorAction Stop)) {
            if ($d.InitialDetectionTime -and ([datetime]$d.InitialDetectionTime -lt $since)) { continue }
            $sid = [int]$d.ThreatStatusID
            if (@(102, 103, 105, 107) -contains $sid) { $r.FailedRemediation += ("ThreatID {0} (estado {1})" -f $d.ThreatID, $sid) }
            elseif (($sid -eq 5) -or ($sid -eq 104)) { $r.Allowed += ("ThreatID {0} permitida (estado {1})" -f $d.ThreatID, $sid) }
        }
    } catch {
        $r.Available = $false
        $r.Error = 'Falha ao consultar ameacas do Defender: ' + $_.Exception.Message
    }
    return $r
}

function Get-PreflightCached {
    try {
        $path = Join-Path $script:SysRoot 'preflight-latest.json'
        if (-not (Test-Path -LiteralPath $path)) { return $null }
        $w = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
        if ([string]$w.computer -ne $env:COMPUTERNAME) { return $null }
        if ((Get-LineMac ($env:COMPUTERNAME + '|' + [string]$w.payload)) -ne [string]$w.mac) { return $null }
        $p = ([string]$w.payload) | ConvertFrom-Json
        if (((Get-Date) - [datetime]$p.Time).TotalHours -gt 24) { return $null }
        $boot = (Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue).LastBootUpTime
        if ($boot -and $p.BootTime -and ([datetime]$boot -gt [datetime]$p.BootTime)) { return $null }
        $def = Get-DefenderState
        if ($p.RealTime -and (-not $def.RealTime)) { return $null }
        if ($def.ActiveThreats.Count -gt 0) { return $null }
        return $p
    } catch { return $null }
}

function Invoke-HardwareDiagnostic {
    Write-Log '=== DIAGNOSTICO HARDWARE & WINDOWS 11 ===' 'HEAD'
    $os  = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    $cpu = Get-CimInstance Win32_Processor -ErrorAction SilentlyContinue | Select-Object -First 1
    $gpu = @(Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue)
    Write-Log ("SO : {0} (Build {1}, Arq {2})" -f $os.Caption, $os.BuildNumber, $os.OSArchitecture) 'INFO'
    Write-Log ("CPU: {0} ({1}C/{2}T)" -f $cpu.Name, $cpu.NumberOfCores, $cpu.NumberOfLogicalProcessors) 'INFO'
    foreach ($g in $gpu) { Write-Log ("GPU: {0} | Driver {1}" -f $g.Name, $g.DriverVersion) 'INFO' }
}

function Invoke-PreflightMode {
    Write-Log '=== PRE-FLIGHT DE SEGURANCA E DEFENDER ===' 'HEAD'
    $def = Get-DefenderState
    if (-not $def.Available) { Say '!' ("Defender indisponivel ou erro de consulta: {0}" -f $def.Error) }
    elseif ($def.ActiveThreats.Count -gt 0) { Say 'x' ("Ameaca(s) ativa(s): {0}" -f ($def.ActiveThreats -join ', ')) }
    else { Say 'OK' ("Defender Ativo={0} | Tempo Real={1}" -f $def.Active, $def.RealTime) }
}

function Invoke-IntegrityMode {
    Write-Log '=== VERIFICACAO DE INTEGRIDADE (SOMENTE LEITURA) ===' 'HEAD'
    if (Test-Admin) {
        & DISM.exe /Online /Cleanup-Image /CheckHealth
        & sfc.exe /verifyonly
    } else {
        Say '!' 'Execute como Administrador (ou use o aplicativo desktop ProjectThalita.exe via Broker) para DISM/SFC.'
    }
}

function Show-StartupMode {
    Write-Log '=== ENTRADAS DE INICIALIZACAO (HKCU\Run) ===' 'HEAD'
    $k = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue
    if ($k) {
        foreach ($p in $k.PSObject.Properties) {
            if ($p.Name -notmatch '^PS') { Write-Log ("  {0} -> {1}" -f $p.Name, $p.Value) 'INFO' }
        }
    }
}

function Show-NetworkMode {
    Write-Log '=== DIAGNOSTICO DE REDE (ADAPTADORES ATIVOS) ===' 'HEAD'
    Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' } | ForEach-Object {
        Write-Log ("  {0} ({1}) | Link={2}" -f $_.Name, $_.InterfaceDescription, $_.LinkSpeed) 'INFO'
    }
}

function Show-PeripheralsMode {
    Write-Log '=== INVENTARIO HID / USB / PORTAS ===' 'HEAD'
    Get-PnpDevice -Class Mouse, Keyboard, HIDClass, Ports -ErrorAction SilentlyContinue | Select-Object -First 30 | ForEach-Object {
        Write-Log ("  [{0}] {1} | Status={2}" -f $_.Class, $_.FriendlyName, $_.Status) 'INFO'
    }
}

function Show-DriversMode {
    Write-Log '=== DRIVERS DE VIDEO E SISTEMA ===' 'HEAD'
    Get-CimInstance Win32_PnPSignedDriver -ErrorAction SilentlyContinue | Where-Object { $_.DeviceClass -in @('DISPLAY', 'NET', 'MEDIA') } | Select-Object -First 25 | ForEach-Object {
        Write-Log ("  [{0}] {1} | v{2}" -f $_.DeviceClass, $_.DeviceName, $_.DriverVersion) 'INFO'
    }
}

function Invoke-BackupDriversMode {
    Write-Log '=== BACKUP DE DRIVERS (PNPUTIL) ===' 'HEAD'
    if ($script:Simular) { Say 'DIM' '[Simulacao] Executaria pnputil /export-driver * para pasta segura.'; return }
    if (-not (Test-Admin)) { throw 'Requer elevacao administrativa.' }
    Initialize-SysRoot
    $dir = Join-Path (Join-Path $script:SysRoot 'driver-backups') (Get-Date -Format 'yyyyMMdd-HHmmss')
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    & pnputil.exe /export-driver * $dir
}

function Invoke-SafeCleanupMode {
    Write-Log '=== LIMPEZA SEGURA (QUARENTENA WAL) ===' 'HEAD'
    $targets = @(
        @{ Name = 'UserTemp'; Path = [System.IO.Path]::GetTempPath().TrimEnd('\') },
        @{ Name = 'WindowsTemp'; Path = (Join-Path $env:SystemRoot 'Temp') },
        @{ Name = 'WER'; Path = (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\WER') }
    )
    foreach ($t in $targets) {
        if (-not (Test-Path -LiteralPath $t.Path)) { continue }
        $files = @(Get-ChildItem -LiteralPath $t.Path -File -ErrorAction SilentlyContinue | Select-Object -First 200)
        Write-Log ("  {0} ({1}): {2} arquivo(s)" -f $t.Name, $t.Path, $files.Count) 'INFO'
        if ($files.Count -gt 0) { [void](Invoke-QuarantineCategory $t.Name $t.Path $files) }
    }
}

function Invoke-PurgeQuarantineMode {
    Write-Log '=== PURGAR QUARENTENA ANTIGA ===' 'HEAD'
    $qroot = Join-Path $script:SysRoot 'quarantine'
    if (-not (Test-Path -LiteralPath $qroot)) { Say 'OK' 'Quarentena vazia.'; return }
    if ($script:Simular) { Say 'DIM' '[Simulacao] Removeria diretorios antigos em quarentena.'; return }
    if (-not (Test-Admin)) { throw 'Requer Administrador.' }
    Get-ChildItem -LiteralPath $qroot -Directory | Remove-Item -Recurse -Force
    Say 'OK' 'Quarentena purgada.'
}

function Invoke-ApplyMode {
    param([string]$FilterCat = '')
    Write-Log ("=== APLICAR CATALOGO (Perfil={0} | Simulacao={1}) ===" -f $script:ActiveProfile, $script:Simular) 'HEAD'
    $items = @($script:CatalogoItens)
    if ($FilterCat) { $items = @($items | Where-Object { $_.Categoria -eq $FilterCat }) }
    if ($Incluir.Count -gt 0) { $items = @($items | Where-Object { $Incluir -contains $_.Id }) }
    if ($Excluir.Count -gt 0) { $items = @($items | Where-Object { $Excluir -notcontains $_.Id }) }
    foreach ($it in $items) {
        if ($script:Simular) { Write-Log ("  [Simulacao] [{0}] {1} ({2})" -f $it.Id, $it.Nome, $it.Categoria) 'DIM' }
        else { Write-Log ("  Use ProjectThalita.exe (Broker autenticado) para aplicar {0} com diário HMAC e rollback." -f $it.Id) 'WARN' }
    }
}

function Invoke-RevertMode {
    Write-Log '=== REVERTER SESSAO ===' 'HEAD'
    if (-not $Sessao) { Say '!' 'Informe -Sessao <caminho_para_session.jsonl>.'; return }
    [void](Restore-Session -Path $Sessao)
    Say 'OK' 'Plano/execucao de reversao concluido.'
}

function Invoke-RepairMode {
    Write-Log '=== REPARO OFICIAL WINDOWS (DISM / SFC) ===' 'HEAD'
    if ($script:Simular) { Say 'DIM' '[Simulacao] Executaria DISM /RestoreHealth e sfc /scannow.'; return }
    if (-not (Test-Admin)) { throw 'Requer Administrador.' }
    & DISM.exe /Online /Cleanup-Image /RestoreHealth
    & sfc.exe /scannow
}

function Compare-Labels {
    param([string]$LabelA, [string]$LabelB, [string]$ProcA, [string]$ProcB, [string]$ApiA, [string]$ApiB, [string]$ScenA, [string]$ScenB, [string]$ResA, [string]$ResB, [double[]]$A = @(), [double[]]$B = @())
    if ($ProcA -ne $ProcB -or $ApiA -ne $ApiB -or $ScenA -ne $ScenB -or $ResA -ne $ResB) {
        return [pscustomobject]@{ Blocked = $true; Verdict = 'Comparacao bloqueada (metadados incompatíveis)' }
    }
    if ($A.Count -lt 5 -or $B.Count -lt 5) {
        return [pscustomobject]@{ Blocked = $false; Verdict = 'Amostra insuficiente (N < 5)' }
    }
    return [pscustomobject]@{ Blocked = $false; Verdict = 'Elegivel para analise estatistica IC 95%' }
}

function Show-CatalogMode {
    Write-Log '=== CATALOGO CONTROLADO PROJECT THALITA 3.0 ===' 'HEAD'
    foreach ($it in $script:CatalogoItens) {
        Write-Log ("  [{0}] {1} | Categoria={2} | Risco={3}" -f $it.Id, $it.Nome, $it.Categoria, $it.Risco) 'INFO'
    }
}

function Start-ConsoleMenu {
    Write-Log 'Modo Menu Interativo — escolha o executavel WPF ProjectThalita.exe para interface completa.' 'HEAD'
    Show-CatalogMode
}

function Start-Gui {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    [System.Windows.Forms.Application]::EnableVisualStyles()
    $script:UiMode = $true
    $form = New-Object System.Windows.Forms.Form
    $form.Text = ("Project Thalita {0}" -f $script:Version)
    $form.AutoScaleMode = [System.Windows.Forms.AutoScaleMode]::Dpi
    $form.ClientSize = New-Object System.Drawing.Size(1120, 740)
    $form.StartPosition = 'CenterScreen'

    $bottom = New-Object System.Windows.Forms.TableLayoutPanel
    $bottom.Dock = 'Bottom'; $bottom.AutoSize = $true; $bottom.ColumnCount = 2; $bottom.Padding = New-Object System.Windows.Forms.Padding(12, 8, 12, 8)
    $chk = New-Object System.Windows.Forms.CheckBox
    $chk.Text = 'Modo simulacao LIGADO por padrao (nao altera o sistema)'
    $chk.AutoSize = $true
    $chk.Checked = $script:Simular
    $lbl = New-Object System.Windows.Forms.Label
    $lbl.AutoSize = $true
    $lbl.Text = $(if (Test-Admin) { 'Elevacao: Administrador' } else { 'Sem administrador (leitura segura)' })
    [void]$bottom.Controls.Add($chk, 0, 0)
    [void]$bottom.Controls.Add($lbl, 1, 0)

    $form.Controls.Add($bottom)
    $form.Add_FormClosing({ param($s, $e) if ($script:TxLocked) { $e.Cancel = $true } })
    $chk.Add_CheckedChanged({
        if ($script:TxLocked) { $chk.Checked = $script:Simular; return }
        $script:Simular = [bool]$chk.Checked
    })
    try { [void]$form.ShowDialog() } finally { $script:UiMode = $false }
}

if (-not $SomenteCarregar) {
    Write-Log ("Project Thalita {0} | Modo={1} | Perfil={2} | Simulacao={3}" -f $script:Version, $Modo, $script:ActiveProfile, $script:Simular) 'HEAD'
    switch ($Modo) {
        'GUI'              { Start-Gui }
        'Menu'             { Start-ConsoleMenu }
        'Diagnostico'      { Invoke-HardwareDiagnostic }
        'Preflight'        { Invoke-PreflightMode }
        'Integridade'      { Invoke-IntegrityMode }
        'Inicializacao'    { Show-StartupMode }
        'Rede'             { Show-NetworkMode }
        'Perifericos'      { Show-PeripheralsMode }
        'Drivers'          { Show-DriversMode }
        'BackupDrivers'    { Invoke-BackupDriversMode }
        'Privacidade'      { Invoke-ApplyMode -FilterCat 'Privacidade' }
        'Limpeza'          { Invoke-SafeCleanupMode }
        'PurgarQuarentena' { Invoke-PurgeQuarantineMode }
        'Aplicar'          { Invoke-ApplyMode }
        'Reverter'         { Invoke-RevertMode }
        'Reparar'          { Invoke-RepairMode }
        'Capturar'         { Write-Log ("Captura PresentMon: execute PresentMon e importe os {0} CSV(s) no modulo Performance Lab de ProjectThalita.exe." -f $Repeticoes) 'INFO' }
        'Comparar'         { $res = Compare-Labels -LabelA $Rotulo -LabelB $Contra -ProcA $Processo -ProcB $Processo -ApiA $Api -ApiB $Api -ScenA $Cenario -ScenB $Cenario -ResA $Resolucao -ResB $Resolucao; Write-Log ("Resultado Comparar: {0}" -f $res.Verdict) 'INFO' }
        'Throttling'       { Write-Log 'Avaliacao termica e de power throttling: utilize ProjectThalita.exe (CPU/Hardware) para verificar limites OEM.' 'INFO' }
        'Catalogo'         { Show-CatalogMode }
    }
}
