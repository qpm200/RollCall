#nullable enable
using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RollCallApp.WinUI3.Controls.Material3;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Models;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using RollCallCore;
using Windows.UI;

namespace RollCallApp.WinUI3;

public sealed partial class LeaderboardView : UserControl
{
    private const int MinWindowWidthDip = 380;
    private const int MinWindowHeightDip = 440;
    private static readonly SolidColorBrush s_transparentBrush = new(Colors.Transparent);

    private readonly LeaderboardWindow _hostWindow;
    private readonly Window _owner;
    private readonly Func<(LeaderboardItem[] Items, int TotalDraws)>? _onResetRequested;
    private readonly ObservableCollection<LeaderboardRowItem> _rows = [];
    private readonly HashSet<string> _animatedOpenRows = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource<bool> _tcs = new();
    private readonly WindowBoundsAnimator _boundsAnimator;

    private AppUiStyle _activeStyle = AppUiStyle.WinUI;
    private Md3ThemeBrushes? _md3Brushes;
    private SolidColorBrush? _lgPrimaryInk;
    private SolidColorBrush? _lgSecondaryInk;
    private SolidColorBrush? _lgAccentInk;
    private SolidColorBrush? _lgDestructiveInk;
    private SolidColorBrush? _lgTrackBrush;
    private SolidColorBrush? _lgExcludedBgBrush;
    private bool _lgBrushesDark;

    private bool _winUiRealized;
    private bool _md3Realized;
    private bool _lgRealized;
    private bool _closed;
    private bool _isClosingAnimated;
    private bool _isResetDialogOpen;
    private bool _isRootLoaded;
    private bool _animateBarsOnOpen;
    private int _openBarAnimIndex;
    private bool _pendingOpenKpiRoll;
    private int _targetTotalDraws;
    private int _targetCoveredStudents;
    private int _targetTotalStudents;
    private int _targetCoveragePct;
    private int _styleSwitchVersion;

    private bool IsMaterial3Style => _activeStyle == AppUiStyle.Material3;
    private bool IsLiquidGlassStyle => _activeStyle == AppUiStyle.LiquidGlass;

    internal LeaderboardView(
        LeaderboardWindow hostWindow,
        Window owner,
        IEnumerable<LeaderboardItem> items,
        int totalDraws,
        Func<(LeaderboardItem[] Items, int TotalDraws)>? onResetRequested = null)
    {
        _hostWindow = hostWindow;
        _owner = owner;
        _hostWindow.Title = "点名排行榜";
        _onResetRequested = onResetRequested;

        InitializeComponent();
        _hostWindow.Content = this;

        var app = (App)Application.Current;
        _activeStyle = app.CurrentUiStyle;
        EnsureStyleSubtreeRealized(_activeStyle);

        WindowSizeDip size = UiStyleWindowMetrics.GetLeaderboardWindowSize(_activeStyle);
        WindowHelper.TryApplyBackdropForStyle(_hostWindow, _activeStyle, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: false);

        WindowHelper.ConfigureOwnedChildWindow(
            _hostWindow,
            owner,
            _winUiRealized ? AppTitleBar : null,
            size.Width,
            size.Height,
            resizable: true,
            modal: true,
            tallTitleBar: true,
            minWidthDip: MinWindowWidthDip,
            minHeightDip: MinWindowHeightDip);

        _boundsAnimator = new WindowBoundsAnimator(_hostWindow);
        WindowHelper.ApplyTheme(_hostWindow, RootGrid, app.CurrentTheme);
        ApplyStyleChromeAndBrushes(_activeStyle, animateResize: false);

        WindowMotionHelper.PrepareWindowEntrance(RootGrid, _activeStyle);

        app.ThemeChanged += OnAppThemeChanged;
        app.BackdropMaterialChanged += OnBackdropMaterialChanged;
        app.UiStyleChanged += OnUiStyleChanged;
        app.MonetSeedChanged += OnMonetSeedChanged;
        app.LiquidGlassDesktopRefractionChanged += OnLiquidGlassRefractionChanged;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_closed)
            {
                WindowHelper.ApplyTheme(_hostWindow, RootGrid, ((App)Application.Current).CurrentTheme);
                UpdateEmptyIllustrationIfVisible();
                ApplyActiveStyleBrushes();
            }
        };
        RootGrid.Loaded += OnRootGridLoaded;
        _hostWindow.Activated += OnWindowActivated;
        _hostWindow.Closed += OnWindowClosed;

        BindData(items, totalDraws, animateOpen: UiMotion.IsEnabled);
    }

    public Task ShowAndWaitAsync()
    {
        _hostWindow.AppWindow.Show();
        _hostWindow.Activate();
        return _tcs.Task;
    }

    private void EnsureStyleSubtreeRealized(AppUiStyle style)
    {
        if (style == AppUiStyle.WinUI && !_winUiRealized)
        {
            FindName(nameof(WinUiRootContainer));
            _winUiRealized = true;
        }
        else if (style == AppUiStyle.Material3 && !_md3Realized)
        {
            FindName(nameof(Md3RootContainer));
            _md3Realized = true;
            TransparentWindowHelper.AttachEmptySpaceDrag(_hostWindow, Md3TopBar);
            Md3HeaderShape.SetStaticShape(MaterialShapeKind.Cookie7Sided);
            Md3EmptyShape.SetStaticShape(MaterialShapeKind.Cookie7Sided);
            Md3CloseBtn.Click += (_, _) => _ = CloseGracefullyAsync();
            Md3DoneBtn.Click += (_, _) => _ = CloseGracefullyAsync();
            Md3ResetBtn.Click += (_, _) => OnResetClick(Md3ResetBtn, new RoutedEventArgs());
        }
        else if (style == AppUiStyle.LiquidGlass && !_lgRealized)
        {
            FindName(nameof(LiquidGlassRootContainer));
            _lgRealized = true;
            LgSheetBackdrop.AttachWindow(_hostWindow);
            TransparentWindowHelper.AttachEmptySpaceDrag(_hostWindow, LgTopBar, () => LgSheetBackdrop.RefreshSurface());
            LgCloseBtn.Click += (_, _) => _ = CloseGracefullyAsync();
            LgDoneBtn.Click += (_, _) => _ = CloseGracefullyAsync();
            LgResetBtn.Click += (_, _) => OnResetClick(LgResetBtn, new RoutedEventArgs());
        }
    }

    private void ApplyStyleChromeAndBrushes(AppUiStyle style, bool animateResize)
    {
        _activeStyle = style;
        EnsureStyleSubtreeRealized(style);

        bool isWinUi = style == AppUiStyle.WinUI;
        bool isMd3 = style == AppUiStyle.Material3;
        bool isLiquid = style == AppUiStyle.LiquidGlass;

        if (_winUiRealized)
        {
            WinUiRootContainer.Visibility = isWinUi ? Visibility.Visible : Visibility.Collapsed;
            LeaderboardListView.ItemsSource = isWinUi ? _rows : null;
        }

        if (_md3Realized)
        {
            Md3RootContainer.Visibility = isMd3 ? Visibility.Visible : Visibility.Collapsed;
            SetAllMd3WaveBarsActive(isMd3);
            Md3LeaderboardListView.ItemsSource = isMd3 ? _rows : null;
        }

        if (_lgRealized)
        {
            LiquidGlassRootContainer.Visibility = isLiquid ? Visibility.Visible : Visibility.Collapsed;
            LgSheetBackdrop.SetActive(isLiquid);
            LgLeaderboardListView.ItemsSource = isLiquid ? _rows : null;
        }

        if (isLiquid && _lgRealized)
        {
            TransparentWindowHelper.EnableDynamicGapClickThrough(_hostWindow, LgSheetBackdrop.HitTestSheet);
        }
        else
        {
            TransparentWindowHelper.DisableDynamicGapClickThrough(_hostWindow);
        }

        var app = (App)Application.Current;
        WindowHelper.ApplyWindowChromeForStyle(_hostWindow, style, _winUiRealized ? AppTitleBar : null, resizable: true, minimizable: false, tallTitleBar: true);
        WindowHelper.TryApplyBackdropForStyle(_hostWindow, style, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: false);

        if (animateResize)
        {
            WindowSizeDip targetSize = UiStyleWindowMetrics.GetLeaderboardWindowSize(style);
            _boundsAnimator.AnimateToDipSize(targetSize.Width, targetSize.Height, animate: UiMotion.IsEnabled);
        }

        ApplyActiveStyleBrushes();
        SyncHeaderKpiAndEmptyState(animateKpi: false);
    }

    private void ApplyActiveStyleBrushes()
    {
        if (IsMaterial3Style)
        {
            ApplyMd3Brushes();
        }
        else if (IsLiquidGlassStyle)
        {
            ApplyLiquidGlassBrushes();
        }
        else
        {
            RootGrid.Background = null;
        }
    }

    private void EnsureLgBrushes(bool isDark)
    {
        if (_lgPrimaryInk is not null && _lgBrushesDark == isDark)
        {
            return;
        }

        _lgBrushesDark = isDark;
        _lgPrimaryInk = new SolidColorBrush(isDark ? Color.FromArgb(245, 250, 252, 255) : Color.FromArgb(236, 18, 24, 38));
        _lgSecondaryInk = new SolidColorBrush(isDark ? Color.FromArgb(182, 212, 222, 240) : Color.FromArgb(172, 46, 56, 76));
        _lgAccentInk = new SolidColorBrush(isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255));
        _lgDestructiveInk = new SolidColorBrush(isDark ? Color.FromArgb(255, 255, 92, 84) : Color.FromArgb(255, 226, 48, 38));
        _lgTrackBrush = new SolidColorBrush(isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(34, 24, 36, 58));
        _lgExcludedBgBrush = new SolidColorBrush(isDark ? Color.FromArgb(72, 255, 69, 58) : Color.FromArgb(34, 255, 59, 48));
    }

    private void ApplyLiquidGlassBrushes()
    {
        if (!_lgRealized)
        {
            return;
        }

        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);
        if (IsLiquidGlassStyle)
        {
            RootGrid.Background = s_transparentBrush;
        }

        LgSheetBackdrop.ApplyTheme(isDark, app.CurrentLiquidGlassDesktopRefraction);
        EnsureLgBrushes(isDark);

        var cardBg = new SolidColorBrush(isDark ? Color.FromArgb(62, 22, 26, 42) : Color.FromArgb(148, 255, 255, 255));
        var cardBorder = new SolidColorBrush(isDark ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(46, 20, 30, 50));

        LgTopTitle.Foreground = _lgPrimaryInk;
        LgSubtitleText.Foreground = _lgSecondaryInk;
        LgCloseBtn.ApplyTheme(isDark);
        LgCloseIcon.Foreground = _lgSecondaryInk;

        LgKpiCard0.Background = cardBg;
        LgKpiCard0.BorderBrush = cardBorder;
        LgKpiLabel0.Foreground = _lgSecondaryInk;
        LgTotalDrawsText.Foreground = _lgPrimaryInk;

        LgKpiCard1.Background = new SolidColorBrush(isDark ? Color.FromArgb(72, 10, 132, 255) : Color.FromArgb(42, 0, 122, 255));
        LgKpiCard1.BorderBrush = cardBorder;
        LgKpiLabel1.Foreground = _lgAccentInk;
        LgCoveredCountText.Foreground = _lgAccentInk;

        LgKpiCard2.Background = cardBg;
        LgKpiCard2.BorderBrush = cardBorder;
        LgKpiLabel2.Foreground = _lgSecondaryInk;
        LgCoverageRateText.Foreground = _lgPrimaryInk;

        LgListCard.Background = cardBg;
        LgListCard.BorderBrush = cardBorder;
        LgEmptyBadge.Background = cardBg;
        LgEmptyBadge.BorderBrush = cardBorder;
        LgEmptyIcon.Foreground = _lgAccentInk;
        LgEmptyText.Foreground = _lgSecondaryInk;

        LgResetBtn.ApplyTheme(isDark);
        LgResetBtnText.Foreground = _lgDestructiveInk;
        LgDoneBtn.ApplyTheme(isDark);
        LgDoneBtnText.Foreground = _lgAccentInk;

        foreach (LeaderboardRowItem item in _rows)
        {
            if (LgLeaderboardListView.ContainerFromItem(item) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root)
            {
                ApplyLgRowVisuals(root, item, isDark, allowOpenAnim: false);
            }
        }
    }

    private void OnLgLeaderboardRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is LeaderboardRowItem item)
        {
            bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
            ApplyLgRowVisuals(root, item, isDark, allowOpenAnim: true);
        }
    }

    private void OnLgLeaderboardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.ItemContainer?.ContentTemplateRoot is FrameworkElement recycledRoot &&
                recycledRoot.FindName("LgRowBarFill") is UIElement recycledBar)
            {
                UiMotion.StopAnimation(recycledBar, "Transform.ScaleX");
            }

            return;
        }

        if (args.Item is LeaderboardRowItem item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
            ApplyLgRowVisuals(root, item, isDark, allowOpenAnim: true);
        }
    }

    private void ApplyLgRowVisuals(FrameworkElement root, LeaderboardRowItem item, bool isDark, bool allowOpenAnim)
    {
        EnsureLgBrushes(isDark);

        if (root.FindName("LgRowNameText") is TextBlock nameText) nameText.Foreground = _lgPrimaryInk;
        if (root.FindName("LgRowCountText") is TextBlock countText) countText.Foreground = _lgPrimaryInk;
        if (root.FindName("LgRowPlainRank") is TextBlock plainRank) plainRank.Foreground = _lgSecondaryInk;
        if (root.FindName("LgRowExcludedPill") is Border pill &&
            root.FindName("LgRowExcludedText") is TextBlock pillText)
        {
            pill.Background = _lgExcludedBgBrush;
            pillText.Foreground = _lgDestructiveInk;
        }

        if (root.FindName("LgRowBarTrack") is Border track) track.Background = _lgTrackBrush;

        if (root.FindName("LgRowBarFill") is Border fill)
        {
            fill.Background = _lgAccentInk;
            if (allowOpenAnim)
            {
                ApplyStaggeredScaleBarVisual(fill, item);
            }
        }
    }

    private void ApplyMd3Brushes()
    {
        if (!_md3Realized)
        {
            return;
        }

        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);
        Md3ThemeBrushes brushes = app.CreateMd3Brushes(isDark);
        _md3Brushes = brushes;

        Md3RootContainer.Background = brushes.SurfaceLow;
        if (IsMaterial3Style)
        {
            RootGrid.Background = brushes.SurfaceLow;
        }

        Md3HeaderShape.ShapeFill = brushes.TertiaryContainer;
        Md3HeaderIcon.Foreground = brushes.OnTertiaryContainer;
        Md3TopTitle.Foreground = brushes.OnSurface;
        Md3SubtitleText.Foreground = brushes.OnSurfaceVariant;
        Md3CloseBtn.ApplyColors(s_transparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3CloseIcon.Foreground = brushes.OnSurfaceVariant;

        Md3KpiCard0.Background = brushes.SurfaceContainer;
        Md3KpiLabel0.Foreground = brushes.OnSurfaceVariant;
        Md3TotalDrawsText.Foreground = brushes.OnSurface;

        Md3KpiCard1.Background = brushes.PrimaryContainer;
        Md3KpiLabel1.Foreground = brushes.OnPrimaryContainer;
        Md3CoveredCountText.Foreground = brushes.OnPrimaryContainer;

        Md3KpiCard2.Background = brushes.SurfaceContainer;
        Md3KpiLabel2.Foreground = brushes.OnSurfaceVariant;
        Md3CoverageRateText.Foreground = brushes.OnSurface;

        Md3ListCard.Background = brushes.SurfaceContainer;
        Md3EmptyShape.ShapeFill = brushes.SurfaceHighest;
        Md3EmptyIcon.Foreground = brushes.OnSurfaceVariant;
        Md3EmptyText.Foreground = brushes.OnSurfaceVariant;

        Md3ResetBtn.ApplyColors(brushes.SecondaryContainer, brushes.OnSecondaryContainer, brushes.SubtleHover);
        Md3ResetBtnText.Foreground = brushes.OnSecondaryContainer;
        Md3DoneBtn.ApplyColors(brushes.Primary, brushes.OnPrimary, brushes.SubtleHover);
        Md3DoneBtnText.Foreground = brushes.OnPrimary;

        foreach (LeaderboardRowItem item in _rows)
        {
            if (Md3LeaderboardListView.ContainerFromItem(item) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root)
            {
                ApplyMd3RowBrushes(root, item, allowOpenAnim: false);
            }
        }
    }

    private void SetAllMd3WaveBarsActive(bool active)
    {
        if (!_md3Realized)
        {
            return;
        }

        foreach (LeaderboardRowItem item in _rows)
        {
            if (Md3LeaderboardListView.ContainerFromItem(item) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root &&
                root.FindName("Md3RowWaveBar") is Md3WavyLinearProgressBar waveBar)
            {
                waveBar.SetAnimationActive(active);
            }
        }
    }

    private void OnMd3LeaderboardRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is LeaderboardRowItem item)
        {
            ApplyMd3RowBrushes(root, item, allowOpenAnim: true);
        }
    }

    private void OnMd3LeaderboardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.ItemContainer?.ContentTemplateRoot is FrameworkElement recycledRoot &&
                recycledRoot.FindName("Md3RowWaveBar") is Md3WavyLinearProgressBar recycledBar)
            {
                recycledBar.SetAnimationActive(false);
            }

            return;
        }

        if (args.Item is LeaderboardRowItem item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            ApplyMd3RowBrushes(root, item, allowOpenAnim: true);
        }
    }

    private void ApplyMd3RowBrushes(FrameworkElement root, LeaderboardRowItem item, bool allowOpenAnim)
    {
        if (_md3Brushes is null)
        {
            return;
        }

        if (root.FindName("Md3RowRankBadge") is Border rankBadge &&
            root.FindName("Md3RowRankText") is TextBlock rankText)
        {
            bool isTop = item.DrawCount > 0 && item.Rank is >= 1 and <= 3;
            if (isTop && item.Rank == 1)
            {
                rankBadge.Background = _md3Brushes.Primary;
                rankText.Foreground = _md3Brushes.OnPrimary;
            }
            else if (isTop)
            {
                rankBadge.Background = _md3Brushes.TertiaryContainer;
                rankText.Foreground = _md3Brushes.OnTertiaryContainer;
            }
            else
            {
                rankBadge.Background = _md3Brushes.SurfaceHighest;
                rankText.Foreground = _md3Brushes.OnSurfaceVariant;
            }
        }

        if (root.FindName("Md3RowNameText") is TextBlock nameText) nameText.Foreground = _md3Brushes.OnSurface;
        if (root.FindName("Md3RowExcludedPill") is Border pill &&
            root.FindName("Md3RowExcludedText") is TextBlock pillText)
        {
            pill.Background = _md3Brushes.ErrorContainer;
            pillText.Foreground = _md3Brushes.OnErrorContainer;
        }

        if (root.FindName("Md3RowWaveBar") is Md3WavyLinearProgressBar waveBar)
        {
            waveBar.ApplyTheme(_md3Brushes);
            waveBar.SetAnimationActive(IsMaterial3Style && !_closed);
            if (allowOpenAnim &&
                _animateBarsOnOpen &&
                UiMotion.IsEnabled &&
                item.DrawCount > 0 &&
                _animatedOpenRows.Add(item.Name))
            {
                int delayMs = Math.Min(
                    _openBarAnimIndex * UiMotion.LeaderboardBarStaggerStepMs,
                    UiMotion.LeaderboardBarMaxStaggerMs);
                _openBarAnimIndex++;
                waveBar.PlayGrowIn(item.BarRatio, delayMs, UiMotion.LeaderboardBarDurationMs);
            }
        }

        if (root.FindName("Md3RowCountText") is TextBlock countText) countText.Foreground = _md3Brushes.OnSurface;
    }

    private void OnRootGridLoaded(object sender, RoutedEventArgs e)
    {
        _isRootLoaded = true;
        if (_closed)
        {
            return;
        }

        if (IsLiquidGlassStyle && _lgRealized)
        {
            LgSheetBackdrop.RefreshSurface();
        }

        WindowMotionHelper.PlayWindowEntrance(RootGrid, _activeStyle);

        if (_pendingOpenKpiRoll)
        {
            _pendingOpenKpiRoll = false;
            SetActiveKpiValues(_targetTotalDraws, _targetCoveredStudents, _targetTotalStudents, _targetCoveragePct, animate: true);
        }
    }

    private void BindData(IEnumerable<LeaderboardItem> items, int totalDraws, bool animateOpen)
    {
        LeaderboardItem[] snapshot = (items ?? [])
            .Where(i => i is not null && !string.IsNullOrWhiteSpace(i.Name))
            .ToArray();

        int maxCount = snapshot.Length > 0 ? snapshot.Max(i => i.DrawCount) : 0;
        int effectiveTotalDraws = Math.Max(totalDraws, snapshot.Sum(i => i.DrawCount));

        _animateBarsOnOpen = animateOpen && UiMotion.IsEnabled && effectiveTotalDraws > 0;
        _animatedOpenRows.Clear();
        _openBarAnimIndex = 0;

        _rows.Clear();
        foreach (LeaderboardItem item in snapshot)
        {
            _rows.Add(new LeaderboardRowItem(item, maxCount));
        }

        int totalStudents = snapshot.Length;
        int coveredStudents = snapshot.Count(i => i.DrawCount > 0);
        int coveragePct = totalStudents > 0
            ? (int)Math.Round(coveredStudents * 100.0 / totalStudents)
            : 0;

        _targetTotalDraws = effectiveTotalDraws;
        _targetCoveredStudents = coveredStudents;
        _targetTotalStudents = totalStudents;
        _targetCoveragePct = coveragePct;

        SyncHeaderKpiAndEmptyState(animateKpi: animateOpen && UiMotion.IsEnabled && effectiveTotalDraws > 0);
    }

    private void SyncHeaderKpiAndEmptyState(bool animateKpi)
    {
        string subtitle = $"累计 {_targetTotalDraws} 次";
        if (_winUiRealized) AppTitleBar.Subtitle = subtitle;
        if (_md3Realized) Md3SubtitleText.Text = subtitle;
        if (_lgRealized) LgSubtitleText.Text = subtitle;

        if (animateKpi)
        {
            SetActiveKpiValues(0, 0, _targetTotalStudents, 0, animate: false);
            if (_isRootLoaded)
            {
                _pendingOpenKpiRoll = false;
                SetActiveKpiValues(_targetTotalDraws, _targetCoveredStudents, _targetTotalStudents, _targetCoveragePct, animate: true);
            }
            else
            {
                _pendingOpenKpiRoll = true;
            }
        }
        else
        {
            _pendingOpenKpiRoll = false;
            SetActiveKpiValues(_targetTotalDraws, _targetCoveredStudents, _targetTotalStudents, _targetCoveragePct, animate: false);
        }

        bool isEmpty = _rows.Count == 0;
        if (_winUiRealized)
        {
            bool wasEmpty = EmptyStatePanel.Visibility == Visibility.Visible;
            EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            if (isEmpty)
            {
                UpdateEmptyIllustrationIfVisible();
                if (!wasEmpty) UiMotion.AnimateOpacity(EmptyStatePanel, 1.0, UiMotion.EmptyStateFadeDurationMs, from: 0.0);
                else EmptyStatePanel.Opacity = 1.0;
            }
            else
            {
                UiMotion.StopAnimation(EmptyStatePanel, "Opacity");
                EmptyStatePanel.Opacity = 0.0;
            }
        }

        if (_md3Realized)
        {
            bool wasEmpty = Md3EmptyStatePanel.Visibility == Visibility.Visible;
            Md3EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            if (isEmpty && !wasEmpty)
            {
                UiMotion.AnimateOpacity(Md3EmptyStatePanel, 1.0, UiMotion.EmptyStateFadeDurationMs, from: 0.0);
            }
        }

        if (_lgRealized)
        {
            bool wasEmpty = LgEmptyStatePanel.Visibility == Visibility.Visible;
            LgEmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            if (isEmpty && !wasEmpty)
            {
                UiMotion.AnimateOpacity(LgEmptyStatePanel, 1.0, UiMotion.EmptyStateFadeDurationMs, from: 0.0);
            }
        }

        bool canReset = _onResetRequested is not null && _targetTotalDraws > 0;
        if (_winUiRealized) ResetButton.IsEnabled = canReset;
        if (_md3Realized) Md3ResetBtn.IsEnabled = canReset;
        if (_lgRealized)
        {
            LgResetBtn.Opacity = canReset ? 1.0 : 0.45;
            LgResetBtn.IsHitTestVisible = canReset;
        }
    }

    private void SetActiveKpiValues(int draws, int covered, int totalStudents, int pct, bool animate)
    {
        string coveredSuffix = $"/{totalStudents}";
        if (_winUiRealized)
        {
            if (animate)
            {
                TotalDrawsText.SetValue(draws);
                CoveredCountText.SetValue(covered, coveredSuffix);
                CoverageRateText.SetValue(pct, "%");
            }
            else
            {
                TotalDrawsText.SnapToValue(draws);
                CoveredCountText.SnapToValue(covered, coveredSuffix);
                CoverageRateText.SnapToValue(pct, "%");
            }
        }

        if (_md3Realized)
        {
            if (animate)
            {
                Md3TotalDrawsText.SetValue(draws);
                Md3CoveredCountText.SetValue(covered, coveredSuffix);
                Md3CoverageRateText.SetValue(pct, "%");
            }
            else
            {
                Md3TotalDrawsText.SnapToValue(draws);
                Md3CoveredCountText.SnapToValue(covered, coveredSuffix);
                Md3CoverageRateText.SnapToValue(pct, "%");
            }
        }

        if (_lgRealized)
        {
            if (animate)
            {
                LgTotalDrawsText.SetValue(draws);
                LgCoveredCountText.SetValue(covered, coveredSuffix);
                LgCoverageRateText.SetValue(pct, "%");
            }
            else
            {
                LgTotalDrawsText.SnapToValue(draws);
                LgCoveredCountText.SnapToValue(covered, coveredSuffix);
                LgCoverageRateText.SnapToValue(pct, "%");
            }
        }
    }

    private void OnLeaderboardRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is LeaderboardRowItem item &&
            root.FindName("CountBarFill") is UIElement bar)
        {
            ApplyStaggeredScaleBarVisual(bar, item);
        }
    }

    private void OnLeaderboardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.ItemContainer?.ContentTemplateRoot is FrameworkElement recycledRoot &&
                recycledRoot.FindName("CountBarFill") is UIElement recycledBar)
            {
                UiMotion.StopAnimation(recycledBar, "Transform.ScaleX");
            }

            return;
        }

        if (args.Item is LeaderboardRowItem item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root &&
            root.FindName("CountBarFill") is UIElement bar)
        {
            ApplyStaggeredScaleBarVisual(bar, item);
        }
    }

    private void ApplyStaggeredScaleBarVisual(UIElement bar, LeaderboardRowItem item)
    {
        CompositeTransform transform = UiMotion.EnsureCompositeTransform(bar);
        if (_animateBarsOnOpen &&
            UiMotion.IsEnabled &&
            item.DrawCount > 0 &&
            _animatedOpenRows.Add(item.Name))
        {
            int delayMs = Math.Min(
                _openBarAnimIndex * UiMotion.LeaderboardBarStaggerStepMs,
                UiMotion.LeaderboardBarMaxStaggerMs);
            _openBarAnimIndex++;
            UiMotion.AnimateTransformProperty(
                bar,
                transform,
                "ScaleX",
                to: 1.0,
                durationMs: UiMotion.LeaderboardBarDurationMs,
                from: 0.0,
                delayMs: delayMs);
        }
        else
        {
            UiMotion.StopAnimation(bar, "Transform.ScaleX");
            transform.ScaleX = 1.0;
        }
    }

    private void UpdateEmptyIllustrationIfVisible()
    {
        if (!_winUiRealized || EmptyStatePanel.Visibility != Visibility.Visible)
        {
            return;
        }

        try
        {
            bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
            string fileName = isDark ? "empty_roster_dark.png" : "empty_roster_light.png";
            string fullPath = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
            if (File.Exists(fullPath))
            {
                EmptyStateImage.Source = new BitmapImage(new Uri(fullPath));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("LeaderboardWindow.Illustration", "Failed to load empty-state illustration.", ex);
        }
    }

    private async void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (_closed || _isResetDialogOpen || _onResetRequested is null || RootGrid.XamlRoot is null)
        {
            return;
        }

        _isResetDialogOpen = true;
        if (IsLiquidGlassStyle)
        {
            TransparentWindowHelper.PushClickThroughBlock(_hostWindow);
        }

        try
        {
            RollCallDialogResult result = await RollCallDialogWindow.ShowStyledAsync(_hostWindow, RootGrid, new RollCallDialogRequest
            {
                Title = "清空点名记录",
                IconGlyph = "\uE74D",
                Message = "确定清空所有学生的点名次数记录吗？此操作无法撤销。",
                PrimaryButtonText = "清空",
                CloseButtonText = "取消",
                IsPrimaryDestructive = true,
                WidthDip = 388,
                HeightDip = 204
            });

            if (!_closed && result.Outcome == RollCallDialogOutcome.Primary)
            {
                (LeaderboardItem[] refreshedItems, int refreshedTotal) = _onResetRequested();
                if (UiMotion.IsEnabled)
                {
                    _animateBarsOnOpen = false;
                    if (_winUiRealized) { ResetButton.IsEnabled = false; AppTitleBar.Subtitle = "累计 0 次"; }
                    if (_md3Realized) { Md3ResetBtn.IsEnabled = false; Md3SubtitleText.Text = "累计 0 次"; }
                    if (_lgRealized)
                    {
                        LgResetBtn.Opacity = 0.45;
                        LgResetBtn.IsHitTestVisible = false;
                        LgSubtitleText.Text = "累计 0 次";
                    }

                    int totalStudents = refreshedItems.Length;
                    SetActiveKpiValues(0, 0, totalStudents, 0, animate: true);

                    // Retract bars smoothly across ALL THREE styles!
                    if (_activeStyle == AppUiStyle.WinUI && _winUiRealized)
                    {
                        AnimateListBarsRetract(LeaderboardListView, "CountBarFill");
                    }
                    else if (_activeStyle == AppUiStyle.Material3 && _md3Realized)
                    {
                        foreach (LeaderboardRowItem row in _rows)
                        {
                            if (row.DrawCount > 0 &&
                                Md3LeaderboardListView.ContainerFromItem(row) is ListViewItem container &&
                                container.ContentTemplateRoot is FrameworkElement root &&
                                root.FindName("Md3RowWaveBar") is Md3WavyLinearProgressBar waveBar)
                            {
                                waveBar.PlayRetractToZero(UiMotion.LeaderboardBarRetractDurationMs);
                            }
                        }
                    }
                    else if (_activeStyle == AppUiStyle.LiquidGlass && _lgRealized)
                    {
                        AnimateListBarsRetract(LgLeaderboardListView, "LgRowBarFill");
                    }

                    await Task.Delay(UiMotion.LeaderboardBarRetractDurationMs);
                    if (_closed)
                    {
                        return;
                    }
                }

                BindData(refreshedItems, refreshedTotal, animateOpen: false);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("LeaderboardWindow.Reset", "Failed to reset draw records.", ex);
        }
        finally
        {
            if (IsLiquidGlassStyle)
            {
                TransparentWindowHelper.PopClickThroughBlock(_hostWindow);
            }

            _isResetDialogOpen = false;
        }
    }

    private void AnimateListBarsRetract(ListView listView, string barElementName)
    {
        foreach (LeaderboardRowItem row in _rows)
        {
            if (row.DrawCount > 0 &&
                listView.ContainerFromItem(row) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root &&
                root.FindName(barElementName) is UIElement bar)
            {
                CompositeTransform transform = UiMotion.EnsureCompositeTransform(bar);
                UiMotion.AnimateTransformProperty(
                    bar,
                    transform,
                    "ScaleX",
                    to: 0.0,
                    durationMs: UiMotion.LeaderboardBarRetractDurationMs);
            }
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_closed) return;
        if (_winUiRealized) WindowHelper.ApplyTitleBarActivationVisual(AppTitleBar, args);
        if (_md3Realized) Md3TopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.68 : 1.0;
        if (_lgRealized) LgTopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.72 : 1.0;
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        if (_closed) return;
        WindowHelper.ApplyTheme(_hostWindow, RootGrid, theme);
        UpdateEmptyIllustrationIfVisible();
        ApplyActiveStyleBrushes();
        WindowMotionHelper.PlayThemeCrossDissolve(RootGrid);
    }

    private void OnBackdropMaterialChanged(AppBackdropMaterial material)
    {
        if (!_closed)
        {
            WindowHelper.TryApplyBackdropForStyle(_hostWindow, _activeStyle, material, keepActiveWhenUnfocused: false);
        }
    }

    private void OnUiStyleChanged(AppUiStyle style)
    {
        if (_closed || style == _activeStyle) return;
        _ = SwitchStyleWithMotionAsync(style);
    }

    private async Task SwitchStyleWithMotionAsync(AppUiStyle style)
    {
        int version = ++_styleSwitchVersion;
        await WindowMotionHelper.PlayStyleSwitchOutAsync(RootGrid);
        if (_closed || version != _styleSwitchVersion)
        {
            return;
        }

        ApplyStyleChromeAndBrushes(style, animateResize: true);
        if (style == AppUiStyle.LiquidGlass && _lgRealized)
        {
            LgSheetBackdrop.RefreshSurface();
        }

        WindowMotionHelper.PlayStyleSwitchIn(RootGrid, style);
    }

    private void OnMonetSeedChanged(MonetSeedPreset _)
    {
        if (!_closed && IsMaterial3Style)
        {
            ApplyMd3Brushes();
            WindowMotionHelper.PlayThemeCrossDissolve(RootGrid);
        }
    }

    private void OnLiquidGlassRefractionChanged(bool _)
    {
        if (!_closed && IsLiquidGlassStyle)
        {
            ApplyLiquidGlassBrushes();
        }
    }

    private void OnEscapeAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_isResetDialogOpen)
        {
            return;
        }

        args.Handled = true;
        _ = CloseGracefullyAsync();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => _ = CloseGracefullyAsync();

    private async Task CloseGracefullyAsync()
    {
        if (_isClosingAnimated || _closed)
        {
            return;
        }

        _isClosingAnimated = true;
        try
        {
            await WindowMotionHelper.PlayWindowExitAsync(RootGrid, _activeStyle);
        }
        catch
        {
        }

        if (!_closed)
        {
            _hostWindow.Close();
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _boundsAnimator.Dispose();
        SetAllMd3WaveBarsActive(false);
        TransparentWindowHelper.DisableDynamicGapClickThrough(_hostWindow);
        if (_lgRealized)
        {
            LgSheetBackdrop.SetActive(false);
            LgSheetBackdrop.Cleanup();
        }

        var app = (App)Application.Current;
        app.ThemeChanged -= OnAppThemeChanged;
        app.BackdropMaterialChanged -= OnBackdropMaterialChanged;
        app.UiStyleChanged -= OnUiStyleChanged;
        app.MonetSeedChanged -= OnMonetSeedChanged;
        app.LiquidGlassDesktopRefractionChanged -= OnLiquidGlassRefractionChanged;
        _tcs.TrySetResult(true);
        try
        {
            _owner.Activate();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("LeaderboardWindow", "Failed to reactivate owner window on close.", ex);
        }
    }

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => RootGrid;

    internal void EnsureActiveChromeForCapture()
    {
        if (_winUiRealized) AppTitleBar.Opacity = 1.0;
        if (_md3Realized) Md3TopTitle.Opacity = 1.0;
        if (_lgRealized) LgTopTitle.Opacity = 1.0;
    }

    internal void SetLiquidGlassPreviewWallpaper(bool enabled)
    {
        if (_lgRealized)
        {
            LgSheetBackdrop.SetActive(true);
            LgSheetBackdrop.SetPreviewWallpaper(enabled);
            ApplyLiquidGlassBrushes();
        }
    }
#endif
}
