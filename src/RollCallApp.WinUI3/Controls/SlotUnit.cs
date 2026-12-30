using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Motion;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;

namespace RollCallApp.WinUI3.Controls;

internal enum SlotKind
{
    NameChar,
    Digit,
    Dot,
    Percent
}

internal enum SlotPoolKind
{
    Cjk,
    Ascii,
    Middot
}

internal enum SlotMorphRole
{
    Normal,
    MergeDissolve,
    MergeAbsorb,
    FissionParent,
    FissionChild
}

internal enum SlotMotionState
{
    Idle,
    Starting,
    Cruising,
    Decelerating,
    Locked,
    Drive
}

/// <summary>
/// Self-contained reusable single-character rolling drum component.
/// Each SlotUnit owns its 5-glyph vertical drum, C1 inhale state, damped spring lock,
/// horizontal magnetic merge/fission morph, natural width interpolation, and rendering.
/// </summary>
internal sealed class SlotUnit
{
    private static readonly string[] DigitStrings = ["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];

    internal sealed class GlyphVisual
    {
        public required Grid Container { get; init; }
        public required TextBlock MainText { get; init; }
        public TextBlock? ShadowText { get; init; }
        public required CompositeTransform Transform { get; init; }
        public required SolidColorBrush MainBrush { get; init; }
        public SolidColorBrush? ShadowBrush { get; init; }
    }

    private readonly List<int> _pruneScratch = [];

    public required SlotKind Kind { get; init; }
    public required Grid Root { get; init; }
    public required CompositeTransform Transform { get; init; }
    public required GlyphVisual[] Glyphs { get; init; }

    public SlotPoolKind PoolKind { get; set; } = SlotPoolKind.Cjk;
    public double Width { get; set; }
    public double FromWidth { get; set; }
    public double ToWidth { get; set; }

    public Dictionary<int, string> Strip { get; } = [];
    public List<string>? CustomStripChars { get; set; }
    public string FixedGlyph { get; set; } = string.Empty;
    public int PoolIndex { get; set; }
    public double CruiseSpeed { get; set; } = 13.5;

    public double Pos { get; set; }
    public double Vel { get; set; }
    public SlotMotionState State { get; set; } = SlotMotionState.Idle;
    public double StartDelay { get; set; }
    public double StartElapsed { get; set; }
    public double StartOriginPos { get; set; }

    public double StopDelay { get; set; } = -1.0;
    public string TargetChar { get; set; } = string.Empty;
    public int TargetDigit { get; set; }
    public double SpringT { get; set; }
    public int SpringTarget { get; set; }
    public double SpringA { get; set; }
    public double SpringB { get; set; }
    public bool HasFlashed { get; set; }
    public double LockAccentT { get; set; } = -1.0;

    public double X { get; set; }
    public double FromX { get; set; }
    public double ToX { get; set; }
    public double Opacity { get; set; } = 1.0;
    public double FromOpacity { get; set; } = 1.0;
    public double ToOpacity { get; set; } = 1.0;
    public double ScaleX { get; set; } = 1.0;
    public double ScaleY { get; set; } = 1.0;
    public double BaseScale { get; set; } = 1.0;
    public double FromBaseScale { get; set; } = 1.0;
    public double ToBaseScale { get; set; } = 1.0;
    public double ImpactOffsetX { get; set; }
    public double ImpactScaleX { get; set; } = 1.0;
    public double ImpactScaleY { get; set; } = 1.0;
    public double ImpactSkewDeg { get; set; }

    public double MorphDelay { get; set; }
    public double MorphT { get; set; } = 1.0;
    public double MorphDuration { get; set; } = SlotReelPhysics.FusionDuration;
    public SlotMorphRole MorphRole { get; set; } = SlotMorphRole.Normal;
    public bool RemoveWhenMorphed { get; set; }

    public double DrumPresence { get; set; }
    public double DrumTarget { get; set; }

    public double RemainingMorphTime =>
        MorphT >= 1.0 ? 0.0 : Math.Max(0.0, MorphDelay) + Math.Max(0.0, 1.0 - MorphT) * MorphDuration;

    public bool IsMorphing => MorphDelay > 0.0 || MorphT < 1.0;

    public static SlotUnit Create(
        SlotKind kind,
        string initialGlyph,
        double x,
        double width,
        double stageHeight,
        double cellHeight,
        FontFamily displayFont,
        double glyphFontSize,
        FontWeight glyphFontWeight,
        bool enableGlyphDropShadow,
        int poolIndex,
        double cruiseSpeed,
        SlotPoolKind poolKind = SlotPoolKind.Cjk)
    {
        var transform = new CompositeTransform();
        var root = new Grid
        {
            Width = width,
            Height = stageHeight,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = transform,
            IsHitTestVisible = false
        };

        double fontSize = kind switch
        {
            SlotKind.Percent => glyphFontSize * 0.48,
            SlotKind.Dot => glyphFontSize * 0.82,
            _ => glyphFontSize
        };
        FontWeight weight = kind == SlotKind.Percent ? FontWeights.SemiBold : glyphFontWeight;

        var glyphs = new GlyphVisual[5];
        for (int i = 0; i < 5; i++)
        {
            var gTransform = new CompositeTransform();
            var mainBrush = new SolidColorBrush(Color.FromArgb(255, 24, 24, 24));
            SolidColorBrush? shadowBrush = null;
            TextBlock? shadowText = null;

            var container = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Height = cellHeight,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = gTransform,
                IsHitTestVisible = false
            };

            if (enableGlyphDropShadow)
            {
                shadowBrush = new SolidColorBrush(Color.FromArgb(48, 0, 0, 0));
                shadowText = new TextBlock
                {
                    FontFamily = displayFont,
                    FontSize = fontSize,
                    FontWeight = weight,
                    Foreground = shadowBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsTextScaleFactorEnabled = false,
                    RenderTransform = new TranslateTransform { X = 0, Y = 4 }
                };
                container.Children.Add(shadowText);
            }

            var mainText = new TextBlock
            {
                FontFamily = displayFont,
                FontSize = fontSize,
                FontWeight = weight,
                Foreground = mainBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsTextScaleFactorEnabled = false
            };

            container.Children.Add(mainText);
            root.Children.Add(container);

            glyphs[i] = new GlyphVisual
            {
                Container = container,
                MainText = mainText,
                ShadowText = shadowText,
                Transform = gTransform,
                MainBrush = mainBrush,
                ShadowBrush = shadowBrush
            };
        }

        return new SlotUnit
        {
            Kind = kind,
            Root = root,
            Transform = transform,
            Glyphs = glyphs,
            PoolKind = poolKind,
            Width = width,
            FromWidth = width,
            ToWidth = width,
            FixedGlyph = initialGlyph,
            PoolIndex = poolIndex,
            CruiseSpeed = cruiseSpeed,
            X = x,
            FromX = x,
            ToX = x
        };
    }

    public void BeginMorph(
        double toX,
        double toOpacity,
        double duration,
        bool removeWhenDone,
        SlotMorphRole role,
        double? toWidth = null,
        double? toBaseScale = null,
        double delay = 0.0)
    {
        FromX = X;
        ToX = toX;
        FromWidth = Width;
        ToWidth = toWidth ?? Width;
        FromOpacity = Opacity;
        ToOpacity = toOpacity;
        FromBaseScale = BaseScale;
        ToBaseScale = toBaseScale ?? BaseScale;
        MorphDelay = Math.Max(0.0, delay);
        MorphT = 0.0;
        MorphDuration = Math.Max(0.05, duration);
        RemoveWhenMorphed = removeWhenDone;
        MorphRole = role;
    }

    public bool StepMorph(double dt)
    {
        if (MorphDelay > 0.0)
        {
            MorphDelay -= dt;
            if (MorphDelay > 0.0)
            {
                return true;
            }

            dt = -MorphDelay;
            MorphDelay = 0.0;
        }

        if (MorphT >= 1.0)
        {
            return true;
        }

        MorphT = Math.Min(1.0, MorphT + dt / MorphDuration);
        double p = MorphT;

        switch (MorphRole)
        {
            case SlotMorphRole.MergeDissolve:
            {
                double k = SlotReelPhysics.MagneticMergeEase(p);
                X = FromX + (ToX - FromX) * k;
                Width = FromWidth + (ToWidth - FromWidth) * k;
                BaseScale = FromBaseScale + (ToBaseScale - FromBaseScale) * k;
                double blend = SlotReelPhysics.Smoothstep(0.38, 0.92, p);
                Opacity = FromOpacity * (1.0 - blend);
                ScaleX = 1.0 - 0.18 * blend;
                ScaleY = 1.0 - 0.04 * blend;
                break;
            }
            case SlotMorphRole.MergeAbsorb:
            {
                double k = SlotReelPhysics.MagneticMergeEase(p);
                X = FromX + (ToX - FromX) * k;
                Width = FromWidth + (ToWidth - FromWidth) * k;
                BaseScale = FromBaseScale + (ToBaseScale - FromBaseScale) * k;
                double blend = SlotReelPhysics.Smoothstep(0.38, 0.92, p);
                Opacity = 1.0 - 0.22 * Math.Sin(Math.PI * blend);
                double swellP = SlotReelPhysics.Clamp01((p - 0.68) / 0.32);
                double swell = Math.Sin(Math.PI * swellP) * Math.Exp(-1.5 * swellP) * 0.095;
                ScaleX = 1.0 + swell;
                ScaleY = 1.0 + swell;
                break;
            }
            case SlotMorphRole.FissionParent:
            {
                double k = SlotReelPhysics.FissionEase(p);
                X = FromX + (ToX - FromX) * k;
                Width = FromWidth + (ToWidth - FromWidth) * k;
                BaseScale = FromBaseScale + (ToBaseScale - FromBaseScale) * k;
                double swellP = SlotReelPhysics.Clamp01(p / 0.28);
                double swell = Math.Sin(Math.PI * swellP) * 0.075;
                double blend = SlotReelPhysics.Smoothstep(0.06, 0.56, p);
                Opacity = 1.0 - 0.20 * Math.Sin(Math.PI * blend);
                ScaleX = 1.0 + swell;
                ScaleY = 1.0 + swell;
                break;
            }
            case SlotMorphRole.FissionChild:
            {
                double k = SlotReelPhysics.FissionEase(p);
                X = FromX + (ToX - FromX) * k;
                Width = FromWidth + (ToWidth - FromWidth) * k;
                BaseScale = FromBaseScale + (ToBaseScale - FromBaseScale) * k;
                double blend = SlotReelPhysics.Smoothstep(0.06, 0.58, p);
                Opacity = blend;
                ScaleX = 0.82 + 0.18 * blend;
                ScaleY = 0.96 + 0.04 * blend;
                break;
            }
            default:
            {
                double k = SlotReelPhysics.MagneticMergeEase(p);
                X = FromX + (ToX - FromX) * k;
                Width = FromWidth + (ToWidth - FromWidth) * k;
                BaseScale = FromBaseScale + (ToBaseScale - FromBaseScale) * k;
                Opacity = FromOpacity + (ToOpacity - FromOpacity) * k;
                ScaleX = 1.0;
                ScaleY = 1.0;
                break;
            }
        }

        if (MorphT >= 1.0)
        {
            X = ToX;
            Width = ToWidth;
            BaseScale = ToBaseScale;
            ScaleX = 1.0;
            ScaleY = 1.0;
            Opacity = ToOpacity;
            MorphRole = SlotMorphRole.Normal;
            if (RemoveWhenMorphed)
            {
                return false;
            }
        }

        return true;
    }

    public void ResetImpact()
    {
        ImpactOffsetX = 0.0;
        ImpactScaleX = 1.0;
        ImpactScaleY = 1.0;
        ImpactSkewDeg = 0.0;
    }

    public void PruneStrip()
    {
        if (Strip.Count <= 28)
        {
            return;
        }

        int center = (int)Math.Round(Pos);
        _pruneScratch.Clear();
        foreach (int k in Strip.Keys)
        {
            if (Math.Abs(k - center) > 12)
            {
                _pruneScratch.Add(k);
            }
        }

        for (int i = 0; i < _pruneScratch.Count; i++)
        {
            Strip.Remove(_pruneScratch[i]);
        }
    }

    public void Render(
        double centerX,
        double stageHeight,
        double cellHeight,
        double groupScale,
        bool isProgressMode,
        bool enableNakedEdgeFade,
        Color primaryColor,
        Color mutedColor,
        Color accentColor,
        Color shadowColor,
        Func<SlotUnit, int, string> getStripChar)
    {
        if (Math.Abs(Root.Width - Width) > 0.1)
        {
            Root.Width = Width;
        }

        if (Math.Abs(Root.Height - stageHeight) > 0.1)
        {
            Root.Height = stageHeight;
        }

        double targetLeft = centerX - Width / 2.0;
        if (Math.Abs(Canvas.GetLeft(Root) - targetLeft) > 0.1)
        {
            Canvas.SetLeft(Root, targetLeft);
        }

        Transform.TranslateX = (X + ImpactOffsetX) * groupScale;
        Transform.ScaleX = BaseScale * ScaleX * ImpactScaleX * groupScale;
        Transform.ScaleY = BaseScale * ScaleY * ImpactScaleY * groupScale;
        Transform.SkewX = ImpactSkewDeg;

        double rootOpacity = SlotReelPhysics.Clamp01(Opacity);
        if (Math.Abs(Root.Opacity - rootOpacity) > 0.001)
        {
            Root.Opacity = rootOpacity;
        }

        if (Kind is SlotKind.Dot or SlotKind.Percent)
        {
            Color staticColor = Kind == SlotKind.Dot ? accentColor : mutedColor;
            for (int j = 0; j < Glyphs.Length; j++)
            {
                GlyphVisual gv = Glyphs[j];
                if (j == 2)
                {
                    if (gv.MainText.Text != FixedGlyph)
                    {
                        gv.MainText.Text = FixedGlyph;
                        if (gv.ShadowText is not null)
                        {
                            gv.ShadowText.Text = FixedGlyph;
                        }
                    }

                    if (gv.MainBrush.Color != staticColor)
                    {
                        gv.MainBrush.Color = staticColor;
                    }

                    if (gv.ShadowBrush is not null && gv.ShadowBrush.Color != shadowColor)
                    {
                        gv.ShadowBrush.Color = shadowColor;
                    }

                    gv.Container.Opacity = 1.0;
                    gv.Transform.TranslateY = Kind == SlotKind.Percent ? 18.0 : 8.0;
                    gv.Transform.ScaleY = 1.0;
                }
                else if (gv.Container.Opacity != 0.0)
                {
                    gv.Container.Opacity = 0.0;
                }
            }

            return;
        }

        double halfH = stageHeight / 2.0;
        int baseIdx = (int)Math.Round(Pos);
        double accentMix = SlotReelPhysics.EvaluateAccentFlash(LockAccentT);
        bool drumHidden = DrumPresence <= 0.001;

        for (int j = 0; j < Glyphs.Length; j++)
        {
            int idx = baseIdx + (j - 2);
            GlyphVisual gv = Glyphs[j];

            if (drumHidden && idx != baseIdx)
            {
                if (gv.Container.Opacity != 0.0)
                {
                    gv.Container.Opacity = 0.0;
                }

                continue;
            }

            double offsetY = (Pos - idx) * cellHeight;
            string glyphText = Kind == SlotKind.Digit
                ? DigitStrings[((idx % 10) + 10) % 10]
                : getStripChar(this, idx);

            if (gv.MainText.Text != glyphText)
            {
                gv.MainText.Text = glyphText;
                if (gv.ShadowText is not null)
                {
                    gv.ShadowText.Text = glyphText;
                }
            }

            double normDist = Math.Abs(offsetY) / cellHeight;
            double gOpacity = 1.0;
            if (idx != baseIdx)
            {
                double falloff = isProgressMode ? 0.56 : 0.42;
                gOpacity = Math.Max(0.0, 1.0 - normDist * falloff) * DrumPresence;
            }

            if (enableNakedEdgeFade)
            {
                gOpacity *= SlotReelPhysics.ComputeVerticalEdgeFade(offsetY, halfH);
            }

            double scaleY = Math.Max(
                isProgressMode ? 0.68 : 0.84,
                1.0 - normDist * (isProgressMode ? 0.14 : 0.08) * DrumPresence);

            gv.Transform.TranslateY = offsetY;
            gv.Transform.ScaleY = scaleY;
            gv.Container.Opacity = SlotReelPhysics.Clamp01(gOpacity);

            Color targetMain = (idx == baseIdx && accentMix > 0.01)
                ? LerpColor(primaryColor, accentColor, accentMix)
                : primaryColor;
            if (gv.MainBrush.Color != targetMain)
            {
                gv.MainBrush.Color = targetMain;
            }

            if (gv.ShadowBrush is not null && gv.ShadowBrush.Color != shadowColor)
            {
                gv.ShadowBrush.Color = shadowColor;
            }
        }
    }

    private static Color LerpColor(Color from, Color to, double t)
    {
        double k = SlotReelPhysics.Clamp01(t);
        return Color.FromArgb(
            (byte)Math.Round(from.A + (to.A - from.A) * k),
            (byte)Math.Round(from.R + (to.R - from.R) * k),
            (byte)Math.Round(from.G + (to.G - from.G) * k),
            (byte)Math.Round(from.B + (to.B - from.B) * k));
    }
}
