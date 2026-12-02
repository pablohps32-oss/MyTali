# My Tali

[![Baixar My Tali para Windows 11 x64](docs/assets/download-windows.svg)](https://github.com/pablohps32-oss/MyTali/releases/download/v3.2.3-beta.2/MyTali-Setup-x64.exe)

**[Baixar o instalador (.exe)](https://github.com/pablohps32-oss/MyTali/releases/download/v3.2.3-beta.2/MyTali-Setup-x64.exe)** · [Instruções de instalação](DOWNLOAD.md) · [Outras versões](https://github.com/pablohps32-oss/MyTali/releases) · [Relatar um teste](https://github.com/pablohps32-oss/MyTali/issues/new?template=test-report.yml)

**Beta 3.2.3 para testes, com assinatura local.** Pode ser bloqueada pelo Smart App Control em outro PC. Não possui assinatura pública aprovada. O instalador inclui o runtime e não aplica ajustes automaticamente. Veja as [limitações da beta](DOWNLOAD.md#assinatura-desta-beta). Para instalar, use o arquivo `MyTali-Setup-x64.exe`; os arquivos “Source code” são para desenvolvedores.

Diagnóstico e otimização do Windows 11 x64, desenvolvido por **Pablo H. P. Silva (Sable)**.

O projeto está disponível como código aberto sob **GNU GPL v3.0 (GPL-3.0-only)**. Consulte [LICENSE](LICENSE), [autoria](INTELLECTUAL_PROPERTY.md) e [avisos de terceiros](THIRD_PARTY_NOTICES.md).

Consulte [Atualizações pelo GitHub](UPDATES.md), [Novidades](NOVIDADES.md) e a [matriz de testes reais](TEST_MATRIX.md).

## Recursos

- Inventário de hardware e leitura de telemetria, com identificação da fonte do clock da CPU.
- Catálogo com **89 definições** de otimização. Compatibilidade, estado e executores disponíveis determinam quais podem ser aplicadas; o catálogo não significa 89 ações executáveis em qualquer computador.
- **Otimização completa**: prévia, seleção, confirmação consolidada, execução sequencial e interrupção entre ajustes.
- **Revisão manual** para decidir sobre os ajustes individualmente.
- Simulação, Broker administrativo separado, verificações de integridade e histórico de reversão.
- Quarentena com restauração, exclusão de itens selecionados e resultados de falhas individuais.

## Estado do projeto

Esta é a publicação da fonte da beta **3.2.3**. Ainda não há uma release com assinatura pública aprovada. Compilar ou baixar a fonte não elimina bloqueios do Smart App Control. Não desative proteções do Windows para executar uma build desconhecida.

O catálogo e os coletores originais foram preservados. Na comparação local anterior à publicação, as 89 definições e os mesmos 33 identificadores com executor habilitado corresponderam ao aplicativo original. Os demais itens mantêm as restrições existentes. As amostras de clock foram semelhantes entre original e corrigido, mas não certificam precisão física por núcleo ou do overclock.

A rodada adicional da Beta 2 aprovou 623 testes gerais, oito casos adicionais de falha de download e testes reais dos instaladores públicos em Windows Server 2025 descartável. Instalação limpa, atualização 3.2.2 para 3.2.3, falha antes da substituição de arquivos, desinstalação e preservação de dados sintéticos foram verificadas. A comparação de clock entre os binários original e Beta 2 também foi executada na sessão nativa do usuário. Veja [o relatório com evidências e limites](VALIDATION_BETA2_20261202.md). Validação interativa no Windows 11, outros hardwares, precisão física do clock e confiança pública continuam pendentes; os gates correspondentes permanecem abertos.

## Compilar e testar

Requisitos: Windows 11 x64 e SDK .NET indicado em `global.json`.

```powershell
dotnet restore dotnet/ProjectThalita.sln
dotnet build dotnet/ProjectThalita.sln -c Release --no-restore -m:1
$env:THALITA_REPO_ROOT = (Get-Location).Path
& ./dotnet/tests/Thalita.Tests/bin/Release/net10.0-windows/Thalita.Tests.exe -trait- 'Category=Integration'
```

Uma build sem assinatura e sem o hash esperado do Broker permanece limitada pelos controles de segurança. Não remova esses controles para fazer testes. Os testes Integration exigem avaliação separada em ambiente descartável. Veja [BUILD_WINDOWS.md](BUILD_WINDOWS.md).

## Code signing policy

Consulte [SIGNING.md](SIGNING.md). A solicitação gratuita à SignPath Foundation foi recusada por falta de histórico público. Não existe certificado público concedido ao My Tali neste momento.

## Privacidade e contribuição

Leia [PRIVACY.md](PRIVACY.md), [CONTRIBUTING.md](CONTRIBUTING.md) e [SECURITY.md](SECURITY.md). Ao abrir um relato de teste, remova nomes de usuário, caminhos pessoais, números de série e outros identificadores. Nenhuma otimização possui garantia de aumento de FPS ou redução de latência.
