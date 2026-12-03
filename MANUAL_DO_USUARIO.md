# Manual do Usuário — My Tali (Windows 11)

## Alterações de rede

O My Tali mantém consultas diagnósticas de rede, incluindo a auditoria de MTU (`NET-04`), em modo somente leitura. Novas alterações de adaptador, TCP, RSC/RSS, EEE, NCSI e IPv6 estão desativadas pela política de segurança. A reversão autenticada de alterações antigas permanece disponível para recuperação. Nenhuma mudança de rede é aplicada durante diagnóstico.

## Estado de validação do código — 22/11/2026

A árvore de trabalho compila em Release com o .NET SDK 10.0.404: 0 erros e 18 avisos NU1900/NU1905, pois a fonte NuGet de dados de vulnerabilidade não respondeu. A suíte MTP direta registrou 465 casos, 463 aprovados, 0 falhas e 2 integrações ignoradas: provedor do Defender sem acesso e teste de ACL que exige elevação. A revisão-base do Git é `0dfe3597c8475d34aa40eda5adfed1638ff051cb`; a árvore contém mudanças locais e o pacote-fonte será uma fotografia dessas fontes reais.

O diário privilegiado usa `%ProgramData%\ProjectThalita`, DPAPI de máquina e ACL para SYSTEM/Administrators. Cópias de diários legados são somente leitura e não autorizam reversão. O pacote de suporte mostra uma prévia e pede confirmação antes de gravar um ZIP local. A classificação de SFC pode ficar “Inconclusivo” se a saída e o CBS.log discordarem.

Esta rodada não valida ACL com Broker elevado, migração real, instalação, UAC, assinatura Authenticode, VM ou interface em DPI. A instalação ainda precisa de certificado e do hash esperado do Broker para permitir elevação em Release. Até esses gates serem validados, trate o build como DEV/RC e não use-o para mudanças reais no Windows.

## Verificar atualizações

Na tela **Sobre**, a opção **Verificar atualizações** só fica ativa quando a compilação foi configurada com endereço HTTPS, hosts permitidos, chave pública de assinatura e thumbprint Authenticode do instalador. A consulta nunca ocorre em segundo plano. Ao confirmar, o servidor poderá ver o IP da conexão; nenhum dado de hardware é enviado. O My Tali verifica a assinatura do manifesto, validade, versão, host, tamanho e hash; depois confere Authenticode. Você precisa confirmar separadamente o download e o início do instalador; o Windows apresenta o UAC. Se a opção estiver desativada, os parâmetros confiáveis ainda não foram definidos. O atualizador foi testado com dados sintéticos offline, mas ainda não foi validado com servidor e certificado reais.

## 1. O que é o My Tali

My Tali é um aplicativo WPF para Windows 11 que reúne inventário, diagnóstico, recomendações e ferramentas locais de desempenho. Ele não garante aumento de FPS. O consultor disponível nesta versão usa regras locais e não é o Gemini nem pesquisa a internet.

As três opções de modo são **Trabalho**, **Competitivo** e **Restauração**. Elas ajustam a orientação da interface; não aplicam mudanças automaticamente. Restauração abre as opções de reversão e bloqueia outros comandos do Broker. O modo escolhido fica salvo localmente na pasta de compatibilidade `%LOCALAPPDATA%\ProjectThalita`.

Na tela Início, o cartão **Uso em tempo real** atualiza o uso total da CPU e da memória física aproximadamente a cada segundo, com contadores locais do Windows. A primeira leitura de CPU pode aparecer indisponível porque é necessário comparar dois pontos. Para consultar temperatura, clock, utilização, tensão, energia e ventoinhas quando o hardware fornecer esses dados, abra **Laboratório de desempenho > Sensores em tempo real**. A leitura não instala drivers nem solicita elevação; alguns sensores podem ficar indisponíveis conforme dispositivo, driver e permissões.

Em **Detalhes do processador**, o inventário mostra núcleos, threads, cache L2/L3 e frequências que o WMI informou naquela coleta. O cartão do processador na tela Início consulta o clock em segundo plano aproximadamente uma vez por segundo enquanto a janela está aberta. Ele prioriza uma leitura recente do sensor e usa a API de energia do Windows como alternativa; essa API pode retornar uma média dos processadores lógicos e não garante que o valor varie a cada segundo. O horário da amostra ajuda a distinguir leitura nova de valor antigo. Campos ausentes aparecem como indisponíveis.

Na área **Hardware > GPU**, a capacidade de memória dedicada e compartilhada pode aparecer quando o DXGI/driver a informa e o adaptador corresponde sem ambiguidade ao dispositivo do Windows. São limites de capacidade informados pelo adaptador, não a memória em uso agora. O My Tali também consulta o maior Feature Level Direct3D 12 que o runtime aceita para cada adaptador; isso lista recursos compatíveis, não desempenho. Quando o runtime/driver não permite a consulta, aparece como indisponível. Quando o Windows retorna um único registro do driver para o mesmo ID PnP, a tela mostra se ele informa o driver como assinado e o signatário. Se não houver leitura única, aparece como indisponível. Esse dado não comprova certificação WHQL. WDDM e Resizable BAR são mostrados como indisponíveis nesta etapa; o campo HAGS é apenas a configuração consultada no Registro.

Na análise de hardware, **Monitores e dispositivos conectados** lista cada monitor ativo com resolução e frequência correntes. Fabricante, modelo e serial dependem da leitura validada do EDID local. Se a associação entre telas e adaptador não for única, esses campos ficam indisponíveis. O aplicativo ainda não consulta uma fonte confiável para HDR, VRR nem o tipo de conexão.

## 2. Organização em 4 Pilares + Início e Consultor local

- **Início e Hardware:** visão imediata de CPU, GPU, memória, discos, rede, oportunidades compatíveis e acesso rápido ao Assistente Sequencial.
- **Armazenamento:** mostra discos físicos, volumes com letra/unidade lógica, capacidade, espaço usado/livre, sistema de arquivos e associação com disco quando o provedor identifica o vínculo. Temperatura, horas ligadas, desgaste, erros, ciclos de partida/carga e data de fabricação dependem do driver; quando não fornecidos, aparecem como “Indisponível”. A leitura periódica de temperatura pode mostrar atual, máxima e média das amostras observadas enquanto a página permanece aberta. Em NVMe com vínculo inequívoco, o aplicativo consulta os dados padrão de saúde; em ATA/SATA, tenta leitura SMART ATA somente leitura e interpreta temperatura apenas para o perfil de fabricante que foi validado. Compatibilidade depende do controlador, driver, acesso ao disco e modelo. Campos não interpretáveis continuam indisponíveis; setores realocados/pendentes de HDD e outros atributos específicos podem não ser mostrados. O estado “Healthy” é apenas o relato do Windows, não uma garantia.
- **1. Otimização:**
  - **Assistente Sequencial:** guia você uma etapa por vez. Cada item oferece **Sim**, **Não** e **Pular**; o cartão informa o risco antes da escolha. Ações reais ainda exigem confirmação do Broker quando indicado. Os atalhos de teclado (`1` Aplicar/Simular, `2` Pular, `3` Expandir Detalhes Técnicos) continuam disponíveis.
  - **Internet & Rede (7 itens):** mantém diagnóstico local e consulta de MTU (`NET-04`). Por política de segurança, novas escritas de rede (`NET-01/02/03/05/06/07` e reparos `L01/L02`) ficam indisponíveis no catálogo e são rejeitadas pelo Broker. Uma reversão autenticada ainda pode recuperar alterações antigas registradas.
  - **Hardware, GPU, CPU & USB:** perfis de objetivo (FPS máximo, baixa latência, VRR), matriz de drivers, backup via `pnputil` e `USB-01` protegido em notebooks.
  - **24 Bloqueios Universais (`BLK-01..24`) e Reparos Legados (`L01..L15`):** proteção rígida contra desativação de serviços essenciais, Defender ou exclusões perigosas.
- **2. Limpeza:** análise de espaço recuperável e quarentena **WAL + SHA-256** restrita a temporários e relatórios WER, preservando Shader Cache, WinSxS, System32 e pastas pessoais. A exclusão pode ser individual ou em lote; o lote inclui somente itens com integridade confirmada e pede confirmação administrativa extra.
- **Memória (RAM):** consulta pontual dos maiores processos e opção manual para solicitar ao Windows a redução da memória residente dos processos selecionados. Não apaga arquivos nem fecha programas; a memória pode voltar a ser usada quando necessária.
- **Laboratório de desempenho:** importe CSVs reais do PresentMon ou selecione o executável de console PresentMon obtido do projeto oficial para capturar um programa aberto por 1, 3, 5 minutos ou duração personalizada de até 30 minutos. Escolha o grupo Antes/Depois e o local do CSV. O My Tali acompanha somente o PID escolhido, permite cancelar a captura, analisa CSVs válidos e salva os dados no histórico local. A execução pode falhar se a conta não tiver acesso à coleta ETW do Windows; o app não eleva o processo automaticamente nem inclui o executável PresentMon. O relatório não é enviado. A tela de Sensores mostra leituras locais suportadas. A ferramenta Teste CPU/RAM executa um ensaio de estabilidade local sob confirmação e limites térmicos/de memória. A sobreposição passiva pode mostrar CPU/RAM e sensores de GPU disponíveis; opcionalmente, PresentMon fornece FPS aproximados pela cadência dos quadros e o frametime entre apresentações. A captura ao vivo exige que você selecione um PresentMon externo e pode depender do acesso ETW.
- **Assistente e catálogo:** os 25 itens catalogados têm uma ação registrada no Broker ou uma consulta somente leitura. O cartão informa quando uma opção não se aplica ao computador ou já está no estado solicitado; a aplicação não força hardware, driver, edição do Windows ou política organizacional incompatíveis.
- **Escolhas com aviso:** TRIM sem tipo de disco confirmado, desligamento de HVCI e plano Alto desempenho exibem avisos e reversão registrada quando aplicáveis. Ajustes de RSC e demais escritas de rede estão indisponíveis. Bloqueio UEFI confirmado, ameaça ativa, sistema crítico e dispositivo gerenciado continuam sem opção de contorno.
- **3. Diagnóstico e Segurança:** verificação de integridade somente leitura (`DISM /CheckHealth`, `sfc /verifyonly`, serviços críticos, SecurityCenter2) separada do reparo oficial confirmado, verificador de diário `.jsonl` HMAC-SHA256 e reversão idempotente.
- **Inicialização & Serviços:** a tela reúne entradas `HKCU\\Run`, arquivos das pastas Inicializar, serviços Win32 e tarefas agendadas. Para `HKCU\\Run`, o My Tali guarda o comando/tipo original; para arquivos da pasta do usuário, guarda uma cópia e confere SHA-256. Serviços identificáveis de terceiros e tarefas de aplicativos com uma única ação em `Program Files` podem ser habilitados/desabilitados após confirmação, ponto de restauração e registro HMAC. O My Tali não para serviços nem encerra tarefas que já começaram. Serviços essenciais, tarefas da Microsoft/Windows, drivers, tarefas na raiz, ações múltiplas e executáveis não identificados permanecem protegidos. A reversão compara identidade e estado atuais; se houve alteração posterior, bloqueia o item. A pasta Inicializar compartilhada permanece somente leitura.
- **4. Laboratório de Desempenho:** comparações A/B com CSVs PresentMon importados ou capturados localmente com o executável externo escolhido pelo usuário, testes locais de estabilidade CPU/RAM, leituras de sensores e sobreposição para uma janela selecionada. Na aba Sobreposição, abra o programa, atualize a lista, escolha a janela e inicie; ajuste canto/opacidade e volte ao jogo. A camada aparece apenas enquanto o programa escolhido estiver em primeiro plano, passa mouse e teclado e pode ser ocultada por `Ctrl+Shift+O`. Se quiser FPS/frametime, ative a captura ao vivo, selecione PresentMon e confirme; o FPS é aproximado pelos intervalos de apresentação e não mede latência de entrada. Tela cheia exclusiva não é garantida. A captura pode depender do acesso ETW; o app não eleva PresentMon nem inclui o executável no pacote. Jogo real, Alt+Tab, DPI e troca de monitores ainda precisam de validação nesta versão.
- **Consultor local:** responde perguntas previsíveis sobre CPU, GPU, RAM, armazenamento, rede, temperatura, gargalos e testes comparativos usando o inventário local; não usa Gemini, não pesquisa a internet e não executa comandos.

Use a busca do cabeçalho para localizar áreas por nomes comuns (por exemplo, “RTX”, “placa de vídeo”, “XMP”, “quarentena” ou “restaurar”). A busca é local e apenas abre telas do aplicativo.

### Relatório local HTML/JSON

Na aba Histórico, escolha **Exportar relatório do sistema (HTML / JSON)**. A prévia informa o que será incluído e permite escolher o formato. O relatório schema v6 inclui até 100 atividades, até 100 capturas PresentMon, até 100 execuções do benchmark CPU, resumo de saúde NVMe e Feature Level Direct3D 12 quando disponíveis, além de até 5.000 amostras reais de sensores da sessão. O histórico de sensores só é coletado enquanto a aba Sensores está em uso e mantém até 60 amostras por sensor; se você não abriu essa tela, o relatório terá uma lista vazia de sensores. A anonimização começa ligada: números de série, IDs de hardware e sensor, nomes de adaptadores, volumes, processos e itens de inicialização, DNS, GUIDs, endereços de rede e caminhos reconhecidos são removidos ou substituídos; textos descritivos também passam pelo sanitizador, inclusive quando um ID conhecido aparece dentro deles. Os modelos dos componentes e as métricas permanecem para ajudar no diagnóstico. Desligue a anonimização apenas se aceitar incluir esses identificadores. Confira o arquivo antes de compartilhá-lo.

O HTML funciona offline e não carrega scripts nem conteúdo remoto. O relatório é salvo apenas no destino escolhido; nenhum dado é enviado. Informações que o Windows ou o driver não forneceram continuam nulas ou como “Indisponível”. Recursos ainda não medidos não são inventados.

### Diagnóstico rápido de rede

Na área Rede, escolha um adaptador ativo e use **Executar diagnóstico rápido** ou **Comparar antes, durante e depois do tráfego**. O teste rápido faz cinco consultas ICMP ao roteador, cinco a `1.1.1.1` e uma consulta a `www.microsoft.com` usando o resolvedor DNS do Windows. Para a comparação, confirme o aviso, aguarde a linha de base, inicie manualmente o download/upload que deseja avaliar quando solicitado e pare esse tráfego para medir a recuperação. Cada fase envia oito pings pequenos a cada destino e pode ser cancelada durante a coleta. O My Tali não baixa nem envia arquivos; os resultados mostram médias, variação, perda de resposta e diferença em relação à linha de base.

A comparação é uma amostra curta: o tráfego é controlado pelo usuário e não medido pelo My Tali. Um roteador ou destino pode bloquear ICMP; ausência de resposta não prova que um jogo está perdendo pacotes. Uma única consulta DNS também pode aproveitar o cache do Windows. O resultado é uma observação daquele momento, não uma medição contínua nem uma identificação automática da causa da lentidão.

### Indício preliminar de limitação no Laboratório

Ao importar CSV PresentMon, o Laboratório compara CPU Busy/GPU Busy com o tempo médio de quadro quando essas colunas existem. A amostra precisa ter pelo menos 120 quadros e cinco segundos, e uma métrica opcional precisa estar presente em pelo menos 90% dos quadros válidos. CPU Busy próximo ao quadro com GPU Busy menor pode mostrar um **indício de trabalho da CPU (confiança baixa)**; GPU Busy próximo ao quadro com CPU Busy menor pode mostrar um **indício de pressão da GPU (confiança moderada)**. Se os dois estiverem altos, a amostra for curta ou faltarem dados, o resultado será **Inconclusivo**. Esses tempos por quadro não são uso percentual global e não comprovam que trocar uma peça aumentará o desempenho. Veja `PERFORMANCE_METHODOLOGY.md` para fórmula, limiares e limites.

Essa análise inicial não mede carga por núcleo, RAM/VRAM, temperaturas, limite de FPS ou restrições de energia. Repetir a mesma cena e comparar capturas com mudanças controladas ajuda a testar a hipótese, mas o resultado não prevê ganho ao trocar uma peça.

### Capturar com PresentMon

Baixe o aplicativo de console pela distribuição oficial do [PresentMon](https://github.com/GameTechDev/PresentMon) e mantenha seus avisos de licença. Em **Desempenho > Comparar capturas**, selecione o executável, abra o jogo/programa e atualize a lista; escolha o processo, a duração e o grupo **Antes** ou **Depois**, e inicie a captura. Antes de executar, confira o caminho completo no aviso e confirme apenas se confia no arquivo. O My Tali não valida a assinatura nem comprova a origem do executável. Escolha onde gravar o CSV. O My Tali acompanha somente o PID escolhido, permite cancelar a captura, analisa CSVs válidos e salva os dados no histórico local. A execução pode falhar se a conta não tiver acesso à coleta ETW do Windows; o app não eleva o processo automaticamente nem inclui o executável PresentMon. Se o console externo informar erro de permissão, nenhuma elevação automática é feita: verifique a documentação oficial do PresentMon e a política/permissão da sua conta. Uma sessão curta, minimizada ou sem quadros suficientes pode produzir um CSV que não entra no resumo, embora o arquivo seja mantido no caminho escolhido.

### Sobreposição de desempenho

Escolha uma janela e as métricas de CPU, temperatura do pacote, RAM e GPU que deseja exibir. Marque FPS e frametime para selecionar o executável de console do PresentMon e confirmar o caminho antes da captura. A coleta depende de quadros do processo escolhido e da disponibilidade de ETW para a conta. Use janela sem borda e mantenha o jogo em primeiro plano. Ctrl+Shift+O mostra ou oculta o painel.

Em **Sensores**, confira o nome e a fonte de cada leitura. O gráfico dá preferência ao clock atual de um núcleo ao abrir. O clock efetivo e o clock de barramento têm nomes próprios. A temperatura do pacote da CPU vem de um sensor identificado do processador. Na sobreposição, a temperatura da GPU é a de núcleo, com o sensor identificado. Hot spot e junção da memória ficam nas leituras detalhadas.

### Teste de estabilidade CPU/RAM

Abra **Desempenho > Teste CPU/RAM**. Escolha CPU ou Memória RAM, duração de 1 a 30 minutos e o limite térmico. O teste de CPU permite escolher threads e intensidade; o teste de RAM permite escolher 40%, 60% ou até 80% da memória atualmente disponível. Antes de começar, a tela calcula a quantidade de RAM e a reserva mínima ao Windows e apresenta um aviso para confirmação.

O teste exige uma temperatura válida do processador antes de iniciar. Ele para automaticamente se esse sensor ficar indisponível, a temperatura atingir o limite escolhido, a memória livre cair para dentro da reserva, a conferência da RAM encontrar diferença ou você clicar em **Cancelar teste**. Não altera proteções térmicas, Registro ou configurações do Windows. O ensaio pode aquecer o computador, aumentar ruído/consumo e deixar outros programas mais lentos.

Durante o teste, a tela mostra temperatura atual e máxima, carga, clock, potência e memória quando houver leitura, além do progresso, bytes conferidos, erros e gráficos dos últimos cinco minutos. Valores ausentes são indicados como indisponíveis. Um resultado sem erro descreve somente o ensaio feito; não certifica estabilidade geral, memória perfeita ou desempenho de jogos.

## Limites que você deve conhecer

O consultor usa regras locais; o app não tem backend do Gemini nem telemetria. O atualizador é iniciado pela pessoa e fica inativo quando a compilação não contém configuração confiável; o fluxo real com servidor/certificado ainda não foi validado. O diário local permite recuperar operações cobertas, mas a reversão individual por item entre sessões ainda não está disponível para todas as categorias. Excluir arquivos da quarentena é permanente. A otimização de memória apenas solicita ao Windows que libere páginas residentes não essenciais; não promete ganho de desempenho. Uma simulação não altera o Windows. Operações reais requerem autorização explícita e permanecem sem validação de release enquanto não passarem pelos testes isolados descritos em `RELEASE_CHECKLIST.md`.

## Escala de tela e validação visual

Os manifestos declaram suporte a PerMonitorV2 e caminhos longos. Isso configura o comportamento esperado do Windows, mas não comprova que cada tela se adapte corretamente. Antes de distribuir, confira a interface em 100%, 125%, 150% e 200%, inclusive movendo a janela entre monitores com escalas diferentes; valide textos cortados, cartões, diálogos, menus, acessibilidade e retorno da janela da bandeja. Essa matriz visual ainda não foi validada nesta rodada.

## 3. Regras de Segurança e Termos

- **Termos de Aceitação no Primeiro Uso:** mutações no sistema permanecem bloqueadas até a leitura e aceite explícito dos termos (versão dos termos `3.0.0-r4`, distinta da versão do aplicativo).
- **Porta de Integridade Pré-Otimização:** antes de iniciar o Assistente Sequencial, recomenda-se verificar a integridade do Windows; pular exige confirmação explícita registrada em auditoria e mantém todos os bloqueios rígidos ativos.
- **Modo Simulação LIGADO por padrão:** nenhuma mutação real ocorre até você revisar, executar o Pre-flight e alternar para **Aplicação Real** executada via `Thalita.Broker.exe`.
- **Ponto de restauração indisponível:** o Broker tenta criar e confirmar um ponto do Windows antes de uma mudança protegida. Se não conseguir, somente uma operação cujo estado anterior e rotina de reversão foram autenticados no diário HMAC pode mostrar uma segunda confirmação para continuar sem o ponto. Reparos sem reversão automática, diário inválido e bloqueios rígidos continuam impedidos.

## Segurança da sessão administrativa

A interface só inicia o Broker em uma instalação protegida sob Program Files quando o hash e a assinatura do executável correspondem aos valores fixados na build. O Broker também confere a identidade e a assinatura da interface antes de aceitar o canal. Builds DEV sem certificado/thumbprint fixado mantêm o Broker indisponível para alterações reais; use Simulação. A validação final exige instalador assinado e teste de UAC em máquina Windows isolada.

### Comunicação com o Broker

A UI e o Broker precisam pertencer à mesma versão instalada. Quadros inválidos ou incompletos são recusados e a operação não é reenviada automaticamente. O teste de pipe nomeado em CI valida mensagens e limites; não substitui a validação do Broker elevado em uma instalação protegida.

### Instalação e remoção

Novas instalações usam a pasta `Program Files\My Tali`. Em uma atualização, o instalador tenta conservar a pasta registrada pela versão anterior. O instalador é destinado a Windows 11 x64; ARM64 não é suportado. Downgrade é recusado quando detectado.

Ao desinstalar interativamente, os dados de reversão, quarentena e relatórios em `%ProgramData%\ProjectThalita` são mantidos por padrão. Só escolha removê-los se aceitar perder a possibilidade de consultar/reverter operações antigas. A desinstalação silenciosa sempre preserva esses dados. Preferências e dados em `%LocalAppData%\ProjectThalita` permanecem. Esta lógica do instalador ainda não foi compilada com ISCC nem validada em VM.

## Benchmark local de armazenamento

Na aba **Desempenho > Mais ferramentas > Armazenamento**, escolha uma pasta do volume fixo local que deseja medir. Antes de iniciar, o My Tali mostra o local e pede confirmação. O teste cria um arquivo temporário exclusivo de 64 MiB, grava e lê em blocos sequenciais de 1 MiB e aleatórios de 4 KiB, descarta a primeira passagem e calcula mediana e MAD das três restantes. Pode ocupar o disco e deixar outros programas mais lentos. Use **Cancelar** para parar; o arquivo é aberto para exclusão automática ao fechar o handle. Resultado com dispersão alta é exibido como **Inconclusivo**. Nenhum arquivo que já existia é selecionado ou apagado.

O benchmark é uma amostra sintética, não prevê desempenho de jogos nem substitui uma análise da unidade. A medição local ainda precisa de validação física e visual nesta versão.

## Uso de memória de vídeo nas capturas

Capturas PresentMon podem incluir orçamento e uso local reportados pelo DXGI. Orçamento é dinâmico e difere da capacidade física da placa; os valores são aproximados, globais e não atribuídos ao jogo. O My Tali mostra essa informação como contexto e não conclui sozinho que a VRAM está saturada.

## Teste de CPU sem sensor térmico

O modo normal exige leitura atual de temperatura da CPU e interrompe o teste se o sensor desaparecer ou alcançar o limite. Se o sensor não estiver disponível, é possível marcar a confirmação de **modo limitado** para um teste curto apenas de CPU: até 2 minutos, 2 threads e 50% de intensidade. Sem sensor, o My Tali não consegue detectar superaquecimento; pare manualmente se perceber calor ou ruído anormal. Teste de RAM continua indisponível sem leitura térmica.

## Tarefas opcionais de diagnóstico

O ajuste PRI-04 pode desativar somente tarefas encontradas nos caminhos previstos para o programa CEIP e para diagnósticos opcionais de Bluetooth, disco, relatórios de erro e NetTrace. A tela pede confirmação e o Broker registra o estado anterior de cada tarefa para permitir reversão individual. Tarefas inexistentes são ignoradas; sem acesso de leitura a alguma pasta, o lote não começa. Esta opção pode reduzir relatórios de erro ou diagnósticos do Windows. A lista é limitada e não inclui Defender nem Windows Update.

A reversão por operação está disponível no diário da sessão. A seleção de uma categoria para reverter entre várias sessões ainda não está disponível. A criação de ponto de restauração não altera a frequência mínima definida pelo Windows.

## Código-fonte para compilação

Use a fonte correspondente à release no GitHub e o SDK fixado em global.json. Consulte [BUILD_WINDOWS.md](BUILD_WINDOWS.md) e os artefatos do [CI por commit](https://github.com/pablohps32-oss/MyTali/actions/workflows/ci.yml).


---

## Segurança, Simulação e reversão (resumo)
My Tali é **diagnóstico + ajuste controlado**, **não** um "tweaker agressivo" e **não promete FPS**. **Modo Simulação padrão**; **Aplicação Real só via Broker tipado + confirmação**; nada em segundo plano; **ponto de restauração**; `BeforeState` + `Revert`; **log HMAC**; `undo`. Bloqueios universais **BLK-01..24**: não desabilita Defender real-time, RpcSs, Winmgmt, TrustedInstaller; não apaga pastas pessoais/caches indiscriminadamente; não remove apps protegidos. `CatalogItem`: id, risco, evidência A–E, pré-requisitos, `Applies`, `StateKnown`, `BeforeState`, `Revert`, reinício. `[print]`

## Novo grupo "Otimizações EXM" (reversível)
Catálogo adicional (`ExmCatalog`) com id, risco, evidência, `Applies`, `BeforeState`, `Revert`, reinício; Simulação; confirmação; restauração; log. **Não porta bugs da EXM.** Subconjunto registry-backed via Broker; restante `NotImplementedInThisBuild`. Não promete FPS; efeito varia; avisa reinício/consumo/temperatura. **Não desabilita Defender/RpcSs/Winmgmt/TrustedInstaller; não apaga pastas/caches indiscriminadamente.** `[print]`

## Remover apps pré-instalados + Cortana/Copilot
Grupo **"Remover apps pré-instalados"**. Lista instalados+provisionados; nome/editor/versão; **individual+lote**; **protegidos**; remoção via Broker `Remove-AppxPackage`+`Remove-AppxProvisionedPackage` **-AllUsers**; **não remove nada crítico**; **falha por app**; não confia em "êxito"; Simulação; confirmação; log; reverter best-effort `Add-AppxPackage` Store (nem sempre); já impedir reinstalação. **Cortana** `*Microsoft.549981C3F5F10*` + `AllowCortana=0`; **Copilot** `Microsoft.Windows.Ai.Copilot.Provider` + `TurnOffWindowsCopilot=1`; Windows 11 24H2+; atalhos; **não desabilita segurança**. `[print]`

## Correções
- **GPU temp**: não mostra VRAM/junction como "GPU temp"; não soma; escolhe sensor; **fonte + idade**; °C; "indisponível"; smoothing menor; cross-check; hot-spot/memória separados. `GpuTemperatureSelector`.
- **CPU clock**: usa `% Processor Performance` × base, **não** base; `null`→"indisponível"; por-core; `WindowsCpuClockReader`.
- **Espaço liberado**: antes/depois no mesmo disco; não conta quarentena duas vezes; hardlink/symlink; arredondar só no display; **espaço livre vs liberado**; NVMe e HDD. `StorageFreedSpaceCalculator`.
- **Progresso**: barra/percentual/etapa + tempo; "indeterminado"; não inventa %; cancelável; log. `OperationProgressTracker`.
- **Reparo**: após DISM `/RestoreHealth`, `sfc /scannow`, DISM `/CheckHealth`, `sfc /verifyonly`: resumo claro "tudo bem" + o que foi reparado; detalhes colapsados; reparado/nada a reparar/não reparado/precisa reiniciar; exige consentimento; não em background. `WindowsRepairOutputParser`.
- **Iniciar com Windows**: toggle; usuário atual vs todos; HKCU vs HKLM vs pasta vs tarefa; **não eleva silenciosamente**; reversível. `AppSelfStartupManager`.
- **Desinstalar no app**: Ajustes; confirma; `unins000.exe`; remove inicialização/serviço/tarefas do app; **dados preservados por padrão; remoção explícita; não apaga `%LocalAppData%\ProjectThalita`/`%ProgramData%\ProjectThalita` sem confirmação.** `UNINSTALL.md`.
- **Termos**: aceite registrado (timestamp, versão, hash, usuário/máquina); **só 1ª vez por máquina**; não reabre se aceito+versão inalterada; reabre se pedir ou termos mudarem; recusar bloqueia protegidas sem trancar; corrupção-seguro; machine-level. `TermsRepository`.
- **Análise de hardware**: componentes fracos; o que melhora; exemplos; prioriza; não promete FPS; não inventa modelos; evidência A–E; ação segura primeiro; **não executa**. `HardwareWeaknessAnalyzer`.
- **NET-* + EXP-*** liberados em qualquer máquina (hardware/OS); **proteções de segurança mantidas** (BLK, ameaça, crítico, gerenciado, UEFI Locked, Defender, HvciLocked, EXP-01, `NetworkMutationPolicy`); **numeração exata das etapas 20–25 não confirmada; ids `NET-xx`/`EXP-xx`; não renomeado.**
- **Stress**: `StabilityTestEngine`, `GpuStressPolicy`, `GpuBurnShader`, `WindowsDiskBenchmarkService`, PresentMon; **não altera; cancelável; limite térmico; watchdog; não inventa; não validado em hardware real.** `dotnet test`.

## Privacidade / idiomas / desinstalação / honestidade
Local; **sem cobrança/telemetria**; `%LocalAppData%`/`%ProgramData%\ProjectThalita`; idiomas; **desinstalação in-app + `unins000.exe`, dados preservados; [UNINSTALL.md](UNINSTALL.md).** **Limitações honestas:** **não validado em runtime/VM/hardware real**; prints/`.rar` não lidos; `[lido]/[inferido]`; "indisponível"≠0; sem FPS; não inventa. `[print]`
