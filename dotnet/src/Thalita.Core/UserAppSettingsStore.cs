using System.Text;
using System.Text.Json;

namespace Thalita.Core;

/// <summary>
/// Persists non-authorizing UI preferences and the last journal reference.
/// The operational mode is deliberately excluded: every process starts in Simulation.
/// </summary>
public sealed record UserAppSettings(
    int SchemaVersion = 1,
    WizardGoal SelectedGoal = WizardGoal.ProdutividadeEstavel,
    string? LastSessionId = null,
    DateTimeOffset? UpdatedAtUtc = null,
    string UiLanguageCulture = "pt-BR"
);

public static class UserAppSettingsStore
{
    private const int CurrentSchemaVersion = 1;
    private const long MaximumSettingsBytes = 64 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string GetDefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProjectThalita", "user-settings.json");

    public static UserAppSettings Load(out string? warning, string? path = null)
    {
        warning = null;
        string target = path ?? GetDefaultPath();
        if (!File.Exists(target)) return new UserAppSettings();

        try
        {
            var info = new FileInfo(target);
            if (info.Length <= 0 || info.Length > MaximumSettingsBytes)
                throw new InvalidDataException("O arquivo de preferências excede o tamanho permitido.");

            var loaded = JsonSerializer.Deserialize<UserAppSettings>(File.ReadAllText(target, Encoding.UTF8), JsonOptions);
            if (loaded is null || loaded.SchemaVersion != CurrentSchemaVersion)
                throw new InvalidDataException("A versão das preferências não é reconhecida.");

            WizardGoal goal = Enum.IsDefined(loaded.SelectedGoal)
                ? loaded.SelectedGoal
                : WizardGoal.ProdutividadeEstavel;
            string? sessionId = IsValidSessionId(loaded.LastSessionId) ? loaded.LastSessionId : null;
            return new UserAppSettings(
                CurrentSchemaVersion,
                goal,
                sessionId,
                loaded.UpdatedAtUtc,
                UiLanguageCatalog.Normalize(loaded.UiLanguageCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            warning = $"As preferências locais não puderam ser lidas ({ex.GetType().Name}); os valores padrão foram usados. O arquivo foi preservado.";
            return new UserAppSettings();
        }
    }

    public static void Save(UserAppSettings settings, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string target = path ?? GetDefaultPath();
        string directory = Path.GetDirectoryName(target)
            ?? throw new InvalidOperationException("Pasta de preferências inválida.");
        Directory.CreateDirectory(directory);

        var safe = new UserAppSettings(
            CurrentSchemaVersion,
            Enum.IsDefined(settings.SelectedGoal) ? settings.SelectedGoal : WizardGoal.ProdutividadeEstavel,
            IsValidSessionId(settings.LastSessionId) ? settings.LastSessionId : null,
            DateTimeOffset.UtcNow,
            UiLanguageCatalog.Normalize(settings.UiLanguageCulture));
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(safe, JsonOptions);
        string temp = target + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(json);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    private static bool IsValidSessionId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 96 &&
        value != "." && value != ".." &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
