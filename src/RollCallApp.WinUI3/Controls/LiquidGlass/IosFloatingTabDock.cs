#nullable enable
using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Motion;
using Windows.Foundation;
using Windows.UI;

namespace RollCallApp.WinUI3.Controls.LiquidGlass;

/// <summary>
/// Floating Apple iOS 26 glass Tab Dock rendered via Win2D + D2D1 HLSL PixelShaderEffect:
/// - 52dp-refracting full-stadium glass capsule rail
/// - Draggable Jelly (100/8.0) pure transparent convex water droplet thumb that optically refracts
///   and magnifies the active tab label with lip chromatic dispersion as the user clicks or slides across tabs.
/// </summary>
public sealed class IosFloatingTabDock : Grid
{
    private readonly CanvasControl _canvas;
    private readonly Win2dLiquidGlassRenderer _renderer = new();
    private readonly Stopwatch _clock = new();
    private readonly LiquidGlassSpring _posSpring = new(LiquidGlassSpringSpec.Jelly, 0.0);
    private readonly LiquidGlassSpring _liftSpring = new(LiquidGlassSpringSpec.SwitchLift, 0.0);
    private readonly CanvasTextFormat _labelFormat;

    private string[] _labels = new[] { "全部名单", "已划掉" };
    private int _selectedIndex;
    private bool _isDark;
    private bool _isDragging;
    private bool _isRendering;
    private double _lastSec;
    private double _pointerX;
    private double _pointerY;
    private bool _pointerOver;
    private bool _disposed;

    private CanvasRenderTarget? _dockContentTarget;
    private int _targetW;
    private int _targetH;
    private float _targetDpi;
    private bool _dockContentDirty = true;
    private int _renderedActiveIdx = -1;
    private CanvasGeometry? _railClipGeom;
    private float _railClipW;
    private float _railClipH;
    private bool _hasKeyboardFocus;

    public event EventHandler<int>? SelectedIndexChanged;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int clamped = Math.Clamp(value, 0, Math.Max(0, _labels.Length - 1));
            if (_selectedIndex == clamped)
            {
                return;
            }

            _selectedIndex = clamped;
            _posSpring.Target = clamped;
            _dockContentDirty = true;
            if (!UiMotion.IsEnabled)
            {
                _posSpring.Snap(clamped);
                _canvas.Invalidate();
            }
            else
            {
                StartLoop();
            }
        }
    }

    public IosFloatingTabDock()
    {
        Height = 46.0;
        Background = new SolidColorBrush(Colors.Transparent);
        IsTabStop = true;
        UseSystemFocusVisuals = false;

        _labelFormat = new CanvasTextFormat
        {
            FontFamily = "Microsoft YaHei UI",
            FontSize = 13.0f,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Center,
            WordWrapping = CanvasWordWrapping.NoWrap
        };

        _canvas = new CanvasControl
        {
            ClearColor = Colors.Transparent,
            IsHitTestVisible = false
        };
        _canvas.CreateResources += (_, _) => ResetTargets();
        _canvas.Draw += OnCanvasDraw;
        Children.Add(_canvas);

        PointerMoved += OnDockPointerMoved;
        PointerEntered += (_, e) =>
        {
            _pointerOver = true;
            Point pt = e.GetCurrentPoint(this).Position;
            _pointerX = pt.X;
            _pointerY = pt.Y;
            _canvas.Invalidate();
        };
        PointerExited += (_, _) =>
        {
            _pointerOver = false;
            _canvas.Invalidate();
        };
        PointerPressed += OnDockPointerPressed;
        PointerReleased += OnDockPointerReleased;
        PointerCanceled += (_, _) =>
        {
            _isDragging = false;
            _liftSpring.Target = 0.0;
            _posSpring.Target = _selectedIndex;
            StartLoop();
        };
        KeyDown += OnDockKeyDown;
        GotFocus += (_, _) =>
        {
            _hasKeyboardFocus = FocusState == FocusState.Keyboard;
            _canvas.Invalidate();
        };
        LostFocus += (_, _) =>
        {
            _hasKeyboardFocus = false;
            _canvas.Invalidate();
        };
        Unloaded += (_, _) => StopLoop();
    }

    private void OnDockKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_labels.Length <= 1)
        {
            return;
        }

        int next = _selectedIndex;
        if (e.Key == Windows.System.VirtualKey.Left)
        {
            next = (_selectedIndex - 1 + _labels.Length) % _labels.Length;
        }
        else if (e.Key == Windows.System.VirtualKey.Right)
        {
            next = (_selectedIndex + 1) % _labels.Length;
        }
        else if (e.Key is Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Enter)
        {
            next = (_selectedIndex + 1) % _labels.Length;
        }
        else
        {
            return;
        }

        if (next != _selectedIndex)
        {
            SelectedIndex = next;
            SelectedIndexChanged?.Invoke(this, _selectedIndex);
        }

        e.Handled = true;
    }

    public void SetTabs(params string[] labels)
    {
        if (labels is null || labels.Length == 0)
        {
            return;
        }

        _labels = labels;
        _selectedIndex = Math.Clamp(_selectedIndex, 0, _labels.Length - 1);
        _posSpring.Snap(_selectedIndex);
        _dockContentDirty = true;
        _canvas.Invalidate();
    }

    public void ApplyTheme(bool isDark)
    {
        if (_isDark == isDark)
        {
            return;
        }

        _isDark = isDark;
        _dockContentDirty = true;
        _canvas.Invalidate();
    }

    public void Cleanup()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopLoop();
        ResetTargets();
        _renderer.Dispose();
        _labelFormat.Dispose();
        _canvas.Draw -= OnCanvasDraw;
        _canvas.RemoveFromVisualTree();
    }

    private void ResetTargets()
    {
        _renderer.ResetDeviceResources();
        _dockContentTarget?.Dispose();
        _dockContentTarget = null;
        _railClipGeom?.Dispose();
        _railClipGeom = null;
        _targetW = 0;
        _targetH = 0;
        _railClipW = 0f;
        _railClipH = 0f;
        _dockContentDirty = true;
    }

    private void OnDockPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _labels.Length == 0)
        {
            return;
        }

        Point pt = e.GetCurrentPoint(this).Position;
        _pointerX = pt.X;
        _pointerY = pt.Y;
        _isDragging = true;
        CapturePointer(e.Pointer);

        double continuousIdx = ComputeContinuousTabIndex(pt.X);
        _posSpring.Target = continuousIdx;
        _liftSpring.Target = 1.0;
        StartLoop();
        e.Handled = true;
    }

    private void OnDockPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        Point pt = e.GetCurrentPoint(this).Position;
        _pointerX = pt.X;
        _pointerY = pt.Y;

        if (_isDragging && _labels.Length > 0)
        {
            _posSpring.Target = ComputeContinuousTabIndex(pt.X);
            StartLoop();
        }
        else if (_pointerOver)
        {
            _canvas.Invalidate();
        }
    }

    private void OnDockPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        ReleasePointerCapture(e.Pointer);
        _liftSpring.Target = 0.0;

        Point pt = e.GetCurrentPoint(this).Position;
        int targetIdx = Math.Clamp((int)Math.Round(ComputeContinuousTabIndex(pt.X)), 0, Math.Max(0, _labels.Length - 1));
        bool changed = targetIdx != _selectedIndex;
        _selectedIndex = targetIdx;
        _posSpring.Target = targetIdx;
        _dockContentDirty = true;
        StartLoop();

        if (changed)
        {
            SelectedIndexChanged?.Invoke(this, _selectedIndex);
        }

        e.Handled = true;
    }

    private double ComputeContinuousTabIndex(double x)
    {
        double w = Math.Max(40.0, ActualWidth);
        double pad = 4.0;
        double segW = (w - pad * 2.0) / Math.Max(1, _labels.Length);
        double raw = (x - pad - segW * 0.5) / Math.Max(1.0, segW);
        return Math.Clamp(raw, 0.0, Math.Max(0, _labels.Length - 1));
    }

    private void StartLoop()
    {
        if (!UiMotion.IsEnabled)
        {
            _posSpring.Snap(_posSpring.Target);
            _liftSpring.Snap(_liftSpring.Target);
            _canvas.Invalidate();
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

        _posSpring.Step(dt);
        _liftSpring.Step(dt);
        _canvas.Invalidate();

        if (!_isDragging && _posSpring.IsSettled(0.002, 0.015) && _liftSpring.IsSettled(0.002, 0.015))
        {
            _posSpring.Snap(_posSpring.Target);
            _liftSpring.Snap(_liftSpring.Target);
            StopLoop();
            _canvas.Invalidate();
        }
    }

    private void OnCanvasDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_disposed || _labels.Length == 0)
        {
            return;
        }

        float w = (float)sender.ActualWidth;
        float h = (float)sender.ActualHeight;
        if (w < 24f || h < 18f)
        {
            return;
        }

        CanvasDrawingSession ds = args.DrawingSession;
        const float pad = 4f;
        var railRect = new GlassRoundedRect(1.0, 1.0, w - 2.0, h - 2.0, (h - 2.0) * 0.5);

        Color railFill = _isDark ? Color.FromArgb(62, 28, 34, 52) : Color.FromArgb(118, 255, 255, 255);
        ds.FillRoundedRectangle(
            (float)railRect.X,
            (float)railRect.Y,
            (float)railRect.Width,
            (float)railRect.Height,
            (float)railRect.EffectiveRadius,
            (float)railRect.EffectiveRadius,
            railFill);

        int tw = Math.Max(16, (int)Math.Ceiling(w));
        int th = Math.Max(16, (int)Math.Ceiling(h));
        if (_dockContentTarget is null || _targetW != tw || _targetH != th || Math.Abs(_targetDpi - sender.Dpi) > 0.5f)
        {
            _dockContentTarget?.Dispose();
            _dockContentTarget = new CanvasRenderTarget(sender, tw, th, sender.Dpi);
            _targetW = tw;
            _targetH = th;
            _targetDpi = sender.Dpi;
            _dockContentDirty = true;
        }

        float segW = (w - pad * 2f) / _labels.Length;
        double lift = Math.Clamp(_liftSpring.Value, 0.0, 1.15);
        double jellyStretch = Math.Min(0.18, Math.Abs(_posSpring.Velocity) * 0.018);

        double thumbW = (segW - 2.0) * (1.0 + lift * 0.06 + jellyStretch);
        double thumbH = (h - pad * 2.0) * (1.0 + lift * 0.08 - jellyStretch * 0.35);
        double thumbCenterX = pad + (_posSpring.Value + 0.5) * segW;
        double thumbCenterY = h * 0.5;
        var thumbRect = new GlassRoundedRect(
            Math.Clamp(thumbCenterX - thumbW * 0.5, 2.0, Math.Max(2.0, w - thumbW - 2.0)),
            thumbCenterY - thumbH * 0.5,
            thumbW,
            thumbH,
            thumbH * 0.5);

        int currentActiveIdx = Math.Clamp((int)Math.Round(_posSpring.Value), 0, _labels.Length - 1);
        if (_dockContentDirty || _renderedActiveIdx != currentActiveIdx)
        {
            _dockContentDirty = false;
            _renderedActiveIdx = currentActiveIdx;
            using CanvasDrawingSession cds = _dockContentTarget.CreateDrawingSession();
            cds.Clear(railFill);
            for (int i = 0; i < _labels.Length; i++)
            {
                bool active = i == currentActiveIdx;
                Color textCol = active
                    ? (_isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255))
                    : (_isDark ? Color.FromArgb(205, 232, 238, 250) : Color.FromArgb(196, 36, 44, 62));

                var slotRect = new Rect(pad + i * segW, 0, segW, h);
                cds.DrawText(_labels[i], slotRect, textCol, _labelFormat);
            }
        }

        if (_railClipGeom is null || Math.Abs(_railClipW - w) > 0.25f || Math.Abs(_railClipH - h) > 0.25f)
        {
            _railClipGeom?.Dispose();
            _railClipGeom = CanvasGeometry.CreateRoundedRectangle(
                sender,
                (float)railRect.X,
                (float)railRect.Y,
                (float)railRect.Width,
                (float)railRect.Height,
                (float)railRect.EffectiveRadius,
                (float)railRect.EffectiveRadius);
            _railClipW = w;
            _railClipH = h;
        }

        using (ds.CreateLayer(1.0f, _railClipGeom))
        {
            ds.DrawImage(_dockContentTarget);
        }

        LiquidGlassMaterialSpec thumbSpec = lift > 0.08
            ? LiquidGlassMaterialSpec.CreatePressedLens(_isDark, lift)
            : new LiquidGlassMaterialSpec(
                Mode: LiquidGlassOpticsMode.RaisedTransparentLens,
                BevelDip: 5.0,
                RefractionDip: -3.0,
                DispersionDip: 2.6,
                Saturation: _isDark ? 1.22 : 1.16,
                RimFocus: 0.78,
                TintR: 1.0,
                TintG: 1.0,
                TintB: 1.0,
                TintA: _isDark ? 0.18 : 0.30,
                RimEdgeFrostStrength: 0.45,
                DarkHairlineStrength: _isDark ? 0.22 : 0.14,
                SpecularStrength: _isDark ? 0.40 : 0.46,
                GlowIntensity: _pointerOver ? 0.16 : 0.0);

        _renderer.DrawGlassElement(
            ds,
            sender,
            _dockContentTarget,
            thumbRect,
            thumbSpec,
            sender.Dpi,
            _isDark,
            glowXDip: (float)_pointerX,
            glowYDip: (float)_pointerY,
            opacity: 1.0f,
            lensMagnify: (float)(1.04 + lift * 0.08));

        ds.DrawRoundedRectangle(
            (float)railRect.X + 0.6f,
            (float)railRect.Y + 0.6f,
            (float)railRect.Width - 1.2f,
            (float)railRect.Height - 1.2f,
            (float)railRect.EffectiveRadius,
            (float)railRect.EffectiveRadius,
            _isDark ? Color.FromArgb(85, 255, 255, 255) : Color.FromArgb(190, 255, 255, 255),
            1.1f);
        ds.DrawRoundedRectangle(
            (float)railRect.X + 0.35f,
            (float)railRect.Y + 0.35f,
            (float)railRect.Width - 0.7f,
            (float)railRect.Height - 0.7f,
            (float)railRect.EffectiveRadius,
            (float)railRect.EffectiveRadius,
            _isDark ? Color.FromArgb(110, 0, 0, 0) : Color.FromArgb(52, 24, 34, 54),
            0.7f);

        if (_hasKeyboardFocus)
        {
            ds.DrawRoundedRectangle(
                (float)railRect.X + 1.0f,
                (float)railRect.Y + 1.0f,
                (float)railRect.Width - 2.0f,
                (float)railRect.Height - 2.0f,
                (float)railRect.EffectiveRadius,
                (float)railRect.EffectiveRadius,
                _isDark ? Color.FromArgb(220, 64, 156, 255) : Color.FromArgb(200, 0, 118, 255),
                2.0f);
        }
    }
}
