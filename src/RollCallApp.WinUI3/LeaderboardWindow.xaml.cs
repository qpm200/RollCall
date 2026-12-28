using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Models;
using RollCallApp.WinUI3.Motion;
using RollCallCore;

namespace RollCallApp.WinUI3;

public sealed partial class LeaderboardWindow : Window
{
    private const int WindowWidthDip = 460;
    private const int WindowHeightDip = 600;
    private const int MinWindowWidthDip = 380;
    private const int MinWindowHeightDip = 440;

    private readonly Window _owner;
    private readonly Func<(LeaderboardItem[] Items, int TotalDraws)>? _onResetRequested;
    private readonly ObservableCollection<LeaderboardRowItem> _rows = [];
    private readonly HashSet<string> _animatedOpenRows = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource<bool> _tcs = new();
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

    public LeaderboardWindow(
        Window owner,
        IEnumerable<LeaderboardItem> items,
        int totalDraws,
        Func<(LeaderboardItem[] Items, int TotalDraws)>? onResetRequested = null)
    {
        _owner = owner;
        _onResetRequested = onResetRequested;

        InitializeComponent();
        var app = (App)Application.Current;
        WindowHelper.TryApplySystemBackdrop(this, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: false);

        WindowHelper.ConfigureOwnedChildWindow(
            this,
            owner,
            AppTitleBar,
            WindowWidthDip,
            WindowHeightDip,
            resizable: true,
            modal: true,
            tallTitleBar: true,
            minWidthDip: MinWindowWidthDip,
            minHeightDip: MinWindowHeightDip);

        WindowHelper.ApplyTheme(this, RootGrid, app.CurrentTheme);

        LeaderboardListView.ItemsSource = _rows;

        app.ThemeChanged += OnAppThemeChanged;
        app.BackdropMaterialChanged += OnBackdropMaterialChanged;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_closed)
            {
                WindowHelper.ApplyTheme(this, RootGrid, ((App)Application.Current).CurrentTheme);
                UpdateEmptyIllustration();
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

        AppTitleBar.Subtitle = $"累计 {effectiveTotalDraws} 次";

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

        ResetButton.IsEnabled = _onResetRequested is not null && effectiveTotalDraws > 0;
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
                if (UiMotion.IsEnabled)
                {
                    _animateBarsOnOpen = false;
                    ResetButton.IsEnabled = false;
                    AppTitleBar.Subtitle = "累计 0 次";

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
        }
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        if (!_closed)
        {
            WindowHelper.ApplyTheme(this, RootGrid, theme);
            UpdateEmptyIllustration();
        }
    }

    private void OnBackdropMaterialChanged(AppBackdropMaterial material)
    {
        if (!_closed)
        {
            WindowHelper.TryApplySystemBackdrop(this, material, keepActiveWhenUnfocused: false);
        }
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
        var app = (App)Application.Current;
        app.ThemeChanged -= OnAppThemeChanged;
        app.BackdropMaterialChanged -= OnBackdropMaterialChanged;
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

    internal void EnsureActiveChromeForCapture() => AppTitleBar.Opacity = 1.0;
#endif
}
