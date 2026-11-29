using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class DefenderQuickScanContractTests
{
    [Fact]
    public void QuickScanUsesFixedLocalWmiContractAndNoUserSuppliedPath()
    {
        Assert.Equal(@"\\.\root\Microsoft\Windows\Defender", DefenderQuickScanContract.NamespacePath);
        Assert.Equal("MSFT_MpScan", DefenderQuickScanContract.ClassName);
        Assert.Equal("Start", DefenderQuickScanContract.MethodName);
        Assert.Equal((byte)1, DefenderQuickScanContract.QuickScanType);
        Assert.Empty(DefenderQuickScanContract.QuickScanPath);
    }

    [Theory]
    [InlineData(0u, true)]
    [InlineData(1u, false)]
    [InlineData(5u, false)]
    public void QuickScanAcceptsOnlySuccessfulWmiStatus(uint? returnValue, bool expected)
    {
        Assert.Equal(expected, DefenderQuickScanContract.IsAccepted(returnValue));
    }
}
