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
/// Android 16 Material 3 Expressive gapped wavy linear progress bar for Leaderboard rows:
/// undulating active Primary wave + clean M3 gap + flat SurfaceHighest remaining track + stop dot.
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

    public void ApplyTheme(Md3ThemeBrushes brushes)
    {
        _activeBrush = brushes.Primary;
        _trackBrush = brushes.SurfaceHighest;
        _filledWave.Stroke = _activeBrush;
        _remainingTrack.Stroke = _trackBrush;
        _stopDot.Fill = _activeBrush;
        Redraw();
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Md3WavyLinearProgressBar bar)
        {
            bar.SyncLoop();
            bar.Redraw();
        }
    }

    private void SyncLoop()
    {
        if (!IsLoaded)
        {
            StopLoop();
            return;
        }

        if (AnimateWave && Progress > 0.001 && UiMotion.IsEnabled)
        {
            StartLoop();
        }
        else
        {
            StopLoop();
            Redraw();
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
        _animPhaseRad = (_animPhaseRad + dt * 2.2) % (Math.PI * 200.0);
        Redraw();
    }

    private void Redraw()
    {
        double w = ActualWidth > 1 ? ActualWidth : 108.0;
        double h = ActualHeight > 1 ? ActualHeight : 14.0;
        if (w <= 10.0)
        {
            return;
        }

        double amp = Progress > 0.001 ? 2.1 : 0.0;
        WavyProgressLayout layout = WavyCurveMath.BuildLinearProgress(
            totalWidth: w,
            height: h,
            progress: Progress,
            amplitude: amp,
            phaseRad: _animPhaseRad + PhaseOffset,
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
