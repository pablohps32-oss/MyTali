namespace Thalita.Core;

/// <summary>Conservative parser for the 512-byte ATA SMART data and threshold sectors.</summary>
public static class AtaSmartDataParser
{
    public const int SectorSize = 512;
    private const int FirstAttributeOffset = 2;
    private const int EntrySize = 12;
    private const int EntryCount = 30;

    public static bool TryParseAttributes(ReadOnlySpan<byte> sector, out IReadOnlyList<AtaSmartAttribute> attributes)
    {
        attributes = Array.Empty<AtaSmartAttribute>();
        if (!HasValidSector(sector)) return false;

        var parsed = new List<AtaSmartAttribute>(EntryCount);
        var ids = new HashSet<byte>();
        for (int index = 0; index < EntryCount; index++)
        {
            int offset = FirstAttributeOffset + index * EntrySize;
            byte id = sector[offset];
            if (id == 0) continue;
            if (!ids.Add(id)) return false;

            ulong raw = 0;
            for (int byteIndex = 0; byteIndex < 6; byteIndex++)
                raw |= (ulong)sector[offset + 5 + byteIndex] << (byteIndex * 8);

            parsed.Add(new AtaSmartAttribute(id, sector[offset + 3], sector[offset + 4], raw, null));
        }

        if (parsed.Count == 0) return false;
        attributes = parsed;
        return true;
    }

    public static bool TryParseThresholds(ReadOnlySpan<byte> sector, out IReadOnlyDictionary<byte, byte> thresholds)
    {
        thresholds = new Dictionary<byte, byte>();
        if (!HasValidSector(sector)) return false;

        var parsed = new Dictionary<byte, byte>();
        for (int index = 0; index < EntryCount; index++)
        {
            int offset = FirstAttributeOffset + index * EntrySize;
            byte id = sector[offset];
            if (id == 0) continue;
            if (!parsed.TryAdd(id, sector[offset + 1])) return false;
        }

        if (parsed.Count == 0) return false;
        thresholds = parsed;
        return true;
    }

    public static AtaSmartHealthInfo CreateHealthInfo(string deviceId, IReadOnlyList<AtaSmartAttribute> attributes,
        IReadOnlyDictionary<byte, byte>? thresholds, DateTimeOffset capturedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentNullException.ThrowIfNull(attributes);

        AtaSmartAttribute[] merged = attributes.Select(attribute => attribute with
        {
            Threshold = thresholds is not null && thresholds.TryGetValue(attribute.Id, out byte threshold) ? threshold : null
        }).ToArray();
        bool? exceeded = thresholds is null || !merged.Any(attribute => attribute.Threshold.HasValue)
            ? null
            : merged.Any(attribute => attribute.Threshold is byte threshold && attribute.CurrentValue <= threshold);
        return new AtaSmartHealthInfo(deviceId, capturedAtUtc, merged, exceeded);
    }

    /// <summary>
    /// Decodes the common Western Digital SMART attribute 194 temperature layout.
    /// SMART raw fields are vendor-specific, so unknown vendors and attribute layouts remain unavailable.
    /// </summary>
    public static int? TryGetWesternDigitalTemperatureC(string model, IReadOnlyList<AtaSmartAttribute> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        if (string.IsNullOrWhiteSpace(model) ||
            !(model.StartsWith("WDC ", StringComparison.OrdinalIgnoreCase) ||
              model.StartsWith("WD ", StringComparison.OrdinalIgnoreCase) ||
              model.StartsWith("Western Digital", StringComparison.OrdinalIgnoreCase)))
            return null;

        AtaSmartAttribute? temperature = attributes.FirstOrDefault(attribute => attribute.Id == 194);
        if (temperature is null) return null;

        int celsius = (int)(temperature.RawValue & 0xff);
        return celsius is >= 0 and <= 100 ? celsius : null;
    }

    private static bool HasValidSector(ReadOnlySpan<byte> sector)
    {
        if (sector.Length != SectorSize) return false;
        int checksum = 0;
        foreach (byte value in sector) checksum = (checksum + value) & 0xFF;
        return checksum == 0;
    }
}
