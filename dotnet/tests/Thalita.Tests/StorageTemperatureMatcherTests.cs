using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class StorageTemperatureMatcherTests
{
    [Fact]
    public void MatchesStorageTemperatureByUniqueNormalizedModelName()
    {
        StorageDiskInfo disk = Disk("0", "WDC WD10EZEX-00BN5A0");
        HardwareSensorReading reading = Sensor("WDC WD10EZEX 00BN5A0", 36);

        IReadOnlyDictionary<string, HardwareSensorReading> result = StorageTemperatureMatcher.Match([disk], [reading]);

        Assert.Same(reading, result["0"]);
    }

    [Fact]
    public void DoesNotAssociateTemperatureWhenTwoDisksShareTheSameModel()
    {
        StorageDiskInfo[] disks = [Disk("0", "Example NVMe 1TB"), Disk("1", "Example NVMe 1TB")];
        HardwareSensorReading reading = Sensor("Example NVMe 1TB", 42);

        IReadOnlyDictionary<string, HardwareSensorReading> result = StorageTemperatureMatcher.Match(disks, [reading]);

        Assert.Empty(result);
    }

    [Fact]
    public void RejectsAmbiguousSensorsAndOutOfRangeOrNonStorageValues()
    {
        StorageDiskInfo disk = Disk("0", "Example NVMe 1TB");
        HardwareSensorReading[] readings =
        [
            Sensor("Example NVMe 1TB", 40),
            Sensor("Example NVMe 1TB", 41),
            Sensor("Other NVMe", 25),
            Sensor("Example NVMe 1TB", 180),
            Sensor("Example NVMe 1TB", 30, hardwareType: "GpuNvidia")
        ];

        IReadOnlyDictionary<string, HardwareSensorReading> result = StorageTemperatureMatcher.Match([disk], readings);

        Assert.Empty(result);
    }

    [Fact]
    public void DoesNotMatchDifferentDiskEvenWhenItHasAValidTemperature()
    {
        StorageDiskInfo disk = Disk("0", "WDC WD10EZEX-00BN5A0");
        HardwareSensorReading reading = Sensor("Different NVMe Drive", 36);

        Assert.Empty(StorageTemperatureMatcher.Match([disk], [reading]));
    }

    [Fact]
    public void DoesNotTreatWarningOrCriticalTemperatureThresholdsAsCurrentReadings()
    {
        HardwareSensorReading[] readings =
        [
            Sensor("Ember SSD GD-402", 70, sensorName: "Warning Temperature"),
            Sensor("Ember SSD GD-402", 75, sensorName: "Critical Temperature")
        ];

        Assert.All(readings, reading => Assert.True(StorageTemperatureMatcher.IsTemperatureThresholdReading(reading)));
        Assert.All(readings, reading => Assert.False(StorageTemperatureMatcher.IsCurrentTemperatureReading(reading)));
        Assert.Empty(StorageTemperatureMatcher.Match([Disk("0", "Ember SSD GD-402")], readings));
    }

    private static StorageDiskInfo Disk(string id, string model) =>
        new(id, model, "SATA", "HDD", "Indisponível", 1000, "1", null, false);

    private static HardwareSensorReading Sensor(string hardwareName, double value, string hardwareType = "Storage", string sensorName = "Temperature") =>
        new($"{hardwareName}|{sensorName}", hardwareName, hardwareType, sensorName, "Temperature",
            value, null, null, "°C", DateTimeOffset.UnixEpoch, "test");
}

public sealed class StorageTemperaturePresentationTests
{
    [Fact]
    public void LiveSuccessDetailShowsCurrentReadingAndSource()
    {
        var sample = new StorageTemperatureSample(
            "1", 36, "SMART ATA atual", "Temperatura atual lida por SMART ATA atual.",
            new DateTimeOffset(2026, 11, 22, 15, 16, 15, TimeSpan.Zero));

        string detail = StorageTemperaturePresentation.FormatLiveDetail(sample,
            new TemperatureSampleSummary(36, 41, 38.5, 4));

        Assert.Contains("Leitura ao vivo confirmada", detail);
        Assert.Contains("36 °C", detail);
        Assert.Contains("SMART ATA atual", detail);
        Assert.Contains("máxima 41 °C", detail);
        Assert.Contains("média 38", detail);
        Assert.Contains("4 amostras", detail);
        Assert.DoesNotContain("Win32 1", detail);
    }

    [Fact]
    public void MissingLiveSampleIsClearlyPending()
    {
        Assert.Equal("Leitura ao vivo ainda não consultada nesta sessão.", StorageTemperaturePresentation.FormatLiveDetail(null));
    }

    [Fact]
    public void SingleCurrentReadingShowsCurrentMaximumAndAverageWithoutClaimingHistory()
    {
        var sample = new StorageTemperatureSample(
            "0", 48, "Windows Storage IOCTL", "", new DateTimeOffset(2026, 11, 22, 15, 16, 15, TimeSpan.Zero));

        string detail = StorageTemperaturePresentation.FormatCurrentTemperature(sample);

        Assert.Contains("Temperatura atual", detail);
        Assert.Contains("48 °C", detail);
        Assert.Contains("máxima 48 °C", detail);
        Assert.Contains("média 48 °C", detail);
        Assert.Contains("1 amostra", detail);
        Assert.Contains("Windows Storage IOCTL", detail);
    }

    [Fact]
    public void FailedLiveSampleIsTimestampedAsAnAttempt()
    {
        var sample = new StorageTemperatureSample(
            "1", null, "", "Acesso negado.",
            new DateTimeOffset(2026, 11, 22, 15, 16, 15, TimeSpan.Zero));

        string detail = StorageTemperaturePresentation.FormatLiveDetail(sample);

        Assert.Contains("Última tentativa de leitura ao vivo", detail);
        Assert.Contains("Acesso negado.", detail);
    }
}
