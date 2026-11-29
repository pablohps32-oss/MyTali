namespace Thalita.Core;

/// <summary>
/// Languages available in the portable package's .NET satellite directories.
/// These identifiers are also used by the UI localization layer.
/// </summary>
public static class UiLanguageCatalog
{
    private static readonly UiLanguageOption[] Supported =
    [
        new("cs", "Čeština"),
        new("de", "Deutsch"),
        new("es", "Español"),
        new("fr", "Français"),
        new("it", "Italiano"),
        new("ja", "日本語"),
        new("ko", "한국어"),
        new("pl", "Polski"),
        new("pt-BR", "Português (Brasil)"),
        new("ru", "Русский"),
        new("tr", "Türkçe"),
        new("zh-Hans", "简体中文"),
        new("zh-Hant", "繁體中文")
    ];

    public static IReadOnlyList<UiLanguageOption> All => Supported;

    public static string Normalize(string? cultureName)
    {
        if (string.IsNullOrWhiteSpace(cultureName)) return "pt-BR";
        foreach (UiLanguageOption language in Supported)
            if (string.Equals(language.CultureName, cultureName.Trim(), StringComparison.OrdinalIgnoreCase))
                return language.CultureName;
        return "pt-BR";
    }

    public static bool IsSupported(string? cultureName) =>
        !string.IsNullOrWhiteSpace(cultureName) &&
        Supported.Any(language => string.Equals(language.CultureName, cultureName.Trim(), StringComparison.OrdinalIgnoreCase));
}

public sealed record UiLanguageOption(string CultureName, string NativeName);
