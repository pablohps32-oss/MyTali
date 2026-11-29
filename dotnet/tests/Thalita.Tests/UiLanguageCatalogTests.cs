using Thalita.Core;
using Thalita.UI;
using Xunit;

namespace Thalita.Tests;

public sealed class UiLanguageCatalogTests
{
    [Fact]
    public void Catalog_ContainsEveryLanguageSatelliteFolder()
    {
        Assert.Equal(
            new[] { "cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "zh-Hans", "zh-Hant" },
            UiLanguageCatalog.All.Select(language => language.CultureName));
    }

    [Fact]
    public void ShellNavigation_HasFirstPartyTranslationForEverySupportedLanguage()
    {
        string[] labels = ["Início", "Armazenamento", "Otimizar", "Limpeza", "Diagnóstico", "Desempenho", "Mais", "Sobre"];
        foreach (UiLanguageOption language in UiLanguageCatalog.All.Where(option => option.CultureName != "pt-BR"))
            foreach (string label in labels)
                Assert.True(UiTextCatalog.HasTranslation(label, language.CultureName), $"Missing '{label}' for {language.CultureName}.");
    }

    [Fact]
    public void TechnicalTextWithoutTranslation_FallsBackToSourceLanguage()
    {
        const string technicalText = "O valor consultado difere do objetivo descrito no catálogo.";
        Assert.Equal(technicalText, UiTextCatalog.Translate(technicalText, "ja"));
        Assert.Equal(technicalText, UiTextCatalog.Translate(technicalText, "pt-BR"));
    }

    [Theory]
    [InlineData("pt-br", "pt-BR")]
    [InlineData("ZH-hans", "zh-Hans")]
    [InlineData("ru", "ru")]
    [InlineData("en-US", "pt-BR")]
    [InlineData(null, "pt-BR")]
    public void Normalize_UsesCanonicalSupportedCultureOrPortuguese(string? input, string expected)
    {
        Assert.Equal(expected, UiLanguageCatalog.Normalize(input));
    }

    [Fact]
    public void SettingsStore_LoadsExistingSettingsWithoutLanguageAsPortuguese()
    {
        string path = GetTestPath();
        try
        {
            File.WriteAllText(path, "{\"SchemaVersion\":1,\"SelectedGoal\":0}");
            UserAppSettings settings = UserAppSettingsStore.Load(out string? warning, path);

            Assert.Null(warning);
            Assert.Equal("pt-BR", settings.UiLanguageCulture);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SettingsStore_PersistsSupportedLanguageAndFallsBackForUnknownLanguage()
    {
        string path = GetTestPath();
        try
        {
            UserAppSettingsStore.Save(new UserAppSettings(UiLanguageCulture: "zh-hant"), path);
            UserAppSettings loaded = UserAppSettingsStore.Load(out string? warning, path);

            Assert.Null(warning);
            Assert.Equal("zh-Hant", loaded.UiLanguageCulture);

            UserAppSettingsStore.Save(loaded with { UiLanguageCulture = "xx-INVALID" }, path);
            Assert.Equal("pt-BR", UserAppSettingsStore.Load(out _, path).UiLanguageCulture);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static string GetTestPath()
    {
        string root = Environment.GetEnvironmentVariable("THALITA_TEST_ROOT") ?? Path.GetTempPath();
        Directory.CreateDirectory(root);
        return Path.Combine(root, $"mytali-settings-{Guid.NewGuid():N}.json");
    }
}
