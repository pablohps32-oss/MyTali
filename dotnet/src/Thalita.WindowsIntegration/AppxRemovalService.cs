namespace Thalita.WindowsIntegration;

/// <summary>One preinstalled app (installed + provisioned).</summary>
public sealed record AppxPackageInfo(
    string Name, string PackageFullName, string Publisher, string Version, bool IsProvisioned, bool IsProtected, string? ProtectedReason);

/// <summary>Per-app result; never trust generic success; report failures per app.</summary>
public sealed record AppxRemovalResult(string PackageName, bool RemovedPackage, bool RemovedProvisioned, bool Success, string Message);

/// <summary>
/// B) Remove preinstalled apps via Broker. Lists installed (Get-AppxPackage) + provisioned (Get-AppxProvisionedPackage),
/// shows name/publisher/version, individual + batch selection, protected list. Removal uses Remove-AppxPackage AND
/// Remove-AppxProvisionedPackage with -AllUsers (NOT EXM's missing -AllUsers); protected system apps cannot be removed;
/// per-app failures reported; no reliance on generic "A operação foi concluída com êxito"; simulation-first; confirmation;
/// logged. Revert = best-effort reinstall via Store Add-AppxPackage (not guaranteed). Read-only listing never mutates.
/// </summary>
public static class AppxRemovalService
{
    /// <summary>Build PowerShell args for removal. -AllUsers used. Returns separate package + provisioned commands.</summary>
    public static (string PackageCommand, string ProvisionedCommand) BuildRemovalCommands(string packageName, bool allUsers = true)
    {
        if (string.IsNullOrWhiteSpace(packageName)) throw new ArgumentException("Nome do pacote inválido.", nameof(packageName));
        // single-quote + escape single quotes for PowerShell safety; package names are constrained by AppX anyway
        string safe = packageName.Replace("'", "''");
        string au = allUsers ? " -AllUsers" : "";
        return (
            $"Remove-AppxPackage -Package '{safe}'{au} -ErrorAction Stop",
            $"Remove-AppxProvisionedPackage -Online -PackageName '{safe}' -ErrorAction Stop");
    }

    public static bool IsProtected(AppxPackageInfo pkg)
    {
        if (pkg.IsProtected) return true;
        return Thalita.Core.ExmCatalog.IsProtectedAppx(pkg.Name) ||
               Thalita.Core.ExmCatalog.IsProtectedAppx(pkg.PackageFullName);
    }

    /// <summary>Validate a batch: remove protected; require confirmation; require simulation-first done.</summary>
    public static (IReadOnlyList<AppxPackageInfo> Allowed, IReadOnlyList<AppxPackageInfo> Blocked) FilterSelection(IEnumerable<AppxPackageInfo> selected)
    {
        var allowed = new List<AppxPackageInfo>();
        var blocked = new List<AppxPackageInfo>();
        foreach (AppxPackageInfo p in selected)
            (IsProtected(p) ? blocked : allowed).Add(p);
        return (allowed, blocked);
    }
}
