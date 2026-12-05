using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Thalita.Core;

namespace Thalita.PerformanceLab;

public sealed record RunCondition(
    string ProcessName,
    string Api,
    string Scenario,
    string Resolution,
    string GpuDriver,
    bool HagsEnabled,
    bool HvciRunning
);

public sealed record FrameRunStats(
    string FileName,
    int FrameCount,
    double DurationSec,
    double AvgFps,
    double MedianFrameMs,
    double P95FrameMs,
    double P99FrameMs,
    double MaxFrameMs,
    double OnePercentLowFps,
    double PointOnePercentLowFps,
    double StutterPct,
    double? AvgGpuBusyMs,
    DateTimeOffset CapturedAtUtc,
    string? ProcessName = null,
    string? GroupName = null,
    string? SourceSha256 = null,
    double? AvgCpuBusyMs = null,
    double? AvgCpuWaitMs = null,
    double? AvgGpuTimeMs = null,
    double? AvgGpuWaitMs = null,
    ResourceContextSummary? ResourceContext = null
);

public sealed record MetricComparisonResult(
    string MetricName,
    string Unit,
    bool LowerIsBetter,
    double BaselineMedian,
    double CandidateMedian,
    double DeltaAbsolute,
    double DeltaPercent,
    double? Ci95Lower,
    double? Ci95Upper,
    int SampleCountA,
    int SampleCountB,
    string Classification
);

public sealed record ComparisonReport(
    string BaselineLabel,
    string CandidateLabel,
    bool Blocked,
    string? BlockReason,
    IReadOnlyList<string> Warnings,
    string OverallVerdict,
    IReadOnlyList<MetricComparisonResult> Metrics
);

public sealed record LatencyLayerBreakdown(
    string LayerName,
    string Responsibility,
    string MeasuredOrEstimate,
    DataProvenance Provenance
);

public static class PresentMonCsvParser
{
    private const double MinimumOptionalMetricCoverage = 0.90;

    private static readonly string[] FrameTimeColumnCandidates =
    {
        "msBetweenPresents",
        "FrameTime",
        "MsBetweenDisplayChange",
        "MsBetweenSimulationStart"
    };

    private static readonly string[] GpuBusyColumnCandidates =
    {
        "msGPUBusy",
        "GPUBusy"
    };

    private static readonly string[] CpuBusyColumnCandidates =
    {
        "msCPUBusy",
        "CPUBusy"
    };

    private static readonly string[] CpuWaitColumnCandidates =
    {
        "msCPUWait",
        "CPUWait"
    };

    private static readonly string[] GpuTimeColumnCandidates =
    {
        "msGPUTime",
        "GPUTime"
    };

    private static readonly string[] GpuWaitColumnCandidates =
    {
        "msGPUWait",
        "GPUWait"
    };

    private static readonly string[] ProcessColumnCandidates =
    {
        "Application",
        "ProcessName"
    };

    public static FrameRunStats Parse(string csvText, string fileName = "run.csv")
    {
        if (string.IsNullOrWhiteSpace(csvText))
            throw new ArgumentException("Conteúdo CSV do PresentMon está vazio.");

        string clean = csvText.TrimStart('\uFEFF');
        string[] lines = clean
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith("//"))
            .ToArray();

        if (lines.Length < 2)
            throw new FormatException("CSV do PresentMon não contém linhas suficientes.");

        char sep = lines[0].Contains(';') && !lines[0].Contains(',') ? ';' : ',';
        string[] headers = SplitCsvLine(lines[0], sep).Select(h => h.Trim()).ToArray();

        int frameCol = FindColumnIndex(headers, FrameTimeColumnCandidates);
        if (frameCol < 0)
            throw new FormatException("Nenhuma coluna de tempo de quadro suportada encontrada (ex.: msBetweenPresents, FrameTime).");

        int gpuCol = FindColumnIndex(headers, GpuBusyColumnCandidates);
        int cpuBusyCol = FindColumnIndex(headers, CpuBusyColumnCandidates);
        int cpuWaitCol = FindColumnIndex(headers, CpuWaitColumnCandidates);
        int gpuTimeCol = FindColumnIndex(headers, GpuTimeColumnCandidates);
        int gpuWaitCol = FindColumnIndex(headers, GpuWaitColumnCandidates);
        int processCol = FindColumnIndex(headers, ProcessColumnCandidates);

        var frameTimes = new List<double>(lines.Length - 1);
        var gpuBusies = new List<double>(lines.Length - 1);
        var cpuBusies = new List<double>(lines.Length - 1);
        var cpuWaits = new List<double>(lines.Length - 1);
        var gpuTimes = new List<double>(lines.Length - 1);
        var gpuWaits = new List<double>(lines.Length - 1);
        var processNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < lines.Length; i++)
        {
            string[] cols = SplitCsvLine(lines[i], sep);
            if (frameCol >= cols.Length) continue;

            if (double.TryParse(cols[frameCol].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ft)
                && double.IsFinite(ft) && ft > 0.05 && ft < 10000.0)
            {
                frameTimes.Add(ft);
                if (processCol >= 0 && processCol < cols.Length && !string.IsNullOrWhiteSpace(cols[processCol]))
                    processNames.Add(Path.GetFileName(cols[processCol].Trim()));
                if (gpuCol >= 0 && gpuCol < cols.Length &&
                    double.TryParse(cols[gpuCol].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double gb) &&
                    double.IsFinite(gb) && gb >= 0)
                {
                    gpuBusies.Add(gb);
                }
                AddOptionalMetric(cols, cpuBusyCol, cpuBusies);
                AddOptionalMetric(cols, cpuWaitCol, cpuWaits);
                AddOptionalMetric(cols, gpuTimeCol, gpuTimes);
                AddOptionalMetric(cols, gpuWaitCol, gpuWaits);
            }
        }

        if (frameTimes.Count < 10)
            throw new FormatException($"Amostra insuficiente de quadros válidos no CSV ({frameTimes.Count} quadros).");
        if (processNames.Count > 1)
            throw new FormatException("O CSV contém mais de um processo. Exporte ou filtre uma captura de processo único antes de comparar.");

        double totalMs = frameTimes.Sum();
        double durationSec = totalMs / 1000.0;
        double avgFps = frameTimes.Count / durationSec;

        var sorted = frameTimes.OrderBy(x => x).ToArray();
        double medianMs = PercentileSorted(sorted, 0.50);
        double p95Ms = PercentileSorted(sorted, 0.95);
        double p99Ms = PercentileSorted(sorted, 0.99);
        double p999Ms = PercentileSorted(sorted, 0.999);
        double maxMs = sorted[^1];

        double onePctLowFps = 1000.0 / Math.Max(0.01, p99Ms);
        double pointOnePctLowFps = 1000.0 / Math.Max(0.01, p999Ms);

        double stutterThresholdMs = Math.Max(medianMs * 2.0, 16.67);
        int stutterFrames = frameTimes.Count(f => f > stutterThresholdMs);
        double stutterPct = (stutterFrames * 100.0) / frameTimes.Count;

        double? avgGpuBusy = AverageOrNull(gpuBusies, frameTimes.Count);

        return new FrameRunStats(
            fileName,
            frameTimes.Count,
            Math.Round(durationSec, 3),
            Math.Round(avgFps, 2),
            Math.Round(medianMs, 3),
            Math.Round(p95Ms, 3),
            Math.Round(p99Ms, 3),
            Math.Round(maxMs, 3),
            Math.Round(onePctLowFps, 2),
            Math.Round(pointOnePctLowFps, 2),
            Math.Round(stutterPct, 3),
            avgGpuBusy.HasValue ? Math.Round(avgGpuBusy.Value, 3) : null,
            DateTimeOffset.UtcNow,
            processNames.FirstOrDefault(),
            null,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(csvText))).ToLowerInvariant(),
            AverageOrNull(cpuBusies, frameTimes.Count),
            AverageOrNull(cpuWaits, frameTimes.Count),
            AverageOrNull(gpuTimes, frameTimes.Count),
            AverageOrNull(gpuWaits, frameTimes.Count)
        );
    }

    private static void AddOptionalMetric(string[] columns, int columnIndex, ICollection<double> destination)
    {
        if (columnIndex < 0 || columnIndex >= columns.Length) return;
        if (double.TryParse(columns[columnIndex].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
            double.IsFinite(value) && value >= 0)
            destination.Add(value);
    }

    private static double? AverageOrNull(IReadOnlyCollection<double> values, int validFrameCount) =>
        validFrameCount <= 0 || values.Count / (double)validFrameCount < MinimumOptionalMetricCoverage
            ? null
            : Math.Round(values.Average(), 3);

    private static int FindColumnIndex(string[] headers, string[] candidates)
    {
        foreach (string c in candidates)
        {
            for (int i = 0; i < headers.Length; i++)
            {
                if (string.Equals(headers[i], c, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        return -1;
    }

    internal static string[] SplitCsvLine(string line, char sep)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        for (int index = 0; index < line.Length; index++)
        {
            char current = line[index];
            if (current == '"')
            {
                if (quoted && index + 1 < line.Length && line[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (current == sep && !quoted)
            {
                fields.Add(field.ToString().Trim());
                field.Clear();
            }
            else
            {
                field.Append(current);
            }
        }
        fields.Add(field.ToString().Trim());
        return fields.ToArray();
    }

    private static double PercentileSorted(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        double idx = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(idx);
        int hi = Math.Min(sorted.Length - 1, lo + 1);
        double frac = idx - lo;
        return sorted[lo] * (1.0 - frac) + sorted[hi] * frac;
    }
}

/// <summary>Short-window frame timing values streamed by PresentMon for an overlay.</summary>
public sealed record PresentMonLiveFrameMetrics(
    double ApproximateFps,
    double LastFrameTimeMs,
    int FramesInWindow,
    DateTimeOffset CapturedAtUtc);

/// <summary>Parses live PresentMon CSV rows and retains only a bounded two-second frame window.</summary>
public sealed class PresentMonLiveFrameAccumulator
{
    private static readonly string[] FrameTimeColumns =
    [
        "msBetweenPresents",
        "FrameTime",
        "MsBetweenDisplayChange",
        "MsBetweenSimulationStart"
    ];
    private static readonly TimeSpan RollingWindow = TimeSpan.FromSeconds(2);
    private const int MaximumFrames = 4096;
    private readonly Queue<(DateTimeOffset CapturedAtUtc, double FrameTimeMs)> _frames = new();
    private bool _headerRead;
    private int _frameTimeColumn = -1;
    private char _separator = ',';

    public int BufferedFrameCount => _frames.Count;

    public PresentMonLiveFrameMetrics? AddLine(string? line, DateTimeOffset capturedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        line = line.TrimStart('\uFEFF');
        if (!_headerRead)
        {
            _separator = line.Contains(';') && !line.Contains(',') ? ';' : ',';
            string[] headers = PresentMonCsvParser.SplitCsvLine(line, _separator);
            _frameTimeColumn = FindColumnIndex(headers, FrameTimeColumns);
            // Startup text and diagnostics can precede the CSV header on stdout.
            _headerRead = _frameTimeColumn >= 0;
            return null;
        }

        if (_frameTimeColumn < 0) return null;
        string[] columns = PresentMonCsvParser.SplitCsvLine(line, _separator);
        if (_frameTimeColumn >= columns.Length ||
            !double.TryParse(columns[_frameTimeColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double frameTimeMs) ||
            !double.IsFinite(frameTimeMs) || frameTimeMs <= 0.05 || frameTimeMs >= 10_000)
            return null;

        DateTimeOffset capturedUtc = capturedAtUtc.ToUniversalTime();
        _frames.Enqueue((capturedUtc, frameTimeMs));
        while (_frames.Count > 0 && capturedUtc - _frames.Peek().CapturedAtUtc > RollingWindow)
            _frames.Dequeue();
        while (_frames.Count > MaximumFrames)
            _frames.Dequeue();

        return BuildMetrics(capturedUtc);
    }

    public PresentMonLiveFrameMetrics? GetCurrent(DateTimeOffset nowUtc)
    {
        DateTimeOffset now = nowUtc.ToUniversalTime();
        if (_frames.Count < 2 || now - _frames.Last().CapturedAtUtc > RollingWindow)
            return null;
        return BuildMetrics(_frames.Last().CapturedAtUtc);
    }

    private PresentMonLiveFrameMetrics? BuildMetrics(DateTimeOffset capturedAtUtc)
    {
        if (_frames.Count < 2) return null;
        double totalFrameTimeMs = _frames.Sum(frame => frame.FrameTimeMs);
        if (!double.IsFinite(totalFrameTimeMs) || totalFrameTimeMs <= 0) return null;
        double fps = _frames.Count * 1000d / totalFrameTimeMs;
        double lastFrameTimeMs = _frames.Last().FrameTimeMs;
        if (!double.IsFinite(fps) || fps <= 0 || !double.IsFinite(lastFrameTimeMs)) return null;
        return new PresentMonLiveFrameMetrics(Math.Round(fps, 1), Math.Round(lastFrameTimeMs, 2), _frames.Count, capturedAtUtc);
    }

    private static int FindColumnIndex(string[] headers, IReadOnlyList<string> candidates)
    {
        for (int candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
        {
            for (int headerIndex = 0; headerIndex < headers.Length; headerIndex++)
            {
                if (string.Equals(headers[headerIndex], candidates[candidateIndex], StringComparison.OrdinalIgnoreCase))
                    return headerIndex;
            }
        }
        return -1;
    }
}

public static class ComparisonGuard
{
    public static (bool Compatible, string? BlockReason, IReadOnlyList<string> Warnings) ValidateCompatibility(RunCondition? a, RunCondition? b)
    {
        if (a is null || b is null)
            return (true, null, new[] { "Metadados parciais: confirmação manual exigida para processo/API/cenário." });

        if (!string.Equals(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase))
            return (false, $"Processo incompatível: {a.ProcessName} vs {b.ProcessName}", Array.Empty<string>());
        if (!string.Equals(a.Api, b.Api, StringComparison.OrdinalIgnoreCase))
            return (false, $"API gráfica incompatível: {a.Api} vs {b.Api}", Array.Empty<string>());
        if (!string.Equals(a.Scenario, b.Scenario, StringComparison.OrdinalIgnoreCase))
            return (false, $"Cenário incompatível: {a.Scenario} vs {b.Scenario}", Array.Empty<string>());
        if (!string.Equals(a.Resolution, b.Resolution, StringComparison.OrdinalIgnoreCase))
            return (false, $"Resolução incompatível: {a.Resolution} vs {b.Resolution}", Array.Empty<string>());

        var warnings = new List<string>();
        if (!string.Equals(a.GpuDriver, b.GpuDriver, StringComparison.OrdinalIgnoreCase))
            warnings.Add($"Driver de GPU divergente ({a.GpuDriver} vs {b.GpuDriver}).");
        if (a.HagsEnabled != b.HagsEnabled)
            warnings.Add($"Estado do HAGS divergiu ({a.HagsEnabled} vs {b.HagsEnabled}).");
        if (a.HvciRunning != b.HvciRunning)
            warnings.Add($"Estado do HVCI divergiu ({a.HvciRunning} vs {b.HvciRunning}).");

        return (true, null, warnings);
    }

    public static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) throw new ArgumentException("Lista vazia.");
        var sorted = values.OrderBy(x => x).ToArray();
        int n = sorted.Length;
        return n % 2 == 1 ? sorted[(n - 1) / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0;
    }
}

public static class StatisticalComparator
{
    public const int MinimumRunsPerMetric = 5;

    public static ComparisonReport Compare(
        IReadOnlyList<FrameRunStats> runsA,
        IReadOnlyList<FrameRunStats> runsB,
        RunCondition? metaA,
        RunCondition? metaB,
        string labelA = "Baseline",
        string labelB = "Candidato",
        int bootstrapSeed = 20261117,
        bool manualConditionConfirmation = false)
    {
        var compat = ComparisonGuard.ValidateCompatibility(metaA, metaB);
        if ((metaA is null || metaB is null) && !manualConditionConfirmation)
            compat = (false, "As condições de API gráfica, cenário e resolução não vêm confirmadas pelo CSV. Confirme que os grupos foram capturados nas mesmas condições para comparar.", compat.Warnings);
        if (!compat.Compatible)
        {
            return new ComparisonReport(
                labelA, labelB, true, compat.BlockReason, compat.Warnings,
                "Comparação bloqueada", Array.Empty<MetricComparisonResult>());
        }

        var processesA = runsA.Select(x => x.ProcessName).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var processesB = runsB.Select(x => x.ProcessName).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (processesA.Length > 1 || processesB.Length > 1 ||
            (processesA.Length == 1 && processesB.Length == 1 && !string.Equals(processesA[0], processesB[0], StringComparison.OrdinalIgnoreCase)))
        {
            string a = string.Join(", ", processesA);
            string b = string.Join(", ", processesB);
            return new ComparisonReport(labelA, labelB, true, $"Os processos capturados não coincidem (A: {a}; B: {b}).", Array.Empty<string>(), "Comparação bloqueada", Array.Empty<MetricComparisonResult>());
        }

        if (runsA.Count >= MinimumRunsPerMetric && runsB.Count >= MinimumRunsPerMetric)
        {
            string[] sourcesA = runsA.Select(x => x.SourceSha256).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToArray();
            string[] sourcesB = runsB.Select(x => x.SourceSha256).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToArray();
            if (sourcesA.Distinct(StringComparer.OrdinalIgnoreCase).Count() != sourcesA.Length ||
                sourcesB.Distinct(StringComparer.OrdinalIgnoreCase).Count() != sourcesB.Length ||
                sourcesA.Intersect(sourcesB, StringComparer.OrdinalIgnoreCase).Any())
                return new ComparisonReport(labelA, labelB, true, "Há CSVs repetidos dentro de um grupo ou presentes nos dois grupos; importe capturas distintas antes de comparar.", Array.Empty<string>(), "Comparação bloqueada", Array.Empty<MetricComparisonResult>());
        }

        var metrics = new List<MetricComparisonResult>
        {
            CompareSingle("FPS Médio", "FPS", false, runsA.Select(r => r.AvgFps).ToArray(), runsB.Select(r => r.AvgFps).ToArray(), bootstrapSeed + 1),
            CompareSingle("1% Low", "FPS", false, runsA.Select(r => r.OnePercentLowFps).ToArray(), runsB.Select(r => r.OnePercentLowFps).ToArray(), bootstrapSeed + 2),
            CompareSingle("0.1% Low", "FPS", false, runsA.Select(r => r.PointOnePercentLowFps).ToArray(), runsB.Select(r => r.PointOnePercentLowFps).ToArray(), bootstrapSeed + 3),
            CompareSingle("P95 Frametime", "ms", true, runsA.Select(r => r.P95FrameMs).ToArray(), runsB.Select(r => r.P95FrameMs).ToArray(), bootstrapSeed + 4),
            CompareSingle("P99 Frametime", "ms", true, runsA.Select(r => r.P99FrameMs).ToArray(), runsB.Select(r => r.P99FrameMs).ToArray(), bootstrapSeed + 5),
            CompareSingle("Stutter %", "%", true, runsA.Select(r => r.StutterPct).ToArray(), runsB.Select(r => r.StutterPct).ToArray(), bootstrapSeed + 6)
        };

        string overall = ClassifyOverall(metrics, runsA.Count, runsB.Count);
        return new ComparisonReport(labelA, labelB, false, null, compat.Warnings, overall, metrics);
    }

    private static MetricComparisonResult CompareSingle(
        string name,
        string unit,
        bool lowerIsBetter,
        double[] sampleA,
        double[] sampleB,
        int seed)
    {
        if (sampleA.Length == 0 || sampleB.Length == 0)
        {
            return new MetricComparisonResult(name, unit, lowerIsBetter, 0, 0, 0, 0, null, null, sampleA.Length, sampleB.Length, "Amostra insuficiente (N < 5)");
        }

        double medA = ComparisonGuard.Median(sampleA);
        double medB = ComparisonGuard.Median(sampleB);
        double deltaAbs = Math.Round(medB - medA, 3);
        double deltaPct = medA > 0 ? Math.Round(((medB - medA) / medA) * 100.0, 2) : 0;

        if (sampleA.Length < MinimumRunsPerMetric || sampleB.Length < MinimumRunsPerMetric)
        {
            return new MetricComparisonResult(name, unit, lowerIsBetter,
                Math.Round(medA, 3), Math.Round(medB, 3), deltaAbs, deltaPct,
                null, null, sampleA.Length, sampleB.Length, "Amostra insuficiente (N < 5)");
        }

        // Deterministic seeded bootstrap 95% CI on median difference (B - A)
        var rng = new Random(seed);
        const int iterations = 2000;
        var diffs = new double[iterations];
        var drawA = new double[sampleA.Length];
        var drawB = new double[sampleB.Length];

        for (int it = 0; it < iterations; it++)
        {
            for (int i = 0; i < sampleA.Length; i++) drawA[i] = sampleA[rng.Next(sampleA.Length)];
            for (int i = 0; i < sampleB.Length; i++) drawB[i] = sampleB[rng.Next(sampleB.Length)];
            diffs[it] = ComparisonGuard.Median(drawB) - ComparisonGuard.Median(drawA);
        }

        Array.Sort(diffs);
        double ciLo = Math.Round(diffs[(int)(0.025 * (iterations - 1))], 3);
        double ciHi = Math.Round(diffs[(int)(0.975 * (iterations - 1))], 3);

        string cls = ClassifyMetric(lowerIsBetter, medA, medB, deltaPct, ciLo, ciHi);
        return new MetricComparisonResult(name, unit, lowerIsBetter,
            Math.Round(medA, 3), Math.Round(medB, 3), deltaAbs, deltaPct,
            ciLo, ciHi, sampleA.Length, sampleB.Length, cls);
    }

    private static string ClassifyMetric(bool lowerIsBetter, double medA, double medB, double deltaPct, double ciLo, double ciHi)
    {
        double directionalDeltaPct = lowerIsBetter ? -deltaPct : deltaPct;
        bool ciPositive = lowerIsBetter ? ciHi < 0 : ciLo > 0;
        bool ciNegative = lowerIsBetter ? ciLo > 0 : ciHi < 0;

        if (ciNegative && Math.Abs(directionalDeltaPct) >= 1.5) return "Regressão detectada";
        if (ciPositive && directionalDeltaPct >= 2.0) return "Ganho comprovado";
        if (ciPositive || directionalDeltaPct >= 1.5) return "Ganho provável / borderline";
        if (Math.Abs(medB - medA) < 0.001 || (ciLo <= 0 && ciHi >= 0)) return "Sem diferença relevante";
        return "Regressão detectada";
    }

    private static string ClassifyOverall(IReadOnlyList<MetricComparisonResult> metrics, int nA, int nB)
    {
        if (nA < MinimumRunsPerMetric || nB < MinimumRunsPerMetric)
            return "Amostra insuficiente (N < 5)";
        if (metrics.Any(m => m.Classification == "Regressão detectada"))
            return "Regressão detectada";
        if (metrics.Any(m => m.Classification == "Ganho comprovado"))
            return "Ganho comprovado";
        if (metrics.Any(m => m.Classification == "Ganho provável / borderline"))
            return "Ganho provável / borderline";
        return "Sem diferença relevante";
    }
}

public static class LatencyLayersAnalyzer
{
    public static IReadOnlyList<LatencyLayerBreakdown> BuildFiveLayerProfile(SystemSnapshot snap, FrameRunStats? stats)
    {
        int hz = snap.Monitors.FirstOrDefault()?.ActiveHz ?? 144;
        string displayInterval = $"{1000.0 / hz:0.2} ms ({hz} Hz)";
        string? simTime = stats is not null ? $"{stats.MedianFrameMs:0.2} ms (Mediana)" : "Aguardando captura PresentMon";
        string? gpuTime = stats?.AvgGpuBusyMs is not null ? $"{stats.AvgGpuBusyMs:0.2} ms (GPUBusy)" : "Não medido no CSV";

        return new[]
        {
            new LatencyLayerBreakdown("1. Entrada USB / HID", "Polling rate do mouse/teclado e interrupções xHCI", "Inventário PnP / sem medição elétrica", DataProvenance.Detectado),
            new LatencyLayerBreakdown("2. Motor do Jogo / Simulação CPU", "Processamento lógico e geração do quadro", simTime, stats is not null ? DataProvenance.Medido : DataProvenance.NaoDisponivel),
            new LatencyLayerBreakdown("3. Fila de Renderização & GPU", "Submit DX11/DX12/Vulkan até conclusão na GPU (GPUBusy)", gpuTime, stats?.AvgGpuBusyMs is not null ? DataProvenance.Medido : DataProvenance.NaoDisponivel),
            new LatencyLayerBreakdown("4. Composição DWM / Janela VRR", "Flip model, VRR e janela de varredura do monitor", displayInterval, snap.Monitors.FirstOrDefault()?.ActiveHz is not null ? DataProvenance.Detectado : DataProvenance.NaoDisponivel),
            new LatencyLayerBreakdown("5. End-to-End (Input-to-Photon)", "Resposta física óptica clique → mudança no pixel", "Requer sensor óptico (LDAT/Reflex Analyzer) — não sintetizado por software", DataProvenance.NaoDisponivel)
        };
    }
}

public static class BenchmarkHistoryStore
{
    private const int MaximumStoredRuns = 500;

    public static string GetHistoryFilePath()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectThalita");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "perf-history.json");
    }

    public static void SaveRuns(IReadOnlyList<FrameRunStats> runs, string? path = null)
    {
        string target = path ?? GetHistoryFilePath();
        string json = JsonSerializer.Serialize(runs.TakeLast(MaximumStoredRuns).ToArray(), new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(target, json);
    }

    public static bool TryLoadRuns(out IReadOnlyList<FrameRunStats> runs, string? path = null)
    {
        string target = path ?? GetHistoryFilePath();
        if (!File.Exists(target))
        {
            runs = Array.Empty<FrameRunStats>();
            return true;
        }
        try
        {
            runs = JsonSerializer.Deserialize<List<FrameRunStats>>(File.ReadAllText(target)) ?? new List<FrameRunStats>();
            return true;
        }
        catch
        {
            runs = Array.Empty<FrameRunStats>();
            return false;
        }
    }

    public static IReadOnlyList<FrameRunStats> LoadRuns(string? path = null)
    {
        return TryLoadRuns(out var runs, path) ? runs : Array.Empty<FrameRunStats>();
    }
}
