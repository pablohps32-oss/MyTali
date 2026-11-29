using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class DxgiLiveVideoMemoryReaderTests
{
    [Fact]
    [Trait("Category", "Integration")]
    public void ReadsDxgiWithoutChangingAdapterState()
    {
        if (!OperatingSystem.IsWindows()) return;

        DxgiVideoMemoryReadResult result = DxgiLiveVideoMemoryReader.Read();

        Assert.NotNull(result.Status);
        Assert.NotNull(result.Adapters);
        Assert.InRange(result.Adapters.Count, 0, 32);
        foreach (DxgiVideoMemoryUsage adapter in result.Adapters)
        {
            Assert.False(string.IsNullOrWhiteSpace(adapter.AdapterDescription));
            Assert.Equal(adapter.LocalBudgetBytes.HasValue, adapter.LocalUsageBytes.HasValue);
            Assert.Equal(adapter.NonLocalBudgetBytes.HasValue, adapter.NonLocalUsageBytes.HasValue);
        }
    }
}
