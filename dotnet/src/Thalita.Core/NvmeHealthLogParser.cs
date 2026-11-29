using System.Buffers.Binary;
using System.Numerics;

namespace Thalita.Core;

/// <summary>Parses the 512-byte NVMe SMART/Health Information log without accessing hardware.</summary>
public static class NvmeHealthLogParser
{
    public const int LogSize = 512;

    public static NvmeSmartHealthInfo? Parse(string deviceId, ReadOnlySpan<byte> log, DateTimeOffset? capturedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || log.Length < LogSize)
            return null;

        byte criticalWarnings = log[0];
        ushort kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log.Slice(1, 2));
        int? temperatureC = kelvin is >= 100 and <= 1000 ? kelvin - 273 : null;
        byte? availableSpare = log[3] <= 100 ? log[3] : null;
        byte? availableSpareThreshold = log[4] <= 100 ? log[4] : null;

        return new NvmeSmartHealthInfo(
            deviceId.Trim(),
            capturedAtUtc ?? DateTimeOffset.UtcNow,
            (NvmeCriticalWarningBits)criticalWarnings,
            temperatureC,
            availableSpare,
            availableSpareThreshold,
            log[5],
            ReadUInt128LittleEndian(log.Slice(128, 16)),
            ReadUInt128LittleEndian(log.Slice(160, 16)),
            ReadUInt128LittleEndian(log.Slice(176, 16)));
    }

    private static BigInteger ReadUInt128LittleEndian(ReadOnlySpan<byte> value) =>
        new(value, isUnsigned: true, isBigEndian: false);
}
