using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class NetworkAdapterCimSafetyTests
{
    [Theory]
    [InlineData("Realtek PCIe 2.5GbE Family Controller")]
    [InlineData("Intel(R) Ethernet Connection I219-V")]
    public void AcceptsOrdinaryAdapterDescriptions(string description)
    {
        Assert.True(WindowsNetworkAdapterCim.IsSafeAdapterDescription(description));
    }

    [Theory]
    [InlineData("Ethernet' ; Start-Process calc")]
    [InlineData("Ethernet\\\"; $env:PATH")]
    [InlineData("Adapter;Remove-Item C:\\\\*")]
    [InlineData("Adapter $(whoami)")]
    [InlineData("Adapter\r\nInjected")]
    public void RejectsCommandSyntaxAndControlCharactersInAdapterDescriptions(string description)
    {
        Assert.False(WindowsNetworkAdapterCim.IsSafeAdapterDescription(description));
        Assert.Throws<InvalidDataException>(() => WindowsNetworkAdapterCim.ReadRss(description));
    }

    [Theory]
    [InlineData("*EEE", true)]
    [InlineData("*InterruptModeration", true)]
    [InlineData("*Unknown", false)]
    [InlineData("*EEE;Start-Process", false)]
    public void AdvancedPropertyKeywordsAreStrictlyAllowlisted(string keyword, bool allowed)
    {
        Assert.Equal(allowed, WindowsNetworkAdapterCim.IsAllowedAdvancedPropertyKeyword(keyword));
    }
}
