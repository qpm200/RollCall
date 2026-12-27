using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using RollCallApp.WinUI3.Helpers;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace RollCallApp.WinUI3.Setup;

public sealed partial class InstallerWindow : Window
{
    private void OnInstallPathTextChanged(object sender, TextChangedEventArgs e)
    {
        string text = InstallPathBox.Text.Trim();
        bool isDefault = string.Equals(text, InstallerEngine.PreferredDefaultInstallDirectory, StringComparison.OrdinalIgnoreCase);
        ResetPathButton.Visibility = isDefault ? Visibility.Collapsed : Visibility.Visible;
        PathErrorPill.Visibility = Visibility.Collapsed;
    }

    private void OnResetPathClick(object sender, RoutedEventArgs e)
    {
        InstallPathBox.Text = InstallerEngine.PreferredDefaultInstallDirectory;
        PathErrorPill.Visibility = Visibility.Collapsed;
    }

    private async void OnBrowsePathClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string? picked = await NativeFileDialog.PickFolderAsync(this);
            if (_isClosed || string.IsNullOrWhiteSpace(picked))
            {
                return;
            }

            string trimmed = picked.TrimEnd('\\', '/');
            string leafName = Path.GetFileName(trimmed);
            if (!string.Equals(leafName, InstallerEngine.AppShortName, StringComparison.OrdinalIgnoreCase))
            {
                trimmed = Path.Combine(trimmed, InstallerEngine.AppShortName);
            }

            InstallPathBox.Text = trimmed;
        }
        catch (Exception ex)
        {
            AppLogger.Error("InstallerWindow.BrowsePath", "Failed to pick installation folder.", ex);
        }
    }

    private void ToggleDesktopShortcut()
    {
        _createDesktopShortcut = !_createDesktopShortcut;
        SyncOptionTilesVisual();
    }

    private void ToggleStartMenuShortcut()
    {
        _createStartMenuShortcut = !_createStartMenuShortcut;
        SyncOptionTilesVisual();
    }

    private void OnDesktopTilePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        ToggleDesktopShortcut();
        e.Handled = true;
    }

    private void OnDesktopTileKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Space or VirtualKey.Enter)
        {
            ToggleDesktopShortcut();
            e.Handled = true;
        }
    }

    private void OnStartMenuTilePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        ToggleStartMenuShortcut();
        e.Handled = true;
    }

    private void OnStartMenuTileKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Space or VirtualKey.Enter)
        {
            ToggleStartMenuShortcut();
            e.Handled = true;
        }
    }

    private void SyncOptionTilesVisual()
    {
        ApplyTileVisual(OptDesktopBorder, OptDesktopCheck, OptDesktopTile, _createDesktopShortcut);
        ApplyTileVisual(OptStartMenuBorder, OptStartMenuCheck, OptStartMenuTile, _createStartMenuShortcut);
    }

    private void ApplyTileVisual(Border border, Border checkBadge, UIElement tile, bool selected)
    {
        border.BorderBrush = selected ? _accentBlueBrush : _tileIdleBorderBrush;
        border.BorderThickness = new Thickness(selected ? 2.2 : 1.0);
        checkBadge.Background = selected ? _accentBlueBrush : _tileIdleBadgeBrush;
        checkBadge.Opacity = selected ? 1.0 : 0.45;
        tile.Opacity = selected ? 1.0 : 0.74;
    }

    private void OnRosterUrlTextChanged(object sender, TextChangedEventArgs e)
    {
        string current = RosterUrlBox.Text.Trim();
        if (!string.Equals(current, _loadedRosterInput, StringComparison.Ordinal))
        {
            _customRosterBytes = null;
            _loadedRosterInput = string.Empty;
            RosterStatusPill.Visibility = Visibility.Collapsed;
        }
    }

    private void OnRosterUrlBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = FetchRosterUrlAsync();
        }
    }

    private void OnFetchUrlClick(object sender, RoutedEventArgs e)
    {
        _ = FetchRosterUrlAsync();
    }

    private async Task<bool> FetchRosterUrlAsync()
    {
        string url = RosterUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            _customRosterBytes = null;
            _loadedRosterInput = string.Empty;
            RosterStatusPill.Visibility = Visibility.Collapsed;
            return true;
        }

        if (File.Exists(url))
        {
            return LoadLocalIntoState(url);
        }

        ShowRosterStatus("loading", "检测中…");
        FetchUrlButton.IsEnabled = false;
        PickLocalTxtButton.IsEnabled = false;
        CancellationTokenSource cts = BeginOperationCts();
        try
        {
            RosterPreviewResult result = await InstallerEngine.FetchRosterFromUrlAsync(url, cts.Token);
            if (_isClosed || !string.Equals(RosterUrlBox.Text.Trim(), url, StringComparison.Ordinal))
            {
                return false;
            }

            if (result.Success)
            {
                _customRosterBytes = result.RawBytes;
                _loadedRosterInput = url;
                ShowRosterStatus("ok", result.StatusText);
                return true;
            }

            _customRosterBytes = null;
            _loadedRosterInput = string.Empty;
            ShowRosterStatus("error", result.StatusText);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("InstallerWindow.FetchRoster", $"Failed to fetch roster URL '{url}'.", ex);
            if (!_isClosed)
            {
                _customRosterBytes = null;
                _loadedRosterInput = string.Empty;
                ShowRosterStatus("error", "无法获取该名单链接");
            }

            return false;
        }
        finally
        {
            EndOperationCts(cts);
            if (!_isClosed)
            {
                FetchUrlButton.IsEnabled = true;
                PickLocalTxtButton.IsEnabled = true;
            }
        }
    }

    private async void OnPickLocalTxtClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string? filePath = await NativeFileDialog.PickTextFileAsync(this);
            if (_isClosed || string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }

            CancelActiveOperation();
            string trimmed = filePath.Trim();
            RosterPreviewResult result = InstallerEngine.LoadRosterFromLocalFile(trimmed);
            if (result.Success)
            {
                _loadedRosterInput = trimmed;
                _customRosterBytes = result.RawBytes;
                RosterUrlBox.Text = trimmed;
                ShowRosterStatus("ok", result.StatusText);
            }
            else
            {
                _loadedRosterInput = string.Empty;
                _customRosterBytes = null;
                RosterUrlBox.Text = trimmed;
                ShowRosterStatus("error", result.StatusText);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("InstallerWindow.PickTxt", "Failed to pick local roster TXT.", ex);
        }
    }

    private void ShowRosterStatus(string kind, string text)
    {
        RosterStatusText.Text = text;
        RosterStatusPill.Visibility = Visibility.Visible;

        if (kind == "ok")
        {
            RosterStatusPill.Background = new SolidColorBrush(Color.FromArgb(255, 236, 253, 243));
            RosterStatusPill.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 187, 229, 200));
            RosterStatusText.Foreground = new SolidColorBrush(Color.FromArgb(255, 16, 124, 65));
        }
        else if (kind == "error")
        {
            RosterStatusPill.Background = new SolidColorBrush(Color.FromArgb(255, 254, 242, 242));
            RosterStatusPill.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 246, 200, 200));
            RosterStatusText.Foreground = new SolidColorBrush(Color.FromArgb(255, 196, 43, 28));
        }
        else
        {
            RosterStatusPill.Background = new SolidColorBrush(Colors.White);
            RosterStatusPill.BorderBrush = new SolidColorBrush(Color.FromArgb(40, 0, 103, 192));
            RosterStatusText.Foreground = new SolidColorBrush(Color.FromArgb(255, 0, 103, 192));
        }
    }

    private void ToggleLaunchAfterInstall()
    {
        _launchAfterInstall = !_launchAfterInstall;
        SyncSwitchVisual(LaunchSwitchTrack, LaunchSwitchThumbTx, _launchAfterInstall, animate: true);
        UpdateFooterButtons();
    }

    private void OnLaunchNowPillPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        ToggleLaunchAfterInstall();
        e.Handled = true;
    }

    private void OnLaunchNowPillKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Space or VirtualKey.Enter)
        {
            ToggleLaunchAfterInstall();
            e.Handled = true;
        }
    }

    private void ToggleKeepRosterOnUninstall()
    {
        _keepRosterOnUninstall = !_keepRosterOnUninstall;
        SyncSwitchVisual(KeepRosterSwitchTrack, KeepRosterThumbTx, _keepRosterOnUninstall, animate: true);
    }

    private void OnKeepRosterPillPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        ToggleKeepRosterOnUninstall();
        e.Handled = true;
    }

    private void OnKeepRosterPillKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Space or VirtualKey.Enter)
        {
            ToggleKeepRosterOnUninstall();
            e.Handled = true;
        }
    }

    private static void SyncSwitchVisual(Border track, TranslateTransform thumbTx, bool isOn, bool animate)
    {
        track.Background = new SolidColorBrush(isOn
            ? Color.FromArgb(255, 0, 103, 192)
            : Color.FromArgb(255, 216, 224, 236));
        double targetX = isOn ? 20.0 : 0.0;
        if (animate)
        {
            var sb = new Storyboard();
            AddDoubleAnim(sb, thumbTx, "X", thumbTx.X, targetX, 260, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 });
            sb.Begin();
        }
        else
        {
            thumbTx.X = targetX;
        }
    }

    private void OnInteractiveTilePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { RenderTransform: CompositeTransform tx })
        {
            var sb = new Storyboard();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            AddDoubleAnim(sb, tx, "TranslateY", tx.TranslateY, -5.0, 220, ease);
            AddDoubleAnim(sb, tx, "ScaleX", tx.ScaleX, 1.025, 220, ease);
            AddDoubleAnim(sb, tx, "ScaleY", tx.ScaleY, 1.025, 220, ease);
            sb.Begin();
        }
    }

    private void OnInteractiveTilePointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { RenderTransform: CompositeTransform tx })
        {
            var sb = new Storyboard();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            AddDoubleAnim(sb, tx, "TranslateY", tx.TranslateY, 0.0, 220, ease);
            AddDoubleAnim(sb, tx, "ScaleX", tx.ScaleX, 1.0, 220, ease);
            AddDoubleAnim(sb, tx, "ScaleY", tx.ScaleY, 1.0, 220, ease);
            sb.Begin();
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_currentStep > 0 && !_isInstalling && !_isBusyAction)
        {
            TransitionToStep(_currentStep - 1);
        }
    }

    private void OnSkipClick(object sender, RoutedEventArgs e)
    {
        if (_isBusyAction)
        {
            return;
        }

        CancelActiveOperation();
        _customRosterBytes = null;
        _loadedRosterInput = string.Empty;
        RosterUrlBox.Text = string.Empty;
        RosterStatusPill.Visibility = Visibility.Collapsed;
        TransitionToStep(3);
    }

    private async void OnPrimaryActionClick(object sender, RoutedEventArgs e)
    {
        if (_isBusyAction || _isClosed)
        {
            return;
        }

        _isBusyAction = true;
        try
        {
            if (_uninstallMode)
            {
                if (_uninstallDone)
                {
                    Close();
                    return;
                }

                _isUninstalling = true;
                PrimaryActionButton.IsEnabled = false;
                CloseOrbButton.IsEnabled = false;
                (bool ok, string? err) = await InstallerEngine.UninstallAsync(
                    AppContext.BaseDirectory,
                    _keepRosterOnUninstall);
                _isUninstalling = false;
                if (_isClosed) return;

                CloseOrbButton.IsEnabled = true;
                if (ok)
                {
                    _uninstallDone = true;
                    UninstallTitle.Text = "已卸载";
                    UninstallTitleShadow.Text = "已卸载";
                    KeepRosterPill.Visibility = Visibility.Collapsed;
                    UpdateFooterButtons();
                }
                else
                {
                    UninstallTitle.Text = $"卸载失败：{err}";
                    UninstallTitleShadow.Text = UninstallTitle.Text;
                    PrimaryActionButton.IsEnabled = true;
                }

                return;
            }

            if (_currentStep == 0)
            {
                string rawPath = string.IsNullOrWhiteSpace(InstallPathBox.Text)
                    ? InstallerEngine.DefaultInstallDirectory
                    : InstallPathBox.Text.Trim();
                if (!InstallerEngine.ValidateInstallDirectory(rawPath, out string normalizedPath, out string? pathErr))
                {
                    PathErrorText.Text = pathErr ?? "安装路径无效";
                    PathErrorPill.Visibility = Visibility.Visible;
                    return;
                }

                PathErrorPill.Visibility = Visibility.Collapsed;
                InstallPathBox.Text = normalizedPath;
                TransitionToStep(1);
                return;
            }

            if (_currentStep == 2)
            {
                string urlOrPath = RosterUrlBox.Text.Trim();
                if (!string.IsNullOrWhiteSpace(urlOrPath) &&
                    (_customRosterBytes is null || !string.Equals(urlOrPath, _loadedRosterInput, StringComparison.Ordinal)))
                {
                    PrimaryActionButton.IsEnabled = false;
                    bool fetched = File.Exists(urlOrPath)
                        ? LoadLocalIntoState(urlOrPath)
                        : await FetchRosterUrlAsync();
                    if (_isClosed) return;
                    PrimaryActionButton.IsEnabled = true;
                    if (!fetched)
                    {
                        return;
                    }
                }

                TransitionToStep(3);
                return;
            }

            if (_currentStep < 4)
            {
                TransitionToStep(_currentStep + 1);
                return;
            }

            if (_launchAfterInstall && !string.IsNullOrWhiteSpace(_installedExePath) && File.Exists(_installedExePath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = _installedExePath,
                        WorkingDirectory = Path.GetDirectoryName(_installedExePath) ?? string.Empty,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    AppLogger.Error("InstallerWindow.LaunchApp", "Failed to launch installed app.", ex);
                }
            }

            Close();
        }
        catch (Exception ex)
        {
            AppLogger.Error("InstallerWindow.PrimaryAction", "Unexpected error in OnPrimaryActionClick.", ex);
            _isUninstalling = false;
            if (!_isClosed)
            {
                PrimaryActionButton.IsEnabled = true;
                CloseOrbButton.IsEnabled = !_isInstalling;
            }
        }
        finally
        {
            _isBusyAction = false;
        }
    }

    private bool LoadLocalIntoState(string filePath)
    {
        string trimmed = filePath.Trim();
        RosterPreviewResult res = InstallerEngine.LoadRosterFromLocalFile(trimmed);
        if (res.Success)
        {
            _loadedRosterInput = trimmed;
            _customRosterBytes = res.RawBytes;
            ShowRosterStatus("ok", res.StatusText);
            return true;
        }

        _loadedRosterInput = string.Empty;
        _customRosterBytes = null;
        ShowRosterStatus("error", res.StatusText);
        return false;
    }

}
