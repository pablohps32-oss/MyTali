using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class HardwareDeviceChangePolicyTests
{
    [Theory]
    [InlineData(0x0219, 0x0007)]
    [InlineData(0x0219, 0x8000)]
    [InlineData(0x0219, 0x8004)]
    public void DeviceTreeArrivalAndRemovalEventsRequestAnInventoryRefresh(int message, long eventCode) =>
        Assert.True(HardwareDeviceChangePolicy.ShouldRefreshHardware(message, eventCode));

    [Theory]
    [InlineData(0x0000, 0x8000)]
    [InlineData(0x0219, 0x0017)]
    [InlineData(0x0219, 0x8001)]
    [InlineData(0x0219, 0x8003)]
    public void UnrelatedAndPreRemovalEventsDoNotStartAnInventoryRefresh(int message, long eventCode) =>
        Assert.False(HardwareDeviceChangePolicy.ShouldRefreshHardware(message, eventCode));
}
