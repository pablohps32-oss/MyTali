using System.IO;
using System.Text.Json;
using Thalita.Core;

namespace Thalita.UI;

internal static class SnapshotCache
{
    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProjectThalita", "hardware-snapshot.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(30);

    public static SystemSnapshot? Load(DateTimeOffset nowUtc)
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            var snapshot = JsonSerializer.Deserialize<SystemSnapshot>(File.ReadAllText(CachePath), JsonOptions);
            if (snapshot is null || snapshot.CapturedAtUtc > nowUtc || nowUtc - snapshot.CapturedAtUtc > MaximumAge)
            {
                File.Delete(CachePath);
                return null;
            }
            return snapshot;
        }
        catch
        {
            try { File.Delete(CachePath); } catch { }
            return null;
        }
    }

    public static bool Save(SystemSnapshot snapshot)
    {
        string? tempPath = null;
        try
        {
            string? folder = Path.GetDirectoryName(CachePath);
            if (folder is null) return false;
            Directory.CreateDirectory(folder);
            tempPath = CachePath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(snapshot, JsonOptions));
            File.Move(tempPath, CachePath, overwrite: true);
            return true;
        }
        catch
        {
            if (tempPath is not null) { try { File.Delete(tempPath); } catch { } }
            return false;
        }
    }
}
