using Thalita.Core;
using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class StabilityTestEngineTests
{
    private const ulong GiB = 1024UL * 1024 * 1024;

    [Fact]
    public void MemoryBudgetKeepsWindowsReserveAndCapsRequestedPercentage()
    {
        StabilityMemoryBudget budget = StabilityTestEngine.CalculateMemoryBudget(
            totalPhysicalBytes: 16 * GiB,
            availablePhysicalBytes: 12 * GiB,
            requestedPercent: 40);

        Assert.True(budget.IsSafe);
        Assert.Equal((ulong)(12m * GiB * 0.40m), budget.RequestedBytes);
        Assert.Equal((ulong)(16m * GiB * 0.20m), budget.ReserveBytes);
        Assert.True(budget.RequestedBytes <= 12 * GiB - budget.ReserveBytes);
    }

    [Fact]
    public void MemoryBudgetRefusesUnavailableOrExcessiveRequests()
    {
        Assert.False(StabilityTestEngine.CalculateMemoryBudget(0, 0, 40).IsSafe);
        Assert.False(StabilityTestEngine.CalculateMemoryBudget(16 * GiB, 12 * GiB, 100).IsSafe);
        Assert.False(StabilityTestEngine.CalculateMemoryBudget(16 * GiB, GiB, 80).IsSafe);
    }

    [Fact]
    public void MemoryPatternDetectsAChangedByte()
    {
        byte[] buffer = new byte[1024];
        StabilityTestEngine.WritePattern(buffer, 3);

        Assert.Equal(0L, StabilityTestEngine.CountPatternErrors(buffer, 3));
        buffer[512] ^= 0xFF;
        Assert.Equal(1L, StabilityTestEngine.CountPatternErrors(buffer, 3));
    }

    [Fact]
    public void CpuTemperatureUsesHighestValidCpuReadingAndIgnoresOtherHardware()
    {
        HardwareSensorSnapshot snapshot = CreateSensors(70, gpuTemperature: 98, secondCpuTemperature: 83);

        Assert.Equal(83d, StabilityTestEngine.ReadHighestCpuTemperature(snapshot));
        Assert.Null(StabilityTestEngine.ReadHighestCpuTemperature(CreateSensors(null)));
    }

    [Fact]
    public void CpuTemperatureIgnoresCriticalLimitReadings()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        HardwareSensorSnapshot snapshot = new(now, true, "ok",
        [
            new("cpu-package", "CPU", "Cpu", "CPU Package", "Temperature", 71, null, null, "°C", now, "test"),
            new("cpu-limit", "CPU", "Cpu", "Critical Temperature", "Temperature", 100, null, null, "°C", now, "test")
        ]);

        Assert.Equal(71d, StabilityTestEngine.ReadHighestCpuTemperature(snapshot));
    }

    [Fact]
    public void ThermalStartCheckBlocksWhenCpuTemperatureIsUnavailable()
    {
        StabilityThermalStartCheck check = StabilityTestEngine.CheckThermalStart(CreateSensors(null), 85);

        Assert.False(check.CanStart);
        Assert.Null(check.TemperatureC);
        Assert.Equal(StabilityTestStopReason.CpuTemperatureUnavailable, check.StopReason);
        Assert.Contains("CPU e memória", check.Message);
    }

    [Fact]
    public void ThermalStartCheckAllowsMissingSensorOnlyWhenLimitedModeIsExplicitlyRequested()
    {
        StabilityThermalStartCheck check = StabilityTestEngine.CheckThermalStart(
            CreateSensors(null), 85, allowLimitedCpuMode: true);

        Assert.True(check.CanStart);
        Assert.True(check.LimitedMode);
        Assert.Null(check.TemperatureC);
        Assert.Contains("não mede", check.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LimitedThermalModeRejectsMemoryLongRunsManyThreadsAndHighIntensity()
    {
        StabilityTestOptions valid = CreateOptions(TimeSpan.FromMinutes(2)) with
        {
            CpuThreads = 2,
            CpuIntensityPercent = 50,
            LimitedThermalModeConfirmed = true
        };

        Assert.Null(StabilityTestEngine.Validate(valid, 4));
        Assert.NotNull(StabilityTestEngine.Validate(valid with { Kind = StabilityTestKind.Memory }, 4));
        Assert.NotNull(StabilityTestEngine.Validate(valid with { Duration = TimeSpan.FromMinutes(3) }, 4));
        Assert.NotNull(StabilityTestEngine.Validate(valid with { CpuThreads = 3 }, 4));
        Assert.NotNull(StabilityTestEngine.Validate(valid with { CpuIntensityPercent = 75 }, 4));
    }

    [Fact]
    public void ThermalStartCheckBlocksAtOrAboveLimitAndAllowsSafeReading()
    {
        StabilityThermalStartCheck atLimit = StabilityTestEngine.CheckThermalStart(CreateSensors(85), 85);
        StabilityThermalStartCheck safe = StabilityTestEngine.CheckThermalStart(CreateSensors(62), 85);

        Assert.False(atLimit.CanStart);
        Assert.Equal(StabilityTestStopReason.TemperatureLimitReached, atLimit.StopReason);
        Assert.True(safe.CanStart);
        Assert.Equal(62d, safe.TemperatureC);
        Assert.Null(safe.StopReason);
    }

    [Fact]
    public async Task CpuTestRefusesToStartWithoutTemperatureSensor()
    {
        var engine = new StabilityTestEngine();
        StabilityTestResult result = await engine.RunAsync(
            CreateOptions(TimeSpan.FromSeconds(1)),
            () => CreateSensors(null),
            () => new StabilitySystemResources(5, 8 * GiB, 6 * GiB),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(StabilityTestStopReason.CpuTemperatureUnavailable, result.StopReason);
        Assert.Equal(0L, result.CpuOperations);
    }

    [Fact]
    public async Task MemoryTestRefusesUnsafeBudgetBeforeAllocatingBuffers()
    {
        var engine = new StabilityTestEngine();
        StabilityTestResult result = await engine.RunAsync(
            new StabilityTestOptions(StabilityTestKind.Memory, TimeSpan.FromSeconds(1), 1, 100, 80, 85, TimeSpan.FromMilliseconds(100)),
            () => CreateSensors(45),
            () => new StabilitySystemResources(null, 16 * GiB, GiB),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(StabilityTestStopReason.MemoryBudgetUnavailable, result.StopReason);
        Assert.Equal(0UL, result.AllocatedBytes);
        Assert.Equal(0UL, result.VerifiedBytes);
    }

    [Fact]
    public async Task CpuTestStopsWhenTemperatureCrossesConfiguredLimit()
    {
        int reads = 0;
        var engine = new StabilityTestEngine();
        StabilityTestResult result = await engine.RunAsync(
            CreateOptions(TimeSpan.FromSeconds(3), interval: TimeSpan.FromMilliseconds(100), maxTemp: 80),
            () => Interlocked.Increment(ref reads) == 1 ? CreateSensors(70) : CreateSensors(80),
            () => new StabilitySystemResources(50, 8 * GiB, 6 * GiB),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(StabilityTestStopReason.TemperatureLimitReached, result.StopReason);
        Assert.Equal(80d, result.MaxCpuTemperatureC);
        Assert.Equal(75d, result.AverageCpuTemperatureC);
        Assert.Equal(70d, result.Samples[0].AverageCpuTemperatureC);
        Assert.Equal(75d, result.Samples[^1].AverageCpuTemperatureC);
        Assert.True(result.Elapsed < TimeSpan.FromSeconds(2));
        Assert.True(result.CpuOperations > 0);
    }

    [Fact]
    public async Task CpuTestStopsWhenTemperatureSensorDisappears()
    {
        int reads = 0;
        var engine = new StabilityTestEngine();
        StabilityTestResult result = await engine.RunAsync(
            CreateOptions(TimeSpan.FromSeconds(3), interval: TimeSpan.FromMilliseconds(100)),
            () => Interlocked.Increment(ref reads) == 1 ? CreateSensors(50) : CreateSensors(null),
            () => new StabilitySystemResources(50, 8 * GiB, 6 * GiB),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(StabilityTestStopReason.CpuTemperatureUnavailable, result.StopReason);
        Assert.True(result.Elapsed < TimeSpan.FromSeconds(2));
        Assert.True(result.CpuOperations > 0);
    }

    [Fact]
    public async Task CpuTestCompletesWithinItsBoundedDuration()
    {
        var engine = new StabilityTestEngine();
        StabilityTestResult result = await engine.RunAsync(
            CreateOptions(TimeSpan.FromSeconds(1), interval: TimeSpan.FromMilliseconds(100)),
            () => CreateSensors(50, cpuLoad: 100),
            () => new StabilitySystemResources(100, 8 * GiB, 6 * GiB),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(StabilityTestStopReason.Completed, result.StopReason);
        Assert.True(result.CpuOperations > 0);
        Assert.Equal(50d, result.AverageCpuTemperatureC);
        Assert.Equal(100d, result.Samples[0].CpuBusyPercent);
        Assert.InRange(result.Samples[^1].ProgressPercent, 95, 100);
        Assert.True(result.CpuWorkerHashesAgree);
        Assert.Matches("^[0-9A-F]{64}$", result.CpuWorkerVerificationHash);
    }

    [Fact]
    public async Task LimitedCpuTestCanRunWithoutTemperatureOnlyWithinExplicitBounds()
    {
        StabilityTestOptions options = CreateOptions(TimeSpan.FromSeconds(1), interval: TimeSpan.FromMilliseconds(100)) with
        {
            CpuThreads = 1,
            CpuIntensityPercent = 25,
            LimitedThermalModeConfirmed = true
        };
        StabilityTestResult result = await new StabilityTestEngine().RunAsync(
            options,
            () => CreateSensors(null),
            () => new StabilitySystemResources(10, 8 * GiB, 6 * GiB),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(StabilityTestStopReason.Completed, result.StopReason);
        Assert.True(result.ThermalMonitoringLimited);
        Assert.Null(result.MaxCpuTemperatureC);
        Assert.True(result.CpuWorkerHashesAgree);
    }

    [Fact]
    public async Task CpuTestCanBeCancelled()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(150));
        var engine = new StabilityTestEngine();
        StabilityTestResult result = await engine.RunAsync(
            CreateOptions(TimeSpan.FromSeconds(5), interval: TimeSpan.FromMilliseconds(100)),
            () => CreateSensors(50),
            () => new StabilitySystemResources(50, 8 * GiB, 6 * GiB),
            cancellationToken: cancellation.Token);

        Assert.Equal(StabilityTestStopReason.Cancelled, result.StopReason);
        Assert.True(result.Elapsed < TimeSpan.FromSeconds(2));
    }

    private static StabilityTestOptions CreateOptions(TimeSpan duration, TimeSpan? interval = null, double maxTemp = 85) =>
        new(StabilityTestKind.Cpu, duration, Math.Max(1, Math.Min(2, Environment.ProcessorCount)), 100, 40, maxTemp,
            interval ?? TimeSpan.FromMilliseconds(100));

    private static HardwareSensorSnapshot CreateSensors(
        double? cpuTemperature,
        double? gpuTemperature = null,
        double? secondCpuTemperature = null,
        double? cpuLoad = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var readings = new List<HardwareSensorReading>();
        if (cpuTemperature is double cpuTemp)
            readings.Add(new("cpu-temp", "CPU", "Cpu", "CPU Package", "Temperature", cpuTemp, null, cpuTemp, "°C", now, "test"));
        if (secondCpuTemperature is double secondTemp)
            readings.Add(new("cpu-core-max", "CPU", "Cpu", "Core Max", "Temperature", secondTemp, null, secondTemp, "°C", now, "test"));
        if (gpuTemperature is double gpuTemp)
            readings.Add(new("gpu-temp", "GPU", "GpuNvidia", "GPU Temp", "Temperature", gpuTemp, null, gpuTemp, "°C", now, "test"));
        if (cpuLoad is double load)
            readings.Add(new("cpu-load", "CPU", "Cpu", "CPU Total", "Load", load, null, load, "%", now, "test"));
        return new(now, readings.Count > 0, "test", readings);
    }
}
