using Thalita.Core;
using System.Globalization;
using Xunit;

namespace Thalita.Tests;

public sealed class LiveUsagePresentationTests
{
    [Fact]
    public void FormatsDashboardCpuAndRamFromTheLiveSample()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pt-BR");
        DateTimeOffset capturedAt = new(2026, 11, 21, 20, 4, 13, TimeSpan.Zero);
        try
        {
            LiveUsageCardText result = LiveUsagePresentation.Format(12.5, 29.4,
                16UL * 1024 * 1024 * 1024, 11UL * 1024 * 1024 * 1024, capturedAt);

            Assert.Contains("CPU 12,5%", result.Value, StringComparison.Ordinal);
            Assert.Contains("RAM 29,4%", result.Value, StringComparison.Ordinal);
            Assert.Contains("5,0 GB usados de 16,0 GB", result.Detail, StringComparison.Ordinal);
            Assert.Contains("Temperatura, clocks e consumo não são medidos", result.Detail, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void KeepsMissingOrInvalidMetricsExplicitlyUnavailable()
    {
        LiveUsageCardText result = LiveUsagePresentation.Format(null, double.NaN, null, null, DateTimeOffset.UtcNow);

        Assert.Equal("CPU indisponível · RAM indisponível", result.Value);
        Assert.Contains("uso de RAM indisponível", result.Detail, StringComparison.Ordinal);
    }
}
