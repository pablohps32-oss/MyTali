namespace Thalita.Core;

public static class SensorDisplayPolicy
{
    private static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(5);

    public static HardwareSensorReading? SelectCpuPackageTemperature(IEnumerable<HardwareSensorReading> readings, DateTimeOffset now) =>
        readings.Where(reading =>
                reading.HardwareType.Equals("Cpu", StringComparison.OrdinalIgnoreCase) &&
                reading.SensorType.Equals("Temperature", StringComparison.OrdinalIgnoreCase) &&
                reading.Unit == "°C" && reading.Value is double temperature &&
                TemperatureSampleSummaryPolicy.IsValid(temperature) &&
                !StorageTemperatureMatcher.IsTemperatureThresholdReading(reading) &&
                IsFresh(reading, now))
            .OrderBy(reading => CpuPackageTemperatureRank(reading.SensorName))
            .ThenByDescending(reading => reading.CapturedAtUtc)
            .FirstOrDefault(reading => CpuPackageTemperatureRank(reading.SensorName) < int.MaxValue);

    public static string? SelectDefaultGraphSensor(IEnumerable<HardwareSensorReading> readings, DateTimeOffset now)
    {
        HardwareSensorReading[] available = readings.Where(reading => IsFresh(reading, now) &&
            reading.Value is double value && double.IsFinite(value)).ToArray();
        HardwareSensorReading? currentClock = available.FirstOrDefault(reading =>
            !reading.SensorName.Contains("Effective", StringComparison.OrdinalIgnoreCase) &&
            CpuClockTelemetry.SelectCurrent([reading]) is not null);
        HardwareSensorReading? effectiveClock = available.FirstOrDefault(reading =>
            CpuClockTelemetry.SelectCurrent([reading]) is not null);
        return (currentClock ?? effectiveClock ?? SelectCpuPackageTemperature(available, now) ??
            available.FirstOrDefault(reading => !reading.SensorType.Equals("Clock", StringComparison.OrdinalIgnoreCase) ||
                !reading.HardwareType.Equals("Cpu", StringComparison.OrdinalIgnoreCase)))?.Id;
    }

    private static bool IsFresh(HardwareSensorReading reading, DateTimeOffset now) =>
        reading.CapturedAtUtc <= now && now - reading.CapturedAtUtc <= MaximumAge;

    private static int CpuPackageTemperatureRank(string name) => name.Trim().ToUpperInvariant() switch
    {
        "CPU (TDIE)" or "CORE (TDIE)" or "CPU DIE" => 0,
        "CPU PACKAGE" or "PACKAGE" or "CORE (TCTL/TDIE)" or "CPU (TCTL/TDIE)" => 1,
        _ => int.MaxValue
    };
}
