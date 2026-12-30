using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace RollCallApp.WinUI3.Helpers;

internal static class WindowHelper
{
    private const int GwlpHwndParent = -8;

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    internal static bool IsPrimaryMouseButtonPressed() => (GetAsyncKeyState(0x01) & 0x8000) != 0;

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    private const int SwRestore = 9;
    private const int SwMinimize = 6;

    public static void TryApplySystemBackdrop(
        Window window,
        AppBackdropMaterial material = AppBackdropMaterial.Mica,
        bool keepActiveWhenUnfocused = false)
    {
        BackdropManager.ApplyToWindow(window, material, keepActiveWhenUnfocused);
    }

    public static void TryApplyBackdropForStyle(
        Window window,
        Styling.AppUiStyle style,
        AppBackdropMaterial material,
        bool keepActiveWhenUnfocused = false)
    {
        BackdropManager.ApplyForStyle(window, style, material, keepActiveWhenUnfocused);
    }

    public static void MinimizeWindow(Window window)
    {
        try
        {
            nint hwnd = WindowNative.GetWindowHandle(window);
            if (hwnd != 0)
            {
                ShowWindow(hwnd, SwMinimize);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowHelper", "Failed minimizing window.", ex);
        }
    }

    public static void ApplyWindowChromeForStyle(
        Window window,
        Styling.AppUiStyle style,
        UIElement? winUiTitleBar,
        bool resizable,
        bool minimizable,
        bool tallTitleBar)
    {
        try
        {
            AppWindow appWindow = window.AppWindow;
            if (style == Styling.AppUiStyle.LiquidGlass)
            {
                if (appWindow.Presenter is OverlappedPresenter lgPresenter)
                {
                    lgPresenter.IsResizable = false;
                    lgPresenter.IsMaximizable = false;
                    lgPresenter.IsMinimizable = minimizable;
                    lgPresenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
                }

                window.ExtendsContentIntoTitleBar = true;
                window.SetTitleBar(null);
                TransparentWindowHelper.ApplyFramelessTransparency(window);
                return;
            }

            // Restore standard Win32 chrome cleanly if transitioning out of Liquid Glass
            TransparentWindowHelper.RestoreStandardWindowFrame(window);

            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = resizable;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = minimizable;
                if (style == Styling.AppUiStyle.Material3)
                {
                    presenter.SetBorderAndTitleBar(true, false);
                }
                else
                {
                    presenter.SetBorderAndTitleBar(true, true);
                }
            }

            if (style == Styling.AppUiStyle.Material3)
            {
                window.ExtendsContentIntoTitleBar = true;
                window.SetTitleBar(null);
            }
            else
            {
                window.ExtendsContentIntoTitleBar = true;
                if (winUiTitleBar is not null)
                {
                    window.SetTitleBar(winUiTitleBar);
                }

                SetPreferredTitleBarHeight(appWindow, tallTitleBar);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowHelper", $"Failed applying window chrome for style '{style}'.", ex);
        }
    }

    public static double GetScaleFactor(Window window)
    {
        nint hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == 0)
        {
            return 1.0;
        }

        uint dpi = GetDpiForWindow(hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    public static void ApplyIcon(AppWindow appWindow)
    {
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(iconPath))
        {
            appWindow.SetIcon(iconPath);
        }
    }

    public static void ConfigurePrimaryWindow(
        Window window,
        UIElement? titleBarElement,
        int widthDip,
        int heightDip,
        bool alwaysOnTop,
        bool tallTitleBar,
        int? savedLeftPx = null,
        int? savedTopPx = null)
    {
        window.ExtendsContentIntoTitleBar = true;
        if (titleBarElement is not null)
        {
            window.SetTitleBar(titleBarElement);
        }

        AppWindow appWindow = window.AppWindow;
        ApplyIcon(appWindow);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = true;
            presenter.IsAlwaysOnTop = alwaysOnTop;
            presenter.SetBorderAndTitleBar(true, true);
        }

        SetPreferredTitleBarHeight(appWindow, tallTitleBar);

        double scale = GetScaleFactor(window);
        int widthPx = Math.Max(1, (int)Math.Round(widthDip * scale));
        int heightPx = Math.Max(1, (int)Math.Round(heightDip * scale));
        appWindow.Resize(new SizeInt32(widthPx, heightPx));

        if (savedLeftPx.HasValue && savedTopPx.HasValue)
        {
            DisplayArea nearest = DisplayArea.GetFromPoint(
                new PointInt32(savedLeftPx.Value + widthPx / 2, savedTopPx.Value + heightPx / 2),
                DisplayAreaFallback.Primary);
            RectInt32 wa = nearest.WorkArea;
            var (cx, cy) = Motion.SlotReelPhysics.ClampWindowPositionToWorkArea(
                savedLeftPx.Value,
                savedTopPx.Value,
                widthPx,
                heightPx,
                wa.X,
                wa.Y,
                wa.Width,
                wa.Height);
            appWindow.Move(new PointInt32(cx, cy));
            return;
        }

        DisplayArea displayArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        RectInt32 workArea = displayArea.WorkArea;
        int posX = workArea.X + (workArea.Width - widthPx) / 2;
        int posY = workArea.Y + (workArea.Height - heightPx) / 2;
        appWindow.Move(new PointInt32(posX, posY));
    }

    public static void BringWindowToForeground(Window window)
    {
        try
        {
            nint hwnd = WindowNative.GetWindowHandle(window);
            if (hwnd != 0)
            {
                if (IsIconic(hwnd))
                {
                    ShowWindow(hwnd, SwRestore);
                }

                SetForegroundWindow(hwnd);
            }

            window.Activate();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowHelper", "Failed to bring window to foreground.", ex);
        }
    }

    public static void ConfigureOwnedChildWindow(
        Window childWindow,
        Window owner,
        UIElement? titleBarElement,
        int widthDip,
        int heightDip,
        bool resizable,
        bool modal,
        bool tallTitleBar,
        int minWidthDip = 0,
        int minHeightDip = 0)
    {
        childWindow.ExtendsContentIntoTitleBar = true;
        if (titleBarElement is not null)
        {
            childWindow.SetTitleBar(titleBarElement);
        }

        AppWindow appWindow = childWindow.AppWindow;
        ApplyIcon(appWindow);
        appWindow.IsShownInSwitchers = false;

        bool ownerBound = SetWindowOwner(childWindow, owner);

        double scale = GetScaleFactor(owner);
        OverlappedPresenter presenter = resizable
            ? OverlappedPresenter.Create()
            : OverlappedPresenter.CreateForDialog();

        bool ownerTopMost = owner.AppWindow.Presenter is OverlappedPresenter ownerPresenter && ownerPresenter.IsAlwaysOnTop;
        presenter.IsAlwaysOnTop = ownerTopMost;
        presenter.IsResizable = resizable;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;

        if (resizable && minWidthDip > 0 && minHeightDip > 0)
        {
            presenter.PreferredMinimumWidth = Math.Max(1, (int)Math.Round(minWidthDip * scale));
            presenter.PreferredMinimumHeight = Math.Max(1, (int)Math.Round(minHeightDip * scale));
        }

        if (modal && ownerBound)
        {
            presenter.IsModal = true;
        }

        appWindow.SetPresenter(presenter);
        SetPreferredTitleBarHeight(appWindow, tallTitleBar);

        int widthPx = Math.Max(1, (int)Math.Round(widthDip * scale));
        int heightPx = Math.Max(1, (int)Math.Round(heightDip * scale));
        appWindow.Resize(new SizeInt32(widthPx, heightPx));

        CenterOverOwner(appWindow, owner.AppWindow, widthPx, heightPx);
    }

    public static void SetAlwaysOnTop(Window window, bool alwaysOnTop)
    {
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = alwaysOnTop;
        }
    }

    public static bool IsDarkTheme(FrameworkElement element, ElementTheme requestedTheme)
    {
        return requestedTheme switch
        {
            ElementTheme.Dark => true,
            ElementTheme.Light => false,
            _ => element.ActualTheme == ElementTheme.Dark
        };
    }

    public static void ApplyTheme(Window window, FrameworkElement rootElement, ElementTheme theme)
    {
        rootElement.RequestedTheme = theme;

        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        bool isDark = IsDarkTheme(rootElement, theme);
        AppWindowTitleBar titleBar = window.AppWindow.TitleBar;

        titleBar.PreferredTheme = theme switch
        {
            ElementTheme.Dark => TitleBarTheme.Dark,
            ElementTheme.Light => TitleBarTheme.Light,
            _ => isDark ? TitleBarTheme.Dark : TitleBarTheme.Light
        };

        bool isHighContrast = false;
        try
        {
            isHighContrast = new AccessibilitySettings().HighContrast;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowHelper", "Failed reading AccessibilitySettings.HighContrast.", ex);
        }

        if (isHighContrast)
        {
            titleBar.ButtonBackgroundColor = null;
            titleBar.ButtonInactiveBackgroundColor = null;
            titleBar.ButtonForegroundColor = null;
            titleBar.ButtonInactiveForegroundColor = null;
            titleBar.ButtonHoverForegroundColor = null;
            titleBar.ButtonHoverBackgroundColor = null;
            titleBar.ButtonPressedForegroundColor = null;
            titleBar.ButtonPressedBackgroundColor = null;
            return;
        }

        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (isDark)
        {
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 160, 160, 160);
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(28, 255, 255, 255);
            titleBar.ButtonPressedForegroundColor = Colors.White;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(48, 255, 255, 255);
        }
        else
        {
            titleBar.ButtonForegroundColor = Color.FromArgb(255, 26, 26, 26);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 120, 120, 120);
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(16, 0, 0, 0);
            titleBar.ButtonPressedForegroundColor = Colors.Black;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(32, 0, 0, 0);
        }
    }

    public static void ApplyTitleBarActivationVisual(UIElement titleBarElement, WindowActivatedEventArgs args)
    {
        titleBarElement.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.65 : 1.0;
    }

    private static void SetPreferredTitleBarHeight(AppWindow appWindow, bool tall)
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        try
        {
            appWindow.TitleBar.PreferredHeightOption = tall
                ? TitleBarHeightOption.Tall
                : TitleBarHeightOption.Standard;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowHelper", "Failed updating AppWindowTitleBar.PreferredHeightOption.", ex);
        }
    }

    private static bool SetWindowOwner(Window childWindow, Window owner)
    {
        try
        {
            nint ownerHwnd = WindowNative.GetWindowHandle(owner);
            nint childHwnd = WindowNative.GetWindowHandle(childWindow);
            if (ownerHwnd == 0 || childHwnd == 0)
            {
                return false;
            }

            Marshal.SetLastPInvokeError(0);
            nint prev = IntPtr.Size == 8
                ? SetWindowLongPtr64(childHwnd, GwlpHwndParent, ownerHwnd)
                : SetWindowLong32(childHwnd, GwlpHwndParent, (int)ownerHwnd);
            return prev != 0 || Marshal.GetLastPInvokeError() == 0;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowHelper", "Failed setting Win32 owner HWND on child window.", ex);
            return false;
        }
    }

    private static void CenterOverOwner(AppWindow child, AppWindow owner, int childWidthPx, int childHeightPx)
    {
        DisplayArea displayArea = DisplayArea.GetFromWindowId(owner.Id, DisplayAreaFallback.Nearest);
        RectInt32 workArea = displayArea.WorkArea;

        int centerX = owner.Position.X + (owner.Size.Width - childWidthPx) / 2;
        int centerY = owner.Position.Y + (owner.Size.Height - childHeightPx) / 2;

        // If the owner is small or docked near a screen edge, clamp safely inside WorkArea.
        int maxX = Math.Max(workArea.X, workArea.X + workArea.Width - childWidthPx);
        int maxY = Math.Max(workArea.Y, workArea.Y + workArea.Height - childHeightPx);
        int posX = Math.Clamp(centerX, workArea.X, maxX);
        int posY = Math.Clamp(centerY, workArea.Y, maxY);

        child.Move(new PointInt32(posX, posY));
    }
}
