namespace Thalita.Core;

public enum UsageMode { Trabalho, Competitivo, Restauracao }

/// <summary>Maps user-facing modes to legacy Broker protocol values without changing that protocol.</summary>
public static class UsageModePolicy
{
    public static UsageMode Parse(string? label) => label?.Trim() switch
    {
        "Competitivo" => UsageMode.Competitivo,
        "Restauração" or "Restauracao" => UsageMode.Restauracao,
        _ => UsageMode.Trabalho
    };

    public static string ToLabel(UsageMode mode) => mode switch
    {
        UsageMode.Competitivo => "Competitivo",
        UsageMode.Restauracao => "Restauração",
        _ => "Trabalho"
    };

    public static string ToLegacyBrokerProfile(UsageMode mode) =>
        mode == UsageMode.Competitivo ? "Competitivo" : "Essencial";

    public static bool AllowsBrokerCommand(UsageMode mode, bool isReversal) =>
        mode != UsageMode.Restauracao || isReversal;
}
