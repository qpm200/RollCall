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
    private const string DefaultWindowTitle = "随机点名助手";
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
    private string _weightStateFilePath;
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
        _weightStateFilePath = RosterPathResolver.ResolveInitialWeightStatePath(_rosterFilePath);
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
            : DefaultWindowTitle;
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

        _contextMenu = CreateContextMenu();
        _moreMenu = CreateContextMenu();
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
        app.Settings.CustomTitle = string.IsNullOrWhiteSpace(Title) ? DefaultWindowTitle : Title.Trim();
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
            catch
            {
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
        catch
        {
        }
    }

    private MenuFlyout CreateContextMenu()
    {
        var menu = new MenuFlyout();

        var manageItem = new MenuFlyoutItem
        {
            Text = "名册管理...",
            Icon = new FontIcon { Glyph = "\uE8FD" },
            KeyboardAcceleratorTextOverride = "Ctrl+M"
        };
        manageItem.Click += OnManageRosterClick;

        var leaderboardItem = new MenuFlyoutItem
        {
            Text = "点名排行榜...",
            Icon = new FontIcon { Glyph = "\uE734" },
            KeyboardAcceleratorTextOverride = "Ctrl+R"
        };
        leaderboardItem.Click += OnLeaderboardClick;

        var changeTitleItem = new MenuFlyoutItem
        {
            Text = "修改标题...",
            Icon = new FontIcon { Glyph = "\uE70F" },
            KeyboardAcceleratorTextOverride = "Ctrl+T"
        };
        changeTitleItem.Click += OnChangeTitleClick;

        var autoExcludeItem = new ToggleMenuFlyoutItem
        {
            Text = "抽一个划掉一个",
            Icon = new FontIcon { Glyph = "\uE9D5" },
            IsChecked = IsDrawAndExcludeEnabled()
        };
        autoExcludeItem.Click += (_, _) => SetAutoExcludeMode(autoExcludeItem.IsChecked);

        var pinItem = new ToggleMenuFlyoutItem
        {
            Text = "窗口始终置顶",
            Icon = new FontIcon { Glyph = "\uE718" },
            KeyboardAcceleratorTextOverride = "Alt+P",
            IsChecked = _alwaysOnTop
        };
        pinItem.Click += OnTogglePinMenuItemClick;

        var autoHideItem = new ToggleMenuFlyoutItem
        {
            Text = "贴边自动隐藏",
            Icon = new FontIcon { Glyph = "\uE89F" },
            IsChecked = _edgeAutoHide.IsEnabled
        };
        autoHideItem.Click += (_, _) =>
        {
            _edgeAutoHide.SetEnabled(autoHideItem.IsChecked);
            SaveAppSettings();
        };

        var reelAnimItem = new ToggleMenuFlyoutItem
        {
            Text = "滚轮抽取动画",
            Icon = new FontIcon { Glyph = "\uE895" },
            IsChecked = _reelAnimationEnabled
        };
        reelAnimItem.Click += (_, _) =>
        {
            _reelAnimationEnabled = reelAnimItem.IsChecked;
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
                ShowStaticDisplay(_currentDisplayName, isEmptyState: _rollService.NameCount == 0 && _currentDisplayName == "暂无可抽");
            }
        };

        var themeSub = new MenuFlyoutSubItem
        {
            Text = "外观主题",
            Icon = new FontIcon { Glyph = "\uE790" }
        };

        var followSystem = new RadioMenuFlyoutItem { Text = "跟随系统", GroupName = "Theme", Tag = ElementTheme.Default };
        var lightItem = new RadioMenuFlyoutItem { Text = "浅色", GroupName = "Theme", Tag = ElementTheme.Light };
        var darkItem = new RadioMenuFlyoutItem { Text = "深色", GroupName = "Theme", Tag = ElementTheme.Dark };

        followSystem.Click += OnThemeMenuItemClick;
        lightItem.Click += OnThemeMenuItemClick;
        darkItem.Click += OnThemeMenuItemClick;

        themeSub.Items.Add(followSystem);
        themeSub.Items.Add(lightItem);
        themeSub.Items.Add(darkItem);

        var backdropSub = new MenuFlyoutSubItem
        {
            Text = "背景材质",
            Icon = new FontIcon { Glyph = "\uE81E" }
        };

        var micaItem = new RadioMenuFlyoutItem { Text = "云母（默认）", GroupName = "Backdrop", Tag = AppBackdropMaterial.Mica };
        var acrylicItem = new RadioMenuFlyoutItem { Text = "亚克力毛玻璃", GroupName = "Backdrop", Tag = AppBackdropMaterial.Acrylic };
        var acrylicThinItem = new RadioMenuFlyoutItem { Text = "轻薄毛玻璃", GroupName = "Backdrop", Tag = AppBackdropMaterial.AcrylicThin };

        micaItem.Click += OnBackdropMaterialMenuItemClick;
        acrylicItem.Click += OnBackdropMaterialMenuItemClick;
        acrylicThinItem.Click += OnBackdropMaterialMenuItemClick;

        backdropSub.Items.Add(micaItem);
        backdropSub.Items.Add(acrylicItem);
        backdropSub.Items.Add(acrylicThinItem);

        var newUpdateItem = new MenuFlyoutItem
        {
            Text = "发现新版本",
            Icon = new FontIcon { Glyph = "\uE896" },
            Visibility = Visibility.Collapsed
        };
        newUpdateItem.Click += OnNewUpdateBannerClick;

        var newUpdateSep = new MenuFlyoutSeparator { Visibility = Visibility.Collapsed };

        var checkUpdateItem = new MenuFlyoutItem
        {
            Text = $"检查更新... (v{InstallerEngine.AppVersion})",
            Icon = new FontIcon { Glyph = "\uE777" }
        };
        checkUpdateItem.Click += OnCheckUpdateClick;

        var homepageItem = new MenuFlyoutItem
        {
            Text = "作者 GitHub",
            Icon = new FontIcon { Glyph = "\uE8A7" }
        };
        homepageItem.Click += OnHomepageClick;

        menu.Items.Add(newUpdateItem);
        menu.Items.Add(newUpdateSep);
        menu.Items.Add(manageItem);
        menu.Items.Add(leaderboardItem);
        menu.Items.Add(changeTitleItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(autoExcludeItem);
        menu.Items.Add(pinItem);
        menu.Items.Add(autoHideItem);
        menu.Items.Add(reelAnimItem);
        menu.Items.Add(themeSub);
        menu.Items.Add(backdropSub);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(checkUpdateItem);
        menu.Items.Add(homepageItem);

        menu.Opening += (_, _) =>
        {
            _edgeAutoHide.Pause();
            if (_availableUpdate is not null)
            {
                newUpdateItem.Text = $"发现新版本 {_availableUpdate.TagName}";
                newUpdateItem.Visibility = Visibility.Visible;
                newUpdateSep.Visibility = Visibility.Visible;
            }
            else
            {
                newUpdateItem.Visibility = Visibility.Collapsed;
                newUpdateSep.Visibility = Visibility.Collapsed;
            }

            autoExcludeItem.IsChecked = IsDrawAndExcludeEnabled();
            pinItem.IsChecked = _alwaysOnTop;
            autoHideItem.IsChecked = _edgeAutoHide.IsEnabled;
            reelAnimItem.IsChecked = _reelAnimationEnabled;

            var app = (App)Application.Current;
            ElementTheme current = app.CurrentTheme;
            followSystem.IsChecked = current == ElementTheme.Default;
            lightItem.IsChecked = current == ElementTheme.Light;
            darkItem.IsChecked = current == ElementTheme.Dark;

            AppBackdropMaterial currentBackdrop = app.CurrentBackdropMaterial;
            micaItem.IsChecked = currentBackdrop == AppBackdropMaterial.Mica;
            acrylicItem.IsChecked = currentBackdrop == AppBackdropMaterial.Acrylic;
            acrylicThinItem.IsChecked = currentBackdrop == AppBackdropMaterial.AcrylicThin;
        };

        menu.Closed += (_, _) =>
        {
            if (!_isSecondaryWindowOpen && !_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        };

        return menu;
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
        catch
        {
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

    private void ReloadFontMetricsIfChanged(bool force = false)
    {
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(_fontMetricsFilePath))
            {
                _fontMetricsFilePath = RosterPathResolver.ResolveFontMetricsPath();
            }

            DateTime currentWriteUtc = FontMetricsFilterLoader.GetLastWriteUtcOrMin(_fontMetricsFilePath);
            if (!force && currentWriteUtc == _lastFontMetricsWriteUtc)
            {
                return;
            }

            _lastFontMetricsWriteUtc = currentWriteUtc;
            FontMetricsFilterData filter = FontMetricsFilterLoader.Load(_fontMetricsFilePath);
            statsProvider.ApplyFontMetricsFilter(filter);
            RefreshReelPools();
            UpdateTempControlStates();

            if (!_rollService.IsRolling && !_isRevealing && !_isDeveloperAnimating && !_isDeveloperShowing)
            {
                if (_rollService.NameCount == 0 && !_rosterReadBlocked)
                {
                    ShowStaticDisplay("暂无可抽", isEmptyState: true);
                }
                else if (_rollService.NameCount > 0 && _currentDisplayName == "暂无可抽" && !_rosterReadBlocked)
                {
                    ShowStaticDisplay(InitialDisplayText);
                }
            }
        }
        catch
        {
        }
    }

    private void LoadRosterFromDisk()
    {
        RosterFileData fileData;
        bool loadedOk = true;
        string? readError = null;
        if (_rosterStore is TextFileNameLoader strictLoader)
        {
            loadedOk = strictLoader.TryLoadRoster(_rosterFilePath, out fileData, out readError);
        }
        else
        {
            fileData = _rosterStore.LoadRoster(_rosterFilePath);
        }

        _rosterEncoding = fileData.DetectedEncoding;
        _rosterNewLine = fileData.NewLine;
        _rosterFileExists = fileData.FileExists;
        _rosterReadBlocked = !loadedOk;

        if (loadedOk && fileData.Entries.Length > 0)
        {
            _rollService.LoadRoster(fileData.Entries);
        }

        if (loadedOk && _rollService.TotalRosterCount == 0)
        {
            _rollService.LoadNames(DefaultStudents);
        }

        RefreshReelPools();
        if (!loadedOk)
        {
            ShowStaticDisplay("暂无可抽", isEmptyState: true);
            string errTip = $"名单文件读取失败（已锁定保护原文件，避免误覆盖）：{readError}";
            ToolTipService.SetToolTip(AppTitleBar, errTip);
            ToolTipService.SetToolTip(NameCardBorder, errTip);
            return;
        }

        ShowStaticDisplay(
            _rollService.NameCount == 0 ? "暂无可抽" : InitialDisplayText,
            isEmptyState: _rollService.NameCount == 0);
    }

    private void RefreshReelPools()
    {
        IEnumerable<string> activeNames = _rollService.GetRoster()
            .Where(e => !e.IsExcluded && !string.IsNullOrWhiteSpace(e.Name))
            .Select(e => e.Name);
        ReelPresenter.UpdatePools(activeNames);
    }

    private bool CanTemporarilyExcludeCurrentWinner()
    {
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_currentDisplayName) ||
            _currentDisplayName == InitialDisplayText ||
            _currentDisplayName == RoundExhaustedDisplayText ||
            _currentDisplayName == "暂无可抽" ||
            _currentDisplayName == DeveloperEasterEggDisplayText ||
            _isDeveloperShowing ||
            _isDeveloperAnimating)
        {
            return false;
        }

        return _rollService.GetRoster().Any(e => !e.IsExcluded && e.Name == _currentDisplayName) &&
               !statsProvider.IsTemporarilyExcluded(_currentDisplayName);
    }

    private void UpdateTempControlStates()
    {
        bool busy = _rollService.IsRolling || _isRevealing || _isDeveloperAnimating;
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            TempExcludeButton.Content = "划掉";
            TempExcludeButton.IsEnabled = false;
            TempResetButton.IsEnabled = false;
            return;
        }

        int remaining = statsProvider.RemainingPoolCount;
        int tempCount = statsProvider.TemporarilyExcludedCount;
        TempResetButton.IsEnabled = !busy && tempCount > 0;

        if (_showingRemainingOnExcludeButton)
        {
            TempExcludeButton.Content = $"剩余{remaining}人";
            TempExcludeButton.IsEnabled = false;
        }
        else
        {
            TempExcludeButton.Content = "划掉";
            TempExcludeButton.IsEnabled = !busy && CanTemporarilyExcludeCurrentWinner();
        }
    }

    private void CancelTempStrikeoutAnimation()
    {
        if (_strikeoutCts is not null)
        {
            try { _strikeoutCts.Cancel(); } catch { }
            try { _strikeoutCts.Dispose(); } catch { }
            _strikeoutCts = null;
        }

        UiMotion.StopAnimation(ReelPresenter, "Opacity");
        UiMotion.StopAnimation(DisplayNameText, "Opacity");
        UiMotion.StopAnimation(TempStrikeLine, "Opacity");
        UiMotion.StopAnimation(TempStrikeLine, "Transform.ScaleX");

        ReelPresenter.Opacity = 1.0;
        DisplayNameText.Opacity = 1.0;
        TempStrikeLine.Opacity = 0.0;
        UiMotion.EnsureCompositeTransform(TempStrikeLine).ScaleX = 0.0;
    }

    private async void OnTempExcludeClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _rollService.IsRolling || _isRevealing || _isDeveloperAnimating || _isDeveloperShowing)
        {
            return;
        }

        if (_rollService is not IRollCallStatsProvider statsProvider || !CanTemporarilyExcludeCurrentWinner())
        {
            return;
        }

        string targetName = _currentDisplayName;
        if (!statsProvider.TemporarilyExclude(targetName))
        {
            UpdateTempControlStates();
            return;
        }

        // Immediately switch button text to 剩余X人 while strikeout plays (and stay as 剩余X人 until next draw or 重置)
        _showingRemainingOnExcludeButton = true;
        int remaining = statsProvider.RemainingPoolCount;
        UpdateTempControlStates();

        await RunTempStrikeoutAnimationAsync(remaining);
    }

    private async Task RunTempStrikeoutAnimationAsync(int remaining)
    {
        CancelTempStrikeoutAnimation();
        var cts = new CancellationTokenSource();
        _strikeoutCts = cts;
        CancellationToken ct = cts.Token;

        string nextDisplay = remaining == 0 ? RoundExhaustedDisplayText : InitialDisplayText;

        try
        {
            if (!UiMotion.IsEnabled)
            {
                ShowStaticDisplay(nextDisplay);
                UpdateTempControlStates();
                return;
            }

            UIElement textHost = ReelPresenter.Visibility == Visibility.Visible
                ? ReelPresenter
                : DisplayNameText;

            double visualSpan = ReelPresenter.Visibility == Visibility.Visible
                ? ReelPresenter.GetCurrentVisualSpanWidth()
                : Math.Max(60.0, DisplayNameText.ActualWidth);
            double cardLimit = NameCardBorder.ActualWidth > 40.0 ? NameCardBorder.ActualWidth - 36.0 : 300.0;
            TempStrikeLine.Width = Math.Clamp(visualSpan + 16.0, 56.0, Math.Max(90.0, cardLimit));

            CompositeTransform lineTransform = UiMotion.EnsureCompositeTransform(TempStrikeLine);
            lineTransform.ScaleX = 0.0;
            TempStrikeLine.Opacity = 0.0;

            // Stage 1: dim name
            UiMotion.AnimateOpacity(textHost, 0.48, 150);
            await Task.Delay(150, ct);

            // Stage 2: left-to-right red strikeout matched to text span
            TempStrikeLine.Opacity = 1.0;
            UiMotion.AnimateTransformProperty(TempStrikeLine, lineTransform, "ScaleX", 1.0, 220, from: 0.0);
            await Task.Delay(340, ct);

            // Stage 3: fade out both text & strikeout
            UiMotion.AnimateOpacity(textHost, 0.0, 190);
            UiMotion.AnimateOpacity(TempStrikeLine, 0.0, 190);
            await Task.Delay(200, ct);

            if (ct.IsCancellationRequested || _isClosed)
            {
                return;
            }

            // Stage 4: reset strikeout & fade in ready/exhausted prompt
            lineTransform.ScaleX = 0.0;
            TempStrikeLine.Opacity = 0.0;
            ShowStaticDisplay(nextDisplay);

            UIElement nextHost = ReelPresenter.Visibility == Visibility.Visible
                ? ReelPresenter
                : DisplayNameText;
            nextHost.Opacity = 0.0;
            UiMotion.AnimateOpacity(nextHost, 1.0, 160, from: 0.0);
            await Task.Delay(170, ct);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_strikeoutCts, cts))
            {
                _strikeoutCts = null;
                cts.Dispose();
            }
        }
    }

    private void OnTempResetClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _rollService.IsRolling || _isRevealing || _isDeveloperAnimating)
        {
            return;
        }

        CancelTempStrikeoutAnimation();
        if (_rollService is IRollCallStatsProvider statsProvider)
        {
            statsProvider.ResetTemporaryExclusions();
        }

        _showingRemainingOnExcludeButton = false;
        if (_rollService.NameCount > 0)
        {
            ShowStaticDisplay(InitialDisplayText);
            ToolTipService.SetToolTip(NameCardBorder, null);
        }

        UpdateTempControlStates();
    }

    private void ShowStaticDisplay(string text, bool isEmptyState = false)
    {
        _currentDisplayName = text;
        DisplayNameText.Text = text;
        DisplayNameText.FontSize = string.Equals(text, DeveloperEasterEggDisplayText, StringComparison.Ordinal) ? 27 : 35;

        if (isEmptyState)
        {
            ReelPresenter.ForceCompleteTo(string.Empty);
            ReelPresenter.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            EmptyRosterOverlay.Visibility = Visibility.Visible;
            return;
        }

        EmptyRosterOverlay.Visibility = Visibility.Collapsed;
        if (ShouldUseReelAnimation && ReelPresenter.CanDisplayAsReels(text))
        {
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
            ReelPresenter.Opacity = 1.0;
            ReelPresenter.SetStaticText(text);
        }
        else
        {
            ReelPresenter.ForceCompleteTo(string.Empty);
            ReelPresenter.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Visible;
            DisplayNameText.Opacity = 1.0;
        }
    }

    private void UpdateActionButtonState(ActionButtonVisualState state)
    {
        switch (state)
        {
            case ActionButtonVisualState.Rolling:
                ActionButton.IsEnabled = true;
                ActionButtonIcon.Visibility = Visibility.Visible;
                ActionButtonIcon.Glyph = "\uE71A";
                ActionButtonText.Text = "停止";
                ActionButton.Background = _rollingButtonBackground;
                ActionButton.Foreground = _rollingButtonForeground;
                break;

            case ActionButtonVisualState.Revealing:
                ActionButton.IsEnabled = false;
                ActionButtonIcon.Visibility = Visibility.Collapsed;
                ActionButtonText.Text = "揭晓中…";
                ActionButton.ClearValue(Control.BackgroundProperty);
                ActionButton.ClearValue(Control.ForegroundProperty);
                break;

            default:
                ActionButton.IsEnabled = true;
                ActionButtonIcon.Visibility = Visibility.Visible;
                ActionButtonIcon.Glyph = "\uE768";
                ActionButtonText.Text = "点名";
                ActionButton.ClearValue(Control.BackgroundProperty);
                ActionButton.ClearValue(Control.ForegroundProperty);
                break;
        }

        UpdateTempControlStates();
    }

    private void OnReelRevealCompleted(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _isRevealing = false;
        if (IsDrawAndExcludeEnabled())
        {
            _showingRemainingOnExcludeButton = true;
        }

        UpdateActionButtonState(ActionButtonVisualState.Ready);
    }

    private void OnNameChangedFromCore(string name)
    {
        if (_isClosed || string.IsNullOrEmpty(name))
        {
            return;
        }

        if (_isRevealing || (_rollService.IsRolling && ShouldUseReelAnimation))
        {
            return;
        }

        long snapshotGen = Volatile.Read(ref _drawGeneration);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed && !_isRevealing && Volatile.Read(ref _drawGeneration) == snapshotGen)
            {
                ShowStaticDisplay(name);
            }
        });
    }

    private void OnActionButtonClick(object sender, RoutedEventArgs e)
    {
        ToggleRolling();
    }

    // 连点名字卡片 5 次（3 秒内）触发纯展示「开发者：陈消元」特殊抽取；不影响任何动态权重与统计。
    private void OnNameCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_isClosed || _isSecondaryWindowOpen || _rollService.IsRolling || _isRevealing || _isDeveloperAnimating)
        {
            return;
        }

        if (_isDeveloperShowing)
        {
            BeginDeveloperRollBack();
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        _developerTapTimestampsUtc.RemoveAll(t => nowUtc - t > DeveloperEasterEggTapWindow);
        _developerTapTimestampsUtc.Add(nowUtc);

        if (_developerTapTimestampsUtc.Count < DeveloperEasterEggTapCount)
        {
            return;
        }

        _developerTapTimestampsUtc.Clear();
        StartDeveloperEasterEgg();
    }

    private void StartDeveloperEasterEgg()
    {
        if (_isClosed)
        {
            return;
        }

        CancelTempStrikeoutAnimation();
        StopDeveloperHoldTimer();
        _developerTapTimestampsUtc.Clear();

        if (ShouldUseReelAnimation)
        {
            _isDeveloperAnimating = true;
            _isDeveloperShowing = false;
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
            UpdateActionButtonState(ActionButtonVisualState.Revealing);
            ReelPresenter.StartDeveloperEasterEgg();
        }
        else
        {
            _isDeveloperAnimating = false;
            _isDeveloperShowing = true;
            ShowStaticDisplay(DeveloperEasterEggDisplayText);
            UpdateActionButtonState(ActionButtonVisualState.Ready);
            StartDeveloperHoldTimer();
        }
    }

    private void OnDeveloperChoreographyCompleted(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _isDeveloperAnimating = false;
        _isDeveloperShowing = true;
        _currentDisplayName = DeveloperEasterEggDisplayText;
        DisplayNameText.Text = DeveloperEasterEggDisplayText;
        _developerTapTimestampsUtc.Clear();
        UpdateActionButtonState(ActionButtonVisualState.Ready);
        StartDeveloperHoldTimer();
    }

    private void StartDeveloperHoldTimer()
    {
        StopDeveloperHoldTimer();
        _developerHoldTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Motion.SlotReelPhysics.DeveloperHoldDurationSeconds)
        };
        _developerHoldTimer.Tick += OnDeveloperHoldTimerTick;
        _developerHoldTimer.Start();
    }

    private void StopDeveloperHoldTimer()
    {
        if (_developerHoldTimer is null)
        {
            return;
        }

        _developerHoldTimer.Stop();
        _developerHoldTimer.Tick -= OnDeveloperHoldTimerTick;
        _developerHoldTimer = null;
    }

    private void OnDeveloperHoldTimerTick(object? sender, object e)
    {
        StopDeveloperHoldTimer();
        if (_isClosed || !_isDeveloperShowing)
        {
            return;
        }

        BeginDeveloperRollBack();
    }

    private void BeginDeveloperRollBack()
    {
        StopDeveloperHoldTimer();
        if (_isClosed || !_isDeveloperShowing)
        {
            return;
        }

        _isDeveloperShowing = false;
        _developerTapTimestampsUtc.Clear();
        bool isEmpty = _rollService.NameCount == 0;
        string targetText = isEmpty ? "暂无可抽" : InitialDisplayText;

        if (ShouldUseReelAnimation && ReelPresenter.IsDeveloperShowing)
        {
            _isDeveloperAnimating = true;
            UpdateActionButtonState(ActionButtonVisualState.Revealing);
            ReelPresenter.StartDeveloperRollBack(InitialDisplayText, returnToEmptyState: isEmpty);
        }
        else
        {
            ShowStaticDisplay(targetText, isEmptyState: isEmpty);
            UpdateActionButtonState(ActionButtonVisualState.Ready);
        }
    }

    private void OnDeveloperRollBackCompleted(object? sender, bool returnToEmpty)
    {
        if (_isClosed)
        {
            return;
        }

        _isDeveloperAnimating = false;
        _isDeveloperShowing = false;
        bool isEmpty = _rollService.NameCount == 0 || returnToEmpty;
        if (isEmpty)
        {
            ShowStaticDisplay("暂无可抽", isEmptyState: true);
        }
        else
        {
            _currentDisplayName = InitialDisplayText;
            DisplayNameText.Text = InitialDisplayText;
            DisplayNameText.FontSize = 35;
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
        }

        UpdateActionButtonState(ActionButtonVisualState.Ready);
    }

    /// <summary>
    /// Silently synchronizes both the easter egg flag and lesson lifecycle with ChenEasterEggSchedule:
    /// open and track the period's LessonId during class hours, close and commit the lesson
    /// during breaks/after school/Sunday, without showing any visible indicator on screen.
    /// </summary>
    private void ApplyChenEasterEggScheduleFromClock()
    {
        if (_isClosed || _rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        bool stateChanged = false;
        if (ChenEasterEggSchedule.TryGetActiveLessonId(DateTime.Now, out string lessonId))
        {
            if (!statsProvider.IsChenEasterEggEnabled)
            {
                statsProvider.SetChenEasterEggEnabled(true);
                stateChanged = true;
            }

            if (statsProvider.BeginLesson(lessonId))
            {
                stateChanged = true;
            }
        }
        else
        {
            if (statsProvider.EndLesson())
            {
                stateChanged = true;
            }

            if (statsProvider.IsChenEasterEggEnabled)
            {
                statsProvider.SetChenEasterEggEnabled(false);
                stateChanged = true;
            }
        }

        if (stateChanged)
        {
            SaveWeightStateWithFallback();
        }
    }

    /// <summary>
    /// Re-checks the timetable every 30 seconds so a session that runs across a window
    /// boundary silently commits/opens lesson windows at the right minute.
    /// </summary>
    private void StartChenEasterEggScheduleTimer()
    {
        if (_easterEggScheduleTimer != null)
        {
            return;
        }

        _easterEggScheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _easterEggScheduleTimer.Tick += OnChenEasterEggScheduleTimerTick;
        _easterEggScheduleTimer.Start();
    }

    private void OnChenEasterEggScheduleTimerTick(object? sender, object e)
    {
        if (_isClosed)
        {
            _easterEggScheduleTimer?.Stop();
            return;
        }

        ApplyChenEasterEggScheduleFromClock();
    }

    private void OnRootGridKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Space && e.OriginalSource is not Button)
        {
            if (!_isRevealing && !_isDeveloperAnimating)
            {
                ToggleRolling();
            }

            e.Handled = true;
        }
    }

    private void ToggleRolling()
    {
        if (_isRevealing || _isDeveloperAnimating)
        {
            return;
        }

        CancelTempStrikeoutAnimation();

        bool exitingDeveloperShow = _isDeveloperShowing;
        if (exitingDeveloperShow)
        {
            StopDeveloperHoldTimer();
            _isDeveloperShowing = false;
            _developerTapTimestampsUtc.Clear();
            DisplayNameText.FontSize = 35;
        }

        if (_rollService.IsRolling)
        {
            bool expectReelReveal = ShouldUseReelAnimation && ReelPresenter.IsRolling;
            if (expectReelReveal)
            {
                _isRevealing = true;
            }

            _rollService.StopRolling();
            SaveWeightStateWithFallback();
            Interlocked.Increment(ref _drawGeneration);

            string winner = string.IsNullOrWhiteSpace(_rollService.CurrentName)
                ? InitialDisplayText
                : _rollService.CurrentName;

            if (expectReelReveal && ReelPresenter.CanDisplayAsReels(winner))
            {
                _currentDisplayName = winner;
                DisplayNameText.Text = winner;
                UpdateActionButtonState(ActionButtonVisualState.Revealing);
                ReelPresenter.StopWithTarget(winner);
            }
            else
            {
                _isRevealing = false;
                ShowStaticDisplay(winner);
                if (IsDrawAndExcludeEnabled())
                {
                    _showingRemainingOnExcludeButton = true;
                }

                UpdateActionButtonState(ActionButtonVisualState.Ready);
            }

            return;
        }

        // Hot-reload discreet filter before starting a new draw
        ReloadFontMetricsIfChanged();

        if (_rollService.NameCount == 0)
        {
            if (exitingDeveloperShow)
            {
                ReelPresenter.CancelDeveloperEasterEgg();
            }

            _ = ShowEmptyRosterAlertAsync();
            return;
        }

        if (_rollService is IRollCallStatsProvider statsProvider && statsProvider.RemainingPoolCount == 0)
        {
            if (exitingDeveloperShow)
            {
                ReelPresenter.CancelDeveloperEasterEgg();
            }

            _showingRemainingOnExcludeButton = true;
            ShowStaticDisplay(RoundExhaustedDisplayText);
            UpdateTempControlStates();
            return;
        }

        // Starting a fresh draw resets 剩余X人 back to 划掉
        _showingRemainingOnExcludeButton = false;
        _preRollDisplayName = exitingDeveloperShow ? InitialDisplayText : _currentDisplayName;
        Interlocked.Increment(ref _drawGeneration);
        if (ShouldUseReelAnimation)
        {
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
            ReelPresenter.Opacity = 1.0;
            ReelPresenter.StartRolling();
            _rollService.StartRolling();
            UpdateActionButtonState(_rollService.IsRolling ? ActionButtonVisualState.Rolling : ActionButtonVisualState.Ready);
        }
        else
        {
            if (exitingDeveloperShow)
            {
                ReelPresenter.CancelDeveloperEasterEgg();
            }

            _rollService.StartRolling();
            UpdateActionButtonState(_rollService.IsRolling ? ActionButtonVisualState.Rolling : ActionButtonVisualState.Ready);
        }
    }

    private void CancelActiveAnimationAndFinalize()
    {
        CancelTempStrikeoutAnimation();
        StopDeveloperHoldTimer();
        bool wasDeveloperActive = _isDeveloperAnimating || _isDeveloperShowing || ReelPresenter.IsDeveloperChoreographyActive;
        _isDeveloperAnimating = false;
        _isDeveloperShowing = false;
        _developerTapTimestampsUtc.Clear();

        bool abortedMidSpin = false;
        if (_rollService.IsRolling)
        {
            _rollService.CancelRolling();
            abortedMidSpin = true;
        }

        Interlocked.Increment(ref _drawGeneration);

        if (wasDeveloperActive)
        {
            _isRevealing = false;
            bool isEmpty = _rollService.NameCount == 0;
            ReelPresenter.ForceCompleteTo(string.Empty);
            ShowStaticDisplay(isEmpty ? "暂无可抽" : InitialDisplayText, isEmptyState: isEmpty);
        }
        else if (abortedMidSpin)
        {
            _isRevealing = false;
            string restored = string.IsNullOrWhiteSpace(_preRollDisplayName) ? InitialDisplayText : _preRollDisplayName;
            ReelPresenter.ForceCompleteTo(string.Empty);
            ShowStaticDisplay(restored, isEmptyState: _rollService.NameCount == 0 && restored == "暂无可抽");
        }
        else if (_isRevealing || ReelPresenter.IsBusy)
        {
            _isRevealing = false;
            string settled = !string.IsNullOrWhiteSpace(_rollService.CurrentName)
                ? _rollService.CurrentName
                : _currentDisplayName;
            ShowStaticDisplay(settled, isEmptyState: _rollService.NameCount == 0 && settled == "暂无可抽");
        }

        UpdateActionButtonState(ActionButtonVisualState.Ready);
    }

    private async Task ShowEmptyRosterAlertAsync()
    {
        if (_isSecondaryWindowOpen || _isClosed)
        {
            return;
        }

        if (_rosterReadBlocked)
        {
            ShowStaticDisplay("暂无可抽", isEmptyState: true);
            return;
        }

        string text = _rollService.TotalRosterCount > 0
            ? "当前所有学生均已被划掉，请在“名册管理”中恢复后再点名。"
            : "学生名单为空，请先检查名单文件。";
        ShowStaticDisplay("暂无可抽", isEmptyState: true);
        ToolTipService.SetToolTip(NameCardBorder, text);

        if (_rollService.TotalRosterCount > 0)
        {
            await OpenRosterManagerAsync(text);
        }
    }

    // =========================================================================
    // MainWindow .txt Drag-and-Drop Roster Import
    // =========================================================================

    private void OnRootDragOver(object sender, DragEventArgs e)
    {
        if (_isSecondaryWindowOpen || _rollService.IsRolling || _isRevealing || _isDeveloperAnimating)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "导入新名单 (.txt)";
            e.DragUIOverride.IsGlyphVisible = true;
            DropHintOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private void OnRootDragLeave(object sender, DragEventArgs e)
    {
        DropHintOverlay.Visibility = Visibility.Collapsed;
    }

    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        DropHintOverlay.Visibility = Visibility.Collapsed;
        if (_isSecondaryWindowOpen || _isClosed || _rollService.IsRolling || _isRevealing || _isDeveloperAnimating)
        {
            return;
        }

        try
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }

            IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
            StorageFile? txtFile = items
                .OfType<StorageFile>()
                .FirstOrDefault(f => string.Equals(Path.GetExtension(f.Name), ".txt", StringComparison.OrdinalIgnoreCase));

            if (txtFile is null)
            {
                return;
            }

            await ConfirmAndImportRosterFromDropAsync(txtFile.Path);
        }
        catch
        {
        }
    }

    private async Task ConfirmAndImportRosterFromDropAsync(string filePath)
    {
        if (_isSecondaryWindowOpen || _isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        RosterPreviewResult preview = InstallerEngine.LoadRosterFromLocalFile(filePath);
        if (!preview.Success || preview.Entries.Length == 0)
        {
            await ShowSaveErrorNoticeAsync($"无法导入该名单文件：{preview.StatusText}");
            return;
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var dialog = new ContentDialog
            {
                Title = "导入新名单",
                Content = $"识别到 {preview.Entries.Length} 名学生，是否替换当前名单？原名单将自动备份为 .bak。",
                PrimaryButtonText = "导入并替换",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = RootGrid.XamlRoot
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (_isClosed || result != ContentDialogResult.Primary)
            {
                return;
            }

            CancelActiveAnimationAndFinalize();
            RosterPathResolver.TryBackupRosterToBak(_rosterFilePath);

            RosterEntry[] entriesToSave = preview.Entries;
            if (_rollService is IRollCallStatsProvider statsProvider)
            {
                statsProvider.ApplyImportedRoster(entriesToSave);
            }
            else
            {
                _rollService.LoadRoster(entriesToSave);
            }

            _rosterReadBlocked = false;
            _showingRemainingOnExcludeButton = false;
            ReloadFontMetricsIfChanged(force: true);
            RefreshReelPools();

            if (_rollService.NameCount == 0)
            {
                ShowStaticDisplay("暂无可抽", isEmptyState: true);
            }
            else
            {
                ShowStaticDisplay(InitialDisplayText);
                ToolTipService.SetToolTip(NameCardBorder, null);
            }

            UpdateTempControlStates();
            SaveRosterWithFallback(entriesToSave);
            SaveWeightStateWithFallback();
        }
        finally
        {
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private async void OnManageRosterClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OpenRosterManagerAsync(null);
        }
        catch
        {
        }
    }

    private async void OnManageRosterAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        try
        {
            await OpenRosterManagerAsync(null);
        }
        catch
        {
        }
    }

    private async Task OpenRosterManagerAsync(string? noticeMessage)
    {
        if (_isSecondaryWindowOpen || _isClosed)
        {
            return;
        }

        CancelActiveAnimationAndFinalize();
        ReloadFontMetricsIfChanged();

        if (_rosterReadBlocked)
        {
            await ShowSaveErrorNoticeAsync("原名单文件当前被占用或没有读取权限，已禁止打开编辑保存以防误覆盖原名单。请解除占用后重启程序。");
            return;
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var managerWindow = new RosterManagerWindow(
                this,
                _rollService.GetRoster(),
                _rosterFilePath,
                _rosterFileExists,
                noticeMessage);
            _activeChildWindow = managerWindow;

            RosterEntry[]? updated = await managerWindow.ShowAndWaitAsync();
            if (_isClosed || updated is null)
            {
                return;
            }

            RosterEntry[] mergedToSave = updated;
            if (_rollService is IRollCallStatsProvider statsProvider)
            {
                mergedToSave = managerWindow.ImportedNewRoster
                    ? updated
                    : statsProvider.MergeVisibleEditsWithHiddenEntries(updated);

                if (managerWindow.ImportedNewRoster)
                {
                    RosterPathResolver.TryBackupRosterToBak(_rosterFilePath);
                    statsProvider.ApplyImportedRoster(mergedToSave);
                    _showingRemainingOnExcludeButton = false;
                }
                else
                {
                    _rollService.LoadRoster(mergedToSave);
                    statsProvider.NotifyRosterSelectionEdit(
                        _rollService.NameCount,
                        _rollService.TotalRosterCount,
                        managerWindow.UsedExcludeAll);
                }
            }
            else
            {
                _rollService.LoadRoster(mergedToSave);
            }

            RefreshReelPools();

            if (_rollService.NameCount == 0)
            {
                ShowStaticDisplay("暂无可抽", isEmptyState: true);
            }
            else if (managerWindow.ImportedNewRoster ||
                     _currentDisplayName == "暂无可抽" ||
                     (_currentDisplayName != InitialDisplayText &&
                      _currentDisplayName != RoundExhaustedDisplayText &&
                      !_rollService.GetRoster().Any(entry => !entry.IsExcluded && entry.Name == _currentDisplayName)))
            {
                ShowStaticDisplay(InitialDisplayText);
                ToolTipService.SetToolTip(NameCardBorder, null);
            }

            UpdateTempControlStates();
            SaveRosterWithFallback(mergedToSave);
            SaveWeightStateWithFallback();
        }
        finally
        {
            _activeChildWindow = null;
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void SaveRosterWithFallback(RosterEntry[] updated)
    {
        try
        {
            _rosterStore.SaveRoster(_rosterFilePath, updated, _rosterEncoding, _rosterNewLine);
            _rosterFileExists = true;
            return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            string exeDirPath = RosterPathResolver.GetExecutableDirectoryFilePath();
            string localFallbackPath = RosterPathResolver.GetLocalAppDataFilePath();
            string? fallbackErr = null;

            if (string.Equals(_rosterFilePath, exeDirPath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    _rosterStore.SaveRoster(localFallbackPath, updated, _rosterEncoding, _rosterNewLine);
                    _rosterFilePath = localFallbackPath;
                    _rosterFileExists = true;
                    _weightStateFilePath = RosterPathResolver.GetWeightStateFilePath(localFallbackPath);
                    SaveWeightStateWithFallback();
                    ToolTipService.SetToolTip(AppTitleBar, $"安装目录只读，名单已保存至：{localFallbackPath}");
                    return;
                }
                catch (Exception fbEx)
                {
                    fallbackErr = fbEx.Message;
                }
            }

            string errMsg = fallbackErr is null
                ? $"名册已在当前会话生效，但写回文件失败：{ex.Message}"
                : $"名册已在当前会话生效，但写回原目录与用户目录均失败：{ex.Message}；回退失败：{fallbackErr}";
            ToolTipService.SetToolTip(AppTitleBar, errMsg);
            _ = ShowSaveErrorNoticeAsync(errMsg);
        }
    }

    private async Task ShowSaveErrorNoticeAsync(string message)
    {
        if (_isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        try
        {
            var dialog = new ContentDialog
            {
                Title = "操作提示",
                Content = message,
                CloseButtonText = "知道了",
                XamlRoot = RootGrid.XamlRoot
            };
            await dialog.ShowAsync();
        }
        catch
        {
        }
    }

    private async void OnChangeTitleClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OpenChangeTitleDialogAsync();
        }
        catch
        {
        }
    }

    private async void OnChangeTitleAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        try
        {
            await OpenChangeTitleDialogAsync();
        }
        catch
        {
        }
    }

    private async Task OpenChangeTitleDialogAsync()
    {
        if (_isSecondaryWindowOpen || _isClosed)
        {
            return;
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var dialog = new ChangeTitleWindow(this, Title, DefaultWindowTitle);
            _activeChildWindow = dialog;
            string? newTitle = await dialog.ShowAndWaitAsync();
            if (!_isClosed && newTitle is not null)
            {
                string trimmed = string.IsNullOrWhiteSpace(newTitle) ? DefaultWindowTitle : newTitle.Trim();
                Title = trimmed;
                AppTitleBar.Title = trimmed;
                SaveAppSettings();
            }
        }
        finally
        {
            _activeChildWindow = null;
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void OnHomepageClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(HomepageUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
        }
    }

    private void LoadWeightStateFromDisk()
    {
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        try
        {
            if (_weightStateStore is JsonWeightStateStore strictStore)
            {
                bool loadedOk = strictStore.TryLoad(
                    _weightStateFilePath,
                    out DynamicWeightSnapshot snapshot,
                    out bool corruptBackedUp,
                    out string? errorMessage);
                if (!loadedOk)
                {
                    _weightReadBlocked = true;
                    ToolTipService.SetToolTip(AppTitleBar, $"点名记录读取失败（已锁定保护原文件不被覆盖）：{errorMessage}");
                    return;
                }

                _weightReadBlocked = false;
                statsProvider.ImportWeightState(snapshot);
                if (corruptBackedUp)
                {
                    ToolTipService.SetToolTip(AppTitleBar, "检测到旧点名记录损坏，已自动备份为 .corrupt 文件。");
                }
            }
            else
            {
                DynamicWeightSnapshot snapshot = _weightStateStore.Load(_weightStateFilePath);
                statsProvider.ImportWeightState(snapshot);
            }
        }
        catch
        {
        }
    }

    private void SaveWeightStateWithFallback()
    {
        if (_weightReadBlocked || _rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        DynamicWeightSnapshot snapshot = statsProvider.ExportWeightState();
        try
        {
            _weightStateStore.Save(_weightStateFilePath, snapshot);
            return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            string localFallbackPath = RosterPathResolver.GetLocalAppDataWeightStatePath();
            if (!string.Equals(_weightStateFilePath, localFallbackPath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    _weightStateStore.Save(localFallbackPath, snapshot);
                    _weightStateFilePath = localFallbackPath;
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private async void OnLeaderboardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OpenLeaderboardAsync();
        }
        catch
        {
        }
    }

    private async void OnLeaderboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        try
        {
            await OpenLeaderboardAsync();
        }
        catch
        {
        }
    }

    private async Task OpenLeaderboardAsync()
    {
        if (_isSecondaryWindowOpen || _isClosed || _rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        CancelActiveAnimationAndFinalize();
        ReloadFontMetricsIfChanged();

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var leaderboardWindow = new LeaderboardWindow(
                this,
                statsProvider.GetLeaderboard(),
                statsProvider.TotalDrawCount,
                onResetRequested: () =>
                {
                    _weightReadBlocked = false;
                    statsProvider.ResetWeightState();
                    SaveWeightStateWithFallback();
                    return (statsProvider.GetLeaderboard(), statsProvider.TotalDrawCount);
                });
            _activeChildWindow = leaderboardWindow;
            await leaderboardWindow.ShowAndWaitAsync();
        }
        finally
        {
            _activeChildWindow = null;
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    // =========================================================================
    // Non-Intrusive Update Check & One-Click Update
    // =========================================================================

    private async Task RunSilentStartupUpdateCheckAsync()
    {
        var cts = new CancellationTokenSource();
        _updateCheckCts = cts;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4.5), cts.Token);
            if (_isClosed)
            {
                return;
            }

            UpdateCheckResult result = await AppUpdater.CheckForUpdatesAsync(cts.Token);
            if (_isClosed || !result.Success || result.Release is null)
            {
                return;
            }

            var app = (App)Application.Current;
            app.Settings.LastUpdateCheckUtc = DateTime.UtcNow;

            if (!result.Release.IsNewer)
            {
                return;
            }

            string ignored = app.Settings.IgnoredUpdateVersion ?? string.Empty;
            if (string.Equals(ignored.Trim(), result.Release.TagName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed)
                {
                    return;
                }

                _availableUpdate = result.Release;
                UpdateBadgeDot.Visibility = Visibility.Visible;
                ToolTipService.SetToolTip(MoreButton, $"更多选项 · 发现新版本 {result.Release.TagName}");
            });
        }
        catch
        {
        }
    }

    private async void OnNewUpdateBannerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_availableUpdate is not null)
            {
                await ShowUpdateReleaseDialogAsync(_availableUpdate);
            }
            else
            {
                await CheckForUpdatesInteractiveAsync();
            }
        }
        catch
        {
        }
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await CheckForUpdatesInteractiveAsync();
        }
        catch
        {
        }
    }

    private async Task CheckForUpdatesInteractiveAsync()
    {
        if (_isSecondaryWindowOpen || _isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        CancelActiveAnimationAndFinalize();
        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();

        UpdateCheckResult? checkResult = null;
        try
        {
            using var checkCts = new CancellationTokenSource();
            var checkingPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            checkingPanel.Children.Add(new ProgressRing { IsActive = true, Width = 22, Height = 22 });
            checkingPanel.Children.Add(new TextBlock
            {
                Text = $"正在检查更新（当前 v{InstallerEngine.AppVersion}）…",
                VerticalAlignment = VerticalAlignment.Center
            });

            var checkingDialog = new ContentDialog
            {
                Title = "检查更新",
                Content = checkingPanel,
                CloseButtonText = "取消",
                XamlRoot = RootGrid.XamlRoot
            };
            checkingDialog.Closing += (_, _) => { try { checkCts.Cancel(); } catch { } };

            Task<UpdateCheckResult> checkTask = AppUpdater.CheckForUpdatesAsync(checkCts.Token);
            Task showTask = checkingDialog.ShowAsync().AsTask();
            Task completed = await Task.WhenAny(checkTask, showTask);
            if (completed == checkTask)
            {
                checkResult = await checkTask;
                try { checkingDialog.Hide(); } catch { }
                try { await showTask; } catch { }
            }
            else
            {
                return;
            }
        }
        finally
        {
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }

        if (_isClosed || checkResult is null)
        {
            return;
        }

        if (!checkResult.Success || checkResult.Release is null)
        {
            await ShowSimpleUpdateNoticeAsync(
                "检查更新失败",
                checkResult.ErrorMessage ?? "无法连接到 GitHub，请稍后重试。",
                AppUpdater.LatestReleaseWebUrl);
            return;
        }

        if (!checkResult.Release.IsNewer)
        {
            _availableUpdate = null;
            UpdateBadgeDot.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(MoreButton, "更多选项");
            await ShowSimpleUpdateNoticeAsync(
                "已是最新版本",
                $"当前版本 v{InstallerEngine.AppVersion} 已经是最新正式版（最新：{checkResult.Release.TagName}）。",
                checkResult.Release.HtmlUrl);
            return;
        }

        _availableUpdate = checkResult.Release;
        UpdateBadgeDot.Visibility = Visibility.Visible;
        ToolTipService.SetToolTip(MoreButton, $"更多选项 · 发现新版本 {checkResult.Release.TagName}");
        await ShowUpdateReleaseDialogAsync(checkResult.Release);
    }

    private async Task ShowSimpleUpdateNoticeAsync(string title, string message, string releaseUrl)
    {
        if (_isSecondaryWindowOpen || _isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                SecondaryButtonText = "前往 GitHub",
                CloseButtonText = "知道了",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = RootGrid.XamlRoot
            };
            ContentDialogResult res = await dialog.ShowAsync();
            if (res == ContentDialogResult.Secondary)
            {
                OpenExternalUrl(releaseUrl);
            }
        }
        finally
        {
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private async Task ShowUpdateReleaseDialogAsync(UpdateReleaseInfo release)
    {
        if (_isSecondaryWindowOpen || _isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        CancelActiveAnimationAndFinalize();
        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();

        CancellationTokenSource? downloadCts = null;
        bool isDownloading = false;
        bool exitForUpdate = false;

        try
        {
            string modeLabel = AppUpdater.IsInstalledDeployment() ? "安装版原地更新" : "绿色版原地更新";
            var contentStack = new StackPanel { Spacing = 10, MinWidth = 340 };

            contentStack.Children.Add(new TextBlock
            {
                Text = $"当前版本：v{InstallerEngine.AppVersion}  →  最新版本：{release.TagName}（{modeLabel}）",
                TextWrapping = TextWrapping.Wrap
            });

            string notesText = string.IsNullOrWhiteSpace(release.ReleaseNotes)
                ? "点击「立即更新」将自动下载并保留当前名单、点名记录与个性化设置。"
                : release.ReleaseNotes.Length > 700
                    ? release.ReleaseNotes[..700] + "\n…"
                    : release.ReleaseNotes;

            var notesViewer = new ScrollViewer
            {
                MaxHeight = 148,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock
                {
                    Text = notesText,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    Opacity = 0.85
                }
            };
            contentStack.Children.Add(new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
                Child = notesViewer
            });

            var progressPanel = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
            var progressStatusText = new TextBlock { Text = "准备下载…", FontSize = 12 };
            var progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 4 };
            progressPanel.Children.Add(progressStatusText);
            progressPanel.Children.Add(progressBar);
            contentStack.Children.Add(progressPanel);

            var ignoreCheck = new CheckBox
            {
                Content = $"忽略 {release.TagName}，下次不再提醒",
                FontSize = 12
            };
            contentStack.Children.Add(ignoreCheck);

            var dialog = new ContentDialog
            {
                Title = $"发现新版本 {release.TagName}",
                Content = contentStack,
                PrimaryButtonText = "立即更新",
                SecondaryButtonText = "浏览器下载",
                CloseButtonText = "稍后再说",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = RootGrid.XamlRoot
            };

            dialog.PrimaryButtonClick += (senderDialog, args) =>
            {
                args.Cancel = true;
                if (isDownloading)
                {
                    return;
                }

                isDownloading = true;
                dialog.IsPrimaryButtonEnabled = false;
                dialog.IsSecondaryButtonEnabled = false;
                dialog.CloseButtonText = "取消下载";
                ignoreCheck.IsEnabled = false;
                progressPanel.Visibility = Visibility.Visible;
                progressBar.Value = 4;
                progressStatusText.Text = "正在连接 GitHub…";

                downloadCts = new CancellationTokenSource();
                var progressReporter = new Progress<(double Fraction, string Status)>(p =>
                {
                    if (!_isClosed)
                    {
                        progressBar.Value = Math.Clamp(p.Fraction * 100.0, 0.0, 100.0);
                        progressStatusText.Text = p.Status;
                    }
                });

                _ = Task.Run(async () =>
                {
                    UpdateApplyResult applyRes = await AppUpdater.DownloadAndApplyUpdateAsync(
                        release,
                        progressReporter,
                        downloadCts.Token).ConfigureAwait(false);

                    DispatcherQueue.TryEnqueue(() =>
                    {
                        isDownloading = false;
                        if (applyRes.Success && applyRes.ShouldExitApp)
                        {
                            exitForUpdate = true;
                            try { dialog.Hide(); } catch { }
                            return;
                        }

                        if (!_isClosed)
                        {
                            progressStatusText.Text = applyRes.ErrorMessage ?? "更新失败";
                            dialog.PrimaryButtonText = "重试更新";
                            dialog.IsPrimaryButtonEnabled = true;
                            dialog.IsSecondaryButtonEnabled = true;
                            dialog.CloseButtonText = "关闭";
                            ignoreCheck.IsEnabled = true;
                        }
                    });
                });
            };

            dialog.Closing += (_, _) =>
            {
                if (isDownloading)
                {
                    try { downloadCts?.Cancel(); } catch { }
                }
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (exitForUpdate)
            {
                SaveAppSettings(includeWindowPosition: true);
                SaveWeightStateWithFallback();
                Application.Current.Exit();
                return;
            }

            if (result == ContentDialogResult.Secondary)
            {
                OpenExternalUrl(release.HtmlUrl);
            }
            else if (ignoreCheck.IsChecked == true && Application.Current is App app)
            {
                app.Settings.IgnoredUpdateVersion = release.TagName;
                SaveAppSettings();
                _availableUpdate = null;
                UpdateBadgeDot.Visibility = Visibility.Collapsed;
                ToolTipService.SetToolTip(MoreButton, "更多选项");
            }
        }
        finally
        {
            downloadCts?.Dispose();
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private static void OpenExternalUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url)
            {
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        try { _updateCheckCts?.Cancel(); } catch { }
        try { _updateCheckCts?.Dispose(); } catch { }
        _updateCheckCts = null;
        SaveAppSettings(includeWindowPosition: true);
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
            ShowStaticDisplay("暂无可抽", isEmptyState: true);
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
        bool hasSelectedName = displayName != InitialDisplayText && displayName != "暂无可抽";
        TempExcludeButton.Content = "划掉";
        TempExcludeButton.IsEnabled = hasSelectedName;
        TempResetButton.IsEnabled = false;
    }
}