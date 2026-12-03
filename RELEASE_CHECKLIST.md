# Validação de release

Para executar os testes e coletar evidências, consulte o [roteiro para PC real e VM descartável](docs/ROTEIRO_TESTES_SEGUROS.md).

Use o [registro de 29 gates](RELEASE_GATES.json). Vincule cada evidência ao commit, aos hashes dos binários, à versão e ao ambiente. Mantenha o gate pendente enquanto faltar evidência. A opção `-PackageRelease` do `build-desktop.ps1` aplica o bloqueio.

## Verificações automatizadas

- Restaure com auditoria estrita, compile em Release e verifique o ZIP da fonte contra os blobs do commit. Registre SDK, SO e SHA-256 do ZIP.
- Confira o TRX da suíte fora de Integration, inclusive falhas e omissões. Os testes cobrem contratos de instalação, diário legado, sanitização, SFC/CBS, PRI-04, DXGI, disco, limites de CPU, manifesto e confiança do Broker.
- Compare as 89 definições, os 33 IDs com executor e os hashes dos 23 arquivos de referência. Confira deps do Broker, higiene, SBOM, avisos e licenças. Registre separadamente a abertura do aplicativo e a leitura de sensores.
- Os artefatos da [execução correspondente](https://github.com/pablohps32-oss/MyTali/actions/workflows/ci.yml) contêm `Tests.trx`, `validation.json` e `Estado-de-validacao.md`.
- Use `contractTests` de `validation.json` para localizar testes observados de Broker, instalador, manifesto e gates. A seção `evidenceSha256` vincula o resumo aos arquivos gerados, incluindo logs, `archive-verification.txt`, hashes do payload DEV e SBOM. Guarde os arquivos e os hashes juntos.

## Windows 11 x64 descartável

Use uma VM com snapshot e dados sintéticos. Os hosts Windows Server do CI dão evidência automatizada. Faça ensaios interativos, testes Integration e mutações em uma VM Windows 11 dedicada.

| Escopo | Evidência |
| --- | --- |
| Broker e IPC | Usuário padrão e admin, UAC aceito e recusado, identidade e versão, ACL de Program Files, hashes, pipe, ponto de restauração, segunda confirmação com diário válido e reversão. |
| Instalação e recuperação | Limpa, upgrade, downgrade, falhas antes e durante a cópia, queda de energia, falta de espaço, arquivo bloqueado e UAC recusado. Verifique recuperação e arquivos restantes. |
| Desinstalação | Aplicativo e `unins000.exe`, dados preservados por padrão e remoção explícita em ensaio separado. Veja [UNINSTALL.md](UNINSTALL.md). |
| Integridade e quarentena | DISM/SFC com autorização e CBS inconclusivo se houver divergência. Teste restaurar e excluir por IPC com arquivos temp/WER controlados, falha parcial, SHA-256 divergente, reparse, histórico legado e reversão idempotente. |
| UI e acessibilidade | 100/125/150/200%, monitores distintos, bandeja, sobreposição, textos cortados, contraste, os 13 idiomas, termos, teclado `1/2/3`, `Ctrl+Shift+O` e leitor de tela. Anexe capturas por DPI. |
| Hardware | AMD, Intel, NVIDIA, X3D, híbridos, notebook, DXGI, NVMe/ATA, Entra/domínio, UEFI Locked e HVCI. Classifique leitura ausente como “Indisponível”. Compare clock com referência independente antes de fazer afirmações físicas. |
| Desempenho | A/B, limites térmicos, watchdog, reserva de RAM, cancelamento, amostras brutas e casos inconclusivos. Consulte [a metodologia](PERFORMANCE_METHODOLOGY.md). |
| Assinatura e atualização | Cadeia em VM limpa, carimbo de tempo, hash do Broker, manifesto assinado, tamanho, hash, host, chaves fixadas, downgrade, rotação e arquivos correspondentes. |

Para uma nova beta, confira o pacote assinado com a identidade local e Inno Setup oficial antes de publicar. Produção exige ainda revisão externa, confiança pública, MFA confirmado nas contas pertinentes e evidência de todos os gates. Veja [SIGNING.md](SIGNING.md) e [TEST_MATRIX.md](TEST_MATRIX.md).

## Fechamento da release e revisão externa

1. Identifique a revisão candidata, a versão inédita e o perfil de assinatura. O CI comprova os contratos da fonte e do pacote DEV. Seu TRX e seu SBOM podem instruir a revisão, enquanto o pacote assinado precisa de hashes e evidências próprios.
2. Confirme elegibilidade, cadeia e condições do provedor antes de contratar. Valide se os certificados emitidos e sua renovação são compatíveis com os thumbprints fixados pelo Broker e pelo atualizador. Aplique a sequência Broker assinado → SHA-256 do Broker → UI com pins → instalador assinado → manifesto assinado, conforme [SIGNING.md](SIGNING.md). O descritor `update-trust.json` distribui informações públicas de conferência. Valide a identidade prevista de forma independente e planeje sobreposição e revogação de chaves em laboratório.
3. Fixe o SHA-256 do candidato assinado antes da rodada da VM. Compare versão, pin, assinatura, grupos de testes e recuperação, incluindo perda de energia no meio da cópia, disco cheio e UAC negado. Se recompilar, assinar ou remontar o instalador, confira o novo hash e repita a evidência ligada ao binário quando ele mudar. `release-validation.json` deve referenciar o candidato ensaiado. Um arquivo histórico de outra versão só serve como referência de formato ou como registro daquela versão.
4. Anexe ao PR a matriz de cenários com esperado, observado, hash, ambiente e resultado. A revisão independente deve cobrir a metodologia, amostras, falhas, limites de generalização, recuperação, cadeia e atualização. Para `ResearchReviewed`, registre o vínculo da revisão externa, o commit avaliado e o parecer sobre as evidências. Registre a confirmação de MFA do GitHub e do serviço de assinatura sem incluir códigos de recuperação, segredos ou credenciais. A proteção de `main`, a aprovação independente e os checks exigidos são configurações distintas a confirmar com o mantenedor.
5. Revise cada entrada do ledger contra o ambiente exigido no [roteiro](docs/ROTEIRO_TESTES_SEGUROS.md). Mantenha pendente qualquer gate sem evidência aplicável. Só execute `build-desktop.ps1 -PackageRelease` quando os 29 estiverem aprovados. Compare o pacote produzido com os hashes verificados antes de publicar e trate qualquer diferença conforme o passo 3.
