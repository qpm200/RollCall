using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Models;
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
    private readonly TaskCompletionSource<bool> _tcs = new();
    private bool _closed;
    private bool _isResetDialogOpen;

    public LeaderboardWindow(
        Window owner,
        IEnumerable<LeaderboardItem> items,
        int totalDraws,
        Func<(LeaderboardItem[] Items, int TotalDraws)>? onResetRequested = null)
    {
        _owner = owner;
        _onResetRequested = onResetRequested;

        InitializeComponent();
        WindowHelper.TryApplySystemBackdrop(this);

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

        var app = (App)Application.Current;
        WindowHelper.ApplyTheme(this, RootGrid, app.CurrentTheme);

        LeaderboardListView.ItemsSource = _rows;

        app.ThemeChanged += OnAppThemeChanged;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_closed)
            {
                WindowHelper.ApplyTheme(this, RootGrid, ((App)Application.Current).CurrentTheme);
                UpdateEmptyIllustration();
            }
        };
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;

        BindData(items, totalDraws);
    }

    public Task ShowAndWaitAsync()
    {
        AppWindow.Show();
        Activate();
        return _tcs.Task;
    }

    private void BindData(IEnumerable<LeaderboardItem> items, int totalDraws)
    {
        LeaderboardItem[] snapshot = (items ?? [])
            .Where(i => i is not null && !string.IsNullOrWhiteSpace(i.Name))
            .ToArray();

        int maxCount = snapshot.Length > 0 ? snapshot.Max(i => i.DrawCount) : 0;
        int effectiveTotalDraws = Math.Max(totalDraws, snapshot.Sum(i => i.DrawCount));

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

        AppTitleBar.Subtitle = $"累计 {effectiveTotalDraws} 次";
        TotalDrawsText.Text = effectiveTotalDraws.ToString();
        CoveredCountText.Text = $"{coveredStudents}/{totalStudents}";
        CoverageRateText.Text = $"{coveragePct}%";

        bool isEmpty = _rows.Count == 0;
        EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (isEmpty)
        {
            UpdateEmptyIllustration();
        }

        ResetButton.IsEnabled = _onResetRequested is not null && effectiveTotalDraws > 0;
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
        catch
        {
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
                XamlRoot = RootGrid.XamlRoot
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (!_closed && result == ContentDialogResult.Primary)
            {
                (LeaderboardItem[] refreshedItems, int refreshedTotal) = _onResetRequested();
                BindData(refreshedItems, refreshedTotal);
            }
        }
        catch
        {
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
        ((App)Application.Current).ThemeChanged -= OnAppThemeChanged;
        _tcs.TrySetResult(true);
        try
        {
            _owner.Activate();
        }
        catch
        {
        }
    }

    internal Grid RootElement => RootGrid;

    internal void EnsureActiveChromeForCapture() => AppTitleBar.Opacity = 1.0;
}
