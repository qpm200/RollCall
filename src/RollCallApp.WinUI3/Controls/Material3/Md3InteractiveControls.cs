#nullable enable
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using Windows.Foundation;

namespace RollCallApp.WinUI3.Controls.Material3;

/// <summary>
/// Material 3 Expressive flat pill / tonal / icon button featuring pointer-origin Ink Ripple,
/// SpatialFast corner-radius morphing on press (e.g. 22dp -> 13dp), and press state notification
/// so connected sibling buttons can respond elastically.
/// </summary>
public sealed class Md3RippleButton : UserControl
{
    private readonly Border _chrome = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Grid _surface = new();
    private readonly Border _stateOverlay = new() { Opacity = 0.0, IsHitTestVisible = false };
    private readonly Canvas _rippleLayer = new() { IsHitTestVisible = false };
    private readonly ContentPresenter _presenter = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly Stopwatch _clock = new();
    private readonly Md3SpringState _radiusSpring = new(Md3SpringState.SpatialFast, 22.0);
    private double _lastTickSec;
    private bool _isRendering;
    private bool _isPointerOver;
    private bool _isPressed;
    private double _restingCornerRadius = 22.0;
    private double _pressedCornerRadius = 13.0;
    private Brush? _enabledBackground;
    private Brush? _disabledBackground;
    private Brush? _rippleBrush;

    public event EventHandler? Click;
    public event Action<bool>? PressedStateChanged;

    public object? ButtonContent
    {
        get => _presenter.Content;
        set => _presenter.Content = value;
    }

    public Thickness ButtonPadding
    {
        get => _presenter.Margin;
        set => _presenter.Margin = value;
    }

    public HorizontalAlignment ButtonHorizontalContentAlignment
    {
        get => _presenter.HorizontalAlignment;
        set => _presenter.HorizontalAlignment = value;
    }

    public Brush? SurfaceFill
    {
        get => _enabledBackground ?? _chrome.Background;
        set
        {
            _enabledBackground = value;
            UpdateVisualOpacity();
        }
    }

    public double RestingCornerRadius
    {
        get => _restingCornerRadius;
        set
        {
            _restingCornerRadius = Math.Max(0.0, value);
            if (!_isPressed)
            {
                _radiusSpring.Target = _restingCornerRadius;
                if (!UiMotion.IsEnabled || !IsLoaded)
                {
                    _radiusSpring.Snap(_restingCornerRadius);
                    ApplyRadius(_restingCornerRadius);
                }
                else
                {
                    StartSpringLoop();
                }
            }
        }
    }

    public double PressedCornerRadius
    {
        get => _pressedCornerRadius;
        set => _pressedCornerRadius = Math.Max(0.0, value);
    }

    public Md3RippleButton()
    {
        _chrome.CornerRadius = new CornerRadius(22);
        _surface.Children.Add(_stateOverlay);
        _surface.Children.Add(_rippleLayer);
        _surface.Children.Add(_presenter);
        _chrome.Child = _surface;
        Content = _chrome;

        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        PointerPressed += OnPointerPressed;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerCanceled;
        PointerCaptureLost += OnPointerCaptureLost;
        IsEnabledChanged += (_, _) => UpdateVisualOpacity();
        SizeChanged += (_, _) => UpdateClip();
        Unloaded += (_, _) => StopSpringLoop();
    }

    public void ApplyColors(Brush background, Brush rippleInk, Brush stateTint, Brush? disabledBackground = null)
    {
        _enabledBackground = background;
        _disabledBackground = disabledBackground;
        _rippleBrush = rippleInk;
        _stateOverlay.Background = stateTint;
        UpdateVisualOpacity();
    }

    private void UpdateVisualOpacity()
    {
        if (IsEnabled)
        {
            Opacity = 1.0;
            _presenter.Opacity = 1.0;
            if (_enabledBackground is not null)
            {
                _chrome.Background = _enabledBackground;
            }
        }
        else
        {
            if (_disabledBackground is not null)
            {
                Opacity = 1.0;
                _chrome.Background = _disabledBackground;
                _presenter.Opacity = 0.42;
            }
            else
            {
                Opacity = 0.38;
                _presenter.Opacity = 1.0;
            }

            SetPressed(false);
            _isPointerOver = false;
            _stateOverlay.Opacity = 0.0;
        }
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!IsEnabled) return;
        _isPointerOver = true;
        _stateOverlay.Opacity = 0.7;
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOver = false;
        if (!_isPressed)
        {
            _stateOverlay.Opacity = 0.0;
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        CapturePointer(e.Pointer);
        SetPressed(true);
        _stateOverlay.Opacity = 1.0;
        SpawnInkRipple(e.GetCurrentPoint(_surface).Position);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        bool wasPressed = _isPressed;
        ReleasePointerCapture(e.Pointer);
        SetPressed(false);
        _stateOverlay.Opacity = _isPointerOver ? 0.7 : 0.0;

        if (wasPressed && IsEnabled)
        {
            Point pt = e.GetCurrentPoint(this).Position;
            if (pt.X >= -4 && pt.Y >= -4 && pt.X <= ActualWidth + 4 && pt.Y <= ActualHeight + 4)
            {
                Click?.Invoke(this, EventArgs.Empty);
            }
        }

        e.Handled = true;
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        SetPressed(false);
        _stateOverlay.Opacity = 0.0;
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        SetPressed(false);
        _stateOverlay.Opacity = _isPointerOver ? 0.7 : 0.0;
    }

    private void SetPressed(bool pressed)
    {
        if (_isPressed == pressed)
        {
            return;
        }

        _isPressed = pressed;
        double targetRadius = pressed ? _pressedCornerRadius : _restingCornerRadius;
        _radiusSpring.Target = targetRadius;
        if (!UiMotion.IsEnabled || !IsLoaded)
        {
            _radiusSpring.Snap(targetRadius);
            ApplyRadius(targetRadius);
        }
        else
        {
            StartSpringLoop();
        }

        PressedStateChanged?.Invoke(pressed);
    }

    private void SpawnInkRipple(Point origin)
    {
        if (!UiMotion.IsEnabled || ActualWidth <= 1 || ActualHeight <= 1)
        {
            return;
        }

        double diameter = Math.Max(ActualWidth, ActualHeight) * 2.15;
        var transform = new CompositeTransform { ScaleX = 0.0, ScaleY = 0.0 };
        var wave = new Ellipse
        {
            Width = diameter,
            Height = diameter,
            Fill = _rippleBrush ?? new SolidColorBrush(Colors.White),
            Opacity = 0.18,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = transform,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(wave, origin.X - diameter * 0.5);
        Canvas.SetTop(wave, origin.Y - diameter * 0.5);
        _rippleLayer.Children.Add(wave);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();
        var dur = TimeSpan.FromMilliseconds(420);

        var sx = new DoubleAnimation { From = 0.0, To = 1.0, Duration = dur, EasingFunction = ease };
        Storyboard.SetTarget(sx, transform);
        Storyboard.SetTargetProperty(sx, "ScaleX");

        var sy = new DoubleAnimation { From = 0.0, To = 1.0, Duration = dur, EasingFunction = ease };
        Storyboard.SetTarget(sy, transform);
        Storyboard.SetTargetProperty(sy, "ScaleY");

        var op = new DoubleAnimation { From = 0.18, To = 0.0, Duration = dur, EasingFunction = ease };
        Storyboard.SetTarget(op, wave);
        Storyboard.SetTargetProperty(op, "Opacity");

        sb.Children.Add(sx);
        sb.Children.Add(sy);
        sb.Children.Add(op);
        sb.Completed += (_, _) => _rippleLayer.Children.Remove(wave);
        sb.Begin();
    }

    private void StartSpringLoop()
    {
        if (_isRendering) return;
        _clock.Restart();
        _lastTickSec = 0.0;
        _isRendering = true;
        CompositionTarget.Rendering += OnSpringTick;
    }

    private void StopSpringLoop()
    {
        if (!_isRendering) return;
        CompositionTarget.Rendering -= OnSpringTick;
        _isRendering = false;
    }

    private readonly RectangleGeometry _rippleClip = new();

    private void OnSpringTick(object? sender, object e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTickSec, 0.001, 0.025);
        _lastTickSec = now;
        double val = Math.Max(0.0, _radiusSpring.Step(dt));
        ApplyRadius(val);
        if (_radiusSpring.IsSettled(0.05, 0.2))
        {
            ApplyRadius(_radiusSpring.Target);
            StopSpringLoop();
        }
    }

    private void ApplyRadius(double r)
    {
        double maxR = ActualHeight > 1 ? ActualHeight * 0.5 : 22.0;
        double clamped = Math.Clamp(r, 0.0, maxR);
        var cr = new CornerRadius(clamped);
        _chrome.CornerRadius = cr;
        _stateOverlay.CornerRadius = cr;
    }

    private void UpdateClip()
    {
        if (ActualWidth > 0 && ActualHeight > 0)
        {
            _rippleClip.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
            if (!ReferenceEquals(_rippleLayer.Clip, _rippleClip))
            {
                _rippleLayer.Clip = _rippleClip;
            }
        }
    }
}

/// <summary>
/// 8-lobed Cookie reset button (MaterialShapeKind.Cookie8Sided) with playful hover/press spring rotation.
/// </summary>
public sealed class Md3CookieResetButton : UserControl
{
    private readonly Grid _root = new() { Width = 44, Height = 44, Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Md3ShapeHost _cookieBg = new() { Width = 44, Height = 44, RadiusRatio = 0.43 };
    private readonly FontIcon _icon = new()
    {
        Glyph = "\uE72C",
        FontSize = 16,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false
    };

    private bool _isPressed;
    public event EventHandler? Click;

    public Md3CookieResetButton()
    {
        Width = 44;
        Height = 44;
        _cookieBg.SetStaticShape(MaterialShapeKind.Cookie8Sided);
        _root.Children.Add(_cookieBg);
        _root.Children.Add(_icon);
        Content = _root;

        PointerEntered += (_, _) =>
        {
            if (IsEnabled) _cookieBg.SetTargetRotation(0.38);
        };
        PointerExited += (_, _) =>
        {
            if (!_isPressed) _cookieBg.SetTargetRotation(0.0);
        };
        PointerPressed += (_, e) =>
        {
            if (!IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            CapturePointer(e.Pointer);
            _isPressed = true;
            _cookieBg.SetTargetRotation(0.78);
            e.Handled = true;
        };
        PointerReleased += (_, e) =>
        {
            bool wasPressed = _isPressed;
            ReleasePointerCapture(e.Pointer);
            _isPressed = false;
            _cookieBg.SetTargetRotation(0.0);
            if (wasPressed && IsEnabled)
            {
                Point p = e.GetCurrentPoint(this).Position;
                if (p.X >= -4 && p.Y >= -4 && p.X <= ActualWidth + 4 && p.Y <= ActualHeight + 4)
                {
                    Click?.Invoke(this, EventArgs.Empty);
                }
            }

            e.Handled = true;
        };
        PointerCanceled += (_, _) => { _isPressed = false; _cookieBg.SetTargetRotation(0.0); };
        IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1.0 : 0.36;
    }

    public void ApplyTheme(Md3ThemeBrushes brushes)
    {
        _cookieBg.ShapeFill = brushes.SecondaryContainer;
        _icon.Foreground = brushes.OnSecondaryContainer;
    }
}

/// <summary>
/// Material 3 Expressive FilterChip whose CornerRadius springs dynamically between 8dp (unselected)
/// and 18dp (selected) with clean tonal fill swap.
/// </summary>
public sealed class Md3FilterChip : UserControl
{
    private readonly Md3RippleButton _btn = new()
    {
        Height = 32,
        RestingCornerRadius = 8.0,
        PressedCornerRadius = 14.0,
        ButtonPadding = new Thickness(14, 0, 14, 0)
    };

    private readonly TextBlock _label = new()
    {
        FontSize = 12.5,
        FontWeight = FontWeights.Medium,
        VerticalAlignment = VerticalAlignment.Center
    };

    private bool _isSelected;
    private Md3ThemeBrushes? _brushes;

    public event EventHandler? Click;

    public string Text
    {
        get => _label.Text;
        set => _label.Text = value;
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            UpdateVisuals();
        }
    }

    public Md3FilterChip()
    {
        _btn.ButtonContent = _label;
        _btn.Click += (s, e) => Click?.Invoke(this, EventArgs.Empty);
        Content = _btn;
    }

    public void ApplyTheme(Md3ThemeBrushes brushes)
    {
        _brushes = brushes;
        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        _btn.RestingCornerRadius = _isSelected ? 18.0 : 8.0;
        _label.FontWeight = _isSelected ? FontWeights.SemiBold : FontWeights.Medium;
        if (_brushes is null) return;

        if (_isSelected)
        {
            _btn.ApplyColors(_brushes.PrimaryContainer, _brushes.OnPrimaryContainer, _brushes.SubtleHover);
            _label.Foreground = _brushes.OnPrimaryContainer;
        }
        else
        {
            _btn.ApplyColors(_brushes.SurfaceHighest, _brushes.OnSurfaceVariant, _brushes.SubtleHover);
            _label.Foreground = _brushes.OnSurfaceVariant;
        }
    }
}

/// <summary>
/// Authentic Material 3 Expressive 52x32 Switch with thumb diameter morph (18dp <-> 24dp, widening on press)
/// and inner cross/check glyph swap (× <-> ✓).
/// </summary>
public sealed class Md3Switch : UserControl
{
    private readonly Border _track = new()
    {
        Width = 52,
        Height = 32,
        CornerRadius = new CornerRadius(16),
        BorderThickness = new Thickness(2)
    };

    private readonly Canvas _canvas = new() { Width = 48, Height = 28 };
    private readonly Border _thumb = new()
    {
        Width = 18,
        Height = 18,
        CornerRadius = new CornerRadius(12)
    };
    private readonly FontIcon _glyph = new()
    {
        Glyph = "\uE711", // ×
        FontSize = 10,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly Stopwatch _clock = new();
    private readonly Md3SpringState _posSpring = new(Md3SpringState.SpatialFast, 0.0);
    private double _lastTickSec;
    private bool _isRendering;
    private bool _isOn;
    private bool _isPressed;
    private Md3ThemeBrushes? _brushes;

    public event Action<bool>? Toggled;

    public bool IsOn
    {
        get => _isOn;
        set => SetIsOn(value, animate: IsLoaded && UiMotion.IsEnabled);
    }

    public Md3Switch()
    {
        Width = 52;
        Height = 32;
        _thumb.Child = _glyph;
        _canvas.Children.Add(_thumb);
        _track.Child = _canvas;
        Content = _track;

        PointerPressed += (_, e) =>
        {
            if (!IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            CapturePointer(e.Pointer);
            _isPressed = true;
            UpdateThumbGeometry();
            e.Handled = true;
        };
        PointerReleased += (_, e) =>
        {
            bool wasPressed = _isPressed;
            ReleasePointerCapture(e.Pointer);
            _isPressed = false;
            if (wasPressed && IsEnabled)
            {
                SetIsOn(!_isOn, animate: UiMotion.IsEnabled);
                Toggled?.Invoke(_isOn);
            }
            else
            {
                UpdateThumbGeometry();
            }

            e.Handled = true;
        };
        PointerCanceled += (_, _) => { _isPressed = false; UpdateThumbGeometry(); };
        Unloaded += (_, _) => StopLoop();
        UpdateThumbGeometry();
    }

    public void SetIsOn(bool on, bool animate)
    {
        _isOn = on;
        _glyph.Glyph = on ? "\uE73E" : "\uE711"; // ✓ vs ×
        _posSpring.Target = on ? 1.0 : 0.0;
        if (!animate || !IsLoaded)
        {
            _posSpring.Snap(_posSpring.Target);
            UpdateColors();
            UpdateThumbGeometry();
            return;
        }

        UpdateColors();
        StartLoop();
    }

    public void ApplyTheme(Md3ThemeBrushes brushes)
    {
        _brushes = brushes;
        UpdateColors();
    }

    private void UpdateColors()
    {
        if (_brushes is null) return;
        if (_isOn)
        {
            _track.Background = _brushes.Primary;
            _track.BorderBrush = _brushes.Primary;
            _thumb.Background = _brushes.OnPrimary;
            _glyph.Foreground = _brushes.Primary;
        }
        else
        {
            _track.Background = _brushes.SurfaceHighest;
            _track.BorderBrush = _brushes.OnSurfaceVariant;
            _thumb.Background = _brushes.OnSurfaceVariant;
            _glyph.Foreground = _brushes.SurfaceHighest;
        }
    }

    private void StartLoop()
    {
        if (_isRendering) return;
        _clock.Restart();
        _lastTickSec = 0.0;
        _isRendering = true;
        CompositionTarget.Rendering += OnTick;
    }

    private void StopLoop()
    {
        if (!_isRendering) return;
        CompositionTarget.Rendering -= OnTick;
        _isRendering = false;
    }

    private void OnTick(object? sender, object e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTickSec, 0.001, 0.04);
        _lastTickSec = now;
        _posSpring.Step(dt);
        UpdateThumbGeometry();
        if (_posSpring.IsSettled(0.002, 0.02))
        {
            _posSpring.Snap(_posSpring.Target);
            UpdateThumbGeometry();
            StopLoop();
        }
    }

    private void UpdateThumbGeometry()
    {
        double p = Math.Clamp(_posSpring.Value, 0.0, 1.0);
        double baseSize = 18.0 + 6.0 * p;
        double w = _isPressed ? 26.0 : baseSize;
        double h = _isPressed ? 22.0 : baseSize;
        _thumb.Width = w;
        _thumb.Height = h;
        _thumb.CornerRadius = new CornerRadius(Math.Min(w, h) * 0.5);
        _glyph.FontSize = p > 0.5 ? 12.0 : 9.5;

        double leftOff = 5.0 + (22.0 - 5.0) * p;
        if (_isPressed && p > 0.5)
        {
            leftOff -= 2.0;
        }

        double clampedLeft = Math.Clamp(leftOff, 2.0, 46.0 - w);
        Canvas.SetLeft(_thumb, clampedLeft);
        Canvas.SetTop(_thumb, (28.0 - h) * 0.5);
    }
}
