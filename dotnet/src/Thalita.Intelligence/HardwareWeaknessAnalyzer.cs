using Thalita.Core;

namespace Thalita.Intelligence;

/// <summary>A hardware weakness with honest evidence, what improving it would change, and safe-first action. No FPS promises, no invented models.</summary>
public sealed record HardwareWeakness(
    string Component,
    string Finding,
    int Priority,
    EvidenceGrade Evidence,
    ConfidenceLevel Confidence,
    string WhatImprovesIfAddressed,
    string SafeActionFirst,
    string? UpgradeHint,
    bool ExecutesChange,
    string Note);

/// <summary>
/// C11: rule-based hardware analysis. Identifies weak components, what would improve, prioritizes, cites evidence A–E,
/// never invents models, never promises FPS, suggests safe action first. Read-only: executes no changes.
/// </summary>
public static class HardwareWeaknessAnalyzer
{
    public const string NoFpsPromise =
        "Não há promessa de FPS: o ganho depende de jogo, driver, resolução, configurações e hardware; meça antes/depois.";

    public static IReadOnlyList<HardwareWeakness> Analyze(SystemSnapshot snap)
    {
        ArgumentNullException.ThrowIfNull(snap);
        var list = new List<HardwareWeakness>();

        // ---- RAM ----
        if (snap.RamTotalGB is > 0 and < 8)
            list.Add(new HardwareWeakness("Memória RAM",
                $"Apenas {snap.RamTotalGB:0.#} GB de RAM.",
                Priority: 90, Evidence: EvidenceGrade.B, ConfidenceLevel.Alta,
                "Mais RAM reduz uso de arquivo de paginação, stutter e reabertura de apps; ajuda jogos e multitarefa.",
                SafeActionFirst: "Feche apps em segundo plano e confira o arquivo de paginação; não promete FPS.",
                UpgradeHint: "Adicionar/trocar por 16 GB (ou 32 GB) no slot correto; combinar módulos idênticos. Modelo exato não inventado.",
                ExecutesChange: false, Note: NoFpsPromise));
        else if (snap.RamTotalGB is >= 8 and < 16)
            list.Add(new HardwareWeakness("Memória RAM",
                $"{snap.RamTotalGB:0.#} GB de RAM; apertado para jogos + sistema.",
                60, EvidenceGrade.C, ConfidenceLevel.Media,
                "16 GB tende a reduzir paginação e stutter; não garante FPS.",
                "Reduza apps em segundo plano.", "Considerar 16 GB; módulo compatível.", false, NoFpsPromise));

        // single RAM slot used -> can't dual-channel / can't add cheaply
        int occupiedSlots = snap.Dimms.Count(d => d.CapacityGB > 0);
        if (snap.Dimms.Count > 0 && occupiedSlots == 1)
            list.Add(new HardwareWeakness("Memória RAM (slot)",
                "Apenas um módulo de RAM em uso; canal único.",
                55, EvidenceGrade.B, ConfidenceLevel.Media,
                "Dois módulos idênticos (dual-channel) podem aumentar banda de memória; ajuda integrada e alguns jogos.",
                "Verifique se há slot livre; teste estabilidade.",
                "Adicionar um módulo idêntico no slot recomendado pela placa-mãe. Modelo não inventado.", false, NoFpsPromise));

        // ---- CPU ----
        if (snap.Cpu.Cores > 0 && snap.Cpu.Cores < 4)
            list.Add(new HardwareWeakness("CPU",
                $"{snap.Cpu.Name}: {snap.Cpu.Cores} núcleo(s).",
                85, EvidenceGrade.B, ConfidenceLevel.Alta,
                "CPU com mais núcleos/threads reduz gargalo em jogos modernos e multitarefa; não garante FPS.",
                "Ação segura: não desativar núcleos; revisar térmica e drivers.",
                "Trocar por CPU com mais núcleos/threads compatível com a placa-mãe. Modelo exato não inventado.", false, NoFpsPromise));

        // CPU "antigo / sem recursos": honest inference from available data only.
        if (snap.Cpu.MaxClockMHz > 0 && snap.Cpu.MaxClockMHz < 2000 && snap.Cpu.Cores <= 4)
            list.Add(new HardwareWeakness("CPU",
                $"CPU com clock máximo ~{snap.Cpu.MaxClockMHz} MHz e poucos núcleos; provavelmente antiga.",
                80, EvidenceGrade.C, ConfidenceLevel.Media,
                "Uma CPU mais nova pode reduzir gargalo; ganho varia por jogo. Não afirmamos modelo nem FPS.",
                "Ação segura: verificar térmica, drivers e se há atualização de BIOS; não forçar clocks.",
                "Considerar CPU mais recente compatível; modelo não inventado.", false, NoFpsPromise + " 'Antiga' é inferência, não fato."));

        list.Add(new HardwareWeakness("CPU (recursos)",
            snap.Cpu.Arch.Contains("ARM64", StringComparison.OrdinalIgnoreCase)
                ? "ARM64; verificar binários nativos."
                : "Suporte a instruções (AVX2/AVX-512) NÃO verificado neste inventário.",
            30, EvidenceGrade.NaoAplicavel, ConfidenceLevel.Indeterminado,
            "Apps/jogos com builds que usam AVX2 podem ser mais rápidos em CPU que suporte.",
            "Não afirmamos ausência de AVX2; verifique CPU-Z ou especificação do fabricante.",
            null, false, "Sem AVX2 só pode ser afirmado se confirmado; não inventamos."));

        // ---- GPU ----
        GpuInfo? gpu = snap.Gpus.OrderByDescending(g => g.IsDiscrete).FirstOrDefault();
        if (gpu is not null)
        {
            if (!gpu.IsDiscrete)
                list.Add(new HardwareWeakness("GPU",
                    $"GPU integrada ({gpu.Name}); sem GPU dedicada.",
                    88, EvidenceGrade.B, ConfidenceLevel.Alta,
                    "GPU dedicada pode reduzir gargalo gráfico e VRAM dedicada; não garante FPS.",
                    "Ação segura: jogar em resolução/qualidade menor; verificar que o app usa a GPU certa.",
                    "Adicionar GPU dedicada compatível. Modelo não inventado.", false, NoFpsPromise));

            if (gpu.DedicatedVideoMemoryBytes is ulong vram && vram > 0 && vram < 2UL * 1024 * 1024 * 1024)
                list.Add(new HardwareWeakness("GPU (VRAM)",
                    $"VRAM dedicada ~{vram / 1024d / 1024d / 1024d:0.#} GB.",
                    70, EvidenceGrade.B, ConfidenceLevel.Media,
                    "Mais VRAM ajuda texturas/resolução; não garante FPS.",
                    "Reduzir texturas/resolução; fechar apps usando GPU.",
                    "GPU com mais VRAM. Modelo não inventado.", false, NoFpsPromise));
        }
        else
        {
            list.Add(new HardwareWeakness("GPU", "Nenhuma GPU identificada.", 88, EvidenceGrade.B, ConfidenceLevel.Alta,
                "GPU dedicada melhora gráficos.", "Verificar driver/instalação.", null, false, NoFpsPromise));
        }

        // ---- Storage ----
        StorageDiskInfo? systemDisk = snap.Disks.FirstOrDefault(d => d.IsSystemDisk) ?? snap.Disks.FirstOrDefault();
        bool hasSsd = snap.Disks.Any(d => IsSsd(d.MediaType));
        if (snap.Disks.Count > 0 && !hasSsd)
            list.Add(new HardwareWeakness("Armazenamento",
                "Sem SSD detectado; usando HDD.",
                82, EvidenceGrade.B, ConfidenceLevel.Media,
                "SSD melhora carregamento, responsividade e boot; não garante FPS em jogo.",
                "Ação segura: garantir TRIM; liberar espaço; não apagar arquivos pessoais.",
                "Migrar sistema/jogos para SSD. Modelo não inventado.", false, NoFpsPromise));

        if (systemDisk is not null && !IsSsd(systemDisk.MediaType))
            list.Add(new HardwareWeakness("Armazenamento", "Sistema em HDD.", 78, EvidenceGrade.B, ConfidenceLevel.Media,
                "SSD para o sistema melhora responsividade.", "Liberar espaço; TRIM não aplica a HDD.", "SSD para o sistema.", false, NoFpsPromise));

        // SSD cheio
        double? freeGb = snap.SystemDriveFreeGB;
        if (freeGb is double f && f < 15)
            list.Add(new HardwareWeakness("Armazenamento (espaço)",
                $"Disco do sistema com ~{f:0.#} GB livres.",
                84, EvidenceGrade.B, ConfidenceLevel.Alta,
                "Espaço livre evita falhas de atualização, arquivo de paginação e stutter.",
                "Ação segura: limpeza segura (quarentena) + liberar espaço; não apagar pastas pessoais.",
                null, false, "Não conta arquivos em quarentena; 'espaço livre' != 'liberado pela operação'."));

        // TRIM
        if (hasSsd && snap.TrimNtfsDisabled is int trim && trim != 0)
            list.Add(new HardwareWeakness("Armazenamento (TRIM)",
                "SSD detectado mas TRIM do NTFS parece desligado.",
                65, EvidenceGrade.B, ConfidenceLevel.Media,
                "TRIM ajuda o SSD a manter desempenho de escrita.",
                "ESS-03 (reversível) habilita TRIM via Broker; não é FPS garantido.",
                null, false, "Recomendação segura; aplicação real só via Broker + simulação."));

        return list.OrderByDescending(w => w.Priority).ToArray();
    }

    private static bool IsSsd(string? mediaType) =>
        !string.IsNullOrWhiteSpace(mediaType) &&
        (mediaType.Contains("SSD", StringComparison.OrdinalIgnoreCase) ||
         mediaType.Contains("NVMe", StringComparison.OrdinalIgnoreCase) ||
         mediaType.Contains("Solid", StringComparison.OrdinalIgnoreCase));
}
