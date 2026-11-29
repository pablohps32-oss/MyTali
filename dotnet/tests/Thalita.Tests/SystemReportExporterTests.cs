using System.Text.Json;
using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class SystemReportExporterTests
{
    [Fact]
    public void JsonReportIsVersionedAndRedactsHardwareAndNetworkIdentifiersByDefault()
    {
        string json = SystemReportExporter.CreateJson(CreateSnapshot(),
        [
            new SystemReportActivity(DateTimeOffset.UnixEpoch, "Relatório", "arquivo C:\\Users\\pessoa\\privado.txt; IP 192.168.1.10; adaptador ADAPTER-SECRET")
        ]);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal(8, root.GetProperty("SchemaVersion").GetInt32());
        Assert.True(root.GetProperty("Anonymized").GetBoolean());
        Assert.Equal("Pablo H. P. Silva (Sable)", root.GetProperty("Creator").GetString());
        Assert.Equal("Thalita Azevedo d M", root.GetProperty("Inspiration").GetString());
        Assert.Equal("Anônimo", root.GetProperty("System").GetProperty("Model").GetString());
        Assert.Equal("Indisponível", root.GetProperty("Disks")[0].GetProperty("HealthStatus").GetString());
        Assert.Contains("temperatura 0/1", root.GetProperty("StorageReadStatus").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.True(root.GetProperty("Disks")[0].GetProperty("CapacityGB").ValueKind == JsonValueKind.Null);
        Assert.True(root.GetProperty("Gpus")[0].GetProperty("DeviceId").ValueKind == JsonValueKind.Null);
        Assert.True(root.GetProperty("Monitors")[0].GetProperty("Serial").ValueKind == JsonValueKind.Null);
        Assert.True(root.GetProperty("Network")[0].GetProperty("ActiveDnsServers").ValueKind == JsonValueKind.Null);
        Assert.DoesNotContain("SERIAL-SECRET", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PCI\\VEN_1234", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ADAPTER-SECRET", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("192.168.1.10", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users\\pessoa", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("volume-pessoal", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void JsonCanIncludeIdentifiersOnlyWhenAnonymizationIsExplicitlyDisabled()
    {
        string json = SystemReportExporter.CreateJson(CreateSnapshot(), anonymize: false);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal("SERIAL-SECRET", root.GetProperty("Monitors")[0].GetProperty("Serial").GetString());
        Assert.Equal("PCI\\VEN_1234", root.GetProperty("Gpus")[0].GetProperty("DeviceId").GetString());
        Assert.Equal("ADAPTER-SECRET", root.GetProperty("Network")[0].GetProperty("AdapterName").GetString());
        Assert.Equal("192.168.1.1", root.GetProperty("Network")[0].GetProperty("ActiveDnsServers").GetString());
        Assert.Equal("volume-pessoal", root.GetProperty("Volumes")[0].GetProperty("Label").GetString());
    }

    [Fact]
    public void AtaSmartReportPreservesRawValuesAndDeviceThresholdWithoutPhysicalIdByDefault()
    {
        SystemSnapshot source = CreateSnapshot();
        SystemSnapshot snapshot = source with
        {
            Disks = [source.Disks[0] with { BusType = "SATA", MediaType = "HDD" }],
            AtaSmartHealth = [new AtaSmartHealthInfo("disk-unique-secret", DateTimeOffset.UnixEpoch,
                [new AtaSmartAttribute(197, 5, 4, 0x1234, 10)], true)]
        };

        using JsonDocument document = JsonDocument.Parse(SystemReportExporter.CreateJson(snapshot));
        JsonElement disk = document.RootElement.GetProperty("Disks")[0];
        JsonElement ata = disk.GetProperty("AtaSmart");

        Assert.Equal("Disco 1", disk.GetProperty("Id").GetString());
        Assert.True(ata.GetProperty("ThresholdExceeded").GetBoolean());
        Assert.Equal("000000001234", ata.GetProperty("Attributes")[0].GetProperty("RawValueHex").GetString());
        Assert.Equal((byte)10, ata.GetProperty("Attributes")[0].GetProperty("Threshold").GetByte());
        Assert.DoesNotContain("disk-unique-secret", document.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SystemReportNeverExportsRawStartupCommands()
    {
        const string privateCommand = "C:\\Users\\pessoa\\AppData\\Local\\Vendor\\app.exe --account private";
        SystemSnapshot snapshot = CreateSnapshot() with
        {
            StartupEntries = [new StartupEntry("startup-id", "VendorApp", "Unknown", "HKCU\\Run", true, false)
            {
                Command = privateCommand,
                RegistryValueName = "VendorApp",
                RegistryValueKind = "String"
            }]
        };

        string json = SystemReportExporter.CreateJson(snapshot, anonymize: false);

        Assert.DoesNotContain(privateCommand, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("VendorApp", json, StringComparison.Ordinal);
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal(StartupEntry.RegistryRunSource,
            document.RootElement.GetProperty("Startup")[0].GetProperty("SourceType").GetString());
    }

    [Fact]
    public void StartupItemNamesAreRedactedByDefaultButScopeAndStateRemainUseful()
    {
        SystemSnapshot snapshot = CreateSnapshot() with
        {
            StartupEntries = [new StartupEntry("startup-id", "PersonalFinance.Sync", "Vendor", "Pasta Inicializar · usuário atual", true, false)
            {
                SourceType = StartupEntry.UserStartupFolderSource,
                FilePath = @"C:\Users\private\AppData\Roaming\startup\PersonalFinance.Sync.lnk",
                ContentSha256 = new string('a', 64)
            }]
        };

        using JsonDocument document = JsonDocument.Parse(SystemReportExporter.CreateJson(snapshot, anonymize: true));
        JsonElement startup = document.RootElement.GetProperty("Startup")[0];

        Assert.Equal("Item de inicialização 1", startup.GetProperty("Name").GetString());
        Assert.Equal("Redigido", startup.GetProperty("Publisher").GetString());
        Assert.Equal("Pasta Inicializar · usuário atual", startup.GetProperty("Scope").GetString());
        Assert.True(startup.GetProperty("Enabled").GetBoolean());
        Assert.DoesNotContain("PersonalFinance.Sync", document.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"C:\Users\private", document.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SystemReportIncludesAdditionalWindowsStorageReliabilityCounters()
    {
        SystemSnapshot source = CreateSnapshot() with
        {
            StorageReliability = [new StorageReliabilityInfo("disk-unique-secret", 41, 70, 1234, 10, 0, 0, 0,
                0, 0, 0, 3, 4, 5)
            {
                ManufactureDate = "Year: 2021 Week: 17",
                StartStopCycleCount = 95,
                StartStopCycleCountMax = 100,
                LoadUnloadCycleCount = 125,
                LoadUnloadCycleCountMax = 300
            }]
        };

        using JsonDocument report = JsonDocument.Parse(SystemReportExporter.CreateJson(source));
        JsonElement reliability = report.RootElement.GetProperty("Disks")[0].GetProperty("Reliability");

        Assert.Equal("Year: 2021 Week: 17", reliability.GetProperty("ManufactureDate").GetString());
        Assert.Equal(95u, reliability.GetProperty("StartStopCycleCount").GetUInt32());
        Assert.Equal(100u, reliability.GetProperty("StartStopCycleCountMax").GetUInt32());
        Assert.Equal(125u, reliability.GetProperty("LoadUnloadCycleCount").GetUInt32());
        Assert.Equal(300u, reliability.GetProperty("LoadUnloadCycleCountMax").GetUInt32());
    }

    [Fact]
    public void SystemReportIncludesNvmeHealthWithoutExportingThePhysicalDeviceId()
    {
        SystemSnapshot source = CreateSnapshot() with
        {
            NvmeHealth = [new NvmeSmartHealthInfo("disk-unique-secret", DateTimeOffset.UnixEpoch,
                NvmeCriticalWarningBits.AvailableSpareBelowThreshold, 44, 9, 10, 255,
                new System.Numerics.BigInteger(1234567890123456789L), new System.Numerics.BigInteger(7), null)]
        };

        string json = SystemReportExporter.CreateJson(source);
        using JsonDocument report = JsonDocument.Parse(json);
        JsonElement disk = report.RootElement.GetProperty("Disks")[0];
        JsonElement nvme = disk.GetProperty("NvmeHealth");

        Assert.Equal(8, report.RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.Equal(44, nvme.GetProperty("TemperatureC").GetInt32());
        Assert.Equal(9, nvme.GetProperty("AvailableSparePercent").GetByte());
        Assert.Equal(255, nvme.GetProperty("PercentageUsed").GetByte());
        Assert.Equal("1234567890123456789", nvme.GetProperty("PowerOnHours").GetString());
        Assert.Equal("7", nvme.GetProperty("MediaErrors").GetString());
        Assert.Equal(JsonValueKind.Null, nvme.GetProperty("ErrorInfoLogEntryCount").ValueKind);
        Assert.DoesNotContain("disk-unique-secret", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CpuReportIncludesReportedCachesAndClockWithoutInventingMissingValues()
    {
        SystemSnapshot source = CreateSnapshot();
        CpuInfo cpu = source.Cpu with { L2CacheKB = 1024, L3CacheKB = 32768, CurrentClockMHz = 3600, MaxClockMHz = 4400 };
        string json = SystemReportExporter.CreateJson(source with { Cpu = cpu });
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement reportCpu = document.RootElement.GetProperty("Cpu");

        Assert.Equal(8, document.RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.Equal(1024, reportCpu.GetProperty("L2CacheKB").GetInt32());
        Assert.Equal(32768, reportCpu.GetProperty("L3CacheKB").GetInt64());
        Assert.Equal(3600, reportCpu.GetProperty("CurrentClockMHz").GetInt32());
        Assert.Equal(4400, reportCpu.GetProperty("MaxClockMHz").GetInt32());

        CpuInfo unavailableCpu = source.Cpu with { L2CacheKB = null, L3CacheKB = 0, CurrentClockMHz = null, MaxClockMHz = 0 };
        using JsonDocument unavailable = JsonDocument.Parse(SystemReportExporter.CreateJson(source with { Cpu = unavailableCpu }));
        JsonElement unavailableReportCpu = unavailable.RootElement.GetProperty("Cpu");
        Assert.Equal(JsonValueKind.Null, unavailableReportCpu.GetProperty("L2CacheKB").ValueKind);
        Assert.Equal(JsonValueKind.Null, unavailableReportCpu.GetProperty("L3CacheKB").ValueKind);
        Assert.Equal(JsonValueKind.Null, unavailableReportCpu.GetProperty("CurrentClockMHz").ValueKind);
        Assert.Equal(JsonValueKind.Null, unavailableReportCpu.GetProperty("MaxClockMHz").ValueKind);
    }

    [Fact]
    public void JsonReportsDxgiGpuMemoryAsCapacityAndPreservesUnavailableFields()
    {
        SystemSnapshot source = CreateSnapshot();
        GpuInfo gpu = source.Gpus[0] with
        {
            DedicatedVideoMemoryBytes = 8UL * 1024 * 1024 * 1024,
            DedicatedSystemMemoryBytes = 0,
            SharedSystemMemoryBytes = 16UL * 1024 * 1024 * 1024,
            AdapterRevision = 0xA1,
            DxgiDescription = "GPU model DXGI",
            DxgiStatus = "DXGI enumerou 1 adaptador físico.",
            Direct3D12FeatureLevel = "12_1",
            Direct3D12Status = "D3D12 disponível · Feature Level 12_1"
        };

        string json = SystemReportExporter.CreateJson(source with { Gpus = [gpu] });
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement reportGpu = document.RootElement.GetProperty("Gpus")[0];

        Assert.Equal(8UL * 1024 * 1024 * 1024, reportGpu.GetProperty("DedicatedVideoMemoryBytes").GetUInt64());
        Assert.Equal(0UL, reportGpu.GetProperty("DedicatedSystemMemoryBytes").GetUInt64());
        Assert.Equal(0xA1u, reportGpu.GetProperty("AdapterRevision").GetUInt32());
        Assert.Equal("GPU model DXGI", reportGpu.GetProperty("DxgiDescription").GetString());
        Assert.Equal("DXGI enumerou 1 adaptador físico.", reportGpu.GetProperty("DxgiStatus").GetString());
        Assert.Equal("12_1", reportGpu.GetProperty("Direct3D12FeatureLevel").GetString());
        Assert.Equal("D3D12 disponível · Feature Level 12_1", reportGpu.GetProperty("Direct3D12Status").GetString());
        Assert.DoesNotContain("PCI\\VEN_1234", json, StringComparison.OrdinalIgnoreCase);

        GpuInfo withoutD3d12 = source.Gpus[0];
        using JsonDocument unavailable = JsonDocument.Parse(SystemReportExporter.CreateJson(source with { Gpus = [withoutD3d12] }));
        JsonElement unavailableGpu = unavailable.RootElement.GetProperty("Gpus")[0];
        Assert.Equal(JsonValueKind.Null, unavailableGpu.GetProperty("Direct3D12FeatureLevel").ValueKind);
        Assert.Equal("Indisponível", unavailableGpu.GetProperty("Direct3D12Status").GetString());
    }

    [Fact]
    public void JsonReportsWindowsGpuDriverSignatureAndKeepsUnknownStatusNull()
    {
        SystemSnapshot source = CreateSnapshot();
        GpuInfo signed = source.Gpus[0] with
        {
            DriverIsSigned = true,
            DriverSigner = "Microsoft Windows Hardware Compatibility Publisher"
        };
        GpuInfo unsigned = source.Gpus[0] with { Name = "GPU unsigned", DriverIsSigned = false };
        GpuInfo unavailable = source.Gpus[0] with { Name = "GPU unknown", DriverIsSigned = null, DriverSigner = null };

        using JsonDocument document = JsonDocument.Parse(SystemReportExporter.CreateJson(
            source with { Gpus = [signed, unsigned, unavailable] }));
        JsonElement gpus = document.RootElement.GetProperty("Gpus");

        Assert.True(gpus[0].GetProperty("DriverIsSigned").GetBoolean());
        Assert.Equal("Microsoft Windows Hardware Compatibility Publisher", gpus[0].GetProperty("DriverSigner").GetString());
        Assert.False(gpus[1].GetProperty("DriverIsSigned").GetBoolean());
        Assert.Equal(JsonValueKind.Null, gpus[2].GetProperty("DriverIsSigned").ValueKind);
        Assert.Equal(JsonValueKind.Null, gpus[2].GetProperty("DriverSigner").ValueKind);
    }

    [Fact]
    public void PerformanceHistoryIsIncludedButProcessNamesAreHiddenByDefault()
    {
        var run = CreatePerformanceRun();
        string json = SystemReportExporter.CreateJson(CreateSnapshot(), anonymize: true, performanceRuns: [run]);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement performance = document.RootElement.GetProperty("Performance")[0];
        Assert.Equal(100, performance.GetProperty("AvgFps").GetDouble());
        Assert.Equal("Inconclusivo", performance.GetProperty("BottleneckClassification").GetString());
        Assert.Equal(7.5, performance.GetProperty("AvgCpuBusyMs").GetDouble());
        Assert.Equal(75d, performance.GetProperty("CpuBusyToFrameTimePercent").GetDouble());
        Assert.Equal(JsonValueKind.Null, performance.GetProperty("ProcessName").ValueKind);
        Assert.DoesNotContain("private-game.exe", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PerformanceReportIncludesOptionalResourceContextAndPossibleCap()
    {
        SystemReportResourceContext context = new(12, 11, 72, 9.1, 12, 91, 25,
            [new SystemReportGpuResourceSummary("NVIDIA GeForce RTX 3050 PCI\\VEN_10DE&DEV_2507", 10, 93, 50, 12, 82, 10, 1800, 8, 140)
            {
                AverageTemperatureC = 76.4,
                VideoMemorySampleCount = 10,
                AverageLocalVideoMemoryBudgetUsePercent = 96.2,
                HighLocalVideoMemoryBudgetSamplePercent = 80,
                DedicatedVideoMemoryBytes = 8UL * 1024 * 1024 * 1024,
                LastLocalVideoMemoryBudgetBytes = 6UL * 1024 * 1024 * 1024,
                LastLocalVideoMemoryUsageBytes = 6UL * 1024 * 1024 * 1024,
                VideoMemoryStatus = "OK"
            }],
            "global one-second samples");
        SystemReportPerformanceRun run = CreatePerformanceRun() with
        {
            PotentialFrameRateCapFps = 60,
            ResourceContext = context
        };

        using JsonDocument document = JsonDocument.Parse(SystemReportExporter.CreateJson(
            CreateSnapshot(), performanceRuns: [run]));
        JsonElement performance = document.RootElement.GetProperty("Performance")[0];
        JsonElement reportedContext = performance.GetProperty("ResourceContext");

        Assert.Equal(60, performance.GetProperty("PotentialFrameRateCapFps").GetDouble());
        Assert.Equal(12, reportedContext.GetProperty("SampleCount").GetInt32());
        Assert.Equal(72, reportedContext.GetProperty("AverageCpuBusyPercent").GetDouble());
        Assert.Equal(91, reportedContext.GetProperty("AveragePhysicalMemoryUsedPercent").GetDouble());
        Assert.Equal("GPU 1", reportedContext.GetProperty("Gpus")[0].GetProperty("DeviceName").GetString());
        Assert.Equal(76.4, reportedContext.GetProperty("Gpus")[0].GetProperty("AverageTemperatureC").GetDouble());
        Assert.Equal(80, reportedContext.GetProperty("Gpus")[0].GetProperty("HighLocalVideoMemoryBudgetSamplePercent").GetDouble());
        Assert.Equal(6UL * 1024 * 1024 * 1024, reportedContext.GetProperty("Gpus")[0].GetProperty("LastLocalVideoMemoryBudgetBytes").GetUInt64());
        Assert.DoesNotContain("RTX 3050", document.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("VEN_10DE", document.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PerformanceResourceContextKeepsGpuNamesOnlyWhenAnonymizationIsDisabled()
    {
        const string gpuName = "NVIDIA GeForce RTX 3050 PCI\\VEN_10DE&DEV_2507";
        var context = new SystemReportResourceContext(1, 0, null, null, 0, null, null,
            [new SystemReportGpuResourceSummary(gpuName, 0, null, null, 0, null, 0, null, 0, null)], "source");
        string json = SystemReportExporter.CreateJson(CreateSnapshot(), anonymize: false,
            performanceRuns: [CreatePerformanceRun() with { ResourceContext = context }]);

        using JsonDocument document = JsonDocument.Parse(json);
        string? reportedName = document.RootElement.GetProperty("Performance")[0]
            .GetProperty("ResourceContext").GetProperty("Gpus")[0].GetProperty("DeviceName").GetString();
        Assert.Equal(gpuName, reportedName);
    }

    [Fact]
    public void AnonymizedReportSanitizesKnownIdentifiersEmbeddedInOtherHardwareText()
    {
        SystemSnapshot source = CreateSnapshot();
        string pnpId = source.Gpus[0].DeviceId!;
        string diskId = source.Disks[0].Id;
        string monitorSerial = source.Monitors[0].Serial;
        string peripheralId = source.Peripherals[0].HardwareId;
        SystemSnapshot withEmbeddedIdentifiers = source with
        {
            BiosVersion = $"BIOS {monitorSerial}",
            Cpu = source.Cpu with { Name = $"CPU {pnpId}" },
            Gpus = [source.Gpus[0] with { Name = $"GPU {pnpId}" }],
            Disks = [source.Disks[0] with { Model = $"Drive {diskId}" }],
            Monitors = [source.Monitors[0] with { Manufacturer = $"Monitor {monitorSerial}" }],
            Peripherals = [source.Peripherals[0] with { FriendlyName = $"Device {peripheralId}" }],
            ActivePowerPlanName = $"Plan {source.ActivePowerPlanGuid}"
        };

        string json = SystemReportExporter.CreateJson(withEmbeddedIdentifiers);

        Assert.DoesNotContain(pnpId, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(diskId, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(monitorSerial, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(peripheralId, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(source.ActivePowerPlanGuid, json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PerformanceProcessNameAppearsOnlyWhenAnonymizationIsDisabled()
    {
        string json = SystemReportExporter.CreateJson(CreateSnapshot(), anonymize: false,
            performanceRuns: [CreatePerformanceRun()]);

        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal("private-game.exe", document.RootElement.GetProperty("Performance")[0]
            .GetProperty("ProcessName").GetString());
    }

    [Fact]
    public void CpuPathTracingHistoryIsIncludedAndCappedToLatestHundredEntries()
    {
        SystemReportCpuPathTracingRun[] entries = Enumerable.Range(1, 102)
            .Select(index => new SystemReportCpuPathTracingRun(DateTimeOffset.UnixEpoch.AddSeconds(index),
                "AMD Ryzen 5 3600", 12, "MultiCore", "SinglePass", 960, 540, 1024, 12,
                index, 2, 4, 0.0004, "MyTali-PathTracer-1.0"))
            .Append(new SystemReportCpuPathTracingRun(DateTimeOffset.UnixEpoch, "Invalid CPU", 12, "MultiCore",
                "SinglePass", 960, 540, 1024, 12, 100, double.NaN, 4, 0.0004, "test"))
            .ToArray();

        using JsonDocument document = JsonDocument.Parse(SystemReportExporter.CreateJson(CreateSnapshot(),
            cpuPathTracingRuns: entries));
        JsonElement benchmarks = document.RootElement.GetProperty("CpuPathTracingBenchmarks");

        Assert.Equal(100, benchmarks.GetArrayLength());
        Assert.Equal(3, benchmarks[0].GetProperty("SamplesProcessed").GetInt64());
        Assert.Equal(102, benchmarks[benchmarks.GetArrayLength() - 1].GetProperty("SamplesProcessed").GetInt64());
        Assert.Equal(960, benchmarks[0].GetProperty("Width").GetInt32());
        Assert.Equal(0.0004, benchmarks[0].GetProperty("Score").GetDouble(), 8);
        Assert.Equal("AMD Ryzen 5 3600", benchmarks[0].GetProperty("ProcessorName").GetString());
    }

    [Fact]
    public void HtmlReportIncludesCpuPathTracingBenchmarkHistory()
    {
        var run = new SystemReportCpuPathTracingRun(DateTimeOffset.UnixEpoch, "CPU model", 8,
            "SingleCore", "SinglePass", 960, 540, 1024, 1, 530_841_600, 50, 10_616_832,
            1061.6832, "MyTali-PathTracer-1.0");

        string html = SystemReportExporter.CreateHtml(CreateSnapshot(), cpuPathTracingRuns: [run]);

        Assert.Contains("CpuPathTracingBenchmarks", html, StringComparison.Ordinal);
        Assert.Contains("MyTali-PathTracer-1.0", html, StringComparison.Ordinal);
    }

    [Fact]
    public void SensorHistoryIsExportedWithRealValuesAndAnonymizesSensorIdsByDefault()
    {
        var sample = new SystemReportSensorSample(DateTimeOffset.UnixEpoch, "private-sensor-serial-42", "GPU Model",
            "GpuNvidia", "GPU Core Temperature", "Temperature", 62.5, "°C", "LibreHardwareMonitorLib");

        string json = SystemReportExporter.CreateJson(CreateSnapshot(), sensorHistory: [sample]);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement sensor = document.RootElement.GetProperty("SensorHistory")[0];

        Assert.Equal(8, document.RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.Equal(62.5, sensor.GetProperty("Value").GetDouble());
        Assert.Equal("°C", sensor.GetProperty("Unit").GetString());
        Assert.Equal("GPU Model", sensor.GetProperty("HardwareName").GetString());
        Assert.Equal(JsonValueKind.Null, sensor.GetProperty("SensorId").ValueKind);
        Assert.DoesNotContain("private-sensor-serial-42", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TemperatureSummaryReportsCurrentMaximumAndMeanPerSensor()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        SystemReportSensorSample[] samples =
        [
            new(start, "private-gpu-sensor", "GPU Model", "GpuNvidia", "GPU Core", "Temperature", 60, "°C", "LHM"),
            new(start.AddSeconds(1), "private-gpu-sensor", "GPU Model", "GpuNvidia", "GPU Core", "Temperature", 70, "°C", "LHM"),
            new(start, "private-disk-sensor", "Disk Model", "Disk", "Drive Temperature", "Temperature", 35, "°C", "SMART ATA"),
            new(start.AddSeconds(1), "private-disk-sensor", "Disk Model", "Disk", "Drive Temperature", "Temperature", 37, "°C", "SMART ATA"),
            new(start.AddSeconds(1), "private-gpu-limit", "GPU Model", "GpuNvidia", "Critical Temperature", "Temperature", 95, "°C", "LHM"),
            new(start.AddSeconds(2), "private-gpu-sensor", "GPU Model", "GpuNvidia", "GPU Core", "Temperature", double.NaN, "°C", "LHM")
        ];

        using JsonDocument document = JsonDocument.Parse(SystemReportExporter.CreateJson(
            CreateSnapshot(), sensorHistory: samples));
        JsonElement summaries = document.RootElement.GetProperty("TemperatureSummaries");
        JsonElement gpu = summaries.EnumerateArray().Single(summary =>
            summary.GetProperty("HardwareType").GetString() == "GpuNvidia");
        JsonElement disk = summaries.EnumerateArray().Single(summary =>
            summary.GetProperty("HardwareType").GetString() == "Disk");

        Assert.Equal(70, gpu.GetProperty("CurrentValue").GetDouble());
        Assert.Equal(70, gpu.GetProperty("MaximumObservedValue").GetDouble());
        Assert.Equal(65, gpu.GetProperty("AverageValue").GetDouble());
        Assert.Equal(2, gpu.GetProperty("SampleCount").GetInt32());
        Assert.Equal(37, disk.GetProperty("CurrentValue").GetDouble());
        Assert.Equal(36, disk.GetProperty("AverageValue").GetDouble());
        Assert.Equal(JsonValueKind.Null, gpu.GetProperty("SensorId").ValueKind);
        Assert.DoesNotContain("private-gpu-sensor", document.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void TemperatureSummaryIncludesSingleCurrentDiskInventoryReadingWhenNoHistoryExists()
    {
        SystemSnapshot snapshot = CreateSnapshot() with
        {
            Disks = [new StorageDiskInfo("disk-serial-secret", "SSD Model", "NVMe", "SSD", "Healthy", 512,
                "Firmware", 43.5, true)]
        };

        using JsonDocument document = JsonDocument.Parse(SystemReportExporter.CreateJson(snapshot));
        JsonElement summary = Assert.Single(document.RootElement.GetProperty("TemperatureSummaries").EnumerateArray());

        Assert.Equal(43.5, summary.GetProperty("CurrentValue").GetDouble());
        Assert.Equal(43.5, summary.GetProperty("MaximumObservedValue").GetDouble());
        Assert.Equal(43.5, summary.GetProperty("AverageValue").GetDouble());
        Assert.Equal(1, summary.GetProperty("SampleCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("SensorId").ValueKind);
        Assert.DoesNotContain("disk-serial-secret", document.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SensorHistoryCanIncludeSensorIdOnlyWhenAnonymizationIsDisabled()
    {
        var sample = new SystemReportSensorSample(DateTimeOffset.UnixEpoch, "sensor-42", "CPU Model",
            "Cpu", "CPU Package", "Temperature", 55, "°C", "LHM");

        using JsonDocument document = JsonDocument.Parse(SystemReportExporter.CreateJson(CreateSnapshot(), anonymize: false,
            sensorHistory: [sample]));

        Assert.Equal("sensor-42", document.RootElement.GetProperty("SensorHistory")[0]
            .GetProperty("SensorId").GetString());
    }

    [Fact]
    public void SensorHistoryDropsNonFiniteValuesAndIsCappedAtLatestFiveThousandSamples()
    {
        SystemReportSensorSample[] samples = Enumerable.Range(0, 5001)
            .Select(i => new SystemReportSensorSample(DateTimeOffset.UnixEpoch.AddSeconds(i), $"sensor-{i}", "CPU",
                "Cpu", "Clock", "Clock", i, "MHz", "LHM"))
            .Append(new SystemReportSensorSample(DateTimeOffset.UnixEpoch.AddDays(1), "bad", "CPU", "Cpu",
                "Clock", "Clock", double.NaN, "MHz", "LHM"))
            .ToArray();

        using JsonDocument document = JsonDocument.Parse(SystemReportExporter.CreateJson(CreateSnapshot(), sensorHistory: samples));
        JsonElement.ArrayEnumerator history = document.RootElement.GetProperty("SensorHistory").EnumerateArray();
        JsonElement[] exported = history.ToArray();

        Assert.Equal(5000, exported.Length);
        Assert.Equal(1, exported[0].GetProperty("Value").GetDouble());
        Assert.Equal(5000, exported[^1].GetProperty("Value").GetDouble());
    }

    [Fact]
    public void HtmlEscapesReportDataAndDoesNotEmbedScriptsOrRemoteResources()
    {
        SystemSnapshot snapshot = CreateSnapshot() with
        {
            Monitors = [new MonitorInfo("</pre><script>alert(1)</script>", "Monitor", "SERIAL-SECRET", "1920x1080", 60,
                "HDMI", "Indisponível", "Indisponível", "Indisponível", true)]
        };

        string html = SystemReportExporter.CreateHtml(snapshot);

        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\\u003Cscript", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SchemaVersion", html);
    }

    private static SystemSnapshot CreateSnapshot()
    {
        var disk = new StorageDiskInfo("disk-unique-secret", "NVMe Model", "NVMe", "SSD", "Indisponível", 0,
            "Indisponível", null, true) { SizeAvailable = false };
        return new SystemSnapshot(
            DateTimeOffset.UnixEpoch,
            false,
            false,
            "Machine model",
            "Board model",
            "BIOS 1",
            16,
            [new MemoryDimm("DIMM-SECRET", 16, "DDR5", 6000, 5600, "Vendor", "PART-SECRET")],
            new WindowsInfo("Windows 11 Pro", 26200, "24H2", "Pro", "x64", true, true, true, false, "Supported"),
            new CpuInfo("CPU model", "GenuineIntel", "x64", "Unknown", 8, 16, 16384, 5000, false, false, false,
                ConfidenceLevel.Indeterminado, false),
            [new GpuInfo("GPU model", "NVIDIA", "PCI\\VEN_1234", "SUBSYS-SECRET", true, "1.0", "3.1", "Unknown",
                ConfidenceLevel.Indeterminado, "Unknown")],
            [disk],
            null,
            null,
            "guid-power-secret",
            "Plano Equilibrado",
            true,
            null,
            null,
            null,
            new SecuritySnapshot(null, null, "Indisponível", "Indisponível", false, false, "Indisponível", false, 0, 0),
            [new MonitorInfo("Acme", "Monitor", "SERIAL-SECRET", "1920x1080", 60, "HDMI", "Indisponível", "Indisponível", "Indisponível", true)],
            [new NetworkSummary("ADAPTER-SECRET", "Ethernet", "1 Gbps", "1.0", null, null, null, null, null,
                ActiveDnsServers: "192.168.1.1")],
            [new PeripheralDevice("USB", "Mouse", "OK", "PCI\\VEN_1234", false)],
            [new StartupEntry("id", "App", "Publisher", "Usuário", true, false)])
        {
            StorageReliability = [new StorageReliabilityInfo("disk-unique-secret", null, null, null, null, null, null, null,
                null, null, null, null, null, null)],
            StorageReadStatus = "Dados nesta coleta: saúde do Windows 0/1; contadores de confiabilidade 1/1; temperatura 0/1; log SMART/Health NVMe 0/1.",
            Volumes = [new SystemVolumeInfo("D:\\", "volume-pessoal", "NTFS", 3, "Fixed", null, null, false, null,
                ["disk-unique-secret"])]
        };
    }

    private static SystemReportPerformanceRun CreatePerformanceRun() =>
        new(DateTimeOffset.UnixEpoch, 1000, 20, 100, 10, 12, 14, 70, 55, 1.5, 9.6,
            "private-game.exe", "Inconclusivo", "Insuficiente", null, 7.5, 2.5, 75, 25);
}
