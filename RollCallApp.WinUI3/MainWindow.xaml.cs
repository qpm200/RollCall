using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RollCallApp.WinUI3.Helpers;
using RollCallCore;
using Windows.System;
using Windows.UI;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
{
    private const int WindowWidthDip = 520;
    private const int WindowHeightDip = 122;
    private const string HomepageUrl = "http://hi.baidu.com/penglaoshi";
    private const string InitialDisplayText = "准备点名";
    private const string DefaultWindowTitle = "随机点名助手";

    private static readonly string[] DefaultStudents =
    [
        "张三", "李四", "王五", "赵六", "钱七", "孙八", "周九", "吴十"
    ];

    private static readonly SolidColorBrush RollingButtonBackground = new(Color.FromArgb(255, 209, 52, 56));
    private static readonly SolidColorBrush RollingButtonForeground = new(Colors.White);

    private readonly IRollCallService _rollService;
    private readonly IRosterStore _rosterStore;
    private readonly EdgeAutoHideController _edgeAutoHide;

    private string _rosterFilePath;
    private Encoding _rosterEncoding = new UTF8Encoding(false);
    private string _rosterNewLine = "\r\n";
    private bool _rosterFileExists;
    private bool _isSecondaryWindowOpen;
    private bool _isClosed;

    private MenuFlyout? _contextMenu;
    private MenuFlyout? _moreMenu;

    public MainWindow(IRollCallService rollService, IRosterStore rosterStore)
    {
        ArgumentNullException.ThrowIfNull(rollService);
        ArgumentNullException.ThrowIfNull(rosterStore);

        _rollService = rollService;
        _rosterStore = rosterStore;
        _rosterFilePath = RosterPathResolver.ResolveInitialRosterPath();

        InitializeComponent();

        Title = DefaultWindowTitle;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        LoadTitleBarIcon();
        WindowHelper.ConfigureFixedWindow(this, WindowWidthDip, WindowHeightDip, alwaysOnTop: true);

        _contextMenu = CreateContextMenu();
        _moreMenu = CreateContextMenu();
        RootGrid.ContextFlyout = _contextMenu;
        MoreButton.Flyout = _moreMenu;

        var app = (App)Application.Current;
        app.ThemeChanged += OnAppThemeChanged;
        WindowHelper.ApplyTheme(this, RootGrid, app.CurrentTheme);
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_isClosed)
            {
                WindowHelper.ApplyTheme(this, RootGrid, ((App)Application.Current).CurrentTheme);
            }
        };

        _rollService.NameChanged += OnNameChangedFromCore;
        LoadRosterFromDisk();

        _edgeAutoHide = new EdgeAutoHideController(this);
        _edgeAutoHide.Start();

        Closed += OnWindowClosed;
    }

    private void LoadTitleBarIcon()
    {
        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath))
            {
                TitleBarIcon.Source = new BitmapImage(new Uri(iconPath));
            }
        }
        catch
        {
        }
    }

    private MenuFlyout CreateContextMenu()
    {
        var menu = new MenuFlyout();

        var manageItem = new MenuFlyoutItem
        {
            Text = "名册管理...",
            Icon = new FontIcon { Glyph = "\uE8FD" }
        };
        manageItem.Click += OnManageRosterClick;

        var changeTitleItem = new MenuFlyoutItem
        {
            Text = "改变标题",
            Icon = new FontIcon { Glyph = "\uE70F" }
        };
        changeTitleItem.Click += OnChangeTitleClick;

        var themeSub = new MenuFlyoutSubItem
        {
            Text = "深浅主题",
            Icon = new FontIcon { Glyph = "\uE706" }
        };

        var followSystem = new RadioMenuFlyoutItem { Text = "跟随系统", GroupName = "Theme", Tag = ElementTheme.Default };
        var lightItem = new RadioMenuFlyoutItem { Text = "浅色", GroupName = "Theme", Tag = ElementTheme.Light };
        var darkItem = new RadioMenuFlyoutItem { Text = "深色", GroupName = "Theme", Tag = ElementTheme.Dark };

        followSystem.Click += OnThemeMenuItemClick;
        lightItem.Click += OnThemeMenuItemClick;
        darkItem.Click += OnThemeMenuItemClick;

        themeSub.Items.Add(followSystem);
        themeSub.Items.Add(lightItem);
        themeSub.Items.Add(darkItem);

        var homepageItem = new MenuFlyoutItem
        {
            Text = "作者主页",
            Icon = new FontIcon { Glyph = "\uE8A7" }
        };
        homepageItem.Click += OnHomepageClick;

        menu.Items.Add(manageItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(changeTitleItem);
        menu.Items.Add(themeSub);
        menu.Items.Add(homepageItem);

        menu.Opening += (_, _) =>
        {
            ElementTheme current = ((App)Application.Current).CurrentTheme;
            followSystem.IsChecked = current == ElementTheme.Default;
            lightItem.IsChecked = current == ElementTheme.Light;
            darkItem.IsChecked = current == ElementTheme.Dark;
        };

        return menu;
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        if (!_isClosed)
        {
            WindowHelper.ApplyTheme(this, RootGrid, theme);
        }
    }

    private void OnThemeMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: ElementTheme theme })
        {
            ((App)Application.Current).SetTheme(theme);
        }
    }

    private void LoadRosterFromDisk()
    {
        RosterFileData fileData = _rosterStore.LoadRoster(_rosterFilePath);
        _rosterEncoding = fileData.DetectedEncoding;
        _rosterNewLine = fileData.NewLine;
        _rosterFileExists = fileData.FileExists;

        if (fileData.Entries.Length > 0)
        {
            _rollService.LoadRoster(fileData.Entries);
        }

        if (_rollService.TotalRosterCount == 0)
        {
            _rollService.LoadNames(DefaultStudents);
        }

        UpdateRosterCountBadge();
    }

    private void UpdateRosterCountBadge()
    {
        RosterCountText.Text = $"{_rollService.NameCount}/{_rollService.TotalRosterCount}";
    }

    private void UpdateActionButtonState(bool isRolling)
    {
        if (isRolling)
        {
            ActionButton.Content = "停";
            ActionButton.Background = RollingButtonBackground;
            ActionButton.Foreground = RollingButtonForeground;
        }
        else
        {
            ActionButton.Content = "点";
            ActionButton.ClearValue(Control.BackgroundProperty);
            ActionButton.ClearValue(Control.ForegroundProperty);
        }
    }

    private void OnNameChangedFromCore(string name)
    {
        if (_isClosed || string.IsNullOrEmpty(name))
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed)
            {
                DisplayNameText.Text = name;
            }
        });
    }

    private void OnActionButtonClick(object sender, RoutedEventArgs e)
    {
        ToggleRolling();
    }

    private void OnRootGridKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Space && e.OriginalSource is not Button)
        {
            ToggleRolling();
            e.Handled = true;
        }
    }

    private void ToggleRolling()
    {
        if (_rollService.IsRolling)
        {
            _rollService.StopRolling();
            UpdateActionButtonState(false);
            return;
        }

        if (_rollService.NameCount == 0)
        {
            _ = ShowEmptyRosterAlertAsync();
            return;
        }

        _rollService.StartRolling();
        UpdateActionButtonState(_rollService.IsRolling);
    }

    private async Task ShowEmptyRosterAlertAsync()
    {
        if (_isSecondaryWindowOpen || _isClosed)
        {
            return;
        }

        string text = _rollService.TotalRosterCount > 0
            ? "当前所有学生均已被划掉，请在“名册管理”中恢复后再点名。"
            : "学生名单为空，请先检查名单文件。";
        DisplayNameText.Text = "暂无可抽";
        ToolTipService.SetToolTip(DisplayNameText, text);

        if (_rollService.TotalRosterCount > 0)
        {
            await OpenRosterManagerAsync(text);
        }
    }

    private async void OnManageRosterClick(object sender, RoutedEventArgs e)
    {
        await OpenRosterManagerAsync(null);
    }

    private async Task OpenRosterManagerAsync(string? noticeMessage)
    {
        if (_isSecondaryWindowOpen || _isClosed)
        {
            return;
        }

        if (_rollService.IsRolling)
        {
            _rollService.StopRolling();
            UpdateActionButtonState(false);
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var managerWindow = new RosterManagerWindow(
                this,
                _rollService.GetRoster(),
                _rosterFilePath,
                _rosterFileExists,
                noticeMessage);

            RosterEntry[]? updated = await managerWindow.ShowAndWaitAsync();
            if (updated is null)
            {
                return;
            }

            _rollService.LoadRoster(updated);
            UpdateRosterCountBadge();

            if (DisplayNameText.Text != InitialDisplayText &&
                (_rollService.NameCount == 0 || !updated.Any(entry => !entry.IsExcluded && entry.Name == DisplayNameText.Text)))
            {
                DisplayNameText.Text = InitialDisplayText;
                ToolTipService.SetToolTip(DisplayNameText, null);
            }

            SaveRosterWithFallback(updated);
        }
        finally
        {
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void SaveRosterWithFallback(RosterEntry[] updated)
    {
        try
        {
            _rosterStore.SaveRoster(_rosterFilePath, updated, _rosterEncoding, _rosterNewLine);
            _rosterFileExists = true;
            return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            string exeDirPath = RosterPathResolver.GetExecutableDirectoryFilePath();
            string localFallbackPath = RosterPathResolver.GetLocalAppDataFilePath();

            if (string.Equals(_rosterFilePath, exeDirPath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    _rosterStore.SaveRoster(localFallbackPath, updated, _rosterEncoding, _rosterNewLine);
                    _rosterFilePath = localFallbackPath;
                    _rosterFileExists = true;
                    ToolTipService.SetToolTip(RosterCountText, $"安装目录只读，名单已保存至：{localFallbackPath}");
                    return;
                }
                catch
                {
                }
            }

            ToolTipService.SetToolTip(RosterCountText, $"名册已在当前会话生效，但写回文件失败：{ex.Message}");
        }
    }

    private async void OnChangeTitleClick(object sender, RoutedEventArgs e)
    {
        if (_isSecondaryWindowOpen || _isClosed)
        {
            return;
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var dialog = new ChangeTitleWindow(this, Title);
            string? newTitle = await dialog.ShowAndWaitAsync();
            if (newTitle is not null)
            {
                Title = newTitle;
                TitleBarText.Text = newTitle;
            }
        }
        finally
        {
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void OnHomepageClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(HomepageUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        _edgeAutoHide.Dispose();
        _rollService.NameChanged -= OnNameChangedFromCore;
        ((App)Application.Current).ThemeChanged -= OnAppThemeChanged;
        _rollService.StopRolling();
    }
}
