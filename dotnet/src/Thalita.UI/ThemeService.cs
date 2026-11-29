using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Thalita.UI;

internal enum ThemePreference { Automatic, Dark, Light }

internal static class ThemeService
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProjectThalita", "theme.txt");
    private static bool _watchingWindowsTheme;

    public static ThemePreference Preference { get; private set; } = ThemePreference.Automatic;
    public static bool IsDarkTheme { get; private set; } = true;
    public static event Action? ThemeChanged;

    public static void LoadAndApply()
    {
        try
        {
            if (File.Exists(SettingsPath) && Enum.TryParse(File.ReadAllText(SettingsPath).Trim(), true, out ThemePreference saved))
                Preference = saved;
        }
        catch { Preference = ThemePreference.Automatic; }
        if (!_watchingWindowsTheme)
        {
            SystemEvents.UserPreferenceChanged += OnWindowsUserPreferenceChanged;
            _watchingWindowsTheme = true;
        }
        Apply();
    }

    public static void StopWatching()
    {
        if (!_watchingWindowsTheme) return;
        SystemEvents.UserPreferenceChanged -= OnWindowsUserPreferenceChanged;
        _watchingWindowsTheme = false;
    }

    public static void SetPreference(ThemePreference preference)
    {
        Preference = preference;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, preference.ToString());
        }
        catch { /* Theme remains active for this session when settings cannot be saved. */ }
        Apply();
    }

    private static void Apply()
    {
        bool light = Preference == ThemePreference.Light ||
                     Preference == ThemePreference.Automatic && WindowsPrefersLightTheme();
        IsDarkTheme = !light;
        var palette = light
            ? new Dictionary<string, string>
            {
                ["BgDeep"] = "#F5F2FA", ["BgPanel"] = "#FFFFFF", ["BgRail"] = "#FFFFFF",
                ["BgElevated"] = "#F8F5FB", ["BorderSubtle"] = "#D8D0E2", ["ControlBorder"] = "#9586A8",
                ["AccentPrimary"] = "#6D51C2", ["AccentBtn"] = "#7257C7", ["AccentOnPrimary"] = "#FFFFFF", ["AccentBtnHover"] = "#6349B5",
                ["AccentBtnPressed"] = "#563F9E", ["AccentCyan"] = "#347C9D", ["FocusBrush"] = "#5B429E",
                ["HoverSurface"] = "#F1ECF7", ["SelectedSurface"] = "#EAE2F4", ["InputBackground"] = "#FFFFFF",
                ["DisabledSurface"] = "#EAE7EF", ["DisabledForeground"] = "#625A6C",
                ["TextPrimary"] = "#241B35", ["TextMuted"] = "#635B75",
                ["SuccessBrush"] = "#237B5A", ["WarningBrush"] = "#87590C", ["DangerBrush"] = "#B23D52",
                ["OverlayScrim"] = "#990B0710", ["HeroStart"] = "#F1ECF8", ["HeroEnd"] = "#E8E1F3"
            }
            : new Dictionary<string, string>
            {
                ["BgDeep"] = "#171323", ["BgPanel"] = "#241B35", ["BgRail"] = "#1C172A",
                ["BgElevated"] = "#302442", ["BorderSubtle"] = "#443657", ["ControlBorder"] = "#665775",
                ["AccentPrimary"] = "#A78BFA", ["AccentBtn"] = "#8064D9", ["AccentOnPrimary"] = "#FFFFFF", ["AccentBtnHover"] = "#9278E5",
                ["AccentBtnPressed"] = "#6D51C3", ["AccentCyan"] = "#64B5D9", ["FocusBrush"] = "#C6B4FF",
                ["HoverSurface"] = "#392D4D", ["SelectedSurface"] = "#3B2D51", ["InputBackground"] = "#1C172A",
                ["DisabledSurface"] = "#332C3D", ["DisabledForeground"] = "#B4A9C8",
                ["TextPrimary"] = "#F8F5FF", ["TextMuted"] = "#B4A9C8",
                ["SuccessBrush"] = "#75D7B0", ["WarningBrush"] = "#F0C777", ["DangerBrush"] = "#F28F9D",
                ["OverlayScrim"] = "#B8171323", ["HeroStart"] = "#392A52", ["HeroEnd"] = "#241B35"
            };

        var resources = Application.Current.Resources;
        foreach (var (key, hex) in palette)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            if (resources[key] is SolidColorBrush existing && !existing.IsFrozen)
                existing.Color = color;
            else
                resources[key] = new SolidColorBrush(color);
        }

        UpdateHeroSurface(resources, palette);
        ThemeChanged?.Invoke();
    }

    private static void UpdateHeroSurface(ResourceDictionary resources, IReadOnlyDictionary<string, string> palette)
    {
        var start = (Color)ColorConverter.ConvertFromString(palette["HeroStart"]);
        var end = (Color)ColorConverter.ConvertFromString(palette["HeroEnd"]);
        if (resources["HeroSurfaceBrush"] is not LinearGradientBrush brush || brush.IsFrozen || brush.GradientStops.Count < 2)
        {
            resources["HeroSurfaceBrush"] = new LinearGradientBrush(start, end, 0);
            return;
        }

        brush.GradientStops[0].Color = start;
        brush.GradientStops[1].Color = end;
    }

    private static void OnWindowsUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (Preference != ThemePreference.Automatic) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Apply));
    }

    private static bool WindowsPrefersLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(key?.GetValue("AppsUseLightTheme") ?? 0) == 1;
        }
        catch { return false; }
    }
}
