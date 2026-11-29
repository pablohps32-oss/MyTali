namespace Thalita.PerformanceLab;

/// <summary>Pure visibility rules for a passive overlay that follows one selected window.</summary>
public static class OverlayVisibilityPolicy
{
    public static bool ShouldShow(
        bool enabled,
        bool targetAvailable,
        bool targetMinimized,
        bool targetForeground,
        int targetWidthDips,
        int targetHeightDips) =>
        enabled && targetAvailable && !targetMinimized && targetForeground && targetWidthDips >= 480 && targetHeightDips >= 180;
}
