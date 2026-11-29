using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class BottleneckAnalyzerTests
{
    [Fact]
    public void HighGpuBusyRelativeToFrameTimeYieldsOnlyAModerateGpuIndicator()
    {
        BottleneckAssessment result = BottleneckAnalyzer.AnalyzePresentMon(CreateRun(gpuBusyMs: 9.6));

        Assert.Contains("GPU", result.Classification, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Moderada", result.Confidence);
        Assert.Equal(96d, result.GpuBusyToFrameTimePercent);
        Assert.Contains("indício", result.Limitation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LowerGpuBusyDoesNotGetMisclassifiedAsCpuBound()
    {
        BottleneckAssessment result = BottleneckAnalyzer.AnalyzePresentMon(CreateRun(gpuBusyMs: 4));

        Assert.Equal("Inconclusivo", result.Classification);
        Assert.Contains("CPU", result.Recommendation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingGpuBusyProducesInconclusiveResult()
    {
        BottleneckAssessment result = BottleneckAnalyzer.AnalyzePresentMon(CreateRun(gpuBusyMs: null));

        Assert.Equal("Inconclusivo", result.Classification);
        Assert.Null(result.GpuBusyToFrameTimePercent);
    }

    [Fact]
    public void ShortCaptureIsNotClassified()
    {
        BottleneckAssessment result = BottleneckAnalyzer.AnalyzePresentMon(CreateRun(gpuBusyMs: 9, frameCount: 60, duration: 2));

        Assert.Equal("Inconclusivo", result.Classification);
        Assert.Contains("quadros", result.Evidence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CpuBusyNearFrameTimeWithLowerGpuBusyProducesLowConfidenceClue()
    {
        BottleneckAssessment result = BottleneckAnalyzer.AnalyzePresentMon(
            CreateRun(gpuBusyMs: 4, cpuBusyMs: 9.5, cpuWaitMs: 0.5));

        Assert.Contains("CPU", result.Classification, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Baixa", result.Confidence);
        Assert.Equal(95d, result.CpuBusyToFrameTimePercent);
        Assert.Equal(40d, result.GpuBusyToFrameTimePercent);
        Assert.Contains("não é uso total", result.Limitation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HighCpuWaitPreventsCpuWorkFromBeingClassifiedAsTheLimitingCause()
    {
        BottleneckAssessment result = BottleneckAnalyzer.AnalyzePresentMon(
            CreateRun(gpuBusyMs: 4, cpuBusyMs: 9.5, cpuWaitMs: 5));

        Assert.Equal("Inconclusivo", result.Classification);
        Assert.Equal(50d, result.CpuWaitToFrameTimePercent);
    }

    [Fact]
    public void HighCpuAndGpuWorkTogetherRemainInconclusive()
    {
        BottleneckAssessment result = BottleneckAnalyzer.AnalyzePresentMon(
            CreateRun(gpuBusyMs: 9.5, cpuBusyMs: 9.6));

        Assert.Equal("Inconclusivo", result.Classification);
        Assert.Contains("podem se sobrepor", result.Evidence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StableCadenceAndLowBusyWorkSuggestPossibleFpsCapWithoutAttributingCause()
    {
        FrameRunStats run = CreateRun(gpuBusyMs: 5, cpuBusyMs: 5) with
        {
            AvgFps = 60,
            MedianFrameMs = 1000d / 60,
            P95FrameMs = 16.72,
            P99FrameMs = 16.8,
            StutterPct = 0.4
        };

        BottleneckAssessment assessment = BottleneckAnalyzer.AnalyzePresentMon(run);

        Assert.Equal("Inconclusivo", assessment.Classification);
        Assert.Equal(60, assessment.PotentialFrameRateCapFps);
        Assert.Contains("não identifica", assessment.Evidence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnstableCadenceDoesNotSuggestAnFpsCap()
    {
        FrameRunStats run = CreateRun(gpuBusyMs: 5, cpuBusyMs: 5) with
        {
            AvgFps = 60,
            MedianFrameMs = 1000d / 60,
            P95FrameMs = 17.2,
            P99FrameMs = 19,
            StutterPct = 3
        };

        Assert.Null(BottleneckAnalyzer.AnalyzePresentMon(run).PotentialFrameRateCapFps);
    }

    [Fact]
    public void GlobalResourceContextAppearsAsEvidenceWithoutChangingClassification()
    {
        ResourceContextSummary context = new(10, 9, 70, 0, 10, 92, 40,
            [new GpuResourceSummary("Example GPU", 8, 95, 75, 8, 81, 8, 1800, 8, 150)],
            "sample source");
        FrameRunStats run = CreateRun(gpuBusyMs: 4) with { ResourceContext = context };

        BottleneckAssessment assessment = BottleneckAnalyzer.AnalyzePresentMon(run);

        Assert.Equal("Inconclusivo", assessment.Classification);
        Assert.Contains("RAM física usada média 92%", assessment.Evidence, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("não são associados ao PID", assessment.Limitation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DynamicVideoMemoryBudgetEvidenceIsShownWithoutCallingItPhysicalVramSaturation()
    {
        ResourceContextSummary context = new(10, 10, 55, 0, 10, 60, 0,
            [new GpuResourceSummary("Example GPU", 10, 70, 0, 10, 65, 10, 1800, 10, 120)
            {
                VideoMemorySampleCount = 10,
                AverageLocalVideoMemoryBudgetUsePercent = 97,
                HighLocalVideoMemoryBudgetSamplePercent = 80,
                DedicatedVideoMemoryBytes = 8UL * 1024 * 1024 * 1024,
                LastLocalVideoMemoryBudgetBytes = 6UL * 1024 * 1024 * 1024,
                LastLocalVideoMemoryUsageBytes = 6UL * 1024 * 1024 * 1024,
                VideoMemoryStatus = "OK"
            }], "DXGI test");

        BottleneckAssessment assessment = BottleneckAnalyzer.AnalyzePresentMon(
            CreateRun(gpuBusyMs: 3, cpuBusyMs: 4) with { ResourceContext = context });

        Assert.Contains("orçamento local", assessment.Evidence, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("dinâmico", assessment.Limitation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("não há fonte validada", assessment.Limitation, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Inconclusivo", assessment.Classification);
    }

    [Fact]
    public void PresentMonCsvParserReadsSupportedCpuAndGpuBusyColumns()
    {
        var csv = new System.Text.StringBuilder();
        csv.AppendLine("Application,ProcessID,MsBetweenPresents,MsCPUBusy,MsCPUWait,MsGPUBusy,MsGPUTime,MsGPUWait");
        for (int index = 0; index < 600; index++)
            csv.AppendLine("game.exe,1000,10,9.5,0.5,4,5.4,0.6");

        FrameRunStats run = PresentMonCsvParser.Parse(csv.ToString(), "cpu-capture.csv");

        Assert.Equal(9.5, run.AvgCpuBusyMs);
        Assert.Equal(0.5, run.AvgCpuWaitMs);
        Assert.Equal(5.4, run.AvgGpuTimeMs);
        Assert.Equal(0.6, run.AvgGpuWaitMs);
        Assert.Contains("CPU", BottleneckAnalyzer.AnalyzePresentMon(run).Classification, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PresentMonCsvParserCalculatesOnePercentLowsFromP99AndP999FrameTime()
    {
        var csv = new System.Text.StringBuilder();
        csv.AppendLine("Application,ProcessID,MsBetweenPresents");
        for (int index = 0; index < 9_990; index++)
            csv.AppendLine("game.exe,1000,10");
        for (int index = 0; index < 10; index++)
            csv.AppendLine("game.exe,1000,100");

        FrameRunStats run = PresentMonCsvParser.Parse(csv.ToString(), "tail-capture.csv");

        Assert.Equal(10_000, run.FrameCount);
        Assert.Equal(100, run.OnePercentLowFps);
        Assert.Equal(99.11, run.PointOnePercentLowFps);
    }

    [Fact]
    public void PresentMonCsvParserLeavesOptionalMetricsUnavailableWhenCoverageIsLow()
    {
        var csv = new System.Text.StringBuilder();
        csv.AppendLine("Application,ProcessID,MsBetweenPresents,MsCPUBusy,MsCPUWait,MsGPUBusy,MsGPUTime,MsGPUWait");
        for (int index = 0; index < 600; index++)
            csv.AppendLine(index < 480
                ? "game.exe,1000,10,9.5,0.5,4,5.4,0.6"
                : "game.exe,1000,10,NaN,NaN,NaN,NaN,NaN");

        FrameRunStats run = PresentMonCsvParser.Parse(csv.ToString(), "partial-capture.csv");

        Assert.Null(run.AvgCpuBusyMs);
        Assert.Null(run.AvgCpuWaitMs);
        Assert.Null(run.AvgGpuBusyMs);
        Assert.Null(run.AvgGpuTimeMs);
        Assert.Null(run.AvgGpuWaitMs);
        Assert.Equal("Inconclusivo", BottleneckAnalyzer.AnalyzePresentMon(run).Classification);
    }

    private static FrameRunStats CreateRun(
        double? gpuBusyMs,
        int frameCount = 1000,
        double duration = 20,
        double? cpuBusyMs = null,
        double? cpuWaitMs = null) =>
        new("capture.csv", frameCount, duration, 100, 10, 12, 14, 18, 70, 55, 1.5, gpuBusyMs,
            DateTimeOffset.UnixEpoch, "game.exe", null, null, cpuBusyMs, cpuWaitMs);
}
