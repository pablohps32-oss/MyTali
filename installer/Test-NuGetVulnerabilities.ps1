[CmdletBinding()]
param(
    [string]$SolutionPath = (Join-Path $PSScriptRoot '..\dotnet\ProjectThalita.sln'),
    [string]$ReportPath = (Join-Path $PSScriptRoot '..\evidence\nuget-audit.txt')
)

$ErrorActionPreference = 'Stop'
$solution = [System.IO.Path]::GetFullPath($SolutionPath)
$report = [System.IO.Path]::GetFullPath($ReportPath)
if (-not (Test-Path -LiteralPath $solution -PathType Leaf)) { throw "Solução ausente: $solution" }
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $report) | Out-Null

$output = @()
try {
    $output = @(& dotnet list $solution package --vulnerable --include-transitive 2>&1)
    $exitCode = $LASTEXITCODE
} catch {
    $output = @($_.Exception.ToString())
    $exitCode = 1
}
$text = $output | Out-String -Width 4096
if ([string]::IsNullOrWhiteSpace($text)) {
    $text = "dotnet list package não produziu saída. Exit code: $exitCode. A auditoria não pode ser aprovada sem resultado verificável.$([Environment]::NewLine)"
}
[System.IO.File]::WriteAllText($report, $text, [System.Text.UTF8Encoding]::new($false))
if ($exitCode -ne 0) { throw "A auditoria NuGet falhou (exit code $exitCode); consulte $report" }

$unavailablePatterns = @(
    'NU1900', 'NU1905',
    'unable to load the service index',
    'não é possível carregar o índice de serviço',
    'vulnerability data.*unavailable',
    'failed to retrieve vulnerability data'
)
foreach ($pattern in $unavailablePatterns) {
    if ($text -match $pattern) { throw "A consulta de vulnerabilidades NuGet não forneceu evidência confiável ($pattern); consulte $report" }
}

$severityLines = @($output | Where-Object {
    $_.ToString() -match '\b(?:High|Critical)\b' -and
    $_.ToString() -notmatch '^\s*(?:Severity|No vulnerable|Nenhum pacote vulnerável)'
})
if ($severityLines.Count -gt 0) {
    throw "Foram encontrados pacotes vulneráveis de severidade alta/crítica; consulte $report"
}
Write-Host "Auditoria NuGet concluída sem vulnerabilidade Alta/Crítica. Evidência: $report" -ForegroundColor Green
