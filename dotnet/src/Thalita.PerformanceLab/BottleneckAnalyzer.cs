using Thalita.Core;

namespace Thalita.PerformanceLab;

public sealed record BottleneckAssessment(
    string Classification,
    string Confidence,
    double? GpuBusyToFrameTimePercent,
    string Evidence,
    string Recommendation,
    string Limitation,
    double? CpuBusyToFrameTimePercent = null,
    double? CpuWaitToFrameTimePercent = null,
    double? PotentialFrameRateCapFps = null);

/// <summary>
/// Conservative analysis of per-frame PresentMon timings. It reports only measured
/// CPU/GPU work-time clues and never turns missing telemetry into a bottleneck claim.
/// </summary>
public static class BottleneckAnalyzer
{
    private const int MinimumFrames = 120;
    private const double MinimumDurationSeconds = 5;
    private const double HighWorkRatioPercent = 90;
    private const double LowWorkRatioPercent = 80;
    private const double HighCpuWaitRatioPercent = 20;

    public static BottleneckAssessment AnalyzePresentMon(FrameRunStats? run)
    {
        if (run is null)
            return Inconclusive("Nenhuma captura PresentMon foi informada.", "Importe uma captura real com tempos de quadro e, quando disponíveis, CPUBusy/GPUBusy.");

        if (run.FrameCount < MinimumFrames || !double.IsFinite(run.DurationSec) || run.DurationSec < MinimumDurationSeconds)
            return Inconclusive($"A amostra tem {run.FrameCount} quadros em {run.DurationSec:0.##} s; são necessários pelo menos {MinimumFrames} quadros e {MinimumDurationSeconds:0} s.",
                "Capture uma sessão estável e representativa por mais tempo, sem alternar menus ou telas de carregamento.");

        if (!double.IsFinite(run.AvgFps) || run.AvgFps <= 0)
            return Inconclusive("A captura não contém FPS médio confiável.", "Confira se o CSV tem tempos de quadro válidos antes de analisar a sessão.");

        double averageFrameTimeMs = 1000d / run.AvgFps;
        double? gpuRatio = FrameRatio(run.AvgGpuBusyMs, averageFrameTimeMs);
        double? cpuRatio = FrameRatio(run.AvgCpuBusyMs, averageFrameTimeMs);
        double? cpuWaitRatio = FrameRatio(run.AvgCpuWaitMs, averageFrameTimeMs);
        double? potentialFrameRateCapFps = DetectPotentialFrameRateCap(run, cpuRatio, gpuRatio, cpuWaitRatio);

        if (gpuRatio is null && cpuRatio is null)
            return Enrich(Inconclusive("O CSV não contém valores confiáveis de MsGPUBusy ou MsCPUBusy para comparar com o tempo de quadro.",
                "Use uma captura PresentMon com MsBetweenPresents e as colunas de tempo de trabalho disponíveis; não conclua pelo uso global da máquina."),
                run.ResourceContext, null);

        if (gpuRatio is double gpuHigh && cpuRatio is double cpuHigh &&
            gpuHigh >= HighWorkRatioPercent && cpuHigh >= HighWorkRatioPercent)
            return Enrich(Inconclusive(
                $"CPU Busy equivaleu a {cpuHigh:0.0}% e GPU Busy a {gpuHigh:0.0}% do tempo médio por quadro; os dois tempos estão altos e podem se sobrepor.",
                "Compare capturas da mesma cena com resolução/qualidade diferentes e confira também limite de FPS, carga por núcleo, temperatura e energia.",
                gpuRatio, cpuRatio, cpuWaitRatio), run.ResourceContext, null);

        if (gpuRatio is double gpuBusy && gpuBusy >= HighWorkRatioPercent &&
            (cpuRatio is null || cpuRatio < LowWorkRatioPercent))
        {
            return Enrich(new BottleneckAssessment(
                "Indício de GPU próxima ao limite por quadro",
                "Moderada",
                Math.Round(gpuBusy, 1),
                $"GPU Busy média de {run.AvgGpuBusyMs:0.###} ms para aproximadamente {averageFrameTimeMs:0.###} ms por quadro ({gpuBusy:0.0}%)." +
                (cpuRatio is double cpu ? $" CPU Busy foi {cpuRatio:0.0}% do quadro." : " O CSV não forneceu CPU Busy."),
                "Repita a captura na mesma cena e confira se reduzir resolução ou qualidade altera os frametimes. Isso testa uma hipótese; não prova que trocar a GPU trará ganho.",
                "É um indício, não um diagnóstico definitivo. GPU Busy mede trabalho do processo na GPU por quadro; não revela fila completa nem pressão de VRAM. Sensores opcionais mostram contexto global, sem associação ao processo ou ao instante de cada quadro.",
                cpuRatio, cpuWaitRatio), run.ResourceContext, null);
        }

        if (cpuRatio is double cpuBusy && cpuBusy >= HighWorkRatioPercent &&
            (gpuRatio is null || gpuRatio < LowWorkRatioPercent) &&
            (cpuWaitRatio is null || cpuWaitRatio <= HighCpuWaitRatioPercent))
        {
            return Enrich(new BottleneckAssessment(
                "Indício de trabalho da CPU próximo ao tempo por quadro",
                "Baixa",
                gpuRatio is double gpu ? Math.Round(gpu, 1) : null,
                $"CPU Busy média de {run.AvgCpuBusyMs:0.###} ms para aproximadamente {averageFrameTimeMs:0.###} ms por quadro ({cpuBusy:0.0}%)." +
                (gpuRatio is double gpuWork ? $" GPU Busy foi {gpuWork:0.0}%." : " O CSV não forneceu GPU Busy."),
                "Repita na mesma cena sem limite de FPS e compare outra resolução. Se o frametime permanecer semelhante e CPU Busy continuar alto, isso reforça a hipótese, sem provar que trocar o processador resolverá.",
                "CPU Busy é o tempo em que a CPU gerou cada quadro; não é uso total nem uso por núcleo. O CSV não informa RAM, VRAM, temperaturas ou clocks sincronizados com cada quadro; o contexto opcional é global e não atribuído ao jogo.",
                Math.Round(cpuBusy, 1), cpuWaitRatio), run.ResourceContext, null);
        }

        if (gpuRatio is double measuredGpu && measuredGpu > 0)
        {
            string waitDetail = cpuWaitRatio is double wait ? $" MsCPUWait foi {wait:0.0}% do tempo médio por quadro." : string.Empty;
            return Enrich(Inconclusive(
                $"GPU Busy correspondeu a {measuredGpu:0.0}% e CPU Busy a {RatioLabel(cpuRatio)} do tempo médio por quadro.{waitDetail}",
                "Não atribua esse resultado à CPU sem analisar limite de FPS, carga por núcleo, RAM/VRAM, temperaturas, clocks e energia na mesma sessão.",
                gpuRatio, cpuRatio, cpuWaitRatio), run.ResourceContext, potentialFrameRateCapFps);
        }

        return Enrich(Inconclusive(
            $"CPU Busy correspondeu a {RatioLabel(cpuRatio)} do tempo médio por quadro; os dados disponíveis não atingiram os critérios conservadores de indício.",
            "Confira uma captura com mais métricas, incluindo GPU Busy e CPU Wait, e compare uma cena repetível.",
            gpuRatio, cpuRatio, cpuWaitRatio), run.ResourceContext, potentialFrameRateCapFps);
    }

    private static double? DetectPotentialFrameRateCap(
        FrameRunStats run,
        double? cpuRatio,
        double? gpuRatio,
        double? cpuWaitRatio)
    {
        if (cpuRatio is not double cpu || gpuRatio is not double gpu ||
            cpu >= LowWorkRatioPercent || gpu >= LowWorkRatioPercent ||
            cpuWaitRatio is double wait && wait > HighCpuWaitRatioPercent ||
            !double.IsFinite(run.MedianFrameMs) || run.MedianFrameMs <= 0 ||
            !double.IsFinite(run.P95FrameMs) || !double.IsFinite(run.P99FrameMs) ||
            !double.IsFinite(run.AvgFps) || !double.IsFinite(run.StutterPct) || run.StutterPct > 2)
            return null;

        double[] commonCaps = [30, 40, 45, 50, 60, 72, 75, 90, 100, 120, 125, 144, 160, 165, 180, 200, 240, 250, 300, 360];
        foreach (double cap in commonCaps.OrderBy(value => Math.Abs(value - run.AvgFps)))
        {
            double targetFrameMs = 1000d / cap;
            double medianDeltaPct = Math.Abs(run.MedianFrameMs - targetFrameMs) / targetFrameMs * 100d;
            double averageFpsDeltaPct = Math.Abs(run.AvgFps - cap) / cap * 100d;
            double cadenceSpreadMs = run.P95FrameMs - run.MedianFrameMs;
            if (medianDeltaPct <= 1.5 && averageFpsDeltaPct <= 1.5 &&
                cadenceSpreadMs >= 0 && cadenceSpreadMs <= Math.Max(0.35, targetFrameMs * 0.03) &&
                run.P99FrameMs <= targetFrameMs * 1.08)
                return cap;
        }
        return null;
    }

    private static BottleneckAssessment Enrich(
        BottleneckAssessment assessment,
        ResourceContextSummary? context,
        double? potentialFrameRateCapFps)
    {
        string contextEvidence = FormatResourceContext(context);
        string capEvidence = potentialFrameRateCapFps is double evidenceCap
            ? $" Cadência estável compatível com um limite de aproximadamente {evidenceCap:0} FPS; a captura não identifica se veio do jogo, V-Sync, driver ou outro limitador."
            : string.Empty;
        string evidence = string.IsNullOrWhiteSpace(contextEvidence)
            ? assessment.Evidence + capEvidence
            : $"{assessment.Evidence}{capEvidence} {contextEvidence}";
        string limitation = assessment.Limitation;
        if (context is not null)
            limitation += " CPU global, memória física, orçamento DXGI e sensores disponíveis da GPU são contexto de aproximadamente 1 s; não são associados ao PID nem sincronizados por quadro. O orçamento DXGI é dinâmico e pode diferir da capacidade física. Não há fonte validada nesta captura para carga por núcleo ou causas de limite térmico/energético; esses limitadores não são inferidos. Ausência de sensor não significa ausência de pressão.";
        if (potentialFrameRateCapFps is not null)
            limitation += " A identificação de limite de FPS é apenas uma hipótese baseada em cadência estável e baixa atividade Busy observada; valide a opção do jogo e repita a captura.";

        return assessment with
        {
            Evidence = evidence,
            Recommendation = potentialFrameRateCapFps is double recommendationCap
                ? $"Confira limite de quadros, V-Sync e taxa de atualização; repita a captura com um limite desativado se isso for seguro e desejado. O padrão não prova um gargalo de hardware. {assessment.Recommendation}"
                : assessment.Recommendation,
            Limitation = limitation,
            PotentialFrameRateCapFps = potentialFrameRateCapFps
        };
    }

    private static string FormatResourceContext(ResourceContextSummary? context)
    {
        if (context is null || context.SampleCount <= 0) return string.Empty;
        var details = new List<string>();
        if (context.CpuSampleCount > 0)
            details.Add($"CPU global média {Label(context.AverageCpuBusyPercent)}; amostras ≥85%: {Label(context.HighCpuSamplePercent)}");
        if (context.MemorySampleCount > 0)
            details.Add($"RAM física usada média {Label(context.AveragePhysicalMemoryUsedPercent)}; amostras ≥90%: {Label(context.HighMemorySamplePercent)}");
        foreach (GpuResourceSummary gpu in context.Gpus ?? Array.Empty<GpuResourceSummary>())
        {
            if (gpu.LoadSampleCount == 0 && gpu.TemperatureSampleCount == 0 && gpu.ClockSampleCount == 0 &&
                gpu.PowerSampleCount == 0 && gpu.VideoMemorySampleCount == 0)
                continue;
            string readings = string.Join("; ", new[]
            {
                gpu.AverageLoadPercent is double load ? $"carga média {load:0.#}% ({Label(gpu.HighLoadSamplePercent)} das amostras ≥90%)" : null,
                gpu.TemperatureSampleCount > 0
                    ? $"temperatura média {LabelTemperature(gpu.AverageTemperatureC)} · máxima {LabelTemperature(gpu.MaximumTemperatureC)} ({TemperatureSampleSummaryPolicy.FormatSampleCount(gpu.TemperatureSampleCount)})"
                    : null,
                gpu.AverageClockMHz is double clock ? $"clock médio {clock:0} MHz" : null,
                gpu.AveragePowerWatts is double power ? $"potência média {power:0.#} W" : null,
                gpu.VideoMemorySampleCount > 0
                    ? $"uso observado {FormatBytes(gpu.LastLocalVideoMemoryUsageBytes)} / orçamento local {FormatBytes(gpu.LastLocalVideoMemoryBudgetBytes)}; amostras ≥95% do orçamento: {Label(gpu.HighLocalVideoMemoryBudgetSamplePercent)}"
                    : null
            }.Where(value => value is not null));
            details.Add($"GPU {gpu.DeviceName}: {readings}");
        }
        return details.Count == 0 ? string.Empty
            : $"Contexto coletado em {context.SampleCount} amostra(s) durante a captura (aprox. 1 s entre amostras): " + string.Join("; ", details) + ".";
    }

    private static string Label(double? value) => value is double number && double.IsFinite(number)
        ? $"{number:0.#}%"
        : "indisponível";

    private static string LabelTemperature(double? value) => value is double number && double.IsFinite(number)
        ? $"{number:0.#} °C"
        : "indisponível";

    private static string FormatBytes(ulong? value) => value is ulong bytes
        ? MemoryMetrics.FormatBytes(bytes)
        : "indisponível";

    private static double? FrameRatio(double? measuredMs, double frameTimeMs)
    {
        if (measuredMs is not double value || !double.IsFinite(value) || value < 0 ||
            !double.IsFinite(frameTimeMs) || frameTimeMs <= 0)
            return null;
        double ratio = value / frameTimeMs * 100d;
        return double.IsFinite(ratio) && ratio <= 150 ? ratio : null;
    }

    private static string RatioLabel(double? value) => value is double ratio ? $"{ratio:0.0}%" : "indisponível";

    private static BottleneckAssessment Inconclusive(
        string evidence,
        string recommendation,
        double? gpuRatio = null,
        double? cpuRatio = null,
        double? cpuWaitRatio = null) =>
        new("Inconclusivo", "Insuficiente", RoundRatio(gpuRatio), evidence, recommendation,
            "Tempos Busy são medidas por quadro, não cargas globais. Limite de FPS e sobreposição CPU/GPU podem confundir a relação. O contexto opcional de CPU/RAM/sensores e orçamento DXGI é global, aproximado e não sincronizado por quadro; orçamento DXGI não equivale à VRAM física. Carga por núcleo e causa de limite térmico/energético permanecem indisponíveis sem fonte validada. Falta de dados não significa falta de gargalo.",
            RoundRatio(cpuRatio), RoundRatio(cpuWaitRatio));

    private static double? RoundRatio(double? value) => value is double ratio ? Math.Round(ratio, 1) : null;
}
