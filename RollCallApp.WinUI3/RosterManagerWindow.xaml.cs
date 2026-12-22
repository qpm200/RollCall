using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Models;
using RollCallCore;

namespace RollCallApp.WinUI3;

public sealed partial class RosterManagerWindow : Window
{
    private const int WindowWidthDip = 440;
    private const int WindowHeightDip = 590;

    private readonly string _rosterFilePath;
    private readonly List<RosterItemViewModel> _allItems;
    private readonly ObservableCollection<RosterItemViewModel> _visibleItems = [];
    private readonly TaskCompletionSource<RosterEntry[]?> _tcs = new();
    private bool _resultSet;

    public RosterManagerWindow(
        Window owner,
        IEnumerable<RosterEntry> entries,
        string rosterFilePath,
        bool fileExists,
        string? noticeMessage = null)
    {
        _rosterFilePath = rosterFilePath;

        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var app = (App)Application.Current;
        WindowHelper.ConfigureFixedWindow(this, WindowWidthDip, WindowHeightDip, alwaysOnTop: true, owner);
        WindowHelper.ApplyTheme(this, RootGrid, app.CurrentTheme);
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);

        _allItems = entries
            .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Name))
            .Select((e, index) => new RosterItemViewModel(index, e.Name.Trim(), e.IsExcluded, isDark))
            .ToList();

        FileChipText.Text = Path.GetFileName(_rosterFilePath);
        ToolTipService.SetToolTip(FileChipButton, $"点击在文件资源管理器中定位：\n{_rosterFilePath}");

        HintText.Text = fileExists
            ? "点击姓名可划掉/恢复 · 保存后以 # 注释写回原名单文件"
            : "点击姓名可划掉/恢复 · 保存后将生成并写入名单文件";

        if (!string.IsNullOrWhiteSpace(noticeMessage))
        {
            NoticeInfoBar.Message = noticeMessage;
            NoticeInfoBar.IsOpen = true;
        }

        RosterListView.ItemsSource = _visibleItems;

        app.ThemeChanged += OnAppThemeChanged;
        RootGrid.ActualThemeChanged += (_, _) => RefreshThemeBrushes();
        Closed += OnWindowClosed;

        ApplyFilter();
        UpdateStats();
    }

    public Task<RosterEntry[]?> ShowAndWaitAsync()
    {
        Activate();
        return _tcs.Task;
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        WindowHelper.ApplyTheme(this, RootGrid, theme);
        RefreshThemeBrushes();
    }

    private void RefreshThemeBrushes()
    {
        ElementTheme theme = ((App)Application.Current).CurrentTheme;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, theme);
        foreach (RosterItemViewModel item in _allItems)
        {
            item.UpdateTheme(isDark);
        }
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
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
    }

    private void OnRosterItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not RosterItemViewModel item)
        {
            return;
        }

        item.IsExcluded = !item.IsExcluded;
        UpdateStats();

        if (OnlyExcludedToggle.IsChecked == true && !item.IsExcluded)
        {
            _visibleItems.Remove(item);
        }
    }

    private void OnRestoreAllClick(object sender, RoutedEventArgs e)
    {
        foreach (RosterItemViewModel item in _allItems)
        {
            item.IsExcluded = false;
        }

        UpdateStats();
        if (OnlyExcludedToggle.IsChecked == true)
        {
            ApplyFilter();
        }
    }

    private void UpdateStats()
    {
        int total = _allItems.Count;
        int excluded = _allItems.Count(item => item.IsExcluded);
        int active = total - excluded;

        TotalCountText.Text = total.ToString();
        ActiveCountText.Text = active.ToString();
        ExcludedCountText.Text = excluded.ToString();
        RestoreAllButton.IsEnabled = excluded > 0;
    }

    private void OnOpenRosterFileLocationClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(_rosterFilePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_rosterFilePath}\"")
                {
                    UseShellExecute = true
                });
            }
            else
            {
                string? dir = Path.GetDirectoryName(_rosterFilePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"")
                    {
                        UseShellExecute = true
                    });
                }
            }
        }
        catch
        {
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        RosterEntry[] result = _allItems
            .Select(item => new RosterEntry(item.Name, item.IsExcluded))
            .ToArray();
        Complete(result);
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Complete(null);
        Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        ((App)Application.Current).ThemeChanged -= OnAppThemeChanged;
        Complete(null);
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
}
