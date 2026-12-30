#nullable enable
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using RollCallApp.WinUI3.Motion;
using RollCallCore;
using Windows.Graphics;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Manages DPI- and multi-monitor-aware edge auto-hide behavior for a WinUI 3 AppWindow:
/// - Event-driven via AppWindow.Changed (0Hz idle when disabled, paused, or floating mid-screen)
/// - WinUI / Material 3: slides to Top / Left / Right edges leaving a crisp 6dp edge peek
/// - Apple Liquid Glass (DynamicIslandTopOnly): snaps ONLY at the top screen edge (accounting
///   for the 24dp transparent shadow margin) and collapses in-place into a floating 156x34dp
///   Top Dynamic Island crystal pill 8dp below the top of the screen, expanding smoothly on hover/click.
/// </summary>
internal sealed class EdgeAutoHideController : IDisposable
{
    private enum HiddenEdge
    {
        None,
        Left,
        Right,
        Top
    }

    private const int BaseHideMarginDip = 6;
    private const int BaseShowThresholdDip = 50;
    private const int DynamicIslandTopGapDip = 8;
    private const int DynamicIslandSnapToleranceDip = 6;
    private const int PollIntervalMs = 180;
    private const int SlideIntervalMs = 16;

    private readonly Window _window;
    private readonly DispatcherQueueTimer _timer;
    private readonly DispatcherQueueTimer _slideTimer;
    private readonly Stopwatch _slideClock = new();
    private HiddenEdge _hiddenEdge = HiddenEdge.None;
    private RectInt32 _hiddenScreenBounds;
    private RectInt32 _cachedWorkArea;
    private double _cachedScale = 1.0;
    private bool _isNearDockEdge;
    private PointInt32 _slideStartPos;
    private PointInt32 _slideTargetPos;
    private PointInt32 _lastExpandedPos;
    private bool _hasLastExpandedPos;
    private bool _isSliding;
    private bool _enabled = true;
    private bool _started;
    private bool _dynamicIslandTopOnly;
    private int _topInsetDip;
    private int _pauseCount;
    private bool _disposed;

    public bool IsEnabled => _enabled;
    public bool IsHiddenAtEdge => _hiddenEdge != HiddenEdge.None;
    public bool IsDynamicIslandDocked => _dynamicIslandTopOnly && _hiddenEdge == HiddenEdge.Top;

    /// <summary>
    /// Raised when Liquid Glass Top Dynamic Island docked state changes (true = collapsed into top pill, false = expanded).
    /// </summary>
    public event Action<bool>? DynamicIslandDockedChanged;

    /// <summary>
    /// Raised whenever the window finishes sliding back out from an edge (e.g. to refresh live glass refraction).
    /// </summary>
    public event Action? RestoredFromEdge;

    public EdgeAutoHideController(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;

        _timer = _window.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(PollIntervalMs);
        _timer.Tick += OnTick;

        _slideTimer = _window.DispatcherQueue.CreateTimer();
        _slideTimer.Interval = TimeSpan.FromMilliseconds(SlideIntervalMs);
        _slideTimer.Tick += OnSlideTick;

        _window.AppWindow.Changed += OnAppWindowChanged;
    }

    public void ConfigureStyleMode(bool dynamicIslandTopOnly, int topInsetDip)
    {
        if (_disposed)
        {
            return;
        }

        bool changed = _dynamicIslandTopOnly != dynamicIslandTopOnly || _topInsetDip != topInsetDip;
        if (!changed)
        {
            return;
        }

        if (_hiddenEdge != HiddenEdge.None)
        {
            ForceShowFromEdge();
        }

        _dynamicIslandTopOnly = dynamicIslandTopOnly;
        _topInsetDip = Math.Max(0, topInsetDip);
        RefreshDockProximityAndTimer();
    }

    public PointInt32 GetExpandedPosition()
    {
        if (_hiddenEdge != HiddenEdge.None && _hasLastExpandedPos)
        {
            return _lastExpandedPos;
        }

        return _window.AppWindow.Position;
    }

    public void ForceShowFromEdge()
    {
        if (_disposed)
        {
            return;
        }

        if (_hiddenEdge != HiddenEdge.None)
        {
            ShowFromEdge();
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed || _enabled == enabled)
        {
            return;
        }

        _enabled = enabled;
        if (!enabled && _hiddenEdge != HiddenEdge.None)
        {
            ShowFromEdge();
        }

        SyncPollTimerState();
    }

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        _started = true;
        _pauseCount = 0;
        RefreshDockProximityAndTimer();
    }

    public void Stop()
    {
        if (_disposed)
        {
            return;
        }

        _started = false;
        StopSlide();
        _timer.Stop();
    }

    public void Pause()
    {
        if (_disposed)
        {
            return;
        }

        _pauseCount++;
        SyncPollTimerState();
    }

    public void Resume()
    {
        if (_disposed)
        {
            return;
        }

        if (_pauseCount > 0)
        {
            _pauseCount--;
        }

        RefreshDockProximityAndTimer();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _started = false;
        try
        {
            _window.AppWindow.Changed -= OnAppWindowChanged;
        }
        catch
        {
            // Window already torn down.
        }

        StopSlide();
        _slideTimer.Tick -= OnSlideTick;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        if (args.DidPositionChange || args.DidSizeChange || args.DidVisibilityChange)
        {
            RefreshDockProximityAndTimer();
        }
    }

    private void RefreshDockProximityAndTimer()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            AppWindow appWindow = _window.AppWindow;
            if (!appWindow.IsVisible)
            {
                _isNearDockEdge = false;
                SyncPollTimerState();
                return;
            }

            _cachedScale = WindowHelper.GetScaleFactor(_window);
            _cachedWorkArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            PointInt32 pos = appWindow.Position;
            SizeInt32 size = appWindow.Size;

            if (_dynamicIslandTopOnly)
            {
                int topInsetPx = (int)Math.Round(_topInsetDip * _cachedScale);
                int tolPx = (int)Math.Round(DynamicIslandSnapToleranceDip * _cachedScale);
                int visualTop = pos.Y + topInsetPx;
                _isNearDockEdge = visualTop <= _cachedWorkArea.Y + tolPx;
            }
            else
            {
                int right = pos.X + size.Width;
                int screenRight = _cachedWorkArea.X + _cachedWorkArea.Width;
                _isNearDockEdge = pos.Y <= _cachedWorkArea.Y ||
                                  pos.X <= _cachedWorkArea.X ||
                                  right >= screenRight;
            }
        }
        catch
        {
            _isNearDockEdge = false;
        }

        SyncPollTimerState();
    }

    private void SyncPollTimerState()
    {
        if (_disposed)
        {
            return;
        }

        bool shouldPoll = _started &&
                          _enabled &&
                          _pauseCount == 0 &&
                          (_hiddenEdge != HiddenEdge.None || _isNearDockEdge);

        if (shouldPoll)
        {
            if (!_timer.IsRunning)
            {
                _timer.Start();
            }
        }
        else if (_timer.IsRunning)
        {
            _timer.Stop();
        }
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed || _pauseCount > 0 || !_enabled)
        {
            sender.Stop();
            return;
        }

        if (WindowHelper.IsPrimaryMouseButtonPressed())
        {
            StopSlide();
            return;
        }

        AppWindow appWindow = _window.AppWindow;
        if (!appWindow.IsVisible)
        {
            sender.Stop();
            return;
        }

        if (!WindowHelper.GetCursorPos(out WindowHelper.POINT cursorPos))
        {
            return;
        }

        PointInt32 pos = appWindow.Position;
        SizeInt32 size = appWindow.Size;
        int left = pos.X;
        int top = pos.Y;
        int right = pos.X + size.Width;
        int bottom = pos.Y + size.Height;

        double scale = _cachedScale > 0.1 ? _cachedScale : WindowHelper.GetScaleFactor(_window);
        RectInt32 screenBounds = _cachedWorkArea.Width > 0
            ? _cachedWorkArea
            : DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;

        if (_hiddenEdge == HiddenEdge.None)
        {
            if (_isSliding)
            {
                return;
            }

            if (_dynamicIslandTopOnly)
            {
                int topInsetPx = (int)Math.Round(_topInsetDip * scale);
                int tolPx = (int)Math.Round(DynamicIslandSnapToleranceDip * scale);
                int visualTop = top + topInsetPx;
                int visualLeft = left + topInsetPx;
                int visualRight = right - topInsetPx;
                int visualBottom = bottom - topInsetPx;

                bool cursorOutsideVisual = cursorPos.Y > visualBottom ||
                                           cursorPos.X < visualLeft ||
                                           cursorPos.X > visualRight;

                if (visualTop <= screenBounds.Y + tolPx && cursorOutsideVisual)
                {
                    DockToDynamicIsland(screenBounds, scale);
                }
                else if (visualTop > screenBounds.Y + tolPx)
                {
                    _isNearDockEdge = false;
                    SyncPollTimerState();
                }

                return;
            }

            int hideMargin = Math.Max(2, (int)Math.Round(BaseHideMarginDip * scale));
            int screenRight = screenBounds.X + screenBounds.Width;

            bool cursorBelow = cursorPos.Y > bottom;
            bool cursorRight = cursorPos.X > right;
            bool cursorLeft = cursorPos.X < left;

            if (top <= screenBounds.Y && cursorBelow)
            {
                HideToEdge(HiddenEdge.Top, screenBounds, hideMargin);
            }
            else if (left <= screenBounds.X && cursorRight)
            {
                HideToEdge(HiddenEdge.Left, screenBounds, hideMargin);
            }
            else if (right >= screenRight && cursorLeft)
            {
                HideToEdge(HiddenEdge.Right, screenBounds, hideMargin);
            }
            else if (top > screenBounds.Y && left > screenBounds.X && right < screenRight)
            {
                _isNearDockEdge = false;
                SyncPollTimerState();
            }

            return;
        }

        if (_dynamicIslandTopOnly && _hiddenEdge == HiddenEdge.Top)
        {
            // Expand smoothly when cursor hovers over the floating 156x34dp Top Dynamic Island pill
            int islandW = (int)Math.Round((LiquidGlassIslandLayout.DynamicIslandWidth + 16.0) * scale);
            int islandH = (int)Math.Round((LiquidGlassIslandLayout.DynamicIslandHeight + DynamicIslandTopGapDip + 10.0) * scale);
            int centerX = left + size.Width / 2;
            bool overIsland = cursorPos.X >= centerX - islandW / 2 &&
                              cursorPos.X <= centerX + islandW / 2 &&
                              cursorPos.Y >= _hiddenScreenBounds.Y &&
                              cursorPos.Y <= _hiddenScreenBounds.Y + islandH;
            if (overIsland)
            {
                ShowFromEdge();
            }

            return;
        }

        int showThreshold = Math.Max(8, (int)Math.Round(BaseShowThresholdDip * scale));
        int hiddenScreenRight = _hiddenScreenBounds.X + _hiddenScreenBounds.Width;
        bool shouldShow = _hiddenEdge switch
        {
            HiddenEdge.Left => cursorPos.X >= _hiddenScreenBounds.X &&
                               cursorPos.X <= _hiddenScreenBounds.X + showThreshold &&
                               cursorPos.Y >= top &&
                               cursorPos.Y <= bottom,
            HiddenEdge.Right => cursorPos.X <= hiddenScreenRight &&
                                cursorPos.X >= hiddenScreenRight - showThreshold &&
                                cursorPos.Y >= top &&
                                cursorPos.Y <= bottom,
            HiddenEdge.Top => cursorPos.Y >= _hiddenScreenBounds.Y &&
                              cursorPos.Y <= _hiddenScreenBounds.Y + showThreshold &&
                              cursorPos.X >= left &&
                              cursorPos.X <= right,
            _ => false
        };

        if (shouldShow)
        {
            ShowFromEdge();
        }
    }

    private void DockToDynamicIsland(RectInt32 screenBounds, double scale)
    {
        AppWindow appWindow = _window.AppWindow;
        PointInt32 pos = appWindow.Position;

        _lastExpandedPos = pos;
        _hasLastExpandedPos = true;
        _hiddenScreenBounds = screenBounds;
        _hiddenEdge = HiddenEdge.Top;

        // Place the Top Dynamic Island pill 8dp below the top of WorkArea (compensating for the 24dp shadow inset)
        int targetY = screenBounds.Y - (int)Math.Round((_topInsetDip - DynamicIslandTopGapDip) * scale);
        DynamicIslandDockedChanged?.Invoke(true);
        SlideWindowTo(new PointInt32(pos.X, targetY), isRestore: false);
    }

    private void HideToEdge(HiddenEdge edge, RectInt32 screenBounds, int hideMargin)
    {
        AppWindow appWindow = _window.AppWindow;
        PointInt32 pos = appWindow.Position;
        SizeInt32 size = appWindow.Size;

        _lastExpandedPos = pos;
        _hasLastExpandedPos = true;
        _hiddenScreenBounds = screenBounds;
        _hiddenEdge = edge;

        PointInt32 target = edge switch
        {
            HiddenEdge.Left => new PointInt32(screenBounds.X - (size.Width - hideMargin), pos.Y),
            HiddenEdge.Right => new PointInt32(screenBounds.X + screenBounds.Width - hideMargin, pos.Y),
            HiddenEdge.Top => new PointInt32(pos.X, screenBounds.Y - (size.Height - hideMargin)),
            _ => pos
        };

        SlideWindowTo(target, isRestore: false);
    }

    private void ShowFromEdge()
    {
        AppWindow appWindow = _window.AppWindow;
        PointInt32 pos = appWindow.Position;
        SizeInt32 size = appWindow.Size;
        bool wasDynamicIsland = _dynamicIslandTopOnly && _hiddenEdge == HiddenEdge.Top;

        PointInt32 target;
        if (wasDynamicIsland)
        {
            double scale = _cachedScale > 0.1 ? _cachedScale : WindowHelper.GetScaleFactor(_window);
            int minExpandedY = _hiddenScreenBounds.Y - (int)Math.Round(_topInsetDip * scale) + (int)Math.Round(4.0 * scale);
            int targetY = _hasLastExpandedPos ? Math.Max(minExpandedY, _lastExpandedPos.Y) : minExpandedY;
            target = new PointInt32(_hasLastExpandedPos ? _lastExpandedPos.X : pos.X, targetY);
        }
        else
        {
            target = _hiddenEdge switch
            {
                HiddenEdge.Left => new PointInt32(_hiddenScreenBounds.X, pos.Y),
                HiddenEdge.Right => new PointInt32(_hiddenScreenBounds.X + _hiddenScreenBounds.Width - size.Width, pos.Y),
                HiddenEdge.Top => new PointInt32(pos.X, _hiddenScreenBounds.Y),
                _ => pos
            };
        }

        _hiddenEdge = HiddenEdge.None;
        if (wasDynamicIsland)
        {
            DynamicIslandDockedChanged?.Invoke(false);
        }

        SlideWindowTo(target, isRestore: true);
        SyncPollTimerState();
    }

    private bool _slideIsRestore;

    private void SlideWindowTo(PointInt32 targetPos, bool isRestore)
    {
        if (_disposed)
        {
            return;
        }

        AppWindow appWindow = _window.AppWindow;
        PointInt32 current = appWindow.Position;

        if (!UiMotion.IsEnabled || (current.X == targetPos.X && current.Y == targetPos.Y))
        {
            StopSlide();
            appWindow.Move(targetPos);
            if (isRestore)
            {
                RestoredFromEdge?.Invoke();
            }

            return;
        }

        _slideStartPos = current;
        _slideTargetPos = targetPos;
        _slideIsRestore = isRestore;
        _slideClock.Restart();
        _isSliding = true;
        _slideTimer.Start();
    }

    private void OnSlideTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed || !_isSliding)
        {
            StopSlide();
            return;
        }

        if (WindowHelper.IsPrimaryMouseButtonPressed())
        {
            StopSlide();
            return;
        }

        double t = _slideClock.Elapsed.TotalMilliseconds / UiMotion.EdgeSlideDurationMs;
        if (t >= 1.0)
        {
            bool wasRestore = _slideIsRestore;
            StopSlide();
            _window.AppWindow.Move(_slideTargetPos);
            if (wasRestore)
            {
                RestoredFromEdge?.Invoke();
            }

            return;
        }

        double ease = RollingNumberPlanner.CubicOut(t);
        int nextX = _slideStartPos.X + (int)Math.Round((_slideTargetPos.X - _slideStartPos.X) * ease);
        int nextY = _slideStartPos.Y + (int)Math.Round((_slideTargetPos.Y - _slideStartPos.Y) * ease);
        _window.AppWindow.Move(new PointInt32(nextX, nextY));
    }

    private void StopSlide()
    {
        _isSliding = false;
        _slideIsRestore = false;
        _slideTimer.Stop();
        _slideClock.Reset();
    }
}
