namespace Thalita.Core;

public static class CatalogRepository
{
    public static IReadOnlyList<CatalogItem> Items { get; } = new[]
    {
        new CatalogItem("ESS-01", "Game Mode ligado", "Essencial",
            "Ativar o Modo de Jogo nativo do Windows 11 se estiver explicitamente desligado.",
            @"HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled",
            "Universal (Intel, AMD, ARM64, desktops e notebooks)", "Windows 11",
            "Registro HKCU DWord = 1", "Restaurar valor original ou remover chave conforme diário HMAC",
            "Nenhuma dependência destrutiva", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.C,
            "Reduz interferência de manutenção/atualizações durante jogos.", "Nenhum conhecido.", false, false),

        new CatalogItem("ESS-02", "Gravação em segundo plano (Game DVR) desligada", "Essencial",
            "Desligar captura contínua passiva mantendo Xbox Game Bar intacto.",
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR\HistoricalCaptureEnabled",
            "Universal", "Windows 11",
            "Registro HKCU DWord = 0", "Restaurar valor anterior pelo diário HMAC",
            "Preserva Xbox Game Bar (necessário em Ryzen X3D dual-CCD)", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.C,
            "Remove carga contínua de encoder/I/O quando captura contínua está ativa.", "Replay instantâneo contínuo fica desabilitado.", false, false),

        new CatalogItem("ESS-03", "TRIM do NTFS ligado em SSD", "Essencial",
            "Habilitar as notificações TRIM do NTFS para que dispositivos compatíveis recebam avisos de blocos liberados.",
            "fsutil behavior set DisableDeleteNotify NTFS 0",
            "Windows 11; o usuário pode prosseguir mesmo quando o tipo da unidade não foi identificado, após ler o aviso.", "Windows 11",
            "fsutil.exe com validação pós-execução", "Restaurar estado original do registro DisableDeleteNotify",
            "Detecção inequívoca de mídia SSD/NVMe", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.C,
            "Habilita notificações TRIM no NTFS; o efeito depende do dispositivo.", "Alguns dispositivos podem ter piora de desempenho de I/O com a notificação ativa; hardware sem suporte ignora o pedido.", false, false),

        new CatalogItem("GAM-01", "HAGS: LIGAR (teste A/B)", "Gamer",
            "Habilitar Hardware-Accelerated GPU Scheduling para comparação controlada com PresentMon.",
            @"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode",
            "GPUs dedicadas WDDM >= 2.7", "Windows 11",
            "Registro HKLM DWord = 2 (via Broker)", "Restaurar valor anterior + reiniciar",
            "Driver WDDM >= 2.7; exige benchmark A/B", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.D,
            "Exigido por DLSS Frame Generation; impacto direto varia por título/API.", "Pode gerar stutter em alguns títulos DX11.", true, true),

        new CatalogItem("GAM-02", "HAGS: DESLIGAR (teste A/B / contraparte)", "Gamer",
            "Desabilitar HwSchMode explicitamente para comparação A/B ou mitigação de stutter.",
            @"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode",
            "GPUs dedicadas", "Windows 11",
            "Registro HKLM DWord = 1 (via Broker)", "Restaurar valor anterior + reiniciar",
            "Desabilita DLSS Frame Generation quando desligado", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.D,
            "Pode estabilizar frametimes em drivers/títulos específicos.", "Impede uso de Frame Generation.", true, true),

        new CatalogItem("GAM-03", "Preferência: aceleração do mouse desligada", "Gamer",
            "Remover curva de aceleração do ponteiro (MouseSpeed = 0).",
            @"HKCU\Control Panel\Mouse",
            "Universal", "Windows 11",
            "Registro HKCU Strings = 0", "Restaurar strings originais pelo diário",
            "Efetivo após logoff/login", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.NaoAplicavel,
            "Consistência 1:1 de cursor no desktop e jogos sem Raw Input (não altera FPS).", "Sensibilidade percebida no desktop muda.", false, false),

        new CatalogItem("GAM-04", "Desativar atalhos de ativação Sticky/Filter/Toggle Keys", "Gamer",
            "Desativar somente as teclas de atalho que abrem estes recursos de acessibilidade, preservando seus estados e demais recursos.",
            @"HKCU\Control Panel\Accessibility",
            "Universal", "Windows 11",
            "Registro HKCU Flags", "Restaurar Flags originais pelo diário",
            "Respeita necessidade de acessibilidade (opt-in)", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.NaoAplicavel,
            "Evita abertura acidental das janelas de atalho.", "Os atalhos rápidos deixam de ligar/desligar Sticky Keys, Filter Keys e Toggle Keys.", false, false),

        new CatalogItem("PRI-01", "Widgets desativados por política", "Privacidade",
            "Desabilitar painel de Widgets em edições Pro/Enterprise/Edu não gerenciadas.",
            @"HKLM\SOFTWARE\Policies\Microsoft\Dsh\AllowNewsAndInterests",
            "Universal", "Windows 11 Pro/Enterprise/Education",
            "Política HKLM DWord = 0 (via Broker)", "Remover/restaurar política pelo diário",
            "Bloqueado em edição Home e PCs gerenciados", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.NaoAplicavel,
            "Reduz processos WebView2 do painel de Widgets.", "Painel de Widgets indisponível na barra de tarefas.", false, false),

        new CatalogItem("PRI-02", "Delivery Optimization sem P2P (somente HTTP)", "Privacidade",
            "Impedir upload/compartilhamento P2P de atualizações do Windows com terceiros.",
            @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization\DODownloadMode",
            "Universal", "Windows 11 Pro/Enterprise/Education",
            "Política HKLM DWord = 0 (via Broker)", "Restaurar política anterior pelo diário",
            "Não gerenciado", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.E,
            "Evita uploads P2P de atualização na rede (não reduz ping).", "Downloads usam apenas HTTP direto da Microsoft.", false, false),

        new CatalogItem("PRI-03", "Desativar sugestões e apps promocionais", "Privacidade",
            "Impedir instalações silenciosas e sugestões promocionais no perfil do usuário.",
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
            "Universal", "Windows 11",
            "Registro HKCU DWord = 0", "Restaurar chave a chave pelo diário",
            "Nenhuma", RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.NaoAplicavel,
            "Reduz apps promocionais no Menu Iniciar.", "Nenhum impacto negativo.", false, false),

        new CatalogItem("PRI-04", "Desativar tarefas opcionais de diagnóstico", "Privacidade",
            "Desabilitar somente tarefas opcionais de diagnóstico do Windows que estejam na lista explícita do My Tali.",
            @"ScheduledTasks\OptionalDiagnostics",
            "Universal", "Windows 11",
            "Agendador de Tarefas COM com caminho e nome allowlisted (via Broker)", "Reabilitar cada tarefa ao estado anterior pelo diário HMAC",
            "Preserva Defender e Windows Update", RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.NaoAplicavel,
            "Reduz coleta opcional periódica de compatibilidade.", "Menor envio de diagnósticos opcionais.", false, false),

        new CatalogItem("PRI-05", "Excluir drivers das atualizações de qualidade", "Privacidade",
            "Evitar sobrescrita automática do driver de GPU escolhido pelo usuário.",
            @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\ExcludeWUDriversInQualityUpdate",
            "Universal", "Windows 11 Pro/Enterprise/Education",
            "Política HKLM DWord = 1 (via Broker)", "Remover política pelo diário",
            "Usuário assume manutenção manual de drivers", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.NaoAplicavel,
            "Preserva versão exata do driver em validação.", "Drivers não chegam via Quality Updates automáticos.", false, false),

        new CatalogItem("EXP-01", "Desligar Memory Integrity (HVCI) — REDUZ SEGURANÇA", "Experimental",
            "Experimento A/B isolado para medir overhead VBS/HVCI. Exige confirmação e benchmark.",
            @"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity\Enabled",
            "PCs sem UEFI Lock", "Windows 11 não gerenciado",
            "Registro HKLM DWord = 0 (via Broker)", "Restaurar Enabled = 1 + reiniciar",
            "Bloqueado em estado Critical/Threat ou UEFI Locked", RiskLevel.Alto, EvidenceGrade.A, EvidenceGrade.B,
            "Possível ganho apenas em hardware sem MBEC; deve ser medido.", "Reduz proteção de integridade do kernel.", true, true),

        new CatalogItem("EXP-02", "MMCSS SystemResponsiveness = 10 (padrão 20)", "Experimental",
            "Experimento de reserva mínima de CPU para baixa prioridade no MMCSS.",
            @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\SystemResponsiveness",
            "Universal", "Windows 11",
            "Registro HKLM DWord = 10 (via Broker)", "Restaurar valor original pelo diário",
            "Monitorar áudio/DAW após mudança", RiskLevel.Medio, EvidenceGrade.A, EvidenceGrade.E,
            "Hipótese técnica sem comprovação consistente de FPS.", "Pode causar glitches em áudio/streaming.", false, true),

        new CatalogItem("EXP-03", "Ativar plano existente 'Alto desempenho' (A/B em desktop)", "Experimental",
            "Testar hipótese de boost/parking apenas em desktops não híbridos sem apagar planos OEM.",
            "powercfg /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
            "Desktops não híbridos (BLOQUEADO em notebooks, Intel P+E e X3D dual-CCD)", "Windows 11",
            "powercfg /setactive (via Broker)", "Restaurar GUID do plano anterior pelo diário",
            "Bloqueado em notebooks, Intel Híbrido e X3D Dual-CCD", RiskLevel.Medio, EvidenceGrade.A, EvidenceGrade.C,
            "Pequeno impacto em cenários específicos às custas de maior consumo.", "Aumenta temperatura e consumo em repouso.", false, true),

        new CatalogItem("EXP-04", "Desligar Inicialização Rápida (diagnóstico de drivers)", "Experimental",
            "Forçar boot frio completo para depurar estado preso de drivers.",
            @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power\HiberbootEnabled",
            "Universal", "Windows 11",
            "Registro HKLM DWord = 0 (via Broker)", "Restaurar HiberbootEnabled = 1",
            "Nenhuma", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.NaoAplicavel,
            "Resolve estado inconsistente de driver após reinicialização.", "Boot pode levar alguns segundos extras.", false, false),

        new CatalogItem("EXP-05", "Desligar MPO (Multi-Plane Overlay) — correção pontual", "Experimental",
            "Aplicar OverlayTestMode = 5 exclusivamente se houver cintilação/tela preta confirmada.",
            @"HKLM\SOFTWARE\Microsoft\Windows\Dwm\OverlayTestMode",
            "GPUs dedicadas com sintoma DWM/MPO", "Windows 11",
            "Registro HKLM DWord = 5 (via Broker)", "Remover OverlayTestMode pelo diário",
            "Nunca entra como receita automática de FPS", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.NaoAplicavel,
            "Mitiga artefatos/flicker em navegadores e vídeo.", "Desativa planos de sobreposição DWM.", true, false,
            "Corrige casos raros de tela piscando ou tela preta em vídeos e navegadores."),

        new CatalogItem("NET-01", "Desativar Energy-Efficient Ethernet (EEE) no adaptador cabeado", "Rede",
            "Evitar micro-transições de economia de energia em placas Ethernet durante sessões competitivas em desktop.",
            @"Adaptador Ethernet ativo (*EEE = Disabled)",
            "Desktops via Ethernet (bloqueado automaticamente em notebooks)", "Windows 11",
            "NetAdapterAdvancedProperty *EEE = 0 (via Broker)", "Restaurar *EEE = 1 pelo diário HMAC",
            "Bloqueado em notebooks e Wi-Fi", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.C,
            "Evita pequenas oscilações de despertar do PHY Ethernet em tráfego de jogos.", "Consumo mínimo adicional (~0.5W) na porta Ethernet.", false, false,
            "Impede que a placa de rede Ethernet do desktop entre em modo de economia de energia entre pacotes.",
            "Set-NetAdapterAdvancedProperty -Name \"<Adaptador>\" -RegistryKeyword \"*EEE\" -RegistryValue 0"),

        new CatalogItem("NET-02", "Garantir Receive Side Scaling (RSS) ativo", "Rede",
            "Distribuir o processamento de pacotes recebidos entre múltiplos núcleos da CPU.",
            @"Adaptador de rede ativo (RSS = Enabled)",
            "Placas Ethernet e Wi-Fi com suporte multi-queue", "Windows 11",
            "Enable-NetAdapterRss (via Broker)", "Restaurar estado anterior pelo diário",
            "Suporte do driver de rede", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.B,
            "Evita sobrecarga de um único núcleo sob tráfego intenso.", "Nenhum negativo conhecido.", false, false,
            "Permite que vários núcleos do processador processem pacotes de rede ao mesmo tempo.",
            "Enable-NetAdapterRss -Name \"<Adaptador>\""),

        new CatalogItem("NET-03", "TCP Receive Window Auto-Tuning em Normal", "Rede",
            "Restaurar ajuste automático oficial de janela TCP caso scripts tenham desabilitado.",
            "netsh int tcp set global autotuninglevel=normal",
            "Universal", "Windows 11",
            "netsh int tcp global via Broker allowlist", "Restaurar nível anterior registrado no diário",
            "Nenhuma", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.B,
            "Restaura velocidade total de download sem causar perda de pacotes.", "Nenhum impacto negativo.", false, false,
            "Garante que o Windows ajuste automaticamente a janela TCP para não limitar velocidade em conexões rápidas.",
            "netsh int tcp set global autotuninglevel=normal"),

        new CatalogItem("NET-04", "Auditoria segura de MTU e fragmentação", "Rede",
            "Verificar MTU configurado na interface (padrão 1500 Ethernet / 1492 PPPoE) sem alterações cegas.",
            "netsh interface ipv4 show subinterfaces",
            "Universal", "Windows 11",
            "Verificação somente leitura de MTU (sem mutação automática)", "Não altera rede sem Path MTU confirmado",
            "Nenhuma", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.D,
            "Detecta MTU mal configurado que causa fragmentação ou falhas em sites.", "Nenhum (diagnóstico leitura).", false, false,
            "Verifica se o tamanho máximo de pacote de rede está dentro do padrão para evitar fragmentação.",
            "netsh interface ipv4 show subinterfaces"),

        new CatalogItem("NET-05", "Restaurar consulta ativa de conectividade do Windows (NCSI)", "Rede",
            "Restaurar a consulta de conectividade do Windows caso tenha sido desativada; a restauração de IPv6 fica separada no reparo L01.",
            @"HKLM\SYSTEM\CurrentControlSet\Services\NlaSvc\Parameters\Internet\EnableActiveProbing",
            "Universal (não gerenciado por GPO)", "Windows 11",
            "Registro HKLM DWord = 1 (via Broker)", "Restaurar valor original pelo diário HMAC",
            "Bloqueado em domínio/Entra ID", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.NaoAplicavel,
            "Pode corrigir o aviso incorreto de falta de internet.", "O Windows volta a consultar o endpoint de conectividade da Microsoft.", false, false,
            "Corrige avisos falsos de falta de internet sem alterar a pilha IPv6.",
            @"reg add HKLM\SYSTEM\CurrentControlSet\Services\NlaSvc\Parameters\Internet /v EnableActiveProbing /t REG_DWORD /d 1 /f"),

        new CatalogItem("NET-06", "Interrupt Moderation equilibrada (Teste A/B Ethernet)", "Rede",
            "Avaliar moderação de interrupções da NIC conforme perfil (downloads vs latência pontual).",
            @"Adaptador Ethernet (*InterruptModeration)",
            "Adaptadores Ethernet dedicados em desktop", "Windows 11",
            "NetAdapterAdvancedProperty via Broker (A/B opt-in)", "Restaurar configuração do driver",
            "Monitorar uso de CPU em links >= 1 Gbps", RiskLevel.Medio, EvidenceGrade.B, EvidenceGrade.D,
            "Ajusta agrupamento de interrupções de pacotes; impacto varia por hardware.", "Desligar sob downloads altos eleva interrupções de CPU.", false, true,
            "Controla se a placa de rede junta pacotes antes de avisar o processador (bom para downloads) ou avisa imediatamente.",
            "Set-NetAdapterAdvancedProperty -Name \"<Adaptador>\" -DisplayName \"Interrupt Moderation\" -DisplayValue \"Disabled\""),

        new CatalogItem("NET-07", "Teste de Receive Segment Coalescing (RSC)", "Rede",
            "Desativar RSC temporariamente na interface de rede ativa para uma comparação A/B; se Ethernet estiver ativa, o teste será feito nela.",
            @"Interface de rede ativa (RSC IPv4/IPv6)",
            "Interface ativa compatível com RSC; o teste pode ser feito em Wi-Fi ou Ethernet mediante confirmação explícita.", "Windows 11",
            "Set-NetAdapterRsc IPv4/IPv6 desativados, sem reiniciar a interface (via Broker)", "Restaurar os estados IPv4/IPv6 anteriores pelo diário HMAC",
            "Compare latência e carga de CPU; reconectar a rede pode ser necessário.", RiskLevel.Medio, EvidenceGrade.B, EvidenceGrade.D,
            "Pode reduzir engasgos em alguns drivers; o resultado varia conforme a placa e a conexão.", "Pode aumentar uso de CPU, reduzir desempenho de rede ou interromper brevemente a conexão.", false, true,
            "Teste desligar o agrupamento de pacotes da interface conectada e compare antes/depois.",
            "Set-NetAdapterRsc -InterfaceDescription \"<interface ativa>\" -IPv4Enabled $false -IPv6Enabled $false -NoRestart"),

        new CatalogItem("USB-01", "Desativar Suspensão Seletiva USB em Desktop (Mouse/Teclado)", "Periféricos",
            "Impedir que portas USB entrem em economia por ociosidade em desktops alimentados na tomada (AC).",
            @"powercfg /SETACVALUEINDEX SCHEME_CURRENT ... USB Selective Suspend = 0",
            "Desktops (bloqueado em notebooks para preservar bateria)", "Windows 11",
            "powercfg /SETACVALUEINDEX USB (via Broker)", "Restaurar índice AC = 1 pelo diário HMAC",
            "Bloqueado em notebooks (DC preservado)", RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.C,
            "Evita micro-atraso ao despertar mouse/headset/receptor sem fio após ociosidade.", "Consumo mínimo adicional nas portas USB ociosas.", false, false,
            "Evita que o mouse ou receptor USB sem fio demore a responder após ficar parado em PCs de mesa.",
            "powercfg /SETACVALUEINDEX SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0")
    };

    public static IReadOnlyList<BlockedTweak> BlockedUniversalTweaks { get; } = new[]
    {
        new BlockedTweak("BLK-01", "Desativar TRIM em SSD/NVMe", "Degrada escrita sustentada e aumenta latência do SSD.", RiskLevel.Alto, EvidenceGrade.E, "Nunca recomendado."),
        new BlockedTweak("BLK-02", "Desativar Windows Update permanentemente", "Expõe a vulnerabilidades críticas e bloqueia correções de escalonador.", RiskLevel.Critico, EvidenceGrade.E, "Apenas pausa temporária em Game Session."),
        new BlockedTweak("BLK-03", "Desativar Microsoft Defender / Tempo Real", "Compromete segurança sem ganho reproduzível.", RiskLevel.Critico, EvidenceGrade.E, "Somente Passive Mode com outro AV ativo."),
        new BlockedTweak("BLK-04", "Desativar RPC (RpcSs)", "Quebra DCOM, áudio, rede, boot e serviços essenciais.", RiskLevel.Critico, EvidenceGrade.E, "Proibido."),
        new BlockedTweak("BLK-05", "Desativar WMI (Winmgmt)", "Quebra inventário de hardware, drivers e gerenciamento.", RiskLevel.Critico, EvidenceGrade.E, "Proibido."),
        new BlockedTweak("BLK-06", "Desativar Event Log", "Cega diagnóstico de falhas, WHEA e auditoria.", RiskLevel.Alto, EvidenceGrade.E, "Proibido."),
        new BlockedTweak("BLK-07", "Desativar Plug and Play", "Impede detecção dinâmica de GPU/USB/áudio.", RiskLevel.Critico, EvidenceGrade.E, "Proibido."),
        new BlockedTweak("BLK-08", "Desativar TrustedInstaller", "Impede reparos DISM/SFC e atualizações de segurança.", RiskLevel.Alto, EvidenceGrade.E, "Proibido."),
        new BlockedTweak("BLK-09", "Desativar serviços essenciais em massa", "Quebra dependências (Xbox Game Bar em X3D, áudio, rede).", RiskLevel.Alto, EvidenceGrade.E, "Apenas análise individual."),
        new BlockedTweak("BLK-10", "Desativar Memory Compression por tamanho de RAM", "Pode aumentar hard page faults em disco sob pressão.", RiskLevel.Medio, EvidenceGrade.D, "Estudo laboratorial com telemetria."),
        new BlockedTweak("BLK-11", "Desativar cache de escrita sem comprovação", "Risco de perda de dados ou queda severa de I/O.", RiskLevel.Alto, EvidenceGrade.E, "Somente análise de controlador específico."),
        new BlockedTweak("BLK-12", "Forçar HPET (useplatformclock yes)", "Flag de depuração que aumenta custo de leitura de timer.", RiskLevel.Medio, EvidenceGrade.E, "Apenas remoção (L15) quando herdado."),
        new BlockedTweak("BLK-13", "Desativar Dynamic Tick (disabledynamictick yes)", "Flag de depuração do kernel sem ganho comprovado em jogos.", RiskLevel.Medio, EvidenceGrade.E, "Diagnóstico laboratorial."),
        new BlockedTweak("BLK-14", "Tweaks genéricos de BCD e timers", "Incompatível com TSC invariante moderno.", RiskLevel.Medio, EvidenceGrade.E, "Somente restauração ao padrão."),
        new BlockedTweak("BLK-15", "Desativar SMT / Hyper-Threading universalmente", "Prejudica multi-core e produtividade.", RiskLevel.Medio, EvidenceGrade.D, "Apenas via BIOS com benchmark por jogo."),
        new BlockedTweak("BLK-16", "Desativar C-states universalmente", "Impede headroom térmico/energético para boost single-core.", RiskLevel.Medio, EvidenceGrade.E, "Estudo específico em workstation."),
        new BlockedTweak("BLK-17", "Forçar unpark 100% dos núcleos", "Prejudica Intel Thread Director (P+E) e Ryzen X3D.", RiskLevel.Medio, EvidenceGrade.E, "Nunca em híbrido/X3D."),
        new BlockedTweak("BLK-18", "Forçar plano Alto Desempenho globalmente", "Prejudica notebooks e arquiteturas híbridas/X3D.", RiskLevel.Medio, EvidenceGrade.C, "Apenas experimento EXP-03 em desktop simétrico."),
        new BlockedTweak("BLK-19", "Forçar HAGS globalmente", "Resultado depende de GPU, WDDM e título.", RiskLevel.Baixo, EvidenceGrade.D, "Apenas A/B (GAM-01 vs GAM-02)."),
        new BlockedTweak("BLK-20", "Remover dispositivos desconhecidos/fantasmas em lote", "Pode remover dongles/hardware adormecido legítimo.", RiskLevel.Alto, EvidenceGrade.E, "Listagem informativa por VID/PID."),
        new BlockedTweak("BLK-21", "Excluir DLLs compartilhadas", "Quebra aplicativos, jogos e runtimes.", RiskLevel.Critico, EvidenceGrade.E, "Proibido."),
        new BlockedTweak("BLK-22", "Remover AppCompat ou WinSxS sem análise", "Quebra anti-cheats, instaladores e Component Store.", RiskLevel.Alto, EvidenceGrade.E, "Proibido."),
        new BlockedTweak("BLK-23", "Excluir arquivos de jogos / pastas pessoais", "Perda direta de dados do usuário.", RiskLevel.Critico, EvidenceGrade.E, "Quarentena restrita a Temp/WER."),
        new BlockedTweak("BLK-24", "Limpar caches de shaders indiscriminadamente", "Gera shader compilation stutter severo nos jogos.", RiskLevel.Medio, EvidenceGrade.E, "Apenas corrupção visual diagnosticada.")
    };

    public static IReadOnlyList<LegacyRepair> LegacyRepairs { get; } = new[]
    {
        new LegacyRepair("L01", "IPv6 totalmente desativado (DisabledComponents=255)", true, "Restaura padrão do Windows; IPv6 desligado pode quebrar Xbox/Teredo."),
        new LegacyRepair("L02", "Detecção de conectividade (NCSI) desativada", true, "Restaura EnableActiveProbing=1 para corrigir falso aviso 'sem internet'."),
        new LegacyRepair("L03", "TRIM desligado em SSD", false, "Corrigido via ESS-03 no motor transacional."),
        new LegacyRepair("L04", "Plano Equilibrado ausente", false, "Sem restoredefaultschemes automático para não apagar planos OEM/AMD."),
        new LegacyRepair("L05", "Mitigações DEP/ASLR/CFG/SEHOP enfraquecidas", false, "Orientação para restaurar em Segurança do Windows."),
        new LegacyRepair("L07", "Prioridade forçada do csrss.exe (IFEO PerfOptions)", true, "Remove CpuPriorityClass/IoPriority artificiais."),
        new LegacyRepair("L08", "Serviços Xbox desativados", true, "Retorna para Manual preservando gatilhos (Game Pass/controles)."),
        new LegacyRepair("L09", "Windows Update desativado (wuauserv/UsoSvc)", true, "Retorna para Manual se não houver política corporativa."),
        new LegacyRepair("L15", "Opções de timer do BCD fora do padrão", true, "Remove flags de depuração (useplatformclock/disabledynamictick).")
    };

    /// <summary>Base catalog plus the "Otimizações EXM" / "Remover apps pré-instalados" groups.</summary>
    public static IReadOnlyList<CatalogItem> AllItems => Items.Concat(ExmCatalog.Items).ToArray();

    public static IReadOnlyList<CatalogEvaluation> Evaluate(SystemSnapshot snap)
    {
        IReadOnlyList<CatalogItem> all = AllItems;
        var list = new List<CatalogEvaluation>(all.Count);
        foreach (var item in all)
        {
            list.Add(EvaluateSingle(item, snap));
        }
        return list;
    }

    private static CatalogEvaluation EvaluateSingle(CatalogItem item, SystemSnapshot snap)
    {
        bool hasDiscreteGpu = snap.Gpus.Any(g => g.IsDiscrete);
        var firstNet = snap.NetworkAdapters.FirstOrDefault();
        var ethNet = snap.NetworkAdapters.FirstOrDefault(n => n.Kind.Equals("Ethernet", StringComparison.OrdinalIgnoreCase));

        CatalogEvaluation evaluation = item.Id switch
        {
            "ESS-01" => new(item, snap.Windows.IsWin11, snap.Windows.IsWin11 ? null : "Requer Windows 11",
                snap.GameModeEnabled == false,
                snap.GameModeEnabled == false ? "0 (Desligado)" : snap.GameModeEnabled == true ? "1 (Ligado)" : "Padrão ativo / Indeterminado"),
            "ESS-02" => new(item, snap.Windows.IsWin11, snap.Windows.IsWin11 ? null : "Requer Windows 11",
                snap.GameDvrBackgroundEnabled == true,
                snap.GameDvrBackgroundEnabled == true ? "1 (Ligado)" : snap.GameDvrBackgroundEnabled == false ? "0 (Desligado)" : "Padrão / Indeterminado"),
            "ESS-03" => new(item, snap.Windows.IsWin11, snap.Windows.IsWin11 ? null : "Requer Windows 11",
                snap.TrimNtfsDisabled != 0,
                snap.TrimNtfsDisabled == 0 ? "NTFS TRIM Ligado (0)" : snap.TrimNtfsDisabled == 1 ? "NTFS TRIM Desligado (1)" : "Indeterminado"),
            "GAM-01" => new(item, hasDiscreteGpu, hasDiscreteGpu ? null : "Sem GPU dedicada detectada",
                snap.HagsRegValue != 2,
                snap.HagsRegValue == 2 ? "2 (Ligado)" : snap.HagsRegValue == 1 ? "1 (Desligado)" : "Padrão do sistema"),
            "GAM-02" => new(item, hasDiscreteGpu, hasDiscreteGpu ? null : "Sem GPU dedicada detectada",
                snap.HagsRegValue != 1,
                snap.HagsRegValue == 1 ? "1 (Desligado)" : snap.HagsRegValue == 2 ? "2 (Ligado)" : "Padrão do sistema"),
            "GAM-03" => new(item, snap.Windows.IsWin11, snap.Windows.IsWin11 ? null : "Requer Windows 11",
                snap.MouseAccelerationSetting != "0",
                snap.MouseAccelerationSetting is string mouseSpeed ? $"MouseSpeed={mouseSpeed}" : "Estado da aceleração não confirmado"),
            "EXM-A1-TRANSPARENCY" => new(item, snap.Windows.IsWin11, snap.Windows.IsWin11 ? null : "Requer Windows 11",
                snap.TransparencyEnabled != 0,
                snap.TransparencyEnabled switch { 0 => "Transparência desligada", 1 => "Transparência ligada", _ => "Estado da transparência não confirmado" }),
            "PRI-01" => new(item, snap.Windows.IsWin11 && snap.Windows.PolicySupported && !snap.Windows.ManagedDomainOrEntra,
                snap.Windows.ManagedDomainOrEntra ? "Dispositivo gerenciado por domínio/Entra ID" : !snap.Windows.PolicySupported ? "Edição Home não suporta esta política" : null,
                snap.WidgetsPolicyValue != 0,
                snap.WidgetsPolicyValue switch
                {
                    0 => "Widgets desativados por política",
                    1 => "Widgets permitidos por política",
                    _ => "Padrão do Windows (sem política explícita)"
                }),
            "PRI-02" => new(item, snap.Windows.IsWin11 && snap.Windows.PolicySupported && !snap.Windows.ManagedDomainOrEntra,
                snap.Windows.ManagedDomainOrEntra ? "Dispositivo gerenciado por domínio/Entra ID" : !snap.Windows.PolicySupported ? "Edição Home não suporta esta política" : null,
                snap.DeliveryOptimizationPolicyValue != 0,
                snap.DeliveryOptimizationPolicyValue switch
                {
                    0 => "Compartilhamento P2P desativado (HTTP apenas)",
                    int value => $"Modo de compartilhamento configurado ({value})",
                    _ => "Padrão do Windows (sem política explícita)"
                }),
            "PRI-05" => new(item, snap.Windows.PolicySupported && !snap.Windows.ManagedDomainOrEntra,
                snap.Windows.ManagedDomainOrEntra ? "Dispositivo gerenciado por domínio/Entra ID" : !snap.Windows.PolicySupported ? "Edição Home não suporta esta política" : null,
                snap.DriverUpdatePolicyValue != 1,
                snap.DriverUpdatePolicyValue is int driverPolicy ? $"ExcludeWUDriversInQualityUpdate={driverPolicy}" : "Política de drivers não configurada"),
            "EXP-01" => new(item,
                !snap.Windows.ManagedDomainOrEntra && snap.Security.HvciRunning == true && snap.Security.HvciLocked != true,
                snap.Windows.ManagedDomainOrEntra ? "Dispositivo gerenciado"
                    : snap.Security.HvciRunning is null ? "Estado da Integridade da Memória indisponível"
                    : snap.Security.HvciRunning == false ? "Integridade da Memória já está desativada"
                    : snap.Security.HvciLocked == true ? "Bloqueado pela configuração UEFI" : null,
                snap.Security.HvciRunning == true,
                snap.Security.HvciRunning is null ? "Estado indeterminado"
                    : snap.Security.HvciRunning == true ? $"Integridade da Memória ativa · bloqueio UEFI {(snap.Security.HvciLocked is null ? "não confirmado" : "não detectado")}" : "Integridade da Memória desativada"),
            // C10: hardware/OS restriction removed; released on any machine. Safety preserved. Risk shown, not blocked.
            // (MyTali uses ids NET-xx/EXP-xx; no renaming; step numbering 20-25 not confirmed in code.)
            "EXP-02" => new(item, true, null,
                snap.MmcssSystemResponsiveness != 10,
                snap.MmcssSystemResponsiveness is int responsiveness ? $"MMCSS SystemResponsiveness={responsiveness}" : "Valor padrão do Windows / não configurado"),
            "EXP-03" or "EXM-A2-POWER-APPLY" => new(item,
                !snap.IsLaptop && !snap.Cpu.IsDualCcdX3D && !snap.Cpu.IsIntelHybrid && snap.HighPerformancePowerPlanAvailable != false,
                snap.IsLaptop ? "Notebook: preservar autonomia e perfil OEM"
                    : (snap.Cpu.IsDualCcdX3D || snap.Cpu.IsIntelHybrid) ? "Plataforma híbrida/X3D depende do perfil equilibrado"
                    : snap.HighPerformancePowerPlanAvailable == false ? "O Windows não oferece o plano Alto desempenho nesta instalação" : null,
                !snap.ActivePowerPlanGuid.Equals("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase),
                snap.ActivePowerPlanName),
            "EXP-04" or "EXM-A2-POWER-HIBERNATION" => new(item, true, null,
                snap.FastStartupEnabled != 0,
                snap.FastStartupEnabled is int fastStartup ? $"HiberbootEnabled={fastStartup}" : "Valor padrão do Windows / não configurado"),
            "EXP-05" or "EXM-A1-MPO-FLIP" => new(item, true, null,
                snap.MpoOverlayTestMode != 5,
                snap.MpoOverlayTestMode is int mpo ? $"OverlayTestMode={mpo}" : "MPO no padrão do Windows"),
            // C10: hardware/OS restriction removed for NET-*; released on any machine. Security still preserved:
            // NetworkMutationPolicy applies afterwards; managed device/threat/critical/BLK remain; risk shown not blocked.
            // NOTE: in MyTali these are NET-xx ids, not numbered steps; step 20-24 mapping not confirmed in code.
            "NET-01" => new(item, true, null,
                ethNet?.EeeEnabled != false,
                ethNet is null ? "Sem Ethernet" : ethNet.EeeEnabled == true ? "EEE Ligado" : ethNet.EeeEnabled == false ? "EEE Desligado" : "Indeterminado"),
            "NET-02" => new(item, true, null,
                firstNet?.RssEnabled != true,
                firstNet?.RssEnabled == true ? "RSS Ligado" : firstNet?.RssEnabled == false ? "RSS Desligado (L13)" : "Indeterminado"),
            "NET-03" => new(item, true, null,
                !string.Equals(firstNet?.TcpAutoTuning, "normal", StringComparison.OrdinalIgnoreCase),
                $"autotuninglevel={firstNet?.TcpAutoTuning ?? "Indeterminado"}"),
            "NET-04" => new(item, true, null,
                firstNet?.Mtu is int m && (m < 1400 || m > 1500),
                firstNet?.Mtu is int mtu ? $"MTU={mtu} bytes" : "MTU=Indeterminada"),
            "NET-05" => new(item, !snap.Windows.ManagedDomainOrEntra, // C10: keep managed-device security block; release OS
                snap.Windows.ManagedDomainOrEntra ? "Dispositivo gerenciado por domínio/Entra ID" : null,
                snap.NcsiActiveProbing != 1,
                snap.NcsiActiveProbing is int ncsi ? $"EnableActiveProbing={ncsi}" : "NCSI sem política explícita"),
            "NET-06" => new(item, true, null,
                ethNet is not null && !IsNetworkPropertyDisabled(ethNet.InterruptModeration),
                ethNet?.InterruptModeration ?? "Ativo (Padrão)"),
            "NET-07" => new(item, true, null,
                firstNet?.RscEnabled != false,
                firstNet is null ? "Sem interface de rede ativa" : $"{firstNet.Kind} em uso · RSC={firstNet.RscEnabled?.ToString() ?? "não consultado"}"),
            "USB-01" => new(item, snap.Windows.IsWin11 && !snap.IsLaptop,
                snap.IsLaptop ? "Notebook: suspensão USB preservada para bateria" : !snap.Windows.IsWin11 ? "Requer Windows 11" : null,
                snap.UsbSelectiveSuspendAcIndex != 0,
                snap.IsLaptop ? "Preservado (Notebook)" : snap.UsbSelectiveSuspendAcIndex switch
                {
                    0 => "Suspensão seletiva já desligada (AC)",
                    1 => "Suspensão seletiva ligada (AC)",
                    _ => "Estado AC indisponível; o Broker conferirá antes de qualquer ação"
                }),
            _ => new(item, snap.Windows.IsWin11, null, true, "Avaliação por preferência / diagnóstico individual")
        };

        if (NetworkMutationPolicy.IsCatalogMutationBlocked(item.Id))
            evaluation = evaluation with { Applies = false, ReasonIfNot = NetworkMutationPolicy.BlockMessage };

        string? requiredGpuVendor = item.Id.StartsWith("EXM-A2-AMD-", StringComparison.Ordinal) ? "AMD"
            : item.Id.StartsWith("EXM-A2-NV", StringComparison.Ordinal) ? "NVIDIA"
            : item.Id == "EXM-A2-INTEL-DEDICATED" ? "Intel"
            : null;
        if (requiredGpuVendor is not null && snap.Windows.IsWin11)
        {
            bool requiresIntegratedGpu = item.Id == "EXM-A2-INTEL-DEDICATED";
            if (!snap.Gpus.Any(gpu => gpu.Vendor.Equals(requiredGpuVendor, StringComparison.OrdinalIgnoreCase) &&
                    (!requiresIntegratedGpu || !gpu.IsDiscrete)))
            {
                evaluation = evaluation with
                {
                    Applies = false,
                    ReasonIfNot = $"Requer GPU {(requiresIntegratedGpu ? "integrada " : "")}{requiredGpuVendor} detectada no Windows"
                };
            }
        }

        return evaluation with { StateKnown = IsCurrentStateKnown(item.Id, snap, firstNet, ethNet) };
    }

    private static bool IsCurrentStateKnown(
        string itemId,
        SystemSnapshot snapshot,
        NetworkSummary? activeNetwork,
        NetworkSummary? ethernet)
    {
        return itemId switch
        {
            "ESS-01" => snapshot.GameModeEnabled.HasValue,
            "ESS-02" => snapshot.GameDvrBackgroundEnabled.HasValue,
            "ESS-03" => snapshot.TrimNtfsDisabled is 0 or 1,
            "GAM-01" or "GAM-02" => snapshot.HagsRegValue is 1 or 2,
            "GAM-03" => snapshot.MouseAccelerationSetting is "0" or "1" or "2",
            "EXM-A1-TRANSPARENCY" => snapshot.TransparencyEnabled is 0 or 1,
            "PRI-01" => snapshot.WidgetsPolicyValue.HasValue,
            "PRI-02" => snapshot.DeliveryOptimizationPolicyValue.HasValue,
            "PRI-05" => snapshot.DriverUpdatePolicyValue.HasValue,
            "EXP-01" => snapshot.Security.HvciRunning.HasValue,
            "EXP-02" => snapshot.MmcssSystemResponsiveness.HasValue,
            "EXP-03" or "EXM-A2-POWER-APPLY" => Guid.TryParse(snapshot.ActivePowerPlanGuid, out _),
            "EXP-04" or "EXM-A2-POWER-HIBERNATION" => snapshot.FastStartupEnabled.HasValue,
            "EXP-05" or "EXM-A1-MPO-FLIP" => snapshot.MpoOverlayTestMode.HasValue,
            "NET-01" => ethernet?.EeeEnabled.HasValue == true,
            "NET-02" => activeNetwork?.RssEnabled.HasValue == true,
            "NET-03" => IsKnownTcpAutoTuningLevel(activeNetwork?.TcpAutoTuning),
            "NET-04" => activeNetwork?.Mtu.HasValue == true,
            "NET-05" => snapshot.NcsiActiveProbing is 0 or 1,
            "NET-06" => ethernet is not null && ethernet.InterruptModerationSupported == true &&
                !string.IsNullOrWhiteSpace(ethernet.InterruptModeration) &&
                !ethernet.InterruptModeration.Equals("Ativo (Padrão)", StringComparison.OrdinalIgnoreCase),
            "NET-07" => activeNetwork?.RscEnabled.HasValue == true,
            "USB-01" => snapshot.UsbSelectiveSuspendAcIndex is 0 or 1,
            _ => false
        };
    }

    private static bool IsNetworkPropertyDisabled(string? displayValue) =>
        !string.IsNullOrWhiteSpace(displayValue) &&
        (displayValue.Contains("disabled", StringComparison.OrdinalIgnoreCase) ||
         displayValue.Contains("desativ", StringComparison.OrdinalIgnoreCase) ||
         displayValue.Contains("desabil", StringComparison.OrdinalIgnoreCase) ||
         displayValue.Equals("off", StringComparison.OrdinalIgnoreCase));

    private static bool IsKnownTcpAutoTuningLevel(string? value) => value?.Trim().ToLowerInvariant() is
        "disabled" or "highlyrestricted" or "restricted" or "normal" or "experimental";
}
