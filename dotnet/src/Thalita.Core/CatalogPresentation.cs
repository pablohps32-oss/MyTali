namespace Thalita.Core;

/// <summary>User-facing names for the preserved catalog. Execution and history still use the original IDs.</summary>
public static class CatalogPresentation
{
    public static CatalogEvaluation ForDisplay(this CatalogEvaluation evaluation) =>
        evaluation with { Item = evaluation.Item.ForDisplay() };

    public static CatalogItem ForDisplay(this CatalogItem item)
    {
        if (!item.Id.StartsWith("EXM-", StringComparison.OrdinalIgnoreCase)) return item;

        string objective = item.Id switch
        {
            "EXM-A2-POWER-APPLY" => "Ativar o plano Alto desempenho já instalado no Windows.",
            "EXM-A2-POWER-HIBERNATION" => "Desativar a inicialização rápida no Windows.",
            "EXM-A1-MPO-FLIP" => "Desativar MPO para investigar cintilação ou tela preta.",
            _ => WithoutLegacyLabel(item.Objective)
        };
        return item with
        {
            Name = item.DisplayName(),
            Category = item.Category == ExmCatalog.GroupExm ? "Ajustes avançados" : item.Category,
            Objective = objective,
            PlainSummary = objective,
            CompatibleHardware = WithoutLegacyLabel(item.CompatibleHardware),
            Dependencies = WithoutLegacyLabel(item.Dependencies),
            SideEffects = item.Id switch
            {
                "EXM-A2-POWER-APPLY" => "Pode aumentar o consumo e a temperatura.",
                "EXM-A2-POWER-HIBERNATION" => "A inicialização do Windows pode levar mais tempo.",
                _ => WithoutLegacyLabel(item.SideEffects)
            },
            RollbackMethod = WithoutLegacyLabel(item.RollbackMethod)
        };
    }

    public static string DisplayName(this CatalogItem item) => item.Id switch
    {
        "EXM-A1-BOOT-DYNAMICTICK" => "Desativar o tick dinâmico",
        "EXM-A1-BOOT-PLATFORMTICK" => "Usar o tick da plataforma",
        "EXM-A1-WIN32PRIO" => "Prioridade para aplicativos em primeiro plano",
        "EXM-A1-AUTOENDTASKS" => "Encerramento automático de aplicativos travados",
        "EXM-A1-RELIABILITY" => "Frequência dos registros de confiabilidade",
        "EXM-A1-BCD-EXTRA" => "Parâmetros avançados de inicialização",
        "EXM-A1-LATENCY-TOLERANCE" => "Tolerância de latência gráfica",
        "EXM-A1-BIOMETRICS" => "Desativar a biometria",
        "EXM-A1-PRIVACY" => "Preferências de privacidade do Windows",
        "EXM-A1-STOP-REINSTALL" => "Impedir a reinstalação de apps pré-instalados",
        "EXM-A1-BACKGROUND-APPS" => "Desativar aplicativos em segundo plano",
        "EXM-A1-TRANSPARENCY" => "Desativar efeitos de transparência",
        "EXM-A1-APPCOMPAT" => "Preferências de compatibilidade de aplicativos",
        "EXM-A1-TRACKING-TASKS" => "Reduzir tarefas de diagnóstico e rastreamento",
        "EXM-A1-MPO-FLIP" => "Desativar MPO",
        "EXM-A1-FSO" => "Ativar otimizações de tela cheia",
        "EXM-A1-VRR" => "Desativar otimizações de taxa de atualização variável",
        "EXM-A1-DRIVER-SEARCH" => "Desativar a busca automática de drivers",
        "EXM-A1-AUDITPOL" => "Reduzir o registro de auditoria",
        "EXM-A2-NV-PREFER-SYSTEM-MEM" => "NVIDIA · Preferir memória contígua",
        "EXM-A2-NV-HDCP" => "NVIDIA · Desativar HDCP",
        "EXM-A2-NV-DMA" => "NVIDIA · Desativar o remapeamento de DMA",
        "EXM-A2-NV-LOGGING" => "NVIDIA · Desativar registros do driver",
        "EXM-A2-NV-LATENCY" => "NVIDIA · Ajustar tolerância de latência",
        "EXM-A2-NV-TELEMETRY" => "NVIDIA · Desativar telemetria",
        "EXM-A2-NVPI" => "NVIDIA · Perfil externo",
        "EXM-A2-AMD-HDCP" => "AMD · Desativar HDCP",
        "EXM-A2-AMD-REFRESH" => "AMD · Desativar a substituição da taxa de atualização",
        "EXM-A2-AMD-SNAPSHOT" => "AMD · Desativar capturas",
        "EXM-A2-AMD-AA" => "AMD · Desativar antisserrilhamento",
        "EXM-A2-AMD-ANISO" => "AMD · Desativar filtragem anisotrópica",
        "EXM-A2-AMD-OVERLAY" => "AMD · Desativar a sobreposição Radeon",
        "EXM-A2-AMD-SKINS" => "AMD · Desativar temas da interface",
        "EXM-A2-AMD-COLORDEPTH" => "AMD · Desativar redução automática da profundidade de cor",
        "EXM-A2-AMD-DELAG" => "AMD · Ativar De-Lag",
        "EXM-A2-AMD-FRT" => "AMD · Desativar KMD_FRTEnabled",
        "EXM-A2-AMD-MACOPY" => "AMD · Desativar MACopy",
        "EXM-A2-AMD-BLOCKWRITE" => "AMD · Permitir escrita em blocos",
        "EXM-A2-AMD-STUTTER" => "AMD · Desativar StutterMode",
        "EXM-A2-AMD-MAIN3D" => "AMD · Ajustar Main3D",
        "EXM-A2-AMD-FLIPQUEUE" => "AMD · Limitar a fila de apresentação a um quadro",
        "EXM-A2-AMD-SHADERCACHE" => "AMD · Cache de shaders",
        "EXM-A2-AMD-TFQ" => "AMD · Qualidade da filtragem de texturas",
        "EXM-A2-AMD-LOG" => "AMD · Desativar registros do driver",
        "EXM-A2-AMD-LATENCY" => "AMD · Ajustar tolerância de latência",
        "EXM-A2-INTEL-DEDICATED" => "Intel · Ajustar a memória de vídeo reportada",
        "EXM-A2-GPU-POWERSAVE" => "Desativar recursos de economia da GPU",
        "EXM-A2-POWER-APPLY" => "Plano de energia",
        "EXM-A2-POWER-SAVING" => "Desativar economia de energia",
        "EXM-A2-POWER-TELEMETRY" => "Desativar telemetria de energia",
        "EXM-A2-POWER-HIBERNATION" => "Desativar inicialização rápida",
        "EXM-A2-POWER-GPU" => "Desativar economia de energia da GPU",
        "EXM-A3-CORE-PARKING" => "Desativar o estacionamento de núcleos",
        "EXM-A3-HYBRID-SLEEP" => "Desativar suspensão híbrida",
        "EXM-A3-STANDBY-SLEEP" => "Desativar suspensão automática",
        "EXM-A3-MODERN-STANDBY" => "Desativar suspensão moderna",
        "EXM-A3-CONNECTED-STANDBY" => "Desativar suspensão conectada",
        "EXM-A3-ENERGY-ESTIMATION" => "Desativar estimativa de consumo de energia",
        "EXM-A3-ENERGY-LOGGING" => "Desativar registros de consumo de energia",
        _ => WithoutLegacyLabel(item.Name)
    };

    private static string WithoutLegacyLabel(string text) =>
        text.Replace("EXM_Free_NVPI_V10.nip", "arquivo de perfil externo", StringComparison.OrdinalIgnoreCase)
            .Replace(" na EXM", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" da EXM", "", StringComparison.OrdinalIgnoreCase)
            .Replace("EXM ", "", StringComparison.OrdinalIgnoreCase);
}
