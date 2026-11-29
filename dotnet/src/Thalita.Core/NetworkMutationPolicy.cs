namespace Thalita.Core;

/// <summary>Fail-closed policy for network configuration writes. Read-only diagnostics remain available.</summary>
public static class NetworkMutationPolicy
{
    private static readonly HashSet<string> BlockedCatalogIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "NET-01", "NET-02", "NET-03", "NET-05", "NET-06", "NET-07"
    };

    private static readonly HashSet<string> BlockedLegacyRepairIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "L01", "L02"
    };

    public const string BlockMessage = "Ajustes de configuração de rede estão desativados por política de segurança; diagnóstico somente leitura permanece disponível.";

    public static bool IsCatalogMutationBlocked(string? id) =>
        !string.IsNullOrWhiteSpace(id) && BlockedCatalogIds.Contains(id);

    public static bool IsLegacyRepairBlocked(string? id) =>
        !string.IsNullOrWhiteSpace(id) && BlockedLegacyRepairIds.Contains(id);
}
