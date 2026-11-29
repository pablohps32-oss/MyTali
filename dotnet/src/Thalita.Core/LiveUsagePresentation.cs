using System.Globalization;

namespace Thalita.Core;

public sealed record LiveUsageCardText(string Value, string Detail);

/// <summary>Formats a truthful live CPU/RAM sample for the dashboard card.</summary>
public static class LiveUsagePresentation
{
    public static LiveUsageCardText Format(
        double? cpuPercent,
        double? memoryPercent,
        ulong? totalPhysicalBytes,
        ulong? availablePhysicalBytes,
        DateTimeOffset capturedAtUtc)
    {
        string value = $"CPU {FormatPercent(cpuPercent)} · RAM {FormatPercent(memoryPercent)}";
        string memory = totalPhysicalBytes is ulong total && availablePhysicalBytes is ulong available &&
                        total > 0 && available <= total
            ? $"{MemoryMetrics.FormatBytes(total - available)} usados de {MemoryMetrics.FormatBytes(total)}"
            : "uso de RAM indisponível";

        return new LiveUsageCardText(value,
            $"{memory} · leitura {capturedAtUtc.ToLocalTime():HH:mm:ss}. Temperatura, clocks e consumo não são medidos nesta tela.");
    }

    private static string FormatPercent(double? value) =>
        value is double number && double.IsFinite(number) && number is >= 0 and <= 100
            ? $"{number.ToString("0.#", CultureInfo.CurrentCulture)}%"
            : "indisponível";
}
