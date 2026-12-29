#nullable enable
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Helpers;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace RollCallApp.WinUI3.Styling;

/// <summary>
/// WinUI 3 brush adapter around <see cref="MaterialMonetPalette"/>.
/// Reads the Windows accent color safely when <see cref="MonetSeedPreset.System"/> is selected.
/// </summary>
public sealed class Md3ThemeBrushes
{
    public MonetPaletteColors Palette { get; }
    public bool IsDark { get; }

    public SolidColorBrush SurfaceLow { get; }
    public SolidColorBrush SurfaceContainer { get; }
    public SolidColorBrush SurfaceHigh { get; }
    public SolidColorBrush SurfaceHighest { get; }
    public SolidColorBrush OnSurface { get; }
    public SolidColorBrush OnSurfaceVariant { get; }
    public SolidColorBrush OutlineVariant { get; }
    public SolidColorBrush Primary { get; }
    public SolidColorBrush OnPrimary { get; }
    public SolidColorBrush PrimaryContainer { get; }
    public SolidColorBrush OnPrimaryContainer { get; }
    public SolidColorBrush SecondaryContainer { get; }
    public SolidColorBrush OnSecondaryContainer { get; }
    public SolidColorBrush TertiaryContainer { get; }
    public SolidColorBrush OnTertiaryContainer { get; }
    public SolidColorBrush Error { get; }
    public SolidColorBrush ErrorContainer { get; }
    public SolidColorBrush OnErrorContainer { get; }
    public SolidColorBrush SubtleHover { get; }
    public SolidColorBrush SubtlePressed { get; }

    private Md3ThemeBrushes(MonetPaletteColors palette, bool isDark)
    {
        Palette = palette;
        IsDark = isDark;

        SurfaceLow = Brush(palette.SurfaceLow);
        SurfaceContainer = Brush(palette.SurfaceContainer);
        SurfaceHigh = Brush(palette.SurfaceHigh);
        SurfaceHighest = Brush(palette.SurfaceHighest);
        OnSurface = Brush(palette.OnSurface);
        OnSurfaceVariant = Brush(palette.OnSurfaceVariant);
        OutlineVariant = Brush(palette.OutlineVariant);
        Primary = Brush(palette.Primary);
        OnPrimary = Brush(palette.OnPrimary);
        PrimaryContainer = Brush(palette.PrimaryContainer);
        OnPrimaryContainer = Brush(palette.OnPrimaryContainer);
        SecondaryContainer = Brush(palette.SecondaryContainer);
        OnSecondaryContainer = Brush(palette.OnSecondaryContainer);
        TertiaryContainer = Brush(palette.TertiaryContainer);
        OnTertiaryContainer = Brush(palette.OnTertiaryContainer);
        Error = Brush(palette.Error);
        ErrorContainer = Brush(palette.ErrorContainer);
        OnErrorContainer = Brush(palette.OnErrorContainer);
        SubtleHover = new SolidColorBrush(Color.FromArgb(isDark ? (byte)22 : (byte)16, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        SubtlePressed = new SolidColorBrush(Color.FromArgb(isDark ? (byte)36 : (byte)28, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
    }

    public static Md3ThemeBrushes Create(MonetSeedPreset preset, bool isDark)
    {
        ArgbColor? systemSeed = preset == MonetSeedPreset.System ? TryReadSystemAccent() : null;
        MonetPaletteColors palette = MaterialMonetPalette.Build(preset, isDark, systemSeed);
        return new Md3ThemeBrushes(palette, isDark);
    }

    public static Color ToColor(ArgbColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    public static Color WithAlpha(ArgbColor c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    private static SolidColorBrush Brush(ArgbColor c) => new(ToColor(c));

    private static ArgbColor? TryReadSystemAccent()
    {
        try
        {
            Color accent = new UISettings().GetColorValue(UIColorType.Accent);
            return ArgbColor.FromRgb(accent.R, accent.G, accent.B);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Md3ThemeBrushes", "Failed reading Windows accent color; falling back to Pixel Blue.", ex);
            return null;
        }
    }
}
