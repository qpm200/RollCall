using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Setup;
using RollCallApp.WinUI3.Styling;
using RollCallApp.WinUI3.ViewModels;
using RollCallCore;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace RollCallApp.WinUI3;

public sealed partial class MainView : UserControl
{
    private bool _isDropOverlayVisible;
    private bool _dropOverlayBlockedClickThrough;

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
        _lastEmptyCardTip = text;
        ApplyStatusTooltipAllStyles(text);
        if (_winUiRealized && NameCardBorder is not null)
        {
            ToolTipService.SetToolTip(NameCardBorder, text);
        }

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
            SetDropHintOverlayVisible(true);
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private void OnRootDragLeave(object sender, DragEventArgs e) =>
        SetDropHintOverlayVisible(false);

    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        SetDropHintOverlayVisible(false);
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

    private void SetDropHintOverlayVisible(bool visible, bool animate = true)
    {
        if (_isDropOverlayVisible == visible)
        {
            return;
        }

        _isDropOverlayVisible = visible;
        if (visible)
        {
            ApplyDropHintOverlayStyle();
            if (IsLiquidGlassStyle && !_dropOverlayBlockedClickThrough)
            {
                TransparentWindowHelper.PushClickThroughBlock(_hostWindow);
                _dropOverlayBlockedClickThrough = true;
            }

            DropHintOverlay.Visibility = Visibility.Visible;
            if (animate && Motion.UiMotion.IsEnabled)
            {
                Motion.UiMotion.AnimateScale(DropHintOverlay, from: 0.96, to: 1.0, durationMs: 150);
                Motion.UiMotion.AnimateOpacity(DropHintOverlay, to: 1.0, durationMs: 150, from: 0.0);
            }
            else
            {
                DropHintOverlay.Opacity = 1.0;
                if (DropHintOverlay.RenderTransform is Microsoft.UI.Xaml.Media.CompositeTransform ct)
                {
                    ct.ScaleX = 1.0;
                    ct.ScaleY = 1.0;
                }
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

    private void ApplyDropHintOverlayStyle()
    {
        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);

        if (_activeUiStyle == AppUiStyle.Material3)
        {
            Md3ThemeBrushes brushes = app.CreateMd3Brushes(isDark);
            DropHintOverlay.Margin = new Thickness(4);
            DropHintOverlay.CornerRadius = new CornerRadius(22);
            DropHintOverlay.Background = brushes.SurfaceHigh;
            DropHintOverlay.BorderBrush = brushes.Primary;
            DropHintOverlay.BorderThickness = new Thickness(2);
            DropHintOverlay.Opacity = 0.98;
            if (DropHintIcon is not null) DropHintIcon.Foreground = brushes.Primary;
            if (DropHintText is not null) DropHintText.Foreground = brushes.OnSurface;
        }
        else if (_activeUiStyle == AppUiStyle.LiquidGlass)
        {
            // Stay strictly inside the 24dp floating shadow safe area so overlay aligns with capsules!
            DropHintOverlay.Margin = new Thickness(UiStyleWindowMetrics.LiquidGlassShadowMarginDip);
            DropHintOverlay.CornerRadius = new CornerRadius(24);
            DropHintOverlay.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                isDark ? Windows.UI.Color.FromArgb(228, 22, 26, 36) : Windows.UI.Color.FromArgb(236, 246, 250, 255));
            DropHintOverlay.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                isDark ? Windows.UI.Color.FromArgb(215, 64, 156, 255) : Windows.UI.Color.FromArgb(215, 0, 122, 255));
            DropHintOverlay.BorderThickness = new Thickness(1.6);
            DropHintOverlay.Opacity = 0.96;
            if (DropHintIcon is not null)
            {
                DropHintIcon.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    isDark ? Windows.UI.Color.FromArgb(255, 64, 156, 255) : Windows.UI.Color.FromArgb(255, 0, 122, 255));
            }

            if (DropHintText is not null)
            {
                DropHintText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    isDark ? Windows.UI.Color.FromArgb(245, 248, 250, 255) : Windows.UI.Color.FromArgb(240, 18, 24, 38));
            }
        }
        else
        {
            DropHintOverlay.Margin = new Thickness(10);
            DropHintOverlay.CornerRadius = new CornerRadius(14);
            DropHintOverlay.ClearValue(Border.BackgroundProperty);
            DropHintOverlay.ClearValue(Border.BorderBrushProperty);
            DropHintOverlay.BorderThickness = new Thickness(2);
            DropHintOverlay.Opacity = 0.94;
            if (DropHintIcon is not null) DropHintIcon.ClearValue(IconElement.ForegroundProperty);
            if (DropHintText is not null) DropHintText.ClearValue(TextBlock.ForegroundProperty);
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
        SetLiquidGlassModalBlocked(true);
        try
        {
            RollCallDialogResult result = await RollCallDialogWindow.ShowStyledAsync(_hostWindow, RootGrid, new RollCallDialogRequest
            {
                Title = "导入新名单",
                IconGlyph = "\uE898",
                Message = $"识别到 {preview.Entries.Length} 名学生，是否替换当前名单？原名单将自动备份为 .bak。",
                PrimaryButtonText = "导入并替换",
                CloseButtonText = "取消",
                WidthDip = 396,
                HeightDip = 212
            });

            if (_isClosed || result.Outcome != RollCallDialogOutcome.Primary)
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
            SetLiquidGlassModalBlocked(false);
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
        if (reloaded.Reloaded && ReelPresenter is not null)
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
        SetLiquidGlassModalBlocked(true);
        try
        {
            var managerWindow = new RosterManagerWindow(
                _hostWindow,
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
            SetLiquidGlassModalBlocked(false);
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void ApplyRosterOutcomeToUi(RosterApplyOutcome applied)
    {
        ReelPresenter?.UpdatePools(applied.ActiveNames);
        if (applied.ClearEmptyToolTip && NameCardBorder is not null)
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
            ApplyStatusTooltipAllStyles(outcome.NoticeTip);
        }

        if (!string.IsNullOrWhiteSpace(outcome.ModalErrorMessage))
        {
            _ = ShowSaveErrorNoticeAsync(outcome.ModalErrorMessage);
        }
    }

    private void ApplyStatusTooltipAllStyles(string? noticeTip)
    {
        if (AppTitleBar is not null)
        {
            ToolTipService.SetToolTip(AppTitleBar, noticeTip);
        }

        SyncMd3StatusTooltip(noticeTip);
        SyncLiquidGlassStatusTooltip(noticeTip);
    }

    private async Task ShowSaveErrorNoticeAsync(string message)
    {
        if (_isClosed || _isSecondaryWindowOpen || RootGrid.XamlRoot is null)
        {
            return;
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        SetLiquidGlassModalBlocked(true);
        try
        {
            await RollCallDialogWindow.ShowStyledAsync(_hostWindow, RootGrid, new RollCallDialogRequest
            {
                Title = "操作提示",
                IconGlyph = "\uE7BA",
                Message = message,
                CloseButtonText = "知道了",
                WidthDip = 392,
                HeightDip = 208
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.Notice", "Failed to show save error notice dialog.", ex);
        }
        finally
        {
            SetLiquidGlassModalBlocked(false);
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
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
        SetLiquidGlassModalBlocked(true);
        try
        {
            var dialog = new ChangeTitleWindow(_hostWindow, _hostWindow.Title, AppSettings.DefaultWindowTitle);
            _activeChildWindow = dialog;
            string? newTitle = await dialog.ShowAndWaitAsync();
            if (!_isClosed && newTitle is not null)
            {
                string trimmed = string.IsNullOrWhiteSpace(newTitle) ? AppSettings.DefaultWindowTitle : newTitle.Trim();
                _hostWindow.Title = trimmed;
                if (AppTitleBar is not null)
                {
                    AppTitleBar.Title = trimmed;
                }

                SyncMd3Title(trimmed);
                SyncLiquidGlassTitle(trimmed);
                SaveAppSettings();
            }
        }
        finally
        {
            _activeChildWindow = null;
            SetLiquidGlassModalBlocked(false);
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
        if (reloaded.Reloaded && ReelPresenter is not null)
        {
            ReelPresenter.UpdatePools(reloaded.ActiveNames);
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        SetLiquidGlassModalBlocked(true);
        try
        {
            (LeaderboardItem[] items, int totalDraws) = _session.GetLeaderboardSnapshot();
            var leaderboardWindow = new LeaderboardWindow(
                _hostWindow,
                items,
                totalDraws,
                onResetRequested: _session.ResetDrawStatistics);
            _activeChildWindow = leaderboardWindow;
            await leaderboardWindow.ShowAndWaitAsync();
        }
        finally
        {
            _activeChildWindow = null;
            SetLiquidGlassModalBlocked(false);
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }
}
