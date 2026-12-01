using System.Text.Json;

namespace Thalita.Core;

public sealed record UpdatePreferences(string Channel = "stable", bool CheckAutomatically = false, DateTimeOffset? LastCheckUtc = null);

/// <summary>UI choices only; never stores keys, publisher authorization or optimization permissions.</summary>
public static class UpdatePreferencesStore
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectThalita", "update-preferences.json");
    public static UpdatePreferences Load(string? path = null)
    {
        try
        {
            string file = path ?? DefaultPath;
            if (!File.Exists(file) || new FileInfo(file).Length > 4096) return new();
            return Normalize(JsonSerializer.Deserialize<UpdatePreferences>(File.ReadAllText(file)) ?? new());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    public static void Save(UpdatePreferences preferences, string? path = null)
    {
        string file = path ?? DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(Normalize(preferences)));
            File.Move(temp, file, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static bool ShouldCheck(UpdatePreferences preferences, DateTimeOffset now) =>
        preferences.CheckAutomatically && (preferences.LastCheckUtc is null ||
        preferences.LastCheckUtc > now.AddMinutes(5) || now - preferences.LastCheckUtc >= TimeSpan.FromHours(24));
    private static UpdatePreferences Normalize(UpdatePreferences p) => p with { Channel = p.Channel == "beta" ? "beta" : "stable" };
}
