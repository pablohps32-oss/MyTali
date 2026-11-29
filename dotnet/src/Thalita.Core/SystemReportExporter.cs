using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Thalita.Core;

public sealed record SystemReportActivity(DateTimeOffset TimestampUtc, string Category, string Message);
public sealed record SystemReportCpuPathTracingRun(
    DateTimeOffset CapturedAtUtc,
    string ProcessorName,
    int LogicalProcessors,
    string Mode,
    string RunKind,
    int Width,
    int Height,
    int SamplesPerPixel,
    int ActiveThreads,
    long SamplesProcessed,
    double DurationSeconds,
    double SamplesPerSecond,
    double? Score,
    string RendererVersion);
public sealed record SystemReportPerformanceRun(
    DateTimeOffset CapturedAtUtc,
    int FrameCount,
    double DurationSec,
    double AvgFps,
    double MedianFrameMs,
    double P95FrameMs,
    double P99FrameMs,
    double OnePercentLowFps,
    double PointOnePercentLowFps,
    double StutterPct,
    double? AvgGpuBusyMs,
    string? ProcessName,
    string BottleneckClassification,
    string BottleneckConfidence,
    double? GpuBusyToFrameTimePercent,
    double? AvgCpuBusyMs = null,
    double? AvgCpuWaitMs = null,
    double? CpuBusyToFrameTimePercent = null,
    double? CpuWaitToFrameTimePercent = null,
    double? PotentialFrameRateCapFps = null,
    SystemReportResourceContext? ResourceContext = null);
public sealed record SystemReportGpuResourceSummary(
    string DeviceName,
    int LoadSampleCount,
    double? AverageLoadPercent,
    double? HighLoadSamplePercent,
    int TemperatureSampleCount,
    double? MaximumTemperatureC,
    int ClockSampleCount,
    double? AverageClockMHz,
    int PowerSampleCount,
    double? AveragePowerWatts)
{
    public double? AverageTemperatureC { get; init; }
    public int VideoMemorySampleCount { get; init; }
    public double? AverageLocalVideoMemoryBudgetUsePercent { get; init; }
    public double? HighLocalVideoMemoryBudgetSamplePercent { get; init; }
    public ulong? DedicatedVideoMemoryBytes { get; init; }
    public ulong? LastLocalVideoMemoryBudgetBytes { get; init; }
    public ulong? LastLocalVideoMemoryUsageBytes { get; init; }
    public string? VideoMemoryStatus { get; init; }
}
public sealed record SystemReportResourceContext(
    int SampleCount,
    int CpuSampleCount,
    double? AverageCpuBusyPercent,
    double? HighCpuSamplePercent,
    int MemorySampleCount,
    double? AveragePhysicalMemoryUsedPercent,
    double? HighMemorySamplePercent,
    IReadOnlyList<SystemReportGpuResourceSummary> Gpus,
    string SamplingSource);

public sealed record SystemReportSensorSample(
    DateTimeOffset CapturedAtUtc,
    string SensorId,
    string HardwareName,
    string HardwareType,
    string SensorName,
    string SensorType,
    double Value,
    string Unit,
    string Source);
public sealed record SystemReportTemperatureSummary(
    DateTimeOffset FirstSampleAtUtc,
    DateTimeOffset LastSampleAtUtc,
    string? SensorId,
    string HardwareName,
    string HardwareType,
    string SensorName,
    string Source,
    string Unit,
    double CurrentValue,
    double MaximumObservedValue,
    double AverageValue,
    int SampleCount);

/// <summary>Builds a versioned, offline-only report from the data currently collected by My Tali.</summary>
public static partial class SystemReportExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const int MaxSensorHistorySamples = 5000;

    public static string CreateJson(SystemSnapshot snapshot, IEnumerable<SystemReportActivity>? activity = null, bool anonymize = true,
        IEnumerable<SystemReportPerformanceRun>? performanceRuns = null,
        IEnumerable<SystemReportSensorSample>? sensorHistory = null,
        IEnumerable<SystemReportCpuPathTracingRun>? cpuPathTracingRuns = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(BuildReport(snapshot, activity, anonymize, performanceRuns, sensorHistory, cpuPathTracingRuns), JsonOptions);
    }

    public static string CreateHtml(SystemSnapshot snapshot, IEnumerable<SystemReportActivity>? activity = null, bool anonymize = true,
        IEnumerable<SystemReportPerformanceRun>? performanceRuns = null,
        IEnumerable<SystemReportSensorSample>? sensorHistory = null,
        IEnumerable<SystemReportCpuPathTracingRun>? cpuPathTracingRuns = null)
    {
        string json = CreateJson(snapshot, activity, anonymize, performanceRuns, sensorHistory, cpuPathTracingRuns);
        var html = new StringBuilder(json.Length + 512);
        html.AppendLine("<!doctype html>")
            .AppendLine("<html lang=\"pt-BR\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
            .AppendLine("<title>Relatório local — My Tali</title><style>body{font:15px system-ui,sans-serif;max-width:1100px;margin:2rem auto;padding:0 1rem;color:#20202a;background:#fff}h1{color:#603bc4}pre{white-space:pre-wrap;overflow-wrap:anywhere;background:#f5f3fa;padding:1rem;border-radius:10px;border:1px solid #ddd}small{color:#555}</style></head><body>")
            .AppendLine("<h1>Relatório local — My Tali</h1>")
            .AppendLine("<small>Arquivo offline. Nenhum dado foi enviado. Campos não coletados aparecem como indisponíveis.</small>")
            .Append("<pre>").Append(WebUtility.HtmlEncode(json)).AppendLine("</pre></body></html>");
        return html.ToString();
    }

    private static ReportDocument BuildReport(SystemSnapshot s, IEnumerable<SystemReportActivity>? activity, bool anonymize,
        IEnumerable<SystemReportPerformanceRun>? performanceRuns,
        IEnumerable<SystemReportSensorSample>? sensorHistory,
        IEnumerable<SystemReportCpuPathTracingRun>? cpuPathTracingRuns)
    {
        SystemReportSensorSample[] sensorSamples = (sensorHistory ?? Array.Empty<SystemReportSensorSample>())
            .Where(sample => double.IsFinite(sample.Value))
            .OrderBy(sample => sample.CapturedAtUtc)
            .TakeLast(MaxSensorHistorySamples)
            .ToArray();
        var inventoryTemperatures = new List<SystemReportSensorSample>();
        foreach (StorageDiskInfo disk in s.Disks)
        {
            if (sensorSamples.Any(sample => sample.HardwareType.Equals("Disk", StringComparison.OrdinalIgnoreCase)
                && sample.HardwareName.Equals(disk.Model, StringComparison.OrdinalIgnoreCase)
                && sample.SensorType.Equals("Temperature", StringComparison.OrdinalIgnoreCase)))
                continue;

            NvmeSmartHealthInfo? nvme = s.NvmeHealth.FirstOrDefault(health =>
                health.DeviceId.Equals(disk.Id, StringComparison.OrdinalIgnoreCase));
            StorageReliabilityInfo? reliability = s.StorageReliability.FirstOrDefault(health =>
                health.DeviceId.Equals(disk.Id, StringComparison.OrdinalIgnoreCase));
            (double? TemperatureC, string Source) current = disk.TemperatureC is double diskTemperature
                ? (diskTemperature, "Inventário do armazenamento")
                : nvme?.TemperatureC is int nvmeTemperature
                    ? (nvmeTemperature, "SMART/Health NVMe")
                    : reliability?.TemperatureC is int reliabilityTemperature
                        ? (reliabilityTemperature, "Windows Storage Reliability")
                        : (null, string.Empty);
            if (current.TemperatureC is not double value || !TemperatureSampleSummaryPolicy.IsValid(value))
                continue;
            inventoryTemperatures.Add(new SystemReportSensorSample(s.CapturedAtUtc, $"disk-inventory:{disk.Id}",
                disk.Model, "Disk", "Temperatura atual do inventário", "Temperature", value, "°C", current.Source));
        }
        if (inventoryTemperatures.Count > 0)
            sensorSamples = sensorSamples.Concat(inventoryTemperatures).OrderBy(sample => sample.CapturedAtUtc)
                .TakeLast(MaxSensorHistorySamples).ToArray();
        var diskLabelById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < s.Disks.Count; index++)
            diskLabelById.TryAdd(s.Disks[index].Id, anonymize ? $"Disco {index + 1}" : s.Disks[index].Id);
        string[] sensitiveValues = anonymize
            ? GetSensitiveValues(s).Concat(sensorSamples.Select(sample => sample.SensorId))
                .Where(value => !string.IsNullOrWhiteSpace(value) && value.Length >= 4)
                .Select(value => value!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(value => value.Length)
                .ToArray()
            : [];
        string ReportText(string value) => Sanitize(value, anonymize, sensitiveValues);
        string? OptionalReportText(string? value) => value is null ? null : ReportText(value);
        SystemReportTemperatureSummary[] temperatureSummaries = sensorSamples
            .Where(sample => sample.SensorType.Equals("Temperature", StringComparison.OrdinalIgnoreCase)
                && !StorageTemperatureMatcher.IsTemperatureThresholdReading(sample.SensorName)
                && (sample.Unit.Equals("°C", StringComparison.OrdinalIgnoreCase)
                    || sample.Unit.Equals("C", StringComparison.OrdinalIgnoreCase)
                    || sample.Unit.Equals("Celsius", StringComparison.OrdinalIgnoreCase))
                && TemperatureSampleSummaryPolicy.IsValid(sample.Value))
            .GroupBy(sample => string.Join('\u001f', sample.SensorId, sample.HardwareType, sample.HardwareName,
                sample.SensorName, sample.Source, sample.Unit), StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                SystemReportSensorSample[] ordered = group.OrderBy(sample => sample.CapturedAtUtc).ToArray();
                TemperatureSampleSummary summary = TemperatureSampleSummaryPolicy.Summarize(
                    ordered.Select(sample => sample.Value), ordered[^1].Value)!;
                SystemReportSensorSample latest = ordered[^1];
                return new SystemReportTemperatureSummary(
                    ordered[0].CapturedAtUtc,
                    latest.CapturedAtUtc,
                    anonymize ? null : OptionalReportText(latest.SensorId),
                    ReportText(latest.HardwareName),
                    ReportText(latest.HardwareType),
                    ReportText(latest.SensorName),
                    ReportText(latest.Source),
                    ReportText(latest.Unit),
                    summary.CurrentC,
                    summary.MaximumC,
                    summary.AverageC,
                    summary.SampleCount);
            })
            .OrderBy(summary => summary.HardwareName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(summary => summary.SensorName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new ReportDocument(
            Schema: "my-tali-system-report",
            SchemaVersion: 8,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            CapturedAtUtc: s.CapturedAtUtc,
            Anonymized: anonymize,
            Product: "My Tali",
            Creator: "Pablo H. P. Silva (Sable)",
            Inspiration: "Thalita Azevedo d M",
            Windows: new WindowsReport(ReportText(s.Windows.Caption), s.Windows.Build, ReportText(s.Windows.DisplayVersion), ReportText(s.Windows.EditionKind),
                ReportText(s.Windows.OsArch), s.Windows.IsWin11, ReportText(s.Windows.SupportState)),
            System: new MachineReport(
                anonymize ? "Anônimo" : ReportText(s.MachineModel),
                anonymize ? "Anônima" : ReportText(s.Motherboard),
                ReportText(s.BiosVersion),
                s.IsLaptop,
                s.IsVm,
                s.RamTotalGB,
                s.SystemDriveFreeGB),
            Cpu: new CpuReport(ReportText(s.Cpu.Name), ReportText(s.Cpu.Vendor), ReportText(s.Cpu.Arch), ReportText(s.Cpu.MicroArch), s.Cpu.Cores, s.Cpu.Threads,
                s.Cpu.L2CacheKB, s.Cpu.L3CacheKB > 0 ? s.Cpu.L3CacheKB : null, s.Cpu.CurrentClockMHz,
                s.Cpu.MaxClockMHz > 0 ? s.Cpu.MaxClockMHz : null),
            MemoryModules: s.Dimms.Select((dimm, index) => new MemoryReport(
                anonymize ? $"Módulo {index + 1}" : dimm.Slot,
                dimm.CapacityGB,
                ReportText(dimm.MemoryType),
                dimm.RatedMTs,
                dimm.ConfiguredMTs,
                anonymize ? "Redigido" : dimm.Manufacturer,
                anonymize ? "Redigido" : dimm.PartNumber)).ToArray(),
            Gpus: s.Gpus.Select(gpu => new GpuReport(ReportText(gpu.Name), ReportText(gpu.Vendor),
                anonymize ? null : gpu.DeviceId,
                anonymize ? null : gpu.SubsystemId,
                gpu.IsDiscrete, ReportText(gpu.DriverVersion), ReportText(gpu.WddmVersion), ReportText(gpu.RebarState), ReportText(gpu.HagsState),
                gpu.DedicatedVideoMemoryBytes, gpu.DedicatedSystemMemoryBytes, gpu.SharedSystemMemoryBytes,
                gpu.AdapterRevision, OptionalReportText(gpu.DxgiDescription), ReportText(gpu.DxgiStatus), gpu.DriverIsSigned, OptionalReportText(gpu.DriverSigner),
                OptionalReportText(gpu.Direct3D12FeatureLevel), ReportText(gpu.Direct3D12Status))).ToArray(),
            Disks: s.Disks.Select((disk, index) => new DiskReport(
                anonymize ? $"Disco {index + 1}" : disk.Id,
                ReportText(disk.Model),
                ReportText(disk.BusType),
                ReportText(disk.MediaType),
                ReportText(disk.HealthStatus),
                disk.SizeAvailable ? disk.SizeGB : null,
                ReportText(disk.Firmware),
                disk.TemperatureC,
                disk.IsSystemDisk,
                ToReliability(s.StorageReliability.FirstOrDefault(c => c.DeviceId.Equals(disk.Id, StringComparison.OrdinalIgnoreCase))),
                ToNvme(s.NvmeHealth.FirstOrDefault(c => c.DeviceId.Equals(disk.Id, StringComparison.OrdinalIgnoreCase))),
                ToAta(s.AtaSmartHealth.FirstOrDefault(c => c.DeviceId.Equals(disk.Id, StringComparison.OrdinalIgnoreCase))))).ToArray(),
            StorageReadStatus: ReportText(s.StorageReadStatus),
            Volumes: s.Volumes.Select((volume, index) => new VolumeReport(
                anonymize ? $"Volume {index + 1}" : volume.DeviceId,
                anonymize ? "Volume" : volume.Label,
                ReportText(volume.FileSystem),
                ReportText(volume.Kind),
                volume.TotalBytes,
                volume.FreeBytes,
                volume.IsSystemVolume,
                anonymize ? volume.PhysicalDiskIds.Select(id => diskLabelById.GetValueOrDefault(id, "Disco" )).ToArray() : volume.PhysicalDiskIds.ToArray())).ToArray(),
            Monitors: s.Monitors.Select((monitor, index) => new MonitorReport(
                anonymize ? $"Monitor {index + 1}" : monitor.Name,
                ReportText(monitor.Manufacturer),
                anonymize ? null : monitor.Serial,
                ReportText(monitor.Resolution),
                monitor.ActiveHz,
                ReportText(monitor.ConnectionType),
                ReportText(monitor.VrrDeclared),
                ReportText(monitor.VrrActive),
                ReportText(monitor.HdrState),
                monitor.EdidAvailable)).ToArray(),
            Network: s.NetworkAdapters.Select((network, index) => new NetworkReport(
                anonymize ? $"Adaptador {index + 1}" : network.AdapterName,
                ReportText(network.Kind),
                ReportText(network.LinkSpeed),
                ReportText(network.DriverVersion),
                network.RssEnabled,
                network.GatewayAvgMs,
                network.GatewayJitterMs,
                network.PublicPingMs,
                network.PacketLossPct,
                network.LoadedGatewayMs,
                network.LoadedPublicPingMs,
                network.BufferbloatDeltaMs,
                anonymize ? null : network.ActiveDnsServers)).ToArray(),
            Security: new SecurityReport(s.Security.HvciRunning, s.Security.HvciLocked, ReportText(s.Security.SecureBootState),
                ReportText(s.Security.TpmState), s.Security.DefenderAvailable, s.Security.DefenderActive, ReportText(s.Security.DefenderMode),
                s.Security.RealTimeProtection, s.Security.ActiveThreatsCount, s.Security.FailedRemediationCount),
            Peripherals: s.Peripherals.Select(device => new PeripheralReport(ReportText(device.DeviceClass), ReportText(device.FriendlyName),
                ReportText(device.Status), anonymize ? null : device.HardwareId, device.IsPhantom)).ToArray(),
            Startup: s.StartupEntries.Select((entry, index) => new StartupReport(
                anonymize ? $"Item de inicialização {index + 1}" : entry.Name,
                anonymize ? "Redigido" : entry.Publisher,
                ReportText(entry.Scope), ReportText(entry.SourceType), entry.Enabled, entry.CriticalProtected)).ToArray(),
            WindowsSettings: new WindowsSettingsReport(ReportText(s.ActivePowerPlanName), anonymize ? null : s.ActivePowerPlanGuid,
                s.ActivePowerPlanIsStock, s.GameModeEnabled, s.GameDvrBackgroundEnabled, s.HagsRegValue,
                s.TrimNtfsDisabled, s.WidgetsPolicyValue, s.DeliveryOptimizationPolicyValue, s.DriverUpdatePolicyValue,
                s.MmcssSystemResponsiveness, s.FastStartupEnabled, s.MpoOverlayTestMode),
            Performance: (performanceRuns ?? Array.Empty<SystemReportPerformanceRun>()).TakeLast(100)
                .Select(run => new PerformanceReport(run.CapturedAtUtc, run.FrameCount, run.DurationSec, run.AvgFps,
                    run.MedianFrameMs, run.P95FrameMs, run.P99FrameMs, run.OnePercentLowFps, run.PointOnePercentLowFps,
                    run.StutterPct, run.AvgGpuBusyMs, anonymize ? null : Sanitize(run.ProcessName, false, []),
                    run.BottleneckClassification, run.BottleneckConfidence, run.GpuBusyToFrameTimePercent,
                    run.AvgCpuBusyMs, run.AvgCpuWaitMs, run.CpuBusyToFrameTimePercent, run.CpuWaitToFrameTimePercent,
                    run.PotentialFrameRateCapFps, ToResourceContext(run.ResourceContext, anonymize, sensitiveValues))).ToArray(),
            CpuPathTracingBenchmarks: (cpuPathTracingRuns ?? Array.Empty<SystemReportCpuPathTracingRun>())
                .Where(IsValidCpuPathTracingRun)
                .TakeLast(100)
                .Select(run => new CpuPathTracingBenchmarkReport(run.CapturedAtUtc,
                    Sanitize(run.ProcessorName, anonymize, sensitiveValues), run.LogicalProcessors, run.Mode, run.RunKind,
                    run.Width, run.Height, run.SamplesPerPixel, run.ActiveThreads, run.SamplesProcessed,
                    run.DurationSeconds, run.SamplesPerSecond, run.Score, run.RendererVersion))
                .ToArray(),
            SensorHistory: sensorSamples
                .Select(sample => new SensorSampleReport(sample.CapturedAtUtc,
                    anonymize ? null : Sanitize(sample.SensorId, false, []),
                    Sanitize(sample.HardwareName, anonymize, sensitiveValues),
                    Sanitize(sample.HardwareType, anonymize, sensitiveValues),
                    Sanitize(sample.SensorName, anonymize, sensitiveValues),
                    Sanitize(sample.SensorType, anonymize, sensitiveValues),
                    sample.Value,
                    Sanitize(sample.Unit, anonymize, sensitiveValues),
                    Sanitize(sample.Source, anonymize, sensitiveValues))).ToArray(),
            TemperatureSummaries: temperatureSummaries,
            Activity: (activity ?? Array.Empty<SystemReportActivity>()).TakeLast(100)
                .Select(x => new ActivityReport(x.TimestampUtc, Sanitize(x.Category, anonymize, sensitiveValues), Sanitize(x.Message, anonymize, sensitiveValues)))
                .ToArray());
    }

    private static bool IsValidCpuPathTracingRun(SystemReportCpuPathTracingRun run) =>
        run.Width > 0 && run.Height > 0 && run.LogicalProcessors > 0 && run.ActiveThreads > 0 &&
        run.SamplesPerPixel > 0 && run.SamplesProcessed > 0 &&
        double.IsFinite(run.DurationSeconds) && run.DurationSeconds > 0 &&
        double.IsFinite(run.SamplesPerSecond) && run.SamplesPerSecond > 0 &&
        (run.Score is null || double.IsFinite(run.Score.Value) && run.Score.Value >= 0);

    private static string[] GetSensitiveValues(SystemSnapshot snapshot) => new[]
        {
            new[] { snapshot.ActivePowerPlanGuid },
            snapshot.Monitors.Select(x => x.Serial),
            snapshot.Gpus.SelectMany(x => new[] { x.DeviceId, x.SubsystemId }),
            snapshot.Peripherals.Select(x => x.HardwareId),
            snapshot.NetworkAdapters.SelectMany(x => new[] { x.AdapterName, x.ActiveDnsServers }),
            snapshot.Volumes.SelectMany(x => new[] { x.DeviceId, x.Label }),
            snapshot.Disks.Select(x => x.Id),
            snapshot.Dimms.SelectMany(x => new[] { x.Slot, x.PartNumber })
        }
        .SelectMany(x => x)
        .Where(value => !string.IsNullOrWhiteSpace(value) && value.Length >= 4)
        .Select(value => value!)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(value => value.Length)
        .ToArray();

    private static ReliabilityReport? ToReliability(StorageReliabilityInfo? value) => value is null ? null : new ReliabilityReport(
        value.TemperatureC, value.TemperatureMaxC, value.PowerOnHours, value.WearPercent, value.ReadErrorsTotal,
        value.ReadErrorsCorrected, value.ReadErrorsUncorrected, value.WriteErrorsTotal, value.WriteErrorsCorrected,
        value.WriteErrorsUncorrected, value.ReadLatencyMaxMs, value.WriteLatencyMaxMs, value.FlushLatencyMaxMs,
        value.ManufactureDate, value.StartStopCycleCount, value.StartStopCycleCountMax,
        value.LoadUnloadCycleCount, value.LoadUnloadCycleCountMax);

    private static NvmeHealthReport? ToNvme(NvmeSmartHealthInfo? value) => value is null ? null : new NvmeHealthReport(
        value.CapturedAtUtc, value.CriticalWarningBits, value.TemperatureC, value.AvailableSparePercent,
        value.AvailableSpareThresholdPercent, value.PercentageUsed,
        value.PowerOnHours?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        value.MediaErrors?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        value.ErrorInfoLogEntryCount?.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static AtaHealthReport? ToAta(AtaSmartHealthInfo? value) => value is null ? null : new AtaHealthReport(
        value.CapturedAtUtc, value.ThresholdExceeded,
        value.Attributes.Select(attribute => new AtaAttributeReport(attribute.Id, attribute.CurrentValue,
            attribute.WorstValue, attribute.RawValue.ToString("X12", System.Globalization.CultureInfo.InvariantCulture),
            attribute.Threshold)).ToArray());

    private static SystemReportResourceContext? ToResourceContext(SystemReportResourceContext? context, bool anonymize,
        IReadOnlyList<string> sensitiveValues)
    {
        if (context is null) return null;
        return context with
        {
            Gpus = context.Gpus.Select((gpu, index) => gpu with
            {
                DeviceName = anonymize ? $"GPU {index + 1}" : Sanitize(gpu.DeviceName, false, []),
            }).ToArray(),
            SamplingSource = Sanitize(context.SamplingSource, anonymize, sensitiveValues),
        };
    }

    private static string Sanitize(string? value, bool anonymize, IReadOnlyList<string> sensitiveValues)
    {
        return LogSanitizer.Sanitize(value, sensitiveValues, maskMachineIdentity: anonymize, maximumLength: 512);
    }

    [GeneratedRegex("(?i)(?:[A-Z]:\\\\|\\\\\\\\)[^,;<>\\\"|]+")]
    private static partial Regex AbsolutePathRegex();

    [GeneratedRegex(@"(?i)\b(?:\d{1,3}\.){3}\d{1,3}\b|\b(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}\b|\b(?:[0-9a-f]{1,4}:){2,7}[0-9a-f]{0,4}(?:%[0-9a-z_.-]+)?\b")]
    private static partial Regex NetworkAddressRegex();

    [GeneratedRegex(@"\b[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\b", RegexOptions.IgnoreCase)]
    private static partial Regex GuidRegex();

    private sealed record ReportDocument(string Schema, int SchemaVersion, DateTimeOffset GeneratedAtUtc,
        DateTimeOffset CapturedAtUtc, bool Anonymized, string Product, string Creator, string Inspiration,
        WindowsReport Windows, MachineReport System, CpuReport Cpu, IReadOnlyList<MemoryReport> MemoryModules,
        IReadOnlyList<GpuReport> Gpus, IReadOnlyList<DiskReport> Disks, string StorageReadStatus, IReadOnlyList<VolumeReport> Volumes,
        IReadOnlyList<MonitorReport> Monitors, IReadOnlyList<NetworkReport> Network, SecurityReport Security,
        IReadOnlyList<PeripheralReport> Peripherals, IReadOnlyList<StartupReport> Startup,
        WindowsSettingsReport WindowsSettings, IReadOnlyList<PerformanceReport> Performance,
        IReadOnlyList<CpuPathTracingBenchmarkReport> CpuPathTracingBenchmarks,
        IReadOnlyList<SensorSampleReport> SensorHistory,
        IReadOnlyList<SystemReportTemperatureSummary> TemperatureSummaries,
        IReadOnlyList<ActivityReport> Activity);

    private sealed record WindowsReport(string Edition, int Build, string Release, string EditionKind, string Architecture,
        bool IsWindows11, string SupportState);
    private sealed record MachineReport(string Model, string Motherboard, string BiosVersion, bool IsLaptop, bool IsVm,
        double RamTotalGB, double? SystemDriveFreeGB);
    private sealed record CpuReport(string Name, string Vendor, string Architecture, string Microarchitecture, int Cores,
        int Threads, int? L2CacheKB, long? L3CacheKB, int? CurrentClockMHz, int? MaxClockMHz);
    private sealed record MemoryReport(string Slot, double CapacityGB, string Type, int RatedMTs, int ConfiguredMTs,
        string Manufacturer, string PartNumber);
    private sealed record GpuReport(string Name, string Vendor, string? DeviceId, string? SubsystemId, bool IsDiscrete,
        string DriverVersion, string WddmVersion, string RebarState, string HagsState,
        ulong? DedicatedVideoMemoryBytes, ulong? DedicatedSystemMemoryBytes, ulong? SharedSystemMemoryBytes,
        uint? AdapterRevision, string? DxgiDescription, string DxgiStatus, bool? DriverIsSigned, string? DriverSigner,
        string? Direct3D12FeatureLevel, string Direct3D12Status);
    private sealed record DiskReport(string Id, string Model, string BusType, string MediaType, string HealthStatus,
        double? CapacityGB, string Firmware, double? TemperatureC, bool IsSystemDisk, ReliabilityReport? Reliability,
        NvmeHealthReport? NvmeHealth, AtaHealthReport? AtaSmart);
    private sealed record NvmeHealthReport(DateTimeOffset CapturedAtUtc, NvmeCriticalWarningBits CriticalWarningBits,
        int? TemperatureC, byte? AvailableSparePercent, byte? AvailableSpareThresholdPercent, byte? PercentageUsed,
        string? PowerOnHours, string? MediaErrors, string? ErrorInfoLogEntryCount);
    private sealed record AtaHealthReport(DateTimeOffset CapturedAtUtc, bool? ThresholdExceeded,
        IReadOnlyList<AtaAttributeReport> Attributes);
    private sealed record AtaAttributeReport(byte Id, byte CurrentValue, byte WorstValue, string RawValueHex, byte? Threshold);
    private sealed record ReliabilityReport(int? TemperatureC, int? TemperatureMaxC, ulong? PowerOnHours, int? WearPercent,
        ulong? ReadErrorsTotal, ulong? ReadErrorsCorrected, ulong? ReadErrorsUncorrected, ulong? WriteErrorsTotal,
        ulong? WriteErrorsCorrected, ulong? WriteErrorsUncorrected, ulong? ReadLatencyMaxMs, ulong? WriteLatencyMaxMs,
        ulong? FlushLatencyMaxMs, string? ManufactureDate, uint? StartStopCycleCount, uint? StartStopCycleCountMax,
        uint? LoadUnloadCycleCount, uint? LoadUnloadCycleCountMax);
    private sealed record VolumeReport(string DeviceId, string Label, string FileSystem, string Kind, ulong? TotalBytes,
        ulong? FreeBytes, bool IsSystemVolume, IReadOnlyList<string> PhysicalDiskIds);
    private sealed record MonitorReport(string Name, string Manufacturer, string? Serial, string Resolution, int? ActiveHz,
        string ConnectionType, string VrrDeclared, string VrrActive, string HdrState, bool EdidAvailable);
    private sealed record NetworkReport(string AdapterName, string Kind, string LinkSpeed, string DriverVersion,
        bool? RssEnabled, double? GatewayAvgMs, double? GatewayJitterMs, double? PublicPingMs, double? PacketLossPct,
        double? LoadedGatewayMs, double? LoadedPublicPingMs, double? BufferbloatDeltaMs, string? ActiveDnsServers);
    private sealed record SecurityReport(bool? HvciRunning, bool? HvciLocked, string SecureBootState, string TpmState,
        bool DefenderAvailable, bool DefenderActive, string DefenderMode, bool RealTimeProtection, int ActiveThreatsCount,
        int FailedRemediationCount);
    private sealed record PeripheralReport(string DeviceClass, string FriendlyName, string Status, string? HardwareId,
        bool IsPhantom);
    private sealed record StartupReport(string Name, string Publisher, string Scope, string SourceType,
        bool Enabled, bool CriticalProtected);
    private sealed record WindowsSettingsReport(string ActivePowerPlanName, string? ActivePowerPlanGuid,
        bool ActivePowerPlanIsStock, bool? GameModeEnabled, bool? GameDvrBackgroundEnabled, int? HagsRegValue,
        int? TrimNtfsDisabled, int? WidgetsPolicyValue, int? DeliveryOptimizationPolicyValue,
        int? DriverUpdatePolicyValue, int? MmcssSystemResponsiveness, int? FastStartupEnabled, int? MpoOverlayTestMode);
    private sealed record PerformanceReport(DateTimeOffset CapturedAtUtc, int FrameCount, double DurationSec, double AvgFps,
        double MedianFrameMs, double P95FrameMs, double P99FrameMs, double OnePercentLowFps, double PointOnePercentLowFps,
        double StutterPct, double? AvgGpuBusyMs, string? ProcessName, string BottleneckClassification,
        string BottleneckConfidence, double? GpuBusyToFrameTimePercent, double? AvgCpuBusyMs, double? AvgCpuWaitMs,
        double? CpuBusyToFrameTimePercent, double? CpuWaitToFrameTimePercent, double? PotentialFrameRateCapFps,
        SystemReportResourceContext? ResourceContext);
    private sealed record CpuPathTracingBenchmarkReport(DateTimeOffset CapturedAtUtc, string ProcessorName,
        int LogicalProcessors, string Mode, string RunKind, int Width, int Height, int SamplesPerPixel,
        int ActiveThreads, long SamplesProcessed, double DurationSeconds, double SamplesPerSecond,
        double? Score, string RendererVersion);
    private sealed record SensorSampleReport(DateTimeOffset CapturedAtUtc, string? SensorId, string HardwareName,
        string HardwareType, string SensorName, string SensorType, double Value, string Unit, string Source);
    private sealed record ActivityReport(DateTimeOffset TimestampUtc, string Category, string Message);
}
