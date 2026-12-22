using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Configures a truly frameless, per-pixel transparent WinUI 3 window so floating
/// components hover directly over the Windows desktop with empty-space dragging.
/// </summary>
internal static class TransparentWindowHelper
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const uint DwmwcpDoNotRound = 1;
    private const uint DwmwaColorNone = 0xFFFFFFFE;
    private const int WmNcLButtonDown = 0x00A1;
    private const nint HtCaption = 2;

    private static nint s_dispatcherQueueController;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int Size;
        public int ThreadType;
        public int ApartmentType;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hWnd, ref MARGINS pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref uint pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(
        DispatcherQueueOptions options,
        out nint dispatcherQueueController);

    public static void ConfigureFramelessTransparentWindow(Window window, int widthDip, int heightDip)
    {
        AppWindow appWindow = window.AppWindow;
        WindowHelper.ApplyIcon(appWindow);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
        }

        try
        {
            EnsureWindowsSystemDispatcherQueue();
            window.SystemBackdrop = new TransparentSystemBackdrop();
        }
        catch
        {
        }

        nint hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd != 0)
        {
            try
            {
                var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref margins);

                uint cornerPref = DwmwcpDoNotRound;
                DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(uint));

                uint borderNone = DwmwaColorNone;
                DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderNone, sizeof(uint));
            }
            catch
            {
            }
        }

        double scale = WindowHelper.GetScaleFactor(window);
        int widthPx = Math.Max(1, (int)Math.Round(widthDip * scale));
        int heightPx = Math.Max(1, (int)Math.Round(heightDip * scale));
        appWindow.Resize(new SizeInt32(widthPx, heightPx));

        DisplayArea displayArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        RectInt32 workArea = displayArea.WorkArea;
        int posX = workArea.X + (workArea.Width - widthPx) / 2;
        int posY = workArea.Y + (workArea.Height - heightPx) / 2;
        appWindow.Move(new PointInt32(posX, posY));
    }

    public static void BeginDragWindow(Window window)
    {
        nint hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == 0)
        {
            return;
        }

        try
        {
            ReleaseCapture();
            SendMessage(hwnd, WmNcLButtonDown, HtCaption, 0);
        }
        catch
        {
        }
    }

    public static void AttachEmptySpaceDrag(Window window, UIElement dragSurface)
    {
        dragSurface.PointerPressed += (sender, args) =>
        {
            if (!args.GetCurrentPoint(dragSurface).Properties.IsLeftButtonPressed)
            {
                return;
            }

            if (IsInteractiveOrigin(args.OriginalSource as DependencyObject, dragSurface))
            {
                return;
            }

            BeginDragWindow(window);
            args.Handled = true;
        };
    }

    private static void EnsureWindowsSystemDispatcherQueue()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is not null || s_dispatcherQueueController != 0)
        {
            return;
        }

        var options = new DispatcherQueueOptions
        {
            Size = Marshal.SizeOf<DispatcherQueueOptions>(),
            ThreadType = 2,    // DQTYPE_THREAD_CURRENT
            ApartmentType = 0  // DQTAT_COM_NONE (already STA)
        };
        _ = CreateDispatcherQueueController(options, out s_dispatcherQueueController);
    }

    private static bool IsInteractiveOrigin(DependencyObject? source, DependencyObject stopAt)
    {
        DependencyObject? current = source;
        while (current is not null && !ReferenceEquals(current, stopAt))
        {
            if (current is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase
                or Microsoft.UI.Xaml.Controls.TextBox
                or Microsoft.UI.Xaml.Controls.ToggleSwitch)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private sealed class TransparentSystemBackdrop : SystemBackdrop
    {
        private Windows.UI.Composition.Compositor? _compositor;
        private Windows.UI.Composition.CompositionColorBrush? _transparentBrush;

        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);
            _transparentBrush?.Dispose();
            _compositor?.Dispose();
            _compositor = new Windows.UI.Composition.Compositor();
            _transparentBrush = _compositor.CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
            connectedTarget.SystemBackdrop = _transparentBrush;
        }

        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            base.OnTargetDisconnected(disconnectedTarget);
            disconnectedTarget.SystemBackdrop = null;
            _transparentBrush?.Dispose();
            _transparentBrush = null;
            _compositor?.Dispose();
            _compositor = null;
        }
    }
}
