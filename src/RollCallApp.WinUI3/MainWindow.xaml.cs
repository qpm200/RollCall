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
using RollCallCore;
using Windows.System;
using Windows.UI;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
{
    private const int WindowWidthDip = 500;
    private const int WindowHeightDip = 184;
    private const string HomepageUrl = "https://github.com/qpm200";
    private const string InitialDisplayText = "准备点名";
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
    private long _drawGeneration;
    private bool _isSecondaryWindowOpen;
    private Window? _activeChildWindow;
    private volatile bool _isClosed;
    private string _currentDisplayName = InitialDisplayText;
    private string _preRollDisplayName = InitialDisplayText;

    private MenuFlyout? _contextMenu;
    private MenuFlyout? _moreMenu;
    private readonly List<DateTime> _developerTapTimestampsUtc = [];
    private DispatcherTimer? _developerHoldTimer;
    private DispatcherTimer? _easterEggScheduleTimer;

    public MainWindow(
        IRollCallService rollService,
        IRosterStore rosterStore,
        IWeightStateStore? weightStateStore = null,
        string? initialRosterPath = null)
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

        InitializeComponent();
        WindowHelper.TryApplySystemBackdrop(this);

        _rollingButtonBackground = new SolidColorBrush(Color.FromArgb(255, 196, 43, 28));
        _rollingButtonForeground = new SolidColorBrush(Colors.White);

        Title = DefaultWindowTitle;
        AppTitleBar.Title = DefaultWindowTitle;

        LoadTitleBarIcon();
        WindowHelper.ConfigurePrimaryWindow(
            this,
            AppTitleBar,
            WindowWidthDip,
            WindowHeightDip,
            alwaysOnTop: _alwaysOnTop,
            tallTitleBar: true);

        _reelAnimationEnabled = ((App)Application.Current).AnimationsUserPreference;
        UpdatePinVisual(animate: false);

        _edgeAutoHide = new EdgeAutoHideController(this);

        _contextMenu = CreateContextMenu();
        _moreMenu = CreateContextMenu();
        RootGrid.ContextFlyout = _contextMenu;
        MoreButton.Flyout = _moreMenu;

        ReelPresenter.ConfigureNameDrawMode();
        ReelPresenter.RevealCompleted += OnReelRevealCompleted;
        ReelPresenter.DeveloperChoreographyCompleted += OnDeveloperChoreographyCompleted;
        ReelPresenter.DeveloperRollBackCompleted += OnDeveloperRollBackCompleted;

        var app = (App)Application.Current;
        app.ThemeChanged += OnAppThemeChanged;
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
        LoadWeightStateFromDisk();

        // 彩蛋开关与课程周期由上课时间表静默驱动：启动时同步一次，之后每 30 秒检查切课边界。
        ApplyChenEasterEggScheduleFromClock();
        StartChenEasterEggScheduleTimer();

        _edgeAutoHide.Start();
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;
    }

    private bool ShouldUseReelAnimation =>
        _reelAnimationEnabled && Controls.SlotReelPresenter.IsSystemAnimationsEnabled();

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
        autoHideItem.Click += (_, _) => _edgeAutoHide.SetEnabled(autoHideItem.IsChecked);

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

        var homepageItem = new MenuFlyoutItem
        {
            Text = "作者 GitHub",
            Icon = new FontIcon { Glyph = "\uE8A7" }
        };
        homepageItem.Click += OnHomepageClick;

        menu.Items.Add(manageItem);
        menu.Items.Add(leaderboardItem);
        menu.Items.Add(changeTitleItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(pinItem);
        menu.Items.Add(autoHideItem);
        menu.Items.Add(reelAnimItem);
        menu.Items.Add(themeSub);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(homepageItem);

        menu.Opening += (_, _) =>
        {
            _edgeAutoHide.Pause();
            pinItem.IsChecked = _alwaysOnTop;
            autoHideItem.IsChecked = _edgeAutoHide.IsEnabled;
            reelAnimItem.IsChecked = _reelAnimationEnabled;

            ElementTheme current = ((App)Application.Current).CurrentTheme;
            followSystem.IsChecked = current == ElementTheme.Default;
            lightItem.IsChecked = current == ElementTheme.Light;
            darkItem.IsChecked = current == ElementTheme.Dark;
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
    }

    private void OnThemeMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: ElementTheme theme })
        {
            ((App)Application.Current).SetTheme(theme);
        }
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
        UpdateRosterCountBadge();
        if (!loadedOk)
        {
            ShowStaticDisplay("暂无可抽", isEmptyState: true);
            string errTip = $"名单文件读取失败（已锁定保护原文件，避免误覆盖）：{readError}";
            AppTitleBar.Subtitle = "读取失败";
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

    private void UpdateRosterCountBadge()
    {
        int active = _rollService.NameCount;
        int total = _rollService.TotalRosterCount;
        AppTitleBar.Subtitle = $"{active}/{total} 可抽";
        ToolTipService.SetToolTip(AppTitleBar, $"当前可抽取 {active} 人，总名册 {total} 人");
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
            ReelPresenter.SetStaticText(text);
        }
        else
        {
            ReelPresenter.ForceCompleteTo(string.Empty);
            ReelPresenter.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Visible;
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
    }

    private void OnReelRevealCompleted(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _isRevealing = false;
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

    private void OnChenEasterEggScheduleTimerTick(object sender, object e)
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
                // Set before StopRolling() so synchronous NameChanged callbacks cannot race and bypass the reel reveal.
                _isRevealing = true;
            }

            _rollService.StopRolling();
            SaveWeightStateWithFallback();
            // Advance generation AFTER StopRolling() so any stale background ticks queued prior to stop are discarded.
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
                UpdateActionButtonState(ActionButtonVisualState.Ready);
            }

            return;
        }

        if (_rollService.NameCount == 0)
        {
            if (exitingDeveloperShow)
            {
                ReelPresenter.CancelDeveloperEasterEgg();
            }

            _ = ShowEmptyRosterAlertAsync();
            return;
        }

        _preRollDisplayName = exitingDeveloperShow ? InitialDisplayText : _currentDisplayName;
        Interlocked.Increment(ref _drawGeneration);
        if (ShouldUseReelAnimation)
        {
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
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

            _rollService.LoadRoster(updated);
            if (_rollService is IRollCallStatsProvider statsProvider)
            {
                statsProvider.NotifyRosterSelectionEdit(
                    _rollService.NameCount,
                    _rollService.TotalRosterCount,
                    managerWindow.UsedExcludeAll);
            }

            RefreshReelPools();
            UpdateRosterCountBadge();

            if (_rollService.NameCount == 0)
            {
                ShowStaticDisplay("暂无可抽", isEmptyState: true);
            }
            else if (_currentDisplayName != InitialDisplayText &&
                     !updated.Any(entry => !entry.IsExcluded && entry.Name == _currentDisplayName))
            {
                ShowStaticDisplay(InitialDisplayText);
                ToolTipService.SetToolTip(NameCardBorder, null);
            }
            else if (_currentDisplayName == "暂无可抽")
            {
                ShowStaticDisplay(InitialDisplayText);
                ToolTipService.SetToolTip(NameCardBorder, null);
            }

            SaveRosterWithFallback(updated);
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
            AppTitleBar.Subtitle = $"{_rollService.NameCount}/{_rollService.TotalRosterCount} 可抽 · 保存失败";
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
                Title = "名册保存失败",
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

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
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
        ((App)Application.Current).ThemeChanged -= OnAppThemeChanged;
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
        AppTitleBar.Subtitle = $"{activeCount}/{totalCount} 可抽";
        UpdateThemeAwareVisuals();

        if (showEmptyState)
        {
            ShowStaticDisplay("暂无可抽", isEmptyState: true);
            UpdateActionButtonState(ActionButtonVisualState.Ready);
            return;
        }

        if (isRolling)
        {
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
            ReelPresenter.SetPreviewRollingFrame(displayName);
            UpdateActionButtonState(ActionButtonVisualState.Rolling);
            return;
        }

        ShowStaticDisplay(displayName, isEmptyState: false);
        UpdateActionButtonState(ActionButtonVisualState.Ready);
    }
}