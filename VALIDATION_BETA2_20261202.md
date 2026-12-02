# Validação adicional da Beta 2

Rodada de 2 de dezembro de 2026. A aplicação testada continua sendo a release `v3.2.3-beta.2`, fonte `4cf4a91e092ca3903beb439030a131028704f10e`. Esta rodada acrescenta testes, ferramentas e documentação; nenhum coletor, catálogo, executor ou proteção da aplicação foi alterado.

SHA-256 do instalador publicado: `0EA676990600F87A38C89CE925F408F1027EC86D286198B60B40778C4DB87A4A`.

## Resultados executados

| Verificação | Resultado e alcance |
| --- | --- |
| Suíte geral | 623 testes aprovados, zero falhas e zero ignorados no CI. |
| Falhas no download | Oito casos aprovados no Windows descartável: tamanho declarado incorreto, truncamento, excesso de bytes, interrupção da conexão, cancelamento, hash incorreto, assinatura inválida e HTTP indisponível. Rede simulada; escrita, ACL, verificação e remoção do arquivo parcial reais. |
| Fluxo e quarentena | 13 casos aprovados, incluindo comparação das 89 definições, seleção imutável, falha/interrupção entre ajustes, movimentação e restauração de arquivos temporários, integridade, arquivo bloqueado e nova tentativa de exclusão. Os 13 integram a suíte geral e foram repetidos na rodada focada. |
| Instalação limpa | Instalador público executado com sucesso; versão, catálogo, hash do Broker, assinantes esperados e configuração de atualização conferidos nos arquivos instalados. |
| Atualização 3.2.2 para 3.2.3 | Instaladores públicos reais executados; pacote final verificado e conteúdo dos dados sintéticos preservado. |
| Falha antes da instalação | Um destino inválido provocou erro de preparação. Registro da versão anterior, arquivos instalados e dados sintéticos permaneceram iguais. Não simula queda de energia durante substituição de arquivos. |
| Desinstalação | Executada antes e depois da atualização; aplicativo e registro removidos, dados sintéticos mantidos. O roteiro consulta o desinstalador registrado, cujo nome pode mudar. |
| Comparação de clock no PC | Ferramenta executada na sessão nativa do usuário: 16 leituras no binário original 3.2.0 e 16 na Beta 2, todas disponíveis. Atividade normal de fundo e carga limitada a até quatro threads. Mesma fonte de contador do Windows e comportamento semelhante na carga curta. |
| Catálogo e executores nos binários | Catálogo correspondente e os mesmos 33 identificadores com executor habilitado. As restrições dos demais itens continuam existentes. |

O ambiente descartável foi **Windows Server 2025 x64, build 26100**, fornecido pelo GitHub. Esse resultado prova o funcionamento mecânico do instalador naquele ambiente; não certifica compatibilidade com todas as edições do Windows 11, Smart App Control, UAC interativo, sensores ou outros PCs.

Os dados de preservação são sentinelas sintéticos. Conferir seus bytes não comprova migração/reprodução de um diário real ou restauração do histórico pela interface. Os testes do gerenciador de quarentena usam arquivos e manifestos próprios e não passam pelo IPC administrativo da interface.

Nenhuma otimização real foi aplicada. A quarentena pessoal não foi alterada. Os testes não importaram certificados, não desativaram o Windows e não publicaram telemetria pessoal.

## Evidências reproduzíveis

- [Suíte geral e preservação da fonte](https://github.com/pablohps32-oss/MyTali/actions/runs/46884619877).
- [Instaladores públicos, downloads negativos e quarentena](https://github.com/pablohps32-oss/MyTali/actions/runs/46884619761). Os artefatos do workflow contêm TRX, relatório JSON e logs do ambiente descartável.
- Fonte dos roteiros testados: `e00a1711c80ca05ba9b2403231eb702b3d269771`.
- Roteiro: `installer/Test-PublishedDistribution.ps1`; testes: `UpdateDownloadFilesystemTests.cs`; comparação local: `tools/ClockComparison`.

O roteiro de instalação recusa PCs pessoais e runners próprios. Ele aceita apenas um runner hospedado descartável do GitHub, exige diretórios/registro inicialmente vazios e fixa os hashes dos instaladores. Para validar outra release, é necessário revisar os identificadores e hashes; ele não valida automaticamente um pacote diferente.

## Procedência da comparação de CPU

A referência executada foi o binário original 3.2.0 presente no diretório `dist/win-x64-signed`. SHA-256 da biblioteca original de integração: `BFDF6FA992E95223C396CCBEFC486BF46F38F52522DA8A31D9E9B37C2C2A9611`. Na Beta 2: `D934C77C5120BBC7963C0B08E9AA5E4CEB4CA159262ED5EC5149EE059D52A553`.

Um ZIP histórico chamado `MyTali-source-3.2.0.zip` guarda um leitor anterior, diferente do binário original medido. Nome e número de versão desse arquivo, isoladamente, não comprovam correspondência com o aplicativo. A identidade dos binários efetivamente medidos foi registrada na execução local.

O valor comparado vem do contador de desempenho do Windows. A comparação não é uma referência física independente, não certifica clock efetivo por núcleo ou overclock e não foi um teste prolongado de carga. A atividade normal de fundo também não equivale a repouso controlado.

## Pendências

Continuam pendentes: instalação/atualização e recuperação na interface do Windows 11, recusa do UAC, falha durante cópia/queda de energia, falta de espaço real, migração de histórico real com dados sintéticos válidos, atualização interna completa com confiança Authenticode, quarentena pelo Broker/IPC, testes de escala visual e outros hardwares.

A assinatura é de teste local, sem confiança pública. O GitHub e o manifesto assinado não eliminam o bloqueio do Smart App Control em outro PC. Esta rodada não transforma a beta em versão aprovada para produção. Os gates históricos continuam pendentes quando o respectivo teste exigido não foi executado.
