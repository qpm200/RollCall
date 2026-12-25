using System.ComponentModel;

namespace RollCallApp.Net10;

/// <summary>
/// Manages DPI- and multi-monitor-aware edge auto-hide behavior using managed WinForms APIs only.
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

    private const int BaseHideMargin = 5;
    private const int BaseShowThreshold = 50;
    private const int PollIntervalMs = 200;

    private readonly Form _form;
    private readonly System.Windows.Forms.Timer _timer;
    private HiddenEdge _hiddenEdge = HiddenEdge.None;
    private Rectangle _hiddenScreenBounds;
    private bool _disposed;

    public EdgeAutoHideController(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);
        _form = form;
        _timer = new System.Windows.Forms.Timer { Interval = PollIntervalMs };
        _timer.Tick += OnTick;
    }

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer.Dispose();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed ||
            _form.IsDisposed ||
            _form.Disposing ||
            !_form.IsHandleCreated ||
            !_form.Visible ||
            _form.WindowState == FormWindowState.Minimized)
        {
            return;
        }

        Point cursorPos;
        try
        {
            cursorPos = Cursor.Position;
        }
        catch (Win32Exception)
        {
            return;
        }

        Rectangle formBounds = _form.Bounds;

        if (_hiddenEdge == HiddenEdge.None)
        {
            int hideMargin = Math.Max(1, _form.LogicalToDeviceUnits(BaseHideMargin));
            Rectangle screenBounds = Screen.FromControl(_form).Bounds;

            bool cursorBelowForm = cursorPos.Y > formBounds.Bottom;
            bool cursorRightOfForm = cursorPos.X > formBounds.Right;
            bool cursorLeftOfForm = cursorPos.X < formBounds.Left;

            if (formBounds.Top <= screenBounds.Top && cursorBelowForm)
            {
                HideToEdge(HiddenEdge.Top, screenBounds, hideMargin);
            }
            else if (formBounds.Left <= screenBounds.Left && cursorRightOfForm)
            {
                HideToEdge(HiddenEdge.Left, screenBounds, hideMargin);
            }
            else if (formBounds.Right >= screenBounds.Right && cursorLeftOfForm)
            {
                HideToEdge(HiddenEdge.Right, screenBounds, hideMargin);
            }

            return;
        }

        int showThreshold = Math.Max(1, _form.LogicalToDeviceUnits(BaseShowThreshold));
        bool shouldShow = _hiddenEdge switch
        {
            HiddenEdge.Left => cursorPos.X >= _hiddenScreenBounds.Left &&
                               cursorPos.X <= _hiddenScreenBounds.Left + showThreshold &&
                               cursorPos.Y >= formBounds.Top &&
                               cursorPos.Y <= formBounds.Bottom,
            HiddenEdge.Right => cursorPos.X <= _hiddenScreenBounds.Right &&
                                cursorPos.X >= _hiddenScreenBounds.Right - showThreshold &&
                                cursorPos.Y >= formBounds.Top &&
                                cursorPos.Y <= formBounds.Bottom,
            HiddenEdge.Top => cursorPos.Y >= _hiddenScreenBounds.Top &&
                              cursorPos.Y <= _hiddenScreenBounds.Top + showThreshold &&
                              cursorPos.X >= formBounds.Left &&
                              cursorPos.X <= formBounds.Right,
            _ => false
        };

        if (shouldShow)
        {
            ShowFromEdge();
        }
    }

    private void HideToEdge(HiddenEdge edge, Rectangle screenBounds, int hideMargin)
    {
        _hiddenScreenBounds = screenBounds;
        _hiddenEdge = edge;

        switch (edge)
        {
            case HiddenEdge.Left:
                _form.Left = screenBounds.Left - (_form.Width - hideMargin);
                break;
            case HiddenEdge.Right:
                _form.Left = screenBounds.Right - hideMargin;
                break;
            case HiddenEdge.Top:
                _form.Top = screenBounds.Top - (_form.Height - hideMargin);
                break;
        }
    }

    private void ShowFromEdge()
    {
        switch (_hiddenEdge)
        {
            case HiddenEdge.Left:
                _form.Left = _hiddenScreenBounds.Left;
                break;
            case HiddenEdge.Right:
                _form.Left = _hiddenScreenBounds.Right - _form.Width;
                break;
            case HiddenEdge.Top:
                _form.Top = _hiddenScreenBounds.Top;
                break;
        }

        _hiddenEdge = HiddenEdge.None;
    }
}
