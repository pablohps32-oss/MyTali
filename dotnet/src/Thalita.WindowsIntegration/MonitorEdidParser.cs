using System.Text;

namespace Thalita.WindowsIntegration;

public sealed record MonitorEdidIdentity(string Manufacturer, string ProductCode, string Serial, string? DisplayName);

/// <summary>Reads the base EDID block without guessing when its header or checksum is invalid.</summary>
public static class MonitorEdidParser
{
    private static ReadOnlySpan<byte> Header => [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];

    public static bool TryParseMonitorInstanceId(string? deviceId, out string hardwareId, out string instanceId)
    {
        hardwareId = string.Empty;
        instanceId = string.Empty;
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        string[] parts = deviceId.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || !parts[0].Equals("MONITOR", StringComparison.OrdinalIgnoreCase)) return false;
        if (parts[1] is "." or ".." || parts[2] is "." or ".." || parts[1].Contains('\0') || parts[2].Contains('\0')) return false;
        hardwareId = parts[1];
        instanceId = parts[2];
        return hardwareId.Length > 0 && instanceId.Length > 0;
    }

    public static MonitorEdidIdentity? Parse(ReadOnlySpan<byte> edid)
    {
        if (edid.Length < 128 || !edid[..8].SequenceEqual(Header)) return null;
        int checksum = 0;
        for (int i = 0; i < 128; i++) checksum = (checksum + edid[i]) & 0xFF;
        if (checksum != 0) return null;

        ushort manufacturerCode = (ushort)((edid[8] << 8) | edid[9]);
        Span<char> manufacturer = stackalloc char[3];
        for (int i = 0; i < manufacturer.Length; i++)
        {
            int shift = 10 - (i * 5);
            int letter = (manufacturerCode >> shift) & 0x1F;
            if (letter is < 1 or > 26) return null;
            manufacturer[i] = (char)('A' + letter - 1);
        }

        ushort product = (ushort)(edid[10] | (edid[11] << 8));
        uint serialNumber = (uint)(edid[12] | (edid[13] << 8) | (edid[14] << 16) | (edid[15] << 24));
        string serial = serialNumber is 0 or uint.MaxValue ? "Indisponível" : serialNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new MonitorEdidIdentity(new string(manufacturer), $"0x{product:X4}", serial, ReadDisplayName(edid));
    }

    private static string? ReadDisplayName(ReadOnlySpan<byte> edid)
    {
        for (int offset = 54; offset + 18 <= 126; offset += 18)
        {
            ReadOnlySpan<byte> descriptor = edid.Slice(offset, 18);
            if (descriptor[0] != 0 || descriptor[1] != 0 || descriptor[2] != 0 || descriptor[3] != 0xFC) continue;
            string value = Encoding.ASCII.GetString(descriptor.Slice(5, 13)).Trim(' ', '\0', '\r', '\n');
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        return null;
    }
}
