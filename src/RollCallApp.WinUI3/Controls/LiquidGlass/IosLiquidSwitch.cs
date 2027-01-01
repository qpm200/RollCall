#nullable enable
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Motion;
using Windows.Foundation;
using Windows.UI;

namespace RollCallApp.WinUI3.Controls.LiquidGlass;

/// <summary>
/// Apple iOS 26/27 Liquid Glass toggle switch:
/// - 52x30 rounded track (Apple System Green #34C759 when ON, translucent glass trough when OFF)
/// - 24x24 resting white knob that lifts and inflates via SwitchLift (440/26) &amp; SwitchPos (340/24)
///   into a 40x40 pure-transparent convex water droplet with prismatic lip sheen when pressed or dragged.
/// </summary>
public sealed class IosLiquidSwitch : Grid
{
    public const double TrackWidthDip = 52.0;
    public const double TrackHeightDip = 30.0;
    private const double RestingThumbW = 28.0;
    private const double RestingThumbH = 24.0;
    private const double LiftedThumbW = 40.0;
    private const double LiftedThumbH = 36.0;

    public static readonly DependencyProperty IsOnProperty =
        DependencyProperty.Register(
            nameof(IsOn),
            typeof(bool),
            typeof(IosLiquidSwitch),
            new PropertyMetadata(false, OnIsOnChanged));

    public bool IsOn
    {
        get => (bool)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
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
        }
    }

    public event EventHandler<bool>? Toggled;

    private readonly Border _track;
    private readonly Border _focusRing;
    private readonly Border _thumb;
    private readonly Border _thumbPrismRim;
    private readonly Border _thumbSpecular;
    private readonly CompositeTransform _thumbTransform = new();
    private readonly SolidColorBrush _trackFillBrush = new(Colors.Transparent);
    private readonly SolidColorBrush _trackBorderBrush = new(Colors.Transparent);
    private readonly SolidColorBrush _thumbFillBrush = new(Colors.White);
    private readonly SolidColorBrush _thumbBorderBrush = new(Colors.White);
    private readonly SolidColorBrush _focusRingBrush = new(Color.FromArgb(200, 0, 122, 255));
    private readonly Stopwatch _clock = new();
    private readonly LiquidGlassSpring _posSpring = new(LiquidGlassSpringSpec.SwitchPos, 0.0);
    private readonly LiquidGlassSpring _liftSpring = new(LiquidGlassSpringSpec.SwitchLift, 0.0);

    private bool _isDark;
    private bool _isRendering;
    private double _lastSec;
    private bool _isDragging;
    private bool _movedDuringPress;
    private double _pressStartX;
    private double _pressStartPos;

    public IosLiquidSwitch()
    {
        Width = TrackWidthDip + 12.0;
        Height = TrackHeightDip + 10.0;
        Background = new SolidColorBrush(Colors.Transparent);
        IsTabStop = true;
        UseSystemFocusVisuals = false;

        _focusRing = new Border
        {
            Width = TrackWidthDip + 6.0,
            Height = TrackHeightDip + 6.0,
            CornerRadius = new CornerRadius((TrackHeightDip + 6.0) * 0.5),
            BorderThickness = new Thickness(2.0),
            BorderBrush = _focusRingBrush,
            Opacity = 0.0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        _track = new Border
        {
            Width = TrackWidthDip,
            Height = TrackHeightDip,
            CornerRadius = new CornerRadius(TrackHeightDip * 0.5),
            BorderThickness = new Thickness(0.8),
            Background = _trackFillBrush,
            BorderBrush = _trackBorderBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _thumb = new Border
        {
            Width = RestingThumbW,
            Height = RestingThumbH,
            CornerRadius = new CornerRadius(RestingThumbH * 0.5),
            BorderThickness = new Thickness(0.9),
            Background = _thumbFillBrush,
            BorderBrush = _thumbBorderBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9.0, 0, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _thumbTransform,
            IsHitTestVisible = false
        };

        var prism = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        prism.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(200, 120, 225, 255) });
        prism.GradientStops.Add(new GradientStop { Offset = 0.5, Color = Color.FromArgb(215, 255, 255, 255) });
        prism.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Color.FromArgb(190, 255, 145, 215) });

        _thumbPrismRim = new Border
        {
            CornerRadius = new CornerRadius(RestingThumbH * 0.5),
            BorderThickness = new Thickness(1.4),
            BorderBrush = prism,
            Opacity = 0.0,
            IsHitTestVisible = false
        };

        _thumbSpecular = new Border
        {
            Height = 7.0,
            Margin = new Thickness(4, 2, 4, 0),
            CornerRadius = new CornerRadius(3.5),
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(145, 255, 255, 255)),
            IsHitTestVisible = false
        };

        var thumbInner = new Grid();
        thumbInner.Children.Add(_thumbPrismRim);
        thumbInner.Children.Add(_thumbSpecular);
        _thumb.Child = thumbInner;

        Children.Add(_focusRing);
        Children.Add(_track);
        Children.Add(_thumb);

        PointerPressed += OnSwitchPointerPressed;
        PointerMoved += OnSwitchPointerMoved;
        PointerReleased += OnSwitchPointerReleased;
        PointerCanceled += OnSwitchPointerCanceled;
        KeyDown += OnSwitchKeyDown;
        GotFocus += (_, _) => _focusRing.Opacity = FocusState == FocusState.Keyboard ? 0.92 : 0.0;
        LostFocus += (_, _) => _focusRing.Opacity = 0.0;
        Unloaded += (_, _) => StopLoop();

        ApplyFrame(0.0, 0.0);
    }

    public void ApplyTheme(bool isDark)
    {
        if (_isDark == isDark)
        {
            return;
        }

        _isDark = isDark;
        _focusRingBrush.Color = isDark ? Color.FromArgb(220, 64, 156, 255) : Color.FromArgb(200, 0, 118, 255);
        ApplyFrame(_posSpring.Value, _liftSpring.Value);
    }

    public void SetCheckedImmediate(bool isOn)
    {
        SetValue(IsOnProperty, isOn);
        double target = isOn ? 1.0 : 0.0;
        _posSpring.Snap(target);
        _liftSpring.Snap(0.0);
        StopLoop();
        ApplyFrame(target, 0.0);
    }

    private void OnSwitchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_isEnabled)
        {
            return;
        }

        if (e.Key is Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Enter)
        {
            bool next = !IsOn;
            IsOn = next;
            _posSpring.Target = next ? 1.0 : 0.0;
            StartLoop();
            Toggled?.Invoke(this, next);
            e.Handled = true;
        }
    }

    private static void OnIsOnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is IosLiquidSwitch sw && e.NewValue is bool next)
        {
            double target = next ? 1.0 : 0.0;
            sw._posSpring.Target = target;
            if (!UiMotion.IsEnabled)
            {
                sw._posSpring.Snap(target);
                sw.ApplyFrame(target, sw._liftSpring.Value);
            }
            else
            {
                sw.StartLoop();
            }
        }
    }

    private void OnSwitchPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _isDragging = true;
        _movedDuringPress = false;
        _pressStartX = e.GetCurrentPoint(this).Position.X;
        _pressStartPos = _posSpring.Value;
        CapturePointer(e.Pointer);

        _liftSpring.Target = 1.0;
        StartLoop();
        e.Handled = true;
    }

    private void OnSwitchPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        double dx = e.GetCurrentPoint(this).Position.X - _pressStartX;
        if (Math.Abs(dx) > 3.5)
        {
            _movedDuringPress = true;
        }

        if (_movedDuringPress)
        {
            double travel = TrackWidthDip - RestingThumbW - 6.0;
            double nextPos = Math.Clamp(_pressStartPos + dx / Math.Max(1.0, travel), 0.0, 1.0);
            _posSpring.Target = nextPos;
            StartLoop();
        }
    }

    private void OnSwitchPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        ReleasePointerCapture(e.Pointer);
        _liftSpring.Target = 0.0;

        bool nextState = _movedDuringPress ? _posSpring.Target >= 0.5 : !IsOn;
        bool changed = nextState != IsOn;
        IsOn = nextState;
        _posSpring.Target = nextState ? 1.0 : 0.0;
        StartLoop();

        if (changed)
        {
            Toggled?.Invoke(this, nextState);
        }

        e.Handled = true;
    }

    private void OnSwitchPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _isDragging = false;
        _liftSpring.Target = 0.0;
        _posSpring.Target = IsOn ? 1.0 : 0.0;
        StartLoop();
    }

    private void StartLoop()
    {
        if (!UiMotion.IsEnabled)
        {
            _posSpring.Snap(_posSpring.Target);
            _liftSpring.Snap(_liftSpring.Target);
            ApplyFrame(_posSpring.Value, _liftSpring.Value);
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

        double p = _posSpring.Step(dt);
        double l = _liftSpring.Step(dt);
        ApplyFrame(p, l);

        if (!_isDragging && _posSpring.IsSettled(0.002, 0.015) && _liftSpring.IsSettled(0.002, 0.015))
        {
            ApplyFrame(_posSpring.Target, _liftSpring.Target);
            StopLoop();
        }
    }

    private void ApplyFrame(double pos, double lift)
    {
        double p = LiquidGlassSpring.Clamp01(pos);
        double l = Math.Clamp(lift, 0.0, 1.2);

        // Mutate persistent SolidColorBrush.Color in-place (zero WinRT brush allocations per frame!)
        Color offTrack = _isDark ? Color.FromArgb(92, 120, 128, 152) : Color.FromArgb(72, 120, 128, 146);
        Color onTrack = _isDark ? Color.FromArgb(245, 48, 209, 88) : Color.FromArgb(248, 52, 199, 89);
        _trackFillBrush.Color = LerpColor(offTrack, onTrack, p);
        _trackBorderBrush.Color = _isDark
            ? Color.FromArgb(70, 255, 255, 255)
            : Color.FromArgb(46, 20, 32, 52);

        double travel = TrackWidthDip - RestingThumbW - 6.0;
        _thumbTransform.TranslateX = p * travel;

        double scaleX = LiquidGlassSpring.Lerp(1.0, LiftedThumbW / RestingThumbW, l);
        double scaleY = LiquidGlassSpring.Lerp(1.0, LiftedThumbH / RestingThumbH, l);
        _thumbTransform.ScaleX = scaleX;
        _thumbTransform.ScaleY = scaleY;

        byte knobAlpha = (byte)Math.Round(LiquidGlassSpring.Lerp(252.0, 42.0, Math.Min(1.0, l * 1.15)));
        _thumbFillBrush.Color = Color.FromArgb(knobAlpha, 255, 255, 255);
        _thumbBorderBrush.Color = Color.FromArgb(
            (byte)Math.Round(LiquidGlassSpring.Lerp(56.0, 225.0, Math.Min(1.0, l))),
            255,
            255,
            255);

        _thumbPrismRim.Opacity = Math.Clamp(l * 0.85, 0.0, 0.9);
    }

    private static Color LerpColor(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t),
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));
}
