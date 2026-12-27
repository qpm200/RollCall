using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RollCallApp.WinUI3.Helpers;

internal sealed class MainWindowMenuBindings
{
    public required string AppVersion { get; init; }
    public required RoutedEventHandler OnManageRoster { get; init; }
    public required RoutedEventHandler OnLeaderboard { get; init; }
    public required RoutedEventHandler OnChangeTitle { get; init; }
    public required Action<bool> OnSetAutoExcludeMode { get; init; }
    public required RoutedEventHandler OnTogglePin { get; init; }
    public required Action<bool> OnSetAutoHideEnabled { get; init; }
    public required Action<bool> OnSetReelAnimationEnabled { get; init; }
    public required RoutedEventHandler OnSelectTheme { get; init; }
    public required RoutedEventHandler OnSelectBackdropMaterial { get; init; }
    public required RoutedEventHandler OnNewUpdateBanner { get; init; }
    public required RoutedEventHandler OnCheckUpdate { get; init; }
    public required RoutedEventHandler OnHomepage { get; init; }
    public required Action OnMenuOpening { get; init; }
    public required Action OnMenuClosed { get; init; }

    public required Func<UpdateReleaseInfo?> GetAvailableUpdate { get; init; }
    public required Func<bool> IsDrawAndExcludeEnabled { get; init; }
    public required Func<bool> IsAlwaysOnTop { get; init; }
    public required Func<bool> IsEdgeAutoHideEnabled { get; init; }
    public required Func<bool> IsReelAnimationEnabled { get; init; }
    public required Func<ElementTheme> GetCurrentTheme { get; init; }
    public required Func<AppBackdropMaterial> GetCurrentBackdropMaterial { get; init; }
}

internal static class MainWindowMenuFactory
{
    public static MenuFlyout Create(MainWindowMenuBindings bindings)
    {
        var menu = new MenuFlyout();

        var manageItem = new MenuFlyoutItem
        {
            Text = "名册管理...",
            Icon = new FontIcon { Glyph = "\uE8FD" },
            KeyboardAcceleratorTextOverride = "Ctrl+M"
        };
        manageItem.Click += bindings.OnManageRoster;

        var leaderboardItem = new MenuFlyoutItem
        {
            Text = "点名排行榜...",
            Icon = new FontIcon { Glyph = "\uE734" },
            KeyboardAcceleratorTextOverride = "Ctrl+R"
        };
        leaderboardItem.Click += bindings.OnLeaderboard;

        var changeTitleItem = new MenuFlyoutItem
        {
            Text = "修改标题...",
            Icon = new FontIcon { Glyph = "\uE70F" },
            KeyboardAcceleratorTextOverride = "Ctrl+T"
        };
        changeTitleItem.Click += bindings.OnChangeTitle;

        var autoExcludeItem = new ToggleMenuFlyoutItem
        {
            Text = "抽一个划掉一个",
            Icon = new FontIcon { Glyph = "\uE9D5" },
            IsChecked = bindings.IsDrawAndExcludeEnabled()
        };
        autoExcludeItem.Click += (_, _) => bindings.OnSetAutoExcludeMode(autoExcludeItem.IsChecked);

        var pinItem = new ToggleMenuFlyoutItem
        {
            Text = "窗口始终置顶",
            Icon = new FontIcon { Glyph = "\uE718" },
            KeyboardAcceleratorTextOverride = "Alt+P",
            IsChecked = bindings.IsAlwaysOnTop()
        };
        pinItem.Click += bindings.OnTogglePin;

        var autoHideItem = new ToggleMenuFlyoutItem
        {
            Text = "贴边自动隐藏",
            Icon = new FontIcon { Glyph = "\uE89F" },
            IsChecked = bindings.IsEdgeAutoHideEnabled()
        };
        autoHideItem.Click += (_, _) => bindings.OnSetAutoHideEnabled(autoHideItem.IsChecked);

        var reelAnimItem = new ToggleMenuFlyoutItem
        {
            Text = "滚轮抽取动画",
            Icon = new FontIcon { Glyph = "\uE895" },
            IsChecked = bindings.IsReelAnimationEnabled()
        };
        reelAnimItem.Click += (_, _) => bindings.OnSetReelAnimationEnabled(reelAnimItem.IsChecked);

        var themeSub = new MenuFlyoutSubItem
        {
            Text = "外观主题",
            Icon = new FontIcon { Glyph = "\uE790" }
        };

        var followSystem = new RadioMenuFlyoutItem { Text = "跟随系统", GroupName = "Theme", Tag = ElementTheme.Default };
        var lightItem = new RadioMenuFlyoutItem { Text = "浅色", GroupName = "Theme", Tag = ElementTheme.Light };
        var darkItem = new RadioMenuFlyoutItem { Text = "深色", GroupName = "Theme", Tag = ElementTheme.Dark };

        followSystem.Click += bindings.OnSelectTheme;
        lightItem.Click += bindings.OnSelectTheme;
        darkItem.Click += bindings.OnSelectTheme;

        themeSub.Items.Add(followSystem);
        themeSub.Items.Add(lightItem);
        themeSub.Items.Add(darkItem);

        var backdropSub = new MenuFlyoutSubItem
        {
            Text = "背景材质",
            Icon = new FontIcon { Glyph = "\uE81E" }
        };

        var micaItem = new RadioMenuFlyoutItem { Text = "云母（默认）", GroupName = "Backdrop", Tag = AppBackdropMaterial.Mica };
        var acrylicItem = new RadioMenuFlyoutItem { Text = "亚克力毛玻璃", GroupName = "Backdrop", Tag = AppBackdropMaterial.Acrylic };
        var acrylicThinItem = new RadioMenuFlyoutItem { Text = "轻薄毛玻璃", GroupName = "Backdrop", Tag = AppBackdropMaterial.AcrylicThin };

        micaItem.Click += bindings.OnSelectBackdropMaterial;
        acrylicItem.Click += bindings.OnSelectBackdropMaterial;
        acrylicThinItem.Click += bindings.OnSelectBackdropMaterial;

        backdropSub.Items.Add(micaItem);
        backdropSub.Items.Add(acrylicItem);
        backdropSub.Items.Add(acrylicThinItem);

        var newUpdateItem = new MenuFlyoutItem
        {
            Text = "发现新版本",
            Icon = new FontIcon { Glyph = "\uE896" },
            Visibility = Visibility.Collapsed
        };
        newUpdateItem.Click += bindings.OnNewUpdateBanner;

        var newUpdateSep = new MenuFlyoutSeparator { Visibility = Visibility.Collapsed };

        var checkUpdateItem = new MenuFlyoutItem
        {
            Text = $"检查更新... (v{bindings.AppVersion})",
            Icon = new FontIcon { Glyph = "\uE777" }
        };
        checkUpdateItem.Click += bindings.OnCheckUpdate;

        var homepageItem = new MenuFlyoutItem
        {
            Text = "作者 GitHub",
            Icon = new FontIcon { Glyph = "\uE8A7" }
        };
        homepageItem.Click += bindings.OnHomepage;

        menu.Items.Add(newUpdateItem);
        menu.Items.Add(newUpdateSep);
        menu.Items.Add(manageItem);
        menu.Items.Add(leaderboardItem);
        menu.Items.Add(changeTitleItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(autoExcludeItem);
        menu.Items.Add(pinItem);
        menu.Items.Add(autoHideItem);
        menu.Items.Add(reelAnimItem);
        menu.Items.Add(themeSub);
        menu.Items.Add(backdropSub);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(checkUpdateItem);
        menu.Items.Add(homepageItem);

        menu.Opening += (_, _) =>
        {
            bindings.OnMenuOpening();
            UpdateReleaseInfo? available = bindings.GetAvailableUpdate();
            if (available is not null)
            {
                newUpdateItem.Text = $"发现新版本 {available.TagName}";
                newUpdateItem.Visibility = Visibility.Visible;
                newUpdateSep.Visibility = Visibility.Visible;
            }
            else
            {
                newUpdateItem.Visibility = Visibility.Collapsed;
                newUpdateSep.Visibility = Visibility.Collapsed;
            }

            autoExcludeItem.IsChecked = bindings.IsDrawAndExcludeEnabled();
            pinItem.IsChecked = bindings.IsAlwaysOnTop();
            autoHideItem.IsChecked = bindings.IsEdgeAutoHideEnabled();
            reelAnimItem.IsChecked = bindings.IsReelAnimationEnabled();

            ElementTheme current = bindings.GetCurrentTheme();
            followSystem.IsChecked = current == ElementTheme.Default;
            lightItem.IsChecked = current == ElementTheme.Light;
            darkItem.IsChecked = current == ElementTheme.Dark;

            AppBackdropMaterial currentBackdrop = bindings.GetCurrentBackdropMaterial();
            micaItem.IsChecked = currentBackdrop == AppBackdropMaterial.Mica;
            acrylicItem.IsChecked = currentBackdrop == AppBackdropMaterial.Acrylic;
            acrylicThinItem.IsChecked = currentBackdrop == AppBackdropMaterial.AcrylicThin;
        };

        menu.Closed += (_, _) => bindings.OnMenuClosed();

        return menu;
    }
}
