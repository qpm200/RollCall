#nullable enable
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Motion;
using Windows.Foundation;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace RollCallApp.WinUI3.Controls.Material3;

/// <summary>
/// Lightweight WinUI 3 vector host for Google Material 3 Expressive continuous polar shapes
/// (<see cref="MaterialShapes"/>) with Spatial Spring morphing and optional gentle idle rotation.
/// </summary>
public sealed class Md3ShapeHost : UserControl
{
    private readonly Grid _root = new();
    private readonly XamlPath _shapePath = new();
    private readonly CompositeTransform _shapeTransform = new();
    private readonly Stopwatch _clock = new();
    private readonly Md3SpringState _morphSpring = new(Md3SpringState.ShapeMorph, 1.0);
    private readonly Md3SpringState _rotationSpring = new(Md3SpringState.SpatialFast, 0.0);

    private MaterialShapeKind _fromShape = MaterialShapeKind.Cookie7Sided;
    private MaterialShapeKind _toShape = MaterialShapeKind.Cookie7Sided;
    private double _ambientSpinRadPerSec;
    private double _ambientAngleRad;
    private double _lastTickSec;
    private double _radiusRatio = 0.43;
    private bool _isAnimationActive = true;
    private bool _isRendering;
    private bool _isPulseActive;
    private double _pulseElapsedSec;
    private Action? _pulseDoneCallback;

    // Geometry dirty-tracking so pure rotation never rebuilds or allocates PathGeometry
    private double _geomW = -1;
    private double _geomH = -1;
    private double _geomRadius = -1;
    private double _geomMorph = -1;
    private MaterialShapeKind _geomFrom = (MaterialShapeKind)(-1);
    private MaterialShapeKind _geomTo = (MaterialShapeKind)(-1);

    public MaterialShapeKind CurrentShape => _toShape;

    public Brush? ShapeFill
    {
        get => _shapePath.Fill;
        set => _shapePath.Fill = value;
    }

    public Brush? ShapeStroke
    {
        get => _shapePath.Stroke;
        set => _shapePath.Stroke = value;
    }

    public double ShapeStrokeThickness
    {
        get => _shapePath.StrokeThickness;
        set => _shapePath.StrokeThickness = value;
    }

    public double RadiusRatio
    {
        get => _radiusRatio;
        set
        {
            _radiusRatio = Math.Clamp(value, 0.15, 0.49);
            RebuildGeometryIfNeeded(force: true);
        }
    }

    public double AmbientSpinRadPerSec
    {
        get => _ambientSpinRadPerSec;
        set
        {
            _ambientSpinRadPerSec = value;
            SyncRenderSubscription();
        }
    }

    public void SetAnimationActive(bool active)
    {
        if (_isAnimationActive == active)
        {
            return;
        }

        _isAnimationActive = active;
        SyncRenderSubscription();
    }

    public Md3ShapeHost()
    {
        _shapePath.IsHitTestVisible = false;
        _shapePath.RenderTransform = _shapeTransform;
        _root.Children.Add(_shapePath);
        Content = _root;

        SizeChanged += (_, _) => RebuildGeometryIfNeeded(force: true);
        Loaded += (_, _) =>
        {
            RebuildGeometryIfNeeded(force: true);
            ApplyRotationTransform();
            SyncRenderSubscription();
        };
        Unloaded += (_, _) => StopRendering();
    }

    public void SetStaticShape(MaterialShapeKind shape, double rotationRad = 0.0)
    {
        _fromShape = shape;
        _toShape = shape;
        _morphSpring.Snap(1.0);
        _rotationSpring.Snap(rotationRad);
        _ambientAngleRad = 0.0;
        RebuildGeometryIfNeeded(force: true);
        ApplyRotationTransform();
    }

    public void MorphToShape(MaterialShapeKind nextShape, bool animate = true)
    {
        _fromShape = _toShape;
        _toShape = nextShape;
        if (!animate || !UiMotion.IsEnabled || !_isAnimationActive)
        {
            _morphSpring.Snap(1.0);
            RebuildGeometryIfNeeded(force: true);
            ApplyRotationTransform();
            return;
        }

        _morphSpring.Snap(0.0);
        _morphSpring.Target = 1.0;
        _rotationSpring.Target += 0.55;
        StartRendering();
        RebuildGeometryIfNeeded(force: true);
        ApplyRotationTransform();
    }

    public void SetTargetRotation(double radians, bool animate = true)
    {
        if (!animate || !UiMotion.IsEnabled || !_isAnimationActive)
        {
            _rotationSpring.Snap(radians);
            ApplyRotationTransform();
            return;
        }

        _rotationSpring.Target = radians;
        StartRendering();
    }

    public void PlayStyleMorphPulse(Action? onCompleted = null)
    {
        if (!UiMotion.IsEnabled)
        {
            onCompleted?.Invoke();
            return;
        }

        _isAnimationActive = true;
        _isPulseActive = true;
        _pulseElapsedSec = 0.0;
        _pulseDoneCallback = onCompleted;
        Opacity = 1.0;
        Visibility = Visibility.Visible;
        StartRendering();
    }

    private void SyncRenderSubscription()
    {
        if (!IsLoaded || (!_isAnimationActive && !_isPulseActive))
        {
            StopRendering();
            return;
        }

        bool needsLoop = _isPulseActive ||
                         (Math.Abs(_ambientSpinRadPerSec) > 1e-4 && UiMotion.IsEnabled) ||
                         !_morphSpring.IsSettled(1e-3, 1e-2) ||
                         !_rotationSpring.IsSettled(1e-3, 1e-2);
        if (needsLoop)
        {
            StartRendering();
        }
        else
        {
            StopRendering();
        }
    }

    private void StartRendering()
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

    private void StopRendering()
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
        double dt = Math.Clamp(now - _lastTickSec, 0.001, 0.025);
        _lastTickSec = now;

        if (_isPulseActive)
        {
            _pulseElapsedSec += dt;
            double p = Math.Clamp(_pulseElapsedSec / 0.28, 0.0, 1.0);
            double w = ActualWidth > 1 ? ActualWidth : Width;
            double h = ActualHeight > 1 ? ActualHeight : Height;
            if (double.IsNaN(w) || w <= 1) w = 92.0;
            if (double.IsNaN(h) || h <= 1) h = 92.0;

            double r = 16.0 + Math.Sin(p * Math.PI) * (Math.Min(w, h) * 0.30);
            ApplyPolygonGeometry(MaterialShapes.BuildInterpolatedPolygon(
                MaterialShapeKind.Circle,
                MaterialShapeKind.SoftBurst,
                Math.Min(1.0, p * 1.35),
                0.0,
                w * 0.5,
                h * 0.5,
                r));
            _shapeTransform.CenterX = w * 0.5;
            _shapeTransform.CenterY = h * 0.5;
            _shapeTransform.Rotation = p * 2.2 * (180.0 / Math.PI);
            Opacity = Math.Sin(p * Math.PI);

            if (p >= 1.0)
            {
                _isPulseActive = false;
                _geomMorph = -1;
                Opacity = 0.0;
                Visibility = Visibility.Collapsed;
                Action? done = _pulseDoneCallback;
                _pulseDoneCallback = null;
                SyncRenderSubscription();
                done?.Invoke();
            }

            return;
        }

        bool morphActive = !_morphSpring.IsSettled(1e-3, 1e-2);
        if (morphActive)
        {
            _morphSpring.Step(dt);
            RebuildGeometryIfNeeded(force: false);
        }

        _rotationSpring.Step(dt);
        if (UiMotion.IsEnabled && Math.Abs(_ambientSpinRadPerSec) > 1e-4)
        {
            _ambientAngleRad = (_ambientAngleRad + _ambientSpinRadPerSec * dt) % (Math.PI * 2.0);
        }

        ApplyRotationTransform();

        if (Math.Abs(_ambientSpinRadPerSec) <= 1e-4 &&
            _morphSpring.IsSettled(1e-3, 1e-2) &&
            _rotationSpring.IsSettled(1e-3, 1e-2))
        {
            _morphSpring.Snap(_morphSpring.Target);
            _rotationSpring.Snap(_rotationSpring.Target);
            RebuildGeometryIfNeeded(force: false);
            ApplyRotationTransform();
            StopRendering();
        }
    }

    private void ApplyRotationTransform()
    {
        double w = ActualWidth > 1 ? ActualWidth : (double.IsNaN(Width) ? 44.0 : Width);
        double h = ActualHeight > 1 ? ActualHeight : (double.IsNaN(Height) ? 44.0 : Height);
        _shapeTransform.CenterX = w * 0.5;
        _shapeTransform.CenterY = h * 0.5;
        _shapeTransform.Rotation = (_rotationSpring.Value + _ambientAngleRad) * (180.0 / Math.PI);
    }

    private void RebuildGeometryIfNeeded(bool force)
    {
        double w = ActualWidth > 1 ? ActualWidth : (double.IsNaN(Width) ? 44.0 : Width);
        double h = ActualHeight > 1 ? ActualHeight : (double.IsNaN(Height) ? 44.0 : Height);
        double baseR = Math.Min(w, h) * _radiusRatio;
        if (baseR <= 1.0)
        {
            return;
        }

        double morph = Math.Max(0.0, _morphSpring.Value);
        if (!force &&
            _geomFrom == _fromShape &&
            _geomTo == _toShape &&
            Math.Abs(_geomW - w) < 0.25 &&
            Math.Abs(_geomH - h) < 0.25 &&
            Math.Abs(_geomRadius - baseR) < 0.1 &&
            Math.Abs(_geomMorph - morph) < 0.002)
        {
            return;
        }

        _geomFrom = _fromShape;
        _geomTo = _toShape;
        _geomW = w;
        _geomH = h;
        _geomRadius = baseR;
        _geomMorph = morph;

        ShapePoint[] pts = MaterialShapes.BuildInterpolatedPolygon(
            _fromShape,
            _toShape,
            morph,
            0.0,
            w * 0.5,
            h * 0.5,
            baseR);

        ApplyPolygonGeometry(pts);
    }

    private void ApplyPolygonGeometry(ShapePoint[] pts)
    {
        if (pts.Length < 3)
        {
            return;
        }

        var segment = new PolyLineSegment();
        for (int i = 1; i < pts.Length; i++)
        {
            segment.Points.Add(new Point(pts[i].X, pts[i].Y));
        }

        var figure = new PathFigure
        {
            StartPoint = new Point(pts[0].X, pts[0].Y),
            IsClosed = true,
            IsFilled = true
        };
        figure.Segments.Add(segment);

        var geom = new PathGeometry();
        geom.Figures.Add(figure);
        _shapePath.Data = geom;
    }
}
