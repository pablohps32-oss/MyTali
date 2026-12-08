using System.Globalization;
using System.Text;
using Thalita.Core;

namespace Thalita.Intelligence;

public enum GoalProfile
{
    ProdutividadeEstavel,
    MaximumFps,
    CompetitiveLowLatency,
    CompetitiveVrr
}

public sealed record ArchitectureInsight(
    string Subsystem,
    string Classification,
    ConfidenceLevel Confidence,
    string BottleneckAnalysis,
    string Recommendation,
    string Restriction
);

public sealed record GoalProfilePlan(
    GoalProfile Goal,
    string Objective,
    string FrameCapAdvice,
    string LowLatencyAdvice,
    string VrrAndVsyncAdvice,
    string TradeoffWarning
);

public static class IntelligenceEngine
{
    public static IReadOnlyList<ArchitectureInsight> AnalyzeArchitecture(SystemSnapshot snap)
    {
        var insights = new List<ArchitectureInsight>();

        // 1. CPU & Scheduler
        if (snap.Cpu.Arch.Equals("ARM64", StringComparison.OrdinalIgnoreCase))
        {
            insights.Add(new ArchitectureInsight("CPU & Scheduler", "ARM64 / Snapdragon X", ConfidenceLevel.Alta,
                "Aplicações x86/x64 dependem de tradução; priorizar binários ARM64 nativos.",
                "Manter gerenciamento energético ARM64 nativo e drivers OEM.",
                "Não aplicar tweaks x86/BCD nem alterar C-states em ARM64."));
        }
        else if (snap.Cpu.IsDualCcdX3D)
        {
            insights.Add(new ArchitectureInsight("CPU & Scheduler", $"AMD {snap.Cpu.MicroArch} X3D Dual-CCD", ConfidenceLevel.Alta,
                "Apenas um CCD contém 3D V-Cache; escalonamento incorreto entre CCDs eleva latência cross-CCD.",
                $"Manter plano Balanced, chipset AMD atualizado e amd3dvcacheSvc ({(snap.Cpu.Amd3DVCacheServiceRunning ? "ativo" : "verificar")}) + Xbox Game Bar.",
                "Nunca remover Xbox Game Bar nem forçar unpark 100% / Alto Desempenho globalmente."));
        }
        else if (snap.Cpu.IsX3D)
        {
            insights.Add(new ArchitectureInsight("CPU & Scheduler", $"AMD {snap.Cpu.MicroArch} X3D Single-CCD", ConfidenceLevel.Alta,
                "Cache L3 empilhado atenua gargalos de memória; sensível a limites térmicos.",
                "Preservar Balanced/CPPC e validar temperaturas sob carga.",
                "Não desativar SMT nem C-states globais."));
        }
        else if (snap.Cpu.IsIntelHybrid)
        {
            insights.Add(new ArchitectureInsight("CPU & Scheduler", $"Intel Híbrido P+E ({snap.Cpu.HybridConfidence})", snap.Cpu.HybridConfidence,
                "Thread Director depende do escalonador do Windows 11 para alocar P-cores aos jogos.",
                "Manter plano Balanced e verificar microcódigo BIOS atualizado.",
                "Não desativar E-cores nem forçar Core Unpark universal."));
        }
        else
        {
            insights.Add(new ArchitectureInsight("CPU & Scheduler", $"{snap.Cpu.Vendor} {snap.Cpu.MicroArch} ({snap.Cpu.Cores}C/{snap.Cpu.Threads}T)",
                snap.Cpu.Cores > 0 ? ConfidenceLevel.Media : ConfidenceLevel.Indeterminado,
                snap.IsLaptop ? "Envelope térmico compartilhado CPU/GPU limita clocks sustentados." : "Separar CPU-bound vs GPU-bound no PresentMon antes de ajustar energia.",
                snap.IsLaptop ? "Preservar perfil OEM/Balanced." : "Avaliar ESS-01/ESS-02 e HAGS A/B apenas se medido.",
                "Nunca aplicar alterações globais de BCD timers ou desligar SMT sem benchmark."));
        }

        // 2. GPU & API
        var gpu = snap.Gpus.FirstOrDefault();
        if (gpu is not null)
        {
            bool isArc = gpu.Vendor.Equals("Intel", StringComparison.OrdinalIgnoreCase) && gpu.IsDiscrete;
            insights.Add(new ArchitectureInsight("GPU & API", $"{gpu.Name} (Driver {gpu.DriverVersion})", gpu.RebarConfidence,
                isArc ? "Intel Arc requer Resizable BAR na BIOS e atenção à tradução DX11."
                      : gpu.IsDiscrete ? "Distinguir GPU Busy >=95% (GPU-bound) de CPU-bound antes de ajustar filas."
                                       : "GPU integrada compartilha largura de banda da RAM do sistema.",
                gpu.Vendor.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase) ? "Preferir NVIDIA Reflex nativo e validar HAGS com 5+ execuções PresentMon."
                : gpu.Vendor.Equals("AMD", StringComparison.OrdinalIgnoreCase) ? "Verificar Smart Access Memory e Anti-Lag 2 nativo."
                : "Validar Resizable BAR ativo na BIOS e driver Intel Arc WHQL.",
                "Não limpar caches de shader indiscriminadamente nem assumir que driver mais recente é universal."));
        }

        // 3. Memory
        if (snap.Dimms.Count > 0)
        {
            bool underclocked = snap.Dimms.Any(d => d.RatedMTs > 0 && d.ConfiguredMTs > 0 && d.ConfiguredMTs < d.RatedMTs);
            bool singleChannel = snap.Dimms.Count == 1;
            insights.Add(new ArchitectureInsight("Memória RAM",
                $"{snap.RamTotalGB:0.#} GB · {snap.Dimms.Count} módulo(s) {snap.Dimms[0].MemoryType} @ {snap.Dimms[0].ConfiguredMTs} MT/s",
                ConfidenceLevel.Alta,
                singleChannel ? "Single-channel detectado (1 módulo): reduz largura de banda pela metade."
                : underclocked ? "Frequência configurada abaixo do nominal SMBIOS (XMP/EXPO possivelmente desligado)."
                : "Múltiplos módulos na velocidade nominal declarada.",
                underclocked ? "Avaliar XMP/EXPO na BIOS mantendo estabilidade." : "Manter Memory Compression e arquivo de paginação ativos.",
                "Nunca desligar Memory Compression apenas por quantidade de RAM."));
        }

        // 4. Display & VRR
        var mon = snap.Monitors.FirstOrDefault();
        if (mon is not null)
        {
            int? hz = mon.ActiveHz is > 0 ? mon.ActiveHz : null;
            insights.Add(new ArchitectureInsight("Display & VRR", $"{mon.Name} ({mon.Resolution} @ {mon.ActiveHz?.ToString() ?? "?"} Hz)",
                mon.EdidAvailable && hz.HasValue ? ConfidenceLevel.Alta : ConfidenceLevel.Baixa,
                !hz.HasValue ? "A frequência ativa não está disponível neste inventário; não é possível recomendar um limite de FPS para este monitor."
                : hz.Value >= 360 ? "Frequência alta detectada; avalie a regularidade dos quadros antes de ajustar polling ou limite de FPS."
                : "Frequência ativa consultada. Compare limites de FPS somente dentro da faixa VRR informada para o monitor.",
                !hz.HasValue
                    ? "Consulte Configurações do Windows > Sistema > Tela > Tela avançada para confirmar a frequência ativa."
                    : "Confirme a faixa VRR do monitor e compare configurações no mesmo cenário; este inventário não mede input-to-photon.",
                "Não declarar input-to-photon físico como medido sem hardware óptico (LDAT)."));
        }

        // 5. Network
        var net = snap.NetworkAdapters.FirstOrDefault();
        if (net is not null)
        {
            bool hasLanMeasurements = net.GatewayAvgMs.HasValue || net.GatewayJitterMs.HasValue || net.PacketLossPct.HasValue;
            bool lanIssue = (net.GatewayJitterMs ?? 0) > 2.5 || (net.GatewayAvgMs ?? 0) > 5.0 || (net.PacketLossPct ?? 0) > 0;
            bool ispIssue = hasLanMeasurements && net.GatewayAvgMs.HasValue && net.PublicPingMs is > 35.0 && !lanIssue;
            insights.Add(new ArchitectureInsight("Rede", $"{net.AdapterName} ({net.Kind} · {net.LinkSpeed})",
                hasLanMeasurements ? ConfidenceLevel.Media : ConfidenceLevel.Indeterminado,
                lanIssue ? $"Jitter/latência alta na LAN ({net.GatewayAvgMs:0.0} ms / jitter {net.GatewayJitterMs:0.0} ms): possível Wi-Fi, cabo ou bufferbloat."
                : ispIssue ? $"Gateway local em {net.GatewayAvgMs:0.0} ms e rota externa em {net.PublicPingMs:0.0} ms. A medição não distingue operadora de servidor remoto."
                : hasLanMeasurements
                    ? $"Sem elevação detectada nas métricas locais disponíveis (gateway {net.GatewayAvgMs?.ToString("0.0") ?? "indisponível"} ms, jitter {net.GatewayJitterMs?.ToString("0.0") ?? "indisponível"} ms, perda {net.PacketLossPct?.ToString("0.0") ?? "indisponível"}%)."
                    : "Não há medição atual de latência, jitter ou perda. O estado da rede é desconhecido.",
                net.Kind.Equals("Wi-Fi", StringComparison.OrdinalIgnoreCase) ? "Priorizar cabo Ethernet para jogos competitivos." : "Preservar TCP Auto-Tuning e IPv4/IPv6; usar PRI-02 para evitar P2P.",
                "Nunca prometer redução de ping de servidor alterando TcpAckFrequency ou Registro."));
        }

        return insights;
    }

    public static GoalProfilePlan BuildGoalProfilePlan(SystemSnapshot snap, GoalProfile goal)
    {
        bool refreshRateAvailable = snap.Monitors.FirstOrDefault()?.ActiveHz is > 0;

        return goal switch
        {
            GoalProfile.ProdutividadeEstavel => new GoalProfilePlan(
                goal,
                "Preservar estabilidade, consumo equilibrado e comportamento previsível no trabalho.",
                "Mantenha limites padrão; ajuste somente depois de identificar uma necessidade medida.",
                "Priorize resposta consistente sem desativar recursos de economia ou segurança.",
                refreshRateAvailable
                    ? "Mantenha a frequência ativa detectada; ajuste VRR apenas para resolver um problema observado."
                    : "A frequência ativa do monitor não foi detectada; nenhuma orientação específica de VRR foi inferida.",
                "Este plano é consultivo. Não aplica mudanças e não mede produtividade nem estabilidade por conta própria."),
            GoalProfile.MaximumFps => new GoalProfilePlan(
                goal,
                "Maximizar quadros renderizados por segundo (FPS médio).",
                "Sem teto rígido de FPS, aceitando maior carga se GPU atingir 99%.",
                "Evitar cortar fila de renderização se o cenário for CPU-bound.",
                "V-Sync desligado; VRR desacoplado acima da janela do monitor.",
                "GPU saturada em 99% sem Reflex pode elevar latência de entrada comparado a Competitive Low Latency."),
            GoalProfile.CompetitiveLowLatency => new GoalProfilePlan(
                goal,
                "Minimizar fila de renderização e variância de resposta.",
                "Use Reflex ou Anti-Lag 2 no jogo, se disponível. Considere limitar FPS somente após verificar saturação da GPU e comparar o resultado.",
                "Reflex / Anti-Lag 2 nativo no jogo (não forçar Ultra sem medir).",
                refreshRateAvailable
                    ? "Se usar VRR, confirme a faixa ativa do monitor e avalie sincronização no mesmo cenário."
                    : "Frequência ativa do monitor indisponível; não é possível sugerir um limite específico para VRR.",
                "Limitar FPS pode reduzir o pico; valide frametime e resposta antes de manter a alteração."),
            _ => new GoalProfilePlan(
                goal,
                refreshRateAvailable
                    ? "Equilibrar resposta e fluidez com base na frequência ativa detectada."
                    : "Equilibrar resposta e fluidez; a frequência ativa do monitor não foi detectada.",
                refreshRateAvailable
                    ? "Defina o limite dentro da faixa VRR documentada para o monitor e compare no mesmo cenário."
                    : "Confirme a frequência ativa e a faixa VRR no Windows ou no manual do monitor antes de definir um limite.",
                "Reflex / Anti-Lag 2 ativo.",
                "G-SYNC/FreeSync + V-Sync no painel apenas como trava superior dentro da janela VRR.",
                "A faixa VRR e o suporte a LFC dependem do monitor; o inventário atual não confirma esses limites.")
        };
    }

    public enum NetworkContextProfile
    {
        JogosCompetitivosCabo,
        JogosWifi,
        StreamingUpload,
        DownloadEstabilidade,
        BaixaLatencia,
        DiagnosticoProblema
    }

    public sealed record NetworkDiagnosisCard(
        NetworkContextProfile Profile,
        string Title,
        string Diagnosis,
        IReadOnlyList<string> Recommendations,
        string TradeoffWarning
    );

    public sealed record AiCommandBreakdown(
        string DisplayTitle,
        string CommandOrKey,
        string WhatItDoes,
        string WhatItModifies,
        string ExpectedBenefit,
        string Risks,
        string CompatibilityWithThisPc,
        string EvidenceAndBasis,
        string HowToRevert
    );

    public sealed record AiHardwareFinding(
        string Title,
        string Observation,
        string HowToTest
    );

    public sealed record AiConsultationReport(
        string Summary,
        string ScientificVsHypothesisNote,
        string SafetyBoundaryNotice,
        IReadOnlyList<AiCommandBreakdown> CommandBreakdowns,
        IReadOnlyList<string> RecommendedNextSteps,
        IReadOnlyList<string> AvoidList,
        IReadOnlyList<AiHardwareFinding> HardwareFindings
    );

    public static NetworkDiagnosisCard AnalyzeNetworkEnvironment(SystemSnapshot snap, NetworkContextProfile profile)
    {
        var net = snap.NetworkAdapters.FirstOrDefault();
        if (net is null)
        {
            return new NetworkDiagnosisCard(
                profile,
                "Sem adaptador de rede ativo",
                "Nenhum adaptador Ethernet ou Wi-Fi operacional detectado no snapshot atual.",
                new[] { "Verifique cabo de rede, driver ou conectividade Wi-Fi no Windows e recarregue o snapshot." },
                "Nenhuma alteração automática recomendada sem adaptador conectado.");
        }

        bool isWifi = net.Kind.Equals("Wi-Fi", StringComparison.OrdinalIgnoreCase);
        bool hasLanMeasurements = net.GatewayAvgMs.HasValue || net.GatewayJitterMs.HasValue || net.PacketLossPct.HasValue;
        bool lanAlert = (net.GatewayJitterMs ?? 0) > 2.5 || (net.GatewayAvgMs ?? 0) > 5.0 || (net.PacketLossPct ?? 0) > 0;
        bool ispAlert = hasLanMeasurements && net.GatewayAvgMs.HasValue && net.PublicPingMs is > 35.0 && !lanAlert;

        string diag = lanAlert
            ? $"Oscilação detectada ainda na rede local ({net.GatewayAvgMs?.ToString("0.0") ?? "?"} ms, jitter {net.GatewayJitterMs?.ToString("0.0") ?? "?"} ms, perda {net.PacketLossPct?.ToString("0.0") ?? "0"}%). Causa local provável antes da operadora."
            : ispAlert
                ? $"Gateway local em {net.GatewayAvgMs:0.0} ms e rota externa em {net.PublicPingMs:0.0} ms. Essa medição não distingue operadora de servidor remoto."
                : hasLanMeasurements
                    ? $"Sem elevação detectada nas métricas locais disponíveis (gateway {net.GatewayAvgMs?.ToString("0.0") ?? "indisponível"} ms, jitter {net.GatewayJitterMs?.ToString("0.0") ?? "indisponível"} ms, perda {net.PacketLossPct?.ToString("0.0") ?? "indisponível"}%)."
                    : "Não há medição atual de latência, jitter ou perda. O estado da rede é desconhecido.";

        var recs = new List<string>();
        string warning;

        switch (profile)
        {
            case NetworkContextProfile.JogosCompetitivosCabo:
                if (isWifi) recs.Add("Interface ativa é Wi-Fi: utilize cabo Cat5e/Cat6 para estabilidade competitiva.");
                recs.Add("Avaliar NET-01 (Desativar EEE em desktop cabeado) e NET-02 (RSS ativo).");
                recs.Add("Aplicar PRI-02 se Windows Update P2P estiver competindo com banda de jogo.");
                warning = "Alterar Registro de TCP/IP nunca reduz ping físico de servidor distante.";
                break;

            case NetworkContextProfile.JogosWifi:
                recs.Add("Priorizar banda 5 GHz / 6 GHz e verificar força de sinal.");
                recs.Add("Se houver jitter alto no Wi-Fi, testar NET-07 (RSC no Wi-Fi) em comparação A/B.");
                warning = "Wi-Fi está sujeito a interferência de rádio; cabo Ethernet continua superior para competitivo.";
                break;

            case NetworkContextProfile.StreamingUpload:
                recs.Add("Manter Interrupt Moderation e RSS ativos (NET-02) para throughput estável.");
                recs.Add("Garantir TCP Auto-Tuning em Normal (NET-03).");
                warning = "Desligar offloads ou moderação de interrupções em uploads pesados aumenta uso de CPU.";
                break;

            case NetworkContextProfile.DownloadEstabilidade:
                recs.Add("Preservar TCP Auto-Tuning = normal (NET-03) e RSS ativo (NET-02).");
                recs.Add("Checar MTU padrão via NET-04 (1500 Ethernet / 1492 PPPoE).");
                warning = "Scripts que desligam autotuninglevel reduzem drasticamente a taxa de download em fibra.";
                break;

            case NetworkContextProfile.BaixaLatencia:
                recs.Add("Garantir 0% de perda na LAN antes de testar ajustes finos.");
                recs.Add("Testar Interrupt Moderation (NET-06) apenas com medição antes/depois e sem downloads paralelos.");
                warning = "Desativar Interrupt Moderation eleva interrupções DPC/CPU.";
                break;

            default:
                recs.Add("Executar auditoria NCSI/IPv6 (NET-05 / L01 / L02) para corrigir falso aviso 'sem internet'.");
                recs.Add("Verificar MTU (NET-04) e DNS ativos.");
                warning = "Não desative IPv6 globalmente (DisabledComponents=255): quebra serviços Xbox e Windows.";
                break;
        }

        return new NetworkDiagnosisCard(profile, profile.ToString(), diag, recs, warning);
    }

    public enum NetworkUseFocus
    {
        JogosCompetitivos,
        UsoGeral
    }

    public sealed record BufferbloatAssessment(
        string Grade,
        double? IdleLatencyMs,
        double? LoadedLatencyMs,
        double? DeltaMs,
        string Diagnosis,
        string MitigationScope
    );

    public sealed record NetworkEvidenceSuggestion(
        string Id,
        string FeatureName,
        string? CatalogId,
        string CompetitiveRecommendation,
        string GeneralUseRecommendation,
        string ActiveVerdict,
        string HardwareCompatibility,
        EvidenceGrade Evidence,
        string Rationale,
        bool CanApplySafely
    );

    public sealed record NetworkIntelligenceReport(
        NetworkUseFocus FocusMode,
        string AdapterSummary,
        string HardwareClass,
        string LatencyIsolationSummary,
        BufferbloatAssessment Bufferbloat,
        IReadOnlyList<NetworkEvidenceSuggestion> Suggestions,
        IReadOnlyList<string> HonestLimitations
    );

    public static BufferbloatAssessment EvaluateBufferbloat(NetworkSummary net)
    {
        double? idle = net.PublicPingMs ?? net.GatewayAvgMs;
        double? loaded = net.LoadedPublicPingMs ?? net.LoadedGatewayMs;
        double? delta = net.BufferbloatDeltaMs.HasValue
            ? Math.Round(net.BufferbloatDeltaMs.Value, 1)
            : (idle.HasValue && loaded.HasValue ? Math.Round(Math.Max(0, loaded.Value - idle.Value), 1) : null);

        if (!delta.HasValue)
        {
            return new BufferbloatAssessment("Não medido", idle, loaded, null,
                "Não há medição simultânea sob carga (upload/download ativo) neste snapshot para quantificar bufferbloat.",
                "Indeterminado");
        }

        string grade = delta.Value < 5 ? "Mínimo (A)"
            : delta.Value < 20 ? "Controlado (B)"
            : delta.Value < 50 ? "Moderado (C)"
            : "Severo (D)";

        string scope = delta.Value >= 20
            ? (net.Kind.Equals("Wi-Fi", StringComparison.OrdinalIgnoreCase) ? "LAN / Cabo local" : "Roteador / SQM (fora do Windows)")
            : "Adequado";

        string diag = delta.Value >= 50
            ? $"Bufferbloat severo (+{delta.Value:0.0} ms sob carga). Filas grandes no roteador não são corrigidas por Registro do Windows; requer SQM/CAKE/FQ-CoDel no roteador."
            : delta.Value >= 20
                ? $"Enfileiramento perceptível (+{delta.Value:0.0} ms sob carga). Considere SQM/QoS no roteador."
                : $"Variação controlada sob carga (+{delta.Value:0.0} ms).";

        return new BufferbloatAssessment(grade, idle, loaded, delta.Value, diag, scope);
    }

    public static NetworkIntelligenceReport AnalyzeNetworkIntelligence(SystemSnapshot snap, NetworkUseFocus focusMode)
    {
        var net = snap.NetworkAdapters.FirstOrDefault();
        if (net is null)
        {
            return new NetworkIntelligenceReport(
                focusMode,
                "Nenhum adaptador ativo",
                "Indeterminado",
                "Nenhum adaptador de rede ativo detectado no snapshot.",
                new BufferbloatAssessment("Não medido", null, null, null, "Aguardando coleta de rede.", "Indeterminado"),
                Array.Empty<NetworkEvidenceSuggestion>(),
                new[] { "Sem leitura do adaptador real, nenhuma recomendação de RSS, EEE ou Interrupt Moderation é ativada." }
            );
        }

        bool isWifi = net.Kind.Equals("Wi-Fi", StringComparison.OrdinalIgnoreCase);
        string hwClass = isWifi ? "Wi-Fi" : (snap.IsLaptop ? "Notebook Ethernet" : "Desktop Ethernet");
        bool hasLanMeasurements = net.GatewayAvgMs.HasValue || net.GatewayJitterMs.HasValue || net.PacketLossPct.HasValue;
        bool lanAlert = (net.GatewayJitterMs ?? 0) > 2.5 || (net.GatewayAvgMs ?? 0) > 5.0 || (net.PacketLossPct ?? 0) > 0;
        bool ispAlert = hasLanMeasurements && net.GatewayAvgMs.HasValue && net.PublicPingMs is > 35.0 && !lanAlert;

        string isolation = lanAlert
            ? $"Instabilidade na LAN ({net.GatewayAvgMs?.ToString("0.0") ?? "?"} ms, jitter {net.GatewayJitterMs?.ToString("0.0") ?? "?"} ms). Corrija cabo/Wi-Fi antes do Windows."
            : ispAlert
                ? $"Gateway local em {net.GatewayAvgMs:0.0} ms e rota externa em {net.PublicPingMs:0.0} ms. A medição não distingue operadora de servidor remoto."
                : hasLanMeasurements
                    ? $"Sem elevação nas métricas locais disponíveis (gateway {net.GatewayAvgMs?.ToString("0.0") ?? "indisponível"} ms, jitter {net.GatewayJitterMs?.ToString("0.0") ?? "indisponível"} ms, perda {net.PacketLossPct?.ToString("0.0") ?? "indisponível"}%)."
                    : "Sem medições locais atuais de latência, jitter ou perda; a estabilidade da rede é desconhecida.";

        var bb = EvaluateBufferbloat(net);
        int cores = snap.Cpu.Cores > 0 ? snap.Cpu.Cores : 4;
        bool rssSupported = cores >= 2;
        bool intModSupported = !isWifi && net.InterruptModerationSupported != false;
        bool intModCompat = intModSupported && !snap.IsLaptop && cores >= 6;

        var suggestions = new List<NetworkEvidenceSuggestion>
        {
            new("NI-RSS", "Receive Side Scaling (RSS)", "NET-02",
                "Manter ATIVO para distribuir pacotes entre núcleos e evitar picos DPC.",
                "Manter ATIVO para throughput estável em downloads e streaming.",
                !rssSupported ? "Incompatível neste hardware" : (net.RssEnabled == false ? "Recomendado" : net.RssEnabled == true ? "Manter Padrão" : "Dados insuficientes"),
                $"Compatível com {net.AdapterName} ({cores} núcleos CPU{(net.RssMaxQueues.HasValue ? $", {net.RssMaxQueues} filas RSS" : "")}).",
                EvidenceGrade.A,
                "Documentação Microsoft NDIS comprova escalonamento seguro de filas de rede.",
                rssSupported && net.RssEnabled == false),

            new("NI-INTMOD", "Interrupt Moderation", "NET-06",
                "Opcional em Teste A/B para desktop Ethernet >=6 núcleos; reduz micro-atraso com maior carga DPC/CPU.",
                "Manter ATIVO / Moderado para eficiência de CPU em downloads e streaming.",
                isWifi || snap.IsLaptop ? "Incompatível neste hardware" : (focusMode == NetworkUseFocus.JogosCompetitivos ? (intModCompat ? "Opcional (Teste A/B)" : "Incompatível neste hardware") : "Manter Padrão"),
                isWifi ? "Desaconselhado em Wi-Fi." : snap.IsLaptop ? "Bloqueado em notebook." : $"Hardware {(intModCompat ? "elegível" : "limitado")} ({cores}C, atual: {net.InterruptModeration ?? "Padrão"}).",
                focusMode == NetworkUseFocus.JogosCompetitivos ? EvidenceGrade.D : EvidenceGrade.B,
                "Uso Geral beneficia-se de moderação agrupada (Grau B); ganho competitivo é marginal e exige benchmark A/B (Grau D).",
                focusMode == NetworkUseFocus.JogosCompetitivos && intModCompat),

            new("NI-EEE", "Energy-Efficient Ethernet (EEE)", "NET-01",
                "Desativar em Ethernet cabeado de desktop se ativo.",
                "Preservar ativo para economia energética em uso geral.",
                isWifi || snap.IsLaptop ? "Incompatível neste hardware" : (focusMode == NetworkUseFocus.JogosCompetitivos && net.EeeEnabled == true ? "Recomendado" : "Manter Padrão"),
                isWifi ? "Exclusivo de Ethernet." : snap.IsLaptop ? "Preservado em notebook." : $"Elegível em desktop Ethernet ({net.AdapterName}).",
                focusMode == NetworkUseFocus.JogosCompetitivos ? EvidenceGrade.C : EvidenceGrade.A,
                "Pausas 802.3az LPI economizam watts em repouso mas podem despertar com pequeno atraso em pacotes espaçados.",
                !isWifi && !snap.IsLaptop && focusMode == NetworkUseFocus.JogosCompetitivos && net.EeeEnabled == true)
        };

        return new NetworkIntelligenceReport(
            focusMode,
            $"{net.AdapterName} ({net.Kind} · {net.LinkSpeed} · Driver {net.DriverVersion})",
            hwClass,
            isolation,
            bb,
            suggestions,
            new[]
            {
                "Tweaks locais no Windows não reduzem distância física até o servidor nem corrigem rota da operadora.",
                "Bufferbloat sob carga exige SQM/CAKE/FQ-CoDel no roteador."
            }
        );
    }

    public static AiConsultationReport ConsultHardwareSpecialist(SystemSnapshot snap, string question, string? focusItemId = null,
        MemorySnapshot? memorySnapshot = null, HardwareSensorSnapshot? sensorSnapshot = null,
        ConsultationPerformanceEvidence? recentPerformanceEvidence = null)
    {
        var evals = CatalogRepository.Evaluate(snap).Select(item => item.ForDisplay());
        var breakdowns = new List<AiCommandBreakdown>();
        bool focusedRequest = !string.IsNullOrWhiteSpace(focusItemId);
        bool generalQuestion = IsGeneralConsultationQuestion(question);
        bool targetedHardwareTestQuestion = IsTargetedHardwareTestQuestion(question);
        bool questionMatched = focusedRequest;

        if (focusedRequest)
        {
            var match = evals.FirstOrDefault(e => e.Item.Id.Equals(focusItemId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                breakdowns.Add(ToAiBreakdown(match, snap));
        }
        else if (generalQuestion)
        {
            foreach (var ev in evals.Where(e => e.Applies && e.Needed).Take(3))
                breakdowns.Add(ToAiBreakdown(ev, snap));
        }
        else if (!targetedHardwareTestQuestion)
        {
            string[] keywords = GetConsultationKeywords(question);
            var relevant = evals
                .Select(e => new { Evaluation = e, Score = ScoreConsultationMatch(e.Item, keywords) })
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Evaluation.Applies)
                .ThenByDescending(x => x.Evaluation.Needed)
                .Take(3)
                .ToArray();
            questionMatched = relevant.Length > 0;
            foreach (var match in relevant)
                breakdowns.Add(ToAiBreakdown(match.Evaluation, snap));
        }

        var nextSteps = breakdowns
            .Where(b => !b.CompatibilityWithThisPc.StartsWith("Não se aplica", StringComparison.OrdinalIgnoreCase))
            .Select(b => b.DisplayTitle)
            .ToList();

        var avoid = new List<string>
        {
            "Não desative a manutenção do SSD, as atualizações, a proteção do Windows nem serviços essenciais.",
            "Evite forçar temporizadores ou um plano de energia global sem testes específicos para este computador."
        };

        string summary = !questionMatched && !generalQuestion
            ? "Não encontrei uma recomendação ligada a essa pergunta no catálogo local. Tente perguntar sobre jogos, rede, privacidade ou memória."
            : breakdowns.Count == 0
                ? "Não encontrei ajustes pendentes que precisem de revisão."
                : $"Encontrei {breakdowns.Count} sugestão(ões) relacionadas para você revisar. Nenhuma alteração foi feita.";
        if (!questionMatched && !generalQuestion)
            nextSteps.Add("Tente perguntar sobre jogos, rede, privacidade ou memória.");
        else if (nextSteps.Count == 0)
            nextSteps.Add("Nenhuma mudança pendente foi encontrada no catálogo.");

        IReadOnlyList<AiHardwareFinding> hardwareFindings = BuildHardwareFindings(snap, question, memorySnapshot, sensorSnapshot, recentPerformanceEvidence);
        if (hardwareFindings.Count > 0 && !focusedRequest)
        {
            questionMatched = true;
            if (nextSteps.Count == 0 || nextSteps.SequenceEqual(new[] { "Tente perguntar sobre jogos, rede, privacidade ou memória." }))
            {
                nextSteps.Clear();
                nextSteps.Add("Siga o roteiro de teste da seção de hardware e compare um componente por vez.");
            }
            summary = IsBottleneckQuestion(question)
                ? "Posso apontar suspeitas a partir do inventário, mas um snapshot não confirma gargalo. Use os testes abaixo para separar CPU, GPU e memória."
                : "Encontrei orientações para o tema da sua pergunta, com dados disponíveis neste computador e testes seguros para confirmar.";
        }

        return new AiConsultationReport(
            Summary: summary,
            ScientificVsHypothesisNote: "O relatório separa configurações confirmadas de sugestões que dependem de testes comparativos. Uma recomendação não comprova ganho de desempenho.",
            SafetyBoundaryNotice: "O consultor apenas explica opções. Ele não executa comandos nem altera o Windows.",
            CommandBreakdowns: breakdowns,
            RecommendedNextSteps: nextSteps,
            AvoidList: avoid,
            HardwareFindings: hardwareFindings
        );
    }

    private static IReadOnlyList<AiHardwareFinding> BuildHardwareFindings(SystemSnapshot snap, string question,
        MemorySnapshot? memorySnapshot, HardwareSensorSnapshot? sensorSnapshot,
        ConsultationPerformanceEvidence? recentPerformanceEvidence)
    {
        string q = NormalizeConsultationText(question);
        bool cpu = ContainsAny(q, "cpu", "processador", "ryzen", "intel", "nucleo", "thread", "clock");
        bool gpu = ContainsAny(q, "gpu", "placa de video", "placa de grafico", "video", "grafica", "nvidia", "radeon", "fps", "quadro");
        bool ram = ContainsAny(q, "ram", "memoria", "ddr", "xmp", "expo", "dual channel", "canal", "pente");
        bool storage = ContainsAny(q, "ssd", "nvme", "hd", "disco", "armazenamento", "carregamento", "loadings") ||
            ContainsAny(q, "saude", "saudavel", "smart", "falha prevista") && ContainsAny(q, "unidade", "armazenamento", "hd", "ssd", "nvme", "disco");
        bool network = ContainsAny(q, "internet", "rede", "wifi", "wi fi", "ethernet", "ping", "latencia", "jitter");
        bool temperature = ContainsAny(q, "temperatura", "temperaturas", "quente", "esquentando", "termico", "thermal", "aquecimento");
        bool sensorQuestion = ContainsAny(q, "sensor", "nao aparece", "nao funciona", "indisponivel", "dados faltando");
        bool display = ContainsAny(q, "monitor", "tela", "hz", "resolucao", "vrr", "freesync", "gsync");
        bool boardOrFirmware = ContainsAny(q, "placa mae", "bios", "chipset", "firmware");
        bool coolingOrPower = ContainsAny(q, "fonte", "watt", "alimentacao", "cooler", "ventoinha", "refrigeracao", "gabinete");
        bool drivers = ContainsAny(q, "driver", "drivers", "atualizar driver");
        bool startup = ContainsAny(q, "inicializacao", "iniciar o windows", "demora para ligar", "demora para iniciar", "boot lento", "apps abrindo", "programas abrindo");
        bool crash = ContainsAny(q, "tela azul", "fecha sozinho", "fechando sozinho", "crash", "reinicia sozinho", "travando", "travamento", "congelando");
        bool upgrade = ContainsAny(q, "upgrade", "atualizar pecas", "qual peca", "qual componente", "o que trocar", "o que devo trocar", "melhor upgrade");
        bool bottleneck = IsBottleneckQuestion(question);
        bool testing = ContainsAny(q, "testar", "teste", "benchmark", "medir", "comparar", "como vejo", "como saber", "como descobrir", "validar");
        bool hasSpecificTopic = cpu || gpu || ram || storage || network || temperature || sensorQuestion || display ||
            boardOrFirmware || coolingOrPower || drivers || startup;
        bool broad = bottleneck || (!hasSpecificTopic && (testing || ContainsAny(q, "hardware", "meu pc", "meu computador", "desempenho geral", "lentidao", "travamento", "engasgo")));
        bool gameOrNetwork = ContainsAny(q, "jogo", "jogos", "internet", "rede", "lag", "ping", "online");
        if (broad)
        {
            cpu = gpu = ram = storage = true;
            if (snap.NetworkAdapters.Count > 0 && (gameOrNetwork || network || bottleneck || testing)) network = true;
        }

        var findings = new List<AiHardwareFinding>();
        var insights = AnalyzeArchitecture(snap);
        if (cpu)
        {
            ArchitectureInsight? insight = insights.FirstOrDefault(i => i.Subsystem.StartsWith("CPU", StringComparison.OrdinalIgnoreCase));
            findings.Add(new AiHardwareFinding("Processador", $"Detectado: {snap.Cpu.Name} · {snap.Cpu.Cores} núcleos / {snap.Cpu.Threads} threads. {insight?.BottleneckAnalysis ?? "O inventário não trouxe uma conclusão específica sobre o processador."}",
                "Em um jogo ou tarefa que apresente o problema, repita a mesma cena e acompanhe uso por núcleo, clock e frametime. Reduzir a resolução costuma aliviar a GPU; se o FPS quase não mudar e alguns núcleos ficarem muito ocupados, pode haver limite de CPU. Isso é indício, não prova isolada."));
        }
        if (gpu)
        {
            GpuInfo? card = snap.Gpus.FirstOrDefault();
            ArchitectureInsight? insight = insights.FirstOrDefault(i => i.Subsystem.StartsWith("GPU", StringComparison.OrdinalIgnoreCase));
            findings.Add(new AiHardwareFinding("Placa de vídeo", card is null ? "Nenhuma GPU foi identificada neste inventário." : $"Detectada: {card.Name} · driver {card.DriverVersion}. {insight?.BottleneckAnalysis ?? "O inventário estático não mede a carga da GPU durante um jogo."}",
                "Repita a mesma cena com as mesmas configurações e observe GPU Busy/uso da GPU e frametime. Se a GPU ficar perto de 95–100% e reduzir a resolução elevar o FPS, há sinal de limite gráfico. Registre pelo menos cinco execuções por configuração."));
        }
        if (ram)
        {
            string dimm = snap.Dimms.Count == 0 ? "Velocidade e canais não foram confirmados pelo inventário." :
                $"{snap.Dimms.Count} módulo(s); configuração reportada: {snap.Dimms[0].ConfiguredMTs} MT/s ({snap.Dimms[0].MemoryType}).";
            string live = memorySnapshot is null ? " A leitura de uso atual da RAM ainda não foi coletada na aba Memória." :
                $" Na leitura de {memorySnapshot.CapturedAtUtc.ToLocalTime():HH:mm}, havia {MemoryMetrics.FormatBytes(memorySnapshot.AvailablePhysicalBytes)} disponíveis e {MemoryMetrics.FormatBytes(memorySnapshot.CommitBytes)} comprometidos; é uma amostra pontual.";
            findings.Add(new AiHardwareFinding("Memória RAM", $"Total detectado: {snap.RamTotalGB:0.#} GB. {dimm}{live}",
                "Reproduza o problema e consulte Memória no Gerenciador de Tarefas. Observe memória disponível, comprometida e falhas graves por segundo no Monitor de Recursos. Não desative compressão de memória nem arquivo de paginação; pouca memória livre sozinha não prova gargalo."));
        }
        if (storage)
        {
            string disks = snap.Disks.Count == 0 ? "Nenhum disco foi identificado." : string.Join("; ", snap.Disks.Take(3).Select(d =>
            {
                StorageReliabilityInfo? counters = snap.StorageReliability.FirstOrDefault(x => x.DeviceId.Equals(d.Id, StringComparison.OrdinalIgnoreCase));
                NvmeSmartHealthInfo? nvme = snap.NvmeHealth.FirstOrDefault(x => x.DeviceId.Equals(d.Id, StringComparison.OrdinalIgnoreCase));
                string health = d.HealthStatus switch
                {
                    "Healthy" => "saúde normal informada pelo Windows",
                    "Warning" => "aviso de saúde do Windows",
                    "Unhealthy" => "falha reportada pelo Windows",
                    _ => "saúde indisponível"
                };
                string temperature = nvme?.TemperatureC is int smartTemperature ? $"{smartTemperature} °C" :
                    d.TemperatureC is double deviceTemperature ? $"{deviceTemperature:0.#} °C" :
                    counters?.TemperatureC is int counterTemperature ? $"{counterTemperature} °C" : "temperatura indisponível";
                string failure = d.WindowsFailurePredicted == true ? "; previsão de falha sinalizada" : string.Empty;
                string wear = nvme?.PercentageUsed is byte used ? $"; vida usada informada {used}%" :
                    counters?.WearPercent is int reportedWear ? $"; desgaste informado {reportedWear}%" : string.Empty;
                return $"{d.Model} ({d.BusType}/{d.MediaType}) · {health} · {temperature}{failure}{wear}";
            }));
            string free = snap.SystemDriveFreeGB.HasValue ? $" Espaço livre na unidade do sistema: {snap.SystemDriveFreeGB.Value:0.#} GB." : " Espaço livre não foi consultado.";
            findings.Add(new AiHardwareFinding("Armazenamento", $"Unidades detectadas: {disks}.{free} A saúde e temperatura aparecem somente quando Windows, controlador ou dispositivo fornecem dados interpretáveis; valores ausentes permanecem indisponíveis.",
                "Durante o problema, abra Gerenciador de Tarefas > Desempenho > Disco e observe tempo de resposta e atividade; no Monitor de Recursos, confira fila e processo responsável. Para checar a saúde, compare o estado informado pelo Windows e o SMART oficial do fabricante. Faça backup se houver aviso, erro não corrigido ou previsão de falha."));
        }
        if (network)
        {
            NetworkSummary? net = snap.NetworkAdapters.FirstOrDefault();
            findings.Add(new AiHardwareFinding("Rede", net is null ? "Nenhum adaptador ativo foi identificado." : $"Adaptador ativo: {net.AdapterName} ({net.Kind} · {net.LinkSpeed}). Latência/jitter só são mostrados quando medidos no snapshot.",
                "Compare ping ao gateway e ao servidor do jogo em horário normal e durante o problema; faça uma tentativa por cabo se possível. Perda ou jitter já no gateway aponta para rede local; ping alto apenas no servidor pode ser rota, operadora ou distância. Não há ajuste do Windows que reduza a distância física."));
        }
        if (temperature)
        {
            HardwareSensorReading[] liveTemperatures = sensorSnapshot?.Readings
                .Where(reading => reading.SensorType.Equals("Temperature", StringComparison.OrdinalIgnoreCase) &&
                                  reading.Value is double value && double.IsFinite(value) &&
                                  reading.QualityNote is null &&
                                  !StorageTemperatureMatcher.IsTemperatureThresholdReading(reading))
                .OrderBy(reading => reading.HardwareName, StringComparer.OrdinalIgnoreCase)
                .Take(8).ToArray() ?? [];
            string sensorReadings = liveTemperatures.Length == 0
                ? $"CPU/GPU e outros sensores ao vivo: indisponíveis nesta amostra. {(sensorSnapshot?.Status ?? "Abra Desempenho > Sensores para iniciar uma leitura local.")}"
                : string.Join("; ", liveTemperatures.Select(reading => $"{reading.HardwareName} · {reading.SensorName}: {reading.Value:0.#} {reading.Unit}"));
            string diskTemperatures = snap.Disks.Any(d => d.TemperatureC.HasValue)
                ? $"Discos: {string.Join(", ", snap.Disks.Where(d => d.TemperatureC.HasValue).Select(d => $"{d.Model}: {d.TemperatureC:0.#} °C"))}."
                : "Temperatura dos discos indisponível.";
            string readings = $"Sensores ao vivo: {sensorReadings} {diskTemperatures}";
            findings.Add(new AiHardwareFinding("Temperatura", readings,
                "Use o painel do fabricante ou ferramenta confiável de sensores e acompanhe temperatura, clock e uso ao mesmo tempo durante uma carga real. Compare com os limites do fabricante para o modelo exato. Não conclua superaquecimento apenas pelo uso ou pelo nome do componente."));
        }
        if (sensorQuestion && !temperature)
        {
            string status = sensorSnapshot?.Status ?? "Ainda não há amostra nesta sessão. Abra Desempenho > Sensores ou peça uma nova leitura.";
            string available = sensorSnapshot?.Readings.Count > 0
                ? $" A biblioteca reconheceu {sensorSnapshot.Readings.Count} sensor(es); {sensorSnapshot.Readings.Count(r => r.Value.HasValue)} têm valor nesta amostra."
                : " Nenhum valor de sensor foi confirmado nesta amostra.";
            findings.Add(new AiHardwareFinding("Leituras de sensores", status + available,
                "Use “Atualizar sensores agora” e confira a origem/horário de cada leitura. CPU, GPU e placa-mãe podem exigir driver, permissão ou suporte do fabricante; alguns firmwares não expõem todos os sensores. Se só um componente falhar, os demais continuam sendo coletados. Não trate ausência de leitura como temperatura zero ou prova de defeito."));
        }
        if (display)
        {
            MonitorInfo? monitor = snap.Monitors.FirstOrDefault();
            findings.Add(new AiHardwareFinding("Monitor e fluidez", monitor is null ? "Nenhum monitor foi identificado no snapshot." :
                $"Detectado: {monitor.Name} · {monitor.Resolution} · frequência ativa {monitor.ActiveHz?.ToString() ?? "não informada"} Hz · VRR declarado: {monitor.VrrDeclared}.",
                "Confirme a frequência em Configurações do Windows > Sistema > Tela > Tela avançada. Para comparar fluidez, use a mesma cena e observe FPS, 1% lows e frametime; a leitura do monitor não mede input lag físico."));
        }
        if (boardOrFirmware)
        {
            findings.Add(new AiHardwareFinding("Placa-mãe e BIOS", $"Placa-mãe reportada: {snap.Motherboard}. Versão de BIOS: {snap.BiosVersion}.",
                "Confira a versão e as notas de suporte na página oficial do fabricante da placa-mãe. Atualização de BIOS tem risco de interromper a inicialização; faça somente quando houver uma correção relevante para seu hardware e siga o procedimento do fabricante."));
        }
        if (coolingOrPower)
        {
            findings.Add(new AiHardwareFinding("Fonte e refrigeração", "O inventário do My Tali não identifica com confiança modelo/potência da fonte, fluxo de ar do gabinete nem todos os sensores de ventilação. Não é possível concluir se a fonte está dimensionada apenas pelo nome da CPU e GPU.",
                "Leia a etiqueta da fonte e anote modelo, potência e conectores; compare com as recomendações dos fabricantes da GPU e CPU. Para refrigeração, observe temperaturas e clocks sob carga, além de ruído e fluxo de ar. Evite abrir a fonte ou mexer em componentes energizados."));
        }
        if (drivers)
        {
            string driverSummary = string.Join("; ", snap.Gpus.Take(3).Select(g => $"{g.Name}: {g.DriverVersion}"));
            findings.Add(new AiHardwareFinding("Drivers", string.IsNullOrWhiteSpace(driverSummary) ? "O snapshot não encontrou versões de driver de vídeo para comparar." : $"Versões de vídeo encontradas: {driverSummary}.",
                "Se existe um problema concreto, compare a versão com a página oficial do fabricante do dispositivo ou do computador. Registre a versão atual e altere somente um driver por vez; não atualize apenas por ser mais novo."));
        }
        if (bottleneck)
        {
            if (recentPerformanceEvidence is null)
            {
                findings.Add(new AiHardwareFinding("Gargalo · falta uma captura do jogo",
                    "O inventário mostra quais peças existem, mas não mede qual delas limita um jogo. Ainda não há uma captura PresentMon recente para analisar; a conclusão permanece inconclusiva.",
                    "Em Desempenho > Comparar capturas, registre pelo menos 30 segundos de uma cena repetível com PresentMon. Compare GPU Busy e CPU Busy por quadro; em seguida repita reduzindo resolução/qualidade. Anote limite de FPS, frametime, temperatura e uso de RAM. Não escolha uma peça para troca com base apenas em porcentagens gerais."));
            }
            else
            {
                string capturedAt = recentPerformanceEvidence.CapturedAtUtc.ToLocalTime().ToString("dd/MM HH:mm");
                findings.Add(new AiHardwareFinding($"Gargalo · captura PresentMon ({recentPerformanceEvidence.Classification})",
                    $"Captura mais recente: {recentPerformanceEvidence.Source}, {capturedAt}. Confiança: {recentPerformanceEvidence.Confidence}. {recentPerformanceEvidence.Evidence}",
                    $"{recentPerformanceEvidence.Recommendation} Limites desta análise: {recentPerformanceEvidence.Limitation}"));
            }
        }
        if (upgrade)
        {
            string components = $"CPU: {snap.Cpu.Name}; GPU: {string.Join(", ", snap.Gpus.Take(2).Select(g => g.Name).DefaultIfEmpty("indisponível"))}; RAM: {snap.RamTotalGB:0.#} GB; discos: {string.Join(", ", snap.Disks.Take(2).Select(d => d.Model).DefaultIfEmpty("indisponível"))}.";
            findings.Add(new AiHardwareFinding("Prioridade de upgrade", $"Peças detectadas: {components} O inventário não mede sozinho o limite no seu uso, portanto não é confiável recomendar uma troca apenas pelo modelo ou idade.",
                recentPerformanceEvidence is null
                    ? "Antes de comprar, registre uma captura do jogo ou tarefa que incomoda e observe frametime, CPU Busy, GPU Busy, memória disponível, temperaturas e clocks. Se o problema for carregamento, confira atividade e latência do disco; se for travamento, analise estabilidade e erros. Invista somente na peça ligada ao limite medido."
                    : $"Use a captura de {recentPerformanceEvidence.Source} como ponto de partida. {recentPerformanceEvidence.Recommendation} Repita a análise em outros jogos ou tarefas que realmente usa antes de comprar."));
        }
        if (startup)
        {
            int enabledStartupItems = snap.StartupEntries.Count(entry => entry.Enabled);
            findings.Add(new AiHardwareFinding("Inicialização do Windows",
                $"O inventário encontrou {enabledStartupItems} entrada(s) de inicialização habilitada(s), mas não mediu o tempo de boot nem confirma quais atrasam a entrada.",
                "Abra Gerenciador de Tarefas > Aplicativos de inicialização e compare o impacto de cada item. Desative apenas programas que você reconhece e pode abrir manualmente; não desative componentes de segurança, drivers ou sincronização essencial. Meça novamente após reiniciar."));
        }
        if (crash)
        {
            findings.Add(new AiHardwareFinding("Travamentos e encerramentos", "O snapshot de hardware não contém evidência suficiente para identificar a causa. Drivers, temperatura, memória, armazenamento, energia e o próprio aplicativo podem produzir sintomas parecidos.",
                "Anote o horário e o aplicativo afetado. Confira Monitor de Confiabilidade do Windows e Visualizador de Eventos no mesmo horário; depois faça uma alteração ou teste por vez. Se houver tela azul, registre o código e priorize cópia de segurança. Não conclua falha de uma peça sem erro reproduzível ou diagnóstico correspondente."));
        }
        if (testing && findings.Count == 0)
        {
            findings.Add(new AiHardwareFinding("Roteiro de teste", "O inventário ajuda a escolher o que observar, mas não mede sozinho o desempenho durante seus jogos ou aplicativos.",
                "Escolha uma cena repetível, aqueça o sistema, feche downloads e tarefas variáveis, faça pelo menos cinco medições por cenário, mude uma coisa de cada vez e compare FPS médio, 1% lows e frametime. Reverta se o resultado ficar dentro da variação normal ou piorar."));
        }
        return findings;
    }

    private static bool IsBottleneckQuestion(string question)
    {
        string q = NormalizeConsultationText(question);
        return ContainsAny(q, "gargalo", "bottleneck", "fps baixo", "queda de fps", "pouco fps", "travamento", "engasgo", "lento", "lentidao", "stutter");
    }

    private static bool IsTargetedHardwareTestQuestion(string question)
    {
        string q = NormalizeConsultationText(question);
        bool asksForTest = ContainsAny(q, "testar", "teste", "testo", "testando", "benchmark", "medir", "como vejo", "como saber", "como descobrir", "validar");
        bool namesComponent = ContainsAny(q, "cpu", "processador", "ryzen", "intel", "gpu", "placa de video", "placa de grafico", "nvidia", "radeon", "ram", "memoria", "ssd", "nvme", "disco");
        return asksForTest && namesComponent;
    }

    private static bool ContainsAny(string text, params string[] terms) => terms.Any(text.Contains);

    private static string NormalizeConsultationText(string text)
    {
        string decomposed = text.Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                result.Append(char.ToLowerInvariant(c));
        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    private static bool IsGeneralConsultationQuestion(string question)
    {
        string normalized = question.Trim().ToLowerInvariant();
        return string.IsNullOrWhiteSpace(normalized) ||
               normalized.Contains("vale a pena ajustar", StringComparison.Ordinal) ||
               normalized.Contains("o que ajustar", StringComparison.Ordinal) ||
               normalized.Contains("recomenda", StringComparison.Ordinal) ||
               normalized.Contains("dica", StringComparison.Ordinal) ||
               normalized.Contains("meu pc", StringComparison.Ordinal) ||
               normalized.Contains("meu computador", StringComparison.Ordinal) ||
               normalized.Contains("desempenho geral", StringComparison.Ordinal);
    }

    private static string[] GetConsultationKeywords(string question)
    {
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "para", "sobre", "este", "esta", "isso", "meu", "minha", "como", "qual", "quais", "que",
            "com", "sem", "uma", "umas", "uns", "dos", "das", "por", "mais", "menos", "pode", "posso",
            "vale", "pena", "ajustar", "revisar", "explica", "explique", "fazer", "faz", "pc", "computador",
            "desempenho", "recomendação", "recomendações", "funciona", "melhor", "melhorar"
        };
        return question.ToLowerInvariant()
            .Split(new[] { ' ', '\t', '\r', '\n', '.', ',', ';', ':', '?', '!', '/', '\\', '(', ')', '[', ']' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Length > 2 && !ignored.Contains(token))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static int ScoreConsultationMatch(CatalogItem item, IReadOnlyList<string> keywords)
    {
        if (keywords.Count == 0) return 0;
        string searchable = string.Join(" ", new[]
        {
            item.Id, item.Name, item.Category, item.Objective, item.PlainSummary,
            item.ExpectedBenefit, item.SideEffects
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        int score = 0;
        foreach (string keyword in keywords)
        {
            if (searchable.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                score += 1;
            if (keyword.Equals("internet", StringComparison.OrdinalIgnoreCase) ||
                keyword.Equals("wifi", StringComparison.OrdinalIgnoreCase) ||
                keyword.Equals("wi-fi", StringComparison.OrdinalIgnoreCase))
            {
                if (item.Category.Equals("Rede", StringComparison.OrdinalIgnoreCase)) score += 1;
            }
            if (keyword.Equals("jogo", StringComparison.OrdinalIgnoreCase) ||
                keyword.Equals("games", StringComparison.OrdinalIgnoreCase))
            {
                if (item.Category.Equals("Gamer", StringComparison.OrdinalIgnoreCase)) score += 1;
            }
        }
        return score;
    }

    private static AiCommandBreakdown ToAiBreakdown(CatalogEvaluation ev, SystemSnapshot snap) => new(
        DisplayTitle: ev.Item.Name,
        CommandOrKey: ev.Item.CommandPreview ?? ev.Item.TargetSystemPath,
        WhatItDoes: ev.Item.PlainSummary ?? ev.Item.Objective,
        WhatItModifies: ev.Item.TargetSystemPath,
        ExpectedBenefit: ev.Item.ExpectedBenefit,
        Risks: $"Risco {ev.Item.Risk}. {ev.Item.SideEffects}",
        CompatibilityWithThisPc: ev.Applies
            ? $"Compatível. Estado atual: {ev.CurrentStateText}"
            : $"Não se aplica a este PC: {ev.ReasonIfNot}",
        EvidenceAndBasis: $"Funcionamento: Grau {ev.Item.FuncEvidence} | Ganho esperado: Grau {ev.Item.GainEvidence}",
        HowToRevert: ev.Item.RollbackMethod
    );
}
