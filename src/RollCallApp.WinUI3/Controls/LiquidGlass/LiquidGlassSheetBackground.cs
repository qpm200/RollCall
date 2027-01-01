#nullable enable
using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Windowing;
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
/// cached hollow cutout shadow, and 0.67dp lateral hairline) shared by RosterManagerWindow,
/// LeaderboardWindow, ChangeTitleWindow, and RollCallDialogWindow in Apple Liquid Glass mode.
/// Tracks AppWindow.Changed so dragging a child window refreshes live desktop refraction immediately,
/// and exposes SDF HitTestSheet for 14dp transparent outer shadow margin click-through.
/// </summary>
public sealed class LiquidGlassSheetBackground : Grid
{
    private readonly CanvasControl _canvas;
    private readonly Win2dLiquidGlassRenderer _renderer = new();
    private readonly DispatcherTimer _refreshTimer;
    private DesktopBackdropSampler? _sampler;
    private Window? _hostWindow;
    private bool _isActive;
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

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _refreshTimer.Tick += OnRefreshTimerTick;
    }

    public void AttachWindow(Window window)
    {
        if (ReferenceEquals(_hostWindow, window) && _sampler is not null)
        {
            return;
        }

        DetachHostWindowEvents();
        _hostWindow = window;
        _sampler?.Dispose();
        _sampler = new DesktopBackdropSampler(window);

        try
        {
            window.AppWindow.Changed += OnHostWindowChanged;
        }
        catch
        {
            // Ignore if AppWindow unavailable during shutdown.
        }

        SyncSamplerState();
        RefreshSurface();
    }

    public void SetActive(bool active)
    {
        if (_isActive == active)
        {
            return;
        }

        _isActive = active;
        SyncSamplerState();
        if (active)
        {
            RefreshSurface();
        }
    }

    public void ApplyTheme(bool isDark, bool liveRefraction)
    {
        _isDark = isDark;
        _liveRefraction = liveRefraction;
        SyncSamplerState();
        if (_isActive || _showPreviewWallpaper)
        {
            _canvas.Invalidate();
        }
    }

    public void SetPreviewWallpaper(bool enabled)
    {
        _showPreviewWallpaper = enabled;
        SyncSamplerState();
        _canvas.Invalidate();
    }

    public void RefreshSurface()
    {
        if (!_disposed && (_isActive || _showPreviewWallpaper))
        {
            if (_liveRefraction && !_showPreviewWallpaper)
            {
                _sampler?.TryRefresh(highFrequency: true, force: true);
            }

            _canvas.Invalidate();
        }
    }

    /// <summary>
    /// Exact SDF hit test against the rounded sheet panel so clicks in the 14dp transparent outer
    /// shadow buffer click straight through to the underlying desktop/window.
    /// </summary>
    public bool HitTestSheet(Point dipPoint)
    {
        double w = ActualWidth > 16.0 ? ActualWidth : _canvas.ActualWidth;
        double h = ActualHeight > 16.0 ? ActualHeight : _canvas.ActualHeight;
        if (w <= 16.0 || h <= 16.0)
        {
            return true;
        }

        double m = _panelMarginDip;
        var panelRect = new GlassRoundedRect(m, m, Math.Max(16.0, w - m * 2.0), Math.Max(16.0, h - m * 2.0), _cornerRadiusDip);
        return panelRect.ContainsPoint(dipPoint.X, dipPoint.Y, padding: 2.0);
    }

    public void Cleanup()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _isActive = false;
        _refreshTimer.Stop();
        _refreshTimer.Tick -= OnRefreshTimerTick;
        DetachHostWindowEvents();
        _sampler?.Dispose();
        _sampler = null;

        _renderer.Dispose();
        _canvas.Draw -= OnCanvasDraw;
        _canvas.RemoveFromVisualTree();
    }

    private void SyncSamplerState()
    {
        bool enableCapture = !_disposed && _isActive && _liveRefraction && !_showPreviewWallpaper;
        _sampler?.SetCaptureExclusionEnabled(enableCapture);
        if (enableCapture)
        {
            if (!_refreshTimer.IsEnabled)
            {
                _refreshTimer.Start();
            }
        }
        else if (_refreshTimer.IsEnabled)
        {
            _refreshTimer.Stop();
        }
    }

    private void OnRefreshTimerTick(object? sender, object e)
    {
        if (_disposed || !_isActive || !_liveRefraction || _showPreviewWallpaper)
        {
            _refreshTimer.Stop();
            return;
        }

        _canvas.Invalidate();
    }

    private void DetachHostWindowEvents()
    {
        if (_hostWindow is null)
        {
            return;
        }

        try
        {
            _hostWindow.AppWindow.Changed -= OnHostWindowChanged;
        }
        catch
        {
            // Host window already closed.
        }
    }

    private void OnHostWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_disposed || !_isActive)
        {
            return;
        }

        if (args.DidPositionChange || args.DidSizeChange || args.DidVisibilityChange)
        {
            if (_liveRefraction && !_showPreviewWallpaper)
            {
                _sampler?.TryRefresh(highFrequency: true, force: true);
            }

            _canvas.Invalidate();
        }
    }

    private void OnCanvasDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_disposed || (!_isActive && !_showPreviewWallpaper))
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
/// zero-allocation persistent brushes, full keyboard accessibility (IsTabStop, Space/Enter, focus ring),
/// and crisp iOS 27 lateral hairline for child sheets and dialogs.
/// </summary>
public sealed class IosGlassPillButton : Grid
{
    private readonly Border _focusRing;
    private readonly Border _shell;
    private readonly Border _specularRim;
    private readonly ContentPresenter _presenter;
    private readonly CompositeTransform _transform = new();
    private readonly SolidColorBrush _shellFillBrush = new(Colors.Transparent);
    private readonly SolidColorBrush _shellBorderBrush = new(Colors.Transparent);
    private readonly SolidColorBrush _rimBorderBrush = new(Colors.Transparent);
    private readonly SolidColorBrush _focusRingBrush = new(Color.FromArgb(200, 0, 122, 255));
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
            _focusRing.CornerRadius = new CornerRadius(value + 2.5);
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
        IsTabStop = true;
        UseSystemFocusVisuals = false;

        _focusRing = new Border
        {
            Margin = new Thickness(-2.5),
            CornerRadius = new CornerRadius(_cornerRadius + 2.5),
            BorderThickness = new Thickness(2.0),
            BorderBrush = _focusRingBrush,
            Opacity = 0.0,
            IsHitTestVisible = false
        };
        _shell = new Border
        {
            CornerRadius = new CornerRadius(_cornerRadius),
            BorderThickness = new Thickness(0.8),
            Background = _shellFillBrush,
            BorderBrush = _shellBorderBrush
        };
        _specularRim = new Border
        {
            CornerRadius = new CornerRadius(_cornerRadius - 0.8),
            BorderThickness = new Thickness(1.0),
            BorderBrush = _rimBorderBrush,
            Margin = new Thickness(0.8),
            IsHitTestVisible = false
        };
        _presenter = new ContentPresenter
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        Children.Add(_focusRing);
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
            if (!_isEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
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
            if (_isEnabled && pt.X >= -4 && pt.X <= ActualWidth + 4 && pt.Y >= -4 && pt.Y <= ActualHeight + 4)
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
        KeyDown += (_, e) =>
        {
            if (_isEnabled && e.Key is Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Enter)
            {
                PlayPressPulse();
                Click?.Invoke(this, new RoutedEventArgs());
                e.Handled = true;
            }
        };
        GotFocus += (_, _) => _focusRing.Opacity = FocusState == FocusState.Keyboard ? 0.92 : 0.0;
        LostFocus += (_, _) => _focusRing.Opacity = 0.0;
        Unloaded += (_, _) => StopLoop();

        UpdateVisualBrushes();
    }

    private bool _isEnabled = true;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
            {
                return;
            }

            _isEnabled = value;
            IsHitTestVisible = value;
            IsTabStop = value;
            Opacity = value ? 1.0 : 0.44;
            if (!value)
            {
                _isPressed = false;
                _isPointerOver = false;
                TriggerSwell(0.0);
                UpdateVisualBrushes();
            }
        }
    }

    public void PlayPressPulse()
    {
        if (!_isEnabled || !UiMotion.IsEnabled)
        {
            return;
        }

        _swellSpring.AddImpulse(5.5);
        TriggerSwell(0.0);
    }

    public void ApplyTheme(bool isDark)
    {
        _isDark = isDark;
        _focusRingBrush.Color = isDark ? Color.FromArgb(220, 64, 156, 255) : Color.FromArgb(200, 0, 118, 255);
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

        _shellFillBrush.Color = fill;
        _shellBorderBrush.Color = _isDark
            ? Color.FromArgb(95, 0, 0, 0)
            : Color.FromArgb(46, 20, 30, 50);
        _rimBorderBrush.Color = _isDark
            ? Color.FromArgb(_isPressed ? (byte)145 : (byte)86, 255, 255, 255)
            : Color.FromArgb(_isPressed ? (byte)230 : (byte)185, 255, 255, 255);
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

    private void StopLoop()
    {
        if (_isRendering)
        {
            CompositionTarget.Rendering -= OnTick;
            _isRendering = false;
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
            StopLoop();
        }
    }

    private void ApplySwell(double sw)
    {
        double scaleX = 1.0 + 0.075 * sw;
        double scaleY = 1.0 + 0.095 * sw;
        _transform.ScaleX = scaleX;
        _transform.ScaleY = scaleY;
    }
}
