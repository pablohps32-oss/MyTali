# Matriz de validação

Atualizada em 2 de dezembro de 2026. Consulte [o relatório da Beta 2](VALIDATION_BETA2_20261202.md), com hashes, commits, workflows e limites. Resultados executados não aprovam automaticamente os demais gates.

| Verificação | Ambiente | Estado |
| --- | --- | --- |
| Instalação limpa, atualização 3.2.2 para 3.2.3 e desinstalação | Windows Server 2025 x64 descartável do GitHub | Executado com sucesso nos instaladores públicos fixados por SHA-256 |
| Instalação e atualização na interface do Windows 11 | Windows 11 x64 | Pendente |
| Falha antes da substituição dos arquivos | Destino inválido no ambiente descartável | Versão anterior e dados sintéticos preservados |
| Falha durante cópia, queda de energia e falta de espaço real | Windows descartável | Pendente |
| Usuário padrão, credencial administrativa e recusa no UAC | Windows 11 | Pendente |
| Download truncado, interrompido, cancelado, excessivo, hash/assinatura incorretos, HTTP indisponível | Oito casos de rede simulada com staging/ACL/arquivos reais em VM | Executados com sucesso; pacote inválido recusado e parciais removidos |
| Certificado, manifesto, chave trocados e manifesto expirado | Fixtures automatizadas | Cobertura automatizada; transição real pendente |
| Estável, beta, versão anterior e mesma versão | Fixtures automatizadas | Cobertura automatizada; interface instalada ainda pendente |
| Operação protegida em curso impede instalação | Interface com Broker em VM | Pendente |
| Seleção, falha parcial e interrupção entre ajustes | Delegates controlados dos executores | Testes aprovados; alterações reais não executadas |
| Movimentação, restauração, exclusão, arquivo bloqueado e nova tentativa | Arquivos temporários reais e manifestos próprios | Testes aprovados; IPC/Broker e controles de seleção/todos na interface pendentes |
| Clock original versus Beta 2 | Mesmo PC, sessão nativa, 32 leituras em atividade de fundo/carga parcial curta | Leituras disponíveis e comportamento semelhante; precisão física independente pendente |
| Compatibilidade de sensores | AMD, Intel, notebook e GPUs diferentes | Pendente |
| Responsividade e escala 100/125/150/200% | Windows e monitores de teste | Pendente |
| Preservação de dados depois do upgrade/desinstalação | Sentinelas sintéticos em dados locais/compartilhados na VM | Bytes preservados; migração/reprodução de histórico e recuperação real pendentes |
| Confiança Authenticode pública e Smart App Control em outro PC | Certificado de teste local | Sem confiança pública; bloqueio pode ocorrer |

Nenhuma otimização real foi aplicada e a quarentena pessoal não foi alterada. Windows Server descartável, testes automatizados e comparação do mesmo coletor não substituem validação interativa no Windows 11 ou uma referência física independente de clock.
