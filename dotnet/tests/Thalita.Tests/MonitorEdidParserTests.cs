using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class MonitorEdidParserTests
{
    [Fact]
    public void UsesOnlyCompleteExactMonitorPnpInstanceId()
    {
        Assert.True(MonitorEdidParser.TryParseMonitorInstanceId(@"MONITOR\DEL40A9\5&15E2A102&0&UID4352", out string hardwareId, out string instanceId));
        Assert.Equal("DEL40A9", hardwareId);
        Assert.Equal("5&15E2A102&0&UID4352", instanceId);
        Assert.False(MonitorEdidParser.TryParseMonitorInstanceId(@"MONITOR\DEL40A9", out _, out _));
        Assert.False(MonitorEdidParser.TryParseMonitorInstanceId(@"DISPLAY\DEL40A9\5&15E2A102", out _, out _));
        Assert.False(MonitorEdidParser.TryParseMonitorInstanceId(@"MONITOR\DEL40A9\5&15E2A102\0001", out _, out _));
    }

    [Fact]
    public void ParsesManufacturerProductSerialAndDisplayNameFromValidEdid()
    {
        byte[] edid = CreateEdid();

        MonitorEdidIdentity identity = Assert.IsType<MonitorEdidIdentity>(MonitorEdidParser.Parse(edid));

        Assert.Equal("DEL", identity.Manufacturer);
        Assert.Equal("0x40A9", identity.ProductCode);
        Assert.Equal("123456", identity.Serial);
        Assert.Equal("My Monitor", identity.DisplayName);
    }

    [Fact]
    public void RejectsInvalidHeaderAndChecksumInsteadOfGuessing()
    {
        byte[] badHeader = CreateEdid();
        badHeader[0] = 1;
        byte[] badChecksum = CreateEdid();
        badChecksum[20] ^= 1;

        Assert.Null(MonitorEdidParser.Parse(badHeader));
        Assert.Null(MonitorEdidParser.Parse(badChecksum));
    }

    [Fact]
    public void ReportsUnavailableWhenEdidHasNoSerial()
    {
        byte[] edid = CreateEdid();
        Array.Clear(edid, 12, 4);
        SetChecksum(edid);

        Assert.Equal("Indisponível", MonitorEdidParser.Parse(edid)?.Serial);
    }

    private static byte[] CreateEdid()
    {
        var edid = new byte[128];
        byte[] header = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];
        header.CopyTo(edid, 0);
        ushort manufacturerCode = (ushort)((4 << 10) | (5 << 5) | 12); // DEL
        edid[8] = (byte)(manufacturerCode >> 8);
        edid[9] = (byte)manufacturerCode;
        edid[10] = 0xA9;
        edid[11] = 0x40;
        edid[12] = 0x40;
        edid[13] = 0xE2;
        edid[14] = 0x01;
        edid[15] = 0x00;
        edid[54 + 3] = 0xFC;
        byte[] name = System.Text.Encoding.ASCII.GetBytes("My Monitor\n");
        name.CopyTo(edid, 54 + 5);
        SetChecksum(edid);
        return edid;
    }

    private static void SetChecksum(byte[] edid)
    {
        edid[127] = 0;
        int sum = 0;
        for (int i = 0; i < 127; i++) sum = (sum + edid[i]) & 0xFF;
        edid[127] = (byte)((256 - sum) & 0xFF);
    }
}
