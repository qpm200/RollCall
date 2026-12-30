#nullable enable
using System;
using System.Collections.Generic;

namespace RollCallApp.WinUI3.Motion;

/// <summary>
/// Rounded rectangle in DIP coordinates with exact signed distance evaluation (SDF)
/// for both Win2D glass rendering and Win32 transparent gap click-through hit-testing.
/// </summary>
public readonly record struct GlassRoundedRect(double X, double Y, double Width, double Height, double Radius)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width * 0.5;
    public double CenterY => Y + Height * 0.5;
    public double EffectiveRadius => Math.Max(0.0, Math.Min(Radius, Math.Min(Width, Height) * 0.5));

    /// <summary>
    /// Exact signed distance to the rounded rectangle boundary:
    /// negative inside, 0 on boundary, positive outside.
    /// </summary>
    public double SignedDistance(double px, double py)
    {
        double hx = Width * 0.5;
        double hy = Height * 0.5;
        double r = EffectiveRadius;
        double dx = Math.Abs(px - CenterX) - (hx - r);
        double dy = Math.Abs(py - CenterY) - (hy - r);
        double outside = Math.Sqrt(Math.Max(dx, 0.0) * Math.Max(dx, 0.0) + Math.Max(dy, 0.0) * Math.Max(dy, 0.0));
        double inside = Math.Min(Math.Max(dx, dy), 0.0);
        return outside + inside - r;
    }

    public bool ContainsPoint(double px, double py, double padding = 0.0) =>
        SignedDistance(px, py) <= padding;

    public GlassRoundedRect Inflate(double dx, double dy) =>
        new(X - dx, Y - dy, Width + dx * 2.0, Height + dy * 2.0, Radius + Math.Min(dx, dy));

    public bool Intersects(GlassRoundedRect other) =>
        X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;
}

public enum LiquidGlassHitPart
{
    Gap = 0,
    TitlePill = 1,
    AutoExcludeButton = 2,
    PinButton = 3,
    MoreCircle = 4,
    MinimizeButton = 5,
    CloseButton = 6,
    HeroPill = 7,
    PrimaryPill = 8,
    StrikePill = 9,
    ResetCircle = 10,
    MenuOverlay = 11
}

/// <summary>
/// Snapshot of all 8 separated floating capsules in Apple Liquid Glass v5 main window layout.
/// Idle core: 420x188 (Top 36 + gap 12 + Hero 78 [r=39] + gap 14 + Bottom 48).
/// Expanded core: 468x218 (Top 36 + gap 12 + Hero 108 [r=34] + gap 14 + Bottom 48).
/// </summary>
public readonly record struct LiquidGlassIslandFrame(
    double OriginX,
    double OriginY,
    double CoreWidth,
    double CoreHeight,
    double ExpandT,
    GlassRoundedRect TitlePill,
    GlassRoundedRect TogglePill,
    GlassRoundedRect MoreCircle,
    GlassRoundedRect WinCtrlPill,
    GlassRoundedRect HeroPill,
    GlassRoundedRect PrimaryPill,
    GlassRoundedRect StrikePill,
    GlassRoundedRect ResetCircle)
{
    public GlassRoundedRect AutoExcludeZone => new(TogglePill.X, TogglePill.Y, TogglePill.Width * 0.5, TogglePill.Height, TogglePill.Radius);
    public GlassRoundedRect PinZone => new(TogglePill.X + TogglePill.Width * 0.5, TogglePill.Y, TogglePill.Width * 0.5, TogglePill.Height, TogglePill.Radius);
    public GlassRoundedRect MinimizeZone => new(WinCtrlPill.X, WinCtrlPill.Y, WinCtrlPill.Width * 0.5, WinCtrlPill.Height, WinCtrlPill.Radius);
    public GlassRoundedRect CloseZone => new(WinCtrlPill.X + WinCtrlPill.Width * 0.5, WinCtrlPill.Y, WinCtrlPill.Width * 0.5, WinCtrlPill.Height, WinCtrlPill.Radius);

    /// <summary>
    /// Returns all 8 separated floating island capsules in render order.
    /// </summary>
    public GlassRoundedRect[] GetAllCapsules() =>
        new[]
        {
            TitlePill,
            TogglePill,
            MoreCircle,
            WinCtrlPill,
            HeroPill,
            PrimaryPill,
            StrikePill,
            ResetCircle
        };
}

/// <summary>
/// Pure-C# deterministic geometry builder and SDF gap click-through hit-tester
/// for the v5 Apple Liquid Glass separated floating-capsule layout.
/// </summary>
public static class LiquidGlassIslandLayout
{
    public const double CoreCompactWidth = 420.0;
    public const double CoreCompactHeight = 188.0;
    public const double CoreExpandedWidth = 468.0;
    public const double CoreExpandedHeight = 218.0;
    public const double DefaultShadowMargin = 24.0;

    // Apple Liquid Glass Top Dynamic Island auto-hide pill (floats 8dp below screen top)
    public const double DynamicIslandWidth = 156.0;
    public const double DynamicIslandHeight = 34.0;
    public const double DynamicIslandRadius = 17.0;

    public const double TopBarHeight = 36.0;
    public const double GapTopToHero = 12.0;
    public const double GapHeroToBottom = 14.0;
    public const double BottomRowHeight = 48.0;
    public const double TopPillGap = 8.0;
    public const double BottomPillGap = 10.0;

    public static LiquidGlassIslandFrame Compute(
        double canvasWidth,
        double canvasHeight,
        double expandT,
        double topOriginOffsetY = DefaultShadowMargin)
    {
        double t = LiquidGlassSpring.Clamp01(expandT);
        double coreW = Math.Round(LiquidGlassSpring.Lerp(CoreCompactWidth, CoreExpandedWidth, t));
        double heroH = Math.Round(LiquidGlassSpring.Lerp(78.0, 108.0, t));
        double heroR = Math.Round(LiquidGlassSpring.Lerp(39.0, 34.0, t));
        double coreH = TopBarHeight + GapTopToHero + heroH + GapHeroToBottom + BottomRowHeight;

        double wx = Math.Round(Math.Max(0.0, (canvasWidth - coreW) * 0.5));
        double wy = Math.Round(Math.Max(0.0, topOriginOffsetY));

        // Row 1: [ TitlePill ] ... open air ... [ TogglePill ] [ MoreCircle ] [ WinCtrlPill ]
        var titlePill = new GlassRoundedRect(wx, wy, 104.0, TopBarHeight, 18.0);
        var winCtrlPill = new GlassRoundedRect(wx + coreW - 68.0, wy, 68.0, TopBarHeight, 18.0);
        var moreCircle = new GlassRoundedRect(winCtrlPill.X - TopPillGap - 36.0, wy, 36.0, TopBarHeight, 18.0);
        var togglePill = new GlassRoundedRect(moreCircle.X - TopPillGap - 72.0, wy, 72.0, TopBarHeight, 18.0);

        // Row 2: Full-stadium Dynamic Island Hero Capsule
        double heroY = wy + TopBarHeight + GapTopToHero;
        var heroPill = new GlassRoundedRect(wx, heroY, coreW, heroH, heroR);

        // Row 3: 3 separated colorless crystal action capsules
        double botY = heroY + heroH + GapHeroToBottom;
        const double resetW = 48.0;
        double availB = coreW - resetW - BottomPillGap * 2.0;
        double primaryW = Math.Round(availB * 0.59);
        double strikeW = availB - primaryW;

        var primaryPill = new GlassRoundedRect(wx, botY, primaryW, BottomRowHeight, 24.0);
        var strikePill = new GlassRoundedRect(wx + primaryW + BottomPillGap, botY, strikeW, BottomRowHeight, 24.0);
        var resetCircle = new GlassRoundedRect(wx + coreW - resetW, botY, resetW, BottomRowHeight, 24.0);

        return new LiquidGlassIslandFrame(
            wx,
            wy,
            coreW,
            coreH,
            t,
            titlePill,
            togglePill,
            moreCircle,
            winCtrlPill,
            heroPill,
            primaryPill,
            strikePill,
            resetCircle);
    }

    /// <summary>
    /// Determines whether a client-space DIP coordinate hits an interactive floating island
    /// (returns true -> window captures pointer) or falls in a transparent gap between islands
    /// (returns false -> window enables WS_EX_TRANSPARENT click-through to desktop/PPT).
    /// When a cascading menu or drag operation is active, always returns true to avoid accidental drop-through.
    /// </summary>
    public static bool HitTestFloatingIslands(
        LiquidGlassIslandFrame frame,
        double px,
        double py,
        bool menuOpen = false,
        bool isDragging = false,
        IReadOnlyList<GlassRoundedRect>? activeMenuRects = null,
        double hitSlopDip = 1.5)
    {
        if (isDragging)
        {
            return true;
        }

        if (menuOpen)
        {
            // Keep the full window interactive while cascading menu is open so light-dismiss works reliably.
            return true;
        }

        if (activeMenuRects is not null)
        {
            for (int i = 0; i < activeMenuRects.Count; i++)
            {
                if (activeMenuRects[i].ContainsPoint(px, py, hitSlopDip))
                {
                    return true;
                }
            }
        }

        return frame.TitlePill.ContainsPoint(px, py, hitSlopDip) ||
               frame.TogglePill.ContainsPoint(px, py, hitSlopDip) ||
               frame.MoreCircle.ContainsPoint(px, py, hitSlopDip) ||
               frame.WinCtrlPill.ContainsPoint(px, py, hitSlopDip) ||
               frame.HeroPill.ContainsPoint(px, py, hitSlopDip) ||
               frame.PrimaryPill.ContainsPoint(px, py, hitSlopDip) ||
               frame.StrikePill.ContainsPoint(px, py, hitSlopDip) ||
               frame.ResetCircle.ContainsPoint(px, py, hitSlopDip);
    }

    /// <summary>
    /// Identifies the specific interactive capsule or sub-button at client-space DIP coordinate (px, py).
    /// </summary>
    public static LiquidGlassHitPart HitTestPart(
        LiquidGlassIslandFrame frame,
        double px,
        double py,
        IReadOnlyList<GlassRoundedRect>? activeMenuRects = null)
    {
        if (activeMenuRects is not null)
        {
            for (int i = activeMenuRects.Count - 1; i >= 0; i--)
            {
                if (activeMenuRects[i].ContainsPoint(px, py))
                {
                    return LiquidGlassHitPart.MenuOverlay;
                }
            }
        }

        if (frame.TitlePill.ContainsPoint(px, py))
        {
            return LiquidGlassHitPart.TitlePill;
        }

        if (frame.TogglePill.ContainsPoint(px, py))
        {
            return px < frame.TogglePill.CenterX
                ? LiquidGlassHitPart.AutoExcludeButton
                : LiquidGlassHitPart.PinButton;
        }

        if (frame.MoreCircle.ContainsPoint(px, py))
        {
            return LiquidGlassHitPart.MoreCircle;
        }

        if (frame.WinCtrlPill.ContainsPoint(px, py))
        {
            return px < frame.WinCtrlPill.CenterX
                ? LiquidGlassHitPart.MinimizeButton
                : LiquidGlassHitPart.CloseButton;
        }

        if (frame.HeroPill.ContainsPoint(px, py))
        {
            return LiquidGlassHitPart.HeroPill;
        }

        if (frame.PrimaryPill.ContainsPoint(px, py))
        {
            return LiquidGlassHitPart.PrimaryPill;
        }

        if (frame.StrikePill.ContainsPoint(px, py))
        {
            return LiquidGlassHitPart.StrikePill;
        }

        if (frame.ResetCircle.ContainsPoint(px, py))
        {
            return LiquidGlassHitPart.ResetCircle;
        }

        return LiquidGlassHitPart.Gap;
    }

    /// <summary>
    /// Computes the central pure-transparent convex water droplet bounds inside the Hero capsule.
    /// </summary>
    public static GlassRoundedRect ComputeSpotlightDropletRect(
        GlassRoundedRect heroPill,
        double dropletScale,
        double tapticScale = 1.0)
    {
        double w = 174.0 * dropletScale * tapticScale;
        double h = 70.0 * dropletScale * (1.0 + (tapticScale - 1.0) * 0.72);
        double r = Math.Min(30.0 * dropletScale, Math.Min(w, h) * 0.5);
        return new GlassRoundedRect(
            heroPill.CenterX - w * 0.5,
            heroPill.CenterY - h * 0.5,
            w,
            h,
            r);
    }

    /// <summary>
    /// Computes the compact floating Top Dynamic Island pill (156x34dp, r=17dp) centered
    /// horizontally at topOriginOffsetY when Liquid Glass auto-hide docks to the top screen edge.
    /// </summary>
    public static GlassRoundedRect ComputeDockedDynamicIslandRect(
        double canvasWidth,
        double topOriginOffsetY = DefaultShadowMargin)
    {
        double w = DynamicIslandWidth;
        double h = DynamicIslandHeight;
        double x = Math.Round(Math.Max(DefaultShadowMargin, (canvasWidth - w) * 0.5));
        double y = Math.Round(Math.Max(0.0, topOriginOffsetY));
        return new GlassRoundedRect(x, y, w, h, DynamicIslandRadius);
    }

    public static bool HitTestDockedDynamicIsland(
        double canvasWidth,
        double px,
        double py,
        double topOriginOffsetY = DefaultShadowMargin,
        double hitSlopDip = 4.0) =>
        ComputeDockedDynamicIslandRect(canvasWidth, topOriginOffsetY).ContainsPoint(px, py, hitSlopDip);
}
