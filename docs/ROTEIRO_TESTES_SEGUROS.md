# My Tali — roteiro de testes e evidências

Use a mesma revisão para a fonte, os testes e o pacote. Registre commit, versão, SHA-256, edição/build do Windows, SDK e resultado observado. Um resultado pode ser **Aprovado**, **Falhou**, **Bloqueado** ou **Não executado**. Registre o motivo de qualquer omissão e conte os casos que de fato rodaram. Confira [RELEASE_GATES.json](../RELEASE_GATES.json) e [TEST_MATRIX.md](../TEST_MATRIX.md).

As duas capturas fornecidas mostram que a falta de temperatura válida bloqueou o teste CPU/RAM antes da carga. Isso confirma o bloqueio inicial no ambiente fotografado. Encerramento durante carga, limite térmico e precisão do sensor exigem evidência separada.

## Parte 1 — PC real, em Simulação

### Build, testes e pacote de desenvolvimento

Use **Windows PowerShell 5.1 x64 como usuário comum**, na raiz do checkout do My Tali. O script usa um diretório novo em `artifacts` e exige o SDK **10.0.404**. O parâmetro `-Smoke` abre brevemente a build de desenvolvimento e encerra somente aquele processo. O trabalho gera arquivos e cache de compilação locais.

```powershell
git status --short
git rev-parse HEAD
dotnet --version
powershell.exe -NoProfile -File .\installer\Collect-MyTaliDevEvidence.ps1 -Smoke
```


Se a política local bloquear scripts `.ps1`, mantenha-a ativa. O bloco abaixo roda a parte nativa em uma janela comum do PowerShell, sem alterar a política. A auditoria estrita para no primeiro erro. Compare as verificações de empacotamento e a abertura DEV com o [CI do commit correspondente](https://github.com/pablohps32-oss/MyTali/actions/workflows/ci.yml). No relatório do PC, marque as etapas que só o CI executou como pendentes locais.

```powershell
if ((dotnet --version) -ne '10.0.404') { throw 'SDK diferente de 10.0.404' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$root = (Get-Location).Path
$run = New-Item -ItemType Directory -Path (
    Join-Path $root ('artifacts\native-test-' + [Guid]::NewGuid().ToString('N'))
)
$oldRepo = $env:THALITA_REPO_ROOT
$oldTests = $env:THALITA_TEST_ROOT
$env:THALITA_REPO_ROOT = $root
$env:THALITA_TEST_ROOT = (New-Item -ItemType Directory -Path (Join-Path $run.FullName 'testdata')).FullName
try {
    & dotnet restore dotnet/ProjectThalita.sln -m:1 -p:RequireNuGetAudit=true
    if ($LASTEXITCODE -ne 0) { throw 'Restore estrito falhou' }
    & dotnet build dotnet/ProjectThalita.sln -c Release --no-restore -m:1 -warnaserror -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'Build falhou' }
    $trxPath = Join-Path $run.FullName 'Tests.trx'
    & .\dotnet\tests\Thalita.Tests\bin\Release\net10.0-windows\Thalita.Tests.exe -trait- 'Category=Integration' -failSkips -result-trx $trxPath
    if ($LASTEXITCODE -ne 0) { throw 'Testes falharam ou foram omitidos' }
    ([xml](Get-Content -LiteralPath $trxPath -Raw -Encoding UTF8)).TestRun.ResultSummary.Counters |
        Select-Object total, passed, failed, error, notExecuted
    Get-FileHash -LiteralPath $trxPath -Algorithm SHA256 | Select-Object Algorithm, Hash
} finally {
    $env:THALITA_REPO_ROOT = $oldRepo
    $env:THALITA_TEST_ROOT = $oldTests
}
```

- [ ] Abra o diretório `private` indicado no fim. Confira `restore.log`, `nuget-audit.txt`, `build.log`, `Tests.trx` e `validation.json`. O build deve ter **0 erros e 0 avisos**. No TRX, confira `failed=0`, `error=0`, `notExecuted=0` e `passed=total` com pelo menos um teste. A suíte exclui `Category=Integration`.
- [ ] Confira `preserved-source.log` para **23 arquivos**, `package-verifier.jsonl` para **89 itens e 33 executores**, `SHA256SUMS.txt`, `SBOM.cdx.json` e, em checkout limpo, `archive-verification.txt`. A relação de hashes usa caminhos relativos. A validação do pacote DEV exige pins de confiança vazios e fronteira limpa do Broker.
- [ ] Confira `smoke.log` com `mainWindowDetected=true`, `responding=true`, `perMonitorV2=true`, `simulationToggle=On` e os três nomes acessíveis em `accessibleControlNames`. O campo `dpi` registra a escala observada naquela janela. A matriz de DPI, o leitor de tela e a navegação por teclado continuam na Parte 2. Se o Windows bloquear a build sem assinatura, anote **Bloqueado** e mantenha as proteções ativas. Teste **Aplicação Real**, Broker elevado e instalação na Parte 2 com pacote assinado. No PC real, mantenha qualquer build em **Simulação**.
- [ ] `NU1900`, `NU1905`, acesso negado ou falta de dados da auditoria tornam a auditoria **Bloqueada**. Uma compilação offline separada pode ajudar no diagnóstico e não substitui o restore auditado. Preserve o erro.

**Prova:** resposta dos testes registrados no TRX, composição e identidade do pacote DEV, integridade dos 23 arquivos e processo principal responsivo. **Fora do alcance:** confiança pública, funcionamento do instalador e do Broker elevado, desempenho em jogo e liberação de produção.

### Diagnóstico e UI, sem aplicar ajustes

- [ ] Abra **Início**. Confira total livre, porcentagem livre e subtotais por HDD, SSD e NVMe contra a página **Armazenamento**, usando os mesmos volumes locais fixos. Valide também uma categoria sem vínculo físico, caso apareça, e a marcação de total parcial quando houver dados ausentes. Rede e mídia removível ficam fora do total.
- [ ] Abra **Sensores**. Registre tipo, unidade, fonte e horário. Confira rótulos de núcleo, hot spot e VRAM, além de clock efetivo e barramento. Leitura ausente é **Indisponível**. Compare com ferramenta independente somente quando dispositivo, sensor, unidade e janela de tempo coincidirem.
- [ ] Confira `NET-04` e seu MTU como leitura. Registre o texto observado na UI e o que os testes `NetworkMutationPolicyTests` documentam para `Applies` e `StateKnown`. `Applies` indica que o diagnóstico se aplica. `StateKnown` indica que há estado conhecido. Indeterminado continua indeterminado. A coleta abaixo retorna apenas contagens, sem nomes, MAC ou IP. Compare IPv4 e IPv6 separadamente.

```powershell
Get-NetIPInterface |
    Select-Object AddressFamily, NlMtu |
    Group-Object AddressFamily, NlMtu |
    Select-Object Count, Name
```

- [ ] Para integridade, abra **outro PowerShell como administrador** apenas para estes dois diagnósticos do Windows. Leia as conclusões do console e anote os códigos imediatamente. `CheckHealth` consulta o estado detectado do repositório de componentes. `verifyonly` verifica arquivos protegidos sem repará-los. Registre “Inconclusivo” se o resultado divergir do diagnóstico do aplicativo. Não exporte logs DISM/CBS brutos.

```powershell
& "$env:windir\System32\dism.exe" /Online /Cleanup-Image /CheckHealth
"DISM exit: $LASTEXITCODE"
& "$env:windir\System32\sfc.exe" /verifyonly
"SFC exit: $LASTEXITCODE"
```

- [ ] Faça smoke leve da UI. Use a escala atual e, se quiser variar sem mudar o sistema, redimensione a janela. Alterne Português e outro idioma dentro do app e volte ao idioma inicial. Teste foco com Tab, contraste, recorte de texto, percurso **Testes e benchmarks**, **Comparar A/B**, **Sensores**, **Sobreposição**. A matriz DPI completa fica na VM.

### Medições locais e dados anônimos

- [ ] **CPU/RAM:** em **Testes e benchmarks > Estabilidade CPU/RAM**, valide primeiro a presença de temperatura atual. Com sensor ausente, registre o bloqueio e encerre a etapa. Com sensor confiável, use a menor duração e memória permitidas e valide **Cancelar**. Ensaie desligamento térmico somente com procedimento seguro e monitoramento, sem aquecer deliberadamente o equipamento para alcançar o limite. Para as capturas recebidas, não prossiga com carga de CPU, RAM ou renderização até haver leitura térmica válida. A renderização CPU mede uma cena e a estabilidade CPU/RAM testa outro perfil de carga.
- [ ] **Disco:** use uma pasta vazia criada para a rodada no volume que deseja medir. Na UI, escolha **Benchmark de disco** e abra essa pasta. A carga cria um arquivo temporário e faz I/O local. Confirme limpeza após concluir ou cancelar. Registre perfil, mediana, MAD e resultado inconclusivo quando houver dispersão excessiva. Não escolha pasta sincronizada, rede, compartilhamento, pasta de sistema ou unidade quase cheia.

```powershell
$volume = 'D:\' # substitua por um volume local que voce escolheu
if (-not (Test-Path -LiteralPath $volume -PathType Container)) { throw 'Volume ausente' }
$diskLab = New-Item -ItemType Directory -Path (
    Join-Path $volume ('MyTali-IO-' + [Guid]::NewGuid().ToString('N'))
)
$diskLab.FullName
# Depois que o aplicativo concluir ou cancelar
@(Get-ChildItem -LiteralPath $diskLab.FullName -Force).Count
```

- [ ] **ClockComparison:** use dois diretórios contendo binários do My Tali com origem e hashes conferidos, fora de Program Files. O leitor testa a paridade de catálogo/executores e registra disponibilidade, fonte e amostras. Com `--idle-only` fica em repouso. Os dois binários consultam o Windows, portanto o resultado não certifica o clock físico.

```powershell
$original = Read-Host 'Pasta da build de referencia conferida'
$candidate = Read-Host 'Pasta payload da build DEV conferida'
if (-not (Test-Path -LiteralPath $original -PathType Container) -or
    -not (Test-Path -LiteralPath $candidate -PathType Container)) { throw 'Pasta ausente' }
$clockLog = Join-Path (Get-Location).Path (
    'artifacts\clock-idle-' + [Guid]::NewGuid().ToString('N') + '.jsonl'
)
& dotnet .\tools\ClockComparison\bin\Release\net10.0\ClockComparison.dll $original $candidate --idle-only |
    Tee-Object -FilePath $clockLog
"ClockComparison exit: $LASTEXITCODE"
```

- [ ] **PresentMon externo:** no PowerShell comum, use o console oficial e mire apenas o PID de um aplicativo gráfico de teste que você controla. Confirme o PID no seu app de teste. Na UI, importe o CSV em **Comparar A/B** ou selecione o console em **Sobreposição**, habilite FPS e confirme o caminho. Use janela/sem borda. Se ETW negar acesso, registre bloqueio. CSV sem quadros, janela fora de foco ou ausência de FPS precisa de explicação e evidência. Sem comparação controlada não há conclusão de ganho.

```powershell
$presentMon = Read-Host 'Caminho do PresentMon oficial conferido'
$targetPid = [int](Read-Host 'PID do seu aplicativo de teste')
if (-not (Test-Path -LiteralPath $presentMon -PathType Leaf)) { throw 'PresentMon ausente' }
Get-Process -Id $targetPid -ErrorAction Stop | Out-Null
$session = 'MyTali-Teste-' + [Guid]::NewGuid().ToString('N')
$csv = Join-Path (Get-Location).Path ("artifacts\$session.csv")
& $presentMon --process_id $targetPid --session_name $session --timed 15 --terminate_after_timed --output_file $csv
"PresentMon exit: $LASTEXITCODE"
```

- [ ] Exporte **Relatório do sistema HTML/JSON** com a caixa de anonimização marcada e **Pacote rápido de suporte** com prévia revisada. Confira offline nomes, e-mails, IP/MAC, hostname, séries, IDs, caminhos, nomes de processos e janelas, tokens e conteúdo dos arquivos do ZIP. `LogSanitizer` e a exportação ajudam, mas capturas e arquivos externos precisam de revisão humana. Mantenha TRX bruto, logs, CSVs e capturas em privado. Copie para `evidence/` apenas sumários anônimos, artefatos revisados e hashes de referência. Não envie o pacote.

## Parte 2 — VM Windows 11 descartável

Faça esta parte só em **Windows 11 x64 limpo e descartável**. Prepare conta padrão e conta administradora de teste, certificado de laboratório autorizado, SDK, Inno Setup oficial, snapshot limpo e discos virtuais descartáveis. Use nomes e arquivos sintéticos. Desconecte pastas compartilhadas, clipboard e credenciais pessoais. Mantenha proteções ativas. Ao final, preserve somente evidência anônima fora do estado que será revertido e restaure o snapshot.

### Testes de integração e assinatura

1. Gere a build e o TRX normal com o coletor da Parte 1 em conta comum da VM.
2. No **PowerShell administrativo dentro da VM**, use a mesma revisão e binários. A confirmação escrita abaixo é um lembrete, sem detecção automática de hipervisor. Inspecione os testes de integração presentes nessa revisão. Registre indisponibilidade e omissões como tal.

```powershell
if ((Read-Host 'Dentro da VM descartavel? Digite VM-LIMPA') -cne 'VM-LIMPA') { throw 'Ensaio cancelado' }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $principal = New-Object Security.Principal.WindowsPrincipal $identity
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Abra o PowerShell elevado dentro da VM'
    }
} finally { $identity.Dispose() }
$env:THALITA_REPO_ROOT = (Get-Location).Path
$env:THALITA_TEST_ROOT = (New-Item -ItemType Directory -Path (
    Join-Path $env:THALITA_REPO_ROOT ('artifacts\vm-test-' + [Guid]::NewGuid().ToString('N'))
)).FullName
$vmTrx = Join-Path $env:THALITA_TEST_ROOT 'Integration.trx'
& .\dotnet\tests\Thalita.Tests\bin\Release\net10.0-windows\Thalita.Tests.exe -trait 'Category=Integration' -failSkips -result-trx $vmTrx
if ($LASTEXITCODE -ne 0) { throw 'Integration falhou ou omitiu casos; confira o TRX' }
([xml](Get-Content -LiteralPath $vmTrx -Raw -Encoding UTF8)).TestRun.ResultSummary.Counters |
    Select-Object total, passed, failed, error, notExecuted
```

3. Gere a beta local somente no laboratório, usando identidade de teste autorizada e caminho verificado para Inno Setup. Registre `release-validation.json`, `update-trust.json`, manifesto assinado e SBOM. A build local e uma cadeia confiável na VM não equivalem a confiança pública. Se a política da VM bloquear o artefato, registre o bloqueio.

```powershell
$labThumbprint = (Read-Host 'Thumbprint publico do certificado de laboratorio').Replace(' ', '')
$iscc = Read-Host 'Caminho validado do ISCC.exe'
if ($labThumbprint -notmatch '^[a-fA-F0-9]{40}$' -or
    -not (Test-Path -LiteralPath $iscc -PathType Leaf)) { throw 'Certificado ou Inno invalido' }
& .\installer\Build-Local-Beta.cmd $labThumbprint $iscc
if ($LASTEXITCODE -ne 0) { throw 'Build beta falhou; preserve a causa' }
```

4. O `Test-PublishedDistribution.ps1` desta revisão exige **GitHub-hosted Windows runner descartável**, PowerShell 7 e repositório oficial. É executado pelo workflow [Disposable distribution validation](https://github.com/pablohps32-oss/MyTali/actions/workflows/validate-distribution.yml). O script aponta para versões publicadas específicas. Confira o alvo e hash antes de disparar. O resultado vale para aquele instalador e aquele runner, enquanto os cenários interativos da VM Windows 11 precisam de registros próprios. Nunca simule as variáveis do runner na VM ou no PC real.

### Instalação, atualização, Broker e recuperação

Use um snapshot inicial por cenário. Preencha `caso, commit, ambiente, hash, esperado, observado, saída, estado antes/depois e evidência`. Use uma ação protegida previamente revisada para a VM, reversível e com estado inicial conhecido. Mantenha ativos antivírus, firewall, UAC, Secure Boot e Smart App Control conforme configurados na imagem original.

| Cenário | Evidência a registrar |
| --- | --- |
| Instalação limpa, upgrade e downgrade | Versões antes/depois, códigos e hashes. Instale o pacote válido; atualize preservando dados sintéticos; tente versão anterior e confira a recusa ou registre falha do contrato. |
| Falha antes de copiar | Induza condição controlada que impeça a cópia; comprove que a condição ocorreu antes da primeira alteração por log e hashes. |
| Falha durante a cópia | Em disco descartável, interrompa o instalador somente após observação de cópia iniciada; confira hashes de arquivos já copiados, temporários, registro e recuperação. |
| Queda de energia | Use o controle de desligar à força da **VM alvo**, após observar cópia iniciada. Ao voltar, registre ação necessária para recuperar, estado do app e dados. Preserve o log do hipervisor sem identificadores pessoais. |
| Falta de espaço e arquivo bloqueado | Reproduza em casos separados. Use volume virtual limitado dedicado ao ensaio e arquivo sintético mantido aberto por um processo de teste. Anote espaço livre, etapa da falha, código, estado parcial e destino final. |
| UAC, conta comum e admin | Fotografe aceitação e recusa do consentimento, sem nome de conta. Confirme que a recusa deixa o estado inicial íntegro. Compare leitura, Simulação e ação autorizada entre as contas. |
| Broker em Program Files | Confira cadeia Authenticode, imutabilidade de arquivos e pastas para usuário comum, permissões sobre diretório protegido, hash fixado e comunicação legítima. Use os testes defensivos existentes do contrato do pipe, restrições ACL e sanitização de logs. Registre recusa e recuperação de conexão. |
| RestorePoint e reversão | Registre quando o ponto é exigido, criado ou falha. Verifique consentimento, intenção persistida, ação, diário e reversão. Confira reversão repetida e recuperação após falha. |
| Quarentena e legado | Use arquivo inofensivo de teste criado na raiz temporária permitida. Confira mover/restaurar/excluir via Broker/IPC, hash antes/depois, colisão/arquivo em uso, auditoria e preservação do legado somente leitura. |
| Uninstall e histórico | Preserve dados sintéticos na opção padrão, recuse UAC em tentativa separada e confira remoção somente na opção autorizada. Teste leitura do histórico antigo e migração, com hashes dos registros antes/depois. |
| Atualização e estágio | Use feed de laboratório e versões/manifestos assinados, host esperado, SHA-256, comprimento e Authenticode; compare versão final, limpeza do estágio e proteção de ACL. Inclua download parcial/interrompido, assinatura/certificado inválido, chave divergente, expiração, host recusado, downgrade e ausência de confiança. Confira a queda para ação manual sem executar o instalador automaticamente. Use os oito casos de download declarados no workflow e teste também o fluxo completo na VM. |
| DPI e acessibilidade | Colete 100%, 125%, 150%, 200%, monitor único e múltiplos, leitor de tela, teclado, foco, contraste, clipping e redimensionamento. Registre a escala observada de cada captura e idioma. |
| Hardware e desempenho | Use máquinas físicas de laboratório com AMD/Intel/NVIDIA, X3D/híbrido/notebook, NVMe/ATA, UEFI e HVCI conforme a matriz. Registre API, firmware/driver, sensor independente, condição de carga, incerteza e cobertura. Uma VM genérica não prova telemetria física, DXGI de todos os drivers ou clock efetivo. Para A/B, siga [PERFORMANCE_METHODOLOGY.md](../PERFORMANCE_METHODOLOGY.md) com condições iguais e pelo menos cinco capturas válidas por grupo. |

Para inspeção via PowerShell, use apenas caminhos aprovados e reporte status e hashes. A cadeia do Windows e o thumbprint precisam corresponder à emissão esperada; a ACL depende da evidência de acesso com usuário padrão. A validação no aplicativo também precisa confirmar o pin do Broker e os campos internos do manifesto.

```powershell
$installerPath = Read-Host 'Caminho do instalador do caso'
$brokerPath = Join-Path $env:ProgramFiles 'My Tali\Thalita.Broker.exe'
foreach ($file in @($installerPath, $brokerPath)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw 'Artefato ausente' }
    $signature = Get-AuthenticodeSignature -LiteralPath $file
    [pscustomobject]@{
        File = Split-Path -Leaf $file
        Status = [string]$signature.Status
        Sha256 = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
        SizeBytes = (Get-Item -LiteralPath $file).Length
    }
}
# Inspecione localmente e retire SIDs, contas e caminhos pessoais do relatorio
Get-Acl -LiteralPath (Split-Path -Parent $brokerPath) | Select-Object -ExpandProperty Access
```

### Evidência dos 29 gates

O tipo é o que está no ledger. Alguns gates automáticos dependem de Integration ou de binários assinados. Os arquivos abaixo são **sugestões de evidência a produzir**, sem gerar resultados fictícios.

| Gate | Tipo | Evidência para o commit/payload exato |
| --- | --- | --- |
| AutomatedTests | auto | `Tests.trx` integral privado e sumário, comando/filtros, todos os casos esperados. |
| SourceRestore | auto | `restore.log` restore estrito, SDK e código. |
| ReleaseBuild | auto | `build.log` Release 0/0 e identidade dos binários. |
| NuGetVulnerabilityAudit | auto | `nuget-audit.txt`, consulta transitive bem-sucedida e escopo. |
| PayloadHygiene | auto | `prune.log`, verificador e hashes do payload final. |
| BrokerDependencyBoundary | auto | Verificador com `brokerBoundaryClean` e deps finais. |
| Sbom | auto | `SBOM.cdx.json` hashado, deps e lista final conferidos. |
| SourceArchiveIntegrity | auto | `archive-verification.txt` com commit, contagem e hash do ZIP. |
| BrokerSecurity | manual | VM Win11, conta comum/admin, UAC, pin, operação autorizada e recusa. |
| InstallUpgradeUninstall | manual | Cenários de instalação, antes/depois, dados sintéticos e recuperação por falha. |
| UiDpiSmoke | manual | Capturas anônimas, escalas e matriz de teclado, foco, acessibilidade e idiomas. |
| HardwareCompatibility | manual | Matriz física por hardware/driver com indisponíveis e limites. |
| Authenticode | manual | Cadeia da emissão esperada, assinatura, timestamp e hashes do pacote. |
| PerformanceBaseline | manual | Dados por rodada, A/B comparável, dispersão e limitações. |
| UpdateSecurity | manual | Feed e pacote assinados, fluxo real, estágio, negativos e recuperação. |
| UpdateManifestContract | auto | TRX do contrato, manifesto assinado verificado, expiração, host, hash e base/versão. |
| BrokerTrustAutomatedChecks | auto | TRX e verificação de prefixo/identidade, assinatura, pins e recusa. |
| PipeFuzzIntegration | auto | Resultado dos testes de regressão defensivos existentes na VM, com recusas e ausência de efeitos observados. |
| LegacyJournalReadOnlyCopy | auto | TRX e hashes do legado, cópia separada somente leitura. |
| LogSanitization | auto | TRX de `LogSanitizer` e pacote revisado com dados sintéticos. |
| SfcCbsConflictHandling | auto | TRX de conflitos, CBS sintético e veredito inconclusivo. |
| ProtectedAclRuntime | manual | ACL, escopo, acesso permitido/negado por conta na VM e antes/depois. |
| ResearchReviewed | manual | Revisão documentada de metodologia, fontes e limitações. |
| InstallerContractStatic | auto | TRX/configuração do contrato do instalador vinculados aos scripts. |
| ReleaseGateEvidenceValidation | auto | TRX e checagem dos 29 registros, referências faltantes recusadas. |
| DxgiVideoMemoryRead | auto | TRX e leitura real de suporte/DXGI com dispositivo e driver identificados de forma anônima. |
| DiskBenchmarkStatistics | auto | TRX de mediana/MAD e ensaio em pasta controlada com limpeza. |
| LimitedCpuStabilityPolicy | auto | TRX de limite, cancelamento e bloqueio térmico. Compare o smoke com sensor presente e ausente. |
| PrivacyTaskAllowlist | auto | TRX de `PRI-04` e confirmação da lista permitida, estado e reversão no laboratório. |

A evidência de um gate aprovado deve referenciar um arquivo real, não vazio, dentro do repositório. O código abaixo apenas audita os registros. O bloqueio de `build-desktop.ps1 -PackageRelease` continua valendo com qualquer gate pendente. Execute o build de produção somente com evidências revisadas e assinatura autorizada. Não ajuste o JSON para fazer a build passar.

```powershell
$ledger = Get-Content -LiteralPath .\RELEASE_GATES.json -Raw -Encoding UTF8 | ConvertFrom-Json
if (@($ledger.gates).Count -ne 29) { throw 'Quantidade de gates inesperada' }
$root = (Get-Location).Path.TrimEnd('\') + '\'
foreach ($gate in $ledger.gates) {
    if ($gate.status -ne $true) {
        '{0} - Pendente' -f $gate.id
        continue
    }
    $relative = [string]$gate.evidence
    if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative)) {
        throw ('Referencia invalida: ' + $gate.id)
    }
    $file = [IO.Path]::GetFullPath((Join-Path $root $relative))
    if (-not $file.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) -or
        -not (Test-Path -LiteralPath $file -PathType Leaf) -or
        (Get-Item -LiteralPath $file).Length -eq 0) { throw ('Evidencia invalida: ' + $gate.id) }
    '{0} - arquivo presente, revisar conteudo e escopo' -f $gate.id
}
```

**BETA:** reunir desenvolvimento verde, instalador assinado em laboratório e ensaios da VM com logs anônimos do pacote candidato. **PRODUÇÃO:** completar os 29 gates, confiar na cadeia pública, avaliar segurança/recuperação, review e matriz física. Registre bloqueios como pendências. A saída `validation.json` é o relatório da rodada de desenvolvimento. `release-validation.json` pertence ao pacote de distribuição. O resultado de uma rodada nunca é transferido para uma versão ou pacote diferente sem evidência.

Em ambiente de release autorizado, depois da aprovação das 29 evidências:

```powershell
./installer/build-desktop.ps1 -SelfContained -PackageRelease `
    -ReleaseGateReport .\RELEASE_GATES.json `
    -SigningCertificateThumbprint (Read-Host 'Thumbprint de producao autorizado') `
    -TimestampServer (Read-Host 'URL HTTPS autorizada para carimbo de tempo')
```

### Referências operacionais

- [DISM CheckHealth](https://learn.microsoft.com/windows-hardware/manufacture/desktop/repair-a-windows-image?view=windows-11) e [SFC verifyonly](https://learn.microsoft.com/pt-br/windows-server/administration/windows-commands/sfc).
- [Checkpoints do Hyper-V](https://learn.microsoft.com/windows-server/virtualization/hyper-v/checkpoints) e [opções do console PresentMon](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md).
