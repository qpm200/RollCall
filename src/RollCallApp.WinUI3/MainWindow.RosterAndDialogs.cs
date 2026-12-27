using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Setup;
using RollCallCore;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
{
    private void ReloadFontMetricsIfChanged(bool force = false)
    {
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(_fontMetricsFilePath))
            {
                _fontMetricsFilePath = RosterPathResolver.ResolveFontMetricsPath();
            }

            DateTime currentWriteUtc = FontMetricsFilterLoader.GetLastWriteUtcOrMin(_fontMetricsFilePath);
            if (!force && currentWriteUtc == _lastFontMetricsWriteUtc)
            {
                return;
            }

            _lastFontMetricsWriteUtc = currentWriteUtc;
            FontMetricsFilterData filter = FontMetricsFilterLoader.Load(_fontMetricsFilePath);
            statsProvider.ApplyFontMetricsFilter(filter);
            RefreshReelPools();
            UpdateTempControlStates();

            if (!_rollService.IsRolling && !_isRevealing && !_isDeveloperAnimating && !_isDeveloperShowing)
            {
                if (_rollService.NameCount == 0 && !_rosterReadBlocked)
                {
                    ShowStaticDisplay(EmptyPoolDisplayText, isEmptyState: true);
                }
                else if (_rollService.NameCount > 0 && _currentDisplayName == EmptyPoolDisplayText && !_rosterReadBlocked)
                {
                    ShowStaticDisplay(InitialDisplayText);
                }
            }
        }
        catch
        {
        }
    }

    private void LoadRosterFromDisk()
    {
        RosterFileData fileData;
        bool loadedOk = true;
        string? readError = null;
        if (_rosterStore is TextFileNameLoader strictLoader)
        {
            loadedOk = strictLoader.TryLoadRoster(_rosterFilePath, out fileData, out readError);
        }
        else
        {
            fileData = _rosterStore.LoadRoster(_rosterFilePath);
        }

        _rosterEncoding = fileData.DetectedEncoding;
        _rosterNewLine = fileData.NewLine;
        _rosterFileExists = fileData.FileExists;
        _rosterReadBlocked = !loadedOk;

        if (loadedOk && fileData.Entries.Length > 0)
        {
            _rollService.LoadRoster(fileData.Entries);
        }

        if (loadedOk && _rollService.TotalRosterCount == 0)
        {
            _rollService.LoadNames(DefaultStudents);
        }

        RefreshReelPools();
        if (!loadedOk)
        {
            ShowStaticDisplay(EmptyPoolDisplayText, isEmptyState: true);
            string errTip = $"名单文件读取失败（已锁定保护原文件，避免误覆盖）：{readError}";
            ToolTipService.SetToolTip(AppTitleBar, errTip);
            ToolTipService.SetToolTip(NameCardBorder, errTip);
            return;
        }

        ShowStaticDisplay(
            _rollService.NameCount == 0 ? EmptyPoolDisplayText : InitialDisplayText,
            isEmptyState: _rollService.NameCount == 0);
    }


    private async Task ShowEmptyRosterAlertAsync()
    {
        if (_isSecondaryWindowOpen || _isClosed)
        {
            return;
        }

        if (_rosterReadBlocked)
        {
            ShowStaticDisplay(EmptyPoolDisplayText, isEmptyState: true);
            return;
        }

        string text = _rollService.TotalRosterCount > 0
            ? "当前所有学生均已被划掉，请在“名册管理”中恢复后再点名。"
            : "学生名单为空，请先检查名单文件。";
        ShowStaticDisplay(EmptyPoolDisplayText, isEmptyState: true);
        ToolTipService.SetToolTip(NameCardBorder, text);

        if (_rollService.TotalRosterCount > 0)
        {
            await OpenRosterManagerAsync(text);
        }
    }

    // =========================================================================
    // MainWindow .txt Drag-and-Drop Roster Import
    // =========================================================================

    private void OnRootDragOver(object sender, DragEventArgs e)
    {
        if (_isSecondaryWindowOpen || _rollService.IsRolling || _isRevealing || _isDeveloperAnimating)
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

    private void OnRootDragLeave(object sender, DragEventArgs e)
    {
        DropHintOverlay.Visibility = Visibility.Collapsed;
    }

    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        DropHintOverlay.Visibility = Visibility.Collapsed;
        if (_isSecondaryWindowOpen || _isClosed || _rollService.IsRolling || _isRevealing || _isDeveloperAnimating)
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
            RosterPathResolver.TryBackupRosterToBak(_rosterFilePath);

            RosterEntry[] entriesToSave = preview.Entries;
            if (_rollService is IRollCallStatsProvider statsProvider)
            {
                statsProvider.ApplyImportedRoster(entriesToSave);
            }
            else
            {
                _rollService.LoadRoster(entriesToSave);
            }

            _rosterReadBlocked = false;
            _showingRemainingOnExcludeButton = false;
            ReloadFontMetricsIfChanged(force: true);
            RefreshReelPools();

            if (_rollService.NameCount == 0)
            {
                ShowStaticDisplay(EmptyPoolDisplayText, isEmptyState: true);
            }
            else
            {
                ShowStaticDisplay(InitialDisplayText);
                ToolTipService.SetToolTip(NameCardBorder, null);
            }

            UpdateTempControlStates();
            SaveRosterWithFallback(entriesToSave);
            EnqueueWeightStateSave();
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
        ReloadFontMetricsIfChanged();

        if (_rosterReadBlocked)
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
                _rollService.GetRoster(),
                _rosterFilePath,
                _rosterFileExists,
                noticeMessage);
            _activeChildWindow = managerWindow;

            RosterEntry[]? updated = await managerWindow.ShowAndWaitAsync();
            if (_isClosed || updated is null)
            {
                return;
            }

            RosterEntry[] mergedToSave = updated;
            if (_rollService is IRollCallStatsProvider statsProvider)
            {
                mergedToSave = managerWindow.ImportedNewRoster
                    ? updated
                    : statsProvider.MergeVisibleEditsWithHiddenEntries(updated);

                if (managerWindow.ImportedNewRoster)
                {
                    RosterPathResolver.TryBackupRosterToBak(_rosterFilePath);
                    statsProvider.ApplyImportedRoster(mergedToSave);
                    _showingRemainingOnExcludeButton = false;
                }
                else
                {
                    _rollService.LoadRoster(mergedToSave);
                    statsProvider.NotifyRosterSelectionEdit(
                        _rollService.NameCount,
                        _rollService.TotalRosterCount,
                        managerWindow.UsedExcludeAll);
                }
            }
            else
            {
                _rollService.LoadRoster(mergedToSave);
            }

            RefreshReelPools();

            if (_rollService.NameCount == 0)
            {
                ShowStaticDisplay(EmptyPoolDisplayText, isEmptyState: true);
            }
            else if (managerWindow.ImportedNewRoster ||
                     _currentDisplayName == EmptyPoolDisplayText ||
                     (_currentDisplayName != InitialDisplayText &&
                      _currentDisplayName != RoundExhaustedDisplayText &&
                      !_rollService.GetRoster().Any(entry => !entry.IsExcluded && entry.Name == _currentDisplayName)))
            {
                ShowStaticDisplay(InitialDisplayText);
                ToolTipService.SetToolTip(NameCardBorder, null);
            }

            UpdateTempControlStates();
            SaveRosterWithFallback(mergedToSave);
            EnqueueWeightStateSave();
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
            string? fallbackErr = null;

            if (string.Equals(_rosterFilePath, exeDirPath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    _rosterStore.SaveRoster(localFallbackPath, updated, _rosterEncoding, _rosterNewLine);
                    _rosterFilePath = localFallbackPath;
                    _rosterFileExists = true;
                    _weightStateWriter.UpdatePath(RosterPathResolver.GetWeightStateFilePath(localFallbackPath));
                    EnqueueWeightStateSave();
                    ToolTipService.SetToolTip(AppTitleBar, $"安装目录只读，名单已保存至：{localFallbackPath}");
                    return;
                }
                catch (Exception fbEx)
                {
                    fallbackErr = fbEx.Message;
                }
            }

            string errMsg = fallbackErr is null
                ? $"名册已在当前会话生效，但写回文件失败：{ex.Message}"
                : $"名册已在当前会话生效，但写回原目录与用户目录均失败：{ex.Message}；回退失败：{fallbackErr}";
            ToolTipService.SetToolTip(AppTitleBar, errMsg);
            _ = ShowSaveErrorNoticeAsync(errMsg);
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

    private void OnHomepageClick(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl(HomepageUrl);
    }

    private void LoadWeightStateFromDisk()
    {
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        try
        {
            if (_weightStateStore is JsonWeightStateStore strictStore)
            {
                bool loadedOk = strictStore.TryLoad(
                    _weightStateWriter.CurrentPath,
                    out DynamicWeightSnapshot snapshot,
                    out bool corruptBackedUp,
                    out string? errorMessage);
                if (!loadedOk)
                {
                    _weightReadBlocked = true;
                    ToolTipService.SetToolTip(AppTitleBar, $"点名记录读取失败（已锁定保护原文件不被覆盖）：{errorMessage}");
                    return;
                }

                _weightReadBlocked = false;
                statsProvider.ImportWeightState(snapshot);
                if (corruptBackedUp)
                {
                    ToolTipService.SetToolTip(AppTitleBar, "检测到旧点名记录损坏，已自动备份为 .corrupt 文件。");
                }
            }
            else
            {
                DynamicWeightSnapshot snapshot = _weightStateStore.Load(_weightStateWriter.CurrentPath);
                statsProvider.ImportWeightState(snapshot);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.WeightLoad", "Failed to load weight state from disk.", ex);
        }
    }

    private void EnqueueWeightStateSave()
    {
        if (_weightReadBlocked || _rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        _weightStateWriter.EnqueueSave(statsProvider.ExportWeightState());
    }

    private void FlushWeightStateSave()
    {
        if (_weightReadBlocked || _rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        _weightStateWriter.Flush(statsProvider.ExportWeightState());
    }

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
        if (_isSecondaryWindowOpen || _isClosed || _rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        CancelActiveAnimationAndFinalize();
        ReloadFontMetricsIfChanged();

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        try
        {
            var leaderboardWindow = new LeaderboardWindow(
                this,
                statsProvider.GetLeaderboard(),
                statsProvider.TotalDrawCount,
                onResetRequested: () =>
                {
                    _weightReadBlocked = false;
                    statsProvider.ResetWeightState();
                    EnqueueWeightStateSave();
                    return (statsProvider.GetLeaderboard(), statsProvider.TotalDrawCount);
                });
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
