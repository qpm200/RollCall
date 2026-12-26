using System.Collections.ObjectModel;
using System.Diagnostics;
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

public sealed partial class RosterManagerWindow : Window
{
    private const int WindowWidthDip = 500;
    private const int WindowHeightDip = 640;
    private const int MinWindowWidthDip = 460;
    private const int MinWindowHeightDip = 480;

    private readonly Window _owner;
    private readonly string _rosterFilePath;
    private readonly List<RosterItemViewModel> _allItems;
    private readonly ObservableCollection<RosterItemViewModel> _visibleItems = [];
    private readonly TaskCompletionSource<RosterEntry[]?> _tcs = new();
    private bool _resultSet;
    private bool _emptyStateIsSearch;
    private bool _usedExcludeAll;

    public bool UsedExcludeAll => _usedExcludeAll;

    public RosterManagerWindow(
        Window owner,
        IEnumerable<RosterEntry> entries,
        string rosterFilePath,
        bool fileExists,
        string? noticeMessage = null)
    {
        _owner = owner;
        _rosterFilePath = rosterFilePath;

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

        _allItems = entries
            .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Name))
            .Select((e, index) => new RosterItemViewModel(index, e.Name.Trim(), e.IsExcluded))
            .ToList();

        AppTitleBar.Subtitle = Path.GetFileName(_rosterFilePath);
        ToolTipService.SetToolTip(OpenFolderButton, $"在文件资源管理器中定位：\n{_rosterFilePath}");

        HintText.Text = fileExists
            ? "点击学生行即可划掉/恢复 · 保存后以 # 注释写回原名单文件"
            : "点击学生行即可划掉/恢复 · 保存后将生成并写入名单文件";

        if (!string.IsNullOrWhiteSpace(noticeMessage))
        {
            NoticeInfoBar.Message = noticeMessage;
            NoticeInfoBar.IsOpen = true;
        }

        RosterListView.ItemsSource = _visibleItems;

        app.ThemeChanged += OnAppThemeChanged;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_resultSet)
            {
                WindowHelper.ApplyTheme(this, RootGrid, ((App)Application.Current).CurrentTheme);
                UpdateEmptyIllustration();
            }
        };
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;

        ApplyFilter();
        UpdateStats(animate: false);
    }

    public Task<RosterEntry[]?> ShowAndWaitAsync()
    {
        AppWindow.Show();
        Activate();
        return _tcs.Task;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        WindowHelper.ApplyTitleBarActivationVisual(AppTitleBar, args);
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        WindowHelper.ApplyTheme(this, RootGrid, theme);
        UpdateEmptyIllustration();
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        ApplyFilter();
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        ApplyFilter();
    }

    private void OnClearFilterClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        OnlyExcludedToggle.IsChecked = false;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string keyword = SearchBox.Text.Trim();
        bool onlyExcluded = OnlyExcludedToggle.IsChecked == true;

        _visibleItems.Clear();
        foreach (RosterItemViewModel item in _allItems)
        {
            if (onlyExcluded && !item.IsExcluded)
            {
                continue;
            }

            if (keyword.Length > 0 &&
                !item.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) &&
                !item.DisplayIndex.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            _visibleItems.Add(item);
        }

        UpdateEmptyState(keyword, onlyExcluded);
    }

    private void UpdateEmptyState(string keyword, bool onlyExcluded)
    {
        bool wasVisible = EmptyStatePanel.Visibility == Visibility.Visible;
        bool isEmpty = _visibleItems.Count == 0;
        EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (!isEmpty)
        {
            UiMotion.StopAnimation(EmptyStatePanel, "Opacity");
            EmptyStatePanel.Opacity = 0.0;
            return;
        }

        _emptyStateIsSearch = keyword.Length > 0;
        ClearFilterButton.Visibility = (keyword.Length > 0 || onlyExcluded)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (onlyExcluded && keyword.Length == 0)
        {
            EmptyStateText.Text = "当前没有已划掉的学生";
        }
        else if (keyword.Length > 0)
        {
            EmptyStateText.Text = $"没有找到匹配“{keyword}”的学生";
        }
        else
        {
            EmptyStateText.Text = "名册为空";
        }

        UpdateEmptyIllustration();

        if (!wasVisible)
        {
            UiMotion.AnimateOpacity(EmptyStatePanel, 1.0, UiMotion.EmptyStateFadeDurationMs, from: 0.0);
        }
        else
        {
            EmptyStatePanel.Opacity = 1.0;
        }
    }

    private void UpdateEmptyIllustration()
    {
        try
        {
            bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
            string fileName = (_emptyStateIsSearch, isDark) switch
            {
                (true, true) => "empty_search_dark.png",
                (true, false) => "empty_search_light.png",
                (false, true) => "empty_roster_dark.png",
                (false, false) => "empty_roster_light.png"
            };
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

    private void OnRosterRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is RosterItemViewModel item)
        {
            ApplyRowVisualState(root, item.IsExcluded, animate: false);
        }
    }

    private void OnRosterContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.ItemContainer?.ContentTemplateRoot is FrameworkElement recycledRoot)
            {
                StopRowAnimations(recycledRoot);
            }

            return;
        }

        if (args.Item is RosterItemViewModel item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            ApplyRowVisualState(root, item.IsExcluded, animate: false);
        }
    }

    private void OnRosterItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not RosterItemViewModel item)
        {
            return;
        }

        item.IsExcluded = !item.IsExcluded;
        if (RosterListView.ContainerFromItem(item) is ListViewItem container &&
            container.ContentTemplateRoot is FrameworkElement root)
        {
            ApplyRowVisualState(root, item.IsExcluded, animate: true);
        }

        UpdateStats(animate: true);

        if (OnlyExcludedToggle.IsChecked == true && !item.IsExcluded)
        {
            _visibleItems.Remove(item);
            UpdateEmptyState(SearchBox.Text.Trim(), onlyExcluded: true);
        }
    }

    private void OnRestoreAllClick(object sender, RoutedEventArgs e)
    {
        foreach (RosterItemViewModel item in _allItems)
        {
            item.IsExcluded = false;
        }

        _usedExcludeAll = false;
        UpdateStats(animate: true);
        if (OnlyExcludedToggle.IsChecked == true)
        {
            ApplyFilter();
        }
        else
        {
            AnimateAllRealizedRows();
        }
    }

    private void OnExcludeAllClick(object sender, RoutedEventArgs e)
    {
        foreach (RosterItemViewModel item in _allItems)
        {
            item.IsExcluded = true;
        }

        _usedExcludeAll = true;
        UpdateStats(animate: true);
        if (OnlyExcludedToggle.IsChecked == true)
        {
            ApplyFilter();
        }
        else
        {
            AnimateAllRealizedRows();
        }
    }

    private void AnimateAllRealizedRows()
    {
        foreach (RosterItemViewModel item in _visibleItems)
        {
            if (RosterListView.ContainerFromItem(item) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root)
            {
                ApplyRowVisualState(root, item.IsExcluded, animate: true);
            }
        }
    }

    private static void StopRowAnimations(FrameworkElement root)
    {
        if (root.FindName("ExcludedTintBorder") is UIElement tint) UiMotion.StopAnimation(tint, "Opacity");
        if (root.FindName("RowIndexText") is UIElement idx) UiMotion.StopAnimation(idx, "Opacity");
        if (root.FindName("RowNameText") is UIElement name) UiMotion.StopAnimation(name, "Opacity");
        if (root.FindName("RowStrikeLine") is UIElement strike)
        {
            UiMotion.StopAnimation(strike, "Opacity");
            UiMotion.StopAnimation(strike, "Transform.ScaleX");
        }

        if (root.FindName("ExcludedPill") is UIElement pill)
        {
            UiMotion.StopAnimation(pill, "Opacity");
            UiMotion.StopAnimation(pill, "Transform.TranslateX");
        }
    }

    private static void ApplyRowVisualState(FrameworkElement root, bool isExcluded, bool animate)
    {
        double tintOpacity = isExcluded ? 1.0 : 0.0;
        double textOpacity = isExcluded ? 0.55 : 1.0;
        double strikeOpacity = isExcluded ? 1.0 : 0.0;
        double strikeScaleX = isExcluded ? 1.0 : 0.0;
        double pillOpacity = isExcluded ? 1.0 : 0.0;
        double pillTranslateX = isExcluded ? 0.0 : 6.0;

        bool runMotion = animate && UiMotion.IsEnabled;
        int dur = UiMotion.RowTransitionDurationMs;

        if (root.FindName("ExcludedTintBorder") is UIElement tint)
        {
            if (runMotion) UiMotion.AnimateOpacity(tint, tintOpacity, dur);
            else { UiMotion.StopAnimation(tint, "Opacity"); tint.Opacity = tintOpacity; }
        }

        if (root.FindName("RowIndexText") is UIElement idx)
        {
            if (runMotion) UiMotion.AnimateOpacity(idx, textOpacity, dur);
            else { UiMotion.StopAnimation(idx, "Opacity"); idx.Opacity = textOpacity; }
        }

        if (root.FindName("RowNameText") is UIElement name)
        {
            if (runMotion) UiMotion.AnimateOpacity(name, textOpacity, dur);
            else { UiMotion.StopAnimation(name, "Opacity"); name.Opacity = textOpacity; }
        }

        if (root.FindName("RowStrikeLine") is UIElement strike)
        {
            CompositeTransform st = UiMotion.EnsureCompositeTransform(strike);
            if (runMotion)
            {
                UiMotion.AnimateOpacity(strike, strikeOpacity, dur);
                UiMotion.AnimateTransformProperty(strike, st, "ScaleX", strikeScaleX, dur);
            }
            else
            {
                UiMotion.StopAnimation(strike, "Opacity");
                UiMotion.StopAnimation(strike, "Transform.ScaleX");
                strike.Opacity = strikeOpacity;
                st.ScaleX = strikeScaleX;
            }
        }

        if (root.FindName("ExcludedPill") is UIElement pill)
        {
            CompositeTransform pt = UiMotion.EnsureCompositeTransform(pill);
            if (runMotion)
            {
                UiMotion.AnimateOpacity(pill, pillOpacity, dur);
                UiMotion.AnimateTransformProperty(pill, pt, "TranslateX", pillTranslateX, dur);
            }
            else
            {
                UiMotion.StopAnimation(pill, "Opacity");
                UiMotion.StopAnimation(pill, "Transform.TranslateX");
                pill.Opacity = pillOpacity;
                pt.TranslateX = pillTranslateX;
            }
        }
    }

    private void UpdateStats(bool animate)
    {
        int total = _allItems.Count;
        int excluded = _allItems.Count(item => item.IsExcluded);
        int active = total - excluded;

        if (animate)
        {
            TotalCountText.SetValue(total);
            ActiveCountText.SetValue(active);
            ExcludedCountText.SetValue(excluded);
        }
        else
        {
            TotalCountText.SnapToValue(total);
            ActiveCountText.SnapToValue(active);
            ExcludedCountText.SnapToValue(excluded);
        }

        RestoreAllButton.IsEnabled = excluded > 0;
        ExcludeAllButton.IsEnabled = active > 0;
    }

    private void OnOpenRosterFileLocationClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string explorerPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe");
            if (!File.Exists(explorerPath))
            {
                return;
            }

            if (File.Exists(_rosterFilePath))
            {
                var psi = new ProcessStartInfo(explorerPath)
                {
                    UseShellExecute = false
                };
                psi.ArgumentList.Add($"/select,{_rosterFilePath}");
                Process.Start(psi);
            }
            else
            {
                string? dir = Path.GetDirectoryName(_rosterFilePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    var psi = new ProcessStartInfo(explorerPath)
                    {
                        UseShellExecute = false
                    };
                    psi.ArgumentList.Add(dir);
                    Process.Start(psi);
                }
            }
        }
        catch
        {
        }
    }

    private void OnFindAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        SearchBox.Focus(FocusState.Programmatic);
        args.Handled = true;
    }

    private void OnSaveAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SaveAndClose();
    }

    private void OnEscapeAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        CancelAndClose();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e) => SaveAndClose();

    private void OnCancelClick(object sender, RoutedEventArgs e) => CancelAndClose();

    private void SaveAndClose()
    {
        RosterEntry[] result = _allItems
            .Select(item => new RosterEntry(item.Name, item.IsExcluded))
            .ToArray();
        Complete(result);
        Close();
    }

    private void CancelAndClose()
    {
        Complete(null);
        Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        ((App)Application.Current).ThemeChanged -= OnAppThemeChanged;
        Complete(null);
        try
        {
            _owner.Activate();
        }
        catch
        {
        }
    }

    private void Complete(RosterEntry[]? result)
    {
        if (_resultSet)
        {
            return;
        }

        _resultSet = true;
        _tcs.TrySetResult(result);
    }

    internal Grid RootElement => RootGrid;

    internal void EnsureActiveChromeForCapture() => AppTitleBar.Opacity = 1.0;

    internal void SetFilterForCapture(string keyword, bool onlyExcluded)
    {
        SearchBox.Text = keyword;
        OnlyExcludedToggle.IsChecked = onlyExcluded;
        ApplyFilter();
    }
}
