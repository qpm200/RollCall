#nullable enable
using System;

namespace RollCallApp.WinUI3.Motion;

public enum LiquidGlassOpticsMode
{
    CircularBevelPane = 0,
    RaisedTransparentLens = 1
}

/// <summary>
/// Full optical parameter preset for an Apple iOS 26/27 Liquid Glass element.
/// Consumed directly by the Win2D HLSL pixel shader and the pure-C# optical evaluator.
/// </summary>
public readonly record struct LiquidGlassMaterialSpec(
    LiquidGlassOpticsMode Mode,
    double BevelDip,
    double RefractionDip,
    double DispersionDip,
    double Saturation,
    double RimFocus,
    double TintR,
    double TintG,
    double TintB,
    double TintA,
    double RimEdgeFrostStrength,
    double DarkHairlineStrength,
    double SpecularStrength,
    double GlowIntensity)
{
    public static LiquidGlassMaterialSpec CreateHeroPane(bool isDark, bool liveRefraction) => new(
        Mode: LiquidGlassOpticsMode.CircularBevelPane,
        BevelDip: liveRefraction ? 20.0 : 12.0,
        RefractionDip: liveRefraction ? 58.0 : 14.0,
        DispersionDip: liveRefraction ? 4.4 : 1.2,
        Saturation: liveRefraction ? (isDark ? 1.72 : 1.55) : (isDark ? 1.32 : 1.16),
        RimFocus: 0.72,
        TintR: isDark ? 26.0 / 255.0 : 1.0,
        TintG: isDark ? 30.0 / 255.0 : 1.0,
        TintB: isDark ? 44.0 / 255.0 : 1.0,
        TintA: isDark ? (liveRefraction ? 0.18 : 0.24) : (liveRefraction ? 0.15 : 0.24),
        RimEdgeFrostStrength: liveRefraction ? 0.42 : 0.18,
        DarkHairlineStrength: isDark ? 0.34 : 0.22,
        SpecularStrength: isDark ? 0.36 : 0.42,
        GlowIntensity: 0.0);

    public static LiquidGlassMaterialSpec CreateFloatingPill(
        bool isDark,
        bool liveRefraction,
        double bevelDip = 16.0,
        double refractionDip = 48.0,
        double dispersionDip = 4.0,
        double tintR = -1.0,
        double tintG = -1.0,
        double tintB = -1.0,
        double tintA = -1.0)
    {
        double r = tintR >= 0.0 ? tintR : (isDark ? 26.0 / 255.0 : 1.0);
        double g = tintG >= 0.0 ? tintG : (isDark ? 30.0 / 255.0 : 1.0);
        double b = tintB >= 0.0 ? tintB : (isDark ? 44.0 / 255.0 : 1.0);
        double a = tintA >= 0.0 ? tintA : (isDark ? (liveRefraction ? 0.18 : 0.24) : (liveRefraction ? 0.15 : 0.24));

        return new LiquidGlassMaterialSpec(
            Mode: LiquidGlassOpticsMode.CircularBevelPane,
            BevelDip: liveRefraction ? bevelDip : Math.Min(bevelDip, 10.0),
            RefractionDip: liveRefraction ? refractionDip : 12.0,
            DispersionDip: liveRefraction ? dispersionDip : 0.8,
            Saturation: liveRefraction ? (isDark ? 1.72 : 1.55) : (isDark ? 1.32 : 1.16),
            RimFocus: 0.68,
            TintR: r,
            TintG: g,
            TintB: b,
            TintA: a,
            RimEdgeFrostStrength: liveRefraction ? 0.40 : 0.16,
            DarkHairlineStrength: isDark ? 0.34 : 0.22,
            SpecularStrength: isDark ? 0.36 : 0.42,
            GlowIntensity: 0.0);
    }

    /// <summary>
    /// Pure transparent LensContent convex water droplet (zero milky tint, outward -6.2dp bevel, 6.0dp lip RGB dispersion).
    /// </summary>
    public static LiquidGlassMaterialSpec CreateSpotlightDroplet(bool isDark) => new(
        Mode: LiquidGlassOpticsMode.RaisedTransparentLens,
        BevelDip: 8.0,
        RefractionDip: -6.2,
        DispersionDip: 6.0,
        Saturation: isDark ? 1.28 : 1.20,
        RimFocus: 0.85,
        TintR: 1.0,
        TintG: 1.0,
        TintB: 1.0,
        TintA: 0.0,
        RimEdgeFrostStrength: 0.78,
        DarkHairlineStrength: isDark ? 0.26 : 0.16,
        SpecularStrength: isDark ? 0.44 : 0.48,
        GlowIntensity: 0.0);

    /// <summary>
    /// Pressed droplet / lifted thumb lens (PressSwell, IosLiquidSwitch thumb, IosFloatingTabDock jelly thumb).
    /// </summary>
    public static LiquidGlassMaterialSpec CreatePressedLens(bool isDark, double lift = 1.0)
    {
        double clampedLift = LiquidGlassSpring.Clamp01(lift);
        return new LiquidGlassMaterialSpec(
            Mode: LiquidGlassOpticsMode.RaisedTransparentLens,
            BevelDip: 6.2,
            RefractionDip: -5.6 * clampedLift,
            DispersionDip: 5.6 * clampedLift,
            Saturation: isDark ? 1.25 : 1.18,
            RimFocus: 0.82,
            TintR: 1.0,
            TintG: 1.0,
            TintB: 1.0,
            TintA: 0.0,
            RimEdgeFrostStrength: 0.72 * clampedLift,
            DarkHairlineStrength: isDark ? 0.24 : 0.15,
            SpecularStrength: isDark ? 0.42 : 0.46,
            GlowIntensity: 0.24 * clampedLift);
    }

    public static LiquidGlassMaterialSpec CreateMenuCard(bool isDark, bool liveRefraction, double alpha = 1.0) => new(
        Mode: LiquidGlassOpticsMode.CircularBevelPane,
        BevelDip: liveRefraction ? 18.0 : 10.0,
        RefractionDip: (liveRefraction ? 42.0 : 12.0) * LiquidGlassSpring.Clamp01(alpha),
        DispersionDip: (liveRefraction ? 3.0 : 0.8) * LiquidGlassSpring.Clamp01(alpha),
        Saturation: liveRefraction ? (isDark ? 1.45 : 1.38) : 1.18,
        RimFocus: 0.70,
        TintR: isDark ? 24.0 / 255.0 : 1.0,
        TintG: isDark ? 28.0 / 255.0 : 1.0,
        TintB: isDark ? 40.0 / 255.0 : 1.0,
        TintA: isDark ? 0.62 : 0.72,
        RimEdgeFrostStrength: 0.34,
        DarkHairlineStrength: isDark ? 0.36 : 0.22,
        SpecularStrength: isDark ? 0.34 : 0.38,
        GlowIntensity: 0.0);

    public static LiquidGlassMaterialSpec CreateSheetPanel(bool isDark, bool liveRefraction) => new(
        Mode: LiquidGlassOpticsMode.CircularBevelPane,
        BevelDip: liveRefraction ? 20.0 : 12.0,
        RefractionDip: liveRefraction ? 52.0 : 14.0,
        DispersionDip: liveRefraction ? 3.6 : 0.9,
        Saturation: liveRefraction ? (isDark ? 1.55 : 1.48) : 1.18,
        RimFocus: 0.65,
        TintR: isDark ? 20.0 / 255.0 : 1.0,
        TintG: isDark ? 23.0 / 255.0 : 1.0,
        TintB: isDark ? 34.0 / 255.0 : 1.0,
        TintA: isDark ? 0.56 : 0.64,
        RimEdgeFrostStrength: 0.32,
        DarkHairlineStrength: isDark ? 0.38 : 0.22,
        SpecularStrength: isDark ? 0.32 : 0.38,
        GlowIntensity: 0.0);
}

public readonly record struct OpticalSampleResult(
    double SignedDistance,
    double Coverage,
    double InsetDip,
    double NormalX,
    double NormalY,
    double ShiftXDip,
    double ShiftYDip,
    double DispersionXDip,
    double DispersionYDip,
    double RimFacing,
    double RimBand,
    double RimTail,
    double RimEdgeFrost,
    double DarkHairline);

/// <summary>
/// Clean-room reference implementation of the Apple iOS 26/27 Liquid Glass optical field math.
/// Matches the GPU HLSL pixel shader 1:1 so unit tests verify every physical invariant:
/// - Circular bevel depth = min(|R|, halfMinor) * (1 - sqrt(1 - rise^2)) -> strictly 0 at center
/// - Raised transparent lens outward bevel &amp; lip dispersion
/// - Orthogonal normal.yx RGB chromatic dispersion strictly 0 beyond PartReachDip (10.5dp)
/// - Two-stage specular tail (4.6dp) + iOS 27 0.67dp dark side hairline
/// </summary>
public static class LiquidGlassOptics
{
    public const double HairlineWidthDip = 0.67;
    public const double SpecularLineDip = 0.72;
    public const double SpecularTailDip = 4.6;
    public const double PartHoldDip = 7.0;
    public const double PartReachDip = 10.5;
    public const double DropletTextMagnification = 1.16;

    public static OpticalSampleResult Evaluate(
        GlassRoundedRect rect,
        double px,
        double py,
        in LiquidGlassMaterialSpec spec)
    {
        double hx = rect.Width * 0.5;
        double hy = rect.Height * 0.5;
        double halfMinor = Math.Max(1e-3, Math.Min(hx, hy));
        double rad = rect.EffectiveRadius;
        double ix = hx - rad;
        double iy = hy - rad;

        double dx = px - rect.CenterX;
        double dy = py - rect.CenterY;
        double qx = Math.Abs(dx) - ix;
        double qy = Math.Abs(dy) - iy;

        double sdf = Math.Sqrt(Math.Max(qx, 0.0) * Math.Max(qx, 0.0) + Math.Max(qy, 0.0) * Math.Max(qy, 0.0))
                   + Math.Min(Math.Max(qx, qy), 0.0)
                   - rad;

        if (sdf > 0.75)
        {
            return new OpticalSampleResult(sdf, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0);
        }

        double coverage = sdf > -0.75 ? LiquidGlassSpring.Clamp01((0.75 - sdf) / 1.5) : 1.0;
        double inset = Math.Max(0.0, -sdf);

        double nx = 0.0;
        double ny = 0.0;
        if (qx > 0.0 && qy > 0.0)
        {
            double len = Math.Sqrt(qx * qx + qy * qy);
            if (len > 1e-6)
            {
                nx = (dx >= 0.0 ? 1.0 : -1.0) * (qx / len);
                ny = (dy >= 0.0 ? 1.0 : -1.0) * (qy / len);
            }
        }
        else if (qx > qy)
        {
            nx = dx >= 0.0 ? 1.0 : -1.0;
        }
        else
        {
            ny = dy >= 0.0 ? 1.0 : -1.0;
        }

        double effBevel = Math.Max(Math.Min(spec.BevelDip, halfMinor * 0.65), 1e-3);
        double rise = 1.0 - LiquidGlassSpring.Clamp01(inset / effBevel);

        double shiftX;
        double shiftY;
        double rimFacing;
        double rimBand = LiquidGlassSpring.Clamp01(1.0 - Math.Max(inset - SpecularLineDip, 0.0) / 1.35);
        double rimTail = LiquidGlassSpring.Clamp01(1.0 - Math.Max(inset - SpecularLineDip, 0.0) / SpecularTailDip);
        double rimEdgeFrost;

        if (spec.Mode == LiquidGlassOpticsMode.RaisedTransparentLens)
        {
            double mag = Math.Abs(spec.RefractionDip)
                       * LiquidGlassSpring.SmoothStep(0.0, effBevel, inset)
                       * (1.0 - LiquidGlassSpring.SmoothStep(effBevel, halfMinor, inset));
            shiftX = nx * mag;
            shiftY = ny * mag;
            rimFacing = LiquidGlassSpring.SmoothStep(0.55, 0.94, Math.Abs(ny));
            rimEdgeFrost = rise * rise * spec.RimEdgeFrostStrength;
        }
        else
        {
            double depth = Math.Min(Math.Abs(spec.RefractionDip), halfMinor)
                         * (1.0 - Math.Sqrt(Math.Max(0.0, 1.0 - rise * rise)));
            shiftX = -nx * depth;
            shiftY = -ny * depth;
            double r2 = ny * ny;
            double r4 = r2 * r2;
            double r16 = r4 * r4 * r4 * r4;
            rimFacing = LiquidGlassSpring.Lerp(r2, 0.5 * r2 * Math.Abs(ny) * (1.0 + r16), spec.RimFocus);
            rimEdgeFrost = rise * rise * spec.RimEdgeFrostStrength;
        }

        double partX = 0.0;
        double partY = 0.0;
        if (spec.DispersionDip > 0.0 && inset < PartReachDip)
        {
            double pScale = 0.5 * spec.DispersionDip
                          * (0.6 + 0.4 * Math.Abs(ny) * Math.Max(1.0 - inset / PartHoldDip, 0.0))
                          * (1.0 - LiquidGlassSpring.SmoothStep(PartHoldDip, PartReachDip, inset));
            // Orthogonal normal.yx dispersion direction (tangential along curved rim)
            partX = ny * pScale;
            partY = nx * pScale;
        }

        // iOS 27 0.67dp dark side hairline strongest along lateral edges (|nx|)
        double hairline = 0.0;
        if (inset < HairlineWidthDip + 0.5)
        {
            hairline = LiquidGlassSpring.Clamp01((HairlineWidthDip - inset) + 0.5)
                     * (0.35 + 0.65 * Math.Abs(nx));
        }

        return new OpticalSampleResult(
            sdf,
            coverage,
            inset,
            nx,
            ny,
            shiftX,
            shiftY,
            partX,
            partY,
            rimFacing,
            rimBand,
            rimTail,
            rimEdgeFrost,
            hairline);
    }

    /// <summary>
    /// Computes a strict upper bound (in physical pixels) on the texture sampling offset
    /// performed by LiquidGlass.hlsl for the given capsule, material spec, DPI scale, and lens magnification.
    /// Allows Win2D PixelShaderEffect to use SamplerCoordinateMapping.Offset for D2D input tile culling.
    /// </summary>
    public static int ComputeMaxSamplerOffsetPx(
        GlassRoundedRect rect,
        in LiquidGlassMaterialSpec spec,
        double dpiScale,
        double lensMagnify = 1.0)
    {
        double safeDpi = Math.Max(0.5, dpiScale);
        double hx = Math.Max(1.0, rect.Width * 0.5);
        double hy = Math.Max(1.0, rect.Height * 0.5);
        double halfMinor = Math.Min(hx, hy);
        double maxDispDip = 0.5 * Math.Max(0.0, spec.DispersionDip);

        double maxShiftDip;
        if (spec.Mode == LiquidGlassOpticsMode.RaisedTransparentLens)
        {
            double zoom = Math.Max(1.0, lensMagnify);
            double zoomShiftDip = zoom > 1.001
                ? Math.Max(hx, hy) * (1.0 - (1.0 / zoom))
                : 0.0;
            maxShiftDip = Math.Abs(spec.RefractionDip) + zoomShiftDip;
        }
        else
        {
            maxShiftDip = Math.Min(Math.Abs(spec.RefractionDip), halfMinor);
        }

        // +3px safety margin for bilinear filter kernel & subpixel rounding
        return Math.Clamp((int)Math.Ceiling((maxShiftDip + maxDispDip) * safeDpi) + 3, 2, 512);
    }
}
