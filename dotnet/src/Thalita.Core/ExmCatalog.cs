namespace Thalita.Core;

/// <summary>
/// A) New reversible "Otimizações EXM" group + B) "Remover apps pré-instalados" + Cortana/Copilot.
/// Ported from EXM Free Tweaking Utility V10.0 as a reversible, Broker-gated catalog. NOT a blanket safe/FPS claim.
/// Every item has id, risk (Baixo/Medio/Alto/Critico/Experimental), evidence grade A-E, prerequisites, Applies
/// (hardware/OS), StateKnown (set at evaluation), BeforeState, Revert, RequiresReboot. Nothing runs in background;
/// Simulation default; real only via typed Broker + confirmation + restore point + HMAC log. Never disables Defender
/// real-time, RpcSs, Winmgmt, TrustedInstaller; never deletes personal folders or caches indiscriminately; preserves
/// BLK-01..24. EXM bugs NOT ported (no `/fecho.`, no malformed auditpol, no `reg delete` without check, no rmdir/del
/// in Windows, no `reg add ""0""`, no wrong gotos, Remove-AppxPackage uses -AllUsers, missing key => clean no-op).
/// No FPS promise; effect varies by hardware/driver/Windows. "A operação foi concluída com êxito." = value written,
/// NOT measured effect; re-read + verify. EXM CPU menu is [5] in V10.0 (user says "opção 6" in another version; do
/// NOT invent); GPU [4], Power→[1]/[6]; not renaming steps NET-xx/EXP-xx.
/// </summary>
public static class ExmCatalog
{
    public const string GroupExm = "Otimizações EXM";
    public const string GroupRemoveApps = "Remover apps pré-instalados";

    /// <summary>Frameworks / shell / Defender; never bulk-removed. Cortana handled by explicit item, not bulk.</summary>
    public static readonly string[] CriticalSystemAppx = new[]
    {
        "Microsoft.WindowsStore", "Microsoft.DesktopAppInstaller", "Microsoft.VCLibs", "Microsoft.NET.Native",
        "Microsoft.UI.Xaml", "Microsoft.WindowsAppRuntime", "Microsoft.WindowsDefender", "Microsoft.SecHealthUI",
        "Microsoft.SecurityCenter", "Microsoft.Windows.ShellExperienceHost", "Microsoft.Windows.StartMenuExperienceHost",
        "Microsoft.Windows.Search", "Microsoft.Windows.Shell"
    };

    public static bool IsProtectedAppx(string? packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName)) return true; // unknown => protected
        return CriticalSystemAppx.Any(p => packageName.StartsWith(p, StringComparison.OrdinalIgnoreCase)) ||
               packageName.Contains("Defender", StringComparison.OrdinalIgnoreCase) ||
               packageName.Contains("SecurityHealth", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<CatalogItem> Items { get; } = Build();

    private static IReadOnlyList<CatalogItem> Build()
    {
        var items = new List<CatalogItem>();

        // ============================ A1. Perfil 1 / :general ============================
        items.Add(Reg("EXM-A1-BOOT-DYNAMICTICK", "Desligar dynamic tick (bcdedit)", GroupExm,
            "bcdedit /set Disabledynamictick yes (referência EXM; não universal).", @"BCD: Disabledynamictick",
            RiskLevel.Medio, EvidenceGrade.D, EvidenceGrade.D,
            "Hipótese de menor jitter de timer; sem promessa de FPS.", "Pode aumentar consumo; hardware moderno TSC invariante pode não ajudar. NOTA: BLK-13 é sobre o contrário; aqui é opt-in EXM.",
            requiresReboot: true, applyMethod: "bcdedit /set Disabledynamictick yes (via Broker)",
            rollback: "bcdedit /deletevalue Disabledynamictick", beforeState: "ler BCD Disabledynamictick", afterRead: "bcdedit /enum",
            commandPreview: "bcdedit /set Disabledynamictick yes", blockedNote: "BLK-13/BLK-14 preservados; aviso em vez de silêncio."));

        items.Add(Reg("EXM-A1-BOOT-PLATFORMTICK", "useplatformtick yes + remover useplatformclock", GroupExm,
            "bcdedit /deletevalue useplatformclock; bcdedit /set useplatformtick yes.", @"BCD: useplatformclock/useplatformtick",
            RiskLevel.Alto, EvidenceGrade.D, EvidenceGrade.E,
            "Referência EXM; efeito depende de hardware/firmware.", "AVISO: BLK-12 proíbe forçar HPET; só aplica se usuário escolher; Windows moderno pode piorar. Reverter remove valores.",
            requiresReboot: true, applyMethod: "bcdedit /deletevalue useplatformclock; bcdedit /set useplatformtick yes (via Broker)",
            rollback: "bcdedit /deletevalue useplatformtick; restaurar useplatformclock anterior", beforeState: "ler BCD", afterRead: "bcdedit /enum",
            commandPreview: "bcdedit /set useplatformtick yes", blockedNote: "BLK-12/BLK-14 preservados."));

        items.Add(Reg("EXM-A1-WIN32PRIO", "Win32PrioritySeparation = 38", GroupExm,
            "Prioridade de processos em foreground.", @"HKLM\SYSTEM\CurrentControlSet\Control\PriorityControl\Win32PrioritySeparation",
            RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "Pequena priorização foreground; não promete FPS.", "Multitarefa pode sofrer.", requiresReboot: false));

        // SystemResponsiveness reuses EXP-02 (not duplicated).
        items.Add(Reg("EXM-A1-AUTOENDTASKS", "AutoEndTasks=1 + timeouts menores", GroupExm,
            "AutoEndTasks=1, HungAppTimeout=1000, WaitToKillAppTimeout=1000, LowLevelHooksTimeout=1000, MenuShowDelay=0, WaitToKillServiceTimeout=1000.",
            @"HKCU\Control Panel\Desktop + HKLM\SYSTEM\...\WaitToKillServiceTimeout", RiskLevel.Medio, EvidenceGrade.C, EvidenceGrade.D,
            "Apps travados fechados mais rápido; menus mais rápidos.", "Risco de perder dados não salvos em app travado.", requiresReboot: false));

        items.Add(Reg("EXM-A1-RELIABILITY", "Reliability TimeStampInterval=1 + IoPriority=3", GroupExm,
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Reliability\TimeStampInterval=1; IoPriority=3.",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Reliability", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D,
            "Histórico de confiabilidade mais frequente.", "Mais escrita de log.", requiresReboot: true));

        items.Add(Reg("EXM-A1-BCD-EXTRA", "bcdedit configaccesspolicy/MSI/usephysicaldestination/usefirmwarepcisettings", GroupExm,
            "configaccesspolicy Default; MSI Default; usephysicaldestination No; usefirmwarepcisettings No.", "BCD",
            RiskLevel.Medio, EvidenceGrade.D, EvidenceGrade.E, "Referência EXM; reverter restaura anterior.", "Depende de firmware; pode exigir reverter.",
            requiresReboot: true, applyMethod: "bcdedit ... (via Broker)", rollback: "restaurar valores BCD anteriores", beforeState: "bcdedit /enum", afterRead: "bcdedit /enum",
            commandPreview: "bcdedit /set configaccesspolicy Default", blockedNote: "BCD via Broker, não registro cru."));

        items.Add(Reg("EXM-A1-LATENCY-TOLERANCE", "Latency Tolerance = 1", GroupExm,
            "Valor 1 na lista completa EXM em DXGKrnl/Control Power/GraphicsDrivers Power.",
            @"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers + Power + DXGKrnl", RiskLevel.Alto, EvidenceGrade.D, EvidenceGrade.E,
            "[inferido] reduz latência de energia da GPU; sem promessa de FPS.", "AVISO: pode aumentar consumo e TEMPERATURA. Não recomendar tweak não documentado; reverter.",
            requiresReboot: true, blockedNote: "chaves ausentes => no-op limpo; reverter remove."));

        items.Add(Reg("EXM-A1-BIOMETRICS", "Biometrics Enabled=0", GroupExm,
            @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Biometrics\Enabled=0.", @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Biometrics",
            RiskLevel.Medio, EvidenceGrade.A, EvidenceGrade.NaoAplicavel, "Desativa política de biometria.",
            "AVISO: Windows Hello globalmente não é desabilitado sem aviso; reverter. Não é segurança crítica de kernel.", requiresReboot: false));

        items.Add(Reg("EXM-A1-PRIVACY", "Privacidade: experimentação/feeds/manutenção/notificações/CDP/SettingSync/Advertising", GroupExm,
            "AllowExperimentation=0; EnableFeeds=0/AllowNewsAndInterests=0/EnableActivityFeed=0; MaintenanceDisabled=1; ToastEnabled=0+DisableNotificationCenter=1; CDP*; SettingSync off; AdvertisingInfo=0; HttpAcceptLanguageOptOut=1.",
            @"HKLM\SOFTWARE\Policies\Microsoft\Windows + HKCU ContentDeliveryManager + CDP + SettingSync", RiskLevel.Medio, EvidenceGrade.B, EvidenceGrade.NaoAplicavel,
            "Reduz telemetria/promoções.", "Notificações e sync desativados; reverter chave a chave; dispositivo gerenciado pode bloquear.", requiresReboot: false));

        items.Add(Reg("EXM-A1-STOP-REINSTALL", "Stop Reinstalling Preinstalled apps", GroupExm,
            "ContentDeliveryManager: PreInstalledAppsEnabled=0, SilentInstalledAppsEnabled=0, OemPreInstalledAppsEnabled=0, ContentDeliveryAllowed=0, SubscribedContentEnabled=0, PreInstalledAppsEverEnabled=0.",
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.NaoAplicavel,
            "Impede reinstalação automática de apps pré-instalados.", "Separado de 'Remover apps pré-instalados'. Reverter restaura.", requiresReboot: false));

        items.Add(Reg("EXM-A1-BACKGROUND-APPS", "Disabling Background Apps", GroupExm,
            "GlobalUserDisabled=1; BackgroundAppGlobalToggle=0; bam/dam Start=4.", @"HKCU BackgroundAccessApplications + HKLM bam/dam",
            RiskLevel.Medio, EvidenceGrade.C, EvidenceGrade.D, "Apps em segundo plano reduzidos.",
            "Apps podem não atualizar em segundo plano; NÃO desabilita serviços essenciais (BLK-09). bam/dam só se permitido e reversível.", requiresReboot: true, blockedNote: "não tocar RpcSs/Winmgmt/TrustedInstaller/Defender."));

        items.Add(Reg("EXM-A1-TRANSPARENCY", "Disabling Transparency", GroupExm,
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\EnableTransparency=0.", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            RiskLevel.Baixo, EvidenceGrade.A, EvidenceGrade.D, "Menos transparência; efeito visual.", "Nenhum de segurança.", requiresReboot: false));

        items.Add(Reg("EXM-A1-APPCOMPAT", "Tweaking Compatibility Settings", GroupExm,
            @"AppCompatFlags: AITEnable=0, AllowTelemetry=0, DisableInventory=1, DisableUAR=1, DisableEngine=1, DisablePCA=1.", @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags",
            RiskLevel.Medio, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "Menos telemetria de compatibilidade/Program Compatibility Assistant.",
            "BLK-22 preserva AppCompat; NÃO remover AppCompat. Só valores de telemetria; reverter.", requiresReboot: false, blockedNote: "BLK-22."));

        items.Add(Reg("EXM-A1-TRACKING-TASKS", "Disabling Tracking and diagnostics + tarefas", GroupExm,
            "Desativar tarefas: StartupAppTask; Microsoft-Windows-DiskDiagnosticDataCollector; DiskDiagnosticResolver; AnalyzeSystem.", "ScheduledTasks",
            RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "Menos coleta periódica.", "Reverter reabilita; tarefa ausente => no-op; protege Defender/Winmgmt.",
            requiresReboot: false, applyMethod: "schtasks /Change /TN ... /DISABLE (via Broker, allowlist)", rollback: "schtasks /Change /TN ... /ENABLE", beforeState: "schtasks /Query", afterRead: "schtasks /Query"));

        items.Add(Reg("EXM-A1-MPO-FLIP", "Disable composed flip / independent flip + MPO off", GroupExm,
            @"Dwm\OverlayTestMode removido (MPO off); composed/independent flip.", @"HKLM\SOFTWARE\Microsoft\Windows\Dwm\OverlayTestMode",
            RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.NaoAplicavel, "Mitiga artefatos/flicker; reusa EXP-05.", "Erro 'chave não encontrada' = OK (no-op limpo). Reverter remove OverlayTestMode.", requiresReboot: true, blockedNote: "reusar EXP-05."));

        items.Add(Reg("EXM-A1-FSO", "Enable FSO", GroupExm, "GameConfigStore valores FSO.", @"HKCU\System\GameConfigStore",
            RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "Fullscreen Optimizations.", "Pode variar por jogo; reverter.", requiresReboot: false));

        items.Add(Reg("EXM-A1-VRR", "Disabling VRR Optimizations", GroupExm,
            @"DirectXUserGlobalSettings=""VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;"".", @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences",
            RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "VRR off; reverter restaura string.", "Depende de monitor.", requiresReboot: false));

        items.Add(Reg("EXM-A1-DRIVER-SEARCH", "Disable driver searching", GroupExm, @"SearchOrderConfig=0; ExcludeWUDrivers=1.", @"HKLM DriverSearching + WindowsUpdate",
            RiskLevel.Medio, EvidenceGrade.A, EvidenceGrade.NaoAplicavel, "Drivers não são atualizados automaticamente.",
            "AVISO: perde atualização automática de driver; reverter. NÃO conflita com inicialização automática do app.", requiresReboot: false));

        // Game Mode reuses ESS-01.

        items.Add(Reg("EXM-A1-AUDITPOL", "auditpol reduzir a só falhas + desativar autologgers", GroupExm,
            "auditpol reduzir a só falhas importantes + desativar autologgers (lista EXM); comandos malformados tratados; reverter com auditpol.", "auditpol + Autologger",
            RiskLevel.Alto, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "[segurança] reduz log de auditoria.",
            "AVISO: reduz log de auditoria; NÃO desabilita Event Log (BLK-06); comandos EXM malformados NÃO portados; reverter restaura. Não desabilita Defender.",
            requiresReboot: false, applyMethod: "auditpol /set ... (via Broker, allowlist, comandos válidos)", rollback: "auditpol restaurar + autologger on", beforeState: "auditpol /get", afterRead: "auditpol /get", blockedNote: "BLK-06 preserva Event Log."));

        // ============================ A2. GPU ============================
        // auto-detect NVIDIA VEN_10DE / AMD VEN_1002 / Intel VEN_8086; let other brands; missing key => no failure.
        items.Add(Reg("EXM-A2-NV-PREFER-SYSTEM-MEM", "NVIDIA PreferSystemMemoryContiguous=1", GroupExm, @"NVIDIA PreferSystemMemoryContiguous=1.", @"HKLM\SYSTEM\CurrentControlSet\Services\nvlddmkm",
            RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "NVIDIA; sem chave => no-op.", "Driver-specific.", requiresReboot: true, hardware: "NVIDIA (VEN_10DE)"));
        items.Add(Reg("EXM-A2-NV-HDCP", "NVIDIA disabling HDCP", GroupExm, "HDCP off (NVIDIA).", @"HKLM\SYSTEM\CurrentControlSet\Services\nvlddmkm",
            RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "HDCP off; reverter.", "Conteúdo protegido pode não reproduzir.", requiresReboot: true, hardware: "NVIDIA"));
        items.Add(Reg("EXM-A2-NV-DMA", "NVIDIA DmaRemappingCompatible=0", GroupExm, "DmaRemappingCompatible=0.", @"HKLM\SYSTEM\CurrentControlSet\Services\nvlddmkm",
            RiskLevel.Medio, EvidenceGrade.D, EvidenceGrade.E, "NVIDIA; reverter.", "Segurança de DMA/IOMMU; reverter.", requiresReboot: true, hardware: "NVIDIA"));
        items.Add(Reg("EXM-A2-NV-LOGGING", "NVIDIA disabling logging", GroupExm, "Desativar NVIDIA logging.", @"HKLM\SYSTEM\CurrentControlSet\Services\nvlddmkm",
            RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.NaoAplicavel, "Menos log; reverter.", "Dificulta diagnóstico.", requiresReboot: true, hardware: "NVIDIA"));
        items.Add(Reg("EXM-A2-NV-LATENCY", "NVIDIA latency tolerance", GroupExm, "Latency tolerance NVIDIA.", @"HKLM\SYSTEM\CurrentControlSet\Services\nvlddmkm",
            RiskLevel.Medio, EvidenceGrade.D, EvidenceGrade.E, "[inferido]; avisar consumo/temperatura.", "Consumo/temperatura.", requiresReboot: true, hardware: "NVIDIA"));
        items.Add(Reg("EXM-A2-NV-TELEMETRY", "NVIDIA disabling telemetry", GroupExm, "Desativar NVIDIA telemetry.", @"HKLM\SOFTWARE\NVIDIA Corporation + tarefas",
            RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "Menos telemetria NVIDIA.",
            "NÃO apagar C:\\Windows\\System32\\drivers\\NVIDIA Corporation nem NvTelemetry64.dll sem aviso explícito + backup; risco alto.", requiresReboot: false, hardware: "NVIDIA", blockedNote: "[segurança] só política/tarefa + reverter; não remover arquivos de driver."));

        items.Add(Reg("EXM-A2-NVPI", "NVIDIA NVPI profile (opcional, externo)", GroupExm, "Perfil NVPI EXM_Free_NVPI_V10.nip; executável externo.", "NVPI",
            RiskLevel.Experimental, EvidenceGrade.D, EvidenceGrade.E, "Perfil NVIDIA opcional.", "Executável externo NÃO embutido nem verificado; usuário fornece; reverter via NVPI.",
            requiresReboot: true, applyMethod: "NVPI externo (não embutido)", rollback: "restaurar perfil NVPI", hardware: "NVIDIA"));

        // AMD
        items.Add(Reg("EXM-A2-AMD-HDCP", "AMD HDCP off", GroupExm, "HDCP off (AMD).", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Conteúdo protegido.", requiresReboot: true, hardware: "AMD (VEN_1002)"));
        items.Add(Reg("EXM-A2-AMD-REFRESH", "AMD 3D_Refresh_Rate_Override_DEF=0", GroupExm, "3D_Refresh_Rate_Override_DEF=0.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-SNAPSHOT", "AMD snapshot off", GroupExm, "Snapshot off.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-AA", "AMD AA off", GroupExm, "Anti-aliasing off.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Qualidade visual.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-ANISO", "AMD aniso off", GroupExm, "Anisotropic filtering off.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Qualidade visual.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-OVERLAY", "AMD Radeon Overlay off", GroupExm, "Radeon Overlay off.", @"HKLM\SOFTWARE\AMD\CN", RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "AMD.", "Reverter.", requiresReboot: false, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-SKINS", "AMD skins off", GroupExm, "Skins off.", @"HKLM\SOFTWARE\AMD\CN", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.NaoAplicavel, "AMD.", "Reverter.", requiresReboot: false, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-COLORDEPTH", "AMD AutoColorDepthReduction=0", GroupExm, "AutoColorDepthReduction=0.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-DELAG", "AMD De-Lag on", GroupExm, "De-Lag on.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-FRT", "AMD KMD_FRTEnabled=0", GroupExm, "KMD_FRTEnabled=0.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-MACOPY", "AMD DisabledMACopy=1", GroupExm, "DisabledMACopy=1.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Medio, EvidenceGrade.C, EvidenceGrade.E, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-BLOCKWRITE", "AMD DisableBlockWrite=0", GroupExm, "DisableBlockWrite=0.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-STUTTER", "AMD StutterMode=0", GroupExm, "StutterMode=0.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-MAIN3D", "AMD Main3D=1", GroupExm, "Main3D=1.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-FLIPQUEUE", "AMD FlipQueueSize=1", GroupExm, "FlipQueueSize=1.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-SHADERCACHE", "AMD ShaderCache", GroupExm, "ShaderCache.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Não limpar cache indiscriminadamente (BLK-24).", requiresReboot: true, hardware: "AMD", blockedNote: "BLK-24; só configuração."));
        items.Add(Reg("EXM-A2-AMD-TFQ", "AMD TFQ", GroupExm, "TFQ.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "AMD.", "Reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-LOG", "AMD amdlog Start=4", GroupExm, "amdlog Start=4.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdlog", RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "AMD logging off.", "Serviço amdlog; reverter.", requiresReboot: true, hardware: "AMD"));
        items.Add(Reg("EXM-A2-AMD-LATENCY", "AMD latency tolerance", GroupExm, "Latency tolerance AMD.", @"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", RiskLevel.Medio, EvidenceGrade.D, EvidenceGrade.E, "AMD.", "Consumo/temperatura.", requiresReboot: true, hardware: "AMD"));

        // Intel
        items.Add(Reg("EXM-A2-INTEL-DEDICATED", "Intel DedicatedSegmentSize=512", GroupExm, "DedicatedSegmentSize=512.", @"HKLM\SOFTWARE\Intel\GMM", RiskLevel.Baixo, EvidenceGrade.C, EvidenceGrade.D, "Intel iGPU VRAM.", "Reverter.", requiresReboot: true, hardware: "Intel (VEN_8086)"));

        // GPU power saving (separate; warns; blocks on overheating; keeps hardware checks)
        items.Add(Reg("EXM-A2-GPU-POWERSAVE", "Disable GPU power saving features", GroupExm,
            "GpuEnergyDrv/GpuEnergyDr Start=4; NVPI power-saving off; AMD memory-clock-sleep/thermal-throttling/power-down/power-gating/clock-gating/ASPM/ULPS off.",
            @"HKLM\SYSTEM\CurrentControlSet\Services\GpuEnergyDrv + GpuEnergyDr", RiskLevel.Alto, EvidenceGrade.D, EvidenceGrade.E,
            "[segurança] pode aumentar consumo e TEMPERATURA.", "AVISO: pode aumentar consumo e temperatura; bloquear se overheating; manter hardware checks; reverter. Não desabilita segurança de kernel.",
            requiresReboot: true, blockedNote: "bloquear se overheating; manter checks."));

        // Power
        items.Add(Reg("EXM-A2-POWER-APPLY", "Apply power plan", GroupExm, "powercfg /setactive (já existe EXP-03; opcional EXM Free Power Plan V8 não embutido).", "powercfg", RiskLevel.Medio, EvidenceGrade.B, EvidenceGrade.D, "Plano de energia.", "Consumo/temperatura; não embutir .pow não verificado; restaurar GUID anterior.", requiresReboot: false, applyMethod: "powercfg /setactive (via Broker)", rollback: "powercfg /setactive anterior", blockedNote: "reusar EXP-03; .pow não embutido."));
        items.Add(Reg("EXM-A2-POWER-SAVING", "Disable power saving", GroupExm, "Desligar economia de energia.", "powercfg", RiskLevel.Medio, EvidenceGrade.C, EvidenceGrade.D, "Sem economia.", "Consumo/temperatura; notebooks.", requiresReboot: false));
        items.Add(Reg("EXM-A2-POWER-TELEMETRY", "Disable power telemetry", GroupExm, "Telemetria de energia off.", "powercfg + EnergyLogging", RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "Menos telemetria.", "Reverter.", requiresReboot: false));
        items.Add(Reg("EXM-A2-POWER-HIBERNATION", "hibernation/fast startup/sleep study off", GroupExm, "Hibernação/fast startup/sleep study off.", @"HKLM Power HiberbootEnabled + powercfg", RiskLevel.Medio, EvidenceGrade.A, EvidenceGrade.NaoAplicavel, "EXP-04; reverter.", "Hibernação off usa espaço; fast startup off pode mudar boot.", requiresReboot: true, blockedNote: "reusar EXP-04."));
        items.Add(Reg("EXM-A2-POWER-GPU", "(Power→[6]) GPU power saving off", GroupExm, "GPU power saving off (Power→[6] na EXM; não confundir com CPU [5]).", "powercfg", RiskLevel.Medio, EvidenceGrade.C, EvidenceGrade.D, "GPU sem economia.", "Consumo/temperatura; reverter.", requiresReboot: false, blockedNote: "numeração EXM Power→[1]/[6]; não inventar."));

        // ============================ A3. CPU ============================
        // EXM CPU menu [5] in V10.0 (user says "opção 6" in another version; DO NOT invent). Auto-detect Intel/AMD.
        items.Add(Reg("EXM-A3-CORE-PARKING", "Disabling Core Parking", GroupExm,
            "CPMINCORES 100; CoreParkingDisabled=1; powercfg /setactive SCHEME_CURRENT.", "powercfg", RiskLevel.Medio, EvidenceGrade.C, EvidenceGrade.D,
            "[inferido sobre C-states completos] núcleos sem parking.", "AVISO: pode aumentar consumo e TEMPERATURA. Reverter. BLK-16/17 preservados. NOTA: EXM CPU [5], usuário diz 'opção 6'; não inventar.",
            requiresReboot: false, applyMethod: "powercfg + CPMINCORES 100 + CoreParkingDisabled=1 + powercfg /setactive SCHEME_CURRENT", rollback: "restaurar parking anterior", blockedNote: "BLK-16/17; auto-detect Intel/AMD."));
        items.Add(Reg("EXM-A3-HYBRID-SLEEP", "hybrid sleep off", GroupExm, "Hybrid sleep off.", "powercfg", RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.D, "Sem híbrido.", "Reverter.", requiresReboot: false));
        items.Add(Reg("EXM-A3-STANDBY-SLEEP", "standby/sleep off", GroupExm, "Standby/sleep off.", "powercfg", RiskLevel.Medio, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "Sem sleep.", "Notebooks; reverter.", requiresReboot: false));
        items.Add(Reg("EXM-A3-MODERN-STANDBY", "Modern Standby off", GroupExm, "Modern Standby off.", @"HKLM\SYSTEM\CurrentControlSet\Control\Power", RiskLevel.Medio, EvidenceGrade.B, EvidenceGrade.D, "Sem Modern Standby.", "Reverter; hardware.", requiresReboot: true));
        items.Add(Reg("EXM-A3-CONNECTED-STANDBY", "Connected Standby off", GroupExm, "Connected Standby off.", @"HKLM\SYSTEM\CurrentControlSet\Control\Power", RiskLevel.Medio, EvidenceGrade.B, EvidenceGrade.D, "Sem Connected Standby.", "Reverter.", requiresReboot: true));
        items.Add(Reg("EXM-A3-ENERGY-ESTIMATION", "Energy Estimation off", GroupExm, "Energy Estimation off.", @"HKLM\SYSTEM\CurrentControlSet\Control\Power", RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "Menos estimativa.", "Reverter.", requiresReboot: true));
        items.Add(Reg("EXM-A3-ENERGY-LOGGING", "Energy Logging + Power Telemetry off", GroupExm, "Energy Logging off + Power Telemetry off.", @"HKLM Power + EnergyLogging", RiskLevel.Baixo, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "Menos log.", "Reverter.", requiresReboot: false));

        // ============================ B. Remover apps pré-instalados ============================
        items.Add(Reg("EXM-B-REMOVE-APPS", "Remover apps pré-instalados (seleção + lote)", GroupRemoveApps,
            "Listar Get-AppxPackage + Get-AppxProvisionedPackage (instalados e provisionados); nome/editor/versão; seleção individual e em lote; lista de protegidos.",
            "AppX", RiskLevel.Alto, EvidenceGrade.A, EvidenceGrade.NaoAplicavel, "Remove apps selecionados.",
            "[segurança] NÃO remover nada crítico; lista de protegidos; usuário decide com aviso; Remove-AppxPackage + Remove-AppxProvisionedPackage; -AllUsers (decidir); reportar falhas por app; não confiar em 'êxito'; simulação; confirmação; log; reverter = reinstalar via Store Add-AppxPackage quando possível (nem sempre). Já impedir reinstalação (ContentDeliveryManager).",
            requiresReboot: false, applyMethod: "Remove-AppxPackage + Remove-AppxProvisionedPackage -AllUsers (via Broker)", rollback: "Add-AppxPackage via Store (best-effort)", beforeState: "Get-AppxPackage + Get-AppxProvisionedPackage", afterRead: "Get-AppxPackage", hardware: "Universal", os: "Windows 10/11"));

        items.Add(Reg("EXM-B-CORTANA-DISABLE", "Cortana: desativar por política", GroupExm,
            @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Search\AllowCortana=0; desativar entradas/tasks/serviços; impedir reinstalação.",
            @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Search", RiskLevel.Medio, EvidenceGrade.A, EvidenceGrade.NaoAplicavel, "Cortana desativada por política.", "[sugestão; no script anexado só há remoção appx]. Reverter.", requiresReboot: false, hardware: "Universal", os: "Windows 10/11"));
        items.Add(Reg("EXM-B-CORTANA-REMOVE", "Cortana: desinstalar", GroupRemoveApps, "*Microsoft.549981C3F5F10*; -AllUsers; provisioned; reverter com aviso Store/reinstalação.", "AppX Cortana", RiskLevel.Alto, EvidenceGrade.A, EvidenceGrade.NaoAplicavel, "Cortana removida.", "Reverter via Store; pode precisar reinstalar; não desabilita segurança.", requiresReboot: false, applyMethod: "Remove-AppxPackage *Microsoft.549981C3F5F10* -AllUsers + Remove-AppxProvisionedPackage (via Broker)", rollback: "Add-AppxPackage via Store", beforeState: "Get-AppxPackage *Microsoft.549981C3F5F10*", afterRead: "Get-AppxPackage *Microsoft.549981C3F5F10*"));

        items.Add(Reg("EXM-B-COPILOT-DISABLE", "Copilot: desativar por política", GroupExm,
            @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot\TurnOffWindowsCopilot=1; desativar entradas/tasks; impedir reinstalação.",
            @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", RiskLevel.Medio, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "Copilot desativado.", "[sugestão]. Em Windows 11 24H2+ Copilot mais integrado; atalhos podem quebrar; não desabilita recursos de segurança. Reverter.", requiresReboot: false));
        items.Add(Reg("EXM-B-COPILOT-REMOVE", "Copilot: desinstalar", GroupRemoveApps, "Microsoft.Windows.Ai.Copilot.Provider; -AllUsers; provisioned.", "AppX Copilot", RiskLevel.Alto, EvidenceGrade.B, EvidenceGrade.NaoAplicavel, "Copilot removido.", "[inferido] Windows 11 24H2+ integrado; atalhos quebrados; reverter via Store; não desabilita segurança.", requiresReboot: false, applyMethod: "Remove-AppxPackage Microsoft.Windows.Ai.Copilot.Provider -AllUsers + Remove-AppxProvisionedPackage (via Broker)", rollback: "Add-AppxPackage via Store", beforeState: "Get-AppxPackage *Copilot*", afterRead: "Get-AppxPackage *Copilot*"));

        return items;
    }

    private static CatalogItem Reg(
        string id, string name, string group, string objective, string target,
        RiskLevel risk, EvidenceGrade func, EvidenceGrade gain, string benefit, string sideEffects,
        bool requiresReboot, string? applyMethod = null, string? rollback = null,
        string prerequisites = "Admin; restauração recomendada; Simulação primeiro.",
        string beforeState = "ler estado anterior antes de aplicar", string afterRead = "reler e verificar; êxito != efeito",
        string? commandPreview = null,
        string hardware = "Universal (Intel/AMD/ARM64; GPU NVIDIA/AMD/Intel quando indicado; demais marcas: 'let other brands', sem falhar)",
        string os = "Windows 10/11 (não só Win11); hardware/OS não bloqueia silenciosamente; risco avisado",
        string? blockedNote = null)
    {
        string applies = hardware + " · " + os + (blockedNote is null ? "" : " · " + blockedNote);
        return new CatalogItem(
            id, name, group, objective, target, applies, os,
            applyMethod ?? "Registro/serviço/tarefa tipado via Broker (não registro cru)",
            rollback ?? "Restaurar BeforeState exato pelo diário HMAC; remover valor criado; no-op se chave ausente; undo",
            prerequisites + " · BeforeState=" + beforeState + " · Re-read=" + afterRead + " · Pré-requisitos: estado atual lido; sem ameaça ativa/sistema crítico/dispositivo gerenciado/UEFI Locked; BLK-01..24 preservados.",
            risk, func, gain, benefit,
            sideEffects + " · Não promete FPS; efeito varia por hardware/driver/Windows. Reinício: " + (requiresReboot ? "sim" : "não") + ".",
            requiresReboot, RequiresBenchmark: risk >= RiskLevel.Alto,
            PlainSummary: objective, CommandPreview: commandPreview);
    }
}
