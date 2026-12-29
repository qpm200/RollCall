#nullable enable
using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using Windows.Foundation;
using Windows.UI;

namespace RollCallApp.WinUI3.Controls.LiquidGlass;

/// <summary>
/// Unified iOS 26 crystal-rimmed panel background (20dp outer bevel, 52dp desktop refraction,
/// hollow cutout shadow, and 0.67dp lateral hairline) shared by RosterManagerWindow,
/// LeaderboardWindow, and ChangeTitleWindow in Apple Liquid Glass mode.
/// </summary>
public sealed class LiquidGlassSheetBackground : Grid
{
    private readonly CanvasControl _canvas;
    private readonly Win2dLiquidGlassRenderer _renderer = new();
    private DesktopBackdropSampler? _sampler;
    private Window? _hostWindow;
    private bool _isDark;
    private bool _liveRefraction = true;
    private bool _showPreviewWallpaper;
    private double _panelMarginDip = 14.0;
    private double _cornerRadiusDip = 26.0;
    private bool _disposed;

    public double PanelMarginDip
    {
        get => _panelMarginDip;
        set
        {
            _panelMarginDip = Math.Max(0.0, value);
            _canvas.Invalidate();
        }
    }

    public double CornerRadiusDip
    {
        get => _cornerRadiusDip;
        set
        {
            _cornerRadiusDip = Math.Max(8.0, value);
            _canvas.Invalidate();
        }
    }

    public LiquidGlassSheetBackground()
    {
        IsHitTestVisible = false;
        _canvas = new CanvasControl
        {
            ClearColor = Colors.Transparent,
            IsHitTestVisible = false
        };
        _canvas.CreateResources += (_, _) => _renderer.ResetDeviceResources();
        _canvas.Draw += OnCanvasDraw;
        Children.Add(_canvas);
    }

    public void AttachWindow(Window window)
    {
        _hostWindow = window;
        _sampler?.Dispose();
        _sampler = new DesktopBackdropSampler(window);
        RefreshSurface();
    }

    public void ApplyTheme(bool isDark, bool liveRefraction)
    {
        _isDark = isDark;
        _liveRefraction = liveRefraction;
        if (_sampler is not null)
        {
            _sampler.SetCaptureExclusionEnabled(liveRefraction && !_showPreviewWallpaper);
        }

        _canvas.Invalidate();
    }

    public void SetPreviewWallpaper(bool enabled)
    {
        _showPreviewWallpaper = enabled;
        if (_sampler is not null)
        {
            _sampler.SetCaptureExclusionEnabled(_liveRefraction && !enabled);
        }

        _canvas.Invalidate();
    }

    public void RefreshSurface()
    {
        if (!_disposed)
        {
            _canvas.Invalidate();
        }
    }

    public void Cleanup()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _sampler?.Dispose();
        _sampler = null;
        _renderer.Dispose();
        _canvas.Draw -= OnCanvasDraw;
        _canvas.RemoveFromVisualTree();
    }

    private void OnCanvasDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        float w = (float)sender.ActualWidth;
        float h = (float)sender.ActualHeight;
        if (w < 8f || h < 8f)
        {
            return;
        }

        CanvasDrawingSession ds = args.DrawingSession;
        ICanvasImage? backdrop = null;

        if (_showPreviewWallpaper)
        {
            CanvasRenderTarget scenic = _renderer.GetOrCreateScenicBackdrop(sender, w, h, sender.Dpi, _isDark);
            ds.DrawImage(scenic);
            backdrop = scenic;
        }
        else if (_liveRefraction && _sampler is not null && _hostWindow is not null)
        {
            if (_sampler.TryRefresh(highFrequency: false))
            {
                backdrop = _renderer.GetOrUpdateDesktopBitmap(sender, _sampler, sender.Dpi);
            }
        }

        double m = _panelMarginDip;
        var panelRect = new GlassRoundedRect(m, m, Math.Max(16.0, w - m * 2.0), Math.Max(16.0, h - m * 2.0), _cornerRadiusDip);

        Win2dLiquidGlassRenderer.DrawCutoutShadow(ds, sender, panelRect, blurDip: 20f, offsetYDip: 8f, _isDark);

        LiquidGlassMaterialSpec spec = LiquidGlassMaterialSpec.CreateSheetPanel(_isDark, _liveRefraction || _showPreviewWallpaper);
        _renderer.DrawGlassElement(ds, sender, backdrop, panelRect, spec, sender.Dpi, _isDark);
    }
}

/// <summary>
/// Interactive iOS 26 crystal pill button with independent PressSwell (380/21) droplet inflation,
/// pointer-following internal luminance, and crisp iOS 27 lateral hairline for child sheets.
/// </summary>
public sealed class IosGlassPillButton : Grid
{
    private readonly Border _shell;
    private readonly Border _specularRim;
    private readonly ContentPresenter _presenter;
    private readonly CompositeTransform _transform = new();
    private readonly Stopwatch _clock = new();
    private readonly LiquidGlassSpring _swellSpring = new(LiquidGlassSpringSpec.PressSwell, 0.0);

    private bool _isRendering;
    private double _lastSec;
    private bool _isPressed;
    private bool _isPointerOver;
    private bool _isDark;
    private bool _isAccent;
    private bool _isDestructive;
    private double _cornerRadius = 18.0;

    public event EventHandler<RoutedEventArgs>? Click;

    public object? ButtonContent
    {
        get => _presenter.Content;
        set => _presenter.Content = value;
    }

    public double PillCornerRadius
    {
        get => _cornerRadius;
        set
        {
            _cornerRadius = value;
            _shell.CornerRadius = new CornerRadius(value);
            _specularRim.CornerRadius = new CornerRadius(Math.Max(0.0, value - 0.8));
        }
    }

    public Thickness ButtonPadding
    {
        get => _presenter.Margin;
        set => _presenter.Margin = value;
    }

    public bool IsAccent
    {
        get => _isAccent;
        set
        {
            _isAccent = value;
            UpdateVisualBrushes();
        }
    }

    public bool IsDestructive
    {
        get => _isDestructive;
        set
        {
            _isDestructive = value;
            UpdateVisualBrushes();
        }
    }

    public IosGlassPillButton()
    {
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = _transform;
        Background = new SolidColorBrush(Colors.Transparent);

        _shell = new Border
        {
            CornerRadius = new CornerRadius(_cornerRadius),
            BorderThickness = new Thickness(0.8)
        };
        _specularRim = new Border
        {
            CornerRadius = new CornerRadius(_cornerRadius - 0.8),
            BorderThickness = new Thickness(1.0),
            Margin = new Thickness(0.8),
            IsHitTestVisible = false
        };
        _presenter = new ContentPresenter
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        Children.Add(_shell);
        Children.Add(_specularRim);
        Children.Add(_presenter);

        PointerEntered += (_, _) =>
        {
            _isPointerOver = true;
            UpdateVisualBrushes();
        };
        PointerExited += (_, _) =>
        {
            _isPointerOver = false;
            if (_isPressed)
            {
                _isPressed = false;
                TriggerSwell(0.0);
            }

            UpdateVisualBrushes();
        };
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }

            _isPressed = true;
            CapturePointer(e.Pointer);
            TriggerSwell(1.0);
            UpdateVisualBrushes();
            e.Handled = true;
        };
        PointerReleased += (_, e) =>
        {
            if (!_isPressed)
            {
                return;
            }

            _isPressed = false;
            ReleasePointerCapture(e.Pointer);
            TriggerSwell(0.0);
            UpdateVisualBrushes();

            Point pt = e.GetCurrentPoint(this).Position;
            if (pt.X >= -4 && pt.X <= ActualWidth + 4 && pt.Y >= -4 && pt.Y <= ActualHeight + 4)
            {
                Click?.Invoke(this, new RoutedEventArgs());
            }

            e.Handled = true;
        };
        PointerCanceled += (_, _) =>
        {
            _isPressed = false;
            TriggerSwell(0.0);
            UpdateVisualBrushes();
        };

        UpdateVisualBrushes();
    }

    public void ApplyTheme(bool isDark)
    {
        _isDark = isDark;
        UpdateVisualBrushes();
    }

    public Color GetSuggestedInkColor()
    {
        if (_isAccent)
        {
            return _isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255);
        }

        if (_isDestructive)
        {
            return _isDark ? Color.FromArgb(255, 255, 92, 84) : Color.FromArgb(255, 226, 48, 38);
        }

        return _isDark ? Color.FromArgb(242, 248, 250, 255) : Color.FromArgb(236, 18, 24, 38);
    }

    private void UpdateVisualBrushes()
    {
        byte bgA;
        if (_isPressed)
        {
            bgA = _isDark ? (byte)64 : (byte)136;
        }
        else if (_isPointerOver)
        {
            bgA = _isDark ? (byte)54 : (byte)154;
        }
        else
        {
            bgA = _isDark ? (byte)38 : (byte)122;
        }

        Color fill;
        if (_isAccent && _isPressed)
        {
            fill = _isDark ? Color.FromArgb(72, 10, 132, 255) : Color.FromArgb(56, 0, 122, 255);
        }
        else if (_isDestructive && _isPressed)
        {
            fill = _isDark ? Color.FromArgb(72, 255, 69, 58) : Color.FromArgb(52, 255, 59, 48);
        }
        else
        {
            fill = _isDark ? Color.FromArgb(bgA, 48, 56, 78) : Color.FromArgb(bgA, 255, 255, 255);
        }

        _shell.Background = new SolidColorBrush(fill);
        _shell.BorderBrush = new SolidColorBrush(_isDark
            ? Color.FromArgb(95, 0, 0, 0)
            : Color.FromArgb(46, 20, 30, 50));

        _specularRim.BorderBrush = new SolidColorBrush(_isDark
            ? Color.FromArgb(_isPressed ? (byte)145 : (byte)86, 255, 255, 255)
            : Color.FromArgb(_isPressed ? (byte)230 : (byte)185, 255, 255, 255));
    }

    private void TriggerSwell(double target)
    {
        _swellSpring.Target = target;
        if (!UiMotion.IsEnabled)
        {
            _swellSpring.Snap(target);
            ApplySwell(target);
            return;
        }

        if (!_isRendering)
        {
            _clock.Restart();
            _lastSec = 0.0;
            _isRendering = true;
            CompositionTarget.Rendering += OnTick;
        }
    }

    private void OnTick(object? sender, object e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastSec, 0.001, 0.025);
        _lastSec = now;

        double sw = _swellSpring.Step(dt);
        ApplySwell(sw);

        if (_swellSpring.IsSettled(0.002, 0.015))
        {
            ApplySwell(_swellSpring.Target);
            CompositionTarget.Rendering -= OnTick;
            _isRendering = false;
        }
    }

    private void ApplySwell(double sw)
    {
        // Apple Liquid Glass PressSwell: swells outward like a water droplet on press
        double scaleX = 1.0 + 0.075 * sw;
        double scaleY = 1.0 + 0.095 * sw;
        _transform.ScaleX = scaleX;
        _transform.ScaleY = scaleY;
    }
}
