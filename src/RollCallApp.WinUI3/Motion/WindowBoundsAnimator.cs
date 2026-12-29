#nullable enable
using System.Diagnostics;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Helpers;
using Windows.Graphics;

namespace RollCallApp.WinUI3.Motion;

/// <summary>
/// Center-anchored 60fps AppWindow bounds animator driven by M3 Expressive SpatialDefault spring.
/// Clamps every intermediate frame safely inside the monitor WorkArea and remembers the
/// pre-expansion anchor so collapsing returns cleanly to the original position.
/// </summary>
internal sealed class WindowBoundsAnimator : IDisposable
{
    private readonly Window _window;
    private readonly Stopwatch _clock = new();
    private readonly Md3SpringState _progressSpring = new(new Md3SpringSpec(420.0, 0.86), 1.0);

    private bool _isAnimating;
    private bool _disposed;
    private double _lastTickSec;
    private double _startWidthPx;
    private double _startHeightPx;
    private double _targetWidthPx;
    private double _targetHeightPx;
    private double _anchorCenterXPx;
    private double _anchorCenterYPx;
    private PointInt32? _savedCompactTopLeftPx;
    private bool _returnToSavedCompact;
    private RectInt32 _cachedWorkArea;
    private bool _hasCachedWorkArea;
    private RectInt32 _lastAppliedRect;
    private bool _hasLastAppliedRect;
    private Action? _onCompleted;

    public bool IsAnimating => _isAnimating;

    public WindowBoundsAnimator(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
    }

    public void CaptureCompactAnchor()
    {
        if (_disposed)
        {
            return;
        }

        _savedCompactTopLeftPx = _window.AppWindow.Position;
    }

    public void ClearCompactAnchor()
    {
        _savedCompactTopLeftPx = null;
    }

    public void AnimateToDipSize(
        int targetWidthDip,
        int targetHeightDip,
        bool animate,
        bool returnToSavedCompactAnchor = false,
        Action? onCompleted = null)
    {
        if (_disposed)
        {
            return;
        }

        CancelCurrent();

        double scale = WindowHelper.GetScaleFactor(_window);
        int targetWPx = Math.Max(1, (int)Math.Round(targetWidthDip * scale));
        int targetHPx = Math.Max(1, (int)Math.Round(targetHeightDip * scale));

        AppWindow appWindow = _window.AppWindow;
        SizeInt32 curSize = appWindow.Size;
        PointInt32 curPos = appWindow.Position;
        CacheCurrentWorkArea(appWindow);
        _hasLastAppliedRect = false;

        if (!animate || !UiMotion.IsEnabled)
        {
            ApplyImmediate(targetWPx, targetHPx, returnToSavedCompactAnchor);
            onCompleted?.Invoke();
            return;
        }

        _startWidthPx = curSize.Width;
        _startHeightPx = curSize.Height;
        _targetWidthPx = targetWPx;
        _targetHeightPx = targetHPx;
        _returnToSavedCompact = returnToSavedCompactAnchor && _savedCompactTopLeftPx.HasValue;

        if (_returnToSavedCompact && _savedCompactTopLeftPx.HasValue)
        {
            _anchorCenterXPx = _savedCompactTopLeftPx.Value.X + targetWPx * 0.5;
            _anchorCenterYPx = _savedCompactTopLeftPx.Value.Y + targetHPx * 0.5;
        }
        else
        {
            _anchorCenterXPx = curPos.X + curSize.Width * 0.5;
            _anchorCenterYPx = curPos.Y + curSize.Height * 0.5;
        }

        _onCompleted = onCompleted;
        _progressSpring.Snap(0.0);
        _progressSpring.Target = 1.0;
        _clock.Restart();
        _lastTickSec = 0.0;
        _isAnimating = true;
        CompositionTarget.Rendering += OnRendering;
    }

    public void CancelCurrent()
    {
        if (_isAnimating)
        {
            CompositionTarget.Rendering -= OnRendering;
            _isAnimating = false;
        }

        _onCompleted = null;
    }

    private void OnRendering(object? sender, object e)
    {
        if (_disposed || !_isAnimating)
        {
            CancelCurrent();
            return;
        }

        double nowSec = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(nowSec - _lastTickSec, 0.001, 0.025);
        _lastTickSec = nowSec;

        double p = _progressSpring.Step(dt);
        bool done = _progressSpring.IsSettled(0.002, 0.015) || nowSec > 0.62;
        if (done)
        {
            p = 1.0;
        }

        int curW = Math.Max(120, (int)Math.Round(_startWidthPx + (_targetWidthPx - _startWidthPx) * p));
        int curH = Math.Max(80, (int)Math.Round(_startHeightPx + (_targetHeightPx - _startHeightPx) * p));
        ApplyCenteredClampedRect(curW, curH, force: done);

        if (done)
        {
            Action? cb = _onCompleted;
            CancelCurrent();
            if (_returnToSavedCompact)
            {
                _savedCompactTopLeftPx = null;
            }

            cb?.Invoke();
        }
    }

    private void ApplyImmediate(int targetWPx, int targetHPx, bool returnToSavedCompactAnchor)
    {
        AppWindow appWindow = _window.AppWindow;
        SizeInt32 curSize = appWindow.Size;
        PointInt32 curPos = appWindow.Position;

        if (returnToSavedCompactAnchor && _savedCompactTopLeftPx.HasValue)
        {
            _anchorCenterXPx = _savedCompactTopLeftPx.Value.X + targetWPx * 0.5;
            _anchorCenterYPx = _savedCompactTopLeftPx.Value.Y + targetHPx * 0.5;
            _savedCompactTopLeftPx = null;
        }
        else
        {
            _anchorCenterXPx = curPos.X + curSize.Width * 0.5;
            _anchorCenterYPx = curPos.Y + curSize.Height * 0.5;
        }

        ApplyCenteredClampedRect(targetWPx, targetHPx, force: true);
    }

    private void CacheCurrentWorkArea(AppWindow appWindow)
    {
        try
        {
            DisplayArea displayArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
            _cachedWorkArea = displayArea.WorkArea;
            _hasCachedWorkArea = true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowBoundsAnimator", "Failed caching DisplayArea WorkArea.", ex);
            _hasCachedWorkArea = false;
        }
    }

    private void ApplyCenteredClampedRect(int widthPx, int heightPx, bool force)
    {
        try
        {
            AppWindow appWindow = _window.AppWindow;
            int rawLeft = (int)Math.Round(_anchorCenterXPx - widthPx * 0.5);
            int rawTop = (int)Math.Round(_anchorCenterYPx - heightPx * 0.5);

            RectInt32 wa = _hasCachedWorkArea
                ? _cachedWorkArea
                : DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;

            var (clampedX, clampedY) = SlotReelPhysics.ClampWindowPositionToWorkArea(
                rawLeft, rawTop, widthPx, heightPx,
                wa.X, wa.Y, wa.Width, wa.Height);

            var next = new RectInt32(clampedX, clampedY, widthPx, heightPx);
            if (!force &&
                _hasLastAppliedRect &&
                next.X == _lastAppliedRect.X &&
                next.Y == _lastAppliedRect.Y &&
                next.Width == _lastAppliedRect.Width &&
                next.Height == _lastAppliedRect.Height)
            {
                return;
            }

            _lastAppliedRect = next;
            _hasLastAppliedRect = true;
            appWindow.MoveAndResize(next);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowBoundsAnimator", "Failed updating AppWindow bounds.", ex);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        CancelCurrent();
    }
}
