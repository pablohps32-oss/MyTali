# Validação de release

Para executar os testes e coletar evidências, consulte o [roteiro para PC real e VM descartável](docs/ROTEIRO_TESTES_SEGUROS.md).

Use o [registro de 29 gates](RELEASE_GATES.json). Vincule cada evidência ao commit, aos hashes dos binários, à versão e ao ambiente. Mantenha o gate pendente enquanto faltar evidência. A opção `-PackageRelease` do `build-desktop.ps1` aplica o bloqueio.

## Verificações automatizadas

- Restaure com auditoria estrita, compile em Release e verifique o ZIP da fonte contra os blobs do commit. Registre SDK, SO e SHA-256 do ZIP.
- Confira o TRX da suíte fora de Integration, inclusive falhas e omissões. Os testes cobrem contratos de instalação, diário legado, sanitização, SFC/CBS, PRI-04, DXGI, disco, limites de CPU, manifesto e confiança do Broker.
- Compare as 89 definições, os 33 IDs com executor e os hashes dos 23 arquivos de referência. Confira deps do Broker, higiene, SBOM, avisos e licenças. Registre separadamente a abertura do aplicativo e a leitura de sensores.
- Os artefatos da [execução correspondente](https://github.com/pablohps32-oss/MyTali/actions/workflows/ci.yml) contêm `Tests.trx`, `validation.json` e `Estado-de-validacao.md`.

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
