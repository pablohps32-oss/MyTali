using System.Globalization;
using System.Buffers.Binary;
using System.Management;
using System.Numerics;
using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class StorageHealthTests
{
    [Fact]
    public void UsedPercentIsCalculatedFromCapacityAndFreeBytes()
    {
        Assert.Equal(75d, StorageMetrics.UsedPercent(100, 25));
        Assert.Equal(0d, StorageMetrics.UsedPercent(100, 100));
        Assert.Equal(100d, StorageMetrics.UsedPercent(100, 0));
    }

    [Fact]
    public void UsedPercentClampsInconsistentFreeSpaceAndKeepsMissingValuesUnavailable()
    {
        Assert.Equal(0d, StorageMetrics.UsedPercent(100, 200));
        Assert.Null(StorageMetrics.UsedPercent(0, 0));
        Assert.Null(StorageMetrics.UsedPercent(null, 0));
        Assert.Null(StorageMetrics.UsedPercent(100, null));
    }

    [Fact]
    public void FormattingDoesNotTurnMissingCapacityIntoZero()
    {
        Assert.Equal("Indisponível", StorageMetrics.FormatBytes(null));
        Assert.Equal("0 B", StorageMetrics.FormatBytes(0));
        string expected = $"1{CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator}0 KB";
        Assert.Equal(expected, StorageMetrics.FormatBytes(1024));
        string expectedGigabyte = $"1{CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator}0 GB";
        Assert.Equal(expectedGigabyte, StorageMetrics.FormatBytes(1_000_000_000));
    }

    [Fact]
    public void DiskCapacityIsUnavailableByDefaultUntilTheProviderConfirmsIt()
    {
        var legacyOrUnknownDisk = new StorageDiskInfo("7", "Disk", "Indisponível", "Indisponível", "Indisponível", 0,
            "Indisponível", null, false);

        Assert.False(legacyOrUnknownDisk.SizeAvailable);
    }

    [Fact]
    public void MissingWindowsHealthAndReliabilityDataNeverReportsHealthy()
    {
        var disk = new StorageDiskInfo("7", "Disk", "Indisponível", "Indisponível", "Indisponível", 0, "Indisponível", null, false)
        {
            SizeAvailable = false
        };

        IReadOnlyList<StorageHealthAlert> alerts = StorageMetrics.Assess(disk, null);

        Assert.False(disk.SizeAvailable);
        Assert.Contains(alerts, a => a.Title == "Estado de saúde indisponível");
        Assert.Contains(alerts, a => a.Title == "Contadores de confiabilidade indisponíveis");
        Assert.DoesNotContain(alerts, a => a.Title.Contains("normal", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WindowsTemperatureDescriptorUsesCompositeSensorAndRejectsMalformedData()
    {
        byte[] descriptor = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(4, 4), 40);
        BinaryPrimitives.WriteUInt16LittleEndian(descriptor.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(descriptor.AsSpan(24, 2), 0);
        BinaryPrimitives.WriteInt16LittleEndian(descriptor.AsSpan(26, 2), 53);

        Assert.True(WindowsStorageDeviceTelemetryReader.TryParseTemperatureDescriptor(descriptor, descriptor.Length, out double? temperature));
        Assert.Equal(53d, temperature);
        Assert.False(WindowsStorageDeviceTelemetryReader.TryParseTemperatureDescriptor(descriptor, 23, out _));

        BinaryPrimitives.WriteInt16LittleEndian(descriptor.AsSpan(26, 2), 400);
        Assert.False(WindowsStorageDeviceTelemetryReader.TryParseTemperatureDescriptor(descriptor, descriptor.Length, out _));
    }

    [Fact]
    public void WindowsTemperatureQueryUsesCompleteNativePropertyQueryStructure()
    {
        byte[] query = WindowsStorageDeviceTelemetryReader.BuildTemperatureQueryBuffer();

        Assert.Equal(12, query.Length);
        Assert.Equal(52u, BinaryPrimitives.ReadUInt32LittleEndian(query.AsSpan(0, 4)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(query.AsSpan(4, 4)));
        Assert.All(query.AsSpan(8).ToArray(), value => Assert.Equal((byte)0, value));
    }

    [Fact]
    public void WindowsTemperatureFailureExplainsPermissionAndUnsupportedProperty()
    {
        Assert.Contains("Acesso negado", WindowsStorageDeviceTelemetryReader.DescribeTemperatureQueryFailure(5));
        Assert.Contains("não oferece", WindowsStorageDeviceTelemetryReader.DescribeTemperatureQueryFailure(50));
        Assert.Contains("Win32 1234", WindowsStorageDeviceTelemetryReader.DescribeTemperatureQueryFailure(1234));
    }

    [Theory]
    [InlineData(ManagementStatus.AccessDenied, "negou a consulta")]
    [InlineData(ManagementStatus.InvalidClass, "não publicou a classe")]
    [InlineData(ManagementStatus.ProviderFailure, "não conseguiu fornecer")]
    public void StorageReliabilityProviderFailureIncludesWmiCodeAndActionableReason(
        ManagementStatus errorCode, string explanation)
    {
        string status = WindowsCollectors.DescribeStorageReliabilityQueryFailure(errorCode);

        Assert.Contains(errorCode.ToString(), status, StringComparison.Ordinal);
        Assert.Contains(explanation, status, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LiveStorageTemperaturePrefersTheFirstCurrentSupportedSource()
    {
        StorageTemperatureReading reading = StorageTemperaturePolicy.SelectCurrent(
            ("Windows Storage IOCTL", null),
            ("Contadores de confiabilidade do Windows", 37),
            ("SMART/Health NVMe", 42));

        Assert.Equal(37d, reading.TemperatureC);
        Assert.Equal("Contadores de confiabilidade do Windows", reading.Source);
    }

    [Fact]
    public void LiveStorageTemperatureRejectsInvalidValuesAndKeepsUnavailableExplicit()
    {
        StorageTemperatureReading reading = StorageTemperaturePolicy.SelectCurrent(
            ("Windows Storage IOCTL", double.NaN),
            ("Contadores de confiabilidade do Windows", 151),
            ("SMART/Health NVMe", -41));

        Assert.Null(reading.TemperatureC);
        Assert.Equal("", reading.Source);
    }

    [Fact]
    public void WindowsFailurePredictionIsTriStateAndDoesNotConvertMissingDataToHealthy()
    {
        Assert.Null(WindowsStorageDeviceTelemetryReader.ParseFailurePrediction(new byte[3], 3));
        Assert.False(WindowsStorageDeviceTelemetryReader.ParseFailurePrediction(new byte[4], 4));
        Assert.True(WindowsStorageDeviceTelemetryReader.ParseFailurePrediction([1, 0, 0, 0], 4));

        var disk = new StorageDiskInfo("0", "Disk", "SATA", "SSD", "Indisponível", 512, "1", null, false)
        {
            WindowsFailurePredicted = false
        };
        IReadOnlyList<StorageHealthAlert> alerts = StorageMetrics.Assess(disk, null);

        Assert.Contains(alerts, alert => alert.Title == "O Windows não prevê falha nesta leitura");
        Assert.Contains(alerts, alert => alert.Title == "Estado de saúde indisponível");
    }

    [Fact]
    public void WearLimitAndUncorrectedErrorsProduceSeveritySpecificAlerts()
    {
        var disk = new StorageDiskInfo("0", "Disk", "NVMe", "SSD", "Healthy", 1000, "1", null, true);
        var reliability = new StorageReliabilityInfo("0", 50, 80, 1200, 100, 5, 1, 1, 0, 0, 0, 0, 0, 0);

        IReadOnlyList<StorageHealthAlert> alerts = StorageMetrics.Assess(disk, reliability);

        Assert.Contains(alerts, a => a.Severity == StorageAlertSeverity.Critical && a.Title.Contains("desgaste", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(alerts, a => a.Severity == StorageAlertSeverity.Critical && a.Title.Contains("não corrigidos", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(alerts, a => a.Severity == StorageAlertSeverity.Information && a.Title.Contains("corrigidos", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ProviderWarningAndHighLatencyAreExplainedAsWarnings()
    {
        var disk = new StorageDiskInfo("2", "Disk", "SATA", "SSD", "Warning", 512, "1", 40, false);
        var reliability = new StorageReliabilityInfo("2", 40, 70, 30, 20, 0, 0, 0, 0, 0, 0, 10_001, 0, 0);

        IReadOnlyList<StorageHealthAlert> alerts = StorageMetrics.Assess(disk, reliability);

        Assert.Contains(alerts, a => a.Severity == StorageAlertSeverity.Warning && a.Title.Contains("aviso", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(alerts, a => a.Severity == StorageAlertSeverity.Warning && a.Title.Contains("latência", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CycleCountsNearProviderMaximumWarnWithoutClaimingDriveFailure()
    {
        var disk = new StorageDiskInfo("0", "Disk", "SATA", "HDD", "Healthy", 1000, "1", null, true);
        var counters = new StorageReliabilityInfo("0", null, null, null, null, null, null, null,
            null, null, null, null, null, null)
        {
            StartStopCycleCount = 95,
            StartStopCycleCountMax = 100,
            LoadUnloadCycleCount = 70,
            LoadUnloadCycleCountMax = 100
        };

        IReadOnlyList<StorageHealthAlert> alerts = StorageMetrics.Assess(disk, counters);

        StorageHealthAlert cycleAlert = Assert.Single(alerts, a => a.Title.Contains("Ciclos ligar/desligar", StringComparison.Ordinal));
        Assert.Equal(StorageAlertSeverity.Warning, cycleAlert.Severity);
        Assert.Contains("95%", cycleAlert.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(alerts, a => a.Severity == StorageAlertSeverity.Critical);
    }

    [Fact]
    public void CycleCountWithoutReportedPositiveMaximumStaysInformational()
    {
        var disk = new StorageDiskInfo("0", "Disk", "NVMe", "SSD", "Unknown", 512, "1", null, true);
        var counters = new StorageReliabilityInfo("0", null, null, null, null, null, null, null,
            null, null, null, null, null, null)
        {
            StartStopCycleCount = 100,
            StartStopCycleCountMax = 0,
            LoadUnloadCycleCount = 100
        };

        IReadOnlyList<StorageHealthAlert> alerts = StorageMetrics.Assess(disk, counters);

        Assert.DoesNotContain(alerts, a => a.Title.Contains("ciclos", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(alerts, a => a.Title == "Estado de saúde indisponível");
    }

    [Fact]
    public void AtaSmartThresholdsWarnOnlyWhenTheDriveReportedAReachedLimit()
    {
        var disk = new StorageDiskInfo("0", "SATA disk", "SATA", "HDD", "Indisponível", 1000, "1", null, true);
        var attribute = new AtaSmartAttribute(197, 5, 5, 3, 5);
        var exceeded = new AtaSmartHealthInfo("0", DateTimeOffset.UnixEpoch, [attribute], true);
        var notExceeded = exceeded with { ThresholdExceeded = false };
        var unavailable = exceeded with { ThresholdExceeded = null };

        IReadOnlyList<StorageHealthAlert> critical = StorageMetrics.Assess(disk, null, ataHealth: exceeded);
        IReadOnlyList<StorageHealthAlert> informational = StorageMetrics.Assess(disk, null, ataHealth: notExceeded);
        IReadOnlyList<StorageHealthAlert> unknown = StorageMetrics.Assess(disk, null, ataHealth: unavailable);

        Assert.Contains(critical, alert => alert.Severity == StorageAlertSeverity.Critical && alert.Title.Contains("atingiu o limite", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(informational, alert => alert.Title == "Limites SMART ATA lidos");
        Assert.Contains(unknown, alert => alert.Title == "Dados SMART ATA lidos; limites indisponíveis");
        Assert.DoesNotContain(informational, alert => alert.Severity == StorageAlertSeverity.Critical);
    }

    [Fact]
    public void NvmeHealthLogParsesFlagsTemperatureAnd128BitCounters()
    {
        byte[] log = new byte[NvmeHealthLogParser.LogSize];
        log[0] = (byte)(NvmeCriticalWarningBits.ReliabilityDegraded | NvmeCriticalWarningBits.ReadOnlyMedia);
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(1, 2), 323);
        log[3] = 90;
        log[4] = 10;
        log[5] = 255; // NVMe reports values above 254% as 255.
        log[128] = 0xFF;
        log[129] = 0x01;
        log[160] = 7;
        log[176] = 0x34;
        log[177] = 0x12;
        DateTimeOffset capturedAt = DateTimeOffset.UnixEpoch;

        NvmeSmartHealthInfo health = Assert.IsType<NvmeSmartHealthInfo>(NvmeHealthLogParser.Parse("3", log, capturedAt));

        Assert.Equal("3", health.DeviceId);
        Assert.Equal(capturedAt, health.CapturedAtUtc);
        Assert.Equal(50, health.TemperatureC);
        Assert.Equal((byte)90, health.AvailableSparePercent);
        Assert.Equal((byte)10, health.AvailableSpareThresholdPercent);
        Assert.Equal((byte)255, health.PercentageUsed);
        Assert.Equal(new BigInteger(511), health.PowerOnHours);
        Assert.Equal(new BigInteger(7), health.MediaErrors);
        Assert.Equal(new BigInteger(0x1234), health.ErrorInfoLogEntryCount);
    }

    [Fact]
    public void NvmeParserRejectsShortLogsAndKeepsInvalidFieldsUnavailable()
    {
        Assert.Null(NvmeHealthLogParser.Parse("0", new byte[511]));
        Assert.Null(NvmeHealthLogParser.Parse(" ", new byte[512]));
        byte[] log = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(1, 2), ushort.MaxValue);
        log[3] = 101;
        log[4] = 255;

        NvmeSmartHealthInfo health = Assert.IsType<NvmeSmartHealthInfo>(NvmeHealthLogParser.Parse("0", log));

        Assert.Null(health.TemperatureC);
        Assert.Null(health.AvailableSparePercent);
        Assert.Null(health.AvailableSpareThresholdPercent);
        Assert.Equal(BigInteger.Zero, health.MediaErrors);
    }

    [Fact]
    public void MissingNvmeLogStaysUnavailableAndParsedWarningsAreNotCalledHealthy()
    {
        var disk = new StorageDiskInfo("0", "NVMe", "NVMe", "SSD", "Healthy", 512, "1", null, true);
        IReadOnlyList<StorageHealthAlert> missing = StorageMetrics.Assess(disk, null);
        Assert.Contains(missing, alert => alert.Title == "SMART/Health NVMe indisponível");

        byte[] log = new byte[512];
        log[0] = (byte)(NvmeCriticalWarningBits.ReliabilityDegraded | NvmeCriticalWarningBits.ReadOnlyMedia);
        log[160] = 2;
        NvmeSmartHealthInfo health = Assert.IsType<NvmeSmartHealthInfo>(NvmeHealthLogParser.Parse("0", log));
        IReadOnlyList<StorageHealthAlert> alerts = StorageMetrics.Assess(disk, null, health);

        Assert.Contains(alerts, alert => alert.Severity == StorageAlertSeverity.Critical && alert.Title == "Confiabilidade NVMe degradada");
        Assert.Contains(alerts, alert => alert.Severity == StorageAlertSeverity.Critical && alert.Title == "Mídia NVMe em modo somente leitura");
        Assert.Contains(alerts, alert => alert.Severity == StorageAlertSeverity.Warning && alert.Title == "Erros de mídia NVMe reportados");
        Assert.DoesNotContain(alerts, alert => alert.Title == "Log SMART/Health NVMe lido");
    }

    [Fact]
    public void WindowsStorageCollectorKeepsVolumeCapacityAndPhysicalLinksConsistent()
    {
        if (!OperatingSystem.IsWindows()) return;

        WindowsStorageInventory snapshot = WindowsCollectors.CollectStorageInventory();
        var diskIds = snapshot.Disks.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.All(snapshot.Volumes, volume =>
        {
            Assert.False(string.IsNullOrWhiteSpace(volume.DeviceId));
            if (volume.TotalBytes is ulong total && volume.FreeBytes is ulong free)
                Assert.True(free <= total, $"Volume {volume.DeviceId} reported more free space than total capacity.");
            Assert.All(volume.PhysicalDiskIds, id => Assert.Contains(id, diskIds));
        });
        Assert.All(snapshot.Reliability, counters => Assert.Contains(counters.DeviceId, diskIds));
        Assert.All(snapshot.Disks.Where(d => d.IsSystemDisk), disk => Assert.Contains(disk.Id, diskIds));
    }
}
