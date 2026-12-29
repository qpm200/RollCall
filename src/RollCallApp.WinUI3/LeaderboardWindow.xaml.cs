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

namespace RollCallApp.WinUI3;

public sealed partial class LeaderboardWindow : Window
{
    private const int MinWindowWidthDip = 380;
    private const int MinWindowHeightDip = 440;
    private static readonly SolidColorBrush s_transparentBrush = new(Colors.Transparent);

    private readonly Window _owner;
    private readonly Func<(LeaderboardItem[] Items, int TotalDraws)>? _onResetRequested;
    private readonly ObservableCollection<LeaderboardRowItem> _rows = [];
    private readonly HashSet<string> _animatedOpenRows = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource<bool> _tcs = new();
    private AppUiStyle _activeStyle = AppUiStyle.WinUI;
    private Md3ThemeBrushes? _md3Brushes;
    private bool _closed;
    private bool _isResetDialogOpen;
    private bool _isRootLoaded;
    private bool _animateBarsOnOpen;
    private int _openBarAnimIndex;
    private bool _pendingOpenKpiRoll;
    private int _targetTotalDraws;
    private int _targetCoveredStudents;
    private int _targetTotalStudents;
    private int _targetCoveragePct;

    private bool IsMaterial3Style => _activeStyle == AppUiStyle.Material3;
    private bool IsLiquidGlassStyle => _activeStyle == AppUiStyle.LiquidGlass;

    public LeaderboardWindow(
        Window owner,
        IEnumerable<LeaderboardItem> items,
        int totalDraws,
        Func<(LeaderboardItem[] Items, int TotalDraws)>? onResetRequested = null)
    {
        _owner = owner;
        _onResetRequested = onResetRequested;

        InitializeComponent();
        TransparentWindowHelper.AttachEmptySpaceDrag(this, Md3TopBar);
        TransparentWindowHelper.AttachEmptySpaceDrag(this, LgTopBar);
        Md3HeaderShape.SetStaticShape(MaterialShapeKind.Cookie7Sided);
        Md3EmptyShape.SetStaticShape(MaterialShapeKind.Cookie7Sided);
        Md3CloseBtn.Click += (_, _) => Close();
        Md3DoneBtn.Click += (_, _) => Close();
        Md3ResetBtn.Click += (_, _) => OnResetClick(Md3ResetBtn, new RoutedEventArgs());

        LgSheetBackdrop.AttachWindow(this);
        LgCloseBtn.Click += (_, _) => Close();
        LgDoneBtn.Click += (_, _) => Close();
        LgResetBtn.Click += (_, _) => OnResetClick(LgResetBtn, new RoutedEventArgs());

        var app = (App)Application.Current;
        _activeStyle = app.CurrentUiStyle;
        WindowSizeDip size = UiStyleWindowMetrics.GetLeaderboardWindowSize(_activeStyle);
        WindowHelper.TryApplyBackdropForStyle(this, _activeStyle, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: false);

        WindowHelper.ConfigureOwnedChildWindow(
            this,
            owner,
            AppTitleBar,
            size.Width,
            size.Height,
            resizable: true,
            modal: true,
            tallTitleBar: true,
            minWidthDip: MinWindowWidthDip,
            minHeightDip: MinWindowHeightDip);

        WindowHelper.ApplyTheme(this, RootGrid, app.CurrentTheme);
        ApplyStyleChromeAndBrushes(_activeStyle);

        LeaderboardListView.ItemsSource = _rows;
        Md3LeaderboardListView.ItemsSource = _rows;
        LgLeaderboardListView.ItemsSource = _rows;

        app.ThemeChanged += OnAppThemeChanged;
        app.BackdropMaterialChanged += OnBackdropMaterialChanged;
        app.UiStyleChanged += OnUiStyleChanged;
        app.MonetSeedChanged += OnMonetSeedChanged;
        app.LiquidGlassDesktopRefractionChanged += OnLiquidGlassRefractionChanged;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_closed)
            {
                WindowHelper.ApplyTheme(this, RootGrid, ((App)Application.Current).CurrentTheme);
                UpdateEmptyIllustration();
                ApplyMd3Brushes();
                ApplyLiquidGlassBrushes();
            }
        };
        RootGrid.Loaded += OnRootGridLoaded;
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;

        BindData(items, totalDraws, animateOpen: UiMotion.IsEnabled);
    }

    public Task ShowAndWaitAsync()
    {
        AppWindow.Show();
        Activate();
        return _tcs.Task;
    }

    private void ApplyStyleChromeAndBrushes(AppUiStyle style)
    {
        _activeStyle = style;
        bool isWinUi = style == AppUiStyle.WinUI;
        bool isMd3 = style == AppUiStyle.Material3;
        bool isLiquid = style == AppUiStyle.LiquidGlass;

        WinUiRootContainer.Visibility = isWinUi ? Visibility.Visible : Visibility.Collapsed;
        Md3RootContainer.Visibility = isMd3 ? Visibility.Visible : Visibility.Collapsed;
        LiquidGlassRootContainer.Visibility = isLiquid ? Visibility.Visible : Visibility.Collapsed;

        var app = (App)Application.Current;
        WindowHelper.ApplyWindowChromeForStyle(this, style, AppTitleBar, resizable: true, minimizable: false, tallTitleBar: true);
        WindowHelper.TryApplyBackdropForStyle(this, style, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: false);
        ApplyMd3Brushes();
        ApplyLiquidGlassBrushes();
    }

    private void ApplyLiquidGlassBrushes()
    {
        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);
        if (IsLiquidGlassStyle)
        {
            RootGrid.Background = s_transparentBrush;
        }

        LgSheetBackdrop.ApplyTheme(isDark, app.CurrentLiquidGlassDesktopRefraction);

        var primaryInk = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(245, 250, 252, 255) : Windows.UI.Color.FromArgb(236, 18, 24, 38));
        var secondaryInk = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(182, 212, 222, 240) : Windows.UI.Color.FromArgb(172, 46, 56, 76));
        var accentInk = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(255, 64, 156, 255) : Windows.UI.Color.FromArgb(255, 0, 118, 255));
        var destructiveInk = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(255, 255, 92, 84) : Windows.UI.Color.FromArgb(255, 226, 48, 38));
        var cardBg = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(62, 22, 26, 42) : Windows.UI.Color.FromArgb(148, 255, 255, 255));
        var cardBorder = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(64, 255, 255, 255) : Windows.UI.Color.FromArgb(46, 20, 30, 50));

        LgTopTitle.Foreground = primaryInk;
        LgSubtitleText.Foreground = secondaryInk;
        LgCloseBtn.ApplyTheme(isDark);
        LgCloseIcon.Foreground = secondaryInk;

        LgKpiCard0.Background = cardBg;
        LgKpiCard0.BorderBrush = cardBorder;
        LgKpiLabel0.Foreground = secondaryInk;
        LgTotalDrawsText.Foreground = primaryInk;

        LgKpiCard1.Background = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(72, 10, 132, 255) : Windows.UI.Color.FromArgb(42, 0, 122, 255));
        LgKpiCard1.BorderBrush = cardBorder;
        LgKpiLabel1.Foreground = accentInk;
        LgCoveredCountText.Foreground = accentInk;

        LgKpiCard2.Background = cardBg;
        LgKpiCard2.BorderBrush = cardBorder;
        LgKpiLabel2.Foreground = secondaryInk;
        LgCoverageRateText.Foreground = primaryInk;

        LgListCard.Background = cardBg;
        LgListCard.BorderBrush = cardBorder;
        LgEmptyText.Foreground = secondaryInk;

        LgResetBtn.ApplyTheme(isDark);
        LgResetBtnText.Foreground = destructiveInk;
        LgDoneBtn.ApplyTheme(isDark);
        LgDoneBtnText.Foreground = accentInk;

        foreach (LeaderboardRowItem item in _rows)
        {
            if (LgLeaderboardListView.ContainerFromItem(item) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root)
            {
                ApplyLgRowBrushes(root, item, isDark);
            }
        }
    }

    private void OnLgLeaderboardRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is LeaderboardRowItem item)
        {
            bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
            ApplyLgRowBrushes(root, item, isDark);
        }
    }

    private void OnLgLeaderboardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue &&
            args.Item is LeaderboardRowItem item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
            ApplyLgRowBrushes(root, item, isDark);
        }
    }

    private static void ApplyLgRowBrushes(FrameworkElement root, LeaderboardRowItem item, bool isDark)
    {
        var primaryInk = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(245, 250, 252, 255) : Windows.UI.Color.FromArgb(236, 18, 24, 38));
        var secondaryInk = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(182, 212, 222, 240) : Windows.UI.Color.FromArgb(172, 46, 56, 76));
        var accentBrush = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(255, 64, 156, 255) : Windows.UI.Color.FromArgb(255, 0, 118, 255));

        if (root.FindName("LgRowNameText") is TextBlock nameText) nameText.Foreground = primaryInk;
        if (root.FindName("LgRowCountText") is TextBlock countText) countText.Foreground = primaryInk;
        if (root.FindName("LgRowPlainRank") is TextBlock plainRank) plainRank.Foreground = secondaryInk;
        if (root.FindName("LgRowBarTrack") is Border track)
        {
            track.Background = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(52, 255, 255, 255) : Windows.UI.Color.FromArgb(34, 24, 36, 58));
        }

        if (root.FindName("LgRowBarFill") is Border fill)
        {
            fill.Background = accentBrush;
        }
    }

    private void ApplyMd3Brushes()
    {
        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);
        Md3ThemeBrushes brushes = app.CreateMd3Brushes(isDark);
        _md3Brushes = brushes;

        Md3RootContainer.Background = brushes.SurfaceLow;
        if (IsMaterial3Style)
        {
            RootGrid.Background = brushes.SurfaceLow;
        }
        else if (IsLiquidGlassStyle)
        {
            RootGrid.Background = s_transparentBrush;
        }
        else
        {
            RootGrid.Background = null;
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
                ApplyMd3RowBrushes(root, item);
            }
        }
    }

    private void OnMd3LeaderboardRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is LeaderboardRowItem item)
        {
            ApplyMd3RowBrushes(root, item);
        }
    }

    private void OnMd3LeaderboardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue &&
            args.Item is LeaderboardRowItem item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            ApplyMd3RowBrushes(root, item);
        }
    }

    private void ApplyMd3RowBrushes(FrameworkElement root, LeaderboardRowItem item)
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

        if (root.FindName("Md3RowNameText") is TextBlock nameText)
        {
            nameText.Foreground = _md3Brushes.OnSurface;
        }

        if (root.FindName("Md3RowExcludedPill") is Border pill &&
            root.FindName("Md3RowExcludedText") is TextBlock pillText)
        {
            pill.Background = _md3Brushes.ErrorContainer;
            pillText.Foreground = _md3Brushes.OnErrorContainer;
        }

        if (root.FindName("Md3RowWaveBar") is Md3WavyLinearProgressBar waveBar)
        {
            waveBar.ApplyTheme(_md3Brushes);
        }

        if (root.FindName("Md3RowCountText") is TextBlock countText)
        {
            countText.Foreground = _md3Brushes.OnSurface;
        }
    }

    private void OnRootGridLoaded(object sender, RoutedEventArgs e)
    {
        _isRootLoaded = true;
        if (_closed || !_pendingOpenKpiRoll)
        {
            return;
        }

        _pendingOpenKpiRoll = false;
        TotalDrawsText.SetValue(_targetTotalDraws);
        CoveredCountText.SetValue(_targetCoveredStudents, $"/{_targetTotalStudents}");
        CoverageRateText.SetValue(_targetCoveragePct, "%");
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

        string subtitle = $"累计 {effectiveTotalDraws} 次";
        AppTitleBar.Subtitle = subtitle;
        Md3SubtitleText.Text = subtitle;
        Md3TotalDrawsText.Text = effectiveTotalDraws.ToString();
        Md3CoveredCountText.Text = $"{coveredStudents}/{totalStudents}";
        Md3CoverageRateText.Text = $"{coveragePct}%";
        LgSubtitleText.Text = subtitle;
        LgTotalDrawsText.Text = effectiveTotalDraws.ToString();
        LgCoveredCountText.Text = $"{coveredStudents}/{totalStudents}";
        LgCoverageRateText.Text = $"{coveragePct}%";

        if (animateOpen && UiMotion.IsEnabled && effectiveTotalDraws > 0)
        {
            TotalDrawsText.SnapToValue(0);
            CoveredCountText.SnapToValue(0, $"/{totalStudents}");
            CoverageRateText.SnapToValue(0, "%");

            if (_isRootLoaded)
            {
                _pendingOpenKpiRoll = false;
                TotalDrawsText.SetValue(effectiveTotalDraws);
                CoveredCountText.SetValue(coveredStudents, $"/{totalStudents}");
                CoverageRateText.SetValue(coveragePct, "%");
            }
            else
            {
                _pendingOpenKpiRoll = true;
            }
        }
        else
        {
            _pendingOpenKpiRoll = false;
            TotalDrawsText.SnapToValue(effectiveTotalDraws);
            CoveredCountText.SnapToValue(coveredStudents, $"/{totalStudents}");
            CoverageRateText.SnapToValue(coveragePct, "%");
        }

        bool wasEmpty = EmptyStatePanel.Visibility == Visibility.Visible;
        bool isEmpty = _rows.Count == 0;
        EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        Md3EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        LgEmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (isEmpty)
        {
            UpdateEmptyIllustration();
            if (!wasEmpty)
            {
                UiMotion.AnimateOpacity(EmptyStatePanel, 1.0, UiMotion.EmptyStateFadeDurationMs, from: 0.0);
            }
            else
            {
                EmptyStatePanel.Opacity = 1.0;
            }
        }
        else
        {
            UiMotion.StopAnimation(EmptyStatePanel, "Opacity");
            EmptyStatePanel.Opacity = 0.0;
        }

        bool canReset = _onResetRequested is not null && effectiveTotalDraws > 0;
        ResetButton.IsEnabled = canReset;
        Md3ResetBtn.IsEnabled = canReset;
        LgResetBtn.Opacity = canReset ? 1.0 : 0.45;
        LgResetBtn.IsHitTestVisible = canReset;
    }

    private void OnLeaderboardRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is LeaderboardRowItem item)
        {
            ApplyBarVisualForRow(root, item);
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
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            ApplyBarVisualForRow(root, item);
        }
    }

    private void ApplyBarVisualForRow(FrameworkElement root, LeaderboardRowItem item)
    {
        if (root.FindName("CountBarFill") is not UIElement bar)
        {
            return;
        }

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

    private void UpdateEmptyIllustration()
    {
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
        try
        {
            var dialog = new ContentDialog
            {
                Title = "清空点名记录",
                Content = "确定清空所有学生的点名次数记录吗？此操作无法撤销。",
                PrimaryButtonText = "清空",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = RootGrid.ActualTheme,
                XamlRoot = RootGrid.XamlRoot
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (!_closed && result == ContentDialogResult.Primary)
            {
                (LeaderboardItem[] refreshedItems, int refreshedTotal) = _onResetRequested();
                if (UiMotion.IsEnabled && !IsMaterial3Style && !IsLiquidGlassStyle)
                {
                    _animateBarsOnOpen = false;
                    ResetButton.IsEnabled = false;
                    Md3ResetBtn.IsEnabled = false;
                    AppTitleBar.Subtitle = "累计 0 次";
                    Md3SubtitleText.Text = "累计 0 次";

                    int totalStudents = refreshedItems.Length;
                    TotalDrawsText.SetValue(0);
                    CoveredCountText.SetValue(0, $"/{totalStudents}");
                    CoverageRateText.SetValue(0, "%");

                    foreach (LeaderboardRowItem row in _rows)
                    {
                        if (row.DrawCount > 0 &&
                            LeaderboardListView.ContainerFromItem(row) is ListViewItem container &&
                            container.ContentTemplateRoot is FrameworkElement root &&
                            root.FindName("CountBarFill") is UIElement bar)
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
            _isResetDialogOpen = false;
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (!_closed)
        {
            WindowHelper.ApplyTitleBarActivationVisual(AppTitleBar, args);
            Md3TopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.68 : 1.0;
            LgTopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.72 : 1.0;
        }
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        if (!_closed)
        {
            WindowHelper.ApplyTheme(this, RootGrid, theme);
            UpdateEmptyIllustration();
            ApplyMd3Brushes();
            ApplyLiquidGlassBrushes();
        }
    }

    private void OnBackdropMaterialChanged(AppBackdropMaterial material)
    {
        if (!_closed)
        {
            WindowHelper.TryApplyBackdropForStyle(this, _activeStyle, material, keepActiveWhenUnfocused: false);
        }
    }

    private void OnUiStyleChanged(AppUiStyle style)
    {
        if (!_closed) ApplyStyleChromeAndBrushes(style);
    }

    private void OnMonetSeedChanged(MonetSeedPreset _)
    {
        if (!_closed) ApplyMd3Brushes();
    }

    private void OnLiquidGlassRefractionChanged(bool _)
    {
        if (!_closed) ApplyLiquidGlassBrushes();
    }

    private void OnEscapeAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_isResetDialogOpen)
        {
            return;
        }

        args.Handled = true;
        Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        LgSheetBackdrop.Cleanup();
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
            Helpers.AppLogger.Warn("LeaderboardWindow", "Failed to reactivate owner window on close.", ex);
        }
    }

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => RootGrid;

    internal void EnsureActiveChromeForCapture()
    {
        AppTitleBar.Opacity = 1.0;
        Md3TopTitle.Opacity = 1.0;
        LgTopTitle.Opacity = 1.0;
    }

    internal void SetLiquidGlassPreviewWallpaper(bool enabled)
    {
        LgSheetBackdrop.SetPreviewWallpaper(enabled);
        ApplyLiquidGlassBrushes();
    }
#endif
}
