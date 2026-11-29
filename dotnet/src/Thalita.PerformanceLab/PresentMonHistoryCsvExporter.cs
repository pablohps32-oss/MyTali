using System.Globalization;

namespace Thalita.PerformanceLab;

/// <summary>Exports local PresentMon measurements with invariant numeric formatting.</summary>
public static class PresentMonHistoryCsvExporter
{
    private const string Header =
        "captured_at_utc,group,process,file,source_sha256,frames,duration_sec,avg_fps,one_percent_low_fps,point_one_percent_low_fps,p95_ms,p99_ms,stutter_pct,gpu_busy_ms";

    public static string Serialize(IEnumerable<FrameRunStats> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var lines = new List<string> { Header };
        foreach (FrameRunStats run in runs)
        {
            ArgumentNullException.ThrowIfNull(run);
            lines.Add(string.Join(",", new[]
            {
                Csv(run.CapturedAtUtc.ToString("O", CultureInfo.InvariantCulture)),
                Csv(run.GroupName), Csv(run.ProcessName), Csv(run.FileName), Csv(run.SourceSha256),
                Number(run.FrameCount), Number(run.DurationSec), Number(run.AvgFps),
                Number(run.OnePercentLowFps), Number(run.PointOnePercentLowFps),
                Number(run.P95FrameMs), Number(run.P99FrameMs), Number(run.StutterPct),
                run.AvgGpuBusyMs is double gpuBusy ? Number(gpuBusy) : string.Empty
            }));
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    private static string Number<T>(T value) where T : IFormattable =>
        value.ToString(null, CultureInfo.InvariantCulture);

    private static string Csv(string? value)
    {
        string text = value ?? string.Empty;
        int firstVisible = 0;
        while (firstVisible < text.Length && char.IsWhiteSpace(text[firstVisible]))
            firstVisible++;

        // CSV quoting alone does not stop spreadsheet formula execution. PresentMon
        // process names and user-selected labels may originate in imported files.
        if (firstVisible < text.Length && text[firstVisible] is '=' or '+' or '-' or '@')
            text = "'" + text;

        return $"\"{text.Replace("\"", "\"\"")}\"";
    }
}
