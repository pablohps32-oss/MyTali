using Thalita.Core;
using Thalita.Intelligence;
using Xunit;

namespace Thalita.Tests;

public sealed class HardwareWeaknessAnalyzerTests
{
    private static SystemSnapshot Snap(
        double ram = 16, int cores = 8, int maxMhz = 4500, bool discrete = true, ulong vram = 8UL * 1024 * 1024 * 1024,
        string media = "SSD", double freeGb = 100, int? trim = 0, int dimms = 2)
    {
        var dimmList = Enumerable.Range(0, dimms).Select(i => new MemoryDimm($"A{i}", ram / Math.Max(1, dimms), "DDR5", 6000, 6000, "X", "Y")).ToArray();
        return new SystemSnapshot(
            DateTimeOffset.UtcNow, false, false, "PC", "MB", "1", ram, dimmList,
            new WindowsInfo("Windows 11 Pro", 26100, "24H2", "Professional", "X64", true, true, true, false, "ok"),
            new CpuInfo("CPU", "Intel", "X64", "x", cores, cores * 2, 8192, maxMhz, false, false, false, ConfidenceLevel.Alta, false),
            new[] { new GpuInfo(discrete ? "GPU" : "iGPU", "Intel", "", "", discrete, "1", "1", "", ConfidenceLevel.Alta, "") { DedicatedVideoMemoryBytes = vram } },
            new[] { new StorageDiskInfo("0", "disk", media.Contains("SSD") || media.Contains("NVMe") ? "NVMe" : "HDD", media, "ok", 500, "1", null, true) },
            freeGb, trim, "g", "p", true, null, null, null,
            new SecuritySnapshot(true, false, "", "", true, true, "", true, 0, 0),
            Array.Empty<MonitorInfo>(), Array.Empty<NetworkSummary>(), Array.Empty<PeripheralDevice>(), Array.Empty<StartupEntry>());
    }

    [Fact]
    public void LowRamFlaggedWithEvidenceAndSafeFirst()
    {
        var w = HardwareWeaknessAnalyzer.Analyze(Snap(ram: 4));
        Assert.Contains(w, x => x.Component.Contains("RAM") && x.Priority >= 85);
        Assert.All(w, x => Assert.False(x.ExecutesChange)); // never executes changes
        Assert.All(w.Where(x => x.Component.Contains("RAM")), x => Assert.False(string.IsNullOrWhiteSpace(x.SafeActionFirst)));
    }

    [Fact]
    public void SingleRamSlotFlagged()
    {
        var w = HardwareWeaknessAnalyzer.Analyze(Snap(dimms: 1));
        Assert.Contains(w, x => x.Component.Contains("slot"));
    }

    [Fact]
    public void HddFlaggedOverSsd()
    {
        var w = HardwareWeaknessAnalyzer.Analyze(Snap(media: "HDD"));
        Assert.Contains(w, x => x.Component == "Armazenamento" && x.Finding.Contains("HDD"));
    }

    [Fact]
    public void FullSsdFlagged()
    {
        var w = HardwareWeaknessAnalyzer.Analyze(Snap(freeGb: 5));
        Assert.Contains(w, x => x.Component.Contains("espaço"));
    }

    [Fact]
    public void TrimOffOnSsdFlagged()
    {
        var w = HardwareWeaknessAnalyzer.Analyze(Snap(media: "SSD", trim: 1));
        Assert.Contains(w, x => x.Component.Contains("TRIM"));
    }

    [Fact]
    public void IntegratedGpuFlagged()
    {
        var w = HardwareWeaknessAnalyzer.Analyze(Snap(discrete: false));
        Assert.Contains(w, x => x.Component == "GPU" && x.Finding.Contains("integrada"));
    }

    [Fact]
    public void LowVramFlagged()
    {
        var w = HardwareWeaknessAnalyzer.Analyze(Snap(vram: 1UL * 1024 * 1024 * 1024));
        Assert.Contains(w, x => x.Component.Contains("VRAM"));
    }

    [Fact]
    public void Avx2NotClaimedWithoutEvidence()
    {
        var w = HardwareWeaknessAnalyzer.Analyze(Snap());
        var avx = Assert.Single(w.Where(x => x.Component.Contains("recursos")));
        Assert.Equal(ConfidenceLevel.Indeterminado, avx.Confidence);
        Assert.DoesNotContain("sem AVX2", avx.Finding);
    }

    [Fact]
    public void NoFpsPromiseAndNoInventedModels()
    {
        var w = HardwareWeaknessAnalyzer.Analyze(Snap(ram: 4, discrete: false));
        Assert.All(w, x => Assert.False(x.ExecutesChange));
        Assert.Contains(w, x => x.Note.Contains("FPS", StringComparison.OrdinalIgnoreCase));
        // upgrade hints never assert a specific invented model
        Assert.All(w.Where(x => x.UpgradeHint is not null),
            x => Assert.Contains("não inventado", x.UpgradeHint, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Prioritized()
    {
        var w = HardwareWeaknessAnalyzer.Analyze(Snap(ram: 4, discrete: false, freeGb: 5, media: "HDD"));
        Assert.Equal(w.OrderByDescending(x => x.Priority).Select(x => x.Priority), w.Select(x => x.Priority));
    }
}
