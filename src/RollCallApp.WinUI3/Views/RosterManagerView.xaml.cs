#nullable enable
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

public sealed partial class RosterManagerView : UserControl
{
    private const int MinWindowWidthDip = 460;
    private const int MinWindowHeightDip = 480;
    private static readonly SolidColorBrush s_transparentBrush = new(Colors.Transparent);
    private static readonly char[] AddNameDelimiters = ['\r', '\n', ',', '，', '、', ';', '；'];

    private readonly RosterManagerWindow _hostWindow;
    private readonly Window _owner;
    private readonly string _rosterFilePath;
    private readonly bool _rosterFileExists;
    private readonly List<RosterItemViewModel> _allItems;
    private readonly ObservableCollection<RosterItemViewModel> _visibleItems = [];
    private readonly TaskCompletionSource<RosterEntry[]?> _tcs = new();
    private readonly WindowBoundsAnimator _boundsAnimator;
    private readonly ConditionalWeakTable<Md3Switch, object> _wiredSwitches = new();
    private readonly ConditionalWeakTable<Md3RippleButton, object> _wiredDeleteButtons = new();

    private AppUiStyle _activeStyle = AppUiStyle.WinUI;
    private Md3ThemeBrushes? _md3Brushes;
    private bool _winUiRealized;
    private bool _md3Realized;
    private bool _lgRealized;
    private bool _suppressFilterSync;
    private bool _resultSet;
    private bool _isClosingAnimated;
    private bool _hasEntered;
    private bool _emptyStateIsSearch;
    private bool _usedExcludeAll;
    private bool _importedNewRoster;
    private bool _isDropOverlayVisible;
    private int _styleSwitchVersion;

    // Style-independent UI state (survives lazy x:Load realization and hot style switches)
    private string _searchKeyword = string.Empty;
    private bool _onlyExcluded;
    private bool _noticeOpen;
    private InfoBarSeverity _noticeSeverity = InfoBarSeverity.Warning;
    private string _noticeMessage = string.Empty;

    private bool IsMaterial3Style => _activeStyle == AppUiStyle.Material3;

    public bool UsedExcludeAll => _usedExcludeAll;
    public bool ImportedNewRoster => _importedNewRoster;

    internal RosterManagerView(
        RosterManagerWindow hostWindow,
        Window owner,
        IEnumerable<RosterEntry> entries,
        string rosterFilePath,
        bool fileExists,
        string? noticeMessage = null)
    {
        _hostWindow = hostWindow;
        _owner = owner;
        _hostWindow.Title = "名册管理";
        _rosterFilePath = rosterFilePath;
        _rosterFileExists = fileExists;

        InitializeComponent();
        _hostWindow.Content = this;

        _allItems = entries
            .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Name))
            .Select((e, index) => new RosterItemViewModel(index, e.Name.Trim(), e.IsExcluded))
            .ToList();

        if (!string.IsNullOrWhiteSpace(noticeMessage))
        {
            _noticeOpen = true;
            _noticeSeverity = InfoBarSeverity.Warning;
            _noticeMessage = noticeMessage;
        }

        var app = (App)Application.Current;
        _activeStyle = app.CurrentUiStyle;
        EnsureStyleSubtreeRealized(_activeStyle);

        WindowSizeDip size = UiStyleWindowMetrics.GetRosterWindowSize(_activeStyle);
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
        RootGrid.Loaded += (_, _) =>
        {
            if (!_hasEntered)
            {
                _hasEntered = true;
                if (IsLiquidGlassStyle && _lgRealized)
                {
                    LgSheetBackdrop.RefreshSurface();
                }

                WindowMotionHelper.PlayWindowEntrance(RootGrid, _activeStyle);
            }
        };

        app.ThemeChanged += OnAppThemeChanged;
        app.BackdropMaterialChanged += OnBackdropMaterialChanged;
        app.UiStyleChanged += OnUiStyleChanged;
        app.MonetSeedChanged += OnMonetSeedChanged;
        app.LiquidGlassDesktopRefractionChanged += OnLiquidGlassRefractionChanged;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_resultSet)
            {
                WindowHelper.ApplyTheme(_hostWindow, RootGrid, ((App)Application.Current).CurrentTheme);
                UpdateEmptyIllustrationIfVisible();
                ApplyActiveStyleBrushes();
            }
        };
        _hostWindow.Activated += OnWindowActivated;
        _hostWindow.Closed += OnWindowClosed;

        ApplyFilter();
        UpdateStats(animate: false);
    }

    private void EnsureStyleSubtreeRealized(AppUiStyle style)
    {
        string fileName = Path.GetFileName(_rosterFilePath);
        string folderTip = $"在文件资源管理器中定位：\n{_rosterFilePath}";

        if (style == AppUiStyle.WinUI && !_winUiRealized)
        {
            FindName(nameof(WinUiRootContainer));
            _winUiRealized = true;
            AppTitleBar.Subtitle = fileName;
            ToolTipService.SetToolTip(OpenFolderButton, folderTip);
            HintText.Text = _rosterFileExists
                ? "点击学生行即可划掉/恢复 · 支持拖入 .txt 名单 · 保存后写回原文件"
                : "点击学生行即可划掉/恢复 · 支持拖入 .txt 名单 · 保存后将生成名单文件";
            SyncFilterControlsForStyle();
            SyncNoticeControls();
        }
        else if (style == AppUiStyle.Material3 && !_md3Realized)
        {
            FindName(nameof(Md3RootContainer));
            _md3Realized = true;
            Md3SubtitleText.Text = fileName;
            ToolTipService.SetToolTip(Md3OpenFolderBtn, folderTip);
            InitializeMd3Controls();
            SyncFilterControlsForStyle();
            SyncNoticeControls();
        }
        else if (style == AppUiStyle.LiquidGlass && !_lgRealized)
        {
            FindName(nameof(LiquidGlassRootContainer));
            _lgRealized = true;
            LgSubtitleText.Text = fileName;
            ToolTipService.SetToolTip(LgOpenFolderBtn, folderTip);
            InitializeLiquidGlassControls();
            SyncFilterControlsForStyle();
            SyncNoticeControls();
        }
    }

    private void InitializeMd3Controls()
    {
        TransparentWindowHelper.AttachEmptySpaceDrag(_hostWindow, Md3TopBar);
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
        Md3SearchClearBtn.Click += (_, _) => ClearSearchKeyword();
        Md3NoticeDismissBtn.Click += (_, _) => DismissNotice();

        Md3ChipAll.Click += (_, _) => SetOnlyExcludedFilter(false);
        Md3ChipExcluded.Click += (_, _) => SetOnlyExcludedFilter(true);
    }

    private void SyncFilterControlsForStyle()
    {
        _suppressFilterSync = true;
        if (_winUiRealized)
        {
            SearchBox.Text = _searchKeyword;
            OnlyExcludedToggle.IsChecked = _onlyExcluded;
        }

        if (_md3Realized)
        {
            Md3SearchBox.Text = _searchKeyword;
            Md3SearchClearBtn.Visibility = _searchKeyword.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Md3ChipAll.IsSelected = !_onlyExcluded;
            Md3ChipExcluded.IsSelected = _onlyExcluded;
        }

        if (_lgRealized)
        {
            LgSearchBox.Text = _searchKeyword;
            LgSearchClearBtn.Visibility = _searchKeyword.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            LgFilterDock.SelectedIndex = _onlyExcluded ? 1 : 0;
        }

        _suppressFilterSync = false;
    }

    private void ClearSearchKeyword()
    {
        _searchKeyword = string.Empty;
        SyncFilterControlsForStyle();
        ApplyFilter();
    }

    private void ShowNotice(InfoBarSeverity severity, string message)
    {
        _noticeOpen = true;
        _noticeSeverity = severity;
        _noticeMessage = message;
        SyncNoticeControls(animateOpen: true);
        ApplyActiveStyleBrushes();
    }

    private void DismissNotice()
    {
        _noticeOpen = false;
        SyncNoticeControls(animateOpen: false);
    }

    private void OnWinUiNoticeClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _noticeOpen = false;
        if (_md3Realized) Md3NoticeBanner.Visibility = Visibility.Collapsed;
        if (_lgRealized) LgNoticeBanner.Visibility = Visibility.Collapsed;
    }

    private void SyncNoticeControls(bool animateOpen = false)
    {
        string glyph = _noticeSeverity == InfoBarSeverity.Warning ? "\uE7BA" : "\uE946";
        if (_winUiRealized)
        {
            NoticeInfoBar.Severity = _noticeSeverity;
            NoticeInfoBar.Message = _noticeMessage;
            NoticeInfoBar.IsOpen = _noticeOpen;
        }

        if (_md3Realized)
        {
            Md3NoticeIcon.Glyph = glyph;
            Md3NoticeText.Text = _noticeMessage;
            Md3NoticeBanner.Visibility = _noticeOpen ? Visibility.Visible : Visibility.Collapsed;
            if (_noticeOpen && animateOpen && UiMotion.IsEnabled)
            {
                UiMotion.AnimateOpacity(Md3NoticeBanner, 1.0, 180, from: 0.0);
            }
        }

        if (_lgRealized)
        {
            LgNoticeIcon.Glyph = glyph;
            LgNoticeText.Text = _noticeMessage;
            LgNoticeBanner.Visibility = _noticeOpen ? Visibility.Visible : Visibility.Collapsed;
            if (_noticeOpen && animateOpen && UiMotion.IsEnabled)
            {
                UiMotion.AnimateOpacity(LgNoticeBanner, 1.0, 180, from: 0.0);
            }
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
            RosterListView.ItemsSource = isWinUi ? _visibleItems : null;
        }

        if (_md3Realized)
        {
            Md3RootContainer.Visibility = isMd3 ? Visibility.Visible : Visibility.Collapsed;
            Md3RosterListView.ItemsSource = isMd3 ? _visibleItems : null;
        }

        if (_lgRealized)
        {
            LiquidGlassRootContainer.Visibility = isLiquid ? Visibility.Visible : Visibility.Collapsed;
            LgSheetBackdrop.SetActive(isLiquid);
            LgRosterListView.ItemsSource = isLiquid ? _visibleItems : null;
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
            WindowSizeDip targetSize = UiStyleWindowMetrics.GetRosterWindowSize(style);
            _boundsAnimator.AnimateToDipSize(targetSize.Width, targetSize.Height, animate: UiMotion.IsEnabled);
        }

        ApplyActiveStyleBrushes();
        UpdateStats(animate: false);
        UpdateEmptyState(_searchKeyword.Trim(), _onlyExcluded);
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

        Md3ImportBtn.ApplyColors(s_transparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3ImportIcon.Foreground = brushes.OnSurfaceVariant;
        Md3OpenFolderBtn.ApplyColors(s_transparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3OpenFolderIcon.Foreground = brushes.OnSurfaceVariant;
        Md3CloseBtn.ApplyColors(s_transparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3CloseIcon.Foreground = brushes.OnSurfaceVariant;

        bool isWarn = _noticeSeverity == InfoBarSeverity.Warning;
        Md3NoticeBanner.Background = isWarn ? brushes.ErrorContainer : brushes.TertiaryContainer;
        SolidColorBrush noticeFg = isWarn ? brushes.OnErrorContainer : brushes.OnTertiaryContainer;
        Md3NoticeIcon.Foreground = noticeFg;
        Md3NoticeText.Foreground = noticeFg;
        Md3NoticeDismissBtn.ApplyColors(s_transparentBrush, noticeFg, brushes.SubtleHover);
        Md3NoticeDismissIcon.Foreground = noticeFg;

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
        Md3SearchBox.PlaceholderForeground = brushes.OnSurfaceVariant;
        Md3SearchBox.SelectionHighlightColor = brushes.Primary;
        Md3SearchClearBtn.ApplyColors(s_transparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3SearchClearIcon.Foreground = brushes.OnSurfaceVariant;
        Md3ChipAll.ApplyTheme(brushes);
        Md3ChipExcluded.ApplyTheme(brushes);

        Md3ListCard.Background = brushes.SurfaceContainer;
        Md3AddBar.Background = brushes.SurfaceHigh;
        Md3AddBar.BorderBrush = Md3AddStudentTextBox.FocusState != FocusState.Unfocused ? brushes.Primary : s_transparentBrush;
        Md3AddStudentTextBox.Foreground = brushes.OnSurface;
        Md3AddStudentTextBox.PlaceholderForeground = brushes.OnSurfaceVariant;
        Md3AddStudentTextBox.SelectionHighlightColor = brushes.Primary;
        Md3AddStudentBtn.ApplyColors(brushes.SecondaryContainer, brushes.OnSecondaryContainer, brushes.SubtleHover);
        Md3AddStudentText.Foreground = brushes.OnSecondaryContainer;

        Md3EmptyShape.ShapeFill = brushes.SurfaceHighest;
        Md3EmptyIcon.Foreground = brushes.OnSurfaceVariant;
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
                SyncMd3RowVisuals(root, item, animate: false);
            }
        }
    }

    public Task<RosterEntry[]?> ShowAndWaitAsync()
    {
        _hostWindow.AppWindow.Show();
        _hostWindow.Activate();
        return _tcs.Task;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_winUiRealized) WindowHelper.ApplyTitleBarActivationVisual(AppTitleBar, args);
        if (_md3Realized) Md3TopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.68 : 1.0;
        if (_lgRealized) LgTopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.72 : 1.0;
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        if (_resultSet) return;
        WindowHelper.ApplyTheme(_hostWindow, RootGrid, theme);
        UpdateEmptyIllustrationIfVisible();
        ApplyActiveStyleBrushes();
        WindowMotionHelper.PlayThemeCrossDissolve(RootGrid);
    }

    private void OnBackdropMaterialChanged(AppBackdropMaterial material)
    {
        if (!_resultSet)
        {
            WindowHelper.TryApplyBackdropForStyle(_hostWindow, _activeStyle, material, keepActiveWhenUnfocused: false);
        }
    }

    private void OnUiStyleChanged(AppUiStyle style)
    {
        if (_resultSet || style == _activeStyle) return;
        _ = SwitchStyleWithMotionAsync(style);
    }

    private async Task SwitchStyleWithMotionAsync(AppUiStyle style)
    {
        int version = ++_styleSwitchVersion;
        await WindowMotionHelper.PlayStyleSwitchOutAsync(RootGrid);
        if (_resultSet || version != _styleSwitchVersion)
        {
            return;
        }

        ApplyStyleChromeAndBrushes(style, animateResize: false);
        if (style == AppUiStyle.LiquidGlass && _lgRealized)
        {
            LgSheetBackdrop.RefreshSurface();
        }

        WindowMotionHelper.PlayStyleSwitchIn(RootGrid, style);
    }

    private void OnMonetSeedChanged(MonetSeedPreset _)
    {
        if (!_resultSet && IsMaterial3Style)
        {
            ApplyMd3Brushes();
            WindowMotionHelper.PlayThemeCrossDissolve(RootGrid);
        }
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_suppressFilterSync) return;
        _searchKeyword = sender.Text ?? string.Empty;
        SyncFilterControlsForStyle();
        ApplyFilter();
    }

    private void OnMd3SearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressFilterSync) return;
        _searchKeyword = Md3SearchBox.Text ?? string.Empty;
        SyncFilterControlsForStyle();
        ApplyFilter();
    }

    private void OnMd3SearchGotFocus(object sender, RoutedEventArgs e)
    {
        if (_md3Realized && _md3Brushes is not null)
        {
            Md3SearchHost.BorderBrush = _md3Brushes.Primary;
        }
    }

    private void OnMd3SearchLostFocus(object sender, RoutedEventArgs e)
    {
        if (_md3Realized) Md3SearchHost.BorderBrush = s_transparentBrush;
    }

    private void OnMd3AddGotFocus(object sender, RoutedEventArgs e)
    {
        if (_md3Realized && _md3Brushes is not null)
        {
            Md3AddBar.BorderBrush = _md3Brushes.Primary;
        }
    }

    private void OnMd3AddLostFocus(object sender, RoutedEventArgs e)
    {
        if (_md3Realized) Md3AddBar.BorderBrush = s_transparentBrush;
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressFilterSync) return;
        _onlyExcluded = _winUiRealized && OnlyExcludedToggle.IsChecked == true;
        SyncFilterControlsForStyle();
        ApplyFilter();
    }

    private void SetOnlyExcludedFilter(bool onlyExcluded)
    {
        _onlyExcluded = onlyExcluded;
        SyncFilterControlsForStyle();
        ApplyFilter();
    }

    private void OnClearFilterClick(object sender, RoutedEventArgs e)
    {
        _searchKeyword = string.Empty;
        _onlyExcluded = false;
        SyncFilterControlsForStyle();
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

    private void OnAddStudentClick(object sender, RoutedEventArgs e) => AddStudentsFromInput();

    private void AddStudentsFromInput()
    {
        TextBox? activeBox = IsLiquidGlassStyle ? (_lgRealized ? LgAddStudentTextBox : null)
            : (IsMaterial3Style ? (_md3Realized ? Md3AddStudentTextBox : null)
                : (_winUiRealized ? AddStudentTextBox : null));
        string raw = activeBox?.Text ?? string.Empty;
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

        if (_winUiRealized) AddStudentTextBox.Text = string.Empty;
        if (_md3Realized) Md3AddStudentTextBox.Text = string.Empty;
        if (_lgRealized) LgAddStudentTextBox.Text = string.Empty;
        if (addedCount == 0)
        {
            return;
        }

        ApplyFilter();
        UpdateStats(animate: true);

        if (lastAdded is not null && _visibleItems.Contains(lastAdded))
        {
            ListView? activeList = IsLiquidGlassStyle ? (_lgRealized ? LgRosterListView : null)
                : (IsMaterial3Style ? (_md3Realized ? Md3RosterListView : null)
                    : (_winUiRealized ? RosterListView : null));
            activeList?.ScrollIntoView(lastAdded);
        }
    }

    private void OnRosterRowPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.FindName("RowDeleteButton") is UIElement deleteBtn)
        {
            if (UiMotion.IsEnabled) UiMotion.AnimateOpacity(deleteBtn, 1.0, 120);
            else deleteBtn.Opacity = 1.0;
        }
    }

    private void OnRosterRowPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.FindName("RowDeleteButton") is UIElement deleteBtn)
        {
            if (UiMotion.IsEnabled) UiMotion.AnimateOpacity(deleteBtn, 0.0, 120);
            else deleteBtn.Opacity = 0.0;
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
        UpdateEmptyState(_searchKeyword.Trim(), _onlyExcluded);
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
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(_hostWindow));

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
            SetDropOverlayVisible(true);
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private void OnRootDragLeave(object sender, DragEventArgs e) => SetDropOverlayVisible(false);

    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        SetDropOverlayVisible(false);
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

    private bool _dropOverlayBlockedClickThrough;

    private void SetDropOverlayVisible(bool visible)
    {
        if (_isDropOverlayVisible == visible)
        {
            return;
        }

        _isDropOverlayVisible = visible;
        if (visible)
        {
            ApplyDropOverlayStyle();
            if (IsLiquidGlassStyle && !_dropOverlayBlockedClickThrough)
            {
                TransparentWindowHelper.PushClickThroughBlock(_hostWindow);
                _dropOverlayBlockedClickThrough = true;
            }

            DropHintOverlay.Visibility = Visibility.Visible;
            if (UiMotion.IsEnabled)
            {
                UiMotion.AnimateScale(DropHintOverlay, from: 0.96, to: 1.0, durationMs: 150);
                UiMotion.AnimateOpacity(DropHintOverlay, 0.96, 150, from: 0.0);
            }
            else
            {
                DropHintOverlay.Opacity = 0.96;
            }
        }
        else
        {
            DropHintOverlay.Visibility = Visibility.Collapsed;
            if (_dropOverlayBlockedClickThrough)
            {
                TransparentWindowHelper.PopClickThroughBlock(_hostWindow);
                _dropOverlayBlockedClickThrough = false;
            }
        }
    }

    private void ApplyDropOverlayStyle()
    {
        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);

        if (_activeStyle == AppUiStyle.Material3)
        {
            Md3ThemeBrushes brushes = app.CreateMd3Brushes(isDark);
            DropHintOverlay.Margin = new Thickness(12);
            DropHintOverlay.CornerRadius = new CornerRadius(24);
            DropHintOverlay.Background = brushes.SurfaceHigh;
            DropHintOverlay.BorderBrush = brushes.Primary;
            DropHintIcon.Foreground = brushes.Primary;
            DropHintText.Foreground = brushes.OnSurface;
        }
        else if (_activeStyle == AppUiStyle.LiquidGlass)
        {
            DropHintOverlay.Margin = new Thickness(22);
            DropHintOverlay.CornerRadius = new CornerRadius(24);
            DropHintOverlay.Background = new SolidColorBrush(
                isDark ? Windows.UI.Color.FromArgb(228, 22, 26, 36) : Windows.UI.Color.FromArgb(236, 246, 250, 255));
            DropHintOverlay.BorderBrush = new SolidColorBrush(
                isDark ? Windows.UI.Color.FromArgb(215, 64, 156, 255) : Windows.UI.Color.FromArgb(215, 0, 122, 255));
            DropHintIcon.Foreground = DropHintOverlay.BorderBrush;
            DropHintText.Foreground = new SolidColorBrush(
                isDark ? Windows.UI.Color.FromArgb(245, 248, 250, 255) : Windows.UI.Color.FromArgb(240, 18, 24, 38));
        }
        else
        {
            DropHintOverlay.Margin = new Thickness(12);
            DropHintOverlay.CornerRadius = new CornerRadius(14);
            DropHintOverlay.ClearValue(Border.BackgroundProperty);
            DropHintOverlay.ClearValue(Border.BorderBrushProperty);
            DropHintIcon.ClearValue(IconElement.ForegroundProperty);
            DropHintText.ClearValue(TextBlock.ForegroundProperty);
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
        _searchKeyword = string.Empty;
        _onlyExcluded = false;
        SyncFilterControlsForStyle();

        ApplyFilter();
        UpdateStats(animate: true);

        ShowNotice(InfoBarSeverity.Informational, $"已载入 {_allItems.Count} 名学生（点击「保存」生效，原名单将自动备份为 .bak）");
    }

    private void ApplyFilter()
    {
        string keyword = _searchKeyword.Trim();
        bool onlyExcluded = _onlyExcluded;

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
        bool isEmpty = _visibleItems.Count == 0;
        _emptyStateIsSearch = keyword.Length > 0;
        Visibility clearVis = (keyword.Length > 0 || onlyExcluded) ? Visibility.Visible : Visibility.Collapsed;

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

        string iconGlyph = _emptyStateIsSearch ? "\uE721" : "\uE716";

        if (_winUiRealized)
        {
            bool wasVisible = EmptyStatePanel.Visibility == Visibility.Visible;
            EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            if (isEmpty)
            {
                ClearFilterButton.Visibility = clearVis;
                EmptyStateText.Text = emptyText;
                UpdateEmptyIllustrationIfVisible();
                if (!wasVisible) UiMotion.AnimateOpacity(EmptyStatePanel, 1.0, UiMotion.EmptyStateFadeDurationMs, from: 0.0);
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
            bool wasVisible = Md3EmptyStatePanel.Visibility == Visibility.Visible;
            Md3EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            if (isEmpty)
            {
                Md3ClearFilterBtn.Visibility = clearVis;
                Md3EmptyIcon.Glyph = iconGlyph;
                Md3EmptyStateText.Text = emptyText;
                if (!wasVisible) UiMotion.AnimateOpacity(Md3EmptyStatePanel, 1.0, UiMotion.EmptyStateFadeDurationMs, from: 0.0);
            }
        }

        if (_lgRealized)
        {
            bool wasVisible = LgEmptyStatePanel.Visibility == Visibility.Visible;
            LgEmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            if (isEmpty)
            {
                LgClearFilterBtn.Visibility = clearVis;
                LgEmptyIcon.Glyph = iconGlyph;
                LgEmptyStateText.Text = emptyText;
                if (!wasVisible) UiMotion.AnimateOpacity(LgEmptyStatePanel, 1.0, UiMotion.EmptyStateFadeDurationMs, from: 0.0);
            }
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
            SyncMd3RowVisuals(root, item, animate: false);
        }
    }

    private void OnMd3RosterContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.ItemContainer?.ContentTemplateRoot is FrameworkElement recycledRoot)
            {
                StopStyledRowAnimations(recycledRoot, "Md3RowIndexText", "Md3RowNameText", "Md3RowStrikeLine", "Md3RowExcludedPill");
            }

            return;
        }

        if (args.Item is RosterItemViewModel item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            SyncMd3RowVisuals(root, item, animate: false);
        }
    }

    private void SyncMd3RowVisuals(FrameworkElement root, RosterItemViewModel item, bool animate)
    {
        if (_md3Brushes is not null)
        {
            if (root.FindName("Md3RowIndexText") is TextBlock idx) idx.Foreground = _md3Brushes.OnSurfaceVariant;
            if (root.FindName("Md3RowNameText") is TextBlock name) name.Foreground = _md3Brushes.OnSurface;
            if (root.FindName("Md3RowStrikeLine") is Microsoft.UI.Xaml.Shapes.Rectangle strikeLine) strikeLine.Fill = _md3Brushes.Error;
            if (root.FindName("Md3RowExcludedPill") is Border pill &&
                root.FindName("Md3RowExcludedText") is TextBlock pillText)
            {
                pill.Background = _md3Brushes.ErrorContainer;
                pillText.Foreground = _md3Brushes.OnErrorContainer;
            }
        }

        ApplyStyledRowStrikeoutMotion(
            root,
            item.IsExcluded,
            animate,
            "Md3RowIndexText",
            "Md3RowNameText",
            "Md3RowStrikeLine",
            "Md3RowExcludedPill");

        if (root.FindName("Md3RowSwitch") is Md3Switch sw)
        {
            sw.Tag = item;
            if (_md3Brushes is not null)
            {
                sw.ApplyTheme(_md3Brushes);
            }

            sw.SetIsOn(item.IsActive, animate: animate);

            if (!_wiredSwitches.TryGetValue(sw, out _))
            {
                _wiredSwitches.Add(sw, new object());
                sw.Toggled += isOn =>
                {
                    if (sw.Tag is RosterItemViewModel boundItem)
                    {
                        ApplyMd3ItemExcludedState(boundItem, !isOn, animateRow: true);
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
        if (e.ClickedItem is RosterItemViewModel item)
        {
            ApplyMd3ItemExcludedState(item, !item.IsExcluded, animateRow: true);
        }
    }

    private void ApplyMd3ItemExcludedState(RosterItemViewModel item, bool isExcluded, bool animateRow)
    {
        if (item.IsExcluded == isExcluded)
        {
            return;
        }

        item.IsExcluded = isExcluded;
        if (_md3Realized &&
            Md3RosterListView.ContainerFromItem(item) is ListViewItem container &&
            container.ContentTemplateRoot is FrameworkElement root)
        {
            SyncMd3RowVisuals(root, item, animate: animateRow);
        }

        UpdateStats(animate: true);
        if (_onlyExcluded && !item.IsExcluded)
        {
            _visibleItems.Remove(item);
            UpdateEmptyState(_searchKeyword.Trim(), onlyExcluded: true);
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
        if (_winUiRealized &&
            RosterListView.ContainerFromItem(item) is ListViewItem container &&
            container.ContentTemplateRoot is FrameworkElement root)
        {
            ApplyRowVisualState(root, item.IsExcluded, animate: true);
        }

        UpdateStats(animate: true);

        if (_onlyExcluded && !item.IsExcluded)
        {
            _visibleItems.Remove(item);
            UpdateEmptyState(_searchKeyword.Trim(), onlyExcluded: true);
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
        if (_onlyExcluded) ApplyFilter();
        else AnimateAllRealizedRows();
    }

    private void OnExcludeAllClick(object sender, RoutedEventArgs e)
    {
        foreach (RosterItemViewModel item in _allItems)
        {
            item.IsExcluded = true;
        }

        _usedExcludeAll = true;
        UpdateStats(animate: true);
        if (_onlyExcluded) ApplyFilter();
        else AnimateAllRealizedRows();
    }

    private void AnimateAllRealizedRows()
    {
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
        foreach (RosterItemViewModel item in _visibleItems)
        {
            if (_activeStyle == AppUiStyle.WinUI && _winUiRealized &&
                RosterListView.ContainerFromItem(item) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root)
            {
                ApplyRowVisualState(root, item.IsExcluded, animate: true);
            }
            else if (_activeStyle == AppUiStyle.Material3 && _md3Realized &&
                     Md3RosterListView.ContainerFromItem(item) is ListViewItem md3Container &&
                     md3Container.ContentTemplateRoot is FrameworkElement md3Root)
            {
                SyncMd3RowVisuals(md3Root, item, animate: true);
            }
            else if (_activeStyle == AppUiStyle.LiquidGlass && _lgRealized &&
                     LgRosterListView.ContainerFromItem(item) is ListViewItem lgContainer &&
                     lgContainer.ContentTemplateRoot is FrameworkElement lgRoot)
            {
                SyncLgRowVisuals(lgRoot, item, animate: true, isDark);
            }
        }
    }

    private static void StopRowAnimations(FrameworkElement root)
    {
        if (root.FindName("ExcludedTintBorder") is UIElement tint) UiMotion.StopAnimation(tint, "Opacity");
        StopStyledRowAnimations(root, "RowIndexText", "RowNameText", "RowStrikeLine", "ExcludedPill");
    }

    private static void StopStyledRowAnimations(FrameworkElement root, string idxName, string nameName, string strikeName, string pillName)
    {
        if (root.FindName(idxName) is UIElement idx) UiMotion.StopAnimation(idx, "Opacity");
        if (root.FindName(nameName) is UIElement name) UiMotion.StopAnimation(name, "Opacity");
        if (root.FindName(strikeName) is UIElement strike)
        {
            UiMotion.StopAnimation(strike, "Opacity");
            UiMotion.StopAnimation(strike, "Transform.ScaleX");
        }

        if (root.FindName(pillName) is UIElement pill)
        {
            UiMotion.StopAnimation(pill, "Opacity");
            UiMotion.StopAnimation(pill, "Transform.TranslateX");
        }
    }

    private static void ApplyStyledRowStrikeoutMotion(
        FrameworkElement root,
        bool isExcluded,
        bool animate,
        string idxName,
        string nameName,
        string strikeName,
        string pillName)
    {
        double textOpacity = isExcluded ? 0.52 : 1.0;
        double strikeOpacity = isExcluded ? 0.92 : 0.0;
        double strikeScaleX = isExcluded ? 1.0 : 0.0;
        double pillOpacity = isExcluded ? 1.0 : 0.0;
        double pillTranslateX = isExcluded ? 0.0 : 6.0;

        bool runMotion = animate && UiMotion.IsEnabled;
        int dur = UiMotion.RowTransitionDurationMs;

        if (root.FindName(idxName) is UIElement idx)
        {
            if (runMotion) UiMotion.AnimateOpacity(idx, textOpacity, dur);
            else { UiMotion.StopAnimation(idx, "Opacity"); idx.Opacity = textOpacity; }
        }

        if (root.FindName(nameName) is UIElement name)
        {
            if (runMotion) UiMotion.AnimateOpacity(name, textOpacity, dur);
            else { UiMotion.StopAnimation(name, "Opacity"); name.Opacity = textOpacity; }
        }

        if (root.FindName(strikeName) is UIElement strike)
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

        if (root.FindName(pillName) is UIElement pill)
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

    private static void ApplyRowVisualState(FrameworkElement root, bool isExcluded, bool animate)
    {
        double tintOpacity = isExcluded ? 1.0 : 0.0;
        bool runMotion = animate && UiMotion.IsEnabled;
        int dur = UiMotion.RowTransitionDurationMs;

        if (root.FindName("ExcludedTintBorder") is UIElement tint)
        {
            if (runMotion) UiMotion.AnimateOpacity(tint, tintOpacity, dur);
            else { UiMotion.StopAnimation(tint, "Opacity"); tint.Opacity = tintOpacity; }
        }

        ApplyStyledRowStrikeoutMotion(root, isExcluded, animate, "RowIndexText", "RowNameText", "RowStrikeLine", "ExcludedPill");
    }

    private void UpdateStats(bool animate)
    {
        int total = _allItems.Count;
        int excluded = 0;
        for (int i = 0; i < _allItems.Count; i++)
        {
            if (_allItems[i].IsExcluded) excluded++;
        }

        int active = total - excluded;

        if (_winUiRealized)
        {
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

        if (_md3Realized)
        {
            if (animate)
            {
                Md3TotalCountText.SetValue(total);
                Md3ActiveCountText.SetValue(active);
                Md3ExcludedCountText.SetValue(excluded);
            }
            else
            {
                Md3TotalCountText.SnapToValue(total);
                Md3ActiveCountText.SnapToValue(active);
                Md3ExcludedCountText.SnapToValue(excluded);
            }

            Md3RestoreAllBtn.IsEnabled = excluded > 0;
            Md3ExcludeAllBtn.IsEnabled = active > 0;
        }

        if (_lgRealized)
        {
            if (animate)
            {
                LgTotalCountText.SetValue(total);
                LgActiveCountText.SetValue(active);
                LgExcludedCountText.SetValue(excluded);
            }
            else
            {
                LgTotalCountText.SnapToValue(total);
                LgActiveCountText.SnapToValue(active);
                LgExcludedCountText.SnapToValue(excluded);
            }

            LgRestoreAllBtn.Opacity = excluded > 0 ? 1.0 : 0.45;
            LgRestoreAllBtn.IsHitTestVisible = excluded > 0;
            LgExcludeAllBtn.Opacity = active > 0 ? 1.0 : 0.45;
            LgExcludeAllBtn.IsHitTestVisible = active > 0;
        }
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
                var psi = new ProcessStartInfo(explorerPath) { UseShellExecute = false };
                psi.ArgumentList.Add($"/select,{_rosterFilePath}");
                Process.Start(psi);
            }
            else
            {
                string? dir = Path.GetDirectoryName(_rosterFilePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    var psi = new ProcessStartInfo(explorerPath) { UseShellExecute = false };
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
        Control? target = IsLiquidGlassStyle ? (_lgRealized ? LgSearchBox : null)
            : (IsMaterial3Style ? (_md3Realized ? Md3SearchBox : null)
                : (_winUiRealized ? SearchBox : null));
        target?.Focus(FocusState.Programmatic);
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
        _ = CloseGracefullyAsync(result);
    }

    private void CancelAndClose()
    {
        _ = CloseGracefullyAsync(null);
    }

    private async Task CloseGracefullyAsync(RosterEntry[]? result)
    {
        if (_isClosingAnimated || _resultSet)
        {
            return;
        }

        _isClosingAnimated = true;
        IsHitTestVisible = false;
        try
        {
            await WindowMotionHelper.PlayWindowExitAsync(RootGrid, _activeStyle);
        }
        catch
        {
        }

        Complete(result);
        _hostWindow.Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _boundsAnimator.Dispose();
        TransparentWindowHelper.DisableDynamicGapClickThrough(_hostWindow);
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
            AppLogger.Warn("RosterManagerWindow", "Failed to reactivate owner window on close.", ex);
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
        if (_winUiRealized) AppTitleBar.Opacity = 1.0;
        if (_md3Realized) Md3TopTitle.Opacity = 1.0;
        if (_lgRealized) LgTopTitle.Opacity = 1.0;
    }

    internal void SetFilterForCapture(string keyword, bool onlyExcluded)
    {
        _searchKeyword = keyword;
        _onlyExcluded = onlyExcluded;
        SyncFilterControlsForStyle();
        ApplyFilter();
    }
#endif
}
