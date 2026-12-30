using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Setup;
using RollCallApp.WinUI3.Styling;
using RollCallApp.WinUI3.ViewModels;
using RollCallCore;
using Windows.Graphics;
using Windows.UI;

namespace RollCallApp.WinUI3;

public sealed partial class MainView : UserControl
{
    private const string HomepageUrl = "https://github.com/qpm200";
    internal const string EmptyPoolDisplayText = RollCallSessionController.EmptyPoolDisplayText;

    private readonly SolidColorBrush _rollingButtonBackground;
    private readonly SolidColorBrush _rollingButtonForeground;

    private readonly MainWindow _hostWindow;
    private readonly IRollCallService _rollService;
    private readonly RollCallSessionController _session;
    private readonly EdgeAutoHideController _edgeAutoHide;

    private bool _alwaysOnTop = true;
    private volatile bool _reelAnimationEnabled = true;
    private bool _isSecondaryWindowOpen;
    private Window? _activeChildWindow;
    private volatile bool _isClosed;
    private CancellationTokenSource? _strikeoutCts;

    private bool _winUiRealized;
    private bool _isWindowMinimized;
    private string? _lastStatusNoticeTip;
    private string? _lastEmptyCardTip;

    private MenuFlyout? _contextMenu;
    private MenuFlyout? _moreMenu;
    private DispatcherTimer? _developerHoldTimer;
    private DispatcherTimer? _easterEggScheduleTimer;
    private UpdateReleaseInfo? _availableUpdate;
    private CancellationTokenSource? _updateCheckCts;

    internal MainView(
        MainWindow hostWindow,
        IRollCallService rollService,
        IRosterStore rosterStore,
        IWeightStateStore? weightStateStore = null,
        string? initialRosterPath = null,
        AppSettings? initialSettings = null)
    {
        ArgumentNullException.ThrowIfNull(rollService);
        ArgumentNullException.ThrowIfNull(rosterStore);

        _hostWindow = hostWindow;
        _rollService = rollService;
        string resolvedRosterPath = !string.IsNullOrWhiteSpace(initialRosterPath)
            ? Path.GetFullPath(initialRosterPath)
            : RosterPathResolver.ResolveInitialRosterPath();
        IWeightStateStore effectiveWeightStore = weightStateStore ?? new JsonWeightStateStore();
        var weightStateWriter = new AsyncWeightStateWriter(
            effectiveWeightStore,
            RosterPathResolver.ResolveInitialWeightStatePath(resolvedRosterPath),
            RosterPathResolver.GetLocalAppDataWeightStatePath(),
            (msg, ex) => AppLogger.Warn("WeightStateWriter", msg, ex));

        _session = new RollCallSessionController(
            rollService,
            rosterStore,
            effectiveWeightStore,
            weightStateWriter,
            resolvedRosterPath,
            RosterPathResolver.ResolveFontMetricsPath(),
            LogSessionDiagnostic);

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
        _hostWindow.Content = this;
        _boundsAnimator = new WindowBoundsAnimator(_hostWindow);

        _rollingButtonBackground = new SolidColorBrush(Color.FromArgb(255, 196, 43, 28));
        _rollingButtonForeground = new SolidColorBrush(Colors.White);

        string initialTitle = initialSettings is not null
            ? initialSettings.ResolveWindowTitle()
            : AppSettings.DefaultWindowTitle;
        _hostWindow.Title = initialTitle;

        _edgeAutoHide = new EdgeAutoHideController(_hostWindow);
        _edgeAutoHide.DynamicIslandDockedChanged += OnEdgeDynamicIslandDockedChanged;
        _edgeAutoHide.RestoredFromEdge += OnEdgeRestoredFromEdge;
        if (initialSettings is not null)
        {
            _edgeAutoHide.SetEnabled(initialSettings.EdgeAutoHideEnabled);
        }

        // Realize ONLY the active startup style subtree (other styles stay unloaded via x:Load="False" inside UserControl).
        AppUiStyle startupStyle = app.CurrentUiStyle;
        EnsureStyleSubtreeRealized(startupStyle);

        WindowSizeDip startupSize = UiStyleWindowMetrics.GetMainWindowSize(startupStyle, expanded: false);
        WindowHelper.ConfigurePrimaryWindow(
            _hostWindow,
            startupStyle == AppUiStyle.WinUI && _winUiRealized ? AppTitleBar : null,
            startupSize.Width,
            startupSize.Height,
            alwaysOnTop: _alwaysOnTop,
            tallTitleBar: true,
            savedLeftPx: initialSettings?.WindowLeftPx,
            savedTopPx: initialSettings?.WindowTopPx);

        _hostWindow.AppWindow.Changed += OnMainAppWindowChanged;

        app.ThemeChanged += OnAppThemeChanged;
        app.BackdropMaterialChanged += OnAppBackdropMaterialChanged;
        app.UiStyleChanged += OnAppUiStyleChanged;
        app.MonetSeedChanged += OnAppMonetSeedChanged;
        app.LiquidGlassDesktopRefractionChanged += OnAppLiquidGlassDesktopRefractionChanged;
        WindowHelper.ApplyTheme(_hostWindow, RootGrid, app.CurrentTheme);
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_isClosed)
            {
                WindowHelper.ApplyTheme(_hostWindow, RootGrid, ((App)Application.Current).CurrentTheme);
                UpdateThemeAwareVisuals();
            }
        };

        _rollService.NameChanged += OnNameChangedFromCore;
        InitialLoadOutcome init = _session.LoadInitialState(DateTime.Now);
        if (_winUiRealized)
        {
            ReelPresenter.UpdatePools(init.ActiveNames);
        }

        ApplyInitialLoadNotifications(init);

        // Timetable easter egg and lesson lifecycle stay synchronized quietly every 30s.
        StartChenEasterEggScheduleTimer();

        ApplyActiveUiStyle(startupStyle, animate: false);
        ApplyUiState(init.UiState, syncDisplay: true);
        _edgeAutoHide.Start();
        _hostWindow.Activated += OnWindowActivated;
        _hostWindow.Closed += OnWindowClosed;

        // Only run delayed silent update check in normal app mode (never during headless CI capture).
        if (initialSettings is not null)
        {
            _ = RunSilentStartupUpdateCheckAsync();
        }
    }

    private void EnsureStyleSubtreeRealized(AppUiStyle style)
    {
        switch (style)
        {
            case AppUiStyle.Material3:
                EnsureMd3SubtreeRealized();
                break;

            case AppUiStyle.LiquidGlass:
                EnsureLiquidGlassSubtreeRealized();
                break;

            default:
                EnsureWinUiSubtreeRealized();
                break;
        }
    }

    private void EnsureWinUiSubtreeRealized()
    {
        if (_winUiRealized)
        {
            return;
        }

        FindName(nameof(WinUiRootContainer));
        _winUiRealized = true;

        AppTitleBar.Title = _hostWindow.Title;
        AppTitleBar.Subtitle = string.Empty;
        LoadTitleBarIcon();

        _contextMenu ??= BuildContextMenu();
        _moreMenu ??= BuildContextMenu();
        MoreButton.Flyout = _moreMenu;

        ReelPresenter.ConfigureNameDrawMode();
        ReelPresenter.RevealCompleted += OnReelRevealCompleted;
        ReelPresenter.DeveloperChoreographyCompleted += OnDeveloperChoreographyCompleted;
        ReelPresenter.DeveloperRollBackCompleted += OnDeveloperRollBackCompleted;
        ReelPresenter.UpdatePools(_session.GetActivePoolNames());

        UpdateWinUiEmptyIllustration();
        ApplyBackdropSurfaceStyling();
        UpdatePinVisual(animate: false);
        UpdateAutoExcludeModeVisual();

        if (!string.IsNullOrWhiteSpace(_lastStatusNoticeTip))
        {
            ToolTipService.SetToolTip(AppTitleBar, _lastStatusNoticeTip);
        }

        if (!string.IsNullOrWhiteSpace(_lastEmptyCardTip))
        {
            ToolTipService.SetToolTip(NameCardBorder, _lastEmptyCardTip);
        }

        if (_availableUpdate is not null)
        {
            UpdateBadgeDot.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(MoreButton, $"更多选项 · 发现新版本 {_availableUpdate.TagName}");
        }
    }

    private void OnMainAppWindowChanged(_hostWindow.AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_isClosed)
        {
            return;
        }

        bool minimized = !sender.IsVisible ||
                         (sender.Presenter is OverlappedPresenter presenter &&
                          presenter.State == OverlappedPresenterState.Minimized);
        if (minimized != _isWindowMinimized)
        {
            _isWindowMinimized = minimized;
            SyncIdleAnimationGating();
        }
    }

    private void SyncIdleAnimationGating()
    {
        SyncMd3IdleAnimationState();
        SyncLiquidGlassIdleState();
    }

    private bool ShouldUseReelAnimation =>
        _reelAnimationEnabled && Controls.SlotReelPresenter.IsSystemAnimationsEnabled();

    private static void LogSessionDiagnostic(string context, string message, Exception? ex)
    {
        if (ex is not null)
        {
            AppLogger.Warn(context, message, ex);
        }
        else
        {
            AppLogger.Info(context, message);
        }
    }

    private void ApplyInitialLoadNotifications(InitialLoadOutcome init)
    {
        if (!init.RosterLoadedOk)
        {
            string errTip = $"名单文件读取失败（已锁定保护原文件，避免误覆盖）：{init.RosterError}";
            _lastEmptyCardTip = errTip;
            ApplyStatusTooltipAllStyles(errTip);
            if (_winUiRealized)
            {
                ToolTipService.SetToolTip(NameCardBorder, errTip);
            }

            return;
        }

        if (!init.WeightLoadedOk)
        {
            ApplyStatusTooltipAllStyles($"点名记录读取失败（已锁定保护原文件不被覆盖）：{init.WeightError}");
        }
        else if (init.WeightCorruptBackedUp)
        {
            ApplyStatusTooltipAllStyles("检测到旧点名记录损坏，已自动备份为 .corrupt 文件。");
        }
    }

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
            WindowHelper.BringWindowToForeground(_hostWindow);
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
        app.Settings.CustomTitle = string.IsNullOrWhiteSpace(_hostWindow.Title) ? AppSettings.DefaultWindowTitle : _hostWindow.Title.Trim();
        app.Settings.SetElementTheme(app.CurrentTheme);
        app.Settings.SetBackdropMaterial(app.CurrentBackdropMaterial);
        app.Settings.SetUiStyle(app.CurrentUiStyle);
        app.Settings.SetMonetSeed(app.CurrentMonetSeed);
        app.Settings.LiquidGlassDesktopRefraction = app.CurrentLiquidGlassDesktopRefraction;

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
        if (!_winUiRealized)
        {
            return;
        }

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

    private MainWindowMenuBindings CreateMenuBindings() => new()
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
        OnSelectUiStyle = OnUiStyleSelectedFromMenu,
        OnSelectMonetSeed = OnMonetSeedSelectedFromMenu,
        OnSetLiquidGlassDesktopRefraction = enabled =>
        {
            ((App)Application.Current).SetLiquidGlassDesktopRefraction(enabled);
            SaveAppSettings();
        },
        OnNewUpdateBanner = OnNewUpdateBannerClick,
        OnCheckUpdate = OnCheckUpdateClick,
        OnHomepage = OnHomepageClick,
        OnMenuOpening = () => _edgeAutoHide.Pause(),
        OnMenuClosed = () =>
        {
            if (!_isSecondaryWindowOpen && !_isClosed && !_isMd3DialExpanded && !_isLiquidGlassExpanded && !_isLiquidGlassMenuExpanded)
            {
                _edgeAutoHide.Resume();
            }
        },
        GetAvailableUpdate = () => _availableUpdate,
        IsDrawAndExcludeEnabled = () => _session.DrawAndExcludeMode,
        IsAlwaysOnTop = () => _alwaysOnTop,
        IsEdgeAutoHideEnabled = () => _edgeAutoHide.IsEnabled,
        IsReelAnimationEnabled = () => _reelAnimationEnabled,
        GetCurrentTheme = () => ((App)Application.Current).CurrentTheme,
        GetCurrentBackdropMaterial = () => ((App)Application.Current).CurrentBackdropMaterial,
        GetCurrentUiStyle = () => ((App)Application.Current).CurrentUiStyle,
        GetCurrentMonetSeed = () => ((App)Application.Current).CurrentMonetSeed,
        IsLiquidGlassDesktopRefractionEnabled = () => ((App)Application.Current).CurrentLiquidGlassDesktopRefraction,
        GetCurrentMd3Brushes = () => _md3Brushes
    };

    private MenuFlyout BuildContextMenu() => MainWindowMenuFactory.Create(CreateMenuBindings());

    private void OnReelAnimationToggled(bool enabled)
    {
        _reelAnimationEnabled = enabled;
        ((App)Application.Current).SetAnimationsUserPreference(_reelAnimationEnabled);
        SaveAppSettings();

        if (IsMaterial3Style)
        {
            if (_isMd3DialExpanded && !ShouldUseReelAnimation)
            {
                CollapseMd3Dial(animate: false);
            }

            return;
        }

        if (IsLiquidGlassStyle)
        {
            if (_isLiquidGlassExpanded && !ShouldUseReelAnimation)
            {
                CollapseLiquidGlassIsland(animate: false);
            }

            return;
        }

        if (!_winUiRealized)
        {
            return;
        }

        if (_session.IsRolling)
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
        else if (_session.IsDeveloperAnimating || _session.IsDeveloperShowing)
        {
            if (!ShouldUseReelAnimation)
            {
                StopDeveloperHoldTimer();
                _session.BeginDeveloperEgg(animated: false);
                ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
                StartDeveloperHoldTimer();
            }
        }
        else if (!_session.IsRevealing)
        {
            ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (!_isClosed)
        {
            if (_winUiRealized)
            {
                WindowHelper.ApplyTitleBarActivationVisual(AppTitleBar, args);
            }

            if (_md3Realized)
            {
                Md3TitleText.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.68 : 1.0;
            }
        }
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        if (!_isClosed)
        {
            WindowHelper.ApplyTheme(_hostWindow, RootGrid, theme);
            UpdateThemeAwareVisuals();
            WindowMotionHelper.PlayThemeCrossDissolve(RootGrid);
        }
    }

    private void OnAppBackdropMaterialChanged(AppBackdropMaterial material)
    {
        if (_isClosed)
        {
            return;
        }

        WindowHelper.TryApplyBackdropForStyle(_hostWindow, _activeUiStyle, material, keepActiveWhenUnfocused: true);
        ApplyBackdropSurfaceStyling();
    }

    private void UpdateWinUiEmptyIllustration()
    {
        if (!_winUiRealized)
        {
            return;
        }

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
    }

    private void UpdateThemeAwareVisuals()
    {
        if (IsMaterial3Style)
        {
            if (_md3Realized)
            {
                ApplyMd3ThemeBrushes();
            }
        }
        else if (IsLiquidGlassStyle)
        {
            if (_lgRealized)
            {
                ApplyLiquidGlassThemeAndState();
            }
        }
        else if (_winUiRealized)
        {
            RootGrid.Background = null;
            UpdateWinUiEmptyIllustration();
            ApplyBackdropSurfaceStyling();
        }

        if (_isDropOverlayVisible)
        {
            ApplyDropHintOverlayStyle();
        }

        UpdateAutoExcludeModeVisual();
    }

    private void ApplyBackdropSurfaceStyling()
    {
        if (!_winUiRealized)
        {
            return;
        }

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

    private void OnAutoExcludeModeButtonClick(object sender, RoutedEventArgs e) =>
        SetAutoExcludeMode(!_session.DrawAndExcludeMode);

    private void SetAutoExcludeMode(bool enabled)
    {
        _session.DrawAndExcludeMode = enabled;
        UpdateAutoExcludeModeVisual();
    }

    private void UpdateAutoExcludeModeVisual()
    {
        bool enabled = _session.DrawAndExcludeMode;
        if (_winUiRealized)
        {
            AutoExcludeModeIconActive.Opacity = enabled ? 1.0 : 0.0;
            AutoExcludeModeIconInactive.Opacity = enabled ? 0.0 : 1.0;

            ToolTipService.SetToolTip(
                AutoExcludeModeButton,
                enabled ? "抽一个划掉一个（已开启）" : "抽一个划掉一个（当前已关闭）");
        }

        SyncMd3TopBarToggles();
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
        WindowHelper.SetAlwaysOnTop(_hostWindow, _alwaysOnTop);
        UpdatePinVisual(animate: true);
        SaveAppSettings();
    }

    private void UpdatePinVisual(bool animate = true)
    {
        if (_winUiRealized)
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
                UiMotion.AnimateTransformProperty(PinIconActive, activeTransform, "Rotation", activeRotation, UiMotion.PinCrossFadeDurationMs);
                UiMotion.AnimateTransformProperty(PinIconInactive, inactiveTransform, "Rotation", inactiveRotation, UiMotion.PinCrossFadeDurationMs);
            }

            string tip = _alwaysOnTop ? "窗口已置顶，点击取消 (Alt+P)" : "固定在最上层 (Alt+P)";
            ToolTipService.SetToolTip(PinButton, tip);
        }

        SyncMd3TopBarToggles();
    }

    private void StartChenEasterEggScheduleTimer()
    {
        if (_easterEggScheduleTimer is not null)
        {
            return;
        }

        _easterEggScheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _easterEggScheduleTimer.Tick += OnChenEasterEggScheduleTimerTick;
        _easterEggScheduleTimer.Start();
    }

    private void StopChenEasterEggScheduleTimer()
    {
        if (_easterEggScheduleTimer is null)
        {
            return;
        }

        _easterEggScheduleTimer.Stop();
        _easterEggScheduleTimer.Tick -= OnChenEasterEggScheduleTimerTick;
        _easterEggScheduleTimer = null;
    }

    private void OnChenEasterEggScheduleTimerTick(object? sender, object e)
    {
        if (_isClosed)
        {
            StopChenEasterEggScheduleTimer();
            return;
        }

        _session.ApplyChenEasterEggSchedule(DateTime.Now);
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        _styleSwitchVersion++;
        CancellationTokenSource? pendingCheck = Interlocked.Exchange(ref _updateCheckCts, null);
        if (pendingCheck is not null)
        {
            try { pendingCheck.Cancel(); } catch (ObjectDisposedException) { }
        }

        SaveAppSettings(includeWindowPosition: true);
        _session.FlushWeightStateSave();
        CancelTempStrikeoutAnimation();
        StopDeveloperHoldTimer();
        StopChenEasterEggScheduleTimer();
        _hostWindow.AppWindow.Changed -= OnMainAppWindowChanged;
        _edgeAutoHide.DynamicIslandDockedChanged -= OnEdgeDynamicIslandDockedChanged;
        _edgeAutoHide.RestoredFromEdge -= OnEdgeRestoredFromEdge;
        CleanupMaterial3View();
        CleanupLiquidGlassView();
        if (_winUiRealized)
        {
            ReelPresenter.RevealCompleted -= OnReelRevealCompleted;
            ReelPresenter.DeveloperChoreographyCompleted -= OnDeveloperChoreographyCompleted;
            ReelPresenter.DeveloperRollBackCompleted -= OnDeveloperRollBackCompleted;
            ReelPresenter.ForceCompleteTo(string.Empty);
        }

        _boundsAnimator?.Dispose();
        _boundsAnimator = null;
        _activeChildWindow?.Close();
        _activeChildWindow = null;
        _edgeAutoHide.Dispose();
        _rollService.NameChanged -= OnNameChangedFromCore;
        var app = (App)Application.Current;
        app.ThemeChanged -= OnAppThemeChanged;
        app.BackdropMaterialChanged -= OnAppBackdropMaterialChanged;
        app.UiStyleChanged -= OnAppUiStyleChanged;
        app.MonetSeedChanged -= OnAppMonetSeedChanged;
        app.LiquidGlassDesktopRefractionChanged -= OnAppLiquidGlassDesktopRefractionChanged;
        _rollService.CancelRolling();
    }

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => RootGrid;

    internal void PauseEdgeAutoHide() => _edgeAutoHide.Pause();

    internal void EnsureActiveChromeForCapture()
    {
        if (_winUiRealized)
        {
            AppTitleBar.Opacity = 1.0;
        }

        if (_md3Realized)
        {
            Md3TitleText.Opacity = 1.0;
        }
    }

    internal void SetPreviewState(
        string displayName,
        bool isRolling,
        int activeCount,
        int totalCount,
        bool showEmptyState = false)
    {
        ApplyActiveUiStyle(AppUiStyle.WinUI, animate: false);
        AppTitleBar.Subtitle = string.Empty;
        UpdateThemeAwareVisuals();

        if (showEmptyState)
        {
            ShowStaticDisplay(EmptyPoolDisplayText, isEmptyState: true);
            UpdateActionButtonVisual(SessionActionButtonState.Ready);
            UpdateWinUiTempExcludeButton("划掉", animate: false);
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
            UpdateActionButtonVisual(SessionActionButtonState.Rolling);
            UpdateWinUiTempExcludeButton("划掉", animate: false);
            TempExcludeButton.IsEnabled = false;
            return;
        }

        ShowStaticDisplay(displayName, isEmptyState: false);
        UpdateActionButtonVisual(SessionActionButtonState.Ready);
        bool hasSelectedName = displayName != RollCallSessionController.InitialDisplayText && displayName != EmptyPoolDisplayText;
        UpdateWinUiTempExcludeButton("划掉", animate: false);
        TempExcludeButton.IsEnabled = hasSelectedName;
        TempResetButton.IsEnabled = false;
    }

    internal void SetDropOverlayPreviewForCapture(bool visible)
    {
        SetDropHintOverlayVisible(visible, animate: false);
    }
#endif
}