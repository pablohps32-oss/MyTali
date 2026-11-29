using Thalita.WindowsIntegration;
using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class StorageReliabilityIntegrationTests
{
    [Fact]
    [Trait("Category", "Integration")]
    public void CurrentStorageInventoryReportsReadOnlySourceAvailability()
    {
        WindowsStorageInventory inventory = WindowsCollectors.CollectStorageInventory();
        Console.WriteLine($"Storage inventory read-only: physical disks={inventory.Disks.Count}; volumes={inventory.Volumes.Count}; source status: {inventory.ReadStatus}");
        Assert.NotNull(inventory.Disks);
        Assert.NotNull(inventory.Volumes);
        Assert.False(string.IsNullOrWhiteSpace(inventory.ReadStatus));
        if (DriveInfo.GetDrives().Length > 0)
            Assert.NotEmpty(inventory.Volumes);
        if (inventory.ReadStatus.Contains("DriveInfo", StringComparison.OrdinalIgnoreCase))
            Assert.All(inventory.Volumes, volume => Assert.Empty(volume.PhysicalDiskIds));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void ReadOnlyTemperatureProbeReportsPhysicalDriveAvailabilityWithoutMutatingIt()
    {
        foreach (int physicalDriveNumber in new[] { 0, 1 })
        {
            WindowsStorageDeviceTelemetry telemetry = WindowsStorageDeviceTelemetryReader.Read(physicalDriveNumber);
            string temperature = telemetry.TemperatureC is double value
                ? value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "°C"
                : "Indisponível";
            Console.WriteLine($"PhysicalDrive{physicalDriveNumber} read-only storage temperature: {temperature}; {telemetry.TemperatureReadStatus}. No write access or mutation requested.");
            Assert.True(telemetry.TemperatureC is null || telemetry.TemperatureC is >= -40 and <= 150);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void CurrentStorageReliabilityProviderReturnsAnExplicitReadStatus()
    {
        WindowsStorageReliabilityReadResult result = WindowsCollectors.ReadCurrentStorageReliabilityCounters();
        HardwareSensorSnapshot sensors = LibreHardwareSensorCollector.ReadStorageOnce();
        HardwareSensorReading[] temperatureSensors = sensors.Readings
            .Where(reading => reading.HardwareType.Equals("Storage", StringComparison.OrdinalIgnoreCase) &&
                              reading.SensorType.Equals("Temperature", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string currentTemperatures = string.Join(", ", temperatureSensors
            .Where(StorageTemperatureMatcher.IsCurrentTemperatureReading)
            .Select(reading => $"{reading.SensorName}={reading.Value:0.#}{reading.Unit}"));
        string thresholds = string.Join(", ", temperatureSensors
            .Where(StorageTemperatureMatcher.IsTemperatureThresholdReading)
            .Select(reading => $"{reading.SensorName}={reading.Value:0.#}{reading.Unit}"));
        using var allHardwareCollector = new LibreHardwareSensorCollector();
        HardwareSensorSnapshot allHardware = allHardwareCollector.Read();
        string availableByComponent = string.Join(", ", allHardware.Readings
            .Where(reading => reading.Value is double value && double.IsFinite(value))
            .GroupBy(reading => reading.HardwareType, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => $"{group.Key}={group.Count()}"));

        Console.WriteLine($"Storage reliability rows: {result.Counters.Count}; status: {result.Status}");
        Console.WriteLine($"LHM storage sample: {sensors.Status}; current temperatures: {(currentTemperatures.Length == 0 ? "none" : currentTemperatures)}; thresholds: {(thresholds.Length == 0 ? "none" : thresholds)}");
        Console.WriteLine($"LHM all-component sample: {allHardware.Status}; available readings by component: {(availableByComponent.Length == 0 ? "none" : availableByComponent)}");
        Assert.NotNull(result.Counters);
        Assert.False(string.IsNullOrWhiteSpace(result.Status));
        Assert.NotNull(sensors.Readings);
    }
}
