#nullable enable
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using Windows.Foundation;

namespace RollCallApp.WinUI3.Controls.Material3;

/// <summary>
/// Android 16 Material 3 Expressive gapped wavy linear progress bar for Leaderboard rows &amp; dialogs:
/// directly builds the exact rounded-cap sinusoidal polyline via <see cref="WavyCurveMath.BuildLinearProgress"/>
/// so endpoints and phase transitions stay completely seamless with zero clipping notches.
/// </summary>
public sealed class Md3WavyLinearProgressBar : UserControl
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress),
        typeof(double),
        typeof(Md3WavyLinearProgressBar),
        new PropertyMetadata(0.0, OnVisualPropertyChanged));

    public static readonly DependencyProperty PhaseOffsetProperty = DependencyProperty.Register(
        nameof(PhaseOffset),
        typeof(double),
        typeof(Md3WavyLinearProgressBar),
        new PropertyMetadata(0.0, OnVisualPropertyChanged));

    public static readonly DependencyProperty AnimateWaveProperty = DependencyProperty.Register(
        nameof(AnimateWave),
        typeof(bool),
        typeof(Md3WavyLinearProgressBar),
        new PropertyMetadata(true, OnVisualPropertyChanged));

    private readonly Canvas _canvas = new();
    private readonly Polyline _filledWave = new();
    private readonly Line _remainingTrack = new();
    private readonly Ellipse _stopDot = new();
    private readonly Stopwatch _clock = new();

    private Brush? _activeBrush;
    private Brush? _trackBrush;
    private double _animPhaseRad;
    private double _lastTickSec;
    private bool _isRendering;
    private bool _isAnimationActive = true;

    private double _visualProgress;
    private bool _hasAnimatedOverride;
    private double _animStartProgress;
    private double _animTargetProgress;
    private double _animElapsedSec;
    private double _animDurationSec;
    private double _animDelaySec;

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public double PhaseOffset
    {
        get => (double)GetValue(PhaseOffsetProperty);
        set => SetValue(PhaseOffsetProperty, value);
    }

    public bool AnimateWave
    {
        get => (bool)GetValue(AnimateWaveProperty);
        set => SetValue(AnimateWaveProperty, value);
    }

    public Md3WavyLinearProgressBar()
    {
        Height = 14;
        IsHitTestVisible = false;

        _filledWave.StrokeThickness = 3.2;
        _filledWave.StrokeStartLineCap = PenLineCap.Round;
        _filledWave.StrokeEndLineCap = PenLineCap.Round;
        _filledWave.StrokeLineJoin = PenLineJoin.Round;

        _remainingTrack.StrokeThickness = 3.2;
        _remainingTrack.StrokeStartLineCap = PenLineCap.Round;
        _remainingTrack.StrokeEndLineCap = PenLineCap.Round;

        _stopDot.Width = 3.8;
        _stopDot.Height = 3.8;

        _canvas.Children.Add(_remainingTrack);
        _canvas.Children.Add(_filledWave);
        _canvas.Children.Add(_stopDot);
        Content = _canvas;

        SizeChanged += (_, _) => Redraw();
        Loaded += (_, _) =>
        {
            Redraw();
            SyncLoop();
        };
        Unloaded += (_, _) => StopLoop();
    }

    public void SetAnimationActive(bool active)
    {
        if (_isAnimationActive == active)
        {
            return;
        }

        _isAnimationActive = active;
        SyncLoop();
    }

    public void ApplyTheme(Md3ThemeBrushes brushes)
    {
        _activeBrush = brushes.Primary;
        _trackBrush = brushes.SurfaceHighest;
        _filledWave.Stroke = _activeBrush;
        _remainingTrack.Stroke = _trackBrush;
        _stopDot.Fill = _activeBrush;
    }

    /// <summary>
    /// Animates the filled wavy bar smoothly from 0 to <paramref name="targetProgress"/> (e.g., on Leaderboard open).
    /// </summary>
    public void PlayGrowIn(double targetProgress, int delayMs = 0, int durationMs = 340)
    {
        double clampedTarget = Math.Clamp(targetProgress, 0.0, 1.0);
        if (!UiMotion.IsEnabled || !_isAnimationActive)
        {
            _hasAnimatedOverride = false;
            _visualProgress = clampedTarget;
            Redraw();
            return;
        }

        _hasAnimatedOverride = true;
        _animStartProgress = 0.0;
        _animTargetProgress = clampedTarget;
        _animDelaySec = Math.Max(0.0, delayMs / 1000.0);
        _animDurationSec = Math.Max(0.08, durationMs / 1000.0);
        _animElapsedSec = 0.0;
        _visualProgress = 0.0;
        Redraw();
        SyncLoop();
    }

    /// <summary>
    /// Smoothly retracts the filled wavy bar back to 0 (e.g., on Leaderboard reset).
    /// </summary>
    public void PlayRetractToZero(int durationMs = 220)
    {
        if (!UiMotion.IsEnabled)
        {
            _hasAnimatedOverride = false;
            _visualProgress = 0.0;
            Redraw();
            return;
        }

        double start = _hasAnimatedOverride ? _visualProgress : Math.Clamp(Progress, 0.0, 1.0);
        _hasAnimatedOverride = true;
        _animStartProgress = start;
        _animTargetProgress = 0.0;
        _animDelaySec = 0.0;
        _animDurationSec = Math.Max(0.08, durationMs / 1000.0);
        _animElapsedSec = 0.0;
        SyncLoop();
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Md3WavyLinearProgressBar bar)
        {
            if (e.Property == ProgressProperty)
            {
                bar._hasAnimatedOverride = false;
                bar._visualProgress = Math.Clamp(bar.Progress, 0.0, 1.0);
            }

            bar.Redraw();
            bar.SyncLoop();
        }
    }

    private double EffectiveProgress =>
        _hasAnimatedOverride ? Math.Clamp(_visualProgress, 0.0, 1.0) : Math.Clamp(Progress, 0.0, 1.0);

    private void SyncLoop()
    {
        if (!IsLoaded || !_isAnimationActive)
        {
            StopLoop();
            return;
        }

        bool needsTicks = UiMotion.IsEnabled &&
                          (_hasAnimatedOverride || (AnimateWave && EffectiveProgress > 0.001));
        if (needsTicks)
        {
            StartLoop();
        }
        else
        {
            StopLoop();
        }
    }

    private void StartLoop()
    {
        if (_isRendering)
        {
            return;
        }

        _clock.Restart();
        _lastTickSec = 0.0;
        _isRendering = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopLoop()
    {
        if (!_isRendering)
        {
            return;
        }

        CompositionTarget.Rendering -= OnRendering;
        _isRendering = false;
    }

    private void OnRendering(object? sender, object e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTickSec, 0.001, 0.04);
        _lastTickSec = now;

        if (_hasAnimatedOverride)
        {
            _animElapsedSec += dt;
            if (_animElapsedSec >= _animDelaySec)
            {
                double t = Math.Clamp((_animElapsedSec - _animDelaySec) / _animDurationSec, 0.0, 1.0);
                double eased = Md3SpringState.EffectsEaseOut(t);
                _visualProgress = _animStartProgress + (_animTargetProgress - _animStartProgress) * eased;
                if (t >= 1.0)
                {
                    _visualProgress = _animTargetProgress;
                    _hasAnimatedOverride = false;
                }
            }
        }

        if (AnimateWave && UiMotion.IsEnabled)
        {
            _animPhaseRad = (_animPhaseRad + dt * 2.2) % (Math.PI * 200.0);
        }

        Redraw();

        if (!_hasAnimatedOverride && (!AnimateWave || EffectiveProgress <= 0.001))
        {
            StopLoop();
        }
    }

    private void Redraw()
    {
        double w = ActualWidth > 1 ? ActualWidth : 108.0;
        double h = ActualHeight > 1 ? ActualHeight : 14.0;
        if (w <= 10.0)
        {
            return;
        }

        double progress = EffectiveProgress;
        double amp = progress > 0.001 ? 2.1 : 0.0;
        double phase = (AnimateWave && UiMotion.IsEnabled ? _animPhaseRad : 0.0) + PhaseOffset;

        WavyProgressLayout layout = WavyCurveMath.BuildLinearProgress(
            totalWidth: w,
            height: h,
            progress: progress,
            amplitude: amp,
            phaseRad: phase,
            strokeWidth: 3.2,
            gapWidth: 6.0,
            wavelengthPx: 22.0);

        if (layout.FilledWavePoints.Length >= 2)
        {
            var col = new PointCollection();
            for (int i = 0; i < layout.FilledWavePoints.Length; i++)
            {
                col.Add(new Point(layout.FilledWavePoints[i].X, layout.FilledWavePoints[i].Y));
            }

            _filledWave.Points = col;
            _filledWave.Visibility = Visibility.Visible;
        }
        else
        {
            _filledWave.Visibility = Visibility.Collapsed;
        }

        if (layout.HasRemainingTrack)
        {
            _remainingTrack.X1 = layout.TrackStartX;
            _remainingTrack.Y1 = layout.CenterY;
            _remainingTrack.X2 = layout.TrackEndX;
            _remainingTrack.Y2 = layout.CenterY;
            _remainingTrack.Visibility = Visibility.Visible;
        }
        else
        {
            _remainingTrack.Visibility = Visibility.Collapsed;
        }

        Canvas.SetLeft(_stopDot, layout.StopDotCenterX - _stopDot.Width * 0.5);
        Canvas.SetTop(_stopDot, layout.CenterY - _stopDot.Height * 0.5);
    }
}
