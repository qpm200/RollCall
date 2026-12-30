#if INCLUDE_CI_TOOLS
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RollCallApp.WinUI3.Setup;
using RollCallCore;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Captures real WinUI 3 XAML visual trees (Main App + Frameless Floating Installer)
/// to PNG using <see cref="RenderTargetBitmap"/>.
/// </summary>
internal static class UiScreenshotCapturer
{
    private static readonly string[] FallbackStudents =
    [
        "苏玉婷", "陈思枚", "陈文俊", "黄馨莹", "覃庞鑫", "徐婧雯",
        "古思帆", "何杰睿", "赖欣雨", "王云龙", "陈诗雨", "蔡朝然"
    ];

    public static async Task RunAsync(App app, string outputDirectory, string? rosterFilePath)
    {
        Directory.CreateDirectory(outputDirectory);
        var createdWindows = new List<Window>();
        bool previousAnimationsPref = app.AnimationsUserPreference;
        app.SetAnimationsUserPreference(false);

        string stage = "init";

        try
        {
            stage = "load_roster";
            RosterEntry[] sampleRoster = LoadSampleRoster(rosterFilePath);
            int totalCount = sampleRoster.Length;
            int activeCount = sampleRoster.Count(e => !e.IsExcluded);

            using var service = new MemoryRollCallService();
            var store = new InMemoryRosterStore(sampleRoster);
            var weightStore = new InMemoryWeightStateStore();

            stage = "create_main_window";
            var mainWindow = new MainWindow(service, store, weightStore);
            createdWindows.Add(mainWindow);
            mainWindow.PauseEdgeAutoHide();
            stage = "activate_main_window";
            mainWindow.Activate();
            mainWindow.EnsureActiveChromeForCapture();
            // Allow async BitmapImage decoding for app_icon_titlebar.png before capture #1
            await Task.Delay(500);

            stage = "capture_main_light_idle";
            mainWindow.SetPreviewState("准备点名", isRolling: false, activeCount, totalCount);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_main_light_idle.png"));

            stage = "capture_main_light_selected";
            mainWindow.SetPreviewState("苏玉婷", isRolling: false, activeCount, totalCount);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_main_light_selected.png"));

            stage = "capture_main_dark_rolling";
            mainWindow.SetPreviewState("张学诚", isRolling: true, activeCount, totalCount);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Dark,
                Path.Combine(outputDirectory, "winui3_main_dark_rolling.png"));

            stage = "capture_main_light_empty";
            mainWindow.SetPreviewState(MainWindow.EmptyPoolDisplayText, isRolling: false, 0, totalCount, showEmptyState: true);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_main_light_empty.png"));

            stage = "create_roster_window";
            var rosterWindow = new RosterManagerWindow(mainWindow, sampleRoster, RosterPathResolver.GetExecutableDirectoryFilePath(), fileExists: true);
            createdWindows.Add(rosterWindow);
            rosterWindow.Activate();
            rosterWindow.EnsureActiveChromeForCapture();

            stage = "capture_roster_light";
            rosterWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, rosterWindow, rosterWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_roster_light.png"));

            stage = "capture_roster_dark";
            rosterWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, rosterWindow, rosterWindow.RootElement, ElementTheme.Dark,
                Path.Combine(outputDirectory, "winui3_roster_dark.png"));

            stage = "capture_roster_empty_search_light";
            rosterWindow.SetFilterForCapture("无此人", onlyExcluded: false);
            rosterWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, rosterWindow, rosterWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_roster_empty_search_light.png"));

            rosterWindow.Close();
            createdWindows.Remove(rosterWindow);

            stage = "create_leaderboard_window";
            service.ImportWeightState(BuildSampleLeaderboardSnapshot(sampleRoster));
            var leaderboardWindow = new LeaderboardWindow(
                mainWindow,
                service.GetLeaderboard(),
                service.TotalDrawCount,
                onResetRequested: () => (service.GetLeaderboard(), service.TotalDrawCount));
            createdWindows.Add(leaderboardWindow);
            leaderboardWindow.Activate();
            leaderboardWindow.EnsureActiveChromeForCapture();

            stage = "capture_leaderboard_light";
            leaderboardWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, leaderboardWindow, leaderboardWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_leaderboard_light.png"));

            stage = "capture_leaderboard_dark";
            leaderboardWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, leaderboardWindow, leaderboardWindow.RootElement, ElementTheme.Dark,
                Path.Combine(outputDirectory, "winui3_leaderboard_dark.png"));

            leaderboardWindow.Close();
            createdWindows.Remove(leaderboardWindow);

            stage = "create_change_title_window";
            var titleWindow = new ChangeTitleWindow(mainWindow, AppSettings.DefaultWindowTitle);
            createdWindows.Add(titleWindow);
            titleWindow.Activate();
            titleWindow.EnsureActiveChromeForCapture();

            stage = "capture_change_title_light";
            titleWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, titleWindow, titleWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_change_title_light.png"));

            titleWindow.Close();
            createdWindows.Remove(titleWindow);

            // =====================================================================
            // Android 16 Material 3 Expressive real WinUI 3 XAML captures (8 views)
            // =====================================================================
            stage = "md3_setup";
            app.SetMonetSeed(Styling.MonetSeedPreset.PixelBlue);
            app.SetUiStyle(Styling.AppUiStyle.Material3);
            mainWindow.Activate();
            mainWindow.EnsureActiveChromeForCapture();

            stage = "capture_md3_main_light_compact";
            mainWindow.SetMd3PreviewCompact("苏玉婷", showEmptyState: false);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_md3_main_light_compact.png"));

            stage = "capture_md3_main_light_dial_locked";
            mainWindow.SetMd3PreviewDialLocked("张明明");
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_md3_main_light_dial_locked.png"));

            stage = "capture_md3_main_dark_dial_spinning";
            app.SetMonetSeed(Styling.MonetSeedPreset.Sage);
            mainWindow.SetMd3PreviewDialSpinning("苏玉婷");
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Dark,
                Path.Combine(outputDirectory, "winui3_md3_main_dark_dial_spinning.png"));

            stage = "capture_md3_main_light_menu";
            app.SetMonetSeed(Styling.MonetSeedPreset.PixelBlue);
            app.SetTheme(ElementTheme.Light);
            mainWindow.SetMd3PreviewCascadingMenu("monet");
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_md3_main_light_menu.png"));
            mainWindow.HideMd3PreviewMenuOverlay();

            stage = "capture_md3_main_light_drop_overlay";
            mainWindow.SetMd3PreviewCompact("苏玉婷", showEmptyState: false);
            mainWindow.SetDropOverlayPreviewForCapture(true);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_md3_main_light_drop_overlay.png"));
            mainWindow.SetDropOverlayPreviewForCapture(false);

            mainWindow.SetMd3PreviewCompact("准备点名", showEmptyState: false);

            stage = "create_md3_dialog_update";
            var md3UpdateDialog = new RollCallDialogWindow(
                mainWindow,
                BuildSampleUpdateDialogRequest(),
                Styling.AppUiStyle.Material3,
                overrideDark: false);
            createdWindows.Add(md3UpdateDialog);
            md3UpdateDialog.Activate();
            md3UpdateDialog.SnapPreviewProgress(0.62, "正在多线程下载 (6 线程) 62% · 18.2 / 29.4 MB · 11.4 MB/s");
            await CaptureRootAsync(app, md3UpdateDialog, md3UpdateDialog.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_md3_dialog_update_light.png"));
            md3UpdateDialog.Close();
            createdWindows.Remove(md3UpdateDialog);

            stage = "create_md3_roster_window";
            var md3RosterWindow = new RosterManagerWindow(mainWindow, sampleRoster, RosterPathResolver.GetExecutableDirectoryFilePath(), fileExists: true);
            createdWindows.Add(md3RosterWindow);
            md3RosterWindow.Activate();
            md3RosterWindow.EnsureActiveChromeForCapture();

            stage = "capture_md3_roster_light";
            md3RosterWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, md3RosterWindow, md3RosterWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_md3_roster_light.png"));

            stage = "capture_md3_roster_dark";
            md3RosterWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, md3RosterWindow, md3RosterWindow.RootElement, ElementTheme.Dark,
                Path.Combine(outputDirectory, "winui3_md3_roster_dark.png"));

            md3RosterWindow.Close();
            createdWindows.Remove(md3RosterWindow);

            stage = "create_md3_leaderboard_window";
            var md3LeaderboardWindow = new LeaderboardWindow(
                mainWindow,
                service.GetLeaderboard(),
                service.TotalDrawCount,
                onResetRequested: () => (service.GetLeaderboard(), service.TotalDrawCount));
            createdWindows.Add(md3LeaderboardWindow);
            md3LeaderboardWindow.Activate();
            md3LeaderboardWindow.EnsureActiveChromeForCapture();

            stage = "capture_md3_leaderboard_light";
            md3LeaderboardWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, md3LeaderboardWindow, md3LeaderboardWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_md3_leaderboard_light.png"));

            stage = "capture_md3_leaderboard_dark";
            md3LeaderboardWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, md3LeaderboardWindow, md3LeaderboardWindow.RootElement, ElementTheme.Dark,
                Path.Combine(outputDirectory, "winui3_md3_leaderboard_dark.png"));

            md3LeaderboardWindow.Close();
            createdWindows.Remove(md3LeaderboardWindow);

            stage = "create_md3_change_title_window";
            var md3TitleWindow = new ChangeTitleWindow(mainWindow, AppSettings.DefaultWindowTitle);
            createdWindows.Add(md3TitleWindow);
            md3TitleWindow.Activate();
            md3TitleWindow.EnsureActiveChromeForCapture();

            stage = "capture_md3_change_title_light";
            md3TitleWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, md3TitleWindow, md3TitleWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_md3_change_title_light.png"));

            md3TitleWindow.Close();
            createdWindows.Remove(md3TitleWindow);

            // =====================================================================
            // Apple Liquid Glass v5 (Win2D + D2D1 HLSL PixelShaderEffect) captures
            // =====================================================================
            stage = "lg_setup";
            app.SetTheme(ElementTheme.Light);
            app.SetUiStyle(Styling.AppUiStyle.LiquidGlass);
            mainWindow.Activate();
            mainWindow.EnsureActiveChromeForCapture();

            stage = "capture_lg_main_light_floating";
            mainWindow.SetLiquidGlassPreviewFloating("苏玉婷", isDark: false);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_lg_main_light_floating.png"));

            bool lgGpuShaderActive = mainWindow.IsLiquidGlassGpuShaderActive;

            stage = "capture_lg_main_light_dynamic_island";
            mainWindow.SetLiquidGlassPreviewDynamicIsland("苏玉婷", isDark: false);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_lg_main_light_dynamic_island.png"));

            stage = "capture_lg_main_light_drop_overlay";
            mainWindow.SetLiquidGlassPreviewFloating("苏玉婷", isDark: false);
            mainWindow.SetDropOverlayPreviewForCapture(true);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_lg_main_light_drop_overlay.png"));
            mainWindow.SetDropOverlayPreviewForCapture(false);

            stage = "capture_lg_main_light_spotlight_rolling";
            mainWindow.SetLiquidGlassPreviewSpotlightRolling("苏玉婷", isDark: false);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_lg_main_light_spotlight_rolling.png"));

            stage = "capture_lg_main_dark_floating";
            mainWindow.SetLiquidGlassPreviewFloating("张学诚", isDark: true);
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Dark,
                Path.Combine(outputDirectory, "winui3_lg_main_dark_floating.png"));

            stage = "capture_lg_main_light_menu_submenu";
            app.SetTheme(ElementTheme.Light);
            mainWindow.SetLiquidGlassPreviewCascadingMenu("style");
            mainWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, mainWindow, mainWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_lg_main_light_menu_submenu.png"));

            mainWindow.SetLiquidGlassPreviewFloating("准备点名", isDark: false);
            mainWindow.ClearLiquidGlassPreviewWallpaper();

            stage = "create_lg_dialog_update_light";
            var lgUpdateDialogLight = new RollCallDialogWindow(
                mainWindow,
                BuildSampleUpdateDialogRequest(),
                Styling.AppUiStyle.LiquidGlass,
                overrideDark: false);
            createdWindows.Add(lgUpdateDialogLight);
            lgUpdateDialogLight.Activate();
            lgUpdateDialogLight.SetPreviewWallpaper(true);
            lgUpdateDialogLight.SnapPreviewProgress(0.62, "正在多线程下载 (6 线程) 62% · 18.2 / 29.4 MB · 11.4 MB/s");
            await CaptureRootAsync(app, lgUpdateDialogLight, lgUpdateDialogLight.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_lg_dialog_update_light.png"));
            lgUpdateDialogLight.Close();
            createdWindows.Remove(lgUpdateDialogLight);

            stage = "create_lg_dialog_update_dark";
            var lgUpdateDialogDark = new RollCallDialogWindow(
                mainWindow,
                BuildSampleUpdateDialogRequest(),
                Styling.AppUiStyle.LiquidGlass,
                overrideDark: true);
            createdWindows.Add(lgUpdateDialogDark);
            lgUpdateDialogDark.Activate();
            lgUpdateDialogDark.SetPreviewWallpaper(true);
            lgUpdateDialogDark.SnapPreviewProgress(0.62, "正在多线程下载 (6 线程) 62% · 18.2 / 29.4 MB · 11.4 MB/s");
            await CaptureRootAsync(app, lgUpdateDialogDark, lgUpdateDialogDark.RootElement, ElementTheme.Dark,
                Path.Combine(outputDirectory, "winui3_lg_dialog_update_dark.png"));
            lgUpdateDialogDark.Close();
            createdWindows.Remove(lgUpdateDialogDark);

            stage = "create_lg_roster_window";
            var lgRosterWindow = new RosterManagerWindow(mainWindow, sampleRoster, RosterPathResolver.GetExecutableDirectoryFilePath(), fileExists: true);
            createdWindows.Add(lgRosterWindow);
            lgRosterWindow.Activate();
            lgRosterWindow.SetLiquidGlassPreviewWallpaper(true);
            lgRosterWindow.EnsureActiveChromeForCapture();

            stage = "capture_lg_roster_light";
            lgRosterWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, lgRosterWindow, lgRosterWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_lg_roster_light.png"));

            stage = "capture_lg_roster_dark";
            lgRosterWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, lgRosterWindow, lgRosterWindow.RootElement, ElementTheme.Dark,
                Path.Combine(outputDirectory, "winui3_lg_roster_dark.png"));

            lgRosterWindow.Close();
            createdWindows.Remove(lgRosterWindow);

            stage = "create_lg_leaderboard_window";
            var lgLeaderboardWindow = new LeaderboardWindow(
                mainWindow,
                service.GetLeaderboard(),
                service.TotalDrawCount,
                onResetRequested: () => (service.GetLeaderboard(), service.TotalDrawCount));
            createdWindows.Add(lgLeaderboardWindow);
            lgLeaderboardWindow.Activate();
            lgLeaderboardWindow.SetLiquidGlassPreviewWallpaper(true);
            lgLeaderboardWindow.EnsureActiveChromeForCapture();

            stage = "capture_lg_leaderboard_light";
            lgLeaderboardWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, lgLeaderboardWindow, lgLeaderboardWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_lg_leaderboard_light.png"));

            stage = "capture_lg_leaderboard_dark";
            lgLeaderboardWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, lgLeaderboardWindow, lgLeaderboardWindow.RootElement, ElementTheme.Dark,
                Path.Combine(outputDirectory, "winui3_lg_leaderboard_dark.png"));

            lgLeaderboardWindow.Close();
            createdWindows.Remove(lgLeaderboardWindow);

            stage = "create_lg_change_title_window";
            var lgTitleWindow = new ChangeTitleWindow(mainWindow, AppSettings.DefaultWindowTitle);
            createdWindows.Add(lgTitleWindow);
            lgTitleWindow.Activate();
            lgTitleWindow.SetLiquidGlassPreviewWallpaper(true);
            lgTitleWindow.EnsureActiveChromeForCapture();

            stage = "capture_lg_change_title_light";
            lgTitleWindow.EnsureActiveChromeForCapture();
            await CaptureRootAsync(app, lgTitleWindow, lgTitleWindow.RootElement, ElementTheme.Light,
                Path.Combine(outputDirectory, "winui3_lg_change_title_light.png"));

            lgTitleWindow.Close();
            createdWindows.Remove(lgTitleWindow);

            app.SetTheme(ElementTheme.Light);
            app.SetUiStyle(Styling.AppUiStyle.WinUI);

            // Create and activate InstallerWindow BEFORE closing MainWindow so the WinUI 3
            // message loop never sees zero open windows and shuts down prematurely.
            stage = "create_installer_window";
            var installerWindow = new InstallerWindow(AppContext.BaseDirectory, uninstallMode: false);
            createdWindows.Add(installerWindow);
            installerWindow.Activate();

            mainWindow.Close();
            createdWindows.Remove(mainWindow);

            stage = "capture_setup_step1";
            installerWindow.SetCaptureWallpaper(darkDesktop: false);
            installerWindow.SetPreviewStepForCapture(0);
            await CaptureElementAsync(installerWindow, installerWindow.RootElement,
                Path.Combine(outputDirectory, "winui3_setup_step1_location_light.png"));

            stage = "capture_setup_step2";
            installerWindow.SetCaptureWallpaper(darkDesktop: false);
            installerWindow.SetPreviewStepForCapture(1);
            await CaptureElementAsync(installerWindow, installerWindow.RootElement,
                Path.Combine(outputDirectory, "winui3_setup_step2_options_light.png"));

            stage = "capture_setup_step3";
            installerWindow.SetCaptureWallpaper(darkDesktop: false);
            installerWindow.SetPreviewStepForCapture(2,
                sampleUrl: "https://school.example.edu/rosters/24cs2.txt",
                sampleUrlStatus: "✓ 已识别 38 人");
            await CaptureElementAsync(installerWindow, installerWindow.RootElement,
                Path.Combine(outputDirectory, "winui3_setup_step3_roster_light.png"));

            stage = "capture_setup_step4_rolling_dark";
            installerWindow.SetCaptureWallpaper(darkDesktop: true);
            installerWindow.SetPreviewStepForCapture(3, progressPct: 48.6, progressSpinning: true, stageWord: "释放组件");
            await CaptureElementAsync(installerWindow, installerWindow.RootElement,
                Path.Combine(outputDirectory, "winui3_setup_step4_rolling_dark.png"));

            stage = "capture_setup_step4_done100_light";
            installerWindow.SetCaptureWallpaper(darkDesktop: false);
            installerWindow.SetPreviewStepForCapture(3, progressPct: 100.0, progressSpinning: false, stageWord: "安装完成");
            await CaptureElementAsync(installerWindow, installerWindow.RootElement,
                Path.Combine(outputDirectory, "winui3_setup_step4_done100_light.png"));

            stage = "capture_setup_step5";
            installerWindow.SetCaptureWallpaper(darkDesktop: false);
            installerWindow.SetPreviewStepForCapture(4);
            await CaptureElementAsync(installerWindow, installerWindow.RootElement,
                Path.Combine(outputDirectory, "winui3_setup_step5_complete_light.png"));

            stage = "capture_setup_uninstall_dark";
            installerWindow.SetCaptureWallpaper(darkDesktop: true);
            installerWindow.SetPreviewStepForCapture(0, uninstallPreview: true);
            await CaptureElementAsync(installerWindow, installerWindow.RootElement,
                Path.Combine(outputDirectory, "winui3_setup_uninstall_dark.png"));

            string diagText = $"{TransparentWindowHelper.LastDiagnostics}{Environment.NewLine}LiquidGlassGpuShaderActive={lgGpuShaderActive}";
            await File.WriteAllTextAsync(
                Path.Combine(outputDirectory, "transparency-diag.txt"),
                diagText,
                new UTF8Encoding(false));

            installerWindow.Close();
            createdWindows.Remove(installerWindow);
        }
        catch (Exception ex)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine($"Stage: {stage}");
                sb.AppendLine($"BaseDirectory: {AppContext.BaseDirectory}");
                sb.AppendLine($"HResult: 0x{ex.HResult:X8}");
                sb.AppendLine($"Exception: {ex}");
                if (ex.InnerException is not null)
                {
                    sb.AppendLine($"InnerException (0x{ex.InnerException.HResult:X8}): {ex.InnerException}");
                }

                await File.WriteAllTextAsync(
                    Path.Combine(outputDirectory, "capture-error.txt"),
                    sb.ToString(),
                    new UTF8Encoding(false));
            }
            catch (Exception writeEx)
            {
                AppLogger.Warn("UiScreenshotCapturer", "Failed writing capture-error.txt.", writeEx);
            }
        }
        finally
        {
            foreach (Window w in createdWindows)
            {
                try
                {
                    w.Close();
                }
                catch (Exception closeEx)
                {
                    AppLogger.Warn("UiScreenshotCapturer", "Failed closing screenshot window during cleanup.", closeEx);
                }
            }

            app.SetAnimationsUserPreference(previousAnimationsPref);
            app.Exit();
        }
    }

    private static async Task CaptureRootAsync(
        App app,
        Window window,
        Grid rootGrid,
        ElementTheme theme,
        string filePath)
    {
        app.SetTheme(theme);
        WindowHelper.ApplyTheme(window, rootGrid, theme);

        bool preserveExistingBackground =
            (app.CurrentUiStyle == Styling.AppUiStyle.Material3 && rootGrid.Background is not null) ||
            app.CurrentUiStyle == Styling.AppUiStyle.LiquidGlass;
        Brush? previousBackground = rootGrid.Background;
        if (!preserveExistingBackground)
        {
            Color backdropColor = theme == ElementTheme.Dark
                ? Color.FromArgb(255, 32, 32, 32)
                : Color.FromArgb(255, 243, 243, 243);
            rootGrid.Background = new SolidColorBrush(backdropColor);
        }

        try
        {
            int settleMs = app.CurrentUiStyle == Styling.AppUiStyle.LiquidGlass ? 340 : 240;
            await CaptureElementAsync(window, rootGrid, filePath, settleMs);
        }
        finally
        {
            if (!preserveExistingBackground)
            {
                rootGrid.Background = previousBackground;
            }
        }
    }

    private static async Task CaptureElementAsync(Window window, FrameworkElement rootElement, string filePath, int settleDelayMs = 240)
    {
        rootElement.UpdateLayout();
        await Task.Delay(settleDelayMs);
        rootElement.UpdateLayout();

        var renderTarget = new RenderTargetBitmap();
        await renderTarget.RenderAsync(rootElement);

        if (renderTarget.PixelWidth <= 0 || renderTarget.PixelHeight <= 0)
        {
            throw new InvalidOperationException($"RenderTargetBitmap produced empty image for {Path.GetFileName(filePath)}.");
        }

        IBuffer pixelBuffer = await renderTarget.GetPixelsAsync();
        byte[] pixels = pixelBuffer.ToArray();
        double dpi = 96.0 * WindowHelper.GetScaleFactor(window);

        using var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        using IRandomAccessStream randomAccessStream = fileStream.AsRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, randomAccessStream);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            (uint)renderTarget.PixelWidth,
            (uint)renderTarget.PixelHeight,
            dpi,
            dpi,
            pixels);
        await encoder.FlushAsync();
    }

    private static RosterEntry[] LoadSampleRoster(string? rosterFilePath)
    {
        RosterEntry[] loaded = [];
        string? candidate = !string.IsNullOrWhiteSpace(rosterFilePath)
            ? rosterFilePath
            : RosterPathResolver.ResolveInitialRosterPath();

        if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
        {
            loaded = new TextFileNameLoader().LoadRoster(candidate).Entries;
        }

        if (loaded.Length == 0)
        {
            loaded = FallbackStudents.Select(name => new RosterEntry(name, false)).ToArray();
        }

        if (loaded.Any(e => e.IsExcluded))
        {
            return loaded;
        }

        return loaded.Select(e =>
            e.Name is "陈文俊" or "王云龙"
                ? e.WithExcluded(true)
                : e).ToArray();
    }

    private sealed class InMemoryRosterStore(RosterEntry[] entries) : IRosterStore
    {
        private readonly RosterEntry[] _entries = entries;

        public string[] LoadNames(string filePath) =>
            _entries.Where(e => !e.IsExcluded).Select(e => e.Name).ToArray();

        public RosterFileData LoadRoster(string filePath) =>
            new(_entries, fileExists: true, new UTF8Encoding(false), "\r\n");

        public void SaveRoster(string filePath, IEnumerable<RosterEntry> entries, Encoding? encoding = null, string? newLine = null)
        {
        }
    }

    private static DynamicWeightSnapshot BuildSampleLeaderboardSnapshot(RosterEntry[] sampleRoster)
    {
        int[] sampleCounts = [9, 7, 6, 5, 5, 4, 4, 3, 3, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1];
        var snapshot = new DynamicWeightSnapshot();
        int total = 0;

        for (int i = 0; i < sampleRoster.Length; i++)
        {
            int count = i < sampleCounts.Length ? sampleCounts[i] : 0;
            total += count;
            snapshot.Students.Add(new StudentDrawRecord(
                sampleRoster[i].Name,
                drawCount: count,
                effectiveCountOffset: 0.0,
                lastDrawRound: count > 0 ? total : -1,
                lastDrawUtc: count > 0 ? DateTime.UtcNow.AddMinutes(-(i + 1)) : null));
        }

        snapshot.TotalDraws = total;
        return snapshot;
    }

    private static RollCallDialogRequest BuildSampleUpdateDialogRequest() => new()
    {
        Title = "发现新版本 v3.10.0",
        Subtitle = $"当前 v{InstallerEngine.AppVersion}  →  最新 v3.10.0（绿色版原地更新）",
        NotesText = "• 三风格统一弹窗、顶部灵动岛自动贴边隐藏与抗闪烁风格切换\n• 全面优化 Win2D 折射 GPU 管线、x:Load 延迟视觉树与 0Hz 静止节能\n• 完整支持键盘导航、空格直出与全风格滚动数字动效",
        IconGlyph = "\uE896",
        ToggleLabel = "忽略 v3.10.0，下次不再提醒",
        PrimaryButtonText = "立即更新",
        SecondaryButtonText = "浏览器下载",
        CloseButtonText = "稍后再说",
        PreferStandaloneOnWinUI = true,
        WidthDip = 436,
        HeightDip = 372
    };

    private sealed class InMemoryWeightStateStore : IWeightStateStore
    {
        public DynamicWeightSnapshot Load(string filePath) => new();

        public void Save(string filePath, DynamicWeightSnapshot snapshot)
        {
        }
    }
}
#endif
