namespace Thalita.Core;

/// <summary>Associates real LibreHardwareMonitor storage temperatures with disks only when model identity is unambiguous.</summary>
public static class StorageTemperatureMatcher
{
    public static bool IsCurrentTemperatureReading(HardwareSensorReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return IsValidStorageTemperature(reading) && !IsTemperatureThresholdReading(reading);
    }

    public static bool IsTemperatureThresholdReading(HardwareSensorReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return IsTemperatureThresholdReading(reading.SensorName);
    }

    public static bool IsTemperatureThresholdReading(string sensorName)
    {
        ArgumentNullException.ThrowIfNull(sensorName);
        string name = Normalize(sensorName);
        return name.Contains("warning", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("critical", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("threshold", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("overlimit", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("underlimit", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("temperaturelimit", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyDictionary<string, HardwareSensorReading> Match(
        IReadOnlyList<StorageDiskInfo> disks,
        IReadOnlyList<HardwareSensorReading> readings)
    {
        ArgumentNullException.ThrowIfNull(disks);
        ArgumentNullException.ThrowIfNull(readings);

        var diskGroups = disks
            .Select(disk => (Disk: disk, Identity: Normalize(disk.Model)))
            .Where(item => item.Identity.Length >= 6)
            .GroupBy(item => item.Identity, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToArray();

        var sensorGroups = readings
            .Where(IsCurrentTemperatureReading)
            .Select(reading => (Reading: reading, Identity: Normalize(reading.HardwareName)))
            .Where(item => item.Identity.Length >= 6)
            .GroupBy(item => item.Identity, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                double[] distinctValues = group.Select(item => item.Reading.Value!.Value).Distinct().ToArray();
                return (Identity: group.Key, Readings: group.Select(item => item.Reading).ToArray(),
                    IsUnambiguous: distinctValues.Length == 1);
            })
            .ToArray();

        var result = new Dictionary<string, HardwareSensorReading>(StringComparer.OrdinalIgnoreCase);
        foreach (var diskGroup in diskGroups)
        {
            string diskIdentity = diskGroup.Key;
            var matches = sensorGroups.Where(sensor => sensor.IsUnambiguous && NamesMatch(diskIdentity, sensor.Identity)).ToArray();
            if (matches.Length != 1)
                continue;

            result[diskGroup.Single().Disk.Id] = matches[0].Readings[0];
        }

        return result;
    }

    private static bool NamesMatch(string disk, string sensor) =>
        string.Equals(disk, sensor, StringComparison.OrdinalIgnoreCase) ||
        (Math.Min(disk.Length, sensor.Length) >= 8 &&
         (disk.StartsWith(sensor, StringComparison.OrdinalIgnoreCase) || sensor.StartsWith(disk, StringComparison.OrdinalIgnoreCase)));

    private static bool IsValidStorageTemperature(HardwareSensorReading reading) =>
        reading.HardwareType.Equals("Storage", StringComparison.OrdinalIgnoreCase) &&
        reading.SensorType.Equals("Temperature", StringComparison.OrdinalIgnoreCase) &&
        reading.Unit.Equals("°C", StringComparison.OrdinalIgnoreCase) &&
        reading.Value is double value && double.IsFinite(value) && value is >= -40 and <= 150;

    private static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).ToArray());
}
