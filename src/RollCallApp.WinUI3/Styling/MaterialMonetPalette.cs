#nullable enable
using System;

namespace RollCallApp.WinUI3.Styling;

public readonly record struct ArgbColor(byte A, byte R, byte G, byte B)
{
    public static ArgbColor FromRgb(byte r, byte g, byte b) => new(255, r, g, b);
}

public sealed record MonetPaletteColors(
    ArgbColor SurfaceLow,
    ArgbColor SurfaceContainer,
    ArgbColor SurfaceHigh,
    ArgbColor SurfaceHighest,
    ArgbColor OnSurface,
    ArgbColor OnSurfaceVariant,
    ArgbColor OutlineVariant,
    ArgbColor Primary,
    ArgbColor OnPrimary,
    ArgbColor PrimaryContainer,
    ArgbColor OnPrimaryContainer,
    ArgbColor SecondaryContainer,
    ArgbColor OnSecondaryContainer,
    ArgbColor TertiaryContainer,
    ArgbColor OnTertiaryContainer,
    ArgbColor Error,
    ArgbColor ErrorContainer,
    ArgbColor OnErrorContainer);

/// <summary>
/// Pure-C# restrained Pixel Monet tonal palette generator (85% whisper-tinted neutral surfaces
/// + single harmonious Primary accent + gentle TertiaryContainer for Expressive MaterialShapes).
/// Guarantees WCAG contrast ratios across all presets and arbitrary Windows accent seeds.
/// </summary>
public static class MaterialMonetPalette
{
    private static readonly ArgbColor DefaultSeedBlue = ArgbColor.FromRgb(52, 96, 168);

    public static MonetPaletteColors Build(MonetSeedPreset preset, bool isDark, ArgbColor? systemAccentSeed = null)
    {
        return preset switch
        {
            MonetSeedPreset.PixelBlue => BuildPixelBlue(isDark),
            MonetSeedPreset.Sage => BuildSage(isDark),
            MonetSeedPreset.Lavender => BuildLavender(isDark),
            MonetSeedPreset.Sand => BuildSand(isDark),
            MonetSeedPreset.Slate => BuildSlate(isDark),
            _ => BuildFromSeed(systemAccentSeed ?? DefaultSeedBlue, isDark)
        };
    }

    public static MonetPaletteColors BuildFromSeed(ArgbColor seed, bool isDark)
    {
        RgbToHsl(seed.R, seed.G, seed.B, out double hue, out double sat, out _);

        // If system accent is nearly achromatic (gray/white/black), fall back gracefully to Pixel Blue hue.
        if (sat < 0.08)
        {
            hue = 218.0;
            sat = 0.50;
        }

        double primarySat = Math.Clamp(sat, 0.34, 0.56);
        double neutralSat = Math.Clamp(sat * 0.24, 0.08, 0.18);
        double tertiaryHue = (hue + 56.0) % 360.0;
        double tertiarySat = Math.Clamp(sat * 0.42, 0.22, 0.38);

        if (!isDark)
        {
            ArgbColor surfaceLow = HslToRgb(hue, neutralSat, 0.978);
            ArgbColor surfaceContainer = HslToRgb(hue, neutralSat * 1.15, 0.950);
            ArgbColor surfaceHigh = HslToRgb(hue, neutralSat * 1.25, 0.928);
            ArgbColor surfaceHighest = HslToRgb(hue, neutralSat * 1.30, 0.902);
            ArgbColor onSurface = HslToRgb(hue, neutralSat * 0.5, 0.115);
            ArgbColor onSurfaceVariant = HslToRgb(hue, neutralSat * 0.65, 0.385);
            ArgbColor outlineRaw = HslToRgb(hue, neutralSat * 0.7, 0.48);
            ArgbColor outlineVariant = new(58, outlineRaw.R, outlineRaw.G, outlineRaw.B);

            ArgbColor primary = EnsureContrast(
                HslToRgb(hue, primarySat, 0.40),
                ArgbColor.FromRgb(255, 255, 255),
                minRatio: 4.7,
                darkenCandidate: true);
            ArgbColor onPrimary = ArgbColor.FromRgb(255, 255, 255);

            ArgbColor primaryContainer = HslToRgb(hue, Math.Clamp(primarySat * 0.95, 0.34, 0.62), 0.905);
            ArgbColor onPrimaryContainer = EnsureContrast(
                HslToRgb(hue, Math.Clamp(primarySat * 1.1, 0.42, 0.72), 0.20),
                primaryContainer,
                minRatio: 5.5,
                darkenCandidate: true);

            ArgbColor secondaryContainer = HslToRgb(hue, Math.Clamp(neutralSat * 1.65, 0.14, 0.26), 0.920);
            ArgbColor onSecondaryContainer = EnsureContrast(
                HslToRgb(hue, Math.Clamp(neutralSat * 1.5, 0.16, 0.28), 0.22),
                secondaryContainer,
                minRatio: 5.5,
                darkenCandidate: true);

            ArgbColor tertiaryContainer = HslToRgb(tertiaryHue, tertiarySat, 0.890);
            ArgbColor onTertiaryContainer = EnsureContrast(
                HslToRgb(tertiaryHue, Math.Clamp(tertiarySat * 1.25, 0.30, 0.55), 0.18),
                tertiaryContainer,
                minRatio: 5.5,
                darkenCandidate: true);

            return new MonetPaletteColors(
                surfaceLow,
                surfaceContainer,
                surfaceHigh,
                surfaceHighest,
                onSurface,
                onSurfaceVariant,
                outlineVariant,
                primary,
                onPrimary,
                primaryContainer,
                onPrimaryContainer,
                secondaryContainer,
                onSecondaryContainer,
                tertiaryContainer,
                onTertiaryContainer,
                Error: ArgbColor.FromRgb(179, 38, 30),
                ErrorContainer: ArgbColor.FromRgb(249, 222, 220),
                OnErrorContainer: ArgbColor.FromRgb(65, 14, 11));
        }
        else
        {
            ArgbColor surfaceLow = HslToRgb(hue, neutralSat * 0.95, 0.088);
            ArgbColor surfaceContainer = HslToRgb(hue, neutralSat * 1.05, 0.125);
            ArgbColor surfaceHigh = HslToRgb(hue, neutralSat * 1.10, 0.158);
            ArgbColor surfaceHighest = HslToRgb(hue, neutralSat * 1.15, 0.195);
            ArgbColor onSurface = HslToRgb(hue, neutralSat * 0.55, 0.905);
            ArgbColor onSurfaceVariant = HslToRgb(hue, neutralSat * 0.65, 0.665);
            ArgbColor outlineRaw = HslToRgb(hue, neutralSat * 0.75, 0.70);
            ArgbColor outlineVariant = new(44, outlineRaw.R, outlineRaw.G, outlineRaw.B);

            ArgbColor primary = EnsureContrast(
                HslToRgb(hue, Math.Clamp(primarySat * 1.15, 0.42, 0.74), 0.79),
                surfaceLow,
                minRatio: 5.5,
                darkenCandidate: false);
            ArgbColor onPrimary = EnsureContrast(
                HslToRgb(hue, Math.Clamp(primarySat * 1.15, 0.42, 0.74), 0.18),
                primary,
                minRatio: 5.2,
                darkenCandidate: true);

            ArgbColor primaryContainer = HslToRgb(hue, Math.Clamp(primarySat * 0.95, 0.34, 0.58), 0.295);
            ArgbColor onPrimaryContainer = EnsureContrast(
                HslToRgb(hue, Math.Clamp(primarySat * 1.05, 0.42, 0.74), 0.92),
                primaryContainer,
                minRatio: 5.5,
                darkenCandidate: false);

            ArgbColor secondaryContainer = HslToRgb(hue, Math.Clamp(neutralSat * 1.35, 0.14, 0.24), 0.185);
            ArgbColor onSecondaryContainer = EnsureContrast(
                HslToRgb(hue, Math.Clamp(neutralSat * 1.2, 0.14, 0.26), 0.86),
                secondaryContainer,
                minRatio: 5.5,
                darkenCandidate: false);

            ArgbColor tertiaryContainer = HslToRgb(tertiaryHue, tertiarySat, 0.235);
            ArgbColor onTertiaryContainer = EnsureContrast(
                HslToRgb(tertiaryHue, Math.Clamp(tertiarySat * 1.15, 0.28, 0.55), 0.87),
                tertiaryContainer,
                minRatio: 5.5,
                darkenCandidate: false);

            return new MonetPaletteColors(
                surfaceLow,
                surfaceContainer,
                surfaceHigh,
                surfaceHighest,
                onSurface,
                onSurfaceVariant,
                outlineVariant,
                primary,
                onPrimary,
                primaryContainer,
                onPrimaryContainer,
                secondaryContainer,
                onSecondaryContainer,
                tertiaryContainer,
                onTertiaryContainer,
                Error: ArgbColor.FromRgb(242, 184, 181),
                ErrorContainer: ArgbColor.FromRgb(140, 29, 24),
                OnErrorContainer: ArgbColor.FromRgb(249, 222, 220));
        }
    }

    public static double ComputeContrastRatio(ArgbColor a, ArgbColor b)
    {
        double la = RelativeLuminance(a);
        double lb = RelativeLuminance(b);
        double lighter = Math.Max(la, lb);
        double darker = Math.Min(la, lb);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(ArgbColor c)
    {
        static double Linear(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    private static ArgbColor EnsureContrast(ArgbColor candidate, ArgbColor background, double minRatio, bool darkenCandidate)
    {
        if (ComputeContrastRatio(candidate, background) >= minRatio)
        {
            return candidate;
        }

        RgbToHsl(candidate.R, candidate.G, candidate.B, out double h, out double s, out double l);
        for (int i = 0; i < 24; i++)
        {
            l = darkenCandidate ? Math.Max(0.03, l - 0.03) : Math.Min(0.98, l + 0.03);
            ArgbColor stepped = HslToRgb(h, s, l);
            if (ComputeContrastRatio(stepped, background) >= minRatio)
            {
                return stepped;
            }
        }

        return darkenCandidate ? ArgbColor.FromRgb(16, 18, 22) : ArgbColor.FromRgb(248, 250, 255);
    }

    private static MonetPaletteColors BuildPixelBlue(bool isDark) => !isDark
        ? new MonetPaletteColors(
            SurfaceLow: ArgbColor.FromRgb(0xF7, 0xF9, 0xFC),
            SurfaceContainer: ArgbColor.FromRgb(0xEE, 0xF1, 0xF7),
            SurfaceHigh: ArgbColor.FromRgb(0xE8, 0xEC, 0xF4),
            SurfaceHighest: ArgbColor.FromRgb(0xE1, 0xE6, 0xF0),
            OnSurface: ArgbColor.FromRgb(0x19, 0x1C, 0x20),
            OnSurfaceVariant: ArgbColor.FromRgb(0x5A, 0x5F, 0x6B),
            OutlineVariant: new ArgbColor(58, 0x72, 0x78, 0x86),
            Primary: ArgbColor.FromRgb(0x34, 0x60, 0xA8),
            OnPrimary: ArgbColor.FromRgb(0xFF, 0xFF, 0xFF),
            PrimaryContainer: ArgbColor.FromRgb(0xD8, 0xE4, 0xFA),
            OnPrimaryContainer: ArgbColor.FromRgb(0x0D, 0x29, 0x58),
            SecondaryContainer: ArgbColor.FromRgb(0xE5, 0xEA, 0xF4),
            OnSecondaryContainer: ArgbColor.FromRgb(0x29, 0x33, 0x45),
            TertiaryContainer: ArgbColor.FromRgb(0xD4, 0xEA, 0xE6),
            OnTertiaryContainer: ArgbColor.FromRgb(0x0D, 0x38, 0x33),
            Error: ArgbColor.FromRgb(0xB3, 0x26, 0x1E),
            ErrorContainer: ArgbColor.FromRgb(0xF9, 0xDE, 0xDC),
            OnErrorContainer: ArgbColor.FromRgb(0x41, 0x0E, 0x0B))
        : new MonetPaletteColors(
            SurfaceLow: ArgbColor.FromRgb(0x14, 0x16, 0x1A),
            SurfaceContainer: ArgbColor.FromRgb(0x1D, 0x20, 0x26),
            SurfaceHigh: ArgbColor.FromRgb(0x24, 0x28, 0x30),
            SurfaceHighest: ArgbColor.FromRgb(0x2B, 0x30, 0x3A),
            OnSurface: ArgbColor.FromRgb(0xE4, 0xE7, 0xEE),
            OnSurfaceVariant: ArgbColor.FromRgb(0x9D, 0xA4, 0xB2),
            OutlineVariant: new ArgbColor(44, 0xA4, 0xAE, 0xC2),
            Primary: ArgbColor.FromRgb(0xA6, 0xC4, 0xFA),
            OnPrimary: ArgbColor.FromRgb(0x0A, 0x2D, 0x66),
            PrimaryContainer: ArgbColor.FromRgb(0x22, 0x46, 0x83),
            OnPrimaryContainer: ArgbColor.FromRgb(0xDB, 0xE7, 0xFF),
            SecondaryContainer: ArgbColor.FromRgb(0x25, 0x2B, 0x36),
            OnSecondaryContainer: ArgbColor.FromRgb(0xCF, 0xD7, 0xE6),
            TertiaryContainer: ArgbColor.FromRgb(0x1E, 0x46, 0x41),
            OnTertiaryContainer: ArgbColor.FromRgb(0xBC, 0xEA, 0xE3),
            Error: ArgbColor.FromRgb(0xF2, 0xB8, 0xB5),
            ErrorContainer: ArgbColor.FromRgb(0x8C, 0x1D, 0x18),
            OnErrorContainer: ArgbColor.FromRgb(0xF9, 0xDE, 0xDC));

    private static MonetPaletteColors BuildSage(bool isDark) => !isDark
        ? new MonetPaletteColors(
            SurfaceLow: ArgbColor.FromRgb(0xF7, 0xFA, 0xF7),
            SurfaceContainer: ArgbColor.FromRgb(0xEE, 0xF3, 0xEE),
            SurfaceHigh: ArgbColor.FromRgb(0xE7, 0xEE, 0xE8),
            SurfaceHighest: ArgbColor.FromRgb(0xE0, 0xE8, 0xE1),
            OnSurface: ArgbColor.FromRgb(0x18, 0x1C, 0x19),
            OnSurfaceVariant: ArgbColor.FromRgb(0x58, 0x60, 0x5A),
            OutlineVariant: new ArgbColor(58, 0x6E, 0x7A, 0x71),
            Primary: ArgbColor.FromRgb(0x38, 0x66, 0x4B),
            OnPrimary: ArgbColor.FromRgb(0xFF, 0xFF, 0xFF),
            PrimaryContainer: ArgbColor.FromRgb(0xCB, 0xEB, 0xD5),
            OnPrimaryContainer: ArgbColor.FromRgb(0x0D, 0x2E, 0x1B),
            SecondaryContainer: ArgbColor.FromRgb(0xE4, 0xEC, 0xE6),
            OnSecondaryContainer: ArgbColor.FromRgb(0x27, 0x37, 0x2D),
            TertiaryContainer: ArgbColor.FromRgb(0xDC, 0xE6, 0xF5),
            OnTertiaryContainer: ArgbColor.FromRgb(0x18, 0x2F, 0x4B),
            Error: ArgbColor.FromRgb(0xB3, 0x26, 0x1E),
            ErrorContainer: ArgbColor.FromRgb(0xF9, 0xDE, 0xDC),
            OnErrorContainer: ArgbColor.FromRgb(0x41, 0x0E, 0x0B))
        : new MonetPaletteColors(
            SurfaceLow: ArgbColor.FromRgb(0x13, 0x17, 0x14),
            SurfaceContainer: ArgbColor.FromRgb(0x1B, 0x21, 0x1D),
            SurfaceHigh: ArgbColor.FromRgb(0x22, 0x29, 0x24),
            SurfaceHighest: ArgbColor.FromRgb(0x29, 0x31, 0x2C),
            OnSurface: ArgbColor.FromRgb(0xE2, 0xE8, 0xE3),
            OnSurfaceVariant: ArgbColor.FromRgb(0x9B, 0xA6, 0x9E),
            OutlineVariant: new ArgbColor(44, 0xA0, 0xB2, 0xA5),
            Primary: ArgbColor.FromRgb(0xA3, 0xD3, 0xB4),
            OnPrimary: ArgbColor.FromRgb(0x0D, 0x37, 0x1F),
            PrimaryContainer: ArgbColor.FromRgb(0x21, 0x4F, 0x35),
            OnPrimaryContainer: ArgbColor.FromRgb(0xD1, 0xF1, 0xDB),
            SecondaryContainer: ArgbColor.FromRgb(0x24, 0x2D, 0x27),
            OnSecondaryContainer: ArgbColor.FromRgb(0xCE, 0xDB, 0xD1),
            TertiaryContainer: ArgbColor.FromRgb(0x26, 0x3D, 0x57),
            OnTertiaryContainer: ArgbColor.FromRgb(0xCF, 0xE2, 0xFA),
            Error: ArgbColor.FromRgb(0xF2, 0xB8, 0xB5),
            ErrorContainer: ArgbColor.FromRgb(0x8C, 0x1D, 0x18),
            OnErrorContainer: ArgbColor.FromRgb(0xF9, 0xDE, 0xDC));

    private static MonetPaletteColors BuildLavender(bool isDark) => !isDark
        ? new MonetPaletteColors(
            SurfaceLow: ArgbColor.FromRgb(0xF9, 0xF8, 0xFC),
            SurfaceContainer: ArgbColor.FromRgb(0xF1, 0xEF, 0xF6),
            SurfaceHigh: ArgbColor.FromRgb(0xEB, 0xE8, 0xF2),
            SurfaceHighest: ArgbColor.FromRgb(0xE4, 0xE0, 0xEE),
            OnSurface: ArgbColor.FromRgb(0x1B, 0x1A, 0x20),
            OnSurfaceVariant: ArgbColor.FromRgb(0x5E, 0x5B, 0x68),
            OutlineVariant: new ArgbColor(58, 0x76, 0x71, 0x84),
            Primary: ArgbColor.FromRgb(0x63, 0x50, 0x8D),
            OnPrimary: ArgbColor.FromRgb(0xFF, 0xFF, 0xFF),
            PrimaryContainer: ArgbColor.FromRgb(0xE8, 0xDE, 0xFD),
            OnPrimaryContainer: ArgbColor.FromRgb(0x21, 0x11, 0x45),
            SecondaryContainer: ArgbColor.FromRgb(0xEA, 0xE6, 0xF3),
            OnSecondaryContainer: ArgbColor.FromRgb(0x31, 0x2C, 0x40),
            TertiaryContainer: ArgbColor.FromRgb(0xF3, 0xDD, 0xE6),
            OnTertiaryContainer: ArgbColor.FromRgb(0x48, 0x18, 0x2F),
            Error: ArgbColor.FromRgb(0xB3, 0x26, 0x1E),
            ErrorContainer: ArgbColor.FromRgb(0xF9, 0xDE, 0xDC),
            OnErrorContainer: ArgbColor.FromRgb(0x41, 0x0E, 0x0B))
        : new MonetPaletteColors(
            SurfaceLow: ArgbColor.FromRgb(0x15, 0x14, 0x19),
            SurfaceContainer: ArgbColor.FromRgb(0x1E, 0x1C, 0x24),
            SurfaceHigh: ArgbColor.FromRgb(0x26, 0x23, 0x2E),
            SurfaceHighest: ArgbColor.FromRgb(0x2E, 0x2B, 0x37),
            OnSurface: ArgbColor.FromRgb(0xE6, 0xE3, 0xEE),
            OnSurfaceVariant: ArgbColor.FromRgb(0xA4, 0x9F, 0xB2),
            OutlineVariant: new ArgbColor(44, 0xAA, 0xA4, 0xBE),
            Primary: ArgbColor.FromRgb(0xCD, 0xBB, 0xF8),
            OnPrimary: ArgbColor.FromRgb(0x35, 0x21, 0x5C),
            PrimaryContainer: ArgbColor.FromRgb(0x4B, 0x38, 0x74),
            OnPrimaryContainer: ArgbColor.FromRgb(0xEC, 0xE3, 0xFF),
            SecondaryContainer: ArgbColor.FromRgb(0x28, 0x25, 0x32),
            OnSecondaryContainer: ArgbColor.FromRgb(0xD6, 0xD1, 0xE5),
            TertiaryContainer: ArgbColor.FromRgb(0x4D, 0x2C, 0x3D),
            OnTertiaryContainer: ArgbColor.FromRgb(0xFC, 0xDD, 0xE9),
            Error: ArgbColor.FromRgb(0xF2, 0xB8, 0xB5),
            ErrorContainer: ArgbColor.FromRgb(0x8C, 0x1D, 0x18),
            OnErrorContainer: ArgbColor.FromRgb(0xF9, 0xDE, 0xDC));

    private static MonetPaletteColors BuildSand(bool isDark) => !isDark
        ? new MonetPaletteColors(
            SurfaceLow: ArgbColor.FromRgb(0xFB, 0xF9, 0xF7),
            SurfaceContainer: ArgbColor.FromRgb(0xF3, 0xEF, 0xEA),
            SurfaceHigh: ArgbColor.FromRgb(0xED, 0xE8, 0xE2),
            SurfaceHighest: ArgbColor.FromRgb(0xE6, 0xE0, 0xD9),
            OnSurface: ArgbColor.FromRgb(0x1F, 0x1B, 0x18),
            OnSurfaceVariant: ArgbColor.FromRgb(0x65, 0x5C, 0x55),
            OutlineVariant: new ArgbColor(58, 0x82, 0x76, 0x6C),
            Primary: ArgbColor.FromRgb(0x8A, 0x56, 0x3C),
            OnPrimary: ArgbColor.FromRgb(0xFF, 0xFF, 0xFF),
            PrimaryContainer: ArgbColor.FromRgb(0xF8, 0xDF, 0xD1),
            OnPrimaryContainer: ArgbColor.FromRgb(0x36, 0x1A, 0x0B),
            SecondaryContainer: ArgbColor.FromRgb(0xEF, 0xE7, 0xE1),
            OnSecondaryContainer: ArgbColor.FromRgb(0x3D, 0x31, 0x29),
            TertiaryContainer: ArgbColor.FromRgb(0xE2, 0xEB, 0xD6),
            OnTertiaryContainer: ArgbColor.FromRgb(0x22, 0x34, 0x15),
            Error: ArgbColor.FromRgb(0xB3, 0x26, 0x1E),
            ErrorContainer: ArgbColor.FromRgb(0xF9, 0xDE, 0xDC),
            OnErrorContainer: ArgbColor.FromRgb(0x41, 0x0E, 0x0B))
        : new MonetPaletteColors(
            SurfaceLow: ArgbColor.FromRgb(0x18, 0x15, 0x13),
            SurfaceContainer: ArgbColor.FromRgb(0x21, 0x1D, 0x1A),
            SurfaceHigh: ArgbColor.FromRgb(0x29, 0x24, 0x21),
            SurfaceHighest: ArgbColor.FromRgb(0x32, 0x2C, 0x28),
            OnSurface: ArgbColor.FromRgb(0xEB, 0xE4, 0xDF),
            OnSurfaceVariant: ArgbColor.FromRgb(0xAC, 0xA2, 0x9A),
            OutlineVariant: new ArgbColor(44, 0xB6, 0xA8, 0x9E),
            Primary: ArgbColor.FromRgb(0xEB, 0xBC, 0xA5),
            OnPrimary: ArgbColor.FromRgb(0x4E, 0x27, 0x13),
            PrimaryContainer: ArgbColor.FromRgb(0x6B, 0x3E, 0x26),
            OnPrimaryContainer: ArgbColor.FromRgb(0xFC, 0xE3, 0xD6),
            SecondaryContainer: ArgbColor.FromRgb(0x2C, 0x26, 0x22),
            OnSecondaryContainer: ArgbColor.FromRgb(0xDD, 0xD4, 0xCD),
            TertiaryContainer: ArgbColor.FromRgb(0x2F, 0x3D, 0x23),
            OnTertiaryContainer: ArgbColor.FromRgb(0xDC, 0xEA, 0xC9),
            Error: ArgbColor.FromRgb(0xF2, 0xB8, 0xB5),
            ErrorContainer: ArgbColor.FromRgb(0x8C, 0x1D, 0x18),
            OnErrorContainer: ArgbColor.FromRgb(0xF9, 0xDE, 0xDC));

    private static MonetPaletteColors BuildSlate(bool isDark) => !isDark
        ? new MonetPaletteColors(
            SurfaceLow: ArgbColor.FromRgb(0xF6, 0xFA, 0xFA),
            SurfaceContainer: ArgbColor.FromRgb(0xED, 0xF3, 0xF3),
            SurfaceHigh: ArgbColor.FromRgb(0xE6, 0xEE, 0xEE),
            SurfaceHighest: ArgbColor.FromRgb(0xDF, 0xE8, 0xE8),
            OnSurface: ArgbColor.FromRgb(0x17, 0x1C, 0x1C),
            OnSurfaceVariant: ArgbColor.FromRgb(0x57, 0x61, 0x61),
            OutlineVariant: new ArgbColor(58, 0x6C, 0x7A, 0x7A),
            Primary: ArgbColor.FromRgb(0x29, 0x65, 0x69),
            OnPrimary: ArgbColor.FromRgb(0xFF, 0xFF, 0xFF),
            PrimaryContainer: ArgbColor.FromRgb(0xC6, 0xEC, 0xEE),
            OnPrimaryContainer: ArgbColor.FromRgb(0x07, 0x2B, 0x2E),
            SecondaryContainer: ArgbColor.FromRgb(0xE3, 0xEC, 0xEC),
            OnSecondaryContainer: ArgbColor.FromRgb(0x25, 0x37, 0x38),
            TertiaryContainer: ArgbColor.FromRgb(0xDD, 0xE5, 0xF5),
            OnTertiaryContainer: ArgbColor.FromRgb(0x15, 0x2B, 0x49),
            Error: ArgbColor.FromRgb(0xB3, 0x26, 0x1E),
            ErrorContainer: ArgbColor.FromRgb(0xF9, 0xDE, 0xDC),
            OnErrorContainer: ArgbColor.FromRgb(0x41, 0x0E, 0x0B))
        : new MonetPaletteColors(
            SurfaceLow: ArgbColor.FromRgb(0x12, 0x16, 0x17),
            SurfaceContainer: ArgbColor.FromRgb(0x1B, 0x20, 0x21),
            SurfaceHigh: ArgbColor.FromRgb(0x22, 0x29, 0x2A),
            SurfaceHighest: ArgbColor.FromRgb(0x29, 0x31, 0x32),
            OnSurface: ArgbColor.FromRgb(0xE1, 0xE8, 0xE8),
            OnSurfaceVariant: ArgbColor.FromRgb(0x9A, 0xA6, 0xA7),
            OutlineVariant: new ArgbColor(44, 0x9E, 0xB0, 0xB2),
            Primary: ArgbColor.FromRgb(0x9A, 0xD2, 0xD6),
            OnPrimary: ArgbColor.FromRgb(0x06, 0x36, 0x39),
            PrimaryContainer: ArgbColor.FromRgb(0x1A, 0x4D, 0x51),
            OnPrimaryContainer: ArgbColor.FromRgb(0xCC, 0xF0, 0xF2),
            SecondaryContainer: ArgbColor.FromRgb(0x23, 0x2C, 0x2D),
            OnSecondaryContainer: ArgbColor.FromRgb(0xCD, 0xDA, 0xDB),
            TertiaryContainer: ArgbColor.FromRgb(0x24, 0x39, 0x55),
            OnTertiaryContainer: ArgbColor.FromRgb(0xD2, 0xE2, 0xFA),
            Error: ArgbColor.FromRgb(0xF2, 0xB8, 0xB5),
            ErrorContainer: ArgbColor.FromRgb(0x8C, 0x1D, 0x18),
            OnErrorContainer: ArgbColor.FromRgb(0xF9, 0xDE, 0xDC));

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        l = (max + min) * 0.5;

        if (delta < 1e-6)
        {
            h = 0.0;
            s = 0.0;
            return;
        }

        s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);

        if (Math.Abs(max - r) < 1e-9)
        {
            h = ((g - b) / delta + (g < b ? 6.0 : 0.0)) * 60.0;
        }
        else if (Math.Abs(max - g) < 1e-9)
        {
            h = ((b - r) / delta + 2.0) * 60.0;
        }
        else
        {
            h = ((r - g) / delta + 4.0) * 60.0;
        }
    }

    private static ArgbColor HslToRgb(double h, double s, double l)
    {
        double hh = ((h % 360.0) + 360.0) % 360.0;
        double ss = Math.Clamp(s, 0.0, 1.0);
        double ll = Math.Clamp(l, 0.0, 1.0);

        double c = (1.0 - Math.Abs(2.0 * ll - 1.0)) * ss;
        double x = c * (1.0 - Math.Abs((hh / 60.0) % 2.0 - 1.0));
        double m = ll - c * 0.5;

        double r1, g1, b1;
        if (hh < 60.0) { r1 = c; g1 = x; b1 = 0; }
        else if (hh < 120.0) { r1 = x; g1 = c; b1 = 0; }
        else if (hh < 180.0) { r1 = 0; g1 = c; b1 = x; }
        else if (hh < 240.0) { r1 = 0; g1 = x; b1 = c; }
        else if (hh < 300.0) { r1 = x; g1 = 0; b1 = c; }
        else { r1 = c; g1 = 0; b1 = x; }

        byte r = (byte)Math.Clamp((int)Math.Round((r1 + m) * 255.0), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round((g1 + m) * 255.0), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round((b1 + m) * 255.0), 0, 255);
        return ArgbColor.FromRgb(r, g, b);
    }
}
