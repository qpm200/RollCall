#nullable enable
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Controls.LiquidGlass;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Models;
using RollCallApp.WinUI3.Styling;
using Windows.UI;

namespace RollCallApp.WinUI3;

public sealed partial class RosterManagerView : UserControl
{
    private readonly ConditionalWeakTable<IosLiquidSwitch, object> _wiredLgSwitches = new();
    private readonly ConditionalWeakTable<IosGlassPillButton, object> _wiredLgDeleteButtons = new();

    private SolidColorBrush? _lgPrimaryInk;
    private SolidColorBrush? _lgSecondaryInk;
    private SolidColorBrush? _lgAccentInk;
    private SolidColorBrush? _lgRedInk;
    private SolidColorBrush? _lgCardBorder;
    private SolidColorBrush? _lgExcludedBg;
    private bool _lgBrushesDark;

    private bool IsLiquidGlassStyle => _activeStyle == AppUiStyle.LiquidGlass;

    private void InitializeLiquidGlassControls()
    {
        LgSheetBackdrop.AttachWindow(_hostWindow);
        TransparentWindowHelper.AttachEmptySpaceDrag(_hostWindow, LgTopBar, () => LgSheetBackdrop.RefreshSurface());

        LgImportBtn.Click += (_, _) => OnImportRosterClick(LgImportBtn, new RoutedEventArgs());
        LgOpenFolderBtn.Click += (_, _) => OnOpenRosterFileLocationClick(LgOpenFolderBtn, new RoutedEventArgs());
        LgCloseBtn.Click += (_, _) => CancelAndClose();
        LgSaveBtn.Click += (_, _) => SaveAndClose();
        LgAddStudentBtn.Click += (_, _) => AddStudentsFromInput();
        LgRestoreAllBtn.Click += (_, _) => OnRestoreAllClick(LgRestoreAllBtn, new RoutedEventArgs());
        LgExcludeAllBtn.Click += (_, _) => OnExcludeAllClick(LgExcludeAllBtn, new RoutedEventArgs());
        LgClearFilterBtn.Click += (_, _) => OnClearFilterClick(LgClearFilterBtn, new RoutedEventArgs());
        LgSearchClearBtn.Click += (_, _) => ClearSearchKeyword();
        LgNoticeDismissBtn.Click += (_, _) => DismissNotice();

        LgFilterDock.SetTabs("全部名单", "已划掉");
        LgFilterDock.SelectedIndexChanged += (_, idx) =>
        {
            if (!_suppressFilterSync)
            {
                SetOnlyExcludedFilter(idx == 1);
            }
        };
    }

    private void CleanupLiquidGlassControls()
    {
        if (!_lgRealized)
        {
            return;
        }

        LgFilterDock.Cleanup();
        LgSheetBackdrop.SetActive(false);
        LgSheetBackdrop.Cleanup();
    }

    private void OnLiquidGlassRefractionChanged(bool _)
    {
        if (!_resultSet && IsLiquidGlassStyle)
        {
            ApplyLiquidGlassBrushes();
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
        _lgRedInk = new SolidColorBrush(isDark ? Color.FromArgb(255, 255, 92, 84) : Color.FromArgb(255, 226, 48, 38));
        _lgCardBorder = new SolidColorBrush(isDark ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(46, 20, 30, 50));
        _lgExcludedBg = new SolidColorBrush(isDark ? Color.FromArgb(72, 255, 69, 58) : Color.FromArgb(34, 255, 59, 48));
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
        LgFilterDock.ApplyTheme(isDark);
        EnsureLgBrushes(isDark);

        var cardBg = new SolidColorBrush(isDark ? Color.FromArgb(62, 22, 26, 42) : Color.FromArgb(148, 255, 255, 255));
        var inputBg = new SolidColorBrush(isDark ? Color.FromArgb(72, 16, 20, 34) : Color.FromArgb(164, 255, 255, 255));

        LgTopTitle.Foreground = _lgPrimaryInk;
        LgSubtitleText.Foreground = _lgSecondaryInk;

        LgImportBtn.ApplyTheme(isDark);
        LgImportIcon.Foreground = _lgSecondaryInk;
        LgOpenFolderBtn.ApplyTheme(isDark);
        LgOpenFolderIcon.Foreground = _lgSecondaryInk;
        LgCloseBtn.ApplyTheme(isDark);
        LgCloseIcon.Foreground = _lgSecondaryInk;

        bool isWarn = _noticeSeverity == InfoBarSeverity.Warning;
        LgNoticeBanner.Background = new SolidColorBrush(isWarn
            ? (isDark ? Color.FromArgb(78, 255, 69, 58) : Color.FromArgb(38, 255, 59, 48))
            : (isDark ? Color.FromArgb(72, 10, 132, 255) : Color.FromArgb(38, 0, 122, 255)));
        SolidColorBrush noticeFg = isWarn ? _lgRedInk! : _lgAccentInk!;
        LgNoticeIcon.Foreground = noticeFg;
        LgNoticeText.Foreground = noticeFg;
        LgNoticeDismissBtn.ApplyTheme(isDark);
        LgNoticeDismissIcon.Foreground = noticeFg;

        LgKpiCard0.Background = cardBg;
        LgKpiCard0.BorderBrush = _lgCardBorder;
        LgKpiLabel0.Foreground = _lgSecondaryInk;
        LgTotalCountText.Foreground = _lgPrimaryInk;

        LgKpiCard1.Background = new SolidColorBrush(isDark ? Color.FromArgb(72, 10, 132, 255) : Color.FromArgb(42, 0, 122, 255));
        LgKpiCard1.BorderBrush = _lgCardBorder;
        LgKpiLabel1.Foreground = _lgAccentInk;
        LgActiveCountText.Foreground = _lgAccentInk;

        LgKpiCard2.Background = cardBg;
        LgKpiCard2.BorderBrush = _lgCardBorder;
        LgKpiLabel2.Foreground = _lgSecondaryInk;
        LgExcludedCountText.Foreground = _lgRedInk;

        LgSearchHost.Background = inputBg;
        LgSearchHost.BorderBrush = LgSearchBox.FocusState != FocusState.Unfocused ? _lgAccentInk : _lgCardBorder;
        LgSearchIcon.Foreground = _lgSecondaryInk;
        LgSearchBox.Foreground = _lgPrimaryInk;
        LgSearchBox.PlaceholderForeground = _lgSecondaryInk;
        LgSearchBox.SelectionHighlightColor = _lgAccentInk;
        LgSearchClearBtn.ApplyTheme(isDark);
        LgSearchClearIcon.Foreground = _lgSecondaryInk;

        LgListCard.Background = cardBg;
        LgListCard.BorderBrush = _lgCardBorder;
        LgAddBar.Background = inputBg;
        LgAddBar.BorderBrush = LgAddStudentTextBox.FocusState != FocusState.Unfocused ? _lgAccentInk : _lgCardBorder;
        LgAddStudentTextBox.Foreground = _lgPrimaryInk;
        LgAddStudentTextBox.PlaceholderForeground = _lgSecondaryInk;
        LgAddStudentTextBox.SelectionHighlightColor = _lgAccentInk;
        LgAddStudentBtn.ApplyTheme(isDark);
        LgAddStudentText.Foreground = _lgAccentInk;

        LgEmptyBadge.Background = cardBg;
        LgEmptyBadge.BorderBrush = _lgCardBorder;
        LgEmptyIcon.Foreground = _lgAccentInk;
        LgEmptyStateText.Foreground = _lgSecondaryInk;
        LgClearFilterBtn.ApplyTheme(isDark);
        LgClearFilterText.Foreground = _lgAccentInk;

        LgRestoreAllBtn.ApplyTheme(isDark);
        LgRestoreAllText.Foreground = _lgPrimaryInk;
        LgExcludeAllBtn.ApplyTheme(isDark);
        LgExcludeAllText.Foreground = _lgRedInk;
        LgSaveBtn.ApplyTheme(isDark);
        LgSaveText.Foreground = _lgAccentInk;

        foreach (RosterItemViewModel item in _visibleItems)
        {
            if (LgRosterListView.ContainerFromItem(item) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root)
            {
                SyncLgRowVisuals(root, item, animate: false, isDark);
            }
        }
    }

    private void OnLgSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressFilterSync) return;
        _searchKeyword = LgSearchBox.Text ?? string.Empty;
        SyncFilterControlsForStyle();
        ApplyFilter();
    }

    // Zero-cost focus ring updates (only touch the single border brush — no full-window repaint or BitBlt!)
    private void OnLgSearchGotFocus(object sender, RoutedEventArgs e)
    {
        if (_lgRealized && _lgAccentInk is not null) LgSearchHost.BorderBrush = _lgAccentInk;
    }

    private void OnLgSearchLostFocus(object sender, RoutedEventArgs e)
    {
        if (_lgRealized && _lgCardBorder is not null) LgSearchHost.BorderBrush = _lgCardBorder;
    }

    private void OnLgAddGotFocus(object sender, RoutedEventArgs e)
    {
        if (_lgRealized && _lgAccentInk is not null) LgAddBar.BorderBrush = _lgAccentInk;
    }

    private void OnLgAddLostFocus(object sender, RoutedEventArgs e)
    {
        if (_lgRealized && _lgCardBorder is not null) LgAddBar.BorderBrush = _lgCardBorder;
    }

    private void OnLgRosterRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is RosterItemViewModel item)
        {
            bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
            SyncLgRowVisuals(root, item, animate: false, isDark);
        }
    }

    private void OnLgRosterContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.ItemContainer?.ContentTemplateRoot is FrameworkElement recycledRoot)
            {
                StopStyledRowAnimations(recycledRoot, "LgRowIndexText", "LgRowNameText", "LgRowStrikeLine", "LgRowExcludedBadge");
            }

            return;
        }

        if (args.Item is RosterItemViewModel item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
            SyncLgRowVisuals(root, item, animate: false, isDark);
        }
    }

    private void OnLgRosterItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RosterItemViewModel item)
        {
            ToggleLgItemExcluded(item, !item.IsExcluded);
        }
    }

    private void ToggleLgItemExcluded(RosterItemViewModel item, bool excluded)
    {
        if (item.IsExcluded == excluded)
        {
            return;
        }

        item.IsExcluded = excluded;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
        if (_lgRealized &&
            LgRosterListView.ContainerFromItem(item) is ListViewItem container &&
            container.ContentTemplateRoot is FrameworkElement root)
        {
            SyncLgRowVisuals(root, item, animate: true, isDark);
        }

        UpdateStats(animate: true);
        if (_onlyExcluded && !item.IsExcluded)
        {
            _visibleItems.Remove(item);
            UpdateEmptyState(_searchKeyword.Trim(), onlyExcluded: true);
        }
    }

    private void SyncLgRowVisuals(FrameworkElement root, RosterItemViewModel item, bool animate, bool isDark)
    {
        EnsureLgBrushes(isDark);

        if (root.FindName("LgRowIndexText") is TextBlock idxText) idxText.Foreground = _lgSecondaryInk;
        if (root.FindName("LgRowNameText") is TextBlock nameText) nameText.Foreground = _lgPrimaryInk;
        if (root.FindName("LgRowStrikeLine") is Microsoft.UI.Xaml.Shapes.Rectangle strikeLine) strikeLine.Fill = _lgRedInk;

        if (root.FindName("LgRowExcludedBadge") is Border badge)
        {
            badge.Background = _lgExcludedBg;
            if (root.FindName("LgRowExcludedText") is TextBlock badgeText)
            {
                badgeText.Foreground = _lgRedInk;
            }
        }

        ApplyStyledRowStrikeoutMotion(
            root,
            item.IsExcluded,
            animate,
            "LgRowIndexText",
            "LgRowNameText",
            "LgRowStrikeLine",
            "LgRowExcludedBadge");

        if (root.FindName("LgRowSwitch") is IosLiquidSwitch sw)
        {
            sw.Tag = item;
            if (!_wiredLgSwitches.TryGetValue(sw, out _))
            {
                _wiredLgSwitches.Add(sw, new object());
                sw.Toggled += (s, isOn) =>
                {
                    if (s is IosLiquidSwitch { Tag: RosterItemViewModel vm })
                    {
                        ToggleLgItemExcluded(vm, !isOn);
                    }
                };
            }

            sw.ApplyTheme(isDark);
            if (animate) sw.IsOn = !item.IsExcluded;
            else sw.SetCheckedImmediate(!item.IsExcluded);
        }

        if (root.FindName("LgRowDeleteBtn") is IosGlassPillButton delBtn)
        {
            delBtn.Tag = item;
            if (!_wiredLgDeleteButtons.TryGetValue(delBtn, out _))
            {
                _wiredLgDeleteButtons.Add(delBtn, new object());
                delBtn.Click += (s, _) =>
                {
                    if (s is IosGlassPillButton { Tag: RosterItemViewModel vm })
                    {
                        DeleteRosterItem(vm);
                    }
                };
            }

            delBtn.ApplyTheme(isDark);
            if (root.FindName("LgRowDeleteIcon") is FontIcon delIcon)
            {
                delIcon.Foreground = _lgSecondaryInk;
            }
        }
    }

#if INCLUDE_CI_TOOLS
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
