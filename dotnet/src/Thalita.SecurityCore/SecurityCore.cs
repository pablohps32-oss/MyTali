using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Thalita.Core;

namespace Thalita.SecurityCore;

public sealed record JournalLineRecord(
    int Seq,
    string Type,
    string Prev,
    string Hash,
    string? Op,
    string? Kind,
    string? Tweak,
    string? Desc,
    string? Path,
    string? Name,
    RegistryBeforeState? Before,
    string? NewValue,
    string? ValueKind,
    int? Schema,
    string? Session,
    string? Computer,
    string? MachineGuid,
    string? Sid,
    string? Profile,
    string? ManifestPath
);

public sealed record RegistryBeforeState(
    bool Exists,
    string? Value,
    string? Kind
);

public enum RegistryRollbackDecision
{
    AlreadyRestored,
    RestorePreviousValue,
    Conflict
}

public sealed record JournalVerificationResult(
    bool Valid,
    int? Schema,
    string? SessionId,
    string? ComputerName,
    string? Profile,
    int TotalLines,
    int IntentsCount,
    int DoneCount,
    IReadOnlyList<JournalLineRecord> OrphanIntents,
    string? LastHash,
    string? ErrorMessage
);

public sealed record QuarantineManifestEntry(
    string State,
    string Src,
    string Dst,
    long Size,
    string Sha256
);

public sealed record QuarantineFileSummary(
    string ItemId,
    string SessionId,
    string FileName,
    string OriginalPath,
    long Size,
    string Sha256,
    bool IntegrityVerified,
    string Status
);

public static class SysRootAclGuard
{
    public static void InitializeSysRoot(string sysRoot)
    {
        string root = Path.GetFullPath(sysRoot);
        Directory.CreateDirectory(root);
        string sessions = Path.Combine(root, "sessions");
        string quarantine = Path.Combine(root, "quarantine");
        string backups = Path.Combine(root, "driver-backups");
        string legacy = Path.Combine(root, "legacy-journals");
        foreach (string directory in new[] { sessions, quarantine, backups, legacy })
            Directory.CreateDirectory(directory);

        if (!OperatingSystem.IsWindows()) return;

        if (new[] { root, sessions, quarantine, backups, legacy }.Any(IsReparsePoint))
            throw new UnauthorizedAccessException("A raiz protegida do Broker contém redirecionamento por link.");

        var sysSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        foreach (string directory in new[] { root, sessions, quarantine, backups, legacy })
            SecureDirectory(directory, sysSid, adminSid);

        // Journals/audit manifests may predate this ACL policy. Secure them on every
        // Broker initialization; do not rewrite or delete their contents.
        foreach (string file in Directory.EnumerateFiles(sessions, "*.jsonl", SearchOption.TopDirectoryOnly))
            SecureFile(file, sysSid, adminSid);
        foreach (string sessionDirectory in Directory.EnumerateDirectories(quarantine, "*", SearchOption.TopDirectoryOnly))
        {
            if (IsReparsePoint(sessionDirectory))
                throw new UnauthorizedAccessException("A quarentena contém um diretório redirecionado por link.");
            SecureDirectory(sessionDirectory, sysSid, adminSid);
            foreach (string childDirectory in Directory.EnumerateDirectories(sessionDirectory, "*", SearchOption.TopDirectoryOnly))
            {
                if (IsReparsePoint(childDirectory))
                    throw new UnauthorizedAccessException("A quarentena contém um subdiretório redirecionado por link.");
                SecureDirectory(childDirectory, sysSid, adminSid);
            }
            string manifest = Path.Combine(sessionDirectory, "manifest.jsonl");
            if (File.Exists(manifest)) SecureFile(manifest, sysSid, adminSid);
        }
        foreach (string file in Directory.EnumerateFiles(legacy, "*.jsonl", SearchOption.TopDirectoryOnly))
            SecureFile(file, sysSid, adminSid, readOnly: true);
    }

    public static DirectorySecurity CreateProtectedDirectorySecurity(SecurityIdentifier systemSid, SecurityIdentifier administratorsSid)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(administratorsSid);
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(administratorsSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    public static void SecureExistingKeyFile(string keyPath)
    {
        if (!OperatingSystem.IsWindows()) return;
        SecureFile(keyPath,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
    }

    private static void SecureDirectory(string path, SecurityIdentifier systemSid, SecurityIdentifier administratorsSid)
    {
        var info = new DirectoryInfo(path);
        DirectorySecurity security = info.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            security.RemoveAccessRuleAll(rule);
        security.SetOwner(administratorsSid);
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(administratorsSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);

        DirectorySecurity verified = info.GetAccessControl();
        SecurityIdentifier? owner = verified.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner != administratorsSid && owner != systemSid || !verified.AreAccessRulesProtected)
            throw new UnauthorizedAccessException($"A ACL da pasta protegida não pôde ser confirmada: {path}");
        foreach (FileSystemAccessRule rule in verified.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (rule.AccessControlType != AccessControlType.Allow || sid != systemSid && sid != administratorsSid ||
                (rule.FileSystemRights & FileSystemRights.FullControl) != FileSystemRights.FullControl)
                throw new UnauthorizedAccessException($"A pasta protegida contém uma regra de acesso inesperada: {path}");
        }
    }

    private static void SecureFile(string path, SecurityIdentifier systemSid, SecurityIdentifier administratorsSid, bool readOnly = false)
    {
        var info = new FileInfo(path);
        FileSecurity security = info.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            security.RemoveAccessRuleAll(rule);
        security.SetOwner(administratorsSid);
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(administratorsSid, FileSystemRights.FullControl, AccessControlType.Allow));
        info.SetAccessControl(security);
        FileSecurity verified = info.GetAccessControl();
        SecurityIdentifier? owner = verified.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner != administratorsSid && owner != systemSid || !verified.AreAccessRulesProtected)
            throw new UnauthorizedAccessException($"A ACL do arquivo protegido não pôde ser confirmada: {path}");
        foreach (FileSystemAccessRule rule in verified.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (rule.AccessControlType != AccessControlType.Allow || sid != systemSid && sid != administratorsSid ||
                (rule.FileSystemRights & FileSystemRights.FullControl) != FileSystemRights.FullControl)
                throw new UnauthorizedAccessException($"O arquivo protegido contém uma regra de acesso inesperada: {path}");
        }
        if (readOnly) File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }
}

public sealed record LegacyJournalMigrationResult(int Copied, int Skipped, bool HadLegacyData, string? Error);

/// <summary>Copies prior per-user journals for inspection only; never authenticates, mutates, or removes the originals.</summary>
public static class LegacyJournalMigration
{
    private const long MaximumFileBytes = 16L * 1024 * 1024;
    private const long MaximumTotalBytes = 128L * 1024 * 1024;
    private const string MarkerName = "migration-v1.complete";
    private static readonly object Gate = new();

    public static LegacyJournalMigrationResult CopyReadOnly(string legacySessionsDirectory, string destinationDirectory)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(destinationDirectory);
                string marker = Path.Combine(destinationDirectory, MarkerName);
                if (File.Exists(marker)) return new(0, 0, false, null);

                int copied = 0;
                int skipped = 0;
                long totalBytes = 0;
                bool hadLegacy = Directory.Exists(legacySessionsDirectory);
                if (!hadLegacy) return new(0, 0, false, null);
                if (hadLegacy && IsReparsePoint(legacySessionsDirectory))
                {
                    return new(0, 1, true, "A pasta legada é um redirecionamento por link; a cópia foi recusada.");
                }
                else
                {
                    foreach (string source in Directory.EnumerateFiles(legacySessionsDirectory, "*.jsonl", SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileName(source);
                        if (IsReparsePoint(source) || name.Length is < 7 or > 101 ||
                            !name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ||
                            !name[..^6].All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'))
                        {
                            skipped++;
                            continue;
                        }

                        var sourceInfo = new FileInfo(source);
                        long length = sourceInfo.Length;
                        if (length < 0 || length > MaximumFileBytes || totalBytes + length > MaximumTotalBytes)
                        {
                            skipped++;
                            continue;
                        }

                        string destination = Path.Combine(destinationDirectory, name);
                        string temporary = destination + ".copying";
                        try
                        {
                            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            {
                                input.CopyTo(output);
                                output.Flush(flushToDisk: true);
                                if (input.Length != length || output.Length != length)
                                    throw new IOException("O diário mudou durante a cópia de preservação.");
                            }
                            File.Move(temporary, destination, overwrite: false);
                            File.SetAttributes(destination, File.GetAttributes(destination) | FileAttributes.ReadOnly);
                            totalBytes += length;
                            copied++;
                        }
                        catch (IOException) when (File.Exists(destination))
                        {
                            skipped++;
                        }
                        finally
                        {
                            if (File.Exists(temporary)) File.Delete(temporary);
                        }
                    }
                }

                string noticePath = Path.Combine(destinationDirectory, "AVISO-LEGADO.txt");
                string notice = "Diários legados copiados para preservação somente leitura. Eles NÃO foram autenticados pela chave HMAC atual e NÃO podem autorizar reversões. Os originais em LocalAppData foram preservados.\r\n";
                if (!File.Exists(noticePath))
                {
                    using var noticeStream = new FileStream(noticePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    byte[] noticeBytes = new UTF8Encoding(false).GetBytes(notice);
                    noticeStream.Write(noticeBytes);
                    noticeStream.Flush(flushToDisk: true);
                }
                using (var markerStream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(markerStream, new UTF8Encoding(false)))
                    writer.Write($"copied={copied};skipped={skipped};hadLegacy={hadLegacy};utc={DateTimeOffset.UtcNow:O}");
                File.SetAttributes(Path.Combine(destinationDirectory, "AVISO-LEGADO.txt"), FileAttributes.ReadOnly);
                File.SetAttributes(marker, FileAttributes.ReadOnly);
                return new(copied, skipped, hadLegacy, null);
            }
            catch (Exception ex)
            {
                return new(0, 0, Directory.Exists(legacySessionsDirectory), ex.GetType().Name);
            }
        }
    }

    public static bool ContainsReadOnlyCopy(string destinationDirectory, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || !sessionId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')) return false;
        string path = Path.Combine(destinationDirectory, sessionId + ".jsonl");
        return File.Exists(path) && !IsReparsePoint(path) &&
            (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }
}

public static class DpapiKeyStore
{
    public static byte[] LoadOrCreateKey(string sysRoot)
    {
        SysRootAclGuard.InitializeSysRoot(sysRoot);
        string keyPath = Path.Combine(sysRoot, "journal.key");
        if (OperatingSystem.IsWindows() && File.Exists(keyPath))
            SysRootAclGuard.SecureExistingKeyFile(keyPath);

        string localRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localRoot))
            _ = LegacyJournalMigration.CopyReadOnly(
                Path.Combine(localRoot, "ProjectThalita", "sessions"),
                Path.Combine(sysRoot, "legacy-journals"));

        if (File.Exists(keyPath))
        {
            byte[] protectedBytes = File.ReadAllBytes(keyPath);
            if (!OperatingSystem.IsWindows())
                return protectedBytes;
            return ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.LocalMachine);
        }

        byte[] raw = RandomNumberGenerator.GetBytes(32);
        byte[] toWrite = OperatingSystem.IsWindows()
            ? ProtectedData.Protect(raw, null, DataProtectionScope.LocalMachine)
            : raw;

        using (var output = new FileStream(keyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            output.Write(toWrite);
            output.Flush(flushToDisk: true);
        }
        if (OperatingSystem.IsWindows())
            SysRootAclGuard.SecureExistingKeyFile(keyPath);
        return raw;
    }
}

public sealed class HmacJournalWriter : IDisposable
{
    private readonly byte[]? _key;
    private readonly FileStream _stream;
    private readonly int _schema;
    private string _lastHash;
    private int _seq;

    public string JournalPath { get; }
    public string SessionId { get; }
    public int Schema => _schema;
    public string LastHash => _lastHash;

    public HmacJournalWriter(string journalPath, string sessionId, byte[]? key, int schema = 3, int initialSeq = 0, string initialPrevHash = "")
    {
        if (schema is not (2 or 3))
            throw new ArgumentOutOfRangeException(nameof(schema), $"Schema não suportado: {schema}");
        if (schema >= 3 && (key is null || key.Length == 0))
            throw new InvalidOperationException("Chave DPAPI/HMAC obrigatória para schema >= 3.");

        JournalPath = journalPath;
        SessionId = sessionId;
        _key = key;
        _schema = schema;
        _seq = initialSeq;
        _lastHash = initialPrevHash;

        string? dir = Path.GetDirectoryName(journalPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _stream = new FileStream(
            journalPath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            options: FileOptions.WriteThrough);
    }

    public string AppendHeader(string profile, string computer, string? machineGuid, string? sid, string user, string osBuild, string version = "3.0.0")
    {
        return AppendRaw(new Dictionary<string, object?>
        {
            ["type"] = "header",
            ["schema"] = _schema,
            ["tool"] = "ProjectThalita",
            ["version"] = version,
            ["session"] = SessionId,
            ["computer"] = LogSanitizer.Sanitize(computer, maximumLength: 128),
            ["machineGuid"] = LogSanitizer.Sanitize(machineGuid, maximumLength: 128),
            ["sid"] = LogSanitizer.Sanitize(sid, maximumLength: 128),
            ["user"] = LogSanitizer.Sanitize(user, maximumLength: 128),
            ["osBuild"] = osBuild,
            ["profile"] = profile
        });
    }

    public string AppendRaw(Dictionary<string, object?> payload)
    {
        _seq++;
        foreach (string field in new[] { "desc", "detail", "message", "reason", "warning" })
            if (payload.TryGetValue(field, out object? value) && value is string text)
                payload[field] = LogSanitizer.Sanitize(text, maximumLength: 1024);
        payload["seq"] = _seq;
        payload["ts"] = DateTimeOffset.UtcNow.ToString("O");
        payload["prev"] = _lastHash;

        string json = JsonSerializer.Serialize(payload);
        string hash = ComputeLineHash(_schema, _lastHash + json, _key);
        byte[] bytes = new UTF8Encoding(false).GetBytes($"{json}\t{hash}\r\n");

        _stream.Write(bytes, 0, bytes.Length);
        _stream.Flush(flushToDisk: true);
        _lastHash = hash;
        return hash;
    }

    public static string ComputeLineHash(int schema, string input, byte[]? key)
    {
        byte[] data = Encoding.UTF8.GetBytes(input);
        if (schema >= 3)
        {
            if (key is null || key.Length == 0)
                throw new InvalidOperationException("Chave DPAPI obrigatória para verificar/gravar schema 3.");
            using var hmac = new HMACSHA256(key);
            return Convert.ToHexString(hmac.ComputeHash(data)).ToLowerInvariant();
        }
        return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }

    public void Dispose() => _stream.Dispose();
}

public static class JournalVerifier
{
    public static JournalVerificationResult VerifyFile(string path, byte[]? key, bool skipMacWhenKeyUnavailable = false)
    {
        if (!File.Exists(path))
            return new JournalVerificationResult(false, null, null, null, null, 0, 0, 0, Array.Empty<JournalLineRecord>(), null, $"Diário não encontrado: {path}");

        return VerifyContent(File.ReadAllText(path, Encoding.UTF8), key, skipMacWhenKeyUnavailable);
    }

    public static JournalVerificationResult VerifyContent(string content, byte[]? key, bool skipMacWhenKeyUnavailable = false)
    {
        string[] lines = content
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToArray();

        if (lines.Length == 0)
            return new JournalVerificationResult(false, null, null, null, null, 0, 0, 0, Array.Empty<JournalLineRecord>(), null, "Diário vazio.");

        int firstTab = lines[0].LastIndexOf('\t');
        if (firstTab < 1)
            return new JournalVerificationResult(false, null, null, null, null, 0, 0, 0, Array.Empty<JournalLineRecord>(), null, "Cabeçalho sem delimitador TAB.");

        int schema;
        string? sessionId = null;
        string? computer = null;
        string? profile = null;
        try
        {
            using var hdrDoc = JsonDocument.Parse(lines[0][..firstTab]);
            schema = hdrDoc.RootElement.TryGetProperty("schema", out var scEl) ? scEl.GetInt32() : 0;
            sessionId = hdrDoc.RootElement.TryGetProperty("session", out var sEl) ? sEl.GetString() : null;
            computer = hdrDoc.RootElement.TryGetProperty("computer", out var cEl) ? cEl.GetString() : null;
            profile = hdrDoc.RootElement.TryGetProperty("profile", out var pEl) ? pEl.GetString() : null;
        }
        catch (Exception ex)
        {
            return new JournalVerificationResult(false, null, null, null, null, 0, 0, 0, Array.Empty<JournalLineRecord>(), null, $"Cabeçalho JSON inválido: {ex.Message}");
        }

        if (schema is not (2 or 3))
            return new JournalVerificationResult(false, schema, sessionId, computer, profile, 0, 0, 0, Array.Empty<JournalLineRecord>(), null, $"Schema incompatível: {schema}");

        string prev = string.Empty;
        var parsed = new List<JournalLineRecord>(lines.Length);
        var intents = new Dictionary<string, JournalLineRecord>(StringComparer.OrdinalIgnoreCase);
        var doneOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            int tab = line.LastIndexOf('\t');
            if (tab < 1)
                return new JournalVerificationResult(false, schema, sessionId, computer, profile, i, intents.Count, doneOps.Count, Array.Empty<JournalLineRecord>(), prev, $"Linha {i + 1} sem hash.");

            string json = line[..tab];
            string hash = line[(tab + 1)..].Trim();

            if (schema == 2 || (key is { Length: > 0 }))
            {
                string expected = HmacJournalWriter.ComputeLineHash(schema, prev + json, key);
                if (!string.Equals(expected, hash, StringComparison.OrdinalIgnoreCase))
                    return new JournalVerificationResult(false, schema, sessionId, computer, profile, i, intents.Count, doneOps.Count, Array.Empty<JournalLineRecord>(), prev, $"Hash/MAC divergente na linha {i + 1}.");
            }
            else if (!skipMacWhenKeyUnavailable)
            {
                return new JournalVerificationResult(false, schema, sessionId, computer, profile, i, intents.Count, doneOps.Count, Array.Empty<JournalLineRecord>(), prev, "Chave DPAPI ausente para validar schema 3.");
            }

            try
            {
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                string linePrev = r.TryGetProperty("prev", out var pv) ? pv.GetString() ?? "" : "";
                if (!string.Equals(linePrev, prev, StringComparison.OrdinalIgnoreCase))
                    return new JournalVerificationResult(false, schema, sessionId, computer, profile, i, intents.Count, doneOps.Count, Array.Empty<JournalLineRecord>(), prev, $"Encadeamento 'prev' quebrado na linha {i + 1}.");

                int seq = r.TryGetProperty("seq", out var sq) ? sq.GetInt32() : (i + 1);
                string type = r.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "";
                string? op = r.TryGetProperty("op", out var opEl) ? opEl.GetString() : null;
                string? kind = r.TryGetProperty("kind", out var kdEl) ? kdEl.GetString() : null;
                string? tweak = r.TryGetProperty("tweak", out var twEl) ? twEl.GetString() : null;
                string? desc = r.TryGetProperty("desc", out var dsEl) ? dsEl.GetString() : null;
                string? regPath = r.TryGetProperty("path", out var paEl) ? paEl.GetString() : null;
                string? regName = r.TryGetProperty("name", out var nmEl) ? nmEl.GetString() : null;
                string? newVal = r.TryGetProperty("newValue", out var nvEl) ? nvEl.ToString() : null;
                string? valKind = r.TryGetProperty("valueKind", out var vkEl) ? vkEl.GetString() : null;
                string? manifest = r.TryGetProperty("manifest", out var mfEl) ? mfEl.GetString() : null;

                RegistryBeforeState? before = null;
                if (r.TryGetProperty("before", out var bfEl) && bfEl.ValueKind == JsonValueKind.Object)
                {
                    bool ex = bfEl.TryGetProperty("exists", out var exEl) && exEl.GetBoolean();
                    string? bv = bfEl.TryGetProperty("value", out var bvEl) ? bvEl.ToString() : null;
                    string? bk = bfEl.TryGetProperty("kind", out var bkEl) ? bkEl.GetString() : null;
                    before = new RegistryBeforeState(ex, bv, bk);
                }

                var rec = new JournalLineRecord(seq, type, linePrev, hash, op, kind, tweak, desc, regPath, regName, before, newVal, valKind, schema, sessionId, computer, null, null, profile, manifest);
                parsed.Add(rec);

                if (type == "intent" && !string.IsNullOrEmpty(op))
                    intents[op] = rec;
                else if (type == "done" && !string.IsNullOrEmpty(op))
                    doneOps.Add(op);
            }
            catch (Exception ex)
            {
                return new JournalVerificationResult(false, schema, sessionId, computer, profile, i, intents.Count, doneOps.Count, Array.Empty<JournalLineRecord>(), prev, $"JSON inválido na linha {i + 1}: {ex.Message}");
            }

            prev = hash;
        }

        var orphans = intents
            .Where(kv => !doneOps.Contains(kv.Key))
            .Select(kv => kv.Value)
            .ToList();

        return new JournalVerificationResult(true, schema, sessionId, computer, profile, parsed.Count, intents.Count, doneOps.Count, orphans, prev, null);
    }
}

public sealed class WalQuarantineManager
{
    private static readonly Regex WindowsTempRx = new(@"^[A-Za-z]:\\Windows\\Temp(\\|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UserTempRx = new(@"^[A-Za-z]:\\Users\\[^\\]+\\AppData\\Local\\Temp(\\|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WerRx = new(@"^[A-Za-z]:\\Users\\[^\\]+\\AppData\\Local\\Microsoft\\Windows\\WER(\\|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly string _sysRoot;
    private readonly string? _sandboxAllowedRoot;

    public WalQuarantineManager(string sysRoot, string? sandboxAllowedRoot = null)
    {
        _sysRoot = sysRoot;
        _sandboxAllowedRoot = sandboxAllowedRoot;
    }

    public bool IsAllowedSourcePath(string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath)) return false;
        if (candidatePath.Contains("..", StringComparison.Ordinal)) return false;

        string normalized = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrEmpty(_sandboxAllowedRoot))
        {
            string sbNorm = Path.GetFullPath(_sandboxAllowedRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (normalized.Equals(sbNorm, StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(sbNorm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return !IsReparsePoint(normalized);
            }
        }

        bool rxMatch = WindowsTempRx.IsMatch(normalized) || UserTempRx.IsMatch(normalized) || WerRx.IsMatch(normalized);
        return rxMatch && !IsReparsePoint(normalized);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            string current = Path.GetFullPath(path);
            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    var attr = File.GetAttributes(current);
                    if ((attr & FileAttributes.ReparsePoint) != 0) return true;
                }
                string? parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || parent.Equals(current, StringComparison.OrdinalIgnoreCase)) break;
                current = parent;
            }
        }
        catch { return true; }
        return false;
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task<(int MovedCount, int SkippedCount, string ManifestPath)> QuarantineFilesAsync(
        string sessionId,
        string categoryName,
        string sourceDirectory,
        IEnumerable<string> filePaths,
        CancellationToken ct = default,
        Func<string, CancellationToken, Task>? beforeFirstMove = null)
    {
        if (!IsSafeSegment(sessionId))
            throw new ArgumentException("Identificador da sessão inválido para quarentena.", nameof(sessionId));
        if (string.IsNullOrWhiteSpace(categoryName) || categoryName.Length > 96)
            throw new ArgumentException("Categoria inválida para quarentena.", nameof(categoryName));
        if (!IsAllowedSourcePath(sourceDirectory))
            throw new UnauthorizedAccessException($"Diretório fora da lista permitida para quarentena: {sourceDirectory}");

        string safeCat = Regex.Replace(categoryName, @"[^A-Za-z0-9_-]", "_");
        if (!IsSafeSegment(safeCat))
            throw new ArgumentException("Categoria inválida para quarentena.", nameof(categoryName));

        string quarantineRoot = GetQuarantineRoot();
        string qDir = Path.Combine(quarantineRoot, sessionId, safeCat);
        string filesDir = Path.Combine(qDir, "files");
        if (IsReparsePoint(_sysRoot) || IsReparsePoint(quarantineRoot) || IsReparsePoint(qDir) || IsReparsePoint(filesDir))
            throw new UnauthorizedAccessException("A raiz ou o destino da quarentena contém um ponto de redirecionamento.");
        Directory.CreateDirectory(filesDir);
        if (IsReparsePoint(quarantineRoot) || IsReparsePoint(qDir) || IsReparsePoint(filesDir))
            throw new UnauthorizedAccessException("O destino da quarentena mudou durante a preparação.");
        string manifestPath = Path.Combine(qDir, "manifest.jsonl");

        string fullSourceRoot = Path.GetFullPath(sourceDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        int moved = 0;
        int skipped = 0;
        int seq = 0;
        bool journalPrepared = beforeFirstMove is null;

        await using var mfStream = new FileStream(manifestPath, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
        var utf8NoBom = new UTF8Encoding(false);

        foreach (string rawPath in filePaths)
        {
            ct.ThrowIfCancellationRequested();
            string fullSrc;
            FileInfo fi;
            string sha;
            try
            {
                fullSrc = Path.GetFullPath(rawPath);
                if (!fullSrc.StartsWith(fullSourceRoot, StringComparison.OrdinalIgnoreCase) || IsReparsePoint(fullSrc) || !File.Exists(fullSrc))
                {
                    skipped++;
                    continue;
                }

                fi = new FileInfo(fullSrc);
                sha = await ComputeFileSha256Async(fullSrc, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                skipped++;
                continue;
            }

            ct.ThrowIfCancellationRequested();
            if (!IsAllowedSourcePath(fullSrc) || !File.Exists(fullSrc) || IsReparsePoint(fullSrc))
            {
                skipped++;
                continue;
            }

            seq++;
            string dst = Path.Combine(filesDir, $"{seq:D6}_{Guid.NewGuid():N}_{fi.Name}");

            // Persist the recovery record before journaling or moving the source file.
            var pendingEntry = new QuarantineManifestEntry("pending", fullSrc, dst, fi.Length, sha);
            byte[] pendingBytes = utf8NoBom.GetBytes(JsonSerializer.Serialize(pendingEntry) + "\r\n");
            await mfStream.WriteAsync(pendingBytes, ct);
            mfStream.Flush(flushToDisk: true);

            // The Broker writes its authenticated session intent at this boundary, before any mutation.
            if (!journalPrepared)
            {
                await beforeFirstMove!(manifestPath, ct);
                journalPrepared = true;
            }

            try
            {
                if (!IsAllowedSourcePath(fullSrc) || IsReparsePoint(fullSrc))
                    throw new UnauthorizedAccessException("O arquivo de origem mudou de local ou passou a ser um ponto de redirecionamento.");

                File.Move(fullSrc, dst, overwrite: false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                skipped++;
                continue;
            }

            var committedEntry = pendingEntry with { State = "committed" };
            byte[] commitBytes = utf8NoBom.GetBytes(JsonSerializer.Serialize(committedEntry) + "\r\n");
            await mfStream.WriteAsync(commitBytes, ct);
            mfStream.Flush(flushToDisk: true);
            moved++;
        }

        return (moved, skipped, manifestPath);
    }

    public async Task<IReadOnlyList<QuarantineFileSummary>> GetInventoryAsync(CancellationToken ct = default)
    {
        string root = GetQuarantineRoot();
        if (!Directory.Exists(root) || IsReparsePoint(root)) return Array.Empty<QuarantineFileSummary>();

        var results = new List<QuarantineFileSummary>();
        foreach (string sessionDirectory in Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            if (IsReparsePoint(sessionDirectory)) continue;
            string sessionId = Path.GetFileName(sessionDirectory);
            if (!IsSafeSegment(sessionId)) continue;

            foreach (string categoryDirectory in Directory.EnumerateDirectories(sessionDirectory, "*", SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                if (IsReparsePoint(categoryDirectory)) continue;
                string manifestPath = Path.Combine(categoryDirectory, "manifest.jsonl");
                if (!File.Exists(manifestPath) || IsReparsePoint(manifestPath)) continue;

                Dictionary<string, QuarantineManifestEntry> latest = await ReadLatestEntriesAsync(manifestPath, ct);
                string filesDirectory = Path.Combine(categoryDirectory, "files");
                foreach (var entry in latest.Values)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!IsValidEntryLocation(entry, root, filesDirectory) || !File.Exists(entry.Dst) || IsReparsePoint(entry.Dst))
                        continue;

                    string relativeManifest = Path.GetRelativePath(root, manifestPath);
                    string relativeDestination = Path.GetRelativePath(root, entry.Dst);
                    string itemId = ComputeQuarantineItemId(sessionId, relativeManifest, relativeDestination, entry.Sha256);
                    bool purgePending = string.Equals(entry.State, "purge_pending", StringComparison.OrdinalIgnoreCase);
                    bool committedState = string.Equals(entry.State, "committed", StringComparison.OrdinalIgnoreCase) || purgePending;
                    bool integrityVerified = false;
                    string? fileFailure = null;
                    try
                    {
                        integrityVerified = committedState && IsAllowedSourcePath(entry.Src) && entry.Size >= 0 &&
                            IsSha256(entry.Sha256) && new FileInfo(entry.Dst).Length == entry.Size &&
                            string.Equals(await ComputeFileSha256Async(entry.Dst, ct), entry.Sha256, StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        fileFailure = $"Arquivo em uso ou sem acesso ({ex.GetType().Name}); preservado. Feche o programa que o utiliza e atualize a lista.";
                    }
                    string status = fileFailure ?? (integrityVerified
                        ? purgePending
                            ? "Exclusão anterior foi interrompida; o arquivo foi conferido novamente."
                            : "Em quarentena · integridade conferida"
                        : "Integridade ou origem não confirmada · exclusão bloqueada");

                    results.Add(new QuarantineFileSummary(itemId, sessionId, Path.GetFileName(entry.Dst), entry.Src,
                        entry.Size, entry.Sha256, integrityVerified, status));
                }
            }
        }

        return results.OrderByDescending(x => x.SessionId, StringComparer.Ordinal)
            .ThenBy(x => x.FileName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<(bool Success, string Message)> PurgeQuarantinedFileAsync(
        string itemId,
        string sessionId,
        CancellationToken ct = default)
    {
        if (!IsSha256(itemId) || !IsSafeSegment(sessionId))
            return (false, "Identificador do item ou da sessão inválido.");

        return await PurgeSafelyAsync(itemId, sessionId, expected: null, ct);
    }

    public Task<(bool Success, string Message)> PurgeQuarantinedFileAsync(
        QuarantineFileSummary expected,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!expected.IntegrityVerified || !IsSha256(expected.ItemId) || !IsSafeSegment(expected.SessionId))
            return Task.FromResult((false, "Exclusão bloqueada: o item confirmado não passou pela conferência de integridade."));

        return PurgeSafelyAsync(expected.ItemId, expected.SessionId, expected, ct);
    }

    private async Task<(bool Success, string Message)> PurgeSafelyAsync(string itemId, string sessionId, QuarantineFileSummary? expected, CancellationToken ct)
    {
        try { return await PurgeQuarantinedFileCoreAsync(itemId, sessionId, expected, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return (false, $"Não foi possível conferir/excluir o arquivo ({ex.GetType().Name}, código 0x{ex.HResult:X8}). Ele foi preservado; confira se está em uso e atualize a lista.");
        }
    }

    private async Task<(bool Success, string Message)> PurgeQuarantinedFileCoreAsync(
        string itemId,
        string sessionId,
        QuarantineFileSummary? expected,
        CancellationToken ct)
    {

        string root = GetQuarantineRoot();
        string? resolvedManifest = null;
        QuarantineManifestEntry? resolvedEntry = null;
        string sessionDirectory = Path.Combine(root, sessionId);
        if (!Directory.Exists(sessionDirectory) || IsReparsePoint(sessionDirectory))
            return (false, "Exclusão bloqueada: diretório da sessão de quarentena indisponível.");

        foreach (string categoryDirectory in Directory.EnumerateDirectories(sessionDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            if (IsReparsePoint(categoryDirectory)) continue;
            string manifestPath = Path.Combine(categoryDirectory, "manifest.jsonl");
            if (!File.Exists(manifestPath) || IsReparsePoint(manifestPath)) continue;
            Dictionary<string, QuarantineManifestEntry> latest = await ReadLatestEntriesAsync(manifestPath, ct);
            foreach (QuarantineManifestEntry entry in latest.Values)
            {
                if (!IsValidEntryLocation(entry, root, Path.Combine(Path.GetDirectoryName(manifestPath)!, "files"))) continue;
                string id = ComputeQuarantineItemId(sessionId,
                    Path.GetRelativePath(root, manifestPath), Path.GetRelativePath(root, entry.Dst), entry.Sha256);
                if (id.Equals(itemId, StringComparison.OrdinalIgnoreCase))
                {
                    resolvedManifest = manifestPath;
                    resolvedEntry = entry;
                    break;
                }
            }
            if (resolvedEntry is not null) break;
        }

        if (resolvedManifest is null || resolvedEntry is null || IsReparsePoint(resolvedManifest))
            return (false, "Exclusão bloqueada: não foi possível resolver o item por seu manifesto autorizado.");

        string resolvedItemId = ComputeQuarantineItemId(sessionId,
            Path.GetRelativePath(root, resolvedManifest),
            Path.GetRelativePath(root, resolvedEntry.Dst), resolvedEntry.Sha256);
        bool isPurgeableState = string.Equals(resolvedEntry.State, "committed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(resolvedEntry.State, "purge_pending", StringComparison.OrdinalIgnoreCase);
        if (!isPurgeableState || !resolvedItemId.Equals(itemId, StringComparison.OrdinalIgnoreCase))
            return (false, "Exclusão bloqueada: o item não corresponde mais ao registro confirmado da quarentena.");

        if (expected is not null &&
            (!string.Equals(expected.ItemId, resolvedItemId, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(expected.SessionId, sessionId, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(expected.FileName, Path.GetFileName(resolvedEntry.Dst), StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(expected.OriginalPath, resolvedEntry.Src, StringComparison.OrdinalIgnoreCase) ||
             expected.Size != resolvedEntry.Size ||
             !string.Equals(expected.Sha256, resolvedEntry.Sha256, StringComparison.OrdinalIgnoreCase)))
            return (false, "Exclusão bloqueada: os dados do arquivo mudaram depois da confirmação.");

        string quarantineRoot = EnsureTrailingSeparator(root);
        string fullDestination = Path.GetFullPath(resolvedEntry.Dst);
        if (!fullDestination.StartsWith(quarantineRoot, StringComparison.OrdinalIgnoreCase) ||
            !IsValidEntryLocation(resolvedEntry, root, Path.Combine(Path.GetDirectoryName(resolvedManifest)!, "files")) ||
            !IsAllowedSourcePath(resolvedEntry.Src) || !File.Exists(fullDestination) || IsReparsePoint(fullDestination))
            return (false, "Exclusão bloqueada: o caminho deixou de corresponder ao item conferido.");

        var beforeDelete = new FileInfo(fullDestination);
        if (beforeDelete.Length != resolvedEntry.Size || !IsSha256(resolvedEntry.Sha256) ||
            !string.Equals(await ComputeFileSha256Async(fullDestination, ct), resolvedEntry.Sha256, StringComparison.OrdinalIgnoreCase))
            return (false, "Exclusão bloqueada: o tamanho ou o SHA-256 do arquivo mudou desde a conferência.");

        await AppendManifestStateAsync(resolvedManifest, resolvedEntry with { State = "purge_pending" }, ct);
        try
        {
            // Corrigir quarentena/exclusão: UnauthorizedAccessException no File.Delete é causado, na prática, por
            // FileAttributes.ReadOnly (+Hidden/System) no arquivo em quarentena. Limpamos SÓ atributos (não ACL,
            // não removemos proteção de segurança; já rejeitamos reparse; já re-verificamos SHA-256 + tamanho +
            // IsValidEntryLocation + IsAllowedSourcePath + purge_pending). NÃO apagamos sem integridade.
            try
            {
                FileAttributes attrs = File.GetAttributes(fullDestination);
                FileAttributes clear = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
                if ((attrs & clear) != 0)
                    File.SetAttributes(fullDestination, attrs & ~clear);
            }
            catch { /* best-effort; Delete below reports honestly */ }

            File.Delete(fullDestination);
            if (File.Exists(fullDestination))
                return (false, "O Windows não confirmou a exclusão; o item permanece registrado como pendente.");
            await AppendManifestStateAsync(resolvedManifest, resolvedEntry with { State = "purged" }, ct);
            return (true, "Arquivo excluído e ausência conferida. Esta ação é definitiva e não pode ser revertida pelo My Tali.");
        }
        catch (Exception ex)
        {
            if (!File.Exists(fullDestination))
                return (false, $"O arquivo foi excluído e a ausência foi conferida, mas o registro final da quarentena falhou ({ex.GetType().Name}). Confira o diário antes de qualquer nova ação.");

            try { await AppendManifestStateAsync(resolvedManifest, resolvedEntry with { State = "committed" }, ct); }
            catch { /* Preserve the deletion failure; never hide it with a secondary journal error. */ }
            // UnauthorizedAccessException: report honestly; file preserved; NOT deleted without checks.
            return (false, $"O Windows não confirmou a exclusão ({ex.GetType().Name}). O arquivo permanece na quarentena.");
        }
    }

    private string GetQuarantineRoot() => Path.GetFullPath(Path.Combine(_sysRoot, "quarantine"));

    private static string EnsureTrailingSeparator(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

    private static bool IsWithinDirectory(string root, string candidate)
    {
        string prefix = EnsureTrailingSeparator(root);
        string full = Path.GetFullPath(candidate);
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeSegment(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 96 && value is not ("." or "..") &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool IsSha256(string value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static string ComputeQuarantineItemId(string sessionId, string relativeManifest, string relativeDestination, string sha256)
    {
        string input = $"{sessionId}\n{relativeManifest}\n{relativeDestination}\n{sha256.ToLowerInvariant()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }

    private static bool IsValidEntryLocation(QuarantineManifestEntry entry, string root, string filesDirectory)
    {
        try
        {
            return IsWithinDirectory(root, entry.Dst) && IsWithinDirectory(filesDirectory, entry.Dst) &&
                !IsReparsePoint(filesDirectory) && !IsReparsePoint(entry.Dst) && IsSha256(entry.Sha256) &&
                entry.Size >= 0 && Path.GetFileName(entry.Dst).Length > 0;
        }
        catch { return false; }
    }

    private static async Task<Dictionary<string, QuarantineManifestEntry>> ReadLatestEntriesAsync(string manifestPath, CancellationToken ct)
    {
        var latest = new Dictionary<string, QuarantineManifestEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in await File.ReadAllLinesAsync(manifestPath, Encoding.UTF8, ct))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var entry = JsonSerializer.Deserialize<QuarantineManifestEntry>(line,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (entry is null || string.IsNullOrWhiteSpace(entry.Dst))
                    throw new InvalidDataException("Manifesto de quarentena contém um registro sem destino.");

                string fullDestination = Path.GetFullPath(entry.Dst);
                latest[fullDestination] = entry with { Dst = fullDestination };
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("Manifesto de quarentena contém uma linha inválida; inventário bloqueado.", ex);
            }
        }
        return latest;
    }

    private static async Task AppendManifestStateAsync(string manifestPath, QuarantineManifestEntry entry, CancellationToken ct)
    {
        await using var stream = new FileStream(manifestPath, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
        byte[] bytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(entry) + "\r\n");
        await stream.WriteAsync(bytes, ct);
        stream.Flush(flushToDisk: true);
    }

    private string GetValidatedManifestPath(string manifestPath)
    {
        string root = GetQuarantineRoot();
        string fullManifest = Path.GetFullPath(manifestPath);
        if (!IsWithinDirectory(root, fullManifest) ||
            !Path.GetFileName(fullManifest).Equals("manifest.jsonl", StringComparison.OrdinalIgnoreCase) ||
            IsReparsePoint(root) || IsReparsePoint(Path.GetDirectoryName(fullManifest)!) || IsReparsePoint(fullManifest))
        {
            throw new UnauthorizedAccessException("Manifesto fora da raiz segura de quarentena ou redirecionado por link.");
        }

        return fullManifest;
    }

    private static bool IsRestorableState(string? state) =>
        string.Equals(state, "pending", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, "committed", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, "restored", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, "purge_pending", StringComparison.OrdinalIgnoreCase);

    public async Task<(int Restored, int IntegrityFailures)> RestoreFromManifestAsync(string manifestPath, CancellationToken ct = default)
    {
        string fullManifest = GetValidatedManifestPath(manifestPath);
        string quarantineRoot = GetQuarantineRoot();

        if (!File.Exists(fullManifest))
            return (0, 0);

        Dictionary<string, QuarantineManifestEntry> latestByDst = await ReadLatestEntriesAsync(fullManifest, ct);

        int restored = 0;
        int failures = 0;

        foreach (var entry in latestByDst.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (string.Equals(entry.State, "purged", StringComparison.OrdinalIgnoreCase))
                continue; // Permanent deletion is never represented as reversible.

            string filesDirectory = Path.Combine(Path.GetDirectoryName(fullManifest)!, "files");
            if (!IsRestorableState(entry.State) ||
                !IsValidEntryLocation(entry, quarantineRoot, filesDirectory) ||
                !IsAllowedSourcePath(entry.Src))
            {
                failures++;
                continue;
            }

            bool destinationExists = File.Exists(entry.Dst);
            bool sourceExists = File.Exists(entry.Src);

            // A crash may happen after File.Move but before the WAL records "restored".
            // Treat an exact source match with no quarantined copy as an already-completed restore.
            if (!destinationExists && sourceExists && !IsReparsePoint(entry.Src))
            {
                var restoredInfo = new FileInfo(entry.Src);
                string restoredSha = await ComputeFileSha256Async(entry.Src, ct);
                if (restoredInfo.Length != entry.Size || !string.Equals(restoredSha, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    failures++;
                    continue;
                }

                if (!string.Equals(entry.State, "restored", StringComparison.OrdinalIgnoreCase))
                    await AppendManifestStateAsync(fullManifest, entry with { State = "restored" }, ct);
                continue;
            }

            if (!destinationExists || IsReparsePoint(entry.Dst) || sourceExists)
            {
                failures++;
                continue;
            }

            string currentSha = await ComputeFileSha256Async(entry.Dst, ct);
            if (new FileInfo(entry.Dst).Length != entry.Size || !string.Equals(currentSha, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                failures++;
                continue;
            }

            string? parent = Path.GetDirectoryName(entry.Src);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            if (!IsAllowedSourcePath(entry.Src) || IsReparsePoint(entry.Dst) || File.Exists(entry.Src))
            {
                failures++;
                continue;
            }

            File.Move(entry.Dst, entry.Src, overwrite: false);
            string movedBackSha = await ComputeFileSha256Async(entry.Src, ct);
            if (new FileInfo(entry.Src).Length != entry.Size || !string.Equals(movedBackSha, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                failures++;
                continue;
            }

            await AppendManifestStateAsync(fullManifest, entry with { State = "restored" }, ct);
            restored++;
        }

        return (restored, failures);
    }

    public async Task<bool> VerifyRestoredFromManifestAsync(string manifestPath, CancellationToken ct = default)
    {
        string fullManifest;
        try { fullManifest = GetValidatedManifestPath(manifestPath); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }

        if (!File.Exists(fullManifest))
            return false;

        string quarantineRoot = GetQuarantineRoot();
        Dictionary<string, QuarantineManifestEntry> latestByDst = await ReadLatestEntriesAsync(fullManifest, ct);

        foreach (var entry in latestByDst.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (string.Equals(entry.State, "purged", StringComparison.OrdinalIgnoreCase))
                continue;

            string filesDirectory = Path.Combine(Path.GetDirectoryName(fullManifest)!, "files");
            if (!IsRestorableState(entry.State) ||
                !IsValidEntryLocation(entry, quarantineRoot, filesDirectory) ||
                !IsAllowedSourcePath(entry.Src) ||
                !File.Exists(entry.Src) || File.Exists(entry.Dst) || IsReparsePoint(entry.Src))
                return false;

            var sourceInfo = new FileInfo(entry.Src);
            if (sourceInfo.Length != entry.Size) return false;
            string restoredSha = await ComputeFileSha256Async(entry.Src, ct);
            if (!string.Equals(restoredSha, entry.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
        }

        // Empty manifests and manifests containing only permanently purged items are valid no-op restores.
        return true;
    }
}

public static class RegistrySnapshotService
{
    public static RegistryBeforeState CaptureValue(string registryPath, string valueName)
    {
        if (!OperatingSystem.IsWindows())
            return new RegistryBeforeState(false, null, null);

        (RegistryKey? root, string subKey) = ParseHiveAndSubKey(registryPath);
        if (root is null) return new RegistryBeforeState(false, null, null);

        using RegistryKey? key = root.OpenSubKey(subKey, writable: false);
        if (key is null) return new RegistryBeforeState(false, null, null);

        object? val = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (val is null) return new RegistryBeforeState(false, null, null);

        RegistryValueKind kind = key.GetValueKind(valueName);
        return new RegistryBeforeState(true, val.ToString(), kind.ToString());
    }

    public static bool Matches(RegistryBeforeState actual, RegistryBeforeState expected) =>
        actual.Exists == expected.Exists &&
        (!expected.Exists ||
         (string.Equals(actual.Kind, expected.Kind, StringComparison.OrdinalIgnoreCase) &&
          string.Equals(actual.Value, expected.Value, StringComparison.Ordinal)));

    public static RegistryRollbackDecision DecideRollback(
        RegistryBeforeState current, RegistryBeforeState before, RegistryBeforeState expectedAfter)
    {
        if (Matches(current, before)) return RegistryRollbackDecision.AlreadyRestored;
        if (Matches(current, expectedAfter)) return RegistryRollbackDecision.RestorePreviousValue;
        return RegistryRollbackDecision.Conflict;
    }

    public static void RestoreValue(string registryPath, string valueName, RegistryBeforeState before)
    {
        if (!OperatingSystem.IsWindows()) return;
        (RegistryKey? root, string subKey) = ParseHiveAndSubKey(registryPath);
        if (root is null) throw new InvalidOperationException($"Hive não suportada: {registryPath}");

        if (!before.Exists)
        {
            using RegistryKey? key = root.OpenSubKey(subKey, writable: true);
            key?.DeleteValue(valueName, throwOnMissingValue: false);
            return;
        }

        using RegistryKey created = root.CreateSubKey(subKey, writable: true);
        RegistryValueKind kind = Enum.TryParse<RegistryValueKind>(before.Kind, true, out var parsed)
            ? parsed
            : RegistryValueKind.DWord;

        object typedValue = kind switch
        {
            RegistryValueKind.DWord => int.TryParse(before.Value, out int d) ? d : 0,
            RegistryValueKind.QWord => long.TryParse(before.Value, out long q) ? q : 0L,
            _ => before.Value ?? string.Empty
        };
        created.SetValue(valueName, typedValue, kind);
    }

    public static (RegistryKey? Root, string SubKey) ParseHiveAndSubKey(string fullPath)
    {
        if (fullPath.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase))
            return (Registry.LocalMachine, fullPath[5..]);
        if (fullPath.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase))
            return (Registry.CurrentUser, fullPath[5..]);
        return (null, fullPath);
    }
}
