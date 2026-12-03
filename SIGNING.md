# Code signing policy

## Estado

O My Tali não possui assinatura pública aprovada. Certificados locais de teste não conferem confiança pública e não são redistribuídos neste repositório. A solicitação ao programa da SignPath Foundation foi recusada em novembro de 2026 por falta de sinais de adoção e histórico públicos. Uma nova avaliação depende de reconhecimento e atividade sustentados. A beta local não representa aprovação desse provedor. Nenhuma atribuição de patrocínio ou aprovação deve ser exibida antes de ser verdadeira.

## Responsabilidades

- Autor e mantenedor: [pablohps32-oss](https://github.com/pablohps32-oss).
- Revisor de contribuições externas: pablohps32-oss.
- Aprovador de solicitações de assinatura e releases: pablohps32-oss.

Contribuições externas e alterações de workflow devem ser revisadas antes de entrar na branch de release. Solicitações de assinatura exigirão aprovação manual do mantenedor e autenticação multifator nas contas pertinentes. A confirmação de MFA nas contas pertinentes permanece pendente.

## Processo planejado

1. Compilar o Broker a partir de um commit público identificado e passar os gates de validação aplicáveis.
2. Assinar somente binários próprios elegíveis; preservar assinaturas e avisos upstream.
3. Calcular o SHA-256 do Broker já assinado.
4. Compilar a interface com esse hash e a identidade pública do signatário. Assinar a interface e os demais componentes próprios requeridos pelo provedor.
5. Empacotar exatamente os arquivos conferidos, assinar o instalador e verificar assinaturas, hashes e o caminho completo UI/Broker numa instalação de teste.
6. Gerar e assinar o manifesto após calcular o hash e o tamanho do instalador final. Prepare a sobreposição de chaves para rotação. O descritor update-trust.json é informativo.
7. Associar o download ao commit da fonte correspondente, aos resultados dos testes e aos hashes públicos.

A identidade de assinatura futura não deve ser fixada por adivinhação. Os parâmetros e a integração só serão habilitados após aprovação e configuração real no provedor. Segredos nunca devem ficar na fonte, em artefatos de CI ou em logs.

## Privacidade e elegibilidade

Consulte [PRIVACY.md](PRIVACY.md). A avaliação deve revelar todas as funcionalidades, inclusive ajustes experimentais que reduzem proteções do Windows quando escolhidos explicitamente. O catálogo de 89 itens não foi alterado para aparentar elegibilidade; esse ponto precisa ser analisado pelo provedor.

Requisitos consultados: https://signpath.org/terms . A existência de uma licença GPL não garante reputação, aprovação ou remoção imediata dos bloqueios do Windows.
