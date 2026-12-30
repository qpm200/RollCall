using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Configures a truly frameless, per-pixel transparent WinUI 3 window so floating
/// components hover directly over the Windows desktop with zero background fill or border.
/// Supports both static frameless windows (InstallerWindow) and reversible style-switched
/// windows with dynamic SDF gap click-through (Apple Liquid Glass floating islands).
/// </summary>
internal static class TransparentWindowHelper
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;

    // WS_CAPTION | WS_SYSMENU | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX
    private const nint WsOverlappedWindow = 0x00CF0000;
    private const nint WsBorder = 0x00800000;
    private const nint WsDlgFrame = 0x00400000;
    private const nint WsExFrameStyles = 0x00020301; // WS_EX_DLGMODALFRAME | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_STATICEDGE
    private const nint WsExTransparent = 0x00000020;
    private const nint WsExLayered = 0x00080000;
    private const uint LwaAlpha = 0x00000002;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoOwnerZOrder = 0x0200;

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const uint DwmwcpDefault = 0;
    private const uint DwmwcpDoNotRound = 1;
    private const uint DwmwaColorDefault = 0xFFFFFFFF;
    private const uint DwmwaColorNone = 0xFFFFFFFE;

    private const uint DwmBbEnable = 0x00000001;
    private const uint DwmBbBlurRegion = 0x00000002;

    private const uint WmEraseBkgnd = 0x0014;
    private const uint WmNcDestroy = 0x0082;
    private const uint WmNcHitTest = 0x0084;
    private const uint WmDpiChanged = 0x02E0;
    private const uint WmDwmCompositionChanged = 0x031E;

    private const int WmNcLButtonDown = 0x00A1;
    private const nint HtTransparent = -1;
    private const nint HtCaption = 2;

    private static nint s_dispatcherQueueController;
    private static Windows.UI.Composition.Compositor? s_sharedCompositor;
    private static nuint s_subclassIdCounter = 7001;
    private static readonly ConditionalWeakTable<Window, WindowTransparencyState> s_windowStates = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, WindowTransparencyState> s_hwndStates = new();

    internal static string LastDiagnostics { get; private set; } = "uninitialized";

    private sealed class WindowTransparencyState
    {
        public Window? HostWindow;
        public nint Hwnd;
        public double CachedDpiScale;
        public int LastClientX = int.MinValue;
        public int LastClientY = int.MinValue;
        public bool IsTransparentActive;
        public bool HasSavedStyles;
        public nint SavedStyle;
        public nint SavedExStyle;
        public bool ClickThroughCurrentlyEnabled;
        public int ClickThroughBlockCount;
        public DispatcherTimer? ClickThroughTimer;
        public Func<Point, bool>? HitTestCallback;
        public bool ClosedHookAttached;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_BLURBEHIND
    {
        public uint dwFlags;
        public int fEnable;
        public nint hRgnBlur;
        public int fTransitionOnMaximized;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int Size;
        public int ThreadType;
        public int ApartmentType;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nint SubclassProc(
        nint hWnd,
        uint uMsg,
        nuint wParam,
        nint lParam,
        nuint uIdSubclass,
        nuint dwRefData);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hWnd, ref MARGINS pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(nint hWnd, ref DWM_BLURBEHIND pBlurBehind);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref uint pvAttribute, int cbAttribute);

    [DllImport("gdi32.dll")]
    private static extern nint CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(uint crColor);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint hObject);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern int FillRect(nint hDC, ref RECT lprc, nint hbr);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(nint hWnd, nint lpRect, [MarshalAs(UnmanagedType.Bool)] bool bErase);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(
        nint hWnd,
        SubclassProc pfnSubclass,
        nuint uIdSubclass,
        nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(
        nint hWnd,
        SubclassProc pfnSubclass,
        nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(
        nint hWnd,
        uint uMsg,
        nuint wParam,
        nint lParam);

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(
        DispatcherQueueOptions options,
        out nint dispatcherQueueController);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(nint hWnd, ref WindowHelper.POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    public static void ApplyFramelessTransparency(Window window)
    {
        WindowTransparencyState state = s_windowStates.GetOrCreateValue(window);
        nint hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd != 0)
        {
            if (!state.HasSavedStyles)
            {
                state.SavedStyle = GetWindowLongPtr(hwnd, GwlStyle);
                state.SavedExStyle = GetWindowLongPtr(hwnd, GwlExStyle) & ~(WsExTransparent | WsExLayered);
                state.HasSavedStyles = true;
            }

            StripNativeWindowChrome(hwnd);
            ConfigureDwmForTransparency(hwnd);
            ClearGdiSurfaceWithBlack(hwnd);
            InvalidateRect(hwnd, 0, true);
        }

        state.IsTransparentActive = true;
        EnsureTransparentBackdrop(window);

        if (!state.ClosedHookAttached)
        {
            state.ClosedHookAttached = true;
            window.Activated += (_, _) =>
            {
                if (!state.IsTransparentActive)
                {
                    return;
                }

                nint activeHwnd = WindowNative.GetWindowHandle(window);
                if (activeHwnd != 0)
                {
                    StripNativeWindowChrome(activeHwnd);
                    ConfigureDwmForTransparency(activeHwnd);
                    ClearGdiSurfaceWithBlack(activeHwnd);
                }
            };
            window.Closed += (_, _) =>
            {
                DisableDynamicGapClickThrough(window);
                state.IsTransparentActive = false;
            };
        }
    }

    public static void EnsureTransparentBackdrop(Window window)
    {
        if (window.SystemBackdrop is TransparentSystemBackdrop)
        {
            return;
        }

        try
        {
            EnsureWindowsSystemDispatcherQueue();
            window.SystemBackdrop = new TransparentSystemBackdrop();
        }
        catch (Exception ex)
        {
            LastDiagnostics = $"backdrop-setup-error: {ex.GetType().Name}: {ex.Message}";
            AppLogger.Warn("TransparentWindowHelper", "Failed setting TransparentSystemBackdrop.", ex);
        }
    }

    public static void RestoreStandardWindowFrame(Window window)
    {
        DisableDynamicGapClickThrough(window);

        if (!s_windowStates.TryGetValue(window, out WindowTransparencyState? state) || !state.IsTransparentActive)
        {
            return;
        }

        state.IsTransparentActive = false;
        nint hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == 0)
        {
            return;
        }

        try
        {
            var bb = new DWM_BLURBEHIND
            {
                dwFlags = DwmBbEnable,
                fEnable = 0,
                hRgnBlur = 0,
                fTransitionOnMaximized = 0
            };
            DwmEnableBlurBehindWindow(hwnd, ref bb);

            uint cornerPref = DwmwcpDefault;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(uint));

            uint borderDefault = DwmwaColorDefault;
            DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderDefault, sizeof(uint));

            if (state.HasSavedStyles)
            {
                SetWindowLongPtr(hwnd, GwlStyle, state.SavedStyle);
                SetWindowLongPtr(hwnd, GwlExStyle, state.SavedExStyle & ~(WsExTransparent | WsExLayered));
            }
            else
            {
                nint ex = GetWindowLongPtr(hwnd, GwlExStyle);
                SetWindowLongPtr(hwnd, GwlExStyle, ex & ~(WsExTransparent | WsExLayered));
            }

            SetWindowPos(
                hwnd,
                0,
                0,
                0,
                0,
                0,
                SwpFrameChanged | SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoOwnerZOrder);
            InvalidateRect(hwnd, 0, true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TransparentWindowHelper", "Failed restoring standard Win32 window frame.", ex);
        }
    }

    /// <summary>
    /// Event-driven gap click-through: stays at 0Hz when cursor is outside the window or hovering
    /// over an opaque island pill (handled directly in WM_NCHITTEST with 0ms latency), and only
    /// activates a lightweight recovery timer while WS_EX_TRANSPARENT is engaged inside a gap so
    /// leaving the gap restores interactive hit-testing immediately.
    /// </summary>
    public static void EnableDynamicGapClickThrough(Window window, Func<Point, bool> isInteractiveHitDip)
    {
        WindowTransparencyState state = s_windowStates.GetOrCreateValue(window);
        state.HostWindow = window;
        state.HitTestCallback = isInteractiveHitDip;
        state.LastClientX = int.MinValue;
        state.LastClientY = int.MinValue;

        nint hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd != 0)
        {
            state.Hwnd = hwnd;
            state.CachedDpiScale = WindowHelper.GetScaleFactor(window);
            s_hwndStates[hwnd] = state;
        }

        if (state.ClickThroughTimer is null)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(24) };
            timer.Tick += (_, _) => PollGapExitTick(window, state);
            state.ClickThroughTimer = timer;
        }

        // Start stopped (0Hz idle): WM_NCHITTEST will engage click-through on demand.
        state.ClickThroughTimer.Stop();
        SetClickThroughFlag(window, state, enable: false);
    }

    public static void DisableDynamicGapClickThrough(Window window)
    {
        if (!s_windowStates.TryGetValue(window, out WindowTransparencyState? state))
        {
            return;
        }

        if (state.Hwnd != 0)
        {
            s_hwndStates.TryRemove(state.Hwnd, out _);
        }

        if (state.ClickThroughTimer is not null)
        {
            state.ClickThroughTimer.Stop();
            state.ClickThroughTimer = null;
        }

        state.HitTestCallback = null;
        state.ClickThroughBlockCount = 0;
        SetClickThroughFlag(window, state, enable: false);
    }

    /// <summary>
    /// Temporarily blocks transparent gap click-through (e.g., while a modal dialog or file drag-over
    /// is active over the window) so pointer/drop events never fall through to underlying apps.
    /// </summary>
    public static void PushClickThroughBlock(Window window)
    {
        if (!s_windowStates.TryGetValue(window, out WindowTransparencyState? state))
        {
            return;
        }

        state.ClickThroughBlockCount++;
        state.ClickThroughTimer?.Stop();
        SetClickThroughFlag(window, state, enable: false);
    }

    public static void PopClickThroughBlock(Window window)
    {
        if (!s_windowStates.TryGetValue(window, out WindowTransparencyState? state))
        {
            return;
        }

        if (state.ClickThroughBlockCount > 0)
        {
            state.ClickThroughBlockCount--;
        }

        state.LastClientX = int.MinValue;
        state.LastClientY = int.MinValue;
    }

    private static bool TryHandleNcHitTestGap(nint hwnd, nint lParam)
    {
        if (!s_hwndStates.TryGetValue(hwnd, out WindowTransparencyState? state) ||
            !state.IsTransparentActive ||
            state.HitTestCallback is null ||
            state.ClickThroughBlockCount > 0)
        {
            return false;
        }

        int screenX = unchecked((short)(lParam.ToInt64() & 0xFFFF));
        int screenY = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
        var pt = new WindowHelper.POINT { X = screenX, Y = screenY };
        if (!ScreenToClient(hwnd, ref pt) || !GetClientRect(hwnd, out RECT clientRect))
        {
            return false;
        }

        bool insideClient = pt.X >= clientRect.Left && pt.X < clientRect.Right &&
                            pt.Y >= clientRect.Top && pt.Y < clientRect.Bottom;
        if (!insideClient)
        {
            return false;
        }

        double scale = state.CachedDpiScale;
        if (scale <= 0.1)
        {
            uint dpi = WindowHelper.GetDpiForWindow(hwnd);
            scale = dpi == 0 ? 1.0 : dpi / 96.0;
            state.CachedDpiScale = scale;
        }

        state.LastClientX = pt.X;
        state.LastClientY = pt.Y;

        var dipPoint = new Point(pt.X / scale, pt.Y / scale);
        bool hitIsland = state.HitTestCallback(dipPoint);
        if (!hitIsland && state.HostWindow is not null)
        {
            SetClickThroughFlag(state.HostWindow, state, enable: true);
            if (state.ClickThroughTimer is not null && !state.ClickThroughTimer.IsRunning)
            {
                state.ClickThroughTimer.Start();
            }

            return true;
        }

        return false;
    }

    private static void PollGapExitTick(Window window, WindowTransparencyState state)
    {
        if (!state.IsTransparentActive || state.HitTestCallback is null || state.ClickThroughBlockCount > 0)
        {
            state.ClickThroughTimer?.Stop();
            SetClickThroughFlag(window, state, enable: false);
            return;
        }

        nint hwnd = state.Hwnd != 0 ? state.Hwnd : WindowNative.GetWindowHandle(window);
        if (hwnd == 0 || !IsWindowVisible(hwnd))
        {
            state.ClickThroughTimer?.Stop();
            SetClickThroughFlag(window, state, enable: false);
            return;
        }

        if (!WindowHelper.GetCursorPos(out WindowHelper.POINT pt))
        {
            return;
        }

        if (!ScreenToClient(hwnd, ref pt) || !GetClientRect(hwnd, out RECT clientRect))
        {
            state.ClickThroughTimer?.Stop();
            SetClickThroughFlag(window, state, enable: false);
            return;
        }

        bool insideClient = pt.X >= clientRect.Left && pt.X < clientRect.Right &&
                            pt.Y >= clientRect.Top && pt.Y < clientRect.Bottom;
        if (!insideClient)
        {
            // Cursor exited the transparent window -> turn off WS_EX_TRANSPARENT & stop timer (0Hz idle!)
            state.LastClientX = int.MinValue;
            state.LastClientY = int.MinValue;
            state.ClickThroughTimer?.Stop();
            SetClickThroughFlag(window, state, enable: false);
            return;
        }

        if (pt.X == state.LastClientX && pt.Y == state.LastClientY)
        {
            return;
        }

        state.LastClientX = pt.X;
        state.LastClientY = pt.Y;

        double scale = state.CachedDpiScale > 0.1 ? state.CachedDpiScale : WindowHelper.GetScaleFactor(window);
        state.CachedDpiScale = scale;
        var dipPoint = new Point(pt.X / scale, pt.Y / scale);
        bool hitIsland = state.HitTestCallback(dipPoint);
        if (hitIsland)
        {
            // Cursor moved back onto an interactive glass capsule -> immediately restore clicks & stop timer (0Hz!)
            state.ClickThroughTimer?.Stop();
            SetClickThroughFlag(window, state, enable: false);
        }
    }

    private static void SetClickThroughFlag(Window window, WindowTransparencyState state, bool enable)
    {
        if (state.ClickThroughCurrentlyEnabled == enable)
        {
            return;
        }

        nint hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == 0)
        {
            state.ClickThroughCurrentlyEnabled = false;
            return;
        }

        try
        {
            nint ex = GetWindowLongPtr(hwnd, GwlExStyle);
            if (enable)
            {
                nint next = ex | WsExLayered | WsExTransparent;
                if (next != ex)
                {
                    SetWindowLongPtr(hwnd, GwlExStyle, next);
                    SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha);
                }
            }
            else
            {
                nint next = ex & ~(WsExTransparent | WsExLayered);
                if (next != ex)
                {
                    SetWindowLongPtr(hwnd, GwlExStyle, next);
                }
            }

            state.ClickThroughCurrentlyEnabled = enable;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TransparentWindowHelper", "Failed toggling WS_EX_TRANSPARENT gap click-through.", ex);
        }
    }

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

        nint hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd != 0)
        {
            StripNativeWindowChrome(hwnd);
            ConfigureDwmForTransparency(hwnd);
        }

        try
        {
            EnsureWindowsSystemDispatcherQueue();
            window.SystemBackdrop = new TransparentSystemBackdrop();
        }
        catch (Exception ex)
        {
            LastDiagnostics = $"backdrop-setup-error: {ex.GetType().Name}: {ex.Message}";
        }

        // Re-assert frameless style and transparent DWM once the window first activates,
        // because WinUI 3 Activate() can reapply non-client style flags on initial show.
        bool firstActivationHandled = false;
        window.Activated += (_, _) =>
        {
            if (firstActivationHandled)
            {
                return;
            }

            firstActivationHandled = true;
            nint activeHwnd = WindowNative.GetWindowHandle(window);
            if (activeHwnd != 0)
            {
                StripNativeWindowChrome(activeHwnd);
                ConfigureDwmForTransparency(activeHwnd);
                ClearGdiSurfaceWithBlack(activeHwnd);
                InvalidateRect(activeHwnd, 0, true);
            }
        };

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
        catch (Exception ex)
        {
            AppLogger.Warn("TransparentWindowHelper", "BeginDragWindow failed.", ex);
        }
    }

    public static void AttachEmptySpaceDrag(Window window, UIElement dragSurface, Action? onDragCompleted = null)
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
            onDragCompleted?.Invoke();
            args.Handled = true;
        };
    }

    private static nint GetWindowLongPtr(nint hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    private static nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : SetWindowLong32(hWnd, nIndex, (int)dwNewLong);

    private static void StripNativeWindowChrome(nint hwnd)
    {
        try
        {
            nint style = GetWindowLongPtr(hwnd, GwlStyle);
            nint strippedStyle = style & ~(WsOverlappedWindow | WsBorder | WsDlgFrame);
            if (strippedStyle != style)
            {
                SetWindowLongPtr(hwnd, GwlStyle, strippedStyle);
            }

            nint exStyle = GetWindowLongPtr(hwnd, GwlExStyle);
            nint strippedExStyle = exStyle & ~WsExFrameStyles;
            if (strippedExStyle != exStyle)
            {
                SetWindowLongPtr(hwnd, GwlExStyle, strippedExStyle);
            }

            SetWindowPos(
                hwnd,
                0,
                0,
                0,
                0,
                0,
                SwpFrameChanged | SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoOwnerZOrder);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TransparentWindowHelper", "Failed to strip non-client border style.", ex);
        }
    }

    private static (int ExtendHr, int BlurHr) ConfigureDwmForTransparency(nint hwnd)
    {
        int extendHr = 0;
        int blurHr = 0;
        try
        {
            // Zero margins + DwmEnableBlurBehindWindow with an offscreen 1x1 region enables
            // true per-pixel alpha compositing without DWM sheet-of-glass blur or white GDI bleed.
            var zeroMargins = new MARGINS { Left = 0, Right = 0, Top = 0, Bottom = 0 };
            extendHr = DwmExtendFrameIntoClientArea(hwnd, ref zeroMargins);

            nint hRgn = CreateRectRgn(-2, -2, -1, -1);
            try
            {
                var bb = new DWM_BLURBEHIND
                {
                    dwFlags = DwmBbEnable | DwmBbBlurRegion,
                    fEnable = 1,
                    hRgnBlur = hRgn,
                    fTransitionOnMaximized = 0
                };
                blurHr = DwmEnableBlurBehindWindow(hwnd, ref bb);
            }
            finally
            {
                if (hRgn != 0)
                {
                    DeleteObject(hRgn);
                }
            }

            uint cornerPref = DwmwcpDoNotRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(uint));

            uint borderNone = DwmwaColorNone;
            DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderNone, sizeof(uint));
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TransparentWindowHelper", "Failed configuring DWM transparency attributes.", ex);
        }

        return (extendHr, blurHr);
    }

    private static void ClearGdiSurfaceWithBlack(nint hwnd)
    {
        nint hdc = GetDC(hwnd);
        if (hdc == 0)
        {
            return;
        }

        nint blackBrush = CreateSolidBrush(0);
        try
        {
            if (blackBrush != 0 && GetClientRect(hwnd, out RECT rect))
            {
                FillRect(hdc, ref rect, blackBrush);
            }
        }
        finally
        {
            if (blackBrush != 0)
            {
                DeleteObject(blackBrush);
            }

            ReleaseDC(hwnd, hdc);
        }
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
            ApartmentType = 2  // DQTAT_COM_STA
        };
        _ = CreateDispatcherQueueController(options, out s_dispatcherQueueController);
    }

    private static Windows.UI.Composition.Compositor GetOrCreateSharedCompositor()
    {
        if (s_sharedCompositor is null)
        {
            EnsureWindowsSystemDispatcherQueue();
            s_sharedCompositor = new Windows.UI.Composition.Compositor();
        }

        return s_sharedCompositor;
    }

    private static bool IsInteractiveOrigin(DependencyObject? source, DependencyObject stopAt)
    {
        DependencyObject? current = source;
        while (current is not null && !ReferenceEquals(current, stopAt))
        {
            if (current is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase
                or Microsoft.UI.Xaml.Controls.TextBox
                or Microsoft.UI.Xaml.Controls.ToggleSwitch
                or Controls.Material3.Md3RippleButton
                or Controls.Material3.Md3CookieResetButton
                or Controls.Material3.Md3FilterChip
                or Controls.Material3.Md3Switch
                or Controls.LiquidGlass.IosGlassPillButton
                or Controls.LiquidGlass.IosLiquidSwitch
                or Controls.LiquidGlass.IosFloatingTabDock)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private sealed class TransparentSystemBackdrop : SystemBackdrop
    {
        private Windows.UI.Composition.CompositionColorBrush? _transparentBrush;
        private SubclassProc? _subclassProc;
        private nint _subclassedHwnd;
        private nuint _subclassId;
        private nint _blackBrush;

        protected override void OnDefaultSystemBackdropConfigurationChanged(
            ICompositionSupportsSystemBackdrop target,
            XamlRoot xamlRoot)
        {
            if (target is not null)
            {
                base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);
            }
        }

        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
        {
            nint hwnd = 0;
            bool subclassAttached = false;
            int extendHr = 0;
            int blurHr = 0;

            try
            {
                hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(xamlRoot.ContentIslandEnvironment.AppWindowId);
                if (hwnd != 0)
                {
                    DetachSubclass();
                    _blackBrush = CreateSolidBrush(0);
                    _subclassId = ++s_subclassIdCounter;
                    _subclassProc = HandleWindowMessage;
                    subclassAttached = SetWindowSubclass(hwnd, _subclassProc, _subclassId, 0);
                    if (subclassAttached)
                    {
                        _subclassedHwnd = hwnd;
                    }

                    StripNativeWindowChrome(hwnd);
                    (extendHr, blurHr) = ConfigureDwmForTransparency(hwnd);
                }

                _transparentBrush?.Dispose();
                _transparentBrush = GetOrCreateSharedCompositor().CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
                connectedTarget.SystemBackdrop = _transparentBrush;
                base.OnTargetConnected(connectedTarget, xamlRoot);

                if (hwnd != 0)
                {
                    ClearSurfaceWithCachedBrush(hwnd);
                    InvalidateRect(hwnd, 0, true);
                }

                LastDiagnostics = $"connected hwnd=0x{hwnd:X} subclass={subclassAttached} extendHr=0x{extendHr:X8} blurHr=0x{blurHr:X8}";
            }
            catch (Exception ex)
            {
                LastDiagnostics = $"connect-error: {ex.GetType().Name}: {ex.Message}";
                throw;
            }
        }

        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            DetachSubclass();
            disconnectedTarget.SystemBackdrop = null;
            _transparentBrush?.Dispose();
            _transparentBrush = null;
            base.OnTargetDisconnected(disconnectedTarget);
        }

        private nint HandleWindowMessage(
            nint hWnd,
            uint uMsg,
            nuint wParam,
            nint lParam,
            nuint uIdSubclass,
            nuint dwRefData)
        {
            try
            {
                if (uMsg == WmEraseBkgnd)
                {
                    if (FillSurface((nint)wParam, hWnd))
                    {
                        return 1;
                    }
                }
                else if (uMsg == WmNcHitTest)
                {
                    if (TryHandleNcHitTestGap(hWnd, lParam))
                    {
                        return HtTransparent;
                    }
                }
                else if (uMsg == WmDpiChanged)
                {
                    if (s_hwndStates.TryGetValue(hWnd, out WindowTransparencyState? dpiState))
                    {
                        dpiState.CachedDpiScale = 0.0;
                    }
                }
                else if (uMsg == WmDwmCompositionChanged)
                {
                    ConfigureDwmForTransparency(hWnd);
                    return 0;
                }
                else if (uMsg == WmNcDestroy)
                {
                    s_hwndStates.TryRemove(hWnd, out _);
                    nint res = DefSubclassProc(hWnd, uMsg, wParam, lParam);
                    DetachSubclass();
                    return res;
                }
            }
            catch (Exception)
            {
                // Never propagate managed exceptions across native comctl32 SubclassProc boundary.
            }

            try
            {
                return DefSubclassProc(hWnd, uMsg, wParam, lParam);
            }
            catch (Exception)
            {
                // Never propagate managed exceptions across native comctl32 SubclassProc boundary.
                return 0;
            }
        }

        private bool FillSurface(nint hdc, nint hwnd)
        {
            if (hdc == 0 || !GetClientRect(hwnd, out RECT rect))
            {
                return false;
            }

            if (_blackBrush == 0)
            {
                _blackBrush = CreateSolidBrush(0);
            }

            if (_blackBrush == 0)
            {
                return false;
            }

            FillRect(hdc, ref rect, _blackBrush);
            return true;
        }

        private void ClearSurfaceWithCachedBrush(nint hwnd)
        {
            nint hdc = GetDC(hwnd);
            if (hdc == 0)
            {
                return;
            }

            try
            {
                FillSurface(hdc, hwnd);
            }
            finally
            {
                ReleaseDC(hwnd, hdc);
            }
        }

        private void DetachSubclass()
        {
            if (_subclassedHwnd != 0 && _subclassProc is not null)
            {
                try
                {
                    RemoveWindowSubclass(_subclassedHwnd, _subclassProc, _subclassId);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("TransparentWindowHelper", "Failed to remove window subclass during cleanup.", ex);
                }

                _subclassedHwnd = 0;
            }

            _subclassProc = null;

            if (_blackBrush != 0)
            {
                DeleteObject(_blackBrush);
                _blackBrush = 0;
            }
        }
    }
}
