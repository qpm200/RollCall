using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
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
using RollCallApp.WinUI3.Setup;
using RollCallApp.WinUI3.Styling;
using RollCallCore;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace RollCallApp.WinUI3;

public sealed partial class RosterManagerWindow : Window
{
    private const int MinWindowWidthDip = 460;
    private const int MinWindowHeightDip = 480;
    private static readonly SolidColorBrush s_transparentBrush = new(Colors.Transparent);
    private static readonly char[] AddNameDelimiters = ['\r', '\n', ',', '，', '、', ';', '；'];

    private readonly Window _owner;
    private readonly string _rosterFilePath;
    private readonly List<RosterItemViewModel> _allItems;
    private readonly ObservableCollection<RosterItemViewModel> _visibleItems = [];
    private readonly TaskCompletionSource<RosterEntry[]?> _tcs = new();
    private readonly ConditionalWeakTable<Md3Switch, object> _wiredSwitches = new();
    private readonly ConditionalWeakTable<Md3RippleButton, object> _wiredDeleteButtons = new();
    private AppUiStyle _activeStyle = AppUiStyle.WinUI;
    private Md3ThemeBrushes? _md3Brushes;
    private bool _suppressFilterSync;
    private bool _resultSet;
    private bool _emptyStateIsSearch;
    private bool _usedExcludeAll;
    private bool _importedNewRoster;

    private bool IsMaterial3Style => _activeStyle == AppUiStyle.Material3;

    public bool UsedExcludeAll => _usedExcludeAll;
    public bool ImportedNewRoster => _importedNewRoster;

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
        InitializeMd3Controls();
        InitializeLiquidGlassControls();

        var app = (App)Application.Current;
        _activeStyle = app.CurrentUiStyle;
        WindowSizeDip size = UiStyleWindowMetrics.GetRosterWindowSize(_activeStyle);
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

        _allItems = entries
            .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Name))
            .Select((e, index) => new RosterItemViewModel(index, e.Name.Trim(), e.IsExcluded))
            .ToList();

        string fileName = Path.GetFileName(_rosterFilePath);
        AppTitleBar.Subtitle = fileName;
        Md3SubtitleText.Text = fileName;
        LgSubtitleText.Text = fileName;
        ToolTipService.SetToolTip(OpenFolderButton, $"在文件资源管理器中定位：\n{_rosterFilePath}");
        ToolTipService.SetToolTip(Md3OpenFolderBtn, $"在文件资源管理器中定位：\n{_rosterFilePath}");
        ToolTipService.SetToolTip(LgOpenFolderBtn, $"在文件资源管理器中定位：\n{_rosterFilePath}");

        HintText.Text = fileExists
            ? "点击学生行即可划掉/恢复 · 支持拖入 .txt 名单 · 保存后写回原文件"
            : "点击学生行即可划掉/恢复 · 支持拖入 .txt 名单 · 保存后将生成名单文件";

        if (!string.IsNullOrWhiteSpace(noticeMessage))
        {
            ShowNotice(InfoBarSeverity.Warning, noticeMessage);
        }

        RosterListView.ItemsSource = _visibleItems;
        Md3RosterListView.ItemsSource = _visibleItems;
        LgRosterListView.ItemsSource = _visibleItems;

        app.ThemeChanged += OnAppThemeChanged;
        app.BackdropMaterialChanged += OnBackdropMaterialChanged;
        app.UiStyleChanged += OnUiStyleChanged;
        app.MonetSeedChanged += OnMonetSeedChanged;
        app.LiquidGlassDesktopRefractionChanged += OnLiquidGlassRefractionChanged;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_resultSet)
            {
                WindowHelper.ApplyTheme(this, RootGrid, ((App)Application.Current).CurrentTheme);
                UpdateEmptyIllustration();
                ApplyMd3Brushes();
                ApplyLiquidGlassBrushes();
            }
        };
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;

        ApplyFilter();
        UpdateStats(animate: false);
    }

    private void InitializeMd3Controls()
    {
        TransparentWindowHelper.AttachEmptySpaceDrag(this, Md3TopBar);
        Md3HeaderShape.SetStaticShape(MaterialShapeKind.Clover4Leaf);
        Md3EmptyShape.SetStaticShape(MaterialShapeKind.SoftBurst);

        Md3ImportBtn.Click += (_, _) => OnImportRosterClick(Md3ImportBtn, new RoutedEventArgs());
        Md3OpenFolderBtn.Click += (_, _) => OnOpenRosterFileLocationClick(Md3OpenFolderBtn, new RoutedEventArgs());
        Md3CloseBtn.Click += (_, _) => CancelAndClose();
        Md3CancelBtn.Click += (_, _) => CancelAndClose();
        Md3SaveFabBtn.Click += (_, _) => SaveAndClose();
        Md3AddStudentBtn.Click += (_, _) => AddStudentsFromInput();
        Md3RestoreAllBtn.Click += (_, _) => OnRestoreAllClick(Md3RestoreAllBtn, new RoutedEventArgs());
        Md3ExcludeAllBtn.Click += (_, _) => OnExcludeAllClick(Md3ExcludeAllBtn, new RoutedEventArgs());
        Md3ClearFilterBtn.Click += (_, _) => OnClearFilterClick(Md3ClearFilterBtn, new RoutedEventArgs());

        Md3ChipAll.Click += (_, _) => SetOnlyExcludedFilter(false);
        Md3ChipExcluded.Click += (_, _) => SetOnlyExcludedFilter(true);
    }

    private void ShowNotice(InfoBarSeverity severity, string message)
    {
        NoticeInfoBar.Severity = severity;
        NoticeInfoBar.Message = message;
        NoticeInfoBar.IsOpen = true;

        Md3NoticeText.Text = message;
        Md3NoticeBanner.Visibility = Visibility.Visible;
        LgNoticeText.Text = message;
        LgNoticeBanner.Visibility = Visibility.Visible;
        if (_md3Brushes is not null)
        {
            bool isWarn = severity == InfoBarSeverity.Warning;
            Md3NoticeBanner.Background = isWarn ? _md3Brushes.ErrorContainer : _md3Brushes.TertiaryContainer;
            Md3NoticeText.Foreground = isWarn ? _md3Brushes.OnErrorContainer : _md3Brushes.OnTertiaryContainer;
        }

        ApplyLiquidGlassBrushes();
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

        Md3ImportBtn.ApplyColors(s_transparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3ImportIcon.Foreground = brushes.OnSurfaceVariant;
        Md3OpenFolderBtn.ApplyColors(s_transparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3OpenFolderIcon.Foreground = brushes.OnSurfaceVariant;
        Md3CloseBtn.ApplyColors(s_transparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3CloseIcon.Foreground = brushes.OnSurfaceVariant;

        if (Md3NoticeBanner.Visibility == Visibility.Visible)
        {
            bool isWarn = NoticeInfoBar.Severity == InfoBarSeverity.Warning;
            Md3NoticeBanner.Background = isWarn ? brushes.ErrorContainer : brushes.TertiaryContainer;
            Md3NoticeText.Foreground = isWarn ? brushes.OnErrorContainer : brushes.OnTertiaryContainer;
        }

        Md3KpiCard0.Background = brushes.SurfaceContainer;
        Md3KpiLabel0.Foreground = brushes.OnSurfaceVariant;
        Md3TotalCountText.Foreground = brushes.OnSurface;

        Md3KpiCard1.Background = brushes.PrimaryContainer;
        Md3KpiLabel1.Foreground = brushes.OnPrimaryContainer;
        Md3ActiveCountText.Foreground = brushes.OnPrimaryContainer;

        Md3KpiCard2.Background = brushes.SurfaceContainer;
        Md3KpiLabel2.Foreground = brushes.OnSurfaceVariant;
        Md3ExcludedCountText.Foreground = brushes.Error;

        Md3SearchHost.Background = brushes.SurfaceHighest;
        Md3SearchHost.BorderBrush = Md3SearchBox.FocusState != FocusState.Unfocused ? brushes.Primary : s_transparentBrush;
        Md3SearchIcon.Foreground = brushes.OnSurfaceVariant;
        Md3SearchBox.Foreground = brushes.OnSurface;
        Md3ChipAll.ApplyTheme(brushes);
        Md3ChipExcluded.ApplyTheme(brushes);

        Md3ListCard.Background = brushes.SurfaceContainer;
        Md3AddBar.Background = brushes.SurfaceHigh;
        Md3AddBar.BorderBrush = Md3AddStudentTextBox.FocusState != FocusState.Unfocused ? brushes.Primary : s_transparentBrush;
        Md3AddStudentTextBox.Foreground = brushes.OnSurface;
        Md3AddStudentBtn.ApplyColors(brushes.SecondaryContainer, brushes.OnSecondaryContainer, brushes.SubtleHover);
        Md3AddStudentText.Foreground = brushes.OnSecondaryContainer;

        Md3EmptyShape.ShapeFill = brushes.SurfaceHighest;
        Md3EmptyStateText.Foreground = brushes.OnSurfaceVariant;
        Md3ClearFilterBtn.ApplyColors(brushes.SecondaryContainer, brushes.OnSecondaryContainer, brushes.SubtleHover);
        Md3ClearFilterText.Foreground = brushes.OnSecondaryContainer;

        Md3RestoreAllBtn.ApplyColors(brushes.SecondaryContainer, brushes.OnSecondaryContainer, brushes.SubtleHover);
        Md3RestoreAllText.Foreground = brushes.OnSecondaryContainer;
        Md3ExcludeAllBtn.ApplyColors(brushes.SurfaceHighest, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3ExcludeAllText.Foreground = brushes.OnSurfaceVariant;

        Md3CancelBtn.ApplyColors(brushes.SurfaceHighest, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3CancelText.Foreground = brushes.OnSurfaceVariant;
        Md3SaveFabBtn.ApplyColors(brushes.Primary, brushes.OnPrimary, brushes.SubtleHover);
        Md3SaveFabIcon.Foreground = brushes.OnPrimary;
        Md3SaveFabText.Foreground = brushes.OnPrimary;

        foreach (RosterItemViewModel item in _visibleItems)
        {
            if (Md3RosterListView.ContainerFromItem(item) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root)
            {
                SyncMd3RowVisuals(root, item, animateSwitch: false);
            }
        }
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
        Md3TopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.68 : 1.0;
        LgTopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.72 : 1.0;
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        WindowHelper.ApplyTheme(this, RootGrid, theme);
        UpdateEmptyIllustration();
        ApplyMd3Brushes();
        ApplyLiquidGlassBrushes();
    }

    private void OnBackdropMaterialChanged(AppBackdropMaterial material)
    {
        if (!_resultSet)
        {
            WindowHelper.TryApplyBackdropForStyle(this, _activeStyle, material, keepActiveWhenUnfocused: false);
        }
    }

    private void OnUiStyleChanged(AppUiStyle style)
    {
        if (!_resultSet) ApplyStyleChromeAndBrushes(style);
    }

    private void OnMonetSeedChanged(MonetSeedPreset _)
    {
        if (!_resultSet) ApplyMd3Brushes();
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_suppressFilterSync) return;
        _suppressFilterSync = true;
        Md3SearchBox.Text = sender.Text;
        LgSearchBox.Text = sender.Text;
        _suppressFilterSync = false;
        ApplyFilter();
    }

    private void OnMd3SearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressFilterSync) return;
        _suppressFilterSync = true;
        SearchBox.Text = Md3SearchBox.Text;
        LgSearchBox.Text = Md3SearchBox.Text;
        _suppressFilterSync = false;
        ApplyFilter();
    }

    private void OnMd3SearchGotFocus(object sender, RoutedEventArgs e)
    {
        if (_md3Brushes is not null)
        {
            Md3SearchHost.BorderBrush = _md3Brushes.Primary;
        }
    }

    private void OnMd3SearchLostFocus(object sender, RoutedEventArgs e)
    {
        Md3SearchHost.BorderBrush = s_transparentBrush;
    }

    private void OnMd3AddGotFocus(object sender, RoutedEventArgs e)
    {
        if (_md3Brushes is not null)
        {
            Md3AddBar.BorderBrush = _md3Brushes.Primary;
        }
    }

    private void OnMd3AddLostFocus(object sender, RoutedEventArgs e)
    {
        Md3AddBar.BorderBrush = s_transparentBrush;
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressFilterSync) return;
        bool onlyExcluded = OnlyExcludedToggle.IsChecked == true;
        _suppressFilterSync = true;
        Md3ChipAll.IsSelected = !onlyExcluded;
        Md3ChipExcluded.IsSelected = onlyExcluded;
        LgFilterDock.SelectedIndex = onlyExcluded ? 1 : 0;
        _suppressFilterSync = false;
        ApplyFilter();
    }

    private void SetOnlyExcludedFilter(bool onlyExcluded)
    {
        _suppressFilterSync = true;
        OnlyExcludedToggle.IsChecked = onlyExcluded;
        Md3ChipAll.IsSelected = !onlyExcluded;
        Md3ChipExcluded.IsSelected = onlyExcluded;
        LgFilterDock.SelectedIndex = onlyExcluded ? 1 : 0;
        _suppressFilterSync = false;
        ApplyFilter();
    }

    private void OnClearFilterClick(object sender, RoutedEventArgs e)
    {
        _suppressFilterSync = true;
        SearchBox.Text = string.Empty;
        Md3SearchBox.Text = string.Empty;
        LgSearchBox.Text = string.Empty;
        OnlyExcludedToggle.IsChecked = false;
        Md3ChipAll.IsSelected = true;
        Md3ChipExcluded.IsSelected = false;
        LgFilterDock.SelectedIndex = 0;
        _suppressFilterSync = false;
        ApplyFilter();
    }

    private void OnAddStudentKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            AddStudentsFromInput();
            e.Handled = true;
        }
    }

    private void OnAddStudentClick(object sender, RoutedEventArgs e)
    {
        AddStudentsFromInput();
    }

    private void AddStudentsFromInput()
    {
        TextBox activeBox = IsLiquidGlassStyle ? LgAddStudentTextBox : (IsMaterial3Style ? Md3AddStudentTextBox : AddStudentTextBox);
        string raw = activeBox.Text;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        var existing = new HashSet<string>(_allItems.Select(x => x.Name), StringComparer.Ordinal);
        string[] parts = raw.Split(AddNameDelimiters, StringSplitOptions.RemoveEmptyEntries);
        RosterItemViewModel? lastAdded = null;
        int addedCount = 0;

        foreach (string part in parts)
        {
            string name = part.Trim();
            if (name.Length == 0 || MemoryRollCallService.IsBuiltInExcludedName(name) || !existing.Add(name))
            {
                continue;
            }

            var vm = new RosterItemViewModel(_allItems.Count, name, isExcluded: false);
            _allItems.Add(vm);
            lastAdded = vm;
            addedCount++;
        }

        AddStudentTextBox.Text = string.Empty;
        Md3AddStudentTextBox.Text = string.Empty;
        LgAddStudentTextBox.Text = string.Empty;
        if (addedCount == 0)
        {
            return;
        }

        ApplyFilter();
        UpdateStats(animate: true);

        if (lastAdded is not null && _visibleItems.Contains(lastAdded))
        {
            ListView activeList = IsLiquidGlassStyle ? LgRosterListView : (IsMaterial3Style ? Md3RosterListView : RosterListView);
            activeList.ScrollIntoView(lastAdded);
        }
    }

    private void OnRosterRowPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.FindName("RowDeleteButton") is UIElement deleteBtn)
        {
            if (UiMotion.IsEnabled)
            {
                UiMotion.AnimateOpacity(deleteBtn, 1.0, 120);
            }
            else
            {
                deleteBtn.Opacity = 1.0;
            }
        }
    }

    private void OnRosterRowPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.FindName("RowDeleteButton") is UIElement deleteBtn)
        {
            if (UiMotion.IsEnabled)
            {
                UiMotion.AnimateOpacity(deleteBtn, 0.0, 120);
            }
            else
            {
                deleteBtn.Opacity = 0.0;
            }
        }
    }

    private void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RosterItemViewModel item })
        {
            DeleteRosterItem(item);
        }
    }

    private void DeleteRosterItem(RosterItemViewModel item)
    {
        _allItems.Remove(item);
        _visibleItems.Remove(item);
        ReindexAllItems();
        UpdateStats(animate: true);
        UpdateEmptyState(SearchBox.Text.Trim(), OnlyExcludedToggle.IsChecked == true);
    }

    private void ReindexAllItems()
    {
        for (int i = 0; i < _allItems.Count; i++)
        {
            _allItems[i].SetIndex(i);
        }
    }

    private async void OnImportRosterClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.Desktop,
                ViewMode = PickerViewMode.List
            };
            picker.FileTypeFilter.Add(".txt");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is not null && !_resultSet)
            {
                ImportRosterFromPath(file.Path);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("RosterManagerWindow.Import", "Failed to pick roster file.", ex);
        }
    }

    private void OnRootDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "导入名单 (.txt)";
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
                ShowNotice(InfoBarSeverity.Warning, "请拖入纯文本 .txt 名单文件。");
                return;
            }

            if (!_resultSet)
            {
                ImportRosterFromPath(txtFile.Path);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("RosterManagerWindow.Drop", "Failed to import dropped roster file.", ex);
        }
    }

    private void ImportRosterFromPath(string filePath)
    {
        RosterPreviewResult preview = InstallerEngine.LoadRosterFromLocalFile(filePath);
        if (!preview.Success || preview.Entries.Length == 0)
        {
            ShowNotice(InfoBarSeverity.Warning, $"名单导入失败：{preview.StatusText}");
            return;
        }

        _allItems.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (RosterEntry entry in preview.Entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Name))
            {
                continue;
            }

            string trimmed = entry.Name.Trim();
            if (MemoryRollCallService.IsBuiltInExcludedName(trimmed) || !seen.Add(trimmed))
            {
                continue;
            }

            _allItems.Add(new RosterItemViewModel(_allItems.Count, trimmed, entry.IsExcluded));
        }

        _importedNewRoster = true;
        _usedExcludeAll = false;
        _suppressFilterSync = true;
        SearchBox.Text = string.Empty;
        Md3SearchBox.Text = string.Empty;
        LgSearchBox.Text = string.Empty;
        OnlyExcludedToggle.IsChecked = false;
        Md3ChipAll.IsSelected = true;
        Md3ChipExcluded.IsSelected = false;
        LgFilterDock.SelectedIndex = 0;
        _suppressFilterSync = false;

        ApplyFilter();
        UpdateStats(animate: true);

        ShowNotice(InfoBarSeverity.Informational, $"已载入 {_allItems.Count} 名学生（点击「保存」生效，原名单将自动备份为 .bak）");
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
        Md3EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        LgEmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (!isEmpty)
        {
            UiMotion.StopAnimation(EmptyStatePanel, "Opacity");
            EmptyStatePanel.Opacity = 0.0;
            return;
        }

        _emptyStateIsSearch = keyword.Length > 0;
        Visibility clearVis = (keyword.Length > 0 || onlyExcluded)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ClearFilterButton.Visibility = clearVis;
        Md3ClearFilterBtn.Visibility = clearVis;
        LgClearFilterBtn.Visibility = clearVis;

        string emptyText;
        if (onlyExcluded && keyword.Length == 0)
        {
            emptyText = "当前没有已划掉的学生";
        }
        else if (keyword.Length > 0)
        {
            emptyText = $"没有找到匹配“{keyword}”的学生";
        }
        else
        {
            emptyText = "名册为空";
        }

        EmptyStateText.Text = emptyText;
        Md3EmptyStateText.Text = emptyText;
        LgEmptyStateText.Text = emptyText;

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
        catch (Exception ex)
        {
            AppLogger.Warn("RosterManagerWindow.Illustration", "Failed to load empty-state illustration.", ex);
        }
    }

    private void OnMd3RosterRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is RosterItemViewModel item)
        {
            SyncMd3RowVisuals(root, item, animateSwitch: false);
        }
    }

    private void OnMd3RosterContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue &&
            args.Item is RosterItemViewModel item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            SyncMd3RowVisuals(root, item, animateSwitch: false);
        }
    }

    private void SyncMd3RowVisuals(FrameworkElement root, RosterItemViewModel item, bool animateSwitch)
    {
        if (_md3Brushes is not null)
        {
            if (root.FindName("Md3RowIndexText") is TextBlock idx) idx.Foreground = _md3Brushes.OnSurfaceVariant;
            if (root.FindName("Md3RowNameText") is TextBlock name) name.Foreground = _md3Brushes.OnSurface;
            if (root.FindName("Md3RowExcludedPill") is Border pill &&
                root.FindName("Md3RowExcludedText") is TextBlock pillText)
            {
                pill.Background = _md3Brushes.ErrorContainer;
                pillText.Foreground = _md3Brushes.OnErrorContainer;
            }
        }

        if (root.FindName("Md3RowSwitch") is Md3Switch sw)
        {
            sw.Tag = item;
            if (_md3Brushes is not null)
            {
                sw.ApplyTheme(_md3Brushes);
            }

            sw.SetIsOn(item.IsActive, animate: animateSwitch);

            if (!_wiredSwitches.TryGetValue(sw, out _))
            {
                _wiredSwitches.Add(sw, new object());
                sw.Toggled += isOn =>
                {
                    if (sw.Tag is RosterItemViewModel boundItem)
                    {
                        ApplyMd3ItemExcludedState(boundItem, !isOn);
                    }
                };
            }
        }

        if (root.FindName("Md3RowDeleteBtn") is Md3RippleButton delBtn)
        {
            delBtn.Tag = item;
            if (_md3Brushes is not null)
            {
                delBtn.ApplyColors(s_transparentBrush, _md3Brushes.OnSurfaceVariant, _md3Brushes.SubtleHover);
                if (root.FindName("Md3RowDeleteIcon") is FontIcon icon)
                {
                    icon.Foreground = _md3Brushes.OnSurfaceVariant;
                }
            }

            if (!_wiredDeleteButtons.TryGetValue(delBtn, out _))
            {
                _wiredDeleteButtons.Add(delBtn, new object());
                delBtn.Click += (_, _) =>
                {
                    if (delBtn.Tag is RosterItemViewModel boundItem)
                    {
                        DeleteRosterItem(boundItem);
                    }
                };
            }
        }
    }

    private void OnMd3RosterItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not RosterItemViewModel item)
        {
            return;
        }

        ApplyMd3ItemExcludedState(item, !item.IsExcluded);
        if (Md3RosterListView.ContainerFromItem(item) is ListViewItem container &&
            container.ContentTemplateRoot is FrameworkElement root)
        {
            SyncMd3RowVisuals(root, item, animateSwitch: true);
        }
    }

    private void ApplyMd3ItemExcludedState(RosterItemViewModel item, bool isExcluded)
    {
        if (item.IsExcluded == isExcluded)
        {
            return;
        }

        item.IsExcluded = isExcluded;
        UpdateStats(animate: true);
        if (OnlyExcludedToggle.IsChecked == true && !item.IsExcluded)
        {
            _visibleItems.Remove(item);
            UpdateEmptyState(SearchBox.Text.Trim(), onlyExcluded: true);
        }
    }

    private void OnRosterRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is RosterItemViewModel item)
        {
            ApplyRowVisualState(root, item.IsExcluded, animate: false);
            if (root.FindName("RowDeleteButton") is UIElement deleteBtn)
            {
                deleteBtn.Opacity = 0.0;
            }
        }
    }

    private void OnRosterContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.ItemContainer?.ContentTemplateRoot is FrameworkElement recycledRoot)
            {
                StopRowAnimations(recycledRoot);
                if (recycledRoot.FindName("RowDeleteButton") is UIElement del)
                {
                    UiMotion.StopAnimation(del, "Opacity");
                    del.Opacity = 0.0;
                }
            }

            return;
        }

        if (args.Item is RosterItemViewModel item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            ApplyRowVisualState(root, item.IsExcluded, animate: false);
            if (root.FindName("RowDeleteButton") is UIElement del)
            {
                del.Opacity = 0.0;
            }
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
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
        foreach (RosterItemViewModel item in _visibleItems)
        {
            if (RosterListView.ContainerFromItem(item) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root)
            {
                ApplyRowVisualState(root, item.IsExcluded, animate: true);
            }

            if (Md3RosterListView.ContainerFromItem(item) is ListViewItem md3Container &&
                md3Container.ContentTemplateRoot is FrameworkElement md3Root)
            {
                SyncMd3RowVisuals(md3Root, item, animateSwitch: true);
            }

            if (LgRosterListView.ContainerFromItem(item) is ListViewItem lgContainer &&
                lgContainer.ContentTemplateRoot is FrameworkElement lgRoot)
            {
                SyncLgRowVisuals(lgRoot, item, animateSwitch: true, isDark);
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

        Md3TotalCountText.Text = total.ToString();
        Md3ActiveCountText.Text = active.ToString();
        Md3ExcludedCountText.Text = excluded.ToString();

        LgTotalCountText.Text = total.ToString();
        LgActiveCountText.Text = active.ToString();
        LgExcludedCountText.Text = excluded.ToString();

        RestoreAllButton.IsEnabled = excluded > 0;
        ExcludeAllButton.IsEnabled = active > 0;
        Md3RestoreAllBtn.IsEnabled = excluded > 0;
        Md3ExcludeAllBtn.IsEnabled = active > 0;

        LgRestoreAllBtn.Opacity = excluded > 0 ? 1.0 : 0.45;
        LgRestoreAllBtn.IsHitTestVisible = excluded > 0;
        LgExcludeAllBtn.Opacity = active > 0 ? 1.0 : 0.45;
        LgExcludeAllBtn.IsHitTestVisible = active > 0;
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
        catch (Exception ex)
        {
            AppLogger.Warn("RosterManagerWindow.OpenLocation", $"Failed to open Explorer for '{_rosterFilePath}'.", ex);
        }
    }

    private void OnFindAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        Control target = IsLiquidGlassStyle
            ? LgSearchBox
            : (IsMaterial3Style ? Md3SearchBox : SearchBox);
        target.Focus(FocusState.Programmatic);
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
        CleanupLiquidGlassControls();
        var app = (App)Application.Current;
        app.ThemeChanged -= OnAppThemeChanged;
        app.BackdropMaterialChanged -= OnBackdropMaterialChanged;
        app.UiStyleChanged -= OnUiStyleChanged;
        app.MonetSeedChanged -= OnMonetSeedChanged;
        app.LiquidGlassDesktopRefractionChanged -= OnLiquidGlassRefractionChanged;
        Complete(null);
        try
        {
            _owner.Activate();
        }
        catch (Exception ex)
        {
            Helpers.AppLogger.Warn("RosterManagerWindow", "Failed to reactivate owner window on close.", ex);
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

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => RootGrid;

    internal void EnsureActiveChromeForCapture()
    {
        AppTitleBar.Opacity = 1.0;
        Md3TopTitle.Opacity = 1.0;
        LgTopTitle.Opacity = 1.0;
    }

    internal void SetFilterForCapture(string keyword, bool onlyExcluded)
    {
        _suppressFilterSync = true;
        SearchBox.Text = keyword;
        Md3SearchBox.Text = keyword;
        LgSearchBox.Text = keyword;
        OnlyExcludedToggle.IsChecked = onlyExcluded;
        Md3ChipAll.IsSelected = !onlyExcluded;
        Md3ChipExcluded.IsSelected = onlyExcluded;
        LgFilterDock.SelectedIndex = onlyExcluded ? 1 : 0;
        _suppressFilterSync = false;
        ApplyFilter();
    }
#endif
}
