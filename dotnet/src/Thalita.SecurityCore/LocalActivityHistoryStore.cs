using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Thalita.Core;

namespace Thalita.SecurityCore;

public sealed record LocalActivityEntry(DateTimeOffset TimestampUtc, string Category, string Message);

public sealed record LocalActivityLoadResult(
    bool IntegrityValid,
    IReadOnlyList<LocalActivityEntry> Entries,
    string? Error,
    bool IsTransientIoFailure = false);

/// <summary>
/// Small, local-only, bounded activity history. Its integrity key is protected for
/// the current Windows user; a damaged file is reported and never silently replaced.
/// </summary>
public static class LocalActivityHistoryStore
{
    private const int SchemaVersion = 1;
    private const int MaximumEntries = 500;
    private const int MaximumMessageLength = 512;
    private static readonly object Gate = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ProjectThalita.ActivityHistory.v1");
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed record Envelope(int Schema, IReadOnlyList<LocalActivityEntry> Entries, string Mac);

    public static string GetDefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProjectThalita", "activity-history.json");

    public static LocalActivityLoadResult Load(string? path = null)
    {
        string target = path ?? GetDefaultPath();
        return WithPathLock(target, () => LoadCore(target));
    }

    public static void Append(LocalActivityEntry entry, string? path = null)
    {
        string target = path ?? GetDefaultPath();
        WithPathLock(target, () =>
        {
            var current = LoadCore(target);
            if (!current.IntegrityValid)
            {
                if (current.IsTransientIoFailure)
                    throw new IOException(current.Error ?? "O histórico local está temporariamente indisponível.");
                throw new InvalidDataException(current.Error ?? "O histórico local não passou na verificação de integridade.");
            }

            var bounded = current.Entries.Append(entry with
            {
                Category = Limit(LogSanitizer.Sanitize(entry.Category, maximumLength: 64), 64),
                Message = Limit(LogSanitizer.Sanitize(entry.Message, maximumLength: MaximumMessageLength), MaximumMessageLength)
            }).TakeLast(MaximumEntries).ToArray();
            SaveCore(target, bounded);
            return true;
        });
    }

    public static void Clear(string? path = null)
    {
        string target = path ?? GetDefaultPath();
        WithPathLock(target, () =>
        {
            if (File.Exists(target)) File.Delete(target);
            string temp = target + ".tmp";
            if (File.Exists(temp)) File.Delete(temp);
            string key = target + ".key";
            if (File.Exists(key)) File.Delete(key);
            return true;
        });
    }

    private static T WithPathLock<T>(string path, Func<T> action)
    {
        lock (Gate)
        {
            string canonicalPath = Path.GetFullPath(path);
            string mutexSuffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPath.ToUpperInvariant())));
            using var mutex = new Mutex(initiallyOwned: false, $"Local\\ProjectThalita.ActivityHistory.{mutexSuffix}");
            bool acquired = false;
            try
            {
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                    throw new IOException("O histórico está sendo atualizado por outra instância do My Tali. Tente novamente.");

                return action();
            }
            finally
            {
                if (acquired) mutex.ReleaseMutex();
            }
        }
    }

    private static LocalActivityLoadResult LoadCore(string path)
    {
        if (!File.Exists(path)) return new LocalActivityLoadResult(true, Array.Empty<LocalActivityEntry>(), null);
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(path, Encoding.UTF8), JsonOptions);
            if (envelope is null || envelope.Schema != SchemaVersion || envelope.Entries is null)
                return Invalid("Formato do histórico não reconhecido.");

            byte[] key = LoadKey(path, create: false);
            byte[] expected = ComputeMac(envelope.Entries, key);
            byte[] actual;
            try { actual = Convert.FromHexString(envelope.Mac); }
            catch (FormatException) { return Invalid("Assinatura local do histórico inválida."); }
            if (actual.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(actual, expected))
                return Invalid("A integridade do histórico local não pôde ser confirmada.");

            return new LocalActivityLoadResult(true, envelope.Entries, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Invalid($"Não foi possível validar o histórico local ({ex.GetType().Name}).", transientIoFailure: true);
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException or InvalidDataException)
        {
            return Invalid($"Não foi possível validar o histórico local ({ex.GetType().Name}).");
        }
    }

    private static void SaveCore(string path, IReadOnlyList<LocalActivityEntry> entries)
    {
        string directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Pasta do histórico inválida.");
        Directory.CreateDirectory(directory);
        byte[] key = LoadKey(path, create: true);
        string mac = Convert.ToHexString(ComputeMac(entries, key)).ToLowerInvariant();
        string json = JsonSerializer.Serialize(new Envelope(SchemaVersion, entries, mac), new JsonSerializerOptions { WriteIndented = true });
        string temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    private static byte[] LoadKey(string historyPath, bool create)
    {
        string keyPath = historyPath + ".key";
        if (File.Exists(keyPath))
            return ProtectedData.Unprotect(File.ReadAllBytes(keyPath), Entropy, DataProtectionScope.CurrentUser);
        if (!create) throw new InvalidDataException("Chave local do histórico ausente.");

        Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);
        byte[] raw = RandomNumberGenerator.GetBytes(32);
        byte[] protectedKey = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            using var stream = new FileStream(keyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(protectedKey);
            stream.Flush(flushToDisk: true);
            return raw;
        }
        catch (IOException) when (File.Exists(keyPath))
        {
            CryptographicOperations.ZeroMemory(raw);
            return ProtectedData.Unprotect(File.ReadAllBytes(keyPath), Entropy, DataProtectionScope.CurrentUser);
        }
    }

    private static byte[] ComputeMac(IReadOnlyList<LocalActivityEntry> entries, byte[] key)
    {
        byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entries, JsonOptions));
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(payload);
    }

    private static LocalActivityLoadResult Invalid(string error, bool transientIoFailure = false) =>
        new(false, Array.Empty<LocalActivityEntry>(), error, transientIoFailure);

    private static string Limit(string? value, int maxLength)
    {
        string normalized = value?.Trim() ?? string.Empty;
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength];
    }
}
