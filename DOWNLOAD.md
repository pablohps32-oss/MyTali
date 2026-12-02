# Baixar e instalar o My Tali

## Windows 11 x64

**[Baixar o instalador MyTali-Setup-x64.exe](https://github.com/pablohps32-oss/MyTali/releases/download/v3.2.3-beta.3/MyTali-Setup-x64.exe)**

Versão: **3.2.3 Beta 2**, para testes. O instalador inclui o runtime necessário; não é preciso instalar .NET ou compilar a fonte.

1. Baixe o arquivo **MyTali-Setup-x64.exe** pelo link acima.
2. Abra o arquivo, confira o fornecedor e siga as etapas do instalador.
3. Abra o My Tali pelo Menu Iniciar. Comece em **Simulação**, examine o diagnóstico e revise os ajustes.

Não há suporte validado para Windows ARM64, Windows de 32 bits ou Windows 10 nesta entrega. Não baixe os arquivos “Source code” para instalar o programa: eles são a fonte para desenvolvedores.

## Assinatura desta beta

Esta versão tem **assinatura de teste local**, sem confiança pública reconhecida para distribuição geral. A SignPath Foundation recusou a solicitação gratuita por falta de histórico público do projeto; ela não forneceu um certificado ao My Tali.

O Smart App Control pode impedir a abertura do instalador ou do aplicativo. Um download do GitHub não elimina esse bloqueio. Não é oferecido um procedimento para desativar proteções do Windows ou instalar certificados automaticamente. Em outra máquina, a aplicação de ajustes pode continuar bloqueada pelas verificações de confiança. Esta beta ainda não é uma solução universal de instalação e execução.

Se o Windows bloquear, registre a versão do Windows e a mensagem exibida em um [relato de teste](https://github.com/pablohps32-oss/MyTali/issues/new?template=test-report.yml). Não publique dados pessoais ou da quarentena.

## Conferir o download

A [página da versão](https://github.com/pablohps32-oss/MyTali/releases/tag/v3.2.3-beta.3) contém o instalador, `SHA256SUMS.txt` e `LEIA-ME.txt`. Para comparar o hash com o arquivo de somas:

```powershell
Get-FileHash "$env:USERPROFILE/Downloads/MyTali-Setup-x64.exe" -Algorithm SHA256
```

O hash verifica a correspondência do arquivo; não substitui uma assinatura pública ou uma avaliação de segurança.

## Compartilhar resultados

Use o formulário de relato de teste para informar o que abriu, o que falhou e os valores observados. O envio é voluntário. Remova nomes de usuário, caminhos pessoais, números de série e outros identificadores de qualquer relatório exportado. O aplicativo não recebe autorização para aplicar ajustes ou apagar arquivos só porque você instalou esta beta.

## Remover o aplicativo

Use **Configurações do Windows → Aplicativos → My Tali → Desinstalar**. Leia qualquer pergunta sobre remover dados: preservar os registros e a quarentena mantém as informações de recuperação dos itens ainda existentes.

## Atualizações futuras

A tela Sobre permite consultar o GitHub, escolher Estável/Beta e ativar consultas automáticas opcionais. A instalação interna exige um manifesto confiável e assinatura válida neste PC. Usuários da beta 3.2.2 fazem esta primeira atualização manualmente. Veja [UPDATES.md](UPDATES.md).
