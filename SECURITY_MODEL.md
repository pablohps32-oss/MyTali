# Modelo de segurança — My Tali

## Diário privilegiado, migração legada e sanitização — 22/11/2026

O Broker mantém diário, chave HMAC e manifestos em `%ProgramData%\ProjectThalita`. Na inicialização, ele protege e confere a DACL de SYSTEM e Administrators nas pastas de segurança existentes e nos arquivos de diário/chave/manifesto cobertos; reparse points no caminho protegido são recusados. A chave continua protegida por DPAPI `LocalMachine`. Usuários sem elevação não recebem uma API direta para ler a chave. A aplicação real do owner/DACL e a leitura DPAPI com UAC ainda não foram validadas porque o teste Integration de ACL foi ignorado sem processo elevado.

Diários legados encontrados em `%LocalAppData%\ProjectThalita\sessions` são copiados para `legacy-journals` sob a raiz protegida, com atributo read-only e aviso. A cópia não é autenticada pela nova chave e não pode autorizar uma reversão. Os originais nunca são apagados. O Broker mantém validadores por tipo e alvo antes do rollback; um HMAC válido por si só não transforma um destino fora da allowlist em operação permitida.

`LogSanitizer` é aplicado ao histórico local, campos humanos do diário, relatório de sistema e pacote de suporte; remove dados de usuário/máquina, SIDs, e-mails, caminhos, endereços e GUIDs. Campos estruturados estritamente necessários à recuperação, como caminho original da quarentena, permanecem no diário protegido e não são incluídos no pacote de suporte. O exportador é acionado manualmente, mostra prévia com confirmação padrão “Não” e não envia dados pela rede.

A classificação de SFC usa o código de saída e o texto reconhecido; se o texto disser “sem violações” e o trecho novo do `CBS.log` indicar falha de reparo, o resultado é inconclusivo. O trecho é limitado a 2 MiB e a execução real de SFC/CBS não foi repetida nesta rodada. Testes MTP da implementação: 465 total, 463 aprovados, 0 falhas e 2 ignorados por permissão. Evidência em `evidence/phase1/ledger-sanitizer-tests-final.trx` e `ledger-sanitizer-build-final.log`.

## Política de configuração de rede — 22/11/2026

O Broker rejeita novas escritas de rede nos itens NET-01/02/03/05/06/07 e nos reparos legados L01/L02. Isso cobre alterações de EEE, RSS, autotuning TCP, consulta NCSI, moderação de interrupções, RSC e a chave de compatibilidade IPv6. `NET-04` consulta MTU somente para diagnóstico. A política existe no catálogo e é reforçada no Broker antes do despacho real.

Os caminhos autenticados de reversão não foram removidos: se houver uma intenção anterior válida no diário, o Broker ainda pode restaurar o estado original para recuperação. Nenhuma alteração de rede foi executada durante a implementação. Build Release: 0 erros e 16 avisos NU1900/NU1905. Suíte MTP direta: 430 casos, 429 aprovados, 0 falhas e 1 integração ignorada por acesso negado ao provedor Defender (`evidence/phase1/network-policy-tests.xml`). Aplicação/reversão em Windows real permanece não validada.

## Atualização de endurecimento parcial — 22/11/2026

UI e Broker solicitam `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_DEFAULT_DIRS)` no começo da inicialização. A verificação rápida do Defender usa `MSFT_MpScan.Start` com parâmetros fixos. A UI e o Broker verificam caminho/ACL/hash/WinVerifyTrust antes da elevação e o Broker valida o próprio binário e o cliente do pipe. Sem thumbprint/certificado de release, DEV bloqueia a elevação. O teste de integração Defender foi ignorado por permissão; nenhuma varredura foi iniciada.

O IPC usa prefixo de tamanho, request até 64 KiB, resposta até 1 MiB, uma conexão simultânea e timeouts de 10 segundos; parser rejeita JSON/propriedades/enums inválidos antes do dispatch. Dois testes de fuzz em pipe nomeado real passaram sem iniciar o Broker elevado. Isso não valida UAC, instalação em Program Files, assinatura de titular, mutação privilegiada ou VM; os gates manuais de segurança permanecem falsos.

## Evidência de higiene do payload — 22/11/2026

A UI e o Broker foram publicados em uma pasta nova, com saída autocontida `win-x64`, PDBs desativados e a poda limitada ao diretório `dist` recém-criado. A saída medida ficou em 295 arquivos/169.087.515 bytes, contra 188.088.973 bytes na pasta de referência anterior (redução observada de 19.001.458 bytes). Não foram encontrados arquivos PDB, `Mono.Posix.NETStandard.dll`, `MonoPosixHelper.dll`, `libMonoPosixHelper.dll` ou `msquic.dll`; o Broker deps não contém LibreHardwareMonitor, HidSharp, DiskInfoToolkit ou RAMSPDToolkit. A pasta de referência não foi alterada.

Limite importante: `MyTali.deps.json` ainda declara `Mono.Posix.NETStandard` transitivamente, embora a DLL e auxiliares tenham sido removidos do payload. O app não foi iniciado a partir dessa publicação nesta validação; sensor e inicialização podem falhar se houver resolução dessa dependência. A poda só é candidata até um smoke do runtime na máquina/VM.

Os manifestos declaram PerMonitorV2 na UI, `longPathAware` nos dois executáveis e mantêm as fronteiras `asInvoker`/`requireAdministrator`. Os testes XML dos manifestos passam; isso não equivale a validação visual em escala 100–200%.

Build Release: sucesso, 0 erros e 10 avisos NU1900/NU1905, sem dados de vulnerabilidade NuGet acessíveis. Suíte MTP executada diretamente após corrigir o seletor XML do teste: 419/419 aprovados. A auditoria NuGet não recebeu dados; o gate de vulnerabilidades permanece falso. UAC/Broker, VM, assinatura e matriz de instalação continuam não validados.

## Fronteira de dependências do Broker — 22/11/2026

O coletor LibreHardwareMonitor agora é compilado no executável da interface; `Thalita.WindowsIntegration` e `Thalita.Broker` não o carregam. O pacote da interface continua incluindo os componentes necessários para sensores, com os avisos de terceiros preservados. O teste `BrokerDependencyBoundaryTests` examina o `Thalita.Broker.deps.json` e falha se encontrar `LibreHardwareMonitorLib`, `DiskInfoToolkit`, `HidSharp`, `Mono.Posix.NETStandard`, `RAMSPDToolkit-NDD` ou `System.IO.Ports`. O script de build aplica a mesma regra diretamente ao deps.json publicado antes de gerar o manifesto. A execução candidata de 22/11 confirmou zero ocorrências.

Esta verificação reduz a superfície de bibliotecas do processo elevado; ela não substitui revisão de ACL, autenticação do cliente IPC, fuzzing em pipe real, execução com UAC ou validação em VM. Esses gates continuam pendentes e não são declarados aprovados.

## Instalador candidato DEV — 22/11/2026

- `-ReleaseCandidate` compila um artefato separado com o nome padrão `MyTali_Setup_RC.exe`; o parâmetro opcional `-InstallerOutputBaseFilename` permite nome exclusivo que começa com `MyTali_Setup_RC_`, preservando candidatos anteriores. O instalador exibe “CANDIDATO DEV — SEM ASSINATURA / NÃO VALIDADO” e não copia nada para `dist/release`. O fluxo final `-PackageRelease` continua exigindo todos os gates, certificado válido com chave privada e carimbo de tempo.
- O instalador preserva o AppId legado e o caminho `ProjectThalita` para compatibilidade, instala em modo administrativo sob `{autopf}`, restringe a Windows 11 x64 (`x64os`) e usa o mecanismo de fechamento de aplicativos do Inno Setup. A autorização UAC é solicitada pelo instalador; nenhuma execução do instalador foi feita nesta rodada.
- PDBs são excluídos da instalação e `DebugType=none`/`DebugSymbols=false` são usados para publicar RC/release. A cópia de desenvolvimento separada pode conter símbolos, mas não é o conteúdo instalado pelo RC.
- O relatório JSON do RC só marca `AutomatedTests=true` quando a suíte termina com código zero e há log salvo. UI completa, Broker/UAC, instalação/upgrade/desinstalação, Authenticode, baseline de desempenho, compatibilidade ampla e revisão de pesquisa permanecem `false` até serem verificados.
- A tentativa de publicação `-PackageRelease` com esse relatório foi negada antes de build/empacotamento, porque sete gates manuais estavam `false`. `dist/release` não existia antes e continuou ausente depois.
- O candidato compilado nesta rodada não tem Authenticode (`NotSigned`). O manifesto SHA-256 e o hash do instalador verificam identidade dos bytes somente quando comparados a uma fonte confiável; não provam quem publicou o software.
- A janela `MyTali.exe` foi aberta sem elevar e permaneceu responsiva por 22 s; essa amostra não valida o Broker nem alterações privilegiadas. O teste de instalação real e o certificado do titular continuam pendentes.

## Inventário de USB e estado já aplicado — 21/11/2026

- A coleta da suspensão seletiva USB usa `PowerGetActiveScheme`/`PowerReadACValueIndex` somente para leitura e registra o índice AC como 0, 1 ou indisponível. Esse dado ajuda o catálogo, mas não autoriza operação privilegiada.
- USB-01 deixa de aparecer como necessário quando a coleta confirmou índice 0; se a leitura faltar, o catálogo declara o estado indisponível e o Broker volta a consultar o plano ativo antes de qualquer confirmação ou alteração. Índices inesperados continuam sem ser interpretados como sucesso.
- A coleta em inventário não altera plano, ponto de restauração, serviço ou registro. Teste de integração Windows validou leitura somente informativa; mudança e reversão permanecem sem validação nova.

## Limites de espera e resultado incerto do Broker

- Consultas/conexões WMI do serviço de pontos de restauração têm prazo de 15 s; a chamada de criação tem prazo de 60 s. Esses limites evitam aguardar indefinidamente o provedor, mas não provam que o Windows concluiu ou cancelou uma solicitação já enviada.
- A UI espera uma resposta por prazo definido para cada tipo de comando (4 min para ações comuns; prazos maiores para manutenção demorada). Ao expirar, não repete a solicitação e bloqueia novos comandos reais nessa instância, orientando conferir o Windows e o histórico antes de reabrir.
- A confirmação elevada expira em 60 s com decisão negativa. Uma confirmação ausente nunca permite a operação.
- USB-01 verifica o valor AC no esquema ativo antes do fluxo de ponto de restauração. Valor já desligado retorna sem mutação; valores desconhecidos falham de forma fechada. O Broker lê novamente antes da gravação para detectar mudanças concorrentes.
- Compilação e testes automatizados passaram, mas a nova janela de execução, os prazos WMI no sistema real e a mutação/reversão USB permanecem **NÃO VALIDADOS**. Na tentativa de campo anterior, não houve aviso visível e a UI continuou ocupada; o resultado dessa tentativa é incerto.

## Operação do plano de energia USB

- USB-01 é uma operação tipada e allowlisted no Broker. Leitura/gravação usam as APIs do Windows em `PowrProf.dll` para o GUID do esquema ativo e para o GUID específico da suspensão seletiva USB; não executam comandos ou argumentos fornecidos pela UI.
- O Broker lê e registra o estado original, grava somente índices `0` ou `1`, relê o estado e usa o fluxo normal de diário/reversão. Falha de consulta ou verificação interrompe o fluxo, sem declarar sucesso.
- A mudança remove dependência da saída textual localizada de `powercfg`. Ela não contorna o consentimento do usuário, o ponto de restauração/aviso previsto, nem as validações do Broker.
- Teste automatizado e compilação passaram; **a mutação e a reversão USB pela nova build ainda NÃO foram validadas em runtime Windows elevado** até a autorização UAC da instância `livefield-r2` ser confirmada.

## Correções após observação no PC — 21/11/2026

- A falha do Broker que citava `System.Security.Cryptography.ProtectedData` foi tratada explicitando a dependência na UI e no Broker. O empacotador verifica o manifesto e a presença da DLL antes de continuar. A pasta de build combinada passou nessa verificação; ainda não houve inicialização elevada do Broker a partir dela.
- A listagem de reversões valida o conteúdo exato que depois interpreta, sem reler o arquivo entre verificação e uso. Diário ausente é mostrado como sessão sem operações reversíveis. Isso não permite reversão sem diário autenticado nem muda allowlists.
- Leituras de CPU zero contraditórias com carga ficam indisponíveis para exibição e para consumidores de telemetria; `ReportedValue` conserva o valor bruto para diagnóstico. Nenhuma estimativa substitui a leitura ausente.
- O texto da bandeja pode receber amostras da janela visível e continua em leitura local. A atualização visual ainda depende de validação no Windows com a nova build.
- A indicação de proteção/Defender fica separada da classificação DISM/SFC. Saídas desconhecidas continuam inconclusivas; não se infere integridade nem se inicia reparo.
- A suíte automatizada passou (361 testes; 0 falhas/erros). **Não validado:** UAC, pipe real com a nova build, rollback em ProgramData, VM, instalação e Authenticode. Esta rodada não aplicou alterações no Windows.

## Rodada adicional de teste local — 21/11/2026

- A janela indicou “Aplicação real · Broker autorizado nesta janela”. Foram executadas consultas somente de leitura, incluindo sensores, inventário de armazenamento, lista de quarentena, coleta de RAM e um teste curto confirmado pelo proprietário (ICMP ao gateway e 1.1.1.1; DNS para www.microsoft.com). Nenhum arquivo ou configuração do Windows foi alterado.
- A verificação “arquivos do Windows (sem reparos)” retornou a UI ao estado “Pronto”. O resultado DISM/SFC é mantido em “Mais detalhes do sistema”, seção que não foi expandida durante a rodada; portanto, a saída não foi visualmente confirmada e não atesta integridade. A UI foi ajustada para exibir o resumo após uma nova verificação.
- O selo de sessão não comprova identidade Authenticode nem protege a pasta do binário. A instância usada é uma build DEV em diretório gravável pelo usuário e sem assinatura; nenhuma operação de mutação foi executada nela. A autorização prévia do proprietário não remove esse risco estrutural.
- O teste de rede enviou apenas cinco consultas ICMP por destino e uma consulta DNS; não enviou arquivos. Medições e identificadores locais não foram exportados.
- A suíte posterior às correções do catálogo passou com 361 testes e a UI Release compilou com 0 avisos/0 erros. VM, Authenticode, instalador, mutations/rollback reais e validação visual da build nova continuam **NÃO VALIDADOS**.
- O tooltip da bandeja agora usa o coletor de hardware compartilhado com as telas, com uma trava para não iniciar leituras concorrentes e sem qualquer operação elevada. A build compilou; o funcionamento visual da nova versão ainda aguarda reabertura e inspeção.

## Evidência em Aplicação real e qualidade da telemetria — 21/11/2026

- Na sessão autorizada pelo proprietário, a verificação consultiva reportou severidade Normal, Defender ativo, proteção em tempo real ativa e nenhuma ameaça. A tela de armazenamento recebeu temperaturas atuais de 2/2 unidades via Broker: Ember NVMe 47–48 °C por Storage IOCTL e WDC WD10EZEX SATA/HDD 34 °C via SMART ATA. “Normal” é apenas o estado informado pelo Windows, não garantia de saúde.
- SMART/Health NVMe permaneceu indisponível e a leitura do HDD apresentou 0 atributos ATA detalhados. O sensor LHM reportou 0 °C para Tctl/Tdie, 0 W no pacote e 0 MHz em clocks efetivos ao mesmo tempo em que indicava CPU ativa (8,33% na amostra). O NVMe LHM reportou 0% de reserva e 0% de limite de reserva. Esses zeros são dados literais do provedor e ainda não foram comparados com ferramenta independente.
- A nova política de qualidade adiciona avisos somente quando detecta contradições entre leituras; mantém os valores e horários originais. A combinação de 0% de reserva e 0% de limite não basta para classificar o estado: deve ser comparada com o log SMART/Health completo do fabricante, que não foi lido nessa sessão.
- A documentação Microsoft define `AvailableSpare` como porcentagem normalizada da capacidade de reserva restante e `AvailableSpareThreshold` como seu limite; o bit de aviso indica se a reserva caiu abaixo desse limite. Como o My Tali recebeu ambos como 0% apenas pelo LHM e não leu o log completo, o app não calcula o bit de alerta a partir desses dados ([NVME_HEALTH_INFO_LOG](https://learn.microsoft.com/en-us/windows/win32/api/nvme/ns-nvme-nvme_health_info_log)).
- Build Release da UI/testes e suíte .NET 10.0.404: 0 avisos/erros; 360 testes aprovados. Inspeção visual da mensagem de cautela na nova build permanece **NÃO VALIDADA**.
- Nenhuma otimização, exclusão, reparo, stress ou reversão real foi efetuado nesta sessão. A cópia local do Broker continua sem gate completo de diretório/ACL/hash/Authenticode; o estado “autorizado nesta janela” não elimina essa limitação nem valida a segurança do canal para mutações.

## Leitura de volumes e temperatura — 20/11/2026

- O fallback de volume usa apenas `System.IO.DriveInfo` para nome, tipo, capacidade e espaço livre; não tenta alterar unidades nem associa um volume a um disco físico sem identificação confirmada.
- A leitura `IOCTL_STORAGE_QUERY_PROPERTY` agora abre o dispositivo com `dwDesiredAccess=0`, não solicita `GENERIC_READ` nem escrita. Esse modo não contorna ACLs; uma recusa continua sendo exibida como indisponível.
- Teste de integração leu 2 volumes via fallback, mas não enumerou discos físicos: WMI/CIM retornou `UnauthorizedAccessException` e o handle dos dois `PhysicalDrive` recebeu Win32 5. Nenhum valor de temperatura foi presumido. Este resultado descreve o ambiente desta execução, não certifica o comportamento fora dele.
- A build e 323 testes passaram; consulta física real em Windows sem restrição, visualização da nova tela e coleta de temperatura permanecem **NÃO VALIDADAS**.

## Operações do Broker sem shell — 20/11/2026

- As rotas de rede NET-01/02/06/07 usam os provedores CIM do NetAdapter para RSC/RSS e propriedades avançadas permitidas, sem invocar PowerShell. A seleção da interface ocorre por comparação exata dos objetos enumerados; entrada da UI não é interpolada em uma consulta WQL nem em linha de comando. Somente propriedades e valores pré-permitidos são aceitos.
- PRI-04 acessa somente as tarefas opcionais `Consolidator`, `KernelCeipTask` e `UsbCeip` via COM Task Scheduler; outras tarefas são recusadas. O Broker trata falha de acesso como operação recusada sem mudança.
- Testes automatizados de validação da entrada e allowlist passaram dentro da suíte de 321 testes. **NÃO VALIDADO:** teste de leitura no Task Scheduler retornou `E_ACCESSDENIED`; CIM, escrita, pós-verificação e reversão real não foram executados nesta conta.
- Esta alteração remove a dependência do shell nas rotas indicadas; ela não autentica o Broker nem torna seguro elevar uma cópia local não assinada/gravável. O gate de diretório protegido, ACL e Authenticode continua pendente e nenhuma operação privilegiada foi iniciada.

## Amostragem de sensores em segundo plano — 20/11/2026

- A consulta periódica ao vivo de temperatura de armazenamento é somente leitura e só roda enquanto a página de armazenamento está ativa; o inventário inicial também coleta os dados que o Windows disponibiliza. As fontes dependentes de driver podem não fornecer valor em todos os dispositivos. O código valida a faixa numérica e mostra “Indisponível” quando nenhuma fonte atual responde.
- Minimizar ou ocultar a janela interrompe o temporizador e libera o coletor de sensores; restaurar a janela reativa o monitoramento. Isso reduz trabalho em segundo plano, mas ainda depende de validação visual e de consumo em uma sessão longa no hardware do usuário.
- Essas leituras não enviam dados à rede e não alteram discos, configurações ou permissões.
- No PC testado, a conta normal recebe acesso negado ao `MSFT_StorageReliabilityCounter` e Win32 5 para abrir `PhysicalDrive`; a LibreHardwareMonitor retornou 92 leituras válidas de componentes (CPU 37, GPU NVIDIA 42, memória 6, armazenamento 7), mas apenas limites NVMe, sem temperatura atual. A leitura atual permanece indisponível sem uma fonte do driver que funcione na sessão normal.
- O Broker de build foi verificado localmente como `NotSigned`, e o diretório está sob o usuário `PABLO\pblgo` com `FullControl`. Portanto, não foi executado com UAC. O modo de teste continua sem autorização para operações privilegiadas por essa cópia.

## Identidade e escopo

- Produto: **My Tali**.
- Criador e titular: **Pablo H. P. Silva**, que usa o codinome **Sable**.
- **Thalita Azevedo d M** é a inspiração pessoal do projeto, não coautora do código.
- Interface e coleta deste módulo são locais; não enviam inventário para a internet.

## Fronteiras atuais

- A interface WPF inicia como `asInvoker` e deve abrir em Simulação. O Broker separado eleva por UAC quando uma operação protegida pede isso.
- **Limitação crítica do build DEV atual:** `BrokerClient.StartBrokerSessionAsync` ainda não exige diretório protegido em Program Files, ACL sem gravação por usuários comuns, hash esperado ou Authenticode/publisher válido antes de abrir UAC. O canal verifica PID, sessão, SID e caminho, mas isso não autentica a origem do binário. Não autorizar alterações reais por uma build local/portátil até esse gate ser implementado e a build instalada/assinada corretamente.
- **Teste de campo em 21/11/2026:** após o proprietário desligar a Simulação, a UI exibiu Broker autorizado nesta janela e executou a checagem prévia, cujo resultado para DISM/SFC foi inconclusivo. A primeira sessão saiu da enumeração durante a navegação; uma segunda build corrigida foi reaberta e também mostrou Broker autorizado depois da troca manual, sem que uma otimização fosse confirmada. Esse resultado funcional não corrige nem invalida a limitação de autenticação descrita acima; uma build unsigned em pasta gravável continua inadequada para testes de mutação do Windows.
- **Rede/Broker — execução real pendente:** as chamadas PowerShell das rotas NET-01/02/06/07 e PRI-04 foram substituídas por APIs CIM/COM tipadas e restritas, cobertas por testes de validação. Acesso de leitura ao Task Scheduler foi negado nesta conta; nenhuma consulta de alteração/reversão de rede foi realizada. Não considerar essas operações validadas em runtime até teste em instalação protegida e autorizada.
- O Broker aceita comandos tipados e IDs previstos, valida preflight/consentimento e registra ações reversíveis no diário local. A interface não deve construir ou executar comandos arbitrários.
- A janela principal processa apenas eventos padrão `WM_DEVICECHANGE` de árvore PnP, chegada e remoção; agrupa eventos próximos e inicia uma nova coleta local em segundo plano. Não altera dispositivos, instala drivers, faz polling nem envia dados. A atualização automática depende de o Windows emitir um desses eventos; o botão Recoletar permanece disponível ([documentação Microsoft](https://learn.microsoft.com/en-us/windows/win32/devio/detecting-media-insertion-or-removal)).
- Coleta de armazenamento nesta versão é somente leitura via WMI/Windows Storage Management Provider. Para SSDs NVMe associados sem ambiguidade, a integração abre `PhysicalDriveN` para leitura e usa `IOCTL_STORAGE_QUERY_PROPERTY` com `StorageDeviceProtocolSpecificProperty` para consultar exclusivamente o log SMART/Health padrão. Não envia comandos de gravação nem altera discos, partições, registro ou serviços.
- A telemetria extra de armazenamento usa exclusivamente `IOCTL_STORAGE_QUERY_PROPERTY` para `StorageDeviceTemperatureProperty` e `IOCTL_STORAGE_PREDICT_FAILURE`; o handle é aberto sem acesso de gravação. Os resultados só são vinculados quando o identificador físico é único. A previsão é o sinal fornecido pelo dispositivo/provider, não uma certificação de saúde nem substituto de backup; dispositivos sem suporte ou respostas inválidas permanecem indisponíveis.
- `UniqueId` de armazenamento é usado em memória para associar objetos do provedor e não é salvo como parte do snapshot público. Identificadores de hardware não são necessários para cálculos de ocupação.
- O diagnóstico rápido de rede é iniciado somente após confirmação, envia apenas cinco pequenos pings ao gateway e cinco a `1.1.1.1`, além de uma consulta DNS por meio da configuração do Windows. Ele pode ser cancelado e não gera transferências de arquivos; endereços e nomes do adaptador não são adicionados ao histórico. O teste não mede tráfego sob carga.
- O cartão de uso ao vivo consulta contadores locais do Windows para CPU global e RAM física em intervalos de um segundo. A coleta roda fora da thread visual, não altera configurações e não envia dados.
- A tela opcional de sensores usa LibreHardwareMonitorLib 0.9.7-pre785 somente enquanto ela está aberta. A coleta ocorre em segundo plano e normaliza apenas nome/tipo do componente, nome/tipo do sensor, valor, faixa reportada, unidade conhecida, origem e horário. Nada é enviado ou persistido automaticamente; o gráfico guarda até 60 amostras na memória da sessão.
- Falhas de leitura são isoladas por componente/sensor. Um dispositivo com exceção não descarta os sensores válidos dos demais e a próxima amostra tenta coletar novamente; valores falhos não são tratados como zero ou como estado saudável.
- Um provedor pode concluir uma chamada com valor literal zero sem lançar erro. A política de qualidade detecta apenas alguns conflitos simultâneos conhecidos (por exemplo, CPU ativa com temperatura/potência do pacote em zero, ou Available Spare e seu limite ambos em zero), preserva o valor bruto e mostra um aviso para confirmação. A heurística não substitui a especificação do fabricante e ainda depende de validação cruzada em hardware adicional.
- A coleta de sensores não usa o Broker, não eleva o processo, não instala drivers e não habilita recursos do Windows. O pacote selecionado não inclui o driver WinRing0 nem o instalador do PawnIO. Alguns sensores podem exigir permissões administrativas ou um driver PawnIO instalado separadamente; nesse caso, os valores podem ficar indisponíveis. Não instruir o usuário a desativar o Defender ou ignorar bloqueios de drivers vulneráveis.
- LibreHardwareMonitorLib é uma dependência prévia (0.9.7-pre785, commit `9e2d677cefff5c614ecc38da88fbc447eb478e2a`, MPL-2.0). A compatibilidade e a segurança do caminho de leitura precisam ser reavaliadas quando a biblioteca mudar; a primeira validação precisa incluir auditoria do pacote publicado e de dependências.
- O teste CPU/RAM fica no processo normal do My Tali, sem Broker, elevação ou mudanças do Windows. Ele exige temperatura atual do processador, interrompe no limite ou perda do sensor e pode ser cancelado. O teste de RAM só grava/confronta buffers próprios, calcula o alvo a partir da memória livre e mantém reserva de pelo menos 20% da memória física ou 2 GiB. A reserva é conferida durante o ensaio. Ainda não houve execução de estresse em hardware físico; a lógica e os limites têm testes automatizados, não certificação térmica ou de estabilidade.
- Relatórios offline reutilizam até 100 capturas PresentMon salvas localmente e incluem contexto resumido apenas quando houve captura pelo app. A anonimização padrão omite nomes de processos e de itens de inicialização, substitui GPUs do contexto por rótulos genéricos e sanitiza IDs conhecidos quando aparecem dentro de campos descritivos de hardware/configuração. Campos opcionais ausentes permanecem `null`; o usuário precisa desligar a anonimização explicitamente para expor nomes de processo/inicialização. Comandos e caminhos locais de inicialização nunca são exportados. A cobertura é testada na serialização, mas o relatório exportado ainda precisa de revisão antes de compartilhar dados reais.
- A sobreposição passiva é uma janela local transparente, sem elevação, injeção no processo selecionado ou envio de entrada. Só segue a janela escolhida enquanto ela está em primeiro plano e se oculta fora desse estado. A coleta exibida limita-se a CPU global e RAM reportadas pelo Windows; FPS/frametime continuam indisponíveis no overlay. O comportamento visual precisa de validação em jogo/monitores reais.
- O gerenciador de inicialização altera `HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run` e arquivos suportados apenas na pasta Inicializar da conta atual, sempre após confirmação. Valores do Registro ficam em backup reversível com nome/dados/tipo; arquivos são movidos para `%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\\My Tali Startup Backup` no mesmo volume, com manifesto local e conferência SHA-256. Antes de desativar, o conteúdo precisa coincidir com a leitura da lista; ao restaurar, o SHA-256 deve conferir e o destino precisa estar vazio. Links redirecionados, cópias alteradas, conflitos, entradas não textuais e itens conhecidos de segurança são bloqueados. A pasta Inicializar compartilhada é somente leitura. Esses backups locais não são pontos de restauração do Windows nem manifestos autenticados. Serviços e tarefas agendadas não são gerenciados por essa tela.
- Dados ausentes, desconhecidos, conflitantes ou não interpretáveis são apresentados como indisponíveis. Ausência de alerta não equivale a garantia de saúde.
- O consultor local processa a pergunta e as evidências do computador nesta máquina. Pode consultar snapshot de sensores, inventário/estado de disco e a análise PresentMon recente quando disponíveis; não executa comandos nem envia dados. Se a fonte estiver ausente ou insuficiente, deve expor essa limitação e classificar o diagnóstico como inconclusivo, sem inventar métricas.
- A mensagem `Healthy` é um estado reportado pelo provider; não substitui SMART do fabricante, cópias de segurança ou inspeção física.

## Ponto de restauração e contingência

- Antes de mudar configuração do Windows, o Broker tenta criar e confirmar um ponto de restauração; quando a sessão já tem um ponto autenticado no diário, confere que ele ainda existe antes de reutilizá-lo. O gate também se aplica à reversão de ações registradas que alteram Registro, serviços, tarefas, rede, energia, USB, TRIM ou atalhos de acessibilidade. `NET-04` é diagnóstico somente leitura.
- Se o Windows negar a criação/verificação, o Broker apresenta uma decisão única por sessão administrativa. A escolha Sim permite que ajustes de catálogo com rota válida, serviços/tarefas, reparos e reversões suportadas continuem sem um ponto; Não cancela essas ações até o Broker fechar. Essa decisão não remove confirmações individuais, preflight, validação de alvo, pós-verificação nem as verificações de conflito da reversão. Cada operação aprovada sem ponto fica registrada separadamente no diário HMAC. Se não for possível gravar esse registro, a ação é cancelada.
- A escolha não garante que a recuperação do Windows seja possível. O diário cobre apenas mudanças que possuem estado anterior e reversão verificável; não substitui uma cópia de segurança e pode não ajudar se o Windows deixar de iniciar. A autorização do ponto não contorna bloqueios de segurança, de hardware ou de integridade.
- Mover arquivos para quarentena usa seu WAL/hash e recuperação próprios. Excluir permanentemente arquivos da quarentena é irreversível; o System Restore não deve ser apresentado como proteção desses arquivos. A aplicação não cria um ponto para alegar proteção sobre exclusões de arquivo.
- Esta política foi coberta por 27 testes direcionados e pela suíte completa (275/275 aprovados em 20/11/2026); a solução Release compilou com SDK 10.0.404, sem avisos/erros. Os testes incluem decisão única, roteamento de todos os IDs e classes de reversão, mas não simulam o provedor System Restore. A criação real de pontos, o limite diário do Windows e as ações elevadas ainda precisam de teste em Windows/VM.

## Limitações de saúde dos discos

Além das interfaces de armazenamento do Windows, a tela pode fazer uma leitura pontual dos sensores de armazenamento da LibreHardwareMonitor em segundo plano. A leitura é somente consultiva, não eleva o processo nem altera o disco, e só é associada quando o nome do modelo corresponde sem ambiguidade. Sensores duplicados, modelos genéricos, unidade desconhecida, valor fora da faixa aceita e sensores que descrevem apenas limites de aviso/críticos não são tratados como temperatura atual. No ensaio local, o SSD Ember informou apenas os limites 70 °C (aviso) e 75 °C (crítico), sem uma leitura atual; por isso o valor permanece indisponível. A consulta nativa usa `StorageDeviceTemperatureProperty` por `IOCTL_STORAGE_QUERY_PROPERTY`; a Microsoft documenta a leitura de temperatura NVMe em [Working with NVMe drives](https://learn.microsoft.com/en-us/windows/win32/fileio/working-with-nvme-devices) e a estrutura [`STORAGE_TEMPERATURE_DATA_DESCRIPTOR`](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ns-winioctl-storage_temperature_data_descriptor). Falhas agora preservam a classe/código Win32 nos detalhes, sem converter erro em temperatura estimada.

`MSFT_StorageReliabilityCounter` depende do dispositivo, controlador e driver. Em NVMe com associação inequívoca, o app consulta a página padrão SMART/Health de 512 bytes e mostra os campos interpretáveis. Em ATA/SATA, consulta apenas SMART READ DATA e SMART READ THRESHOLDS via `IOCTL_ATA_PASS_THROUGH`; não envia comandos ATA de escrita ou autoteste. A solicitação exige acesso de leitura/escrita ao handle do dispositivo segundo a interface Windows, embora o payload contenha somente comandos de leitura. O vínculo ao número `PhysicalDrive` só é usado quando `MSFT_Disk.UniqueId` tem correspondência única com `MSFT_PhysicalDisk.UniqueId`. O setor deve ter 512 bytes, checksum válido, atributos sem IDs duplicados e limites válidos; qualquer resposta malformada ou suporte/permissão ausente resulta em indisponível. Valores raw e os valores normalizados que o próprio dispositivo reporta são preservados, mas não se presume que IDs, temperatura, setores realocados ou contadores tenham semântica idêntica entre fabricantes. Um limite SMART informado excedido é um alerta do dispositivo, não garantia de falha; um limite não excedido não certifica saúde. A cobertura ainda precisa ser conferida em discos SATA/HDD físicos, bridges USB e controladores variados.

Avisos derivados são heurísticas explicadas na tela: latência máxima acima de 10.000 ms é aviso com base no limite documentado pela Microsoft; erros não corrigidos e desgaste informado de 100% ou mais são críticos; 80–99% é aviso de proximidade do limite. Contadores corrigidos são informativos e não provam falha ativa. Nenhuma dessas regras diagnostica o disco por conta própria.

## Integridade, autoria e distribuição

- `SHA256_MANIFEST.txt` detecta divergências em relação a uma cópia confiável, mas não autentica quem criou o pacote.
- Não há assinatura Authenticode válida nesta build, certificado privado do titular ou atualização autenticada. Nenhum executável deve ser declarado assinado.
- Ofuscação seletiva, assinatura de manifesto e validação de atualização ainda não foram implantadas. O aplicativo não possui licenciamento de acesso por pagamento.
- Nenhuma proteção local impede engenharia reversa; a meta é proteger a cadeia de distribuição e deixar a autoria clara, não prometer impossibilidade de cópia.
- Não são usados rootkits, injeção em jogos, desativação de antivírus ou técnicas que reduzam as proteções do Windows.

## Cobrança e conectividade externa

O código ativo não contém conta comercial, serviço de cobrança, integração com gateway, checkout, verificação de assinatura de acesso nem ativação por pagamento. O aplicativo não consulta um servidor para liberar suas funções locais. A assinatura Authenticode, quando houver certificado legítimo do titular, serve para identificar a origem dos binários e não controla acesso ou cobrança.

## Validação pendente

### Evidência de execução real — 21/11/2026

Na sessão de teste autorizada, a UI permaneceu aberta em Aplicação real, mas a pasta executada não continha `System.Security.Cryptography.ProtectedData.dll`, dependência declarada pelo `Thalita.Broker.deps.json`. O Broker recusou a ação TCP antes de registrar sucesso; o estado da configuração não foi relido após a tentativa. Nenhuma conclusão de aplicação ou reversão pode ser atribuída a esse teste. Não repetir mutações com essa pasta. O script de publicação possui uma verificação explícita da DLL e do manifesto; a publicação atual ainda precisa ser executada e conferida integralmente antes de validar o Broker.

O teste Direct3D 11 parou com `InvalidOperationException` antes de renderizar quadros. O caminho de falha preservou a capacidade de parar o ensaio, mas a mensagem/causa específica ainda não foi diagnosticada. A CPU não forneceu temperatura confiável, então o teste CPU/RAM não foi executado. O teste de campo e a autorização UAC não substituem validação em VM, confirmação pós-condição ou rollback real.

Depois dessa coleta, o catálogo NET-03 foi endurecido para só oferecer o ajuste quando o nível atual retornado pertence à lista reconhecida pelo Broker. Se a leitura estiver vazia ou desconhecida, a ação fica indisponível; nenhuma reversão é inferida a partir de um valor desconhecido. Os testes cobrem os casos ausentes/desconhecidos e um nível válido. O pacote DEV publicado passou pela checagem de dependência DPAPI e manifesto, mas a autorização e execução do Broker nesse pacote permanecem pendentes.

### Monitoramento de armazenamento em segundo plano

Ao manter aberta a aba Armazenamento, a UI reutiliza o único `LibreHardwareSensorCollector` e lê LHM a cada segundo. O leitor Windows Storage/SMART tenta uma nova amostra a cada dois segundos somente para discos associados por `UniqueId` inequívoco. Fechar ou minimizar oculta a janela na bandeja, para o timer e descarta o coletor; reabrir recria-o. Essa mudança foi compilada, mas ainda não foi observada visualmente nesta sessão. O leitor SMART ATA envia READ DATA (data-in), embora o IOCTL exija abrir o handle com acesso de leitura/escrita; o comando não grava configuração no disco. A temperatura do atributo ATA 194 só é exibida para o perfil WDC/Western Digital implementado; outros fabricantes e layouts sem validação ficam indisponíveis.

O comando `ReadStorageTelemetry` é uma consulta tipada sem identificadores ou caminhos fornecidos pela UI. Ele só é chamado quando o processo da interface já tem uma sessão do Broker autenticada; a consulta não cria sessão UAC, não altera configuração e não exige ponto de restauração. A UI continua usando fontes sem elevação se o Broker estiver ausente ou falhar. O código compilou e os testes de validação do payload passaram; acesso elevado ao disco, resposta IPC, temperatura física e taxa de atualização ainda não foram validados em runtime.

Na validação de 20/11/2026, a nova build coletou o inventário real após isolar uma leitura negada de Registro. A tela confirmou temperatura atual indisponível no Ember NVMe (somente limites de 70/75 °C) e acesso negado Win32 5 à leitura ATA do WDC HDD. Os Termos `3.0.0-r4` apareceram aceitos na nova instância. Nenhuma mutação ou comando do Broker foi executado: o executável de teste está unsigned e numa pasta gravável fora de Program Files, por isso não foi solicitada elevação. A captura visual/DPI continua pendente.

Na sessão real de 21/11/2026 às 16:06, o usuário autorizou o Broker da instância já aberta. USB-01 consultou o valor AC e respondeu que a suspensão seletiva já estava desligada; não houve gravação nem rollback. O diagnóstico de rede enviou cinco consultas ICMP ao gateway e a 1.1.1.1, além de uma consulta DNS: 0% de perda ICMP e DNS resolvido; trata-se de amostra curta sem carga. Preflight às 16:10 reportou Defender e RTP ativos, zero ameaças e severidade Normal.

A tela de Histórico mostrou que a sessão estava apenas em memória após uma `IOException`. Não se confirmou a causa no perfil local da instância ativa. Para reduzir corrida entre múltiplas instâncias, `LocalActivityHistoryStore` agora coordena leitura, append e limpeza com mutex nomeado derivado do caminho completo; falhas transitórias de gravação podem ser tentadas novamente em registros posteriores, com intervalo mínimo de 5 s, e o erro inclui HRESULT. Falha de integridade mantém a gravação desabilitada para não substituir dados não autenticados. O teste de concorrência usou várias tarefas no mesmo processo; corrida entre processos e persistência no perfil real permanecem pendentes. A hipótese de concorrência não está comprovada.

Evidência de build após essa alteração: Release compilado sem avisos/erros e **370 testes aprovados**; build DEV publicada em `dist/dev/win-x64-historyfix5`, com manifesto de 96 arquivos conferido na pasta e no ZIP. Isso não valida em campo a persistência corrigida, UAC da nova build, instalação, mutação USB, reversão, ponto de restauração ou VM.

Compilação e testes unitários não provam o funcionamento de UAC/Broker, mutações reais, rollback, sensores de cada fabricante, overlays ou estresse de hardware. A leitura de sensores precisa de inspeção visual e medições em máquinas físicas variadas. Testes CPU/RAM ainda precisam de execução física controlada, incluindo cancelamento, watchdog térmico e pressão de memória, antes de um release. UAC, Broker, alterações reais e instalação exigem VM descartável. O estado mais recente de evidências está em `TESTING.md`, `VM_VALIDATION_CHECKLIST.md` e `FEATURE_MATRIX.md`.

## Endurecimento da fronteira de elevação do Broker — 22/11/2026

A interface agora exige que o Broker esteja sob Program Files, percorre a ACL de cada diretório, recusa reparse points, mantém o executável aberto sem compartilhamento de escrita/remoção durante a conferência e o início, compara SHA-256 com metadado embutido na UI e valida Authenticode via WinVerifyTrust com revogação da cadeia inteira consultando somente o cache. O Broker repete a verificação do próprio executável e valida caminho protegido, SID, PID e assinatura/thumbprint da interface cliente antes de aceitar a conexão.

Builds sem thumbprint fixado falham fechadas e não elevam o Broker. A revogação sem resultado em cache também falha fechada; nenhuma consulta de rede foi adicionada. A validação da ACL/WinVerifyTrust/UAC em instalação assinada no Program Files continua NÃO VALIDADA. O teste automático não substitui essa validação.

## IPC do Broker: quadros limitados — 22/11/2026

O pipe legado mantém seu nome, mas o protocolo usa prefixo de comprimento little-endian. Requisições têm limite de 64 KiB; respostas têm limite de 1 MiB para preservar listagens grandes sem permitir alocação sem limite. O Broker cria uma instância concorrente, lê um quadro por conexão com timeout de 10 segundos e descarta clientes que desconectam no meio.

Antes do dispatch, o Broker valida estrutura JSON, profundidade máxima, campos permitidos e obrigatórios, duplicatas, tipos, enum conhecido e caracteres de controle. A serialização da resposta também é limitada antes de alocar memória além do teto. O canal exige que UI e Broker sejam atualizados juntos.

Evidência automatizada: build Release exit 0; 457 casos MTP, 456 aprovados, 0 falhas e 1 integração Defender ignorada por permissão. O fuzz determinístico foi executado em pipes nomeados reais com nomes únicos, incluindo cabeçalhos acima do limite, quadros truncados, JSON/enum/tipos/campos duplicados inválidos, controles, desconexão, timeout e 256 pings de validação sem dispatch. Isso valida o framing e parser no processo de teste, NÃO o Broker elevado real nem ausência de mutação no Windows.

## Instalador e política de gates (22/11/2026)

O instalador mantém o AppId e a pasta legada de dados `ProjectThalita`. Novas instalações usam `{autopf}\My Tali`; upgrades preservam o destino registrado anteriormente. ARM64 é recusado com mensagem explícita, e downgrade é bloqueado quando a versão mais nova instalada pode ser comparada; versões ilegíveis também falham fechadas. O desinstalador mantém `%ProgramData%\ProjectThalita` por padrão, só tenta apagá-lo após um “Sim” explícito com “Não” como padrão e preserva os dados no modo silencioso. `%LocalAppData%\ProjectThalita` permanece para evitar apagar dados de outro usuário.

`build-desktop.ps1` agora lê `RELEASE_GATES.json` schema 1, exige evidência relativa segura e existente para cada gate verdadeiro e bloqueia release enquanto gates técnicos/manuais estiverem falsos. Testes xUnit validam o contrato estático e o ledger; compilação Inno, instalação, upgrade, uninstall, UAC e assinatura real continuam não validados.

## Atualizador sob solicitação do usuário (22/11/2026)

O atualizador só é acessado pela tela Sobre e permanece desativado quando faltam URL HTTPS, lista exata de hosts, chave pública ECDSA P-256 principal, thumbprint do instalador ou metadados opcionais de rotação. Não consulta nada ao iniciar. Antes da consulta, a interface explica que o servidor verá o IP da conexão e pede confirmação. O manifesto é assinado sobre os bytes exatos do payload; campos duplicados/desconhecidos, redirecionamentos, host fora da allowlist, validade expirada, downgrade, tamanho/hash divergentes ou thumbprint incompatível são recusados.

O download é limitado a 1 GiB e gravado em `%LocalAppData%\ProjectThalita\updates` com ACL protegida para o usuário atual, Administrators e SYSTEM. A verificação do hash e Authenticode mantém o instalador aberto sem compartilhamento de escrita/remoção até a chamada explícita de `runas`. O UAC não é silencioso. Nenhuma chave privada, credencial, URL real ou chave de produção foi adicionada ao código.

Validação automática local: build Release e 10 testes direcionados passaram, incluindo manifesto adulterado/expirado, downgrade, hosts, thumbprint, JSON ambíguo, hash incorreto, executável sem assinatura e redirecionamento. Evidências: `evidence/phase4/build-release.log`, `update-manifest-tests.log` e `update-manifest-tests.trx`. Acesso ao domínio real, manifesto publicado, atualização ponta a ponta, assinatura/cadeia do certificado do titular, execução UAC e instalação/rollback em VM continuam NÃO VALIDADOS. O gate `UpdateSecurity` permanece falso.

## Medições somente leitura e benchmark local — fase 5 (22/11/2026)

Durante capturas PresentMon, o app consulta `IDXGIAdapter3::QueryVideoMemoryInfo` sem criar dispositivo gráfico nem alterar o driver. O relatório distingue capacidade dedicada anunciada de uso/orçamento local observado. Esse orçamento é dinâmico, pode não corresponder à VRAM física e é contexto global aproximado, sem associação ao processo do jogo. Não inferimos pressão térmica, energética, PCIe, P-state, motivo de throttle ou carga por núcleo sem fonte validada. NVML não é carregado até haver caminho e identidade de assinatura aprovados.

O benchmark de armazenamento exige escolha manual da pasta e uma confirmação. Aceita apenas pasta local em volume fixo, verifica alinhamento de setor e espaço livre, cria um nome temporário exclusivo com `FILE_FLAG_NO_BUFFERING`, `FILE_FLAG_WRITE_THROUGH` e `FILE_FLAG_DELETE_ON_CLOSE`, usa buffers alinhados e remove o arquivo quando o handle fecha, inclusive no cancelamento normal. Mede sequencial 1 MiB e aleatório 4 KiB; descarta aquecimento, usa três passagens, mediana e MAD. Alta dispersão resulta em “Inconclusivo”. Não apaga, formata ou modifica arquivos existentes, nem altera configuração do Windows.

Se o sensor térmico da CPU estiver indisponível, o modo de estabilidade limitado só é liberado por confirmação explícita, apenas para CPU, até 2 minutos, no máximo 2 threads e 50% de intensidade. Sem leitura térmica, não existe proteção térmica medida; teste de RAM permanece bloqueado. Quando há sensor, a trava térmica normal continua obrigatória. Hashes determinísticos de workers são comparados como verificação de consistência; isso não certifica a estabilidade do hardware.

Build Release e testes automatizados da fase 5 são registrados em `evidence/phase5/`. O benchmark físico de armazenamento não foi executado nesta rodada; DPI/inspeção visual, VM, cargas reais de GPU/disco, fabricantes variados, telemetria NVML e medição de gargalo por núcleo continuam NÃO VALIDADOS.

## Fase 6 — tarefas de diagnóstico opcionais com caminhos exatos

PRI-04 usa somente a API COM do Agendador de Tarefas e uma allowlist imutável de pares caminho/nome: CEIP `Consolidator`, `KernelCeipTask`, `UsbCeip`, `Uploader`; Bluetooth `BthSQM`; DiskDiagnostic `DiskDiagnosticDataCollector`; Windows Error Reporting `QueueReporting`; NetTrace `GatherNetworkInfo`. O Broker grava uma intenção por tarefa no diário HMAC antes da alteração, verifica o estado após desabilitar e tenta restaurar as anteriores se o lote falhar. A reversão individual compara o estado atual com o estado esperado e original. Pasta ausente é ignorada; erro de consulta/permissão interrompe antes da escrita. Defender, Update e outras pastas/tarefas não são aceitos.

Validação: build Release e testes automatizados de allowlist/rollback passaram em `evidence/phase6/`. A consulta COM nesta conta retornou acesso negado, sem alteração. Não foi executada desativação real nem reversão em VM. A lista não comprova que tarefas opcionais existam em todas as edições do Windows.

Não implementado nesta fase: StartupApproved, SwapEffectUpgradeEnable, reversão em lote por categoria entre sessões e limpeza da standby list. O serviço de ponto de restauração não muda a política de frequência nem habilita Proteção do Sistema; se o Windows recusar o ponto, permanece o fluxo explícito de cancelamento/continuação já existente.

## Entrega de fontes — 23/11/2026

A pasta MyTali-source-3.2.0 é uma cópia de arquivos-fonte existentes no worktree, não uma distribuição instalável. O empacotamento exclui binários, PDB, caches, fontes sincronizadas read-only e arquivos de segredo detectáveis. A compilação de origem não valida UAC, ACL de instalação, confiança Authenticode, VM, mutações de sistema ou ausência de vulnerabilidades em dependências. O ZIP não é assinado; confira o SHA-256 publicado junto ao manifesto externo antes de arquivar.
