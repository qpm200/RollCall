#nullable enable
using System;

namespace RollCallApp.WinUI3.Styling;

/// <summary>
/// Supported UI visual language styles for RollCall WinUI 3.
/// Designed to extend seamlessly with LiquidGlass in Phase 2.
/// </summary>
public enum AppUiStyle
{
    WinUI = 0,
    Material3 = 1,
    LiquidGlass = 2
}

/// <summary>
/// Curated restrained Pixel Monet color seeds for Material 3 Expressive.
/// </summary>
public enum MonetSeedPreset
{
    System = 0,
    PixelBlue = 1,
    Sage = 2,
    Lavender = 3,
    Sand = 4,
    Slate = 5
}

public readonly record struct WindowSizeDip(int Width, int Height);

public static class UiStyleHelper
{
    public static AppUiStyle ParseStyle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return AppUiStyle.WinUI;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "material3" or "md3" or "android" => AppUiStyle.Material3,
            "liquidglass" or "liquid_glass" or "ios" or "apple" => AppUiStyle.LiquidGlass,
            _ => AppUiStyle.WinUI
        };
    }

    public static string ToSettingValue(AppUiStyle style) => style switch
    {
        AppUiStyle.Material3 => "Material3",
        AppUiStyle.LiquidGlass => "LiquidGlass",
        _ => "WinUI"
    };

    public static string GetStyleDisplayName(AppUiStyle style) => style switch
    {
        AppUiStyle.Material3 => "Android 原生 (Material 3)",
        AppUiStyle.LiquidGlass => "Apple 液态玻璃",
        _ => "Windows 11 (Fluent)"
    };

    public static string GetStyleShortName(AppUiStyle style) => style switch
    {
        AppUiStyle.Material3 => "Material 3",
        AppUiStyle.LiquidGlass => "液态玻璃",
        _ => "Fluent"
    };

    public static MonetSeedPreset ParseMonetSeed(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return MonetSeedPreset.System;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "pixelblue" or "pixel" or "blue" => MonetSeedPreset.PixelBlue,
            "sage" or "green" => MonetSeedPreset.Sage,
            "lavender" or "purple" => MonetSeedPreset.Lavender,
            "sand" or "warm" or "terracotta" => MonetSeedPreset.Sand,
            "slate" or "teal" or "cyan" => MonetSeedPreset.Slate,
            _ => MonetSeedPreset.System
        };
    }

    public static string ToSettingValue(MonetSeedPreset preset) => preset switch
    {
        MonetSeedPreset.PixelBlue => "PixelBlue",
        MonetSeedPreset.Sage => "Sage",
        MonetSeedPreset.Lavender => "Lavender",
        MonetSeedPreset.Sand => "Sand",
        MonetSeedPreset.Slate => "Slate",
        _ => "System"
    };

    public static string GetMonetDisplayName(MonetSeedPreset preset) => preset switch
    {
        MonetSeedPreset.PixelBlue => "Pixel 蓝",
        MonetSeedPreset.Sage => "鼠尾草",
        MonetSeedPreset.Lavender => "淡紫灰",
        MonetSeedPreset.Sand => "暖陶砂",
        MonetSeedPreset.Slate => "静谧青",
        _ => "跟随系统"
    };
}

/// <summary>
/// Central DIP sizing metrics per UI style and window, allowing each platform style
/// to own its native proportions and expand/collapse bounds cleanly.
/// </summary>
public static class UiStyleWindowMetrics
{
    /// <summary>
    /// Outer soft-shadow buffer around floating Apple Liquid Glass capsules so 22-30dp
    /// cutout shadows never clip at the frameless transparent HWND boundary.
    /// </summary>
    public const int LiquidGlassShadowMarginDip = 24;

    public static readonly WindowSizeDip MainWinUI = new(532, 184);
    public static readonly WindowSizeDip MainMd3Compact = new(372, 184);
    public static readonly WindowSizeDip MainMd3Expanded = new(372, 468);

    // Core floating island stage: 420x188 idle <-> 468x218 Dynamic Island expand (+ 24dp shadow margin per side)
    public static readonly WindowSizeDip MainLiquidGlassCoreCompact = new(420, 188);
    public static readonly WindowSizeDip MainLiquidGlassCoreExpanded = new(468, 218);
    public static readonly WindowSizeDip MainLiquidGlassCompact = new(
        MainLiquidGlassCoreCompact.Width + LiquidGlassShadowMarginDip * 2,
        MainLiquidGlassCoreCompact.Height + LiquidGlassShadowMarginDip * 2);
    public static readonly WindowSizeDip MainLiquidGlassExpanded = new(
        MainLiquidGlassCoreExpanded.Width + LiquidGlassShadowMarginDip * 2,
        MainLiquidGlassCoreExpanded.Height + LiquidGlassShadowMarginDip * 2);

    // Extra transparent height below main capsules when [⋮] cascading melt-drop menu is open
    public static readonly WindowSizeDip MainLiquidGlassMenuOpen = new(
        MainLiquidGlassCompact.Width,
        MainLiquidGlassCompact.Height + 296);

    public static readonly WindowSizeDip RosterWinUI = new(520, 650);
    public static readonly WindowSizeDip RosterMd3 = new(520, 600);
    public static readonly WindowSizeDip RosterLiquidGlass = new(468, 540);

    public static readonly WindowSizeDip LeaderboardWinUI = new(460, 600);
    public static readonly WindowSizeDip LeaderboardMd3 = new(472, 560);
    public static readonly WindowSizeDip LeaderboardLiquidGlass = new(468, 520);

    public static readonly WindowSizeDip ChangeTitleWinUI = new(420, 248);
    public static readonly WindowSizeDip ChangeTitleMd3 = new(404, 260);
    public static readonly WindowSizeDip ChangeTitleLiquidGlass = new(428, 264);

    public static WindowSizeDip GetMainWindowSize(AppUiStyle style, bool expanded = false) => style switch
    {
        AppUiStyle.Material3 => expanded ? MainMd3Expanded : MainMd3Compact,
        AppUiStyle.LiquidGlass => expanded ? MainLiquidGlassExpanded : MainLiquidGlassCompact,
        _ => MainWinUI
    };

    public static WindowSizeDip GetRosterWindowSize(AppUiStyle style) => style switch
    {
        AppUiStyle.Material3 => RosterMd3,
        AppUiStyle.LiquidGlass => RosterLiquidGlass,
        _ => RosterWinUI
    };

    public static WindowSizeDip GetLeaderboardWindowSize(AppUiStyle style) => style switch
    {
        AppUiStyle.Material3 => LeaderboardMd3,
        AppUiStyle.LiquidGlass => LeaderboardLiquidGlass,
        _ => LeaderboardWinUI
    };

    public static WindowSizeDip GetChangeTitleWindowSize(AppUiStyle style) => style switch
    {
        AppUiStyle.Material3 => ChangeTitleMd3,
        AppUiStyle.LiquidGlass => ChangeTitleLiquidGlass,
        _ => ChangeTitleWinUI
    };
}
