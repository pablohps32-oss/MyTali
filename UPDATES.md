# Atualizações pelo GitHub

## Uso

Na tela Sobre, escolha Estável ou Beta e use Verificar atualizações. As versões estáveis são o padrão; A instalação de betas requer escolha explícita. Se uma beta estiver instalada e o canal Estável não encontrar uma versão própria, a tela avisa quando houver outra beta com instalador no GitHub. A consulta automática é opcional e começa desligada. Quando ativada, a abertura do aplicativo tenta consultar uma vez por dia; falhas também contam para esse intervalo. Uma consulta manual permanece disponível.

O GitHub recebe a conexão, inclusive o IP. Não são enviados hardware, arquivos, histórico ou quarentena. Nenhum token de acesso ao GitHub é distribuído no aplicativo.

A descoberta pública de uma release serve para informar e oferecer a página oficial. Ela nunca autoriza execução. A instalação interna exige um manifesto assinado por uma chave já embutida no aplicativo, corresponde à release selecionada e ainda passa pela conferência de tamanho, SHA256, cadeia Authenticode e certificado autorizado. O certificado público descrito em update-trust.json é informativo para conferência externa: o aplicativo não importa chaves desse arquivo como autoridades novas.

## Primeira atualização

Usuários da beta 3.2.2 instalam manualmente a primeira versão 3.2.3 que contém o novo atualizador. Publicar um arquivo no GitHub não ativa a função em aplicativos antigos.

Se uma build ou release não possuir os parâmetros de confiança, o programa oferece o download manual pelo navegador. Não rebaixa a validação para executar um pacote sem confiança.

## Publicação

1. O CI compila, verifica o catálogo/coletores/executores preservados e executa os testes sem Integration.
2. Uma execução aprovada de push na main prepara um rascunho beta vinculado ao commit validado. Não substitui releases existentes nem publica builds de pull requests.
3. O mantenedor executa installer/Build-Local-Beta.cmd com seu certificado e o compilador Inno Setup. A primeira execução cria uma chave de manifesto ECDSA P-256 não exportável no Windows CNG, no usuário atual. A chave privada não vai para a fonte, instalador ou GitHub.
4. A receita assina o Broker, inclui o hash na interface, assina a interface, confere o catálogo original e os parâmetros do atualizador, empacota e assina o instalador.
5. O manifesto é gerado sobre o hash final do instalador e assinado localmente. Os hashes do payload são conferidos antes e depois do empacotamento. Um SBOM e um relatório público sem caminhos locais são incluídos.
6. Anexe todos os assets do diretório release ao rascunho: MyTali-Setup-x64.exe, LEIA-ME.txt, update-manifest.json, update-trust.json, MyTali-sbom.cdx.json, release-validation.json e SHA256SUMS.txt.
7. Confira os hashes recebidos pelo GitHub e o commit da tag. Só então publique como pre-release. Habilitar releases imutáveis deve ser feito antes de futuras publicações, com todos os anexos preparados.

Nenhuma chave privada, PFX ou certificado de confiança é publicado. O usuário não recebe instrução para enfraquecer o Windows.

## Rotação e validade

A interface suporta uma segunda chave pública de manifesto e certificados adicionais embutidos explicitamente numa build de transição. Configure MyTaliUpdateRotationKeyId, MyTaliUpdateRotationPublicKeySpki e MyTaliUpdateNextInstallerThumbprint antes de trocar o assinante. A simples edição do manifesto não autoriza um certificado novo.

Os manifestos gerados pela receita expiram em 90 dias. Para recuperar um canal cujo último pacote expirou, publique uma nova versão e novo manifesto; não substitua silenciosamente os arquivos de uma versão existente. Preserve a chave CNG e o perfil Windows em que ela foi criada: não há exportação da chave privada nesta receita. Planeje uma chave de rotação antes de perder esse ambiente.

## Recuperação e testes

O instalador mantém AppId, diretório protegido e dados do usuário. A aplicação fecha somente após validação e autorização do Windows. Na abertura seguinte, confirma a versão esperada. Isso não é uma garantia de rollback automático: migrações, falha de instalação e recuperação ainda exigem os testes de TEST_MATRIX.md. Atualizações não reaplicam otimizações nem apagam quarentena.

A assinatura do manifesto e a proveniência da release não substituem uma assinatura Authenticode pública. Esta receita usa assinatura de teste local, que pode ser bloqueada em outro PC.

## Estado da tela na Beta 3

O cartão mostra o canal selecionado e o resultado mais recente desse canal. Trocar de canal limpa o texto da consulta anterior. Durante a consulta/download, os controles de preferência e a verificação ficam desabilitados, sem bloquear a janela. Se salvar uma preferência falhar, o controle retorna ao valor anterior e informa o erro. A escolha por consulta automática continua explícita.
