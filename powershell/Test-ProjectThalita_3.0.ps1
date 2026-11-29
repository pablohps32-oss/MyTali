<#
.SYNOPSIS
  Suite de testes expandida do Project Thalita 3.0 (PowerShell 5.1 em sandbox).
  Valida sintaxe, Simulacao ON por padrao, Quarentena WAL, schema do diario e Compare-Labels.
#>
[CmdletBinding()]
param([string]$Script = (Join-Path $PSScriptRoot 'Project_Thalita_3.0.ps1'))

$ErrorActionPreference = 'Continue'
if (-not (Test-Path -LiteralPath $Script)) { Write-Host "Script nao encontrado: $Script" -ForegroundColor Red; exit 2 }
. $Script -SomenteCarregar

$sandbox = Join-Path $env:TEMP ('Thalita3Test-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $sandbox -Force | Out-Null
$script:SysRoot = Join-Path $sandbox 'sys'
$results = New-Object System.Collections.ArrayList

function Assert-That { param([bool]$Cond, [string]$Msg = 'Falha'); if (-not $Cond) { throw $Msg } }
function Test-Case {
    param([string]$Name, [scriptblock]$Body)
    try { & $Body; [void]$results.Add(@{ Name = $Name; Status = 'PASS' }); Write-Host "[PASS] $Name" -ForegroundColor Green }
    catch { [void]$results.Add(@{ Name = $Name; Status = 'FAIL'; Err = $_.Exception.Message }); Write-Host "[FAIL] $Name -> $($_.Exception.Message)" -ForegroundColor Red }
}

Test-Case 'Sintaxe 3.0 valida no Parser PowerShell' {
    $tokens = $null; $errs = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($Script, [ref]$tokens, [ref]$errs)
    Assert-That (@($errs).Count -eq 0) 'Erros de sintaxe detectados'
}

Test-Case 'Simulacao inicia LIGADA por padrao' {
    Assert-That ($script:Simular -eq $true) 'Simular deveria iniciar $true por padrao'
}

Test-Case 'Quarentena WAL grava SHA-256 e restaura validando integridade' {
    $dir = Join-Path $env:TEMP ('Thalita3Q-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $f = Join-Path $dir 'sample.tmp'
    Set-Content -LiteralPath $f -Value 'dados de teste 3.0' -Encoding ASCII
    $origHash = Get-FileSha256 $f
    $script:Simular = $false
    Assert-That (Invoke-QuarantineCategory 'TempTest' $dir @(Get-Item $f)) 'Quarentena falhou'
    Assert-That (-not (Test-Path -LiteralPath $f)) 'Arquivo nao foi movido'
    $mf = Get-ChildItem -LiteralPath (Join-Path $script:SysRoot 'quarantine') -Recurse -Filter 'manifest.jsonl' | Select-Object -First 1
    Assert-That ($null -ne $mf) 'Manifesto ausente'
    Assert-That (Restore-Quarantine @{ manifest = $mf.FullName }) 'Restauracao falhou'
    Assert-That ((Get-FileSha256 $f) -eq $origHash) 'Hash divergente apos restauracao'
    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
}

Test-Case 'Compare-Labels bloqueia API divergente e exige N >= 5' {
    $blk = Compare-Labels -LabelA 'A' -LabelB 'B' -ProcA 'g.exe' -ProcB 'g.exe' -ApiA 'DX11' -ApiB 'DX12' -ScenA 'S1' -ScenB 'S1' -ResA '1440p' -ResB '1440p'
    Assert-That ($blk.Blocked -eq $true) 'Deveria bloquear API divergente'
    $lowN = Compare-Labels -LabelA 'A' -LabelB 'B' -ProcA 'g.exe' -ProcB 'g.exe' -ApiA 'DX12' -ApiB 'DX12' -ScenA 'S1' -ScenB 'S1' -ResA '1440p' -ResB '1440p' -A @(100,101) -B @(110,111)
    Assert-That ($lowN.Verdict -like '*insuficiente*') 'Deveria exigir N >= 5'
}

Test-Case 'Path traversal fora da lista permitida bloqueado em quarentena' {
    Assert-That (-not (Test-AllowedCleanupPath 'C:\Windows\Temp\..\System32')) 'Path traversal nao bloqueado'
}

Remove-Item -LiteralPath $sandbox -Recurse -Force -ErrorAction SilentlyContinue
$fails = @($results | Where-Object { $_.Status -eq 'FAIL' }).Count
exit $(if ($fails -gt 0) { 1 } else { 0 })
