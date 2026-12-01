# Matriz de validação real

Somente preencha um resultado depois da execução, vinculando versão, commit, hash do instalador, edição/build do Windows e ambiente de teste. Não publique nomes de usuário, caminhos pessoais ou números de série.

| Verificação | Ambiente | Estado nesta entrega |
| --- | --- | --- |
| Instalação limpa / atualização 3.2.2 para 3.2.3 / desinstalação | VM Windows 11 x64 descartável | Pendente |
| Usuário padrão com credencial administrativa / recusa no UAC | VM Windows 11 x64 | Pendente |
| Download interrompido, cancelado, sem espaço, assinatura inválida | Fixtures automatizadas e VM | Automação parcial; VM pendente |
| Certificado/manifesto/chave trocados; manifesto expirado | Fixtures automatizadas | Cobertura automatizada; transição real pendente |
| Stable / beta / versão anterior / mesma versão | Fixtures automatizadas | Cobertura automatizada; UI real pendente |
| Operação protegida em curso impede instalação | UI com Broker em VM | Pendente |
| Falha parcial e interrupção entre ajustes | Catálogo e executores com fixtures; VM autorizada | Fixtures existentes; validação real pendente |
| Movimentação, restauração, exclusão individual/seleção/todos e arquivo em uso | Diretório temporário criado exclusivamente para o teste | Pendente de rodada real desta beta |
| Clock original versus corrigido em repouso/carga | Mesmo PC, fonte/tipo da medida registrados | Sem nova medição nesta entrega |
| Compatibilidade de sensores | AMD, Intel, notebook e GPUs diferentes | Pendente |
| Responsividade e escala 100/125/150/200% | Windows e monitores de teste | Pendente |
| Histórico, preferências, diário e quarentena após upgrade | Dados sintéticos, com cópia de recuperação | Pendente |

Não aplique otimizações reais nem use a quarentena pessoal para preencher essa matriz. CI e compilação não aprovam essas linhas automaticamente.
