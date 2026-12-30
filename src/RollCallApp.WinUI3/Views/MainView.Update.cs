using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Setup;
using RollCallApp.WinUI3.Styling;

namespace RollCallApp.WinUI3;

public sealed partial class MainView : UserControl
{
    private async Task RunSilentStartupUpdateCheckAsync()
    {
        var cts = new CancellationTokenSource();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _updateCheckCts, cts);
        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (AggregateException ex)
            {
                AppLogger.Warn("MainWindow.Update", "Cancellation callback faulted on previous startup update CTS.", ex);
            }
        }

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4.5), cts.Token);
            if (_isClosed)
            {
                return;
            }

            UpdateCheckResult result = await AppUpdater.CheckForUpdatesAsync(cts.Token);
            if (_isClosed || !result.Success || result.Release is null)
            {
                return;
            }

            var app = (App)Application.Current;
            app.Settings.LastUpdateCheckUtc = DateTime.UtcNow;

            if (!result.Release.IsNewer)
            {
                return;
            }

            string ignored = app.Settings.IgnoredUpdateVersion ?? string.Empty;
            if (string.Equals(ignored.Trim(), result.Release.TagName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed)
                {
                    return;
                }

                _availableUpdate = result.Release;
                SyncAllStylesUpdateBadge(true, result.Release.TagName);
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.UpdateCheck", "Silent startup update check failed.", ex);
        }
        finally
        {
            Interlocked.CompareExchange(ref _updateCheckCts, null, cts);
            cts.Dispose();
        }
    }

    private void SyncAllStylesUpdateBadge(bool hasUpdate, string? tagName = null)
    {
        if (UpdateBadgeDot is not null)
        {
            UpdateBadgeDot.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
        }

        if (MoreButton is not null)
        {
            ToolTipService.SetToolTip(MoreButton, hasUpdate && !string.IsNullOrWhiteSpace(tagName)
                ? $"更多选项 · 发现新版本 {tagName}"
                : "更多选项");
        }

        SyncMd3UpdateBadge(hasUpdate, tagName);
        SyncLiquidGlassTopBar();
    }

    private async void OnNewUpdateBannerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_availableUpdate is not null)
            {
                await ShowUpdateReleaseDialogAsync(_availableUpdate);
            }
            else
            {
                await CheckForUpdatesInteractiveAsync();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.UpdateBanner", "Failed to handle new update banner click.", ex);
        }
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await CheckForUpdatesInteractiveAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.CheckUpdate", "Failed to handle check-for-updates click.", ex);
        }
    }

    private async Task CheckForUpdatesInteractiveAsync()
    {
        if (_isSecondaryWindowOpen || _isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        CancelActiveAnimationAndFinalize();
        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        SetLiquidGlassModalBlocked(true);

        UpdateCheckResult? checkResult = null;
        try
        {
            var checkCts = new CancellationTokenSource();
            void CancelCheck()
            {
                try
                {
                    checkCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                catch (AggregateException ex)
                {
                    AppLogger.Warn("MainWindow.Update", "Cancellation callback faulted on update check CTS.", ex);
                }
            }

            Task<UpdateCheckResult> checkTask = AppUpdater.CheckForUpdatesAsync(checkCts.Token);
            _ = checkTask.ContinueWith(_ => checkCts.Dispose(), TaskScheduler.Default);

            if (_activeUiStyle == AppUiStyle.WinUI)
            {
                var checkingPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    VerticalAlignment = VerticalAlignment.Center
                };
                checkingPanel.Children.Add(new ProgressRing { IsActive = true, Width = 22, Height = 22 });
                checkingPanel.Children.Add(new TextBlock
                {
                    Text = $"正在检查更新（当前 v{InstallerEngine.AppVersion}）…",
                    VerticalAlignment = VerticalAlignment.Center
                });

                var checkingDialog = new ContentDialog
                {
                    Title = "检查更新",
                    Content = checkingPanel,
                    CloseButtonText = "取消",
                    RequestedTheme = RootGrid.ActualTheme,
                    XamlRoot = RootGrid.XamlRoot
                };
                checkingDialog.Closing += (_, _) => CancelCheck();

                Task showTask = checkingDialog.ShowAsync().AsTask();
                Task completed = await Task.WhenAny(checkTask, showTask);
                if (completed == checkTask)
                {
                    checkResult = await checkTask;
                    try { checkingDialog.Hide(); } catch { }
                    try { await showTask; } catch { }
                }
                else
                {
                    return;
                }
            }
            else
            {
                var checkingWindow = new RollCallDialogWindow(_hostWindow, new RollCallDialogRequest
                {
                    Title = "检查更新",
                    IconGlyph = "\uE777",
                    IsBusyIndeterminate = true,
                    BusyText = $"正在检查更新（当前 v{InstallerEngine.AppVersion}）…",
                    CloseButtonText = "取消",
                    WidthDip = 368,
                    HeightDip = 190,
                    OnClosing = CancelCheck
                });

                Task<RollCallDialogResult> showTask = checkingWindow.ShowAndWaitAsync();
                Task completed = await Task.WhenAny(checkTask, showTask);
                if (completed == checkTask)
                {
                    checkResult = await checkTask;
                    checkingWindow.Controller.ForceClose(RollCallDialogOutcome.Closed);
                    try { await showTask; } catch { }
                }
                else
                {
                    return;
                }
            }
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

        if (_isClosed || checkResult is null)
        {
            return;
        }

        if (!checkResult.Success || checkResult.Release is null)
        {
            await ShowSimpleUpdateNoticeAsync(
                "检查更新失败",
                checkResult.ErrorMessage ?? "无法连接到更新服务器，请稍后重试。",
                AppUpdater.LatestReleaseWebUrl);
            return;
        }

        if (!checkResult.Release.IsNewer)
        {
            _availableUpdate = null;
            SyncAllStylesUpdateBadge(false);
            await ShowSimpleUpdateNoticeAsync(
                "已是最新版本",
                $"当前版本 v{InstallerEngine.AppVersion} 已经是最新正式版（最新：{checkResult.Release.TagName}）。",
                checkResult.Release.HtmlUrl);
            return;
        }

        _availableUpdate = checkResult.Release;
        SyncAllStylesUpdateBadge(true, checkResult.Release.TagName);
        await ShowUpdateReleaseDialogAsync(checkResult.Release);
    }

    private async Task ShowSimpleUpdateNoticeAsync(string title, string message, string releaseUrl)
    {
        if (_isSecondaryWindowOpen || _isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        SetLiquidGlassModalBlocked(true);
        try
        {
            RollCallDialogResult res = await RollCallDialogWindow.ShowStyledAsync(_hostWindow, RootGrid, new RollCallDialogRequest
            {
                Title = title,
                Message = message,
                IconGlyph = "\uE896",
                SecondaryButtonText = "前往 GitHub",
                CloseButtonText = "知道了",
                WidthDip = 392,
                HeightDip = 212
            });
            if (res.Outcome == RollCallDialogOutcome.Secondary)
            {
                OpenExternalUrl(releaseUrl);
            }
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

    private async Task ShowUpdateReleaseDialogAsync(UpdateReleaseInfo release)
    {
        if (_isSecondaryWindowOpen || _isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        CancelActiveAnimationAndFinalize();
        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();
        SetLiquidGlassModalBlocked(true);

        CancellationTokenSource? activeAttemptCts = null;
        bool dialogClosed = false;
        bool isDownloading = false;
        bool exitForUpdate = false;

        try
        {
            string modeLabel = AppUpdater.IsInstalledDeployment() ? "安装版原地更新" : "绿色版原地更新";
            string notesText = string.IsNullOrWhiteSpace(release.ReleaseNotes)
                ? "点击「立即更新」将自动下载并保留当前名单、点名记录与个性化设置。"
                : release.ReleaseNotes.Length > 700
                    ? release.ReleaseNotes[..700] + "\n…"
                    : release.ReleaseNotes;

            var request = new RollCallDialogRequest
            {
                Title = $"发现新版本 {release.TagName}",
                Subtitle = $"当前 v{InstallerEngine.AppVersion}  →  最新 {release.TagName}（{modeLabel}）",
                Message = _activeUiStyle == AppUiStyle.WinUI
                    ? $"当前版本：v{InstallerEngine.AppVersion}  →  最新版本：{release.TagName}（{modeLabel}）"
                    : null,
                NotesText = notesText,
                IconGlyph = "\uE896",
                ToggleLabel = $"忽略 {release.TagName}，下次不再提醒",
                PrimaryButtonText = "立即更新",
                SecondaryButtonText = "浏览器下载",
                CloseButtonText = "稍后再说",
                PreferStandaloneOnWinUI = true,
                WidthDip = 436,
                HeightDip = 396,
                OnPrimaryIntercept = controller =>
                {
                    if (isDownloading || dialogClosed)
                    {
                        return true;
                    }

                    isDownloading = true;
                    controller.SetDownloadingState(downloading: true, closeLabel: "取消下载");
                    controller.SetProgress(0.04, "正在连接更新服务器…");

                    var attemptCts = new CancellationTokenSource();
                    CancellationTokenSource? previous = Interlocked.Exchange(ref activeAttemptCts, attemptCts);
                    if (previous is not null)
                    {
                        try { previous.Cancel(); }
                        catch (ObjectDisposedException) { }
                        catch (AggregateException ex)
                        {
                            AppLogger.Warn("MainWindow.Update", "Cancellation callback faulted on previous update download CTS.", ex);
                        }
                    }

                    var progressReporter = new Progress<(double Fraction, string Status)>(p =>
                    {
                        if (!dialogClosed && !_isClosed && ReferenceEquals(Volatile.Read(ref activeAttemptCts), attemptCts))
                        {
                            controller.SetProgress(p.Fraction, p.Status);
                        }
                    });

                    _ = Task.Run(async () =>
                    {
                        UpdateApplyResult applyRes;
                        try
                        {
                            applyRes = await AppUpdater.DownloadAndApplyUpdateAsync(
                                release,
                                progressReporter,
                                attemptCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            applyRes = new UpdateApplyResult(false, false, "已取消下载");
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Error("MainWindow.Update", "Unexpected update download error.", ex);
                            applyRes = new UpdateApplyResult(false, false, $"更新失败：{ex.Message}");
                        }
                        finally
                        {
                            Interlocked.CompareExchange(ref activeAttemptCts, null, attemptCts);
                            attemptCts.Dispose();
                        }

                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (dialogClosed || _isClosed)
                            {
                                return;
                            }

                            CancellationTokenSource? current = Volatile.Read(ref activeAttemptCts);
                            if (current is not null && !ReferenceEquals(current, attemptCts))
                            {
                                return;
                            }

                            isDownloading = false;
                            if (applyRes.Success && applyRes.ShouldExitApp)
                            {
                                exitForUpdate = true;
                                controller.ForceClose(RollCallDialogOutcome.Primary);
                                return;
                            }

                            controller.SetProgress(0.0, applyRes.ErrorMessage ?? "更新失败");
                            controller.SetDownloadingState(downloading: false, primaryLabel: "重试更新", closeLabel: "关闭");
                        });
                    });

                    return true;
                },
                OnClosing = () =>
                {
                    dialogClosed = true;
                    CancellationTokenSource? current = Interlocked.Exchange(ref activeAttemptCts, null);
                    if (current is not null)
                    {
                        try { current.Cancel(); }
                        catch (ObjectDisposedException) { }
                        catch (AggregateException ex)
                        {
                            AppLogger.Warn("MainWindow.Update", "Cancellation callback faulted while cancelling update download.", ex);
                        }
                    }
                }
            };

            var dialogWindow = new RollCallDialogWindow(_hostWindow, request);
            RollCallDialogResult result = await dialogWindow.ShowAndWaitAsync();
            if (exitForUpdate)
            {
                SaveAppSettings(includeWindowPosition: true);
                _session.FlushWeightStateSave();
                Application.Current.Exit();
                return;
            }

            if (result.Outcome == RollCallDialogOutcome.Secondary)
            {
                OpenExternalUrl(release.HtmlUrl);
            }
            else if (result.IsToggleChecked && Application.Current is App app)
            {
                app.Settings.IgnoredUpdateVersion = release.TagName;
                SaveAppSettings();
                _availableUpdate = null;
                SyncAllStylesUpdateBadge(false);
            }
        }
        finally
        {
            dialogClosed = true;
            SetLiquidGlassModalBlocked(false);
            _isSecondaryWindowOpen = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private static void OpenExternalUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.OpenUrl", $"Failed to open external URL '{url}'.", ex);
        }
    }
}
