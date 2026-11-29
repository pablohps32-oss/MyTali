using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class WindowsPerformanceMetricsTests
{
    [Fact]
    public void CpuBusyUsesKernelAndUserDeltasMinusIdleTime()
    {
        double? result = WindowsPerformanceMetricsCollector.CalculateCpuBusyPercent(idleDelta: 60, kernelDelta: 80, userDelta: 20);

        Assert.Equal(40d, result);
    }

    [Fact]
    public void CpuBusyReturnsUnavailableForZeroOrImpossibleSamples()
    {
        Assert.Null(WindowsPerformanceMetricsCollector.CalculateCpuBusyPercent(0, 0, 0));
        Assert.Null(WindowsPerformanceMetricsCollector.CalculateCpuBusyPercent(101, 80, 20));
    }

    [Fact]
    public void PhysicalMemoryUseIsCalculatedFromTotalAndAvailableBytes()
    {
        Assert.Equal(75d, WindowsPerformanceMetricsCollector.CalculatePhysicalMemoryUsedPercent(4_000, 1_000));
    }

    [Fact]
    public void PhysicalMemoryUseRejectsMissingOrInvalidCounters()
    {
        Assert.Null(WindowsPerformanceMetricsCollector.CalculatePhysicalMemoryUsedPercent(0, 0));
        Assert.Null(WindowsPerformanceMetricsCollector.CalculatePhysicalMemoryUsedPercent(100, 101));
    }

    [Fact]
    public void WindowsReaderReturnsRealPhysicalMemoryCounters()
    {
        var collector = new WindowsPerformanceMetricsCollector();
        LiveSystemMetrics first = collector.Read();
        Thread.Sleep(150);
        LiveSystemMetrics second = collector.Read();

        Assert.True(first.TotalPhysicalBytes is > 0);
        Assert.True(first.AvailablePhysicalBytes <= first.TotalPhysicalBytes);
        Assert.True(first.PhysicalMemoryUsedPercent is >= 0 and <= 100);
        double cpu = Assert.IsType<double>(second.CpuBusyPercent);
        Assert.InRange(cpu, 0, 100);
    }
}
