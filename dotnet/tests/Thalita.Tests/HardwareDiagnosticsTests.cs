using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class HardwareDiagnosticsTests
{
    [Fact]
    public void CpuTemperaturePolicy_DoesNotShowWarningWhenReadingExists()
    {
        Assert.Null(CpuTemperatureDiagnosticPolicy.Describe(
            temperatureAvailable: true, applicationElevated: false, pawnIoDetected: false));
    }

    [Fact]
    public void CpuTemperaturePolicy_ExplainsUserModeAndUninstallRegistryLimit()
    {
        string message = CpuTemperatureDiagnosticPolicy.Describe(
            temperatureAvailable: false, applicationElevated: false, pawnIoDetected: false)!;

        Assert.Contains("usuário comum", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("não foi localizado", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("não eleve", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CpuTemperaturePolicy_DoesNotTreatPawnIoAsProofThatSensorWorks()
    {
        string message = CpuTemperatureDiagnosticPolicy.Describe(
            temperatureAvailable: false, applicationElevated: true, pawnIoDetected: true)!;

        Assert.Contains("não respondeu", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("placa", message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Microsoft-Windows-WHEA-Logger", true)]
    [InlineData("microsoft-windows-whea-logger", true)]
    [InlineData("Display", false)]
    [InlineData(null, false)]
    public void StabilityEventPolicy_RecognizesOnlyWheaProvider(string? provider, bool expected)
    {
        Assert.Equal(expected, WindowsStabilityEventDiagnostics.IsWheaProviderName(provider));
    }

    [Theory]
    [InlineData("Display", 4101, true)]
    [InlineData("nvlddmkm", 13, true)]
    [InlineData("nvlddmkm", 153, true)]
    [InlineData("amdkmdag", 1, true)]
    [InlineData("amdwddmg", 1, true)]
    [InlineData("nvlddmkm", 14, false)]
    [InlineData("OtherProvider", 4101, false)]
    [InlineData(null, 4101, false)]
    public void StabilityEventPolicy_RecognizesDocumentedVideoResetPatterns(
        string? provider, int eventId, bool expected)
    {
        Assert.Equal(expected, WindowsStabilityEventDiagnostics.IsVideoDriverReset(provider, eventId));
    }
}
