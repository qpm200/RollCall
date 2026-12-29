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
/// Android 16 Material 3 Expressive wavy status line at the bottom edge of the MD3 main card/dial.
/// Gently breathes at idle, rises and accelerates in sync with the scanning clock hand,
/// and smoothly dampens back into a serene straight line upon locking.
/// </summary>
public sealed class Md3WavyTrack : UserControl
{
    private readonly Canvas _canvas = new();
    private readonly Polyline _waveLine = new();
    private readonly Stopwatch _clock = new();
    private readonly Md3SpringState _ampSpring = new(Md3SpringState.WaveAmplitude, 1.15);

    private DualRingDialPhase _phase = DualRingDialPhase.Compact;
    private double _dialOmega = DualRingDialPhysics.DefaultSpinOmegaRadPerSec;
    private double _wavePhaseRad;
    private double _lastTickSec;
    private bool _isRendering;
    private Md3ThemeBrushes? _brushes;

    public Md3WavyTrack()
    {
        Height = 14;
        IsHitTestVisible = false;

        _waveLine.StrokeThickness = 1.85;
        _waveLine.StrokeStartLineCap = PenLineCap.Round;
        _waveLine.StrokeEndLineCap = PenLineCap.Round;
        _waveLine.StrokeLineJoin = PenLineJoin.Round;
        _canvas.Children.Add(_waveLine);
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
        _brushes = brushes;
        UpdateStrokeAppearance();
    }

    public void SetDialState(DualRingDialPhase phase, double dialOmegaRadPerSec = DualRingDialPhysics.DefaultSpinOmegaRadPerSec)
    {
        _phase = phase;
        _dialOmega = dialOmegaRadPerSec;
        double targetAmp = WavyCurveMath.ResolveTargetStatusWaveAmplitude(phase);
        if (!UiMotion.IsEnabled)
        {
            _ampSpring.Snap(targetAmp);
            UpdateStrokeAppearance();
            Redraw();
            return;
        }

        _ampSpring.Target = targetAmp;
        UpdateStrokeAppearance();
        SyncLoop();
    }

    public void SnapStaticPreview(double amplitude = 2.0, double phaseRad = 0.6)
    {
        StopLoop();
        _ampSpring.Snap(amplitude);
        _wavePhaseRad = phaseRad;
        UpdateStrokeAppearance();
        Redraw();
    }

    private void SyncLoop()
    {
        if (!IsLoaded)
        {
            StopLoop();
            return;
        }

        if (UiMotion.IsEnabled)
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

        _ampSpring.Step(dt);
        double speed = WavyCurveMath.ResolveWaveAngularSpeed(_phase, _dialOmega);
        _wavePhaseRad = (_wavePhaseRad + speed * dt) % (Math.PI * 200.0);

        UpdateStrokeAppearance();
        Redraw();
    }

    private void UpdateStrokeAppearance()
    {
        if (_brushes is null)
        {
            return;
        }

        double amp = Math.Max(0.0, _ampSpring.Value);
        if (_phase == DualRingDialPhase.Spinning || amp > 2.0)
        {
            _waveLine.Stroke = _brushes.Primary;
            _waveLine.Opacity = 0.85;
        }
        else
        {
            _waveLine.Stroke = _brushes.OnSurfaceVariant;
            _waveLine.Opacity = amp < 0.25 ? 0.26 : 0.42;
        }
    }

    private void Redraw()
    {
        double w = ActualWidth > 1 ? ActualWidth : 300.0;
        double h = ActualHeight > 1 ? ActualHeight : 14.0;
        if (w <= 8.0)
        {
            return;
        }

        ShapePoint[] pts = WavyCurveMath.BuildWavePolyline(
            startX: 2.0,
            endX: w - 2.0,
            centerY: h * 0.5,
            amplitude: Math.Max(0.0, _ampSpring.Value),
            spatialFrequency: 0.095,
            phaseRad: _wavePhaseRad,
            stepPx: 2.5);

        var col = new PointCollection();
        for (int i = 0; i < pts.Length; i++)
        {
            col.Add(new Point(pts[i].X, pts[i].Y));
        }

        _waveLine.Points = col;
    }
}

/// <summary>
/// Monochrome wavy strikeout brush stroke animated left-to-right across a struck-out name.
/// </summary>
public sealed class Md3WavyStrikeOverlay : UserControl
{
    private readonly Canvas _canvas = new();
    private readonly Polyline _strokeLine = new();
    private readonly RectangleGeometry _clipRect = new();
    private readonly Stopwatch _clock = new();

    private bool _isAnimating;
    private double _targetWidth = 140.0;
    private double _elapsedSec;

    public Md3WavyStrikeOverlay()
    {
        Height = 18;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        Opacity = 0.0;

        _strokeLine.StrokeThickness = 2.6;
        _strokeLine.StrokeStartLineCap = PenLineCap.Round;
        _strokeLine.StrokeEndLineCap = PenLineCap.Round;
        _strokeLine.StrokeLineJoin = PenLineJoin.Round;
        _canvas.Clip = _clipRect;
        _canvas.Children.Add(_strokeLine);
        Content = _canvas;

        Unloaded += (_, _) => StopAnimation();
    }

    public void ApplyTheme(Md3ThemeBrushes brushes)
    {
        _strokeLine.Stroke = brushes.Error;
    }

    public void ResetHidden()
    {
        StopAnimation();
        Opacity = 0.0;
        _clipRect.Rect = new Rect(0, 0, 0, 18);
    }

    public void PlayStrike(double widthDip)
    {
        StopAnimation();
        _targetWidth = Math.Clamp(widthDip, 64.0, 260.0);
        Width = _targetWidth;
        _canvas.Width = _targetWidth;

        ShapePoint[] pts = WavyCurveMath.BuildWavePolyline(
            startX: 2.0,
            endX: _targetWidth - 2.0,
            centerY: 9.0,
            amplitude: 3.4,
            spatialFrequency: 0.24,
            phaseRad: 0.0,
            stepPx: 2.0);
        var col = new PointCollection();
        for (int i = 0; i < pts.Length; i++)
        {
            col.Add(new Point(pts[i].X, pts[i].Y));
        }

        _strokeLine.Points = col;
        Opacity = 0.94;

        if (!UiMotion.IsEnabled)
        {
            _clipRect.Rect = new Rect(0, 0, _targetWidth, 18);
            return;
        }

        _clipRect.Rect = new Rect(0, 0, 0, 18);
        _elapsedSec = 0.0;
        _clock.Restart();
        _isAnimating = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopAnimation()
    {
        if (_isAnimating)
        {
            CompositionTarget.Rendering -= OnRendering;
            _isAnimating = false;
        }
    }

    private void OnRendering(object? sender, object e)
    {
        _elapsedSec = _clock.Elapsed.TotalSeconds;
        double p = Math.Clamp(_elapsedSec / 0.24, 0.0, 1.0);
        double eased = Md3SpringState.EffectsEaseOut(p);
        _clipRect.Rect = new Rect(0, 0, _targetWidth * eased, 18);
        if (p >= 1.0)
        {
            StopAnimation();
        }
    }
}
