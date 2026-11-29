using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class AtaSmartDataParserTests
{
    [Fact]
    public void ReadRequestContainsOnlySmartDataReadAndReadOnlyTransferFlags()
    {
        byte[] request = AtaSmartDataReader.BuildCommandBuffer(0xD0);
        int headerSize = BitConverter.ToUInt16(request, 0);
        int taskFileOffset = IntPtr.Size == 8 ? 40 : 32;

        Assert.Equal(headerSize + AtaSmartDataParser.SectorSize, request.Length);
        Assert.Equal((ushort)3, BitConverter.ToUInt16(request, 2)); // DRDY_REQUIRED | DATA_IN
        Assert.Equal((uint)AtaSmartDataParser.SectorSize, BitConverter.ToUInt32(request, 8));
        Assert.Equal((ulong)headerSize, IntPtr.Size == 8
            ? BitConverter.ToUInt64(request, 24)
            : BitConverter.ToUInt32(request, 20));
        Assert.Equal((byte)0xD0, request[taskFileOffset]);
        Assert.Equal((byte)0x4F, request[taskFileOffset + 3]);
        Assert.Equal((byte)0xC2, request[taskFileOffset + 4]);
        Assert.Equal((byte)0xB0, request[taskFileOffset + 6]);
    }

    [Fact]
    public void ParserReadsRawAttributeFieldsAndKeepsManufacturerEncodingUninterpreted()
    {
        byte[] sector = CreateSector((5, 100, 99, 0x010203040506UL));

        Assert.True(AtaSmartDataParser.TryParseAttributes(sector, out IReadOnlyList<AtaSmartAttribute> attributes));
        AtaSmartAttribute attribute = Assert.Single(attributes);
        Assert.Equal((byte)5, attribute.Id);
        Assert.Equal((byte)100, attribute.CurrentValue);
        Assert.Equal((byte)99, attribute.WorstValue);
        Assert.Equal(0x010203040506UL, attribute.RawValue);
        Assert.Null(attribute.Threshold);
    }

    [Fact]
    public void TemperatureDecoderUsesOnlyKnownWesternDigitalAttribute194Layout()
    {
        AtaSmartAttribute temperature = new(194, 70, 65, 0x2A, null);
        AtaSmartAttribute unknown = new(197, 100, 100, 42, null);

        Assert.Equal(42, AtaSmartDataParser.TryGetWesternDigitalTemperatureC("WDC WD10EZEX-00BN5A0", [temperature, unknown]));
        Assert.Null(AtaSmartDataParser.TryGetWesternDigitalTemperatureC("Generic SATA Disk", [temperature]));
        Assert.Null(AtaSmartDataParser.TryGetWesternDigitalTemperatureC("WDC WD10EZEX", [unknown]));
        Assert.Null(AtaSmartDataParser.TryGetWesternDigitalTemperatureC("WDC WD10EZEX", [temperature with { RawValue = 0xE6 }]));
    }

    [Fact]
    public void ParserRejectsBadChecksumDuplicateIdsAndEmptySectors()
    {
        Assert.False(AtaSmartDataParser.TryParseAttributes(new byte[512], out _));

        byte[] badChecksum = CreateSector((5, 100, 99, 2));
        badChecksum[20] ^= 1;
        Assert.False(AtaSmartDataParser.TryParseAttributes(badChecksum, out _));

        byte[] duplicate = CreateSector((5, 100, 99, 2), (5, 90, 80, 1));
        Assert.False(AtaSmartDataParser.TryParseAttributes(duplicate, out _));
    }

    [Fact]
    public void DeviceThresholdsProduceTriStateResultWithoutInventingMissingLimits()
    {
        byte[] data = CreateSector((5, 100, 95, 3), (197, 7, 7, 2));
        byte[] threshold = CreateSector((5, 10, 0, 0), (197, 7, 0, 0));
        Assert.True(AtaSmartDataParser.TryParseAttributes(data, out IReadOnlyList<AtaSmartAttribute> attributes));
        Assert.True(AtaSmartDataParser.TryParseThresholds(threshold, out IReadOnlyDictionary<byte, byte> thresholds));

        AtaSmartHealthInfo belowLimit = AtaSmartDataParser.CreateHealthInfo("Disk A", attributes,
            new Dictionary<byte, byte> { [5] = 10, [197] = 6 }, DateTimeOffset.UnixEpoch);
        AtaSmartHealthInfo atLimit = AtaSmartDataParser.CreateHealthInfo("Disk A", attributes,
            new Dictionary<byte, byte> { [5] = 10, [197] = 7 }, DateTimeOffset.UnixEpoch);
        AtaSmartHealthInfo noThresholds = AtaSmartDataParser.CreateHealthInfo("Disk A", attributes, null, DateTimeOffset.UnixEpoch);

        Assert.False(belowLimit.ThresholdExceeded);
        Assert.True(atLimit.ThresholdExceeded);
        Assert.Null(noThresholds.ThresholdExceeded);
        Assert.Equal((byte)7, Assert.Single(atLimit.Attributes, item => item.Id == 197).Threshold);
        Assert.Equal((byte)1, thresholds[5]);
    }

    private static byte[] CreateSector(params (byte Id, byte Current, byte Worst, ulong Raw)[] attributes)
    {
        byte[] sector = new byte[AtaSmartDataParser.SectorSize];
        for (int index = 0; index < attributes.Length; index++)
        {
            int offset = 2 + index * 12;
            var item = attributes[index];
            sector[offset] = item.Id;
            sector[offset + 1] = item.Id == 0 ? (byte)0 : (byte)1;
            sector[offset + 3] = item.Current;
            sector[offset + 4] = item.Worst;
            for (int byteIndex = 0; byteIndex < 6; byteIndex++)
                sector[offset + 5 + byteIndex] = (byte)(item.Raw >> (byteIndex * 8));
        }

        int sum = 0;
        for (int i = 0; i < sector.Length - 1; i++) sum = (sum + sector[i]) & 0xFF;
        sector[^1] = (byte)((256 - sum) & 0xFF);
        return sector;
    }
}
