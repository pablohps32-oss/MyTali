using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class WindowsRepairOutputParserTests
{
    [Fact]
    public void SfcNothingToRepair()
    {
        var r = WindowsRepairOutputParser.Parse("sfc /scannow",
            "Windows Resource Protection found no integrity violations.", 0);
        Assert.Equal(RepairOutcome.NadaAReparar, r.Outcome);
        Assert.Contains("nada", r.Headline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SfcRepaired()
    {
        var r = WindowsRepairOutputParser.Parse("sfc /scannow",
            "Windows Resource Protection found corrupt files and successfully repaired them.", 0);
        Assert.Equal(RepairOutcome.Reparado, r.Outcome);
    }

    [Fact]
    public void SfcUnableToFixIsNotRepaired()
    {
        var r = WindowsRepairOutputParser.Parse("sfc /scannow",
            "Windows Resource Protection found corrupt files but was unable to fix some of them.", 1);
        Assert.Equal(RepairOutcome.NaoReparado, r.Outcome);
    }

    [Fact]
    public void SfcVerifyOnlyOk()
    {
        var r = WindowsRepairOutputParser.Parse("sfc /verifyonly",
            "Windows Resource Protection found no integrity violations.", 0);
        Assert.Equal(RepairOutcome.VerificadoOk, r.Outcome);
    }

    [Fact]
    public void DismRestoreHealthSuccess()
    {
        var r = WindowsRepairOutputParser.Parse("DISM /RestoreHealth",
            "The restore operation completed successfully.\nThe operation completed successfully.", 0);
        Assert.True(r.Outcome is RepairOutcome.Reparado or RepairOutcome.VerificadoOk or RepairOutcome.NadaAReparar);
        Assert.Equal(RepairOutcome.Reparado, r.Outcome); // restore operation completed successfully => repaired
    }

    [Fact]
    public void DismCheckHealthNothingToRepair()
    {
        var r = WindowsRepairOutputParser.Parse("DISM /CheckHealth",
            "No component store corruption detected.\nThe operation completed successfully.", 0);
        Assert.Equal(RepairOutcome.VerificadoOk, r.Outcome);
    }

    [Fact]
    public void DismSourceFilesMissingIsNotRepaired()
    {
        var r = WindowsRepairOutputParser.Parse("DISM /RestoreHealth",
            "Error: 0x800f081f\nThe source files could not be found.", 1);
        Assert.Equal(RepairOutcome.NaoReparado, r.Outcome);
    }

    [Fact]
    public void PortugueseSfcNothing()
    {
        var r = WindowsRepairOutputParser.Parse("sfc /scannow",
            "Proteção de Recursos do Windows não encontrou violações de integridade.", 0);
        Assert.Equal(RepairOutcome.NadaAReparar, r.Outcome);
    }

    [Fact]
    public void OperationCompletedAloneIsNotProofOfRepair()
    {
        var r = WindowsRepairOutputParser.Parse("DISM /RestoreHealth", "The operation completed successfully.", 0);
        Assert.NotEqual(RepairOutcome.Reparado, r.Outcome);
    }

    [Fact]
    public void RestartRequiredDetected()
    {
        var r = WindowsRepairOutputParser.Parse("DISM /RestoreHealth",
            "The restore operation completed successfully. Please restart Windows.", 0);
        Assert.True(r.Outcome == RepairOutcome.PrecisaReiniciar || r.RestartNote is not null);
    }

    [Fact]
    public void SummaryKeepsRawCollapsedAndShortList()
    {
        var results = new[]
        {
            WindowsRepairOutputParser.Parse("sfc /scannow", "Windows Resource Protection found no integrity violations.", 0),
            WindowsRepairOutputParser.Parse("DISM /RestoreHealth", "The restore operation completed successfully.", 0)
        };
        string summary = WindowsRepairOutputParser.Summarize(results);
        Assert.DoesNotContain("Windows Resource Protection found no integrity violations.", summary); // raw not dumped in headline
        Assert.Contains("sfc /scannow", summary);
    }

    [Fact]
    public void RawOutputPreservedForDetails()
    {
        const string raw = "line1\nline2\nWindows Resource Protection found no integrity violations.";
        var r = WindowsRepairOutputParser.Parse("sfc /scannow", raw, 0);
        Assert.Equal(raw, r.RawOutput);
    }
}
