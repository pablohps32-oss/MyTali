using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class DxgiAdapterInventoryTests
{
    private static readonly DxgiAdapterMemoryInfo Adapter = new(
        "NVIDIA GeForce RTX Test", 0x10DE, 0x2484, 0x123410DE, 0xA1,
        8UL * 1024 * 1024 * 1024, 0, 16UL * 1024 * 1024 * 1024);

    [Fact]
    public void CollectionReturnsAnInventoryOrAnEmptyUnavailableResultWithoutThrowing()
    {
        DxgiAdapterInventoryReadResult read = DxgiAdapterInventory.CollectWithStatus();

        Assert.NotNull(read.Adapters);
        Assert.False(string.IsNullOrWhiteSpace(read.Status));
    }

    [Fact]
    public void MatchesPnpIdentityByVendorDeviceAndSubsystem()
    {
        DxgiAdapterMemoryInfo? result = DxgiAdapterInventory.MatchByPnpDeviceId(
            @"PCI\VEN_10DE&DEV_2484&SUBSYS_123410DE&REV_A1", [Adapter]);

        Assert.Equal(Adapter, result);
    }

    [Fact]
    public void AllowsUniqueVendorDeviceMatchWhenSubsystemIsAbsent()
    {
        DxgiAdapterMemoryInfo? result = DxgiAdapterInventory.MatchByPnpDeviceId(
            @"PCI\VEN_10DE&DEV_2484", [Adapter]);

        Assert.Equal(Adapter, result);
    }

    [Fact]
    public void RejectsAmbiguousOrMismatchedPnpMatches()
    {
        DxgiAdapterMemoryInfo duplicate = Adapter with { Description = "Second adapter" };

        Assert.Null(DxgiAdapterInventory.MatchByPnpDeviceId(@"PCI\VEN_10DE&DEV_2484", [Adapter, duplicate]));
        Assert.Null(DxgiAdapterInventory.MatchByPnpDeviceId(
            @"PCI\VEN_10DE&DEV_2484&SUBSYS_FFFFFFFF", [Adapter]));
        Assert.Null(DxgiAdapterInventory.MatchByPnpDeviceId(@"PCI\VEN_1002&DEV_2484", [Adapter]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a PCI identity")]
    public void RejectsMissingOrMalformedPnpIdentity(string? pnpDeviceId)
    {
        Assert.Null(DxgiAdapterInventory.MatchByPnpDeviceId(pnpDeviceId, [Adapter]));
    }

    [Theory]
    [InlineData(0xC200u, "12_2")]
    [InlineData(0xC100u, "12_1")]
    [InlineData(0xC000u, "12_0")]
    [InlineData(0xB100u, "11_1")]
    [InlineData(0xB000u, "11_0")]
    public void FormatsKnownDirect3D12FeatureLevels(uint value, string expected)
    {
        Assert.Equal(expected, DxgiAdapterInventory.FormatDirect3D12FeatureLevel(value));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(0xA100u)]
    [InlineData(0xDEADu)]
    public void DoesNotGuessUnknownOrUnsupportedDirect3D12Levels(uint value)
    {
        Assert.Null(DxgiAdapterInventory.FormatDirect3D12FeatureLevel(value));
    }
}
