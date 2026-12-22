using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Manages DPI- and multi-monitor-aware edge auto-hide behavior for a WinUI 3 AppWindow.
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
    private const int PollIntervalMs = 200;

    private readonly Window _window;
    private readonly DispatcherQueueTimer _timer;
    private HiddenEdge _hiddenEdge = HiddenEdge.None;
    private RectInt32 _hiddenScreenBounds;
    private bool _enabled = true;
    private int _pauseCount;
    private bool _disposed;

    public bool IsEnabled => _enabled;

    public EdgeAutoHideController(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
        _timer = _window.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(PollIntervalMs);
        _timer.Tick += OnTick;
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
    }

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        _pauseCount = 0;
        _timer.Start();
    }

    public void Stop()
    {
        if (_disposed)
        {
            return;
        }

        _timer.Stop();
    }

    public void Pause()
    {
        if (_disposed)
        {
            return;
        }

        _pauseCount++;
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
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed || _pauseCount > 0 || !_enabled)
        {
            return;
        }

        if (WindowHelper.IsPrimaryMouseButtonPressed())
        {
            return;
        }

        AppWindow appWindow = _window.AppWindow;
        if (!appWindow.IsVisible)
        {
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

        double scale = WindowHelper.GetScaleFactor(_window);

        if (_hiddenEdge == HiddenEdge.None)
        {
            int hideMargin = Math.Max(2, (int)Math.Round(BaseHideMarginDip * scale));
            RectInt32 screenBounds = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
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

    private void HideToEdge(HiddenEdge edge, RectInt32 screenBounds, int hideMargin)
    {
        AppWindow appWindow = _window.AppWindow;
        PointInt32 pos = appWindow.Position;
        SizeInt32 size = appWindow.Size;

        _hiddenScreenBounds = screenBounds;
        _hiddenEdge = edge;

        switch (edge)
        {
            case HiddenEdge.Left:
                appWindow.Move(new PointInt32(screenBounds.X - (size.Width - hideMargin), pos.Y));
                break;
            case HiddenEdge.Right:
                appWindow.Move(new PointInt32(screenBounds.X + screenBounds.Width - hideMargin, pos.Y));
                break;
            case HiddenEdge.Top:
                appWindow.Move(new PointInt32(pos.X, screenBounds.Y - (size.Height - hideMargin)));
                break;
        }
    }

    private void ShowFromEdge()
    {
        AppWindow appWindow = _window.AppWindow;
        PointInt32 pos = appWindow.Position;
        SizeInt32 size = appWindow.Size;

        switch (_hiddenEdge)
        {
            case HiddenEdge.Left:
                appWindow.Move(new PointInt32(_hiddenScreenBounds.X, pos.Y));
                break;
            case HiddenEdge.Right:
                appWindow.Move(new PointInt32(_hiddenScreenBounds.X + _hiddenScreenBounds.Width - size.Width, pos.Y));
                break;
            case HiddenEdge.Top:
                appWindow.Move(new PointInt32(pos.X, _hiddenScreenBounds.Y));
                break;
        }

        _hiddenEdge = HiddenEdge.None;
    }
}
