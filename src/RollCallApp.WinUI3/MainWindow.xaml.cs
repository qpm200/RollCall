using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Setup;
using RollCallCore;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;
using Windows.UI;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
{
    private const int WindowWidthDip = 532;
    private const int WindowHeightDip = 184;
    private const string HomepageUrl = "https://github.com/qpm200";
    private const string InitialDisplayText = "准备点名";
    private const string RoundExhaustedDisplayText = "本轮已抽完";
    internal const string EmptyPoolDisplayText = "暂无可抽";
    private const string DeveloperEasterEggDisplayText = "开发者：陈消元";
    private const int DeveloperEasterEggTapCount = 5;
    private static readonly TimeSpan DeveloperEasterEggTapWindow = TimeSpan.FromSeconds(3);

    private enum ActionButtonVisualState
    {
        Ready,
        Rolling,
        Revealing
    }

    private static readonly string[] DefaultStudents =
    [
        "张三", "李四", "王五", "赵六", "钱七", "孙八", "周九", "吴十"
    ];

    private readonly SolidColorBrush _rollingButtonBackground;
    private readonly SolidColorBrush _rollingButtonForeground;

    private readonly IRollCallService _rollService;
    private readonly IRosterStore _rosterStore;
    private readonly IWeightStateStore _weightStateStore;
    private readonly EdgeAutoHideController _edgeAutoHide;

    private string _rosterFilePath;
    private readonly AsyncWeightStateWriter _weightStateWriter;
    private string _fontMetricsFilePath;
    private DateTime _lastFontMetricsWriteUtc = DateTime.MinValue;
    private Encoding _rosterEncoding = new UTF8Encoding(false);
    private string _rosterNewLine = "\r\n";
    private bool _rosterFileExists;
    private bool _rosterReadBlocked;
    private bool _weightReadBlocked;
    private bool _alwaysOnTop = true;
    private volatile bool _reelAnimationEnabled = true;
    private volatile bool _isRevealing;
    private bool _isDeveloperAnimating;
    private bool _isDeveloperShowing;
    private bool _showingRemainingOnExcludeButton;
    private long _drawGeneration;
    private bool _isSecondaryWindowOpen;
    private Window? _activeChildWindow;
    private volatile bool _isClosed;
    private string _currentDisplayName = InitialDisplayText;
    private string _preRollDisplayName = InitialDisplayText;
    private CancellationTokenSource? _strikeoutCts;

    private MenuFlyout? _contextMenu;
    private MenuFlyout? _moreMenu;
    private readonly List<DateTime> _developerTapTimestampsUtc = [];
    private DispatcherTimer? _developerHoldTimer;
    private DispatcherTimer? _easterEggScheduleTimer;
    private UpdateReleaseInfo? _availableUpdate;
    private CancellationTokenSource? _updateCheckCts;

    internal MainWindow(
        IRollCallService rollService,
        IRosterStore rosterStore,
        IWeightStateStore? weightStateStore = null,
        string? initialRosterPath = null,
        AppSettings? initialSettings = null)
    {
        ArgumentNullException.ThrowIfNull(rollService);
        ArgumentNullException.ThrowIfNull(rosterStore);

        _rollService = rollService;
        _rosterStore = rosterStore;
        _weightStateStore = weightStateStore ?? new JsonWeightStateStore();
        _rosterFilePath = !string.IsNullOrWhiteSpace(initialRosterPath)
            ? Path.GetFullPath(initialRosterPath)
            : RosterPathResolver.ResolveInitialRosterPath();
        string initialWeightStatePath = RosterPathResolver.ResolveInitialWeightStatePath(_rosterFilePath);
        _weightStateWriter = new AsyncWeightStateWriter(
            _weightStateStore,
            initialWeightStatePath,
            RosterPathResolver.GetLocalAppDataWeightStatePath(),
            (msg, ex) => AppLogger.Warn("WeightStateWriter", msg, ex));
        _fontMetricsFilePath = RosterPathResolver.ResolveFontMetricsPath();

        var app = (App)Application.Current;
        if (initialSettings is not null)
        {
            _alwaysOnTop = initialSettings.AlwaysOnTop;
            _reelAnimationEnabled = initialSettings.AnimationsEnabled;
        }
        else
        {
            _reelAnimationEnabled = app.AnimationsUserPreference;
        }

        InitializeComponent();
        WindowHelper.TryApplySystemBackdrop(this, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: true);

        _rollingButtonBackground = new SolidColorBrush(Color.FromArgb(255, 196, 43, 28));
        _rollingButtonForeground = new SolidColorBrush(Colors.White);

        string initialTitle = initialSettings is not null
            ? initialSettings.ResolveWindowTitle()
            : AppSettings.DefaultWindowTitle;
        Title = initialTitle;
        AppTitleBar.Title = initialTitle;
        AppTitleBar.Subtitle = string.Empty;

        LoadTitleBarIcon();
        WindowHelper.ConfigurePrimaryWindow(
            this,
            AppTitleBar,
            WindowWidthDip,
            WindowHeightDip,
            alwaysOnTop: _alwaysOnTop,
            tallTitleBar: true,
            savedLeftPx: initialSettings?.WindowLeftPx,
            savedTopPx: initialSettings?.WindowTopPx);

        UpdatePinVisual(animate: false);
        UpdateAutoExcludeModeVisual();

        _edgeAutoHide = new EdgeAutoHideController(this);
        if (initialSettings is not null)
        {
            _edgeAutoHide.SetEnabled(initialSettings.EdgeAutoHideEnabled);
        }

        _contextMenu = BuildContextMenu();
        _moreMenu = BuildContextMenu();
        RootGrid.ContextFlyout = _contextMenu;
        MoreButton.Flyout = _moreMenu;

        ReelPresenter.ConfigureNameDrawMode();
        ReelPresenter.RevealCompleted += OnReelRevealCompleted;
        ReelPresenter.DeveloperChoreographyCompleted += OnDeveloperChoreographyCompleted;
        ReelPresenter.DeveloperRollBackCompleted += OnDeveloperRollBackCompleted;

        app.ThemeChanged += OnAppThemeChanged;
        app.BackdropMaterialChanged += OnAppBackdropMaterialChanged;
        WindowHelper.ApplyTheme(this, RootGrid, app.CurrentTheme);
        UpdateThemeAwareVisuals();
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_isClosed)
            {
                WindowHelper.ApplyTheme(this, RootGrid, ((App)Application.Current).CurrentTheme);
                UpdateThemeAwareVisuals();
            }
        };

        _rollService.NameChanged += OnNameChangedFromCore;
        LoadRosterFromDisk();
        ReloadFontMetricsIfChanged(force: true);
        LoadWeightStateFromDisk();

        // 彩蛋开关与课程周期由上课时间表静默驱动：启动时同步一次，之后每 30 秒检查切课边界。
        ApplyChenEasterEggScheduleFromClock();
        StartChenEasterEggScheduleTimer();

        UpdateTempControlStates();
        _edgeAutoHide.Start();
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;

        // 仅在常规启动（非截图预览模式）下静默延迟检查更新，断网或超时不打扰上课
        if (initialSettings is not null)
        {
            _ = RunSilentStartupUpdateCheckAsync();
        }
    }

    private bool ShouldUseReelAnimation =>
        _reelAnimationEnabled && Controls.SlotReelPresenter.IsSystemAnimationsEnabled();

    internal void WakeFromAnotherInstance()
    {
        if (_isClosed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed)
            {
                return;
            }

            _edgeAutoHide.ForceShowFromEdge();
            WindowHelper.BringWindowToForeground(this);
        });
    }

    private void SaveAppSettings(bool includeWindowPosition = false)
    {
        if (Application.Current is not App app)
        {
            return;
        }

        app.Settings.AlwaysOnTop = _alwaysOnTop;
        app.Settings.EdgeAutoHideEnabled = _edgeAutoHide.IsEnabled;
        app.Settings.AnimationsEnabled = _reelAnimationEnabled;
        app.Settings.CustomTitle = string.IsNullOrWhiteSpace(Title) ? AppSettings.DefaultWindowTitle : Title.Trim();
        app.Settings.SetElementTheme(app.CurrentTheme);
        app.Settings.SetBackdropMaterial(app.CurrentBackdropMaterial);

        if (includeWindowPosition)
        {
            try
            {
                PointInt32 pos = _edgeAutoHide.GetExpandedPosition();
                app.Settings.WindowLeftPx = pos.X;
                app.Settings.WindowTopPx = pos.Y;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("MainWindow.Settings", "Failed to read expanded window position.", ex);
            }
        }

        app.SaveSettings();
    }

    private void LoadTitleBarIcon()
    {
        try
        {
            string smallPng = Path.Combine(AppContext.BaseDirectory, "Assets", "app_icon_titlebar.png");
            string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app_icon.png");
            string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            string? iconPath = File.Exists(smallPng)
                ? smallPng
                : (File.Exists(pngPath) ? pngPath : (File.Exists(icoPath) ? icoPath : null));
            if (iconPath is not null)
            {
                AppTitleBar.IconSource = new ImageIconSource
                {
                    ImageSource = new BitmapImage(new Uri(iconPath))
                };
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.Icons", "Failed to load title bar icon.", ex);
        }
    }

    private MenuFlyout BuildContextMenu()
    {
        return MainWindowMenuFactory.Create(new MainWindowMenuBindings
        {
            AppVersion = InstallerEngine.AppVersion,
            OnManageRoster = OnManageRosterClick,
            OnLeaderboard = OnLeaderboardClick,
            OnChangeTitle = OnChangeTitleClick,
            OnSetAutoExcludeMode = SetAutoExcludeMode,
            OnTogglePin = OnTogglePinMenuItemClick,
            OnSetAutoHideEnabled = enabled =>
            {
                _edgeAutoHide.SetEnabled(enabled);
                SaveAppSettings();
            },
            OnSetReelAnimationEnabled = OnReelAnimationToggled,
            OnSelectTheme = OnThemeMenuItemClick,
            OnSelectBackdropMaterial = OnBackdropMaterialMenuItemClick,
            OnNewUpdateBanner = OnNewUpdateBannerClick,
            OnCheckUpdate = OnCheckUpdateClick,
            OnHomepage = OnHomepageClick,
            OnMenuOpening = () => _edgeAutoHide.Pause(),
            OnMenuClosed = () =>
            {
                if (!_isSecondaryWindowOpen && !_isClosed)
                {
                    _edgeAutoHide.Resume();
                }
            },
            GetAvailableUpdate = () => _availableUpdate,
            IsDrawAndExcludeEnabled = IsDrawAndExcludeEnabled,
            IsAlwaysOnTop = () => _alwaysOnTop,
            IsEdgeAutoHideEnabled = () => _edgeAutoHide.IsEnabled,
            IsReelAnimationEnabled = () => _reelAnimationEnabled,
            GetCurrentTheme = () => ((App)Application.Current).CurrentTheme,
            GetCurrentBackdropMaterial = () => ((App)Application.Current).CurrentBackdropMaterial
        });
    }

    private void OnReelAnimationToggled(bool enabled)
    {
        _reelAnimationEnabled = enabled;
        ((App)Application.Current).SetAnimationsUserPreference(_reelAnimationEnabled);
        SaveAppSettings();
        if (_rollService.IsRolling)
        {
            if (ShouldUseReelAnimation)
            {
                EmptyRosterOverlay.Visibility = Visibility.Collapsed;
                DisplayNameText.Visibility = Visibility.Collapsed;
                ReelPresenter.Visibility = Visibility.Visible;
                ReelPresenter.StartRolling();
            }
            else
            {
                ReelPresenter.ForceCompleteTo(string.Empty);
                ReelPresenter.Visibility = Visibility.Collapsed;
                DisplayNameText.Visibility = Visibility.Visible;
            }
        }
        else if (_isDeveloperAnimating || _isDeveloperShowing)
        {
            if (!ShouldUseReelAnimation)
            {
                StopDeveloperHoldTimer();
                _isDeveloperAnimating = false;
                _isDeveloperShowing = true;
                ShowStaticDisplay(DeveloperEasterEggDisplayText);
                UpdateActionButtonState(ActionButtonVisualState.Ready);
                StartDeveloperHoldTimer();
            }
        }
        else if (!_isRevealing)
        {
            ShowStaticDisplay(_currentDisplayName, isEmptyState: _rollService.NameCount == 0 && _currentDisplayName == EmptyPoolDisplayText);
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (!_isClosed)
        {
            WindowHelper.ApplyTitleBarActivationVisual(AppTitleBar, args);
        }
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        if (!_isClosed)
        {
            WindowHelper.ApplyTheme(this, RootGrid, theme);
            UpdateThemeAwareVisuals();
        }
    }

    private void OnAppBackdropMaterialChanged(AppBackdropMaterial material)
    {
        if (_isClosed)
        {
            return;
        }

        WindowHelper.TryApplySystemBackdrop(this, material, keepActiveWhenUnfocused: true);
        ApplyBackdropSurfaceStyling();
    }

    private void UpdateThemeAwareVisuals()
    {
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);

        try
        {
            string imgFile = isDark ? "empty_roster_dark.png" : "empty_roster_light.png";
            string fullPath = Path.Combine(AppContext.BaseDirectory, "Assets", imgFile);
            if (File.Exists(fullPath))
            {
                EmptyRosterImage.Source = new BitmapImage(new Uri(fullPath));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.Theme", "Failed to update empty-state illustration.", ex);
        }

        ApplyBackdropSurfaceStyling();
        UpdateAutoExcludeModeVisual();
    }

    private void ApplyBackdropSurfaceStyling()
    {
        AppBackdropMaterial material = ((App)Application.Current).CurrentBackdropMaterial;
        if (!BackdropManager.IsAcrylicMaterial(material))
        {
            NameCardBorder.ClearValue(Border.BackgroundProperty);
            NameCardBorder.ClearValue(Border.BorderBrushProperty);
            return;
        }

        bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
        bool isThin = material == AppBackdropMaterial.AcrylicThin;

        Color bgColor = (isDark, isThin) switch
        {
            (true, true) => Color.FromArgb(56, 18, 20, 26),
            (true, false) => Color.FromArgb(78, 24, 26, 32),
            (false, true) => Color.FromArgb(76, 255, 255, 255),
            (false, false) => Color.FromArgb(112, 255, 255, 255)
        };
        Color borderColor = (isDark, isThin) switch
        {
            (true, true) => Color.FromArgb(52, 255, 255, 255),
            (true, false) => Color.FromArgb(38, 255, 255, 255),
            (false, true) => Color.FromArgb(115, 255, 255, 255),
            (false, false) => Color.FromArgb(95, 255, 255, 255)
        };

        NameCardBorder.Background = new SolidColorBrush(bgColor);
        NameCardBorder.BorderBrush = new SolidColorBrush(borderColor);
    }

    private void OnThemeMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: ElementTheme theme })
        {
            ((App)Application.Current).SetTheme(theme);
            SaveAppSettings();
        }
    }

    private void OnBackdropMaterialMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: AppBackdropMaterial material })
        {
            ((App)Application.Current).SetBackdropMaterial(material);
            SaveAppSettings();
        }
    }

    private bool IsDrawAndExcludeEnabled()
    {
        return _rollService is IRollCallStatsProvider statsProvider && statsProvider.DrawAndExcludeMode;
    }

    private void OnAutoExcludeModeButtonClick(object sender, RoutedEventArgs e)
    {
        SetAutoExcludeMode(!IsDrawAndExcludeEnabled());
    }

    private void SetAutoExcludeMode(bool enabled)
    {
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        statsProvider.DrawAndExcludeMode = enabled;
        UpdateAutoExcludeModeVisual();
    }

    private void UpdateAutoExcludeModeVisual()
    {
        bool enabled = IsDrawAndExcludeEnabled();
        AutoExcludeModeIconActive.Opacity = enabled ? 1.0 : 0.0;
        AutoExcludeModeIconInactive.Opacity = enabled ? 0.0 : 1.0;

        ToolTipService.SetToolTip(
            AutoExcludeModeButton,
            enabled ? "抽一个划掉一个（已开启）" : "抽一个划掉一个（当前已关闭）");
    }

    private void OnPinButtonClick(object sender, RoutedEventArgs e) => ToggleAlwaysOnTop();

    private void OnTogglePinMenuItemClick(object sender, RoutedEventArgs e) => ToggleAlwaysOnTop();

    private void OnTogglePinAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ToggleAlwaysOnTop();
        args.Handled = true;
    }

    private void ToggleAlwaysOnTop()
    {
        _alwaysOnTop = !_alwaysOnTop;
        WindowHelper.SetAlwaysOnTop(this, _alwaysOnTop);
        UpdatePinVisual(animate: true);
        SaveAppSettings();
    }

    private void UpdatePinVisual(bool animate = true)
    {
        CompositeTransform activeTransform = UiMotion.EnsureCompositeTransform(PinIconActive);
        CompositeTransform inactiveTransform = UiMotion.EnsureCompositeTransform(PinIconInactive);

        double activeOpacity = _alwaysOnTop ? 1.0 : 0.0;
        double inactiveOpacity = _alwaysOnTop ? 0.0 : 1.0;
        double activeRotation = _alwaysOnTop ? 0.0 : 18.0;
        double inactiveRotation = _alwaysOnTop ? -18.0 : 0.0;

        if (!animate || !UiMotion.IsEnabled)
        {
            UiMotion.StopAnimation(PinIconActive, "Opacity");
            UiMotion.StopAnimation(PinIconInactive, "Opacity");
            UiMotion.StopAnimation(PinIconActive, "Transform.Rotation");
            UiMotion.StopAnimation(PinIconInactive, "Transform.Rotation");

            PinIconActive.Opacity = activeOpacity;
            PinIconInactive.Opacity = inactiveOpacity;
            activeTransform.Rotation = activeRotation;
            inactiveTransform.Rotation = inactiveRotation;
        }
        else
        {
            UiMotion.AnimateOpacity(PinIconActive, activeOpacity, UiMotion.PinCrossFadeDurationMs);
            UiMotion.AnimateOpacity(PinIconInactive, inactiveOpacity, UiMotion.PinCrossFadeDurationMs);
            UiMotion.AnimateTransformProperty(
                PinIconActive,
                activeTransform,
                "Rotation",
                activeRotation,
                UiMotion.PinCrossFadeDurationMs);
            UiMotion.AnimateTransformProperty(
                PinIconInactive,
                inactiveTransform,
                "Rotation",
                inactiveRotation,
                UiMotion.PinCrossFadeDurationMs);
        }

        string tip = _alwaysOnTop ? "窗口已置顶，点击取消 (Alt+P)" : "固定在最上层 (Alt+P)";
        ToolTipService.SetToolTip(PinButton, tip);
    }


    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        CancellationTokenSource? pendingCheck = Interlocked.Exchange(ref _updateCheckCts, null);
        if (pendingCheck is not null)
        {
            try { pendingCheck.Cancel(); } catch { }
        }

        SaveAppSettings(includeWindowPosition: true);
        FlushWeightStateSave();
        CancelTempStrikeoutAnimation();
        StopDeveloperHoldTimer();
        _easterEggScheduleTimer?.Stop();
        _isRevealing = false;
        _isDeveloperAnimating = false;
        _isDeveloperShowing = false;
        ReelPresenter.RevealCompleted -= OnReelRevealCompleted;
        ReelPresenter.DeveloperChoreographyCompleted -= OnDeveloperChoreographyCompleted;
        ReelPresenter.DeveloperRollBackCompleted -= OnDeveloperRollBackCompleted;
        ReelPresenter.ForceCompleteTo(string.Empty);
        _activeChildWindow?.Close();
        _activeChildWindow = null;
        _edgeAutoHide.Dispose();
        _rollService.NameChanged -= OnNameChangedFromCore;
        var app = (App)Application.Current;
        app.ThemeChanged -= OnAppThemeChanged;
        app.BackdropMaterialChanged -= OnAppBackdropMaterialChanged;
        _rollService.CancelRolling();
    }

    internal Grid RootElement => RootGrid;

    internal void PauseEdgeAutoHide() => _edgeAutoHide.Pause();

    internal void EnsureActiveChromeForCapture() => AppTitleBar.Opacity = 1.0;

    internal void SetPreviewState(
        string displayName,
        bool isRolling,
        int activeCount,
        int totalCount,
        bool showEmptyState = false)
    {
        _isRevealing = false;
        AppTitleBar.Subtitle = string.Empty;
        UpdateThemeAwareVisuals();

        if (showEmptyState)
        {
            ShowStaticDisplay(EmptyPoolDisplayText, isEmptyState: true);
            UpdateActionButtonState(ActionButtonVisualState.Ready);
            TempExcludeButton.Content = "划掉";
            TempExcludeButton.IsEnabled = false;
            TempResetButton.IsEnabled = false;
            return;
        }

        if (isRolling)
        {
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
            ReelPresenter.SetPreviewRollingFrame(displayName);
            UpdateActionButtonState(ActionButtonVisualState.Rolling);
            TempExcludeButton.Content = "划掉";
            TempExcludeButton.IsEnabled = false;
            return;
        }

        ShowStaticDisplay(displayName, isEmptyState: false);
        UpdateActionButtonState(ActionButtonVisualState.Ready);
        bool hasSelectedName = displayName != InitialDisplayText && displayName != EmptyPoolDisplayText;
        TempExcludeButton.Content = "划掉";
        TempExcludeButton.IsEnabled = hasSelectedName;
        TempResetButton.IsEnabled = false;
    }
}