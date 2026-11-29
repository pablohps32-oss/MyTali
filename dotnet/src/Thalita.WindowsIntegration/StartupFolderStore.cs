using System.Security.Cryptography;
using System.Text.Json;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

public interface IStartupFolderStore
{
    IReadOnlyList<StartupEntry> ReadEntries();
    StartupChangeResult SetEnabled(StartupEntry selectedEntry, bool enabled);
}

/// <summary>
/// Lists current-user and all-users Startup folders. Only current-user regular files can be
/// changed; they are moved to a sibling backup folder and restored only after a hash check.
/// </summary>
public sealed class StartupFolderStore : IStartupFolderStore
{
    private const int MaximumEntriesPerFolder = 500;
    private const string ManifestFileName = "entry.json";
    private static readonly string[] ManageableExtensions = [".lnk", ".url", ".exe", ".bat", ".cmd", ".ps1", ".vbs", ".js"];
    private static readonly object MutationLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _userStartupRoot;
    private readonly string _commonStartupRoot;
    private readonly string _backupRoot;

    public StartupFolderStore() : this(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Start Menu", "Programs", "My Tali Startup Backup")) { }

    public StartupFolderStore(string userStartupRoot, string commonStartupRoot, string backupRoot)
    {
        _userStartupRoot = NormalizeDirectory(userStartupRoot);
        _commonStartupRoot = NormalizeDirectory(commonStartupRoot);
        _backupRoot = NormalizeDirectory(backupRoot);
    }

    public IReadOnlyList<StartupEntry> ReadEntries()
    {
        var entries = new List<StartupEntry>();
        ReadActiveFolder(_userStartupRoot, isCurrentUser: true, entries);
        ReadActiveFolder(_commonStartupRoot, isCurrentUser: false, entries);
        ReadBackups(entries);
        return entries.OrderByDescending(entry => entry.Enabled)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public StartupChangeResult SetEnabled(StartupEntry selectedEntry, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(selectedEntry);
        if (selectedEntry.SourceType != StartupEntry.UserStartupFolderSource || !selectedEntry.CanManage ||
            selectedEntry.CriticalProtected || string.IsNullOrWhiteSpace(selectedEntry.FilePath) ||
            string.IsNullOrWhiteSpace(selectedEntry.ContentSha256))
            return new(false, "Este item da pasta de inicialização não pode ser alterado com segurança.");
        if (enabled == selectedEntry.Enabled)
            return new(false, "O estado deste item mudou. Atualize a lista antes de tentar novamente.");

        string originalPath;
        try { originalPath = Path.GetFullPath(selectedEntry.FilePath); }
        catch { return new(false, "O caminho deste item não é válido."); }
        if (!IsUnderRoot(originalPath, _userStartupRoot) ||
            !string.Equals(Path.GetFileName(originalPath), selectedEntry.Name, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(selectedEntry.Id, EntryId(originalPath), StringComparison.Ordinal))
            return new(false, "O item selecionado não corresponde à Pasta de Inicialização do usuário atual.");
        if (!ManageableExtensions.Contains(Path.GetExtension(originalPath), StringComparer.OrdinalIgnoreCase))
            return new(false, "O tipo deste arquivo não é compatível com alteração segura pelo My Tali.");

        lock (MutationLock)
            return enabled ? Restore(selectedEntry, originalPath) : Disable(selectedEntry, originalPath);
    }

    private void ReadActiveFolder(string root, bool isCurrentUser, List<StartupEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
        try
        {
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return;
            foreach (string path in Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                         .OrderBy(item => item, StringComparer.OrdinalIgnoreCase).Take(MaximumEntriesPerFolder))
            {
                string fullPath;
                try { fullPath = Path.GetFullPath(path); }
                catch { continue; }
                FileAttributes attributes;
                try { attributes = File.GetAttributes(fullPath); }
                catch { continue; }
                bool regularFile = (attributes & FileAttributes.ReparsePoint) == 0;
                string? hash = regularFile ? TryHash(fullPath) : null;
                string name = Path.GetFileName(fullPath);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                bool protectedItem = IsProtected(name, fullPath);
                bool supported = isCurrentUser && regularFile && hash is not null &&
                    ManageableExtensions.Contains(Path.GetExtension(fullPath), StringComparer.OrdinalIgnoreCase);
                entries.Add(new StartupEntry(EntryId(fullPath), name, "Não identificado",
                    isCurrentUser ? "Pasta Inicializar · usuário atual" : "Pasta Inicializar · todos os usuários",
                    true, protectedItem)
                {
                    SourceType = isCurrentUser ? StartupEntry.UserStartupFolderSource : StartupEntry.CommonStartupFolderSource,
                    FilePath = fullPath,
                    ContentSha256 = hash,
                    CanManage = supported && !protectedItem
                });
            }
        }
        catch { }
    }

    private void ReadBackups(List<StartupEntry> entries)
    {
        if (!Directory.Exists(_backupRoot)) return;
        try
        {
            if ((File.GetAttributes(_backupRoot) & FileAttributes.ReparsePoint) != 0) return;
            foreach (string directory in Directory.EnumerateDirectories(_backupRoot, "*", SearchOption.TopDirectoryOnly)
                         .OrderBy(item => item, StringComparer.OrdinalIgnoreCase).Take(MaximumEntriesPerFolder))
            {
                string manifestPath = Path.Combine(directory, ManifestFileName);
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
                        !File.Exists(manifestPath) || (File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
                    {
                        entries.Add(UnverifiedBackupEntry(directory));
                        continue;
                    }

                    StartupFolderBackupManifest? manifest = JsonSerializer.Deserialize<StartupFolderBackupManifest>(
                        File.ReadAllText(manifestPath), JsonOptions);
                    if (manifest is null || !TryValidateManifest(directory, manifest, out string? originalPath, out string? backupPath))
                    {
                        entries.Add(UnverifiedBackupEntry(directory));
                        continue;
                    }

                    string? actualHash = TryHash(backupPath!);
                    bool valid = actualHash is not null && string.Equals(actualHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase);
                    string name = Path.GetFileName(originalPath!);
                    bool protectedItem = IsProtected(name, originalPath!);
                    entries.Add(new StartupEntry(EntryId(originalPath!), name, "Não identificado",
                        valid
                            ? $"Desativado pelo My Tali · {manifest.DisabledAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}"
                            : "Cópia de segurança não verificada; arquivo preservado",
                        false, protectedItem)
                    {
                        SourceType = StartupEntry.UserStartupFolderSource,
                        FilePath = originalPath,
                        ContentSha256 = manifest.Sha256,
                        CanManage = valid && !protectedItem
                    });
                }
                catch { entries.Add(UnverifiedBackupEntry(directory)); }
            }
        }
        catch { }
    }

    private StartupChangeResult Disable(StartupEntry selectedEntry, string originalPath)
    {
        if (!File.Exists(originalPath))
            return new(false, "O arquivo já não está na pasta. Atualize a lista antes de continuar.");
        try
        {
            if ((File.GetAttributes(originalPath) & FileAttributes.ReparsePoint) != 0)
                return new(false, "Links ou arquivos redirecionados não podem ser movidos com segurança.");
        }
        catch { return new(false, "O My Tali não conseguiu conferir o arquivo original."); }

        string? currentHash = TryHash(originalPath);
        if (currentHash is null || !string.Equals(currentHash, selectedEntry.ContentSha256, StringComparison.OrdinalIgnoreCase))
            return new(false, "O arquivo mudou desde que a lista foi carregada. Nenhum item foi movido; atualize a lista.");
        if (!SameVolume(originalPath, _backupRoot))
            return new(false, "A pasta de segurança fica em outro volume; o My Tali não fará uma cópia/movimentação que possa perder o arquivo.");

        string entryDirectory = Path.Combine(_backupRoot, IdHash(originalPath));
        string backupPath = Path.Combine(entryDirectory, Path.GetFileName(originalPath));
        string manifestPath = Path.Combine(entryDirectory, ManifestFileName);
        try
        {
            EnsureSafeDirectory(_userStartupRoot);
            EnsureSafeDirectory(_backupRoot);
            EnsureSafeDirectory(entryDirectory);
            if (File.Exists(backupPath) || File.Exists(manifestPath))
                return new(false, "Já existe uma cópia de reversão para este item. Ela foi preservada.");

            File.Move(originalPath, backupPath);
            string? movedHash = TryHash(backupPath);
            if (movedHash is null || !string.Equals(movedHash, currentHash, StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(originalPath)) File.Move(backupPath, originalPath);
                return new(false, "O arquivo mudou durante a movimentação. O My Tali tentou devolvê-lo ao local original.");
            }

            var manifest = new StartupFolderBackupManifest(originalPath, Path.GetFileName(originalPath), movedHash, DateTimeOffset.UtcNow);
            if (!TryWriteManifest(manifestPath, manifest))
            {
                if (!File.Exists(originalPath))
                {
                    File.Move(backupPath, originalPath);
                    TryDeleteEmptyDirectory(entryDirectory);
                    return new(false, "Não foi possível registrar a cópia. O arquivo foi devolvido ao local original.");
                }
                return new(false, "A cópia foi preservada, mas o manifesto não pôde ser gravado. Confira o item antes de tentar novamente.");
            }
            return new(true, $"“{selectedEntry.Name}” foi retirado da inicialização desta conta. O arquivo original foi guardado com SHA-256 para restauração.");
        }
        catch (IOException)
        {
            return new(false, "O arquivo não pôde ser movido. Atualize a lista e confira se ele está em uso.");
        }
        catch (UnauthorizedAccessException)
        {
            return new(false, "O Windows não permitiu mover este arquivo. Nenhuma permissão foi elevada.");
        }
    }

    private StartupChangeResult Restore(StartupEntry selectedEntry, string originalPath)
    {
        string entryDirectory = Path.Combine(_backupRoot, IdHash(originalPath));
        string manifestPath = Path.Combine(entryDirectory, ManifestFileName);
        try
        {
            EnsureSafeDirectory(_userStartupRoot);
            EnsureSafeDirectory(_backupRoot);
            EnsureSafeDirectory(entryDirectory);
            if (!File.Exists(manifestPath) || (File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
                return new(false, "A cópia de reversão não tem um manifesto confiável. O arquivo foi preservado.");
            StartupFolderBackupManifest? manifest = JsonSerializer.Deserialize<StartupFolderBackupManifest>(File.ReadAllText(manifestPath), JsonOptions);
            if (manifest is null || !TryValidateManifest(entryDirectory, manifest, out string? manifestOriginal, out string? backupPath) ||
                !string.Equals(manifestOriginal, originalPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(manifest.Sha256, selectedEntry.ContentSha256, StringComparison.OrdinalIgnoreCase))
                return new(false, "A cópia de reversão não corresponde ao item selecionado. Nenhum arquivo foi restaurado.");
            if (File.Exists(originalPath))
                return new(false, "Já existe um arquivo com este nome na pasta de inicialização. Para não sobrescrevê-lo, a restauração foi bloqueada.");
            string? backupHash = TryHash(backupPath!);
            if (backupHash is null || !string.Equals(backupHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                return new(false, "O SHA-256 da cópia não confere. O My Tali manteve o arquivo e bloqueou a restauração.");

            File.Move(backupPath!, originalPath);
            string? restoredHash = TryHash(originalPath);
            if (restoredHash is null || !string.Equals(restoredHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(backupPath!)) File.Move(originalPath, backupPath!);
                return new(false, "O arquivo restaurado não passou na conferência SHA-256. O My Tali tentou manter a cópia de segurança.");
            }
            try { File.Delete(manifestPath); } catch { }
            TryDeleteEmptyDirectory(entryDirectory);
            return new(true, $"“{selectedEntry.Name}” foi restaurado e conferido pelo SHA-256.");
        }
        catch (IOException)
        {
            return new(false, "A cópia não pôde ser restaurada. O My Tali manteve os arquivos que conseguiu preservar.");
        }
        catch (UnauthorizedAccessException)
        {
            return new(false, "O Windows não permitiu restaurar o arquivo. Nenhuma permissão foi elevada.");
        }
    }

    private bool TryValidateManifest(string directory, StartupFolderBackupManifest manifest, out string? originalPath, out string? backupPath)
    {
        originalPath = null;
        backupPath = null;
        if (string.IsNullOrWhiteSpace(manifest.OriginalPath) || string.IsNullOrWhiteSpace(manifest.FileName) ||
            string.IsNullOrWhiteSpace(manifest.Sha256) || manifest.Sha256.Length != 64 ||
            manifest.Sha256.Any(character => !Uri.IsHexDigit(character)) ||
            !string.Equals(manifest.FileName, Path.GetFileName(manifest.FileName), StringComparison.Ordinal)) return false;
        try
        {
            originalPath = Path.GetFullPath(manifest.OriginalPath);
            if (!IsUnderRoot(originalPath, _userStartupRoot) ||
                !string.Equals(Path.GetFileName(originalPath), manifest.FileName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(directory, Path.Combine(_backupRoot, IdHash(originalPath)), StringComparison.OrdinalIgnoreCase)) return false;
            backupPath = Path.Combine(directory, manifest.FileName);
            return File.Exists(backupPath) && (File.GetAttributes(backupPath) & FileAttributes.ReparsePoint) == 0;
        }
        catch { return false; }
    }

    private StartupEntry UnverifiedBackupEntry(string directory)
    {
        string name = "Cópia de inicialização não verificada";
        try { name = Path.GetFileName(directory) + " · cópia não verificada"; } catch { }
        return new StartupEntry($"StartupFolderBackup-Unverified-{GuidFromPath(directory)}", name, "Não identificado",
            "Cópia mantida · metadados ou SHA-256 não puderam ser verificados", false, true)
        {
            SourceType = StartupEntry.UserStartupFolderSource,
            CanManage = false
        };
    }

    private static bool TryWriteManifest(string path, StartupFolderBackupManifest manifest)
    {
        string tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tempPath, path);
            return true;
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            return false;
        }
    }

    private static void EnsureSafeDirectory(string path)
    {
        if (!Directory.Exists(path)) Directory.CreateDirectory(path);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Pasta redirecionada não suportada.");
    }

    private static bool SameVolume(string first, string second)
    {
        try { return string.Equals(Path.GetPathRoot(Path.GetFullPath(first)), Path.GetPathRoot(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private static string? TryHash(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch { return null; }
    }

    private static bool IsProtected(string name, string path) =>
        new[] { name, path }.Any(value => value.Contains("SecurityHealth", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("WindowsDefender", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Microsoft.WindowsSecurity", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("WinDefend", StringComparison.OrdinalIgnoreCase));

    private static string EntryId(string path) => "StartupFolder\\User\\" + IdHash(path);
    private static string IdHash(string path) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))).ToLowerInvariant();
    private static string GuidFromPath(string path) => IdHash(path)[..16];

    private static string NormalizeDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool IsUnderRoot(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return false;
        string fullPath = Path.GetFullPath(path);
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string relative = Path.GetRelativePath(fullRoot, fullPath);
        return !Path.IsPathRooted(relative) && relative != "." && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void TryDeleteEmptyDirectory(string path)
    {
        try { if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path); } catch { }
    }

    private sealed record StartupFolderBackupManifest(string OriginalPath, string FileName, string Sha256, DateTimeOffset DisabledAtUtc);
}

internal sealed class EmptyStartupFolderStore : IStartupFolderStore
{
    public static EmptyStartupFolderStore Instance { get; } = new();
    public IReadOnlyList<StartupEntry> ReadEntries() => Array.Empty<StartupEntry>();
    public StartupChangeResult SetEnabled(StartupEntry selectedEntry, bool enabled) => new(false, "A pasta de inicialização não está disponível nesta instância.");
}
