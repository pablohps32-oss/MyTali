using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Security;

namespace Thalita.WindowsIntegration;

public sealed record StabilityEventDiagnostics(
    bool IsAvailable,
    int WheaEventCount,
    int VideoDriverResetCount,
    DateTimeOffset SinceUtc,
    DateTimeOffset CapturedAtUtc,
    bool IsPartial,
    string? UnavailableReason)
{
    public string ToPortugueseSummary()
    {
        if (!IsAvailable)
            return $"Eventos de estabilidade do Windows indisponíveis ({UnavailableReason ?? "motivo não informado"}); não foram usados no resultado do teste.";

        string detail = $"Na janela do teste, o Windows registrou {WheaEventCount} evento(s) WHEA e {VideoDriverResetCount} possível(is) reinício(s) de driver de vídeo.";
        string limitation = IsPartial
            ? " A leitura foi limitada; os totais são parciais."
            : " A ausência de eventos não prova estabilidade e esses registros são apenas evidência complementar.";
        return detail + limitation;
    }
}

/// <summary>Reads a bounded, read-only window of System events relevant to CPU/RAM/PCIe and GPU-driver stability.</summary>
public static class WindowsStabilityEventDiagnostics
{
    private const int MaximumEventsToRead = 10_000;
    private const string WheaProvider = "Microsoft-Windows-WHEA-Logger";
    private const string DisplayProvider = "Display";
    private const string NvidiaProvider = "nvlddmkm";
    private const string AmdProvider = "amdkmdag";
    private const string AmdDisplayProvider = "amdwddmg";

    public static bool IsWheaProviderName(string? providerName) =>
        string.Equals(providerName, WheaProvider, StringComparison.OrdinalIgnoreCase);

    public static bool IsVideoDriverReset(string? providerName, int eventId)
    {
        if (string.Equals(providerName, DisplayProvider, StringComparison.OrdinalIgnoreCase))
            return eventId == 4101;
        if (string.Equals(providerName, NvidiaProvider, StringComparison.OrdinalIgnoreCase))
            return eventId is 13 or 153;
        return string.Equals(providerName, AmdProvider, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(providerName, AmdDisplayProvider, StringComparison.OrdinalIgnoreCase);
    }

    public static StabilityEventDiagnostics ReadSince(DateTimeOffset sinceUtc)
    {
        DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
        if (!OperatingSystem.IsWindows())
            return Unavailable(sinceUtc, capturedAt, "somente disponível no Windows");

        try
        {
            string timestamp = sinceUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            string providers = $"Provider[@Name='{WheaProvider}'] or Provider[@Name='{DisplayProvider}'] or " +
                $"Provider[@Name='{NvidiaProvider}'] or Provider[@Name='{AmdProvider}'] or Provider[@Name='{AmdDisplayProvider}']";
            string xpath = $"*[System[TimeCreated[@SystemTime >= '{timestamp}'] and ({providers})]]";
            var query = new EventLogQuery("System", PathType.LogName, xpath)
            {
                ReverseDirection = false,
                TolerateQueryErrors = false
            };

            using var reader = new EventLogReader(query);
            int wheaCount = 0;
            int videoResetCount = 0;
            int inspected = 0;
            bool exhausted = false;
            while (inspected < MaximumEventsToRead)
            {
                EventRecord? record = reader.ReadEvent();
                if (record is null)
                {
                    exhausted = true;
                    break;
                }

                using (record)
                {
                    inspected++;
                    if (IsWheaProviderName(record.ProviderName)) wheaCount++;
                    if (IsVideoDriverReset(record.ProviderName, record.Id)) videoResetCount++;
                }
            }

            return new StabilityEventDiagnostics(true, wheaCount, videoResetCount, sinceUtc, capturedAt,
                IsPartial: !exhausted, UnavailableReason: null);
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or SecurityException or InvalidOperationException or ArgumentException or IOException)
        {
            return Unavailable(sinceUtc, capturedAt, ex.GetType().Name);
        }
    }

    private static StabilityEventDiagnostics Unavailable(DateTimeOffset sinceUtc, DateTimeOffset capturedAt, string reason) =>
        new(false, 0, 0, sinceUtc, capturedAt, false, reason);
}
