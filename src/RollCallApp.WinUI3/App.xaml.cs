using Microsoft.UI.Xaml;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Setup;
using RollCallApp.WinUI3.Styling;
using RollCallCore;

namespace RollCallApp.WinUI3;

public partial class App : Application
{
    private readonly IRollCallService _rollService = new MemoryRollCallService();
    private readonly IRosterStore _rosterStore = new TextFileNameLoader();
    private readonly Dictionary<(MonetSeedPreset Preset, bool IsDark, uint AccentKey), Md3ThemeBrushes> _md3BrushCache = new();
    private Windows.UI.ViewManagement.UISettings? _uiSettings;
    private uint _cachedSystemAccentKey;
    private MainWindow? _mainWindow;
    private InstallerWindow? _installerWindow;
    private SingleInstanceGuard? _singleInstanceGuard;

    internal AppSettings Settings { get; private set; } = new();
    internal string SettingsPath { get; private set; } = string.Empty;

    public ElementTheme CurrentTheme { get; private set; } = ElementTheme.Default;

    public AppBackdropMaterial CurrentBackdropMaterial { get; private set; } = AppBackdropMaterial.Mica;

    public AppUiStyle CurrentUiStyle { get; private set; } = AppUiStyle.WinUI;

    public MonetSeedPreset CurrentMonetSeed { get; private set; } = MonetSeedPreset.System;

    public bool CurrentLiquidGlassDesktopRefraction { get; private set; } = true;

    public bool AnimationsUserPreference { get; private set; } = true;

    public bool IsAnimationsEnabled =>
        AnimationsUserPreference && Controls.SlotReelPresenter.IsSystemAnimationsEnabled();

    public event Action<ElementTheme>? ThemeChanged;
    public event Action<AppBackdropMaterial>? BackdropMaterialChanged;
    public event Action<AppUiStyle>? UiStyleChanged;
    public event Action<MonetSeedPreset>? MonetSeedChanged;
    public event Action<bool>? LiquidGlassDesktopRefractionChanged;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        InitializeSystemColorWatcher();
    }

    public void SetTheme(ElementTheme theme)
    {
        CurrentTheme = theme;
        Settings.SetElementTheme(theme);
        ThemeChanged?.Invoke(theme);
    }

    public void SetBackdropMaterial(AppBackdropMaterial material)
    {
        CurrentBackdropMaterial = material;
        Settings.SetBackdropMaterial(material);
        BackdropMaterialChanged?.Invoke(material);
    }

    public void SetUiStyle(AppUiStyle style)
    {
        if (CurrentUiStyle == style)
        {
            return;
        }

        CurrentUiStyle = style;
        Settings.SetUiStyle(style);
        UiStyleChanged?.Invoke(style);
    }

    public void SetMonetSeed(MonetSeedPreset preset)
    {
        if (CurrentMonetSeed == preset)
        {
            return;
        }

        CurrentMonetSeed = preset;
        Settings.SetMonetSeed(preset);
        MonetSeedChanged?.Invoke(preset);
    }

    public void SetLiquidGlassDesktopRefraction(bool enabled)
    {
        if (CurrentLiquidGlassDesktopRefraction == enabled)
        {
            return;
        }

        CurrentLiquidGlassDesktopRefraction = enabled;
        Settings.LiquidGlassDesktopRefraction = enabled;
        LiquidGlassDesktopRefractionChanged?.Invoke(enabled);
    }

    public Md3ThemeBrushes CreateMd3Brushes(bool isDark)
    {
        MonetSeedPreset preset = CurrentMonetSeed;
        uint accentKey = preset == MonetSeedPreset.System ? _cachedSystemAccentKey : 0u;
        var cacheKey = (preset, isDark, accentKey);
        if (_md3BrushCache.TryGetValue(cacheKey, out Md3ThemeBrushes? cached))
        {
            return cached;
        }

        Md3ThemeBrushes created = Md3ThemeBrushes.Create(preset, isDark);
        if (_md3BrushCache.Count >= 16)
        {
            _md3BrushCache.Clear();
        }

        _md3BrushCache[cacheKey] = created;
        return created;
    }

    private void InitializeSystemColorWatcher()
    {
        try
        {
            _uiSettings = new Windows.UI.ViewManagement.UISettings();
            _cachedSystemAccentKey = ReadSystemAccentKey(_uiSettings);
            _uiSettings.ColorValuesChanged += OnSystemColorValuesChanged;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("App", "Failed initializing UISettings.ColorValuesChanged watcher.", ex);
        }
    }

    private void OnSystemColorValuesChanged(Windows.UI.ViewManagement.UISettings sender, object args)
    {
        uint nextKey = ReadSystemAccentKey(sender);
        if (nextKey == _cachedSystemAccentKey)
        {
            return;
        }

        _cachedSystemAccentKey = nextKey;
        MainWindow? mainWindow = _mainWindow;
        if (mainWindow is null)
        {
            return;
        }

        _ = mainWindow.DispatcherQueue.TryEnqueue(() =>
        {
            _md3BrushCache.Clear();
            if (CurrentMonetSeed == MonetSeedPreset.System)
            {
                MonetSeedChanged?.Invoke(CurrentMonetSeed);
            }
        });
    }

    private static uint ReadSystemAccentKey(Windows.UI.ViewManagement.UISettings settings)
    {
        try
        {
            Windows.UI.Color accent = settings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
            return ((uint)accent.R << 16) | ((uint)accent.G << 8) | accent.B;
        }
        catch
        {
            return 0u;
        }
    }

    public void SetAnimationsUserPreference(bool enabled)
    {
        AnimationsUserPreference = enabled;
        Settings.AnimationsEnabled = enabled;
    }

    internal void SaveSettings()
    {
        if (string.IsNullOrWhiteSpace(SettingsPath))
        {
            return;
        }

        SettingsPath = AppSettingsStore.Save(Settings, SettingsPath);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        LaunchArguments launch = LaunchArguments.Parse(Environment.GetCommandLineArgs());

#if INCLUDE_CI_TOOLS
        if (launch.CaptureMode)
        {
            string outputDirectory = string.IsNullOrWhiteSpace(launch.CaptureDir)
                ? Path.Combine(AppContext.BaseDirectory, "ui-screenshots")
                : launch.CaptureDir;
            _ = UiScreenshotCapturer.RunAsync(this, outputDirectory, launch.RosterPath);
            return;
        }
#endif

        if (launch.SetupMode || launch.UninstallMode)
        {
            string? sanitizedPayload = launch.SanitizedPayloadDir;
            string? sanitizedUpdateTarget = launch.SanitizedUpdateTargetDir;

            bool needsElevation = launch.UninstallMode ||
                string.IsNullOrWhiteSpace(sanitizedUpdateTarget) ||
                !InstallerEngine.CanWriteToDirectory(sanitizedUpdateTarget);

            if (needsElevation && !InstallerEngine.IsRunningAsAdministrator() && !launch.ElevatedRetry)
            {
                string relaunchArgs = BuildElevatedRelaunchArgs(launch.UninstallMode, launch.QuietMode, sanitizedPayload, sanitizedUpdateTarget);
                if (InstallerEngine.TryRestartElevated(relaunchArgs))
                {
                    Exit();
                    return;
                }
            }

            if (launch.UninstallMode && launch.QuietMode)
            {
                _ = RunQuietUninstallAsync();
                return;
            }

            _installerWindow = new InstallerWindow(sanitizedPayload, launch.UninstallMode, sanitizedUpdateTarget);
            _installerWindow.Activate();
            return;
        }

        if (!SingleInstanceGuard.TryAcquire(out SingleInstanceGuard? guard))
        {
            Environment.Exit(0);
            return;
        }

        _singleInstanceGuard = guard;

        (AppSettings loadedSettings, string settingsPath) = AppSettingsStore.Load();
        Settings = loadedSettings;
        SettingsPath = settingsPath;
        CurrentTheme = loadedSettings.ResolveElementTheme();
        CurrentBackdropMaterial = loadedSettings.ResolveBackdropMaterial();
        CurrentUiStyle = loadedSettings.ResolveUiStyle();
        CurrentMonetSeed = loadedSettings.ResolveMonetSeed();
        CurrentLiquidGlassDesktopRefraction = loadedSettings.LiquidGlassDesktopRefraction;
        AnimationsUserPreference = loadedSettings.AnimationsEnabled;

        _mainWindow = new MainWindow(_rollService, _rosterStore, initialRosterPath: launch.RosterPath, initialSettings: loadedSettings);
        if (_singleInstanceGuard is not null)
        {
            _singleInstanceGuard.WakeRequested += () => _mainWindow?.WakeFromAnotherInstance();
        }

        _mainWindow.Closed += OnMainWindowClosed;
        _mainWindow.Activate();
    }

    private static string BuildElevatedRelaunchArgs(
        bool uninstallMode,
        bool quietMode,
        string? sanitizedPayload,
        string? sanitizedUpdateTarget)
    {
        if (uninstallMode)
        {
            return quietMode ? "--uninstall --quiet --elevated" : "--uninstall --elevated";
        }

        var parts = new List<string> { "--setup" };
        if (!string.IsNullOrWhiteSpace(sanitizedPayload))
        {
            parts.Add($"--payload \"{sanitizedPayload}\"");
        }

        if (!string.IsNullOrWhiteSpace(sanitizedUpdateTarget))
        {
            parts.Add($"--update \"{sanitizedUpdateTarget}\"");
        }

        parts.Add("--elevated");
        return string.Join(" ", parts);
    }

    private static async Task RunQuietUninstallAsync()
    {
        int exitCode = 1;
        try
        {
            (bool ok, string? error) = await InstallerEngine.UninstallAsync(
                AppContext.BaseDirectory,
                keepRoster: true).ConfigureAwait(false);
            if (!ok)
            {
                AppLogger.Error("App.QuietUninstall", $"Quiet uninstall failed: {error}");
            }

            exitCode = ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            AppLogger.Error("App.QuietUninstall", "Quiet uninstall threw an unexpected exception.", ex);
            exitCode = 1;
        }
        finally
        {
            Environment.Exit(exitCode);
        }
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        AppLogger.Error("App.UnhandledException", e.Message, e.Exception);
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;
        _rollService.CancelRolling();
        _rollService.Dispose();
    }
}
