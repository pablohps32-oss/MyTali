using System.Security;

namespace Thalita.WindowsIntegration;

/// <summary>
/// Keeps one protected registry value from aborting the full hardware inventory.
/// Denied values are represented as unavailable; unrelated failures still surface.
/// </summary>
public static class RegistryAccessGuard
{
    public static int? ReadDword(Func<int?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        try { return read(); }
        catch (UnauthorizedAccessException) { return null; }
        catch (SecurityException) { return null; }
    }

    public static string? ReadString(Func<string?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        try { return read(); }
        catch (UnauthorizedAccessException) { return null; }
        catch (SecurityException) { return null; }
    }
}
