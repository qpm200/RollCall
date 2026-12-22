using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace RollCallApp.WinUI3.Helpers;

internal static class WindowHelper
{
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

    public static void ConfigureFixedWindow(
        Window window,
        int widthDip,
        int heightDip,
        bool alwaysOnTop,
        Window? owner = null)
    {
        AppWindow appWindow = window.AppWindow;
        ApplyIcon(appWindow);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = alwaysOnTop;
            presenter.SetBorderAndTitleBar(true, true);
        }

        double scale = GetScaleFactor(owner ?? window);
        int widthPx = Math.Max(1, (int)Math.Round(widthDip * scale));
        int heightPx = Math.Max(1, (int)Math.Round(heightDip * scale));
        appWindow.Resize(new SizeInt32(widthPx, heightPx));

        DisplayArea displayArea = owner is not null
            ? DisplayArea.GetFromWindowId(owner.AppWindow.Id, DisplayAreaFallback.Primary)
            : DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        RectInt32 workArea = displayArea.WorkArea;

        int posX = workArea.X + (workArea.Width - widthPx) / 2;
        int posY = workArea.Y + (workArea.Height - heightPx) / 2;
        appWindow.Move(new PointInt32(posX, posY));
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
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (isDark)
        {
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 160, 160, 160);
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(32, 255, 255, 255);
            titleBar.ButtonPressedForegroundColor = Colors.White;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(52, 255, 255, 255);
        }
        else
        {
            titleBar.ButtonForegroundColor = Color.FromArgb(255, 26, 26, 26);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 120, 120, 120);
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(20, 0, 0, 0);
            titleBar.ButtonPressedForegroundColor = Colors.Black;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(36, 0, 0, 0);
        }
    }
}
