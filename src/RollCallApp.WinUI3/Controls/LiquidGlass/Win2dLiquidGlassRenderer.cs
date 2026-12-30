#nullable enable
using System.Numerics;
using System.Reflection;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Windows.Graphics.DirectX;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using Windows.Foundation;
using Windows.UI;

namespace RollCallApp.WinUI3.Controls.LiquidGlass;

/// <summary>
/// Shared GPU optical rendering engine for Apple Liquid Glass (iOS 26 / 27 profile) built on
/// Microsoft.Graphics.Win2D + clean-room D2D1 HLSL PixelShaderEffect.
/// Handles:
/// - Embedded ps_4_0 shader loading + GPU capability probing + graceful Win2D fallback
/// - Hollow cutout drop shadows (zero muddy grey bleed inside crystal pills)
/// - 58dp circular-bevel refraction panes &amp; pure transparent LensContent water droplets
/// - Synthetic vivid Tahoe Light / Aurora Dark backdrops for headless CI verification
/// </summary>
internal sealed class Win2dLiquidGlassRenderer : IDisposable
{
    private const string ShaderResourceName = "RollCallApp.WinUI3.Shaders.LiquidGlass.bin";

    private static readonly Lazy<byte[]?> s_shaderBytes = new(LoadEmbeddedShaderBytes);

    private readonly record struct ShadowCacheKey(
        int WidthHalfDip,
        int HeightHalfDip,
        int RadiusHalfDip,
        int BlurHalfDip,
        int OffsetYHalfDip,
        bool IsDark,
        int DpiInt);

    private sealed class ShadowCacheEntry
    {
        public required CanvasRenderTarget Target;
        public required float PadDip;
        public long LastUsedTick;
    }

    private const int MaxShadowCacheEntries = 28;

    private PixelShaderEffect? _shaderEffect;
    private bool _shaderChecked;
    private bool _shaderSupported;

    private CanvasBitmap? _desktopBitmap;
    private int _desktopBmpW;
    private int _desktopBmpH;
    private long _uploadedGeneration = -1;

    private CanvasRenderTarget? _scenicCache;
    private int _scenicW;
    private int _scenicH;
    private float _scenicDpi;
    private bool _scenicIsDark;

    private readonly Dictionary<ShadowCacheKey, ShadowCacheEntry> _shadowCache = new();
    private long _shadowUseCounter;

    private bool _disposed;

    public bool IsGpuShaderActive => _shaderSupported && _shaderEffect is not null;

    public void EnsureDeviceResources(ICanvasResourceCreator creator)
    {
        if (_disposed || _shaderChecked)
        {
            return;
        }

        _shaderChecked = true;
        byte[]? bytes = s_shaderBytes.Value;
        if (bytes is null || bytes.Length == 0)
        {
            AppLogger.Warn("Win2dLiquidGlassRenderer", "Embedded LiquidGlass.bin shader not found; using Win2D vector fallback.");
            return;
        }

        try
        {
            var effect = new PixelShaderEffect(bytes)
            {
                Source1Mapping = SamplerCoordinateMapping.Offset,
                MaxSamplerOffset = 64,
                Source1BorderMode = EffectBorderMode.Hard,
                Source1Interpolation = CanvasImageInterpolation.Linear
            };

            if (effect.IsSupported(creator.Device))
            {
                _shaderEffect = effect;
                _shaderSupported = true;
            }
            else
            {
                effect.Dispose();
                AppLogger.Warn("Win2dLiquidGlassRenderer", "PixelShaderEffect reported unsupported on current D2D device; using fallback.");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Win2dLiquidGlassRenderer", "Failed initializing LiquidGlass PixelShaderEffect; using fallback.", ex);
        }
    }

    public void ResetDeviceResources()
    {
        _shaderEffect?.Dispose();
        _shaderEffect = null;
        _shaderChecked = false;
        _shaderSupported = false;

        _desktopBitmap?.Dispose();
        _desktopBitmap = null;
        _desktopBmpW = 0;
        _desktopBmpH = 0;
        _uploadedGeneration = -1;

        _scenicCache?.Dispose();
        _scenicCache = null;

        ClearShadowCache();
    }

    private void ClearShadowCache()
    {
        foreach (ShadowCacheEntry entry in _shadowCache.Values)
        {
            entry.Target.Dispose();
        }

        _shadowCache.Clear();
    }

    /// <summary>
    /// Uploads the latest DesktopBackdropSampler BGRA frame into a reusable Win2D CanvasBitmap
    /// with CanvasAlphaMode.Ignore (zero CPU alpha-fix loop!) and skips GPU upload when generation matches.
    /// </summary>
    public CanvasBitmap? GetOrUpdateDesktopBitmap(
        ICanvasResourceCreator creator,
        DesktopBackdropSampler? sampler,
        float dpi)
    {
        if (_disposed || sampler is null || !sampler.HasValidCapture)
        {
            return null;
        }

        int w = sampler.CapturedWidth;
        int h = sampler.CapturedHeight;
        byte[] pixels = sampler.CapturedBgraPixels;
        if (w <= 0 || h <= 0 || pixels.Length < w * h * 4)
        {
            return null;
        }

        if (_desktopBitmap is null || _desktopBmpW != w || _desktopBmpH != h)
        {
            _desktopBitmap?.Dispose();
            _desktopBitmap = CanvasBitmap.CreateFromBytes(
                creator,
                pixels,
                w,
                h,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                dpi,
                CanvasAlphaMode.Ignore);
            _desktopBmpW = w;
            _desktopBmpH = h;
            _uploadedGeneration = sampler.CaptureGeneration;
        }
        else if (_uploadedGeneration != sampler.CaptureGeneration)
        {
            _desktopBitmap.SetPixelBytes(pixels);
            _uploadedGeneration = sampler.CaptureGeneration;
        }

        return _desktopBitmap;
    }

    /// <summary>
    /// Returns a cached vivid Tahoe Light or Aurora Dark scenic backdrop render target
    /// used in CI screenshot verification so 58dp wall refraction &amp; RGB dispersion are clearly visible.
    /// </summary>
    public CanvasRenderTarget GetOrCreateScenicBackdrop(
        ICanvasResourceCreator creator,
        float widthDip,
        float heightDip,
        float dpi,
        bool isDark)
    {
        int w = Math.Max(16, (int)Math.Ceiling(widthDip));
        int h = Math.Max(16, (int)Math.Ceiling(heightDip));

        if (_scenicCache is not null &&
            _scenicW == w &&
            _scenicH == h &&
            Math.Abs(_scenicDpi - dpi) < 0.5f &&
            _scenicIsDark == isDark)
        {
            return _scenicCache;
        }

        _scenicCache?.Dispose();
        _scenicCache = new CanvasRenderTarget(creator, w, h, dpi);
        _scenicW = w;
        _scenicH = h;
        _scenicDpi = dpi;
        _scenicIsDark = isDark;

        using CanvasDrawingSession ds = _scenicCache.CreateDrawingSession();
        DrawScenicWallpaper(ds, w, h, isDark);
        return _scenicCache;
    }

    /// <summary>
    /// Draws a cached hollow cutout drop shadow strictly OUTSIDE the glass capsule:
    /// static capsule shadows render once into a tight offscreen target and blit in O(1)
    /// (eliminating 8-18 GaussianBlurEffect GPU passes + boolean geometry exclusions per frame).
    /// </summary>
    public void DrawCachedCutoutShadow(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        GlassRoundedRect rect,
        float blurDip,
        float offsetYDip,
        float dpi,
        bool isDark,
        float opacityScale = 1.0f,
        bool allowCache = true)
    {
        if (opacityScale <= 0.01f || rect.Width <= 1.0 || rect.Height <= 1.0)
        {
            return;
        }

        if (!allowCache || _disposed)
        {
            DrawCutoutShadow(ds, creator, rect, blurDip, offsetYDip, isDark, opacityScale);
            return;
        }

        var key = new ShadowCacheKey(
            WidthHalfDip: (int)Math.Round(rect.Width * 2.0),
            HeightHalfDip: (int)Math.Round(rect.Height * 2.0),
            RadiusHalfDip: (int)Math.Round(rect.EffectiveRadius * 2.0),
            BlurHalfDip: (int)Math.Round(blurDip * 2.0),
            OffsetYHalfDip: (int)Math.Round(offsetYDip * 2.0),
            IsDark: isDark,
            DpiInt: (int)Math.Round(dpi));

        if (!_shadowCache.TryGetValue(key, out ShadowCacheEntry? entry))
        {
            if (_shadowCache.Count >= MaxShadowCacheEntries)
            {
                EvictOldestShadowEntry();
            }

            float pad = MathF.Ceiling(blurDip * 2.4f + MathF.Abs(offsetYDip) + 4f);
            float targetW = (float)Math.Ceiling(rect.Width + pad * 2f);
            float targetH = (float)Math.Ceiling(rect.Height + pad * 2f);
            var target = new CanvasRenderTarget(creator, targetW, targetH, dpi);
            var localRect = new GlassRoundedRect(pad, pad, rect.Width, rect.Height, rect.EffectiveRadius);

            using (CanvasDrawingSession sds = target.CreateDrawingSession())
            {
                sds.Clear(Color.FromArgb(0, 0, 0, 0));
                DrawCutoutShadow(sds, creator, localRect, blurDip, offsetYDip, isDark, opacityScale: 1.0f);
            }

            entry = new ShadowCacheEntry
            {
                Target = target,
                PadDip = pad,
                LastUsedTick = ++_shadowUseCounter
            };
            _shadowCache[key] = entry;
        }
        else
        {
            entry.LastUsedTick = ++_shadowUseCounter;
        }

        var destOrigin = new Vector2((float)(rect.X - entry.PadDip), (float)(rect.Y - entry.PadDip));
        if (opacityScale >= 0.999f)
        {
            ds.DrawImage(entry.Target, destOrigin);
        }
        else
        {
            var srcBounds = entry.Target.Bounds;
            var destRect = new Rect(destOrigin.X, destOrigin.Y, srcBounds.Width, srcBounds.Height);
            ds.DrawImage(entry.Target, destRect, srcBounds, opacityScale);
        }
    }

    private void EvictOldestShadowEntry()
    {
        ShadowCacheKey oldestKey = default;
        long oldestTick = long.MaxValue;
        bool found = false;

        foreach (var kv in _shadowCache)
        {
            if (kv.Value.LastUsedTick < oldestTick)
            {
                oldestTick = kv.Value.LastUsedTick;
                oldestKey = kv.Key;
                found = true;
            }
        }

        if (found && _shadowCache.Remove(oldestKey, out ShadowCacheEntry? removed))
        {
            removed.Target.Dispose();
        }
    }

    /// <summary>
    /// Draws a crisp hollow cutout drop shadow strictly OUTSIDE the glass capsule so crystal panes
    /// stay 100% transparent inside without grey muddiness.
    /// </summary>
    public static void DrawCutoutShadow(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        GlassRoundedRect rect,
        float blurDip,
        float offsetYDip,
        bool isDark,
        float opacityScale = 1.0f)
    {
        if (opacityScale <= 0.01f || rect.Width <= 1.0 || rect.Height <= 1.0)
        {
            return;
        }

        float pad = blurDip * 2.4f + Math.Abs(offsetYDip) + 4f;
        var outerBounds = new Rect(
            rect.X - pad,
            rect.Y - pad,
            rect.Width + pad * 2f,
            rect.Height + pad * 2f);

        using CanvasGeometry outerGeom = CanvasGeometry.CreateRectangle(creator, outerBounds);
        using CanvasGeometry pillGeom = CanvasGeometry.CreateRoundedRectangle(
            creator,
            (float)rect.X,
            (float)rect.Y,
            (float)rect.Width,
            (float)rect.Height,
            (float)rect.EffectiveRadius,
            (float)rect.EffectiveRadius);
        using CanvasGeometry cutoutClip = outerGeom.CombineWith(pillGeom, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);

        using (ds.CreateLayer(opacityScale, cutoutClip))
        {
            // Two-tier soft shadow: wide ambient spread + crisp contact shadow
            Color ambientColor = isDark
                ? Color.FromArgb(128, 0, 0, 0)
                : Color.FromArgb(52, 16, 28, 52);
            Color contactColor = isDark
                ? Color.FromArgb(95, 0, 0, 0)
                : Color.FromArgb(32, 12, 22, 42);

            using var cmd = new CanvasCommandList(creator);
            using (CanvasDrawingSession cds = cmd.CreateDrawingSession())
            {
                cds.FillRoundedRectangle(
                    (float)rect.X,
                    (float)(rect.Y + offsetYDip),
                    (float)rect.Width,
                    (float)rect.Height,
                    (float)rect.EffectiveRadius,
                    (float)rect.EffectiveRadius,
                    ambientColor);
            }

            using var blur = new GaussianBlurEffect
            {
                Source = cmd,
                BlurAmount = Math.Max(2f, blurDip * 0.45f),
                BorderMode = EffectBorderMode.Soft,
                Optimization = EffectOptimization.Speed
            };
            ds.DrawImage(blur);

            // Subtle crisp contact outline right below bottom lip
            ds.FillRoundedRectangle(
                (float)(rect.X + 1.5),
                (float)(rect.Y + offsetYDip * 0.35 + 1.0),
                (float)Math.Max(1.0, rect.Width - 3.0),
                (float)rect.Height,
                (float)rect.EffectiveRadius,
                (float)rect.EffectiveRadius,
                contactColor);
        }
    }

    /// <summary>
    /// Renders a single Apple Liquid Glass capsule, lens, menu card, or sheet panel using the
    /// compiled D2D1 HLSL PixelShaderEffect over <paramref name="sourceBackdrop"/>, or automatically
    /// falls back to high-craft translucent crystal glass when no backdrop image or GPU shader exists.
    /// </summary>
    public void DrawGlassElement(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        ICanvasImage? sourceBackdrop,
        GlassRoundedRect rect,
        in LiquidGlassMaterialSpec spec,
        float dpi,
        bool isDark,
        float glowXDip = 0f,
        float glowYDip = 0f,
        float opacity = 1.0f,
        float lensMagnify = 1.0f)
    {
        if (opacity <= 0.01f || rect.Width <= 1.0 || rect.Height <= 1.0)
        {
            return;
        }

        EnsureDeviceResources(creator);

        if (_shaderSupported && _shaderEffect is not null && sourceBackdrop is not null)
        {
            float dpiScale = Math.Max(0.5f, dpi / 96.0f);
            float safeMagnify = Math.Max(1.0f, lensMagnify);
            _shaderEffect.Source1 = sourceBackdrop;
            _shaderEffect.MaxSamplerOffset = LiquidGlassOptics.ComputeMaxSamplerOffsetPx(rect, spec, dpiScale, safeMagnify);
            _shaderEffect.Properties["uRect"] = new Vector4(
                (float)rect.X,
                (float)rect.Y,
                (float)rect.Width,
                (float)rect.Height);
            _shaderEffect.Properties["uOptics"] = new Vector4(
                (float)rect.EffectiveRadius,
                (float)spec.BevelDip,
                (float)spec.RefractionDip,
                (float)spec.DispersionDip);
            _shaderEffect.Properties["uTint"] = new Vector4(
                (float)spec.TintR,
                (float)spec.TintG,
                (float)spec.TintB,
                (float)spec.TintA);
            _shaderEffect.Properties["uStyle"] = new Vector4(
                (float)spec.Saturation,
                (float)spec.RimFocus,
                (float)spec.RimEdgeFrostStrength,
                (float)spec.DarkHairlineStrength);
            _shaderEffect.Properties["uGlowSpec"] = new Vector4(
                glowXDip,
                glowYDip,
                (float)spec.GlowIntensity,
                (float)spec.SpecularStrength);
            _shaderEffect.Properties["uFlags"] = new Vector4(
                dpiScale,
                spec.Mode == LiquidGlassOpticsMode.RaisedTransparentLens ? 1.0f : 0.0f,
                isDark ? 1.0f : 0.0f,
                safeMagnify);

            var clipRect = new Rect(rect.X - 1.5, rect.Y - 1.5, rect.Width + 3.0, rect.Height + 3.0);
            if (opacity >= 0.999f)
            {
                // Draw sourceRect at identical origin: clips output cleanly with zero D2D PushLayer/PopLayer
                // while keeping D2DGetScenePosition() 1:1 aligned with canvas DIP coordinates.
                ds.DrawImage(_shaderEffect, new Vector2((float)clipRect.X, (float)clipRect.Y), clipRect);
            }
            else
            {
                using (ds.CreateLayer(opacity, clipRect))
                {
                    ds.DrawImage(_shaderEffect, new Vector2((float)clipRect.X, (float)clipRect.Y), clipRect);
                }
            }

            return;
        }

        DrawFallbackCrystalGlass(ds, creator, rect, spec, isDark, glowXDip, glowYDip, opacity);
    }

    private static void DrawFallbackCrystalGlass(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        GlassRoundedRect rect,
        in LiquidGlassMaterialSpec spec,
        bool isDark,
        float glowXDip,
        float glowYDip,
        float opacity)
    {
        float x = (float)rect.X;
        float y = (float)rect.Y;
        float w = (float)rect.Width;
        float h = (float)rect.Height;
        float r = (float)rect.EffectiveRadius;

        using (ds.CreateLayer(opacity))
        {
            bool isLens = spec.Mode == LiquidGlassOpticsMode.RaisedTransparentLens;
            byte baseA = isLens
                ? (byte)(isDark ? 34 : 26)
                : (byte)Math.Clamp((int)Math.Round(Math.Max(spec.TintA, isDark ? 0.34 : 0.42) * 255.0), 40, 215);

            Color topCol = isDark
                ? Color.FromArgb(baseA, 38, 44, 62)
                : Color.FromArgb(baseA, 255, 255, 255);
            Color botCol = isDark
                ? Color.FromArgb((byte)Math.Min(255, baseA + 18), 22, 26, 38)
                : Color.FromArgb((byte)Math.Max(20, baseA - 18), 238, 245, 255);

            using var fillBrush = new CanvasLinearGradientBrush(creator, topCol, botCol)
            {
                StartPoint = new Vector2(x, y),
                EndPoint = new Vector2(x, y + h)
            };
            ds.FillRoundedRectangle(x, y, w, h, r, r, fillBrush);

            // Optional pointer glow
            if (spec.GlowIntensity > 0.01)
            {
                float rad = MathF.Max(MathF.Min(w, h) * 0.9f, 36f);
                byte ga = (byte)Math.Clamp((int)(spec.GlowIntensity * 90.0), 0, 110);
                using var glowBrush = new CanvasRadialGradientBrush(creator, Color.FromArgb(ga, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))
                {
                    Center = new Vector2(glowXDip, glowYDip),
                    RadiusX = rad,
                    RadiusY = rad
                };
                ds.FillRoundedRectangle(x, y, w, h, r, r, glowBrush);
            }

            // Inner specular highlight rim (top brighter, bottom crisp reflection)
            using var rimBrush = new CanvasLinearGradientBrush(
                creator,
                Color.FromArgb((byte)(isDark ? 128 : 220), 255, 255, 255),
                Color.FromArgb((byte)(isDark ? 52 : 110), 255, 255, 255))
            {
                StartPoint = new Vector2(x, y),
                EndPoint = new Vector2(x, y + h)
            };
            ds.DrawRoundedRectangle(x + 0.8f, y + 0.8f, w - 1.6f, h - 1.6f, Math.Max(0f, r - 0.8f), Math.Max(0f, r - 0.8f), rimBrush, 1.35f);

            // iOS 27 0.67dp outer dark lateral hairline
            Color hairlineCol = isDark
                ? Color.FromArgb(115, 0, 0, 0)
                : Color.FromArgb(62, 24, 34, 54);
            ds.DrawRoundedRectangle(x + 0.35f, y + 0.35f, w - 0.7f, h - 0.7f, r, r, hairlineCol, 0.7f);
        }
    }

    /// <summary>
    /// Draws a high-contrast macOS Tahoe Light / Aurora Dark studio desktop scene so CI screenshots
    /// demonstrate authentic 58dp edge curvature refraction, color-boost saturation, and RGB dispersion.
    /// </summary>
    public static void DrawScenicWallpaper(CanvasDrawingSession ds, float w, float h, bool isDark)
    {
        if (isDark)
        {
            // Deep Aurora Borealis Night (rich cyan, indigo, emerald & violet ribbons)
            var stops = new CanvasGradientStop[]
            {
                new() { Position = 0.0f, Color = Color.FromArgb(255, 9, 13, 28) },
                new() { Position = 0.5f, Color = Color.FromArgb(255, 16, 26, 52) },
                new() { Position = 1.0f, Color = Color.FromArgb(255, 10, 18, 36) }
            };
            using var bg = new CanvasLinearGradientBrush(ds, stops)
            {
                StartPoint = new Vector2(0, 0),
                EndPoint = new Vector2(w, h)
            };
            ds.FillRectangle(0, 0, w, h, bg);

            DrawRadialRibbon(ds, w * 0.22f, h * 0.32f, w * 0.55f, h * 0.42f, Color.FromArgb(205, 0, 212, 255));
            DrawRadialRibbon(ds, w * 0.76f, h * 0.24f, w * 0.48f, h * 0.40f, Color.FromArgb(195, 155, 72, 255));
            DrawRadialRibbon(ds, w * 0.52f, h * 0.78f, w * 0.58f, h * 0.38f, Color.FromArgb(185, 22, 224, 156));
            DrawRadialRibbon(ds, w * 0.88f, h * 0.76f, w * 0.36f, h * 0.32f, Color.FromArgb(170, 255, 86, 162));

            // Crisp luminous aurora wave strands so edge refraction bends clearly visible lines
            DrawWaveStrand(ds, w, h, yRatio: 0.28f, amp: 26f, freq: 2.1f, phase: 0.4f, Color.FromArgb(155, 118, 240, 255), 5.5f);
            DrawWaveStrand(ds, w, h, yRatio: 0.52f, amp: 32f, freq: 1.7f, phase: 1.9f, Color.FromArgb(145, 210, 128, 255), 6.0f);
            DrawWaveStrand(ds, w, h, yRatio: 0.74f, amp: 22f, freq: 2.4f, phase: 3.1f, Color.FromArgb(135, 84, 248, 194), 4.5f);
        }
        else
        {
            // macOS Tahoe / iOS 26 Luminous Sky, Coral-Gold & Sapphire Wave Wallpaper
            var stops = new CanvasGradientStop[]
            {
                new() { Position = 0.0f, Color = Color.FromArgb(255, 138, 196, 252) },
                new() { Position = 0.42f, Color = Color.FromArgb(255, 238, 224, 242) },
                new() { Position = 0.72f, Color = Color.FromArgb(255, 252, 210, 178) },
                new() { Position = 1.0f, Color = Color.FromArgb(255, 164, 212, 248) }
            };
            using var bg = new CanvasLinearGradientBrush(ds, stops)
            {
                StartPoint = new Vector2(0, 0),
                EndPoint = new Vector2(w, h)
            };
            ds.FillRectangle(0, 0, w, h, bg);

            DrawRadialRibbon(ds, w * 0.16f, h * 0.22f, w * 0.48f, h * 0.40f, Color.FromArgb(180, 42, 148, 255));
            DrawRadialRibbon(ds, w * 0.84f, h * 0.26f, w * 0.46f, h * 0.42f, Color.FromArgb(175, 255, 128, 92));
            DrawRadialRibbon(ds, w * 0.56f, h * 0.82f, w * 0.54f, h * 0.44f, Color.FromArgb(175, 58, 192, 182));
            DrawRadialRibbon(ds, w * 0.20f, h * 0.84f, w * 0.42f, h * 0.36f, Color.FromArgb(160, 255, 198, 72));

            // Crisp diagonal & sinusoidal desktop contours so 58dp bevel refraction bends visibly across pill walls
            DrawWaveStrand(ds, w, h, yRatio: 0.24f, amp: 24f, freq: 2.0f, phase: 0.2f, Color.FromArgb(150, 24, 114, 232), 6.0f);
            DrawWaveStrand(ds, w, h, yRatio: 0.50f, amp: 30f, freq: 1.8f, phase: 1.5f, Color.FromArgb(140, 246, 110, 74), 6.5f);
            DrawWaveStrand(ds, w, h, yRatio: 0.76f, amp: 22f, freq: 2.3f, phase: 2.8f, Color.FromArgb(145, 20, 162, 152), 5.5f);
        }
    }

    private static void DrawRadialRibbon(
        CanvasDrawingSession ds,
        float cx,
        float cy,
        float rx,
        float ry,
        Color centerColor)
    {
        using var brush = new CanvasRadialGradientBrush(ds, centerColor, Color.FromArgb(0, centerColor.R, centerColor.G, centerColor.B))
        {
            Center = new Vector2(cx, cy),
            RadiusX = Math.Max(10f, rx),
            RadiusY = Math.Max(10f, ry)
        };
        ds.FillEllipse(cx, cy, rx, ry, brush);
    }

    private static void DrawWaveStrand(
        CanvasDrawingSession ds,
        float w,
        float h,
        float yRatio,
        float amp,
        float freq,
        float phase,
        Color color,
        float strokeWidth)
    {
        using var pb = new CanvasPathBuilder(ds);
        const int steps = 40;
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            float px = t * w;
            float py = h * yRatio + MathF.Sin(t * MathF.PI * 2f * freq + phase) * amp;
            if (i == 0)
            {
                pb.BeginFigure(px, py);
            }
            else
            {
                pb.AddLine(px, py);
            }
        }

        pb.EndFigure(CanvasFigureLoop.Open);
        using CanvasGeometry geom = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(geom, color, strokeWidth);
    }

    private static byte[]? LoadEmbeddedShaderBytes()
    {
        try
        {
            Assembly asm = typeof(Win2dLiquidGlassRenderer).Assembly;
            using Stream? stream = asm.GetManifestResourceStream(ShaderResourceName);
            if (stream is null)
            {
                return null;
            }

            using var ms = new MemoryStream((int)stream.Length);
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Win2dLiquidGlassRenderer", "Failed reading embedded LiquidGlass.bin resource.", ex);
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ResetDeviceResources();
    }
}
