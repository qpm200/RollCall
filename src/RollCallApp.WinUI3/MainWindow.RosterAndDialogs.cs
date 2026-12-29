using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Setup;
using RollCallApp.WinUI3.ViewModels;
using RollCallCore;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
{
    private async Task ShowEmptyRosterAlertAsync()
    {
        if (_isSecondaryWindowOpen || _isClosed)
        {
            return;
        }

        if (_session.RosterReadBlocked)
        {
            ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
            return;
        }

        string text = _session.TotalRosterCount > 0
            ? "当前所有学生均已被划掉，请在“名册管理”中恢复后再点名。"
            : "学生名单为空，请先检查名单文件。";
        _session.SetStaticDisplayState(EmptyPoolDisplayText);
        ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
        ToolTipService.SetToolTip(NameCardBorder, text);

        if (_session.TotalRosterCount > 0)
        {
            await OpenRosterManagerAsync(text);
        }
    }

    // =========================================================================
    // MainWindow .txt Drag-and-Drop Roster Import & Child Dialogs
    // =========================================================================

    private void OnRootDragOver(object sender, DragEventArgs e)
    {
        if (_isSecondaryWindowOpen || _session.IsBusy)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "导入新名单 (.txt)";
            e.DragUIOverride.IsGlyphVisible = true;
            DropHintOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private void OnRootDragLeave(object sender, DragEventArgs e) =>
        DropHintOverlay.Visibility = Visibility.Collapsed;

    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        DropHintOverlay.Visibility = Visibility.Collapsed;
        if (_isSecondaryWindowOpen || _isClosed || _session.IsBusy)
        {
            return;
        }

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
                return;
            }

            await ConfirmAndImportRosterFromDropAsync(txtFile.Path);
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Drop", "Operation failed.", ex);
        }
    }

    private async Task ConfirmAndImportRosterFromDropAsync(string filePath)
    {
        if (_isSecondaryWindowOpen || _isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        RosterPreviewResult preview = InstallerEngine.LoadRosterFromLocalFile(filePath);
        if (!preview.Success || preview.Entries.Length == 0)
        {
            await ShowSaveErrorNoticeAsync($"无法导入该名单文件：{preview.StatusText}");
            return;
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var dialog = new ContentDialog
            {
                Title = "导入新名单",
                Content = $"识别到 {preview.Entries.Length} 名学生，是否替换当前名单？原名单将自动备份为 .bak。",
                PrimaryButtonText = "导入并替换",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = RootGrid.ActualTheme,
                XamlRoot = RootGrid.XamlRoot
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (_isClosed || result != ContentDialogResult.Primary)
            {
                return;
            }

            CancelActiveAnimationAndFinalize();
            RosterApplyOutcome applied = _session.ApplyRosterEdits(
                preview.Entries,
                importedNewRoster: true,
                usedExcludeAll: false,
                path => RosterPathResolver.TryBackupRosterToBak(path));
            ApplyRosterOutcomeToUi(applied);
            PersistRosterWithUiNotice(applied.EntriesToSave);
            _session.EnqueueWeightStateSave();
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

    private async void OnManageRosterClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OpenRosterManagerAsync(null);
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.ManageRoster", "Operation failed.", ex);
        }
    }

    private async void OnManageRosterAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        try
        {
            await OpenRosterManagerAsync(null);
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.ManageRoster", "Operation failed.", ex);
        }
    }

    private async Task OpenRosterManagerAsync(string? noticeMessage)
    {
        if (_isSecondaryWindowOpen || _isClosed)
        {
            return;
        }

        CancelActiveAnimationAndFinalize();
        FontMetricsReloadOutcome reloaded = _session.ReloadFontMetricsIfChanged();
        if (reloaded.Reloaded)
        {
            ReelPresenter.UpdatePools(reloaded.ActiveNames);
        }

        if (_session.RosterReadBlocked)
        {
            await ShowSaveErrorNoticeAsync("原名单文件当前被占用或没有读取权限，已禁止打开编辑保存以防误覆盖原名单。请解除占用后重启程序。");
            return;
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var managerWindow = new RosterManagerWindow(
                this,
                _session.GetRosterSnapshot(),
                _session.RosterFilePath,
                _session.RosterFileExists,
                noticeMessage);
            _activeChildWindow = managerWindow;

            RosterEntry[]? updated = await managerWindow.ShowAndWaitAsync();
            if (_isClosed || updated is null)
            {
                return;
            }

            RosterApplyOutcome applied = _session.ApplyRosterEdits(
                updated,
                managerWindow.ImportedNewRoster,
                managerWindow.UsedExcludeAll,
                path => RosterPathResolver.TryBackupRosterToBak(path));
            ApplyRosterOutcomeToUi(applied);
            PersistRosterWithUiNotice(applied.EntriesToSave);
            _session.EnqueueWeightStateSave();
        }
        finally
        {
            _activeChildWindow = null;
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void ApplyRosterOutcomeToUi(RosterApplyOutcome applied)
    {
        ReelPresenter.UpdatePools(applied.ActiveNames);
        if (applied.ClearEmptyToolTip)
        {
            ToolTipService.SetToolTip(NameCardBorder, null);
        }

        ApplyUiState(applied.UiState, syncDisplay: applied.ShowEmptyState || applied.ResetDisplayToInitial);
    }

    private void PersistRosterWithUiNotice(RosterEntry[] entries)
    {
        RosterSaveOutcome outcome = _session.SaveRosterWithFallback(
            entries,
            RosterPathResolver.GetExecutableDirectoryFilePath(),
            RosterPathResolver.GetLocalAppDataFilePath(),
            RosterPathResolver.GetWeightStateFilePath);

        if (!string.IsNullOrWhiteSpace(outcome.NoticeTip))
        {
            ToolTipService.SetToolTip(AppTitleBar, outcome.NoticeTip);
        }

        if (!string.IsNullOrWhiteSpace(outcome.ModalErrorMessage))
        {
            _ = ShowSaveErrorNoticeAsync(outcome.ModalErrorMessage);
        }
    }

    private async Task ShowSaveErrorNoticeAsync(string message)
    {
        if (_isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        try
        {
            var dialog = new ContentDialog
            {
                Title = "操作提示",
                Content = message,
                CloseButtonText = "知道了",
                RequestedTheme = RootGrid.ActualTheme,
                XamlRoot = RootGrid.XamlRoot
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.Notice", "Failed to show save error notice dialog.", ex);
        }
    }

    private async void OnChangeTitleClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OpenChangeTitleDialogAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.ChangeTitle", "Operation failed.", ex);
        }
    }

    private async void OnChangeTitleAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        try
        {
            await OpenChangeTitleDialogAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.ChangeTitle", "Operation failed.", ex);
        }
    }

    private async Task OpenChangeTitleDialogAsync()
    {
        if (_isSecondaryWindowOpen || _isClosed)
        {
            return;
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var dialog = new ChangeTitleWindow(this, Title, AppSettings.DefaultWindowTitle);
            _activeChildWindow = dialog;
            string? newTitle = await dialog.ShowAndWaitAsync();
            if (!_isClosed && newTitle is not null)
            {
                string trimmed = string.IsNullOrWhiteSpace(newTitle) ? AppSettings.DefaultWindowTitle : newTitle.Trim();
                Title = trimmed;
                AppTitleBar.Title = trimmed;
                SyncMd3Title(trimmed);
                SaveAppSettings();
            }
        }
        finally
        {
            _activeChildWindow = null;
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void OnHomepageClick(object sender, RoutedEventArgs e) => OpenExternalUrl(HomepageUrl);

    private async void OnLeaderboardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OpenLeaderboardAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Leaderboard", "Operation failed.", ex);
        }
    }

    private async void OnLeaderboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        try
        {
            await OpenLeaderboardAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Leaderboard", "Operation failed.", ex);
        }
    }

    private async Task OpenLeaderboardAsync()
    {
        if (_isSecondaryWindowOpen || _isClosed || _rollService is not IRollCallStatsProvider)
        {
            return;
        }

        CancelActiveAnimationAndFinalize();
        FontMetricsReloadOutcome reloaded = _session.ReloadFontMetricsIfChanged();
        if (reloaded.Reloaded)
        {
            ReelPresenter.UpdatePools(reloaded.ActiveNames);
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            (LeaderboardItem[] items, int totalDraws) = _session.GetLeaderboardSnapshot();
            var leaderboardWindow = new LeaderboardWindow(
                this,
                items,
                totalDraws,
                onResetRequested: _session.ResetDrawStatistics);
            _activeChildWindow = leaderboardWindow;
            await leaderboardWindow.ShowAndWaitAsync();
        }
        finally
        {
            _activeChildWindow = null;
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }
}
