# Estado de validação da fonte pública

A publicação GPL-3.0 parte da fonte 3.2.1 do autor. Não representa uma release de produção aprovada. A mudança de distribuição e os metadados de licença exigem uma nova validação; por isso RELEASE_GATES.json começa com todos os estados pendentes, sem reutilizar evidências privadas ou resultados de builds anteriores.

Os testes locais da etapa anterior tiveram 598 casos sem a categoria Integration, 596 aprovados e duas falhas também reproduzidas no executável de testes original. Uma era a migração de diário legado em ambiente de acesso restrito; a outra era a ausência de evidence/phase7/archive-verification.txt no registro histórico. O ledger público não transporta esse registro histórico nem afirma que as verificações foram concluídas.

As 89 definições são comparadas por identificador e propriedades contra uma fixture extraída do aplicativo original. O catálogo tem os mesmos 33 executores habilitados; outros itens preservam restrições preexistentes. A publicação não implementa executores adicionais nem modifica a aferição do clock para forçar uma frequência esperada.

Ainda são necessários testes reais de interface, instalação/atualização/desinstalação, Broker elevado, falha parcial, interrupção e restauração em máquinas controladas, além de confirmação independente do clock. O CI compila a fonte e executa testes sem a categoria Integration; ele não atesta essas verificações reais e não assina uma release.

## Primeira execução pública do CI

O GitHub compilou a fonte sem erros e executou 598 testes, com uma falha em ReadOnlyInventoryRunsAgainstTheLocalTaskScheduler. O runner contém tarefas na raiz do Agendador, inclusive de sua própria infraestrutura. O aplicativo lista essas tarefas como protegidas, mas o teste pressupunha que todo item listado teria caminho aceito para gerenciamento privilegiado. O teste foi corrigido para exigir que caminhos não gerenciáveis permaneçam protegidos, sem permissão de edição e com motivo informado. O comportamento de produção e a restrição de caminhos não foram alterados.

Na cópia pública local, 597 de 598 testes passaram; a falha restante é a migração de diário legado no contexto restrito local. Os resultados atuais do CI devem ser consultados no commit correspondente, sem tratar uma execução anterior como validação da versão seguinte.

## Beta 3.2.3: novo registro

O CI gera `validation.json` e TRX vinculados ao commit. A receita local gera `release-validation.json`, hashes e SBOM vinculados aos binários. O ledger histórico não é promovido automaticamente: suas 29 linhas continuam sem aprovação de produção. Consulte [TEST_MATRIX.md](TEST_MATRIX.md) para os testes reais pendentes. A comparação de preservação de fonte inclui 23 arquivos de catálogo, coletores, Broker, executores e quarentena. Os recursos novos ficam restritos ao atualizador e à distribuição.
