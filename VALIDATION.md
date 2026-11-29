# Estado de validação da fonte pública

A publicação GPL-3.0 parte da fonte 3.2.1 do autor. Não representa uma release de produção aprovada. A mudança de distribuição e os metadados de licença exigem uma nova validação; por isso RELEASE_GATES.json começa com todos os estados pendentes, sem reutilizar evidências privadas ou resultados de builds anteriores.

Os testes locais da etapa anterior tiveram 598 casos sem a categoria Integration, 596 aprovados e duas falhas também reproduzidas no executável de testes original. Uma era a migração de diário legado em ambiente de acesso restrito; a outra era a ausência de evidence/phase7/archive-verification.txt no registro histórico. O ledger público não transporta esse registro histórico nem afirma que as verificações foram concluídas.

As 89 definições são comparadas por identificador e propriedades contra uma fixture extraída do aplicativo original. O catálogo tem os mesmos 33 executores habilitados; outros itens preservam restrições preexistentes. A publicação não implementa executores adicionais nem modifica a aferição do clock para forçar uma frequência esperada.

Ainda são necessários testes reais de interface, instalação/atualização/desinstalação, Broker elevado, falha parcial, interrupção e restauração em máquinas controladas, além de confirmação independente do clock. O CI compila a fonte e executa testes sem a categoria Integration; ele não atesta essas verificações reais e não assina uma release.
