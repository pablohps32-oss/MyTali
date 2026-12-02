# My Tali 3.2.3 Beta 3

- O cartão de atualizações acompanha o resultado da consulta imediatamente, inclusive atrás da mensagem de resultado.
- Trocar de canal limpa o resultado anterior e identifica o canal selecionado.
- Canal, consulta automática e botão de verificação ficam bloqueados durante uma consulta ou download em andamento.
- Falha ao salvar uma preferência mantém a escolha anterior e informa o problema.
- Cancelamento do download ganha resposta visual imediata e a janela respeita o contraste do tema.
- Uma falha posterior à abertura do instalador informa que a conclusão precisa ser verificada; não anuncia que a instalação anterior foi preservada sem confirmação.

Cinco testes de regressão cobrem os estados e as notificações usados pelos controles da tela. Catálogo, executores e coleta de hardware permanecem preservados. A consulta automática continua opcional e desligada por padrão. A assinatura é de teste local, sem confiança pública.

## Histórico da Beta 2

# My Tali 3.2.3 Beta 2

- Consulta de versões pelo GitHub na tela Sobre, com canais Estável e Beta.
- Consulta automática opcional, desligada por padrão e limitada a uma tentativa por dia de abertura.
- Comparação SemVer: beta.2 sucede beta.1; a versão estável sucede as betas do mesmo número.
- Download interno depende de manifesto ECDSA autorizado, tamanho, SHA256, certificado e identidade da versão.
- Redirecionamentos restritos dos assets do projeto para os hosts oficiais do CDN do GitHub.
- Progresso e cancelamento de download; instalação impedida enquanto uma operação protegida ou teste estiver em andamento.
- Uma confirmação para baixar e instalar, mantendo o UAC do Windows. Confirmação da versão na próxima abertura.
- Preparação automática de rascunho após CI aprovado. Publicação e assinatura continuam separadas.
- Manifesto assinado, descritor público, SBOM e relatório sem caminhos pessoais acompanham o instalador.

As 89 definições originais, os executores e os coletores de hardware não foram reformulados. Esta beta não comprova instalação, recuperação ou precisão de sensores em outros computadores.

## Limitações

A assinatura Authenticode continua sendo de teste local. O Smart App Control e as verificações do Broker podem bloquear o aplicativo em outro computador. A assinatura do manifesto não concede confiança pública ao instalador.

A beta 3.2.2 precisa ser atualizada manualmente para receber o novo mecanismo. Builds sem chave de atualização embutida oferecem a página oficial para download manual, sem executar instaladores não verificados.

## Publicação da Beta 2

Reemissão da distribuição: a Beta 1 foi publicada sem anexos e ficou imutável. Esta versão mantém o código funcional já validado e recebe um novo identificador para distribuir o instalador e o manifesto correspondentes.
