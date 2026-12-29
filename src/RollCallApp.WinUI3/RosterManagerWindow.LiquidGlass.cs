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

public sealed partial class RosterManagerWindow : Window
{
    private readonly ConditionalWeakTable<IosLiquidSwitch, object> _wiredLgSwitches = new();
    private readonly ConditionalWeakTable<IosGlassPillButton, object> _wiredLgDeleteButtons = new();

    private bool IsLiquidGlassStyle => _activeStyle == AppUiStyle.LiquidGlass;

    private void InitializeLiquidGlassControls()
    {
        TransparentWindowHelper.AttachEmptySpaceDrag(this, LgTopBar);
        LgSheetBackdrop.AttachWindow(this);

        LgImportBtn.Click += (_, _) => OnImportRosterClick(LgImportBtn, new RoutedEventArgs());
        LgOpenFolderBtn.Click += (_, _) => OnOpenRosterFileLocationClick(LgOpenFolderBtn, new RoutedEventArgs());
        LgCloseBtn.Click += (_, _) => CancelAndClose();
        LgSaveBtn.Click += (_, _) => SaveAndClose();
        LgAddStudentBtn.Click += (_, _) => AddStudentsFromInput();
        LgRestoreAllBtn.Click += (_, _) => OnRestoreAllClick(LgRestoreAllBtn, new RoutedEventArgs());
        LgExcludeAllBtn.Click += (_, _) => OnExcludeAllClick(LgExcludeAllBtn, new RoutedEventArgs());
        LgClearFilterBtn.Click += (_, _) => OnClearFilterClick(LgClearFilterBtn, new RoutedEventArgs());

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
        LgFilterDock.Cleanup();
        LgSheetBackdrop.Cleanup();
    }

    private void OnLiquidGlassRefractionChanged(bool _)
    {
        if (!_resultSet)
        {
            ApplyLiquidGlassBrushes();
        }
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
        LgFilterDock.ApplyTheme(isDark);

        var primaryInk = new SolidColorBrush(isDark ? Color.FromArgb(245, 250, 252, 255) : Color.FromArgb(236, 18, 24, 38));
        var secondaryInk = new SolidColorBrush(isDark ? Color.FromArgb(182, 212, 222, 240) : Color.FromArgb(172, 46, 56, 76));
        var accentInk = new SolidColorBrush(isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255));
        var redInk = new SolidColorBrush(isDark ? Color.FromArgb(255, 255, 92, 84) : Color.FromArgb(255, 226, 48, 38));
        var cardBg = new SolidColorBrush(isDark ? Color.FromArgb(62, 22, 26, 42) : Color.FromArgb(148, 255, 255, 255));
        var inputBg = new SolidColorBrush(isDark ? Color.FromArgb(72, 16, 20, 34) : Color.FromArgb(164, 255, 255, 255));
        var cardBorder = new SolidColorBrush(isDark ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(46, 20, 30, 50));

        LgTopTitle.Foreground = primaryInk;
        LgSubtitleText.Foreground = secondaryInk;

        LgImportBtn.ApplyTheme(isDark);
        LgImportIcon.Foreground = secondaryInk;
        LgOpenFolderBtn.ApplyTheme(isDark);
        LgOpenFolderIcon.Foreground = secondaryInk;
        LgCloseBtn.ApplyTheme(isDark);
        LgCloseIcon.Foreground = secondaryInk;

        if (LgNoticeBanner.Visibility == Visibility.Visible)
        {
            bool isWarn = NoticeInfoBar.Severity == InfoBarSeverity.Warning;
            LgNoticeBanner.Background = new SolidColorBrush(isWarn
                ? (isDark ? Color.FromArgb(78, 255, 69, 58) : Color.FromArgb(38, 255, 59, 48))
                : (isDark ? Color.FromArgb(72, 10, 132, 255) : Color.FromArgb(38, 0, 122, 255)));
            LgNoticeText.Foreground = isWarn ? redInk : accentInk;
        }

        LgKpiCard0.Background = cardBg;
        LgKpiCard0.BorderBrush = cardBorder;
        LgKpiLabel0.Foreground = secondaryInk;
        LgTotalCountText.Foreground = primaryInk;

        LgKpiCard1.Background = new SolidColorBrush(isDark ? Color.FromArgb(72, 10, 132, 255) : Color.FromArgb(42, 0, 122, 255));
        LgKpiCard1.BorderBrush = cardBorder;
        LgKpiLabel1.Foreground = accentInk;
        LgActiveCountText.Foreground = accentInk;

        LgKpiCard2.Background = cardBg;
        LgKpiCard2.BorderBrush = cardBorder;
        LgKpiLabel2.Foreground = secondaryInk;
        LgExcludedCountText.Foreground = redInk;

        LgSearchHost.Background = inputBg;
        LgSearchHost.BorderBrush = LgSearchBox.FocusState != FocusState.Unfocused ? accentInk : cardBorder;
        LgSearchIcon.Foreground = secondaryInk;
        LgSearchBox.Foreground = primaryInk;

        LgListCard.Background = cardBg;
        LgListCard.BorderBrush = cardBorder;
        LgAddBar.Background = inputBg;
        LgAddBar.BorderBrush = LgAddStudentTextBox.FocusState != FocusState.Unfocused ? accentInk : cardBorder;
        LgAddStudentTextBox.Foreground = primaryInk;
        LgAddStudentBtn.ApplyTheme(isDark);
        LgAddStudentText.Foreground = accentInk;

        LgEmptyStateText.Foreground = secondaryInk;
        LgClearFilterBtn.ApplyTheme(isDark);
        LgClearFilterText.Foreground = accentInk;

        LgRestoreAllBtn.ApplyTheme(isDark);
        LgRestoreAllText.Foreground = primaryInk;
        LgExcludeAllBtn.ApplyTheme(isDark);
        LgExcludeAllText.Foreground = redInk;
        LgSaveBtn.ApplyTheme(isDark);
        LgSaveText.Foreground = accentInk;

        foreach (RosterItemViewModel item in _visibleItems)
        {
            if (LgRosterListView.ContainerFromItem(item) is ListViewItem container &&
                container.ContentTemplateRoot is FrameworkElement root)
            {
                SyncLgRowVisuals(root, item, animateSwitch: false, isDark);
            }
        }
    }

    private void OnLgSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressFilterSync) return;
        _suppressFilterSync = true;
        SearchBox.Text = LgSearchBox.Text;
        Md3SearchBox.Text = LgSearchBox.Text;
        _suppressFilterSync = false;
        ApplyFilter();
    }

    private void OnLgSearchGotFocus(object sender, RoutedEventArgs e) => ApplyLiquidGlassBrushes();
    private void OnLgSearchLostFocus(object sender, RoutedEventArgs e) => ApplyLiquidGlassBrushes();
    private void OnLgAddGotFocus(object sender, RoutedEventArgs e) => ApplyLiquidGlassBrushes();
    private void OnLgAddLostFocus(object sender, RoutedEventArgs e) => ApplyLiquidGlassBrushes();

    private void OnLgRosterRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement root && root.DataContext is RosterItemViewModel item)
        {
            bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
            SyncLgRowVisuals(root, item, animateSwitch: false, isDark);
        }
    }

    private void OnLgRosterContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue &&
            args.Item is RosterItemViewModel item &&
            args.ItemContainer?.ContentTemplateRoot is FrameworkElement root)
        {
            bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
            SyncLgRowVisuals(root, item, animateSwitch: false, isDark);
        }
    }

    private void OnLgRosterItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not RosterItemViewModel item)
        {
            return;
        }

        ToggleLgItemExcluded(item, !item.IsExcluded);
    }

    private void ToggleLgItemExcluded(RosterItemViewModel item, bool excluded)
    {
        if (item.IsExcluded == excluded)
        {
            return;
        }

        item.IsExcluded = excluded;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, ((App)Application.Current).CurrentTheme);
        if (LgRosterListView.ContainerFromItem(item) is ListViewItem container &&
            container.ContentTemplateRoot is FrameworkElement root)
        {
            SyncLgRowVisuals(root, item, animateSwitch: true, isDark);
        }

        UpdateStats(animate: true);
        if (OnlyExcludedToggle.IsChecked == true && !item.IsExcluded)
        {
            _visibleItems.Remove(item);
            UpdateEmptyState(SearchBox.Text.Trim(), onlyExcluded: true);
        }
    }

    private void SyncLgRowVisuals(FrameworkElement root, RosterItemViewModel item, bool animateSwitch, bool isDark)
    {
        var primaryInk = new SolidColorBrush(isDark ? Color.FromArgb(245, 250, 252, 255) : Color.FromArgb(236, 18, 24, 38));
        var secondaryInk = new SolidColorBrush(isDark ? Color.FromArgb(172, 206, 216, 236) : Color.FromArgb(164, 52, 62, 82));
        var redInk = new SolidColorBrush(isDark ? Color.FromArgb(255, 255, 92, 84) : Color.FromArgb(255, 226, 48, 38));

        double textOpacity = item.IsExcluded ? 0.50 : 1.0;

        if (root.FindName("LgRowIndexText") is TextBlock idxText)
        {
            idxText.Foreground = secondaryInk;
            idxText.Opacity = textOpacity;
        }

        if (root.FindName("LgRowNameText") is TextBlock nameText)
        {
            nameText.Foreground = primaryInk;
            nameText.Opacity = textOpacity;
        }

        if (root.FindName("LgRowExcludedBadge") is Border badge)
        {
            badge.Visibility = item.IsExcluded ? Visibility.Visible : Visibility.Collapsed;
            badge.Background = new SolidColorBrush(isDark ? Color.FromArgb(72, 255, 69, 58) : Color.FromArgb(34, 255, 59, 48));
            if (root.FindName("LgRowExcludedText") is TextBlock badgeText)
            {
                badgeText.Foreground = redInk;
            }
        }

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
            if (animateSwitch)
            {
                sw.IsOn = !item.IsExcluded;
            }
            else
            {
                sw.SetCheckedImmediate(!item.IsExcluded);
            }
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
                delIcon.Foreground = secondaryInk;
            }
        }
    }

#if INCLUDE_CI_TOOLS
    internal void SetLiquidGlassPreviewWallpaper(bool enabled)
    {
        LgSheetBackdrop.SetPreviewWallpaper(enabled);
        ApplyLiquidGlassBrushes();
    }
#endif
}
