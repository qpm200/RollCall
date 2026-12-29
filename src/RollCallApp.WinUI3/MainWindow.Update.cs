using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Setup;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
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
                // Previous startup update CTS was already disposed on completion.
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
                UpdateBadgeDot.Visibility = Visibility.Visible;
                ToolTipService.SetToolTip(MoreButton, $"更多选项 · 发现新版本 {result.Release.TagName}");
                SyncMd3UpdateBadge(true, result.Release.TagName);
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

        UpdateCheckResult? checkResult = null;
        try
        {
            var checkCts = new CancellationTokenSource();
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
            checkingDialog.Closing += (_, _) =>
            {
                try
                {
                    checkCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Update check task already completed and disposed CTS.
                }
                catch (AggregateException ex)
                {
                    AppLogger.Warn("MainWindow.Update", "Cancellation callback faulted on update check CTS.", ex);
                }
            };

            Task<UpdateCheckResult> checkTask = AppUpdater.CheckForUpdatesAsync(checkCts.Token);
            // Ownership of checkCts transfers to the task completion continuation so early dialog cancellation
            // never disposes the token source while CheckForUpdatesAsync is still unwinding.
            _ = checkTask.ContinueWith(_ => checkCts.Dispose(), TaskScheduler.Default);

            Task showTask = checkingDialog.ShowAsync().AsTask();
            Task completed = await Task.WhenAny(checkTask, showTask);
            if (completed == checkTask)
            {
                checkResult = await checkTask;
                try
                {
                    checkingDialog.Hide();
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("MainWindow.Update", "Failed hiding update check ContentDialog.", ex);
                }

                try
                {
                    await showTask;
                }
                catch (OperationCanceledException)
                {
                    // Dialog close/cancel is expected when completing early.
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("MainWindow.Update", "Update check ContentDialog show task faulted.", ex);
                }
            }
            else
            {
                return;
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
            UpdateBadgeDot.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(MoreButton, "更多选项");
            SyncMd3UpdateBadge(false);
            await ShowSimpleUpdateNoticeAsync(
                "已是最新版本",
                $"当前版本 v{InstallerEngine.AppVersion} 已经是最新正式版（最新：{checkResult.Release.TagName}）。",
                checkResult.Release.HtmlUrl);
            return;
        }

        _availableUpdate = checkResult.Release;
        UpdateBadgeDot.Visibility = Visibility.Visible;
        ToolTipService.SetToolTip(MoreButton, $"更多选项 · 发现新版本 {checkResult.Release.TagName}");
        SyncMd3UpdateBadge(true, checkResult.Release.TagName);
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
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                SecondaryButtonText = "前往 GitHub",
                CloseButtonText = "知道了",
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = RootGrid.ActualTheme,
                XamlRoot = RootGrid.XamlRoot
            };
            ContentDialogResult res = await dialog.ShowAsync();
            if (res == ContentDialogResult.Secondary)
            {
                OpenExternalUrl(releaseUrl);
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

    private async Task ShowUpdateReleaseDialogAsync(UpdateReleaseInfo release)
    {
        if (_isSecondaryWindowOpen || _isClosed || RootGrid.XamlRoot is null)
        {
            return;
        }

        CancelActiveAnimationAndFinalize();
        _isSecondaryWindowOpen = true;
        _edgeAutoHide.Pause();

        CancellationTokenSource? activeAttemptCts = null;
        bool dialogClosed = false;
        bool isDownloading = false;
        bool exitForUpdate = false;

        try
        {
            string modeLabel = AppUpdater.IsInstalledDeployment() ? "安装版原地更新" : "绿色版原地更新";
            var contentStack = new StackPanel { Spacing = 10, MinWidth = 340 };

            contentStack.Children.Add(new TextBlock
            {
                Text = $"当前版本：v{InstallerEngine.AppVersion}  →  最新版本：{release.TagName}（{modeLabel}）",
                TextWrapping = TextWrapping.Wrap
            });

            string notesText = string.IsNullOrWhiteSpace(release.ReleaseNotes)
                ? "点击「立即更新」将自动下载并保留当前名单、点名记录与个性化设置。"
                : release.ReleaseNotes.Length > 700
                    ? release.ReleaseNotes[..700] + "\n…"
                    : release.ReleaseNotes;

            var notesViewer = new ScrollViewer
            {
                MaxHeight = 148,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock
                {
                    Text = notesText,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    Opacity = 0.85
                }
            };
            contentStack.Children.Add(new Border
            {
                Style = (Style)Application.Current.Resources["UpdateNotesCardStyle"],
                Child = notesViewer
            });

            var progressPanel = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
            var progressStatusText = new TextBlock { Text = "准备下载…", FontSize = 12 };
            var progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 4 };
            progressPanel.Children.Add(progressStatusText);
            progressPanel.Children.Add(progressBar);
            contentStack.Children.Add(progressPanel);

            var ignoreCheck = new CheckBox
            {
                Content = $"忽略 {release.TagName}，下次不再提醒",
                FontSize = 12
            };
            contentStack.Children.Add(ignoreCheck);

            var dialog = new ContentDialog
            {
                Title = $"发现新版本 {release.TagName}",
                Content = contentStack,
                PrimaryButtonText = "立即更新",
                SecondaryButtonText = "浏览器下载",
                CloseButtonText = "稍后再说",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = RootGrid.ActualTheme,
                XamlRoot = RootGrid.XamlRoot
            };

            dialog.PrimaryButtonClick += (senderDialog, args) =>
            {
                args.Cancel = true;
                if (isDownloading || dialogClosed)
                {
                    return;
                }

                isDownloading = true;
                dialog.IsPrimaryButtonEnabled = false;
                dialog.IsSecondaryButtonEnabled = false;
                dialog.CloseButtonText = "取消下载";
                ignoreCheck.IsEnabled = false;
                progressPanel.Visibility = Visibility.Visible;
                progressBar.Value = 4;
                progressStatusText.Text = "正在连接更新服务器…";

                var attemptCts = new CancellationTokenSource();
                CancellationTokenSource? previous = Interlocked.Exchange(ref activeAttemptCts, attemptCts);
                if (previous is not null)
                {
                    try
                    {
                        previous.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Prior update attempt CTS already disposed when its background task finished.
                    }
                    catch (AggregateException ex)
                    {
                        AppLogger.Warn("MainWindow.Update", "Cancellation callback faulted on previous update download CTS.", ex);
                    }
                }

                var progressReporter = new Progress<(double Fraction, string Status)>(p =>
                {
                    if (!dialogClosed && !_isClosed && ReferenceEquals(Volatile.Read(ref activeAttemptCts), attemptCts))
                    {
                        progressBar.Value = Math.Clamp(p.Fraction * 100.0, 0.0, 100.0);
                        progressStatusText.Text = p.Status;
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
                            try
                            {
                                dialog.Hide();
                            }
                            catch (Exception ex)
                            {
                                AppLogger.Warn("MainWindow.Update", "Failed hiding release dialog before update exit.", ex);
                            }

                            return;
                        }

                        progressStatusText.Text = applyRes.ErrorMessage ?? "更新失败";
                        dialog.PrimaryButtonText = "重试更新";
                        dialog.IsPrimaryButtonEnabled = true;
                        dialog.IsSecondaryButtonEnabled = true;
                        dialog.CloseButtonText = "关闭";
                        ignoreCheck.IsEnabled = true;
                    });
                });
            };

            dialog.Closing += (_, _) =>
            {
                dialogClosed = true;
                CancellationTokenSource? current = Interlocked.Exchange(ref activeAttemptCts, null);
                if (current is not null)
                {
                    try
                    {
                        current.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Active attempt CTS already disposed on completion.
                    }
                    catch (AggregateException ex)
                    {
                        AppLogger.Warn("MainWindow.Update", "Cancellation callback faulted while cancelling update download.", ex);
                    }
                }
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (exitForUpdate)
            {
                SaveAppSettings(includeWindowPosition: true);
                _session.FlushWeightStateSave();
                Application.Current.Exit();
                return;
            }

            if (result == ContentDialogResult.Secondary)
            {
                OpenExternalUrl(release.HtmlUrl);
            }
            else if (ignoreCheck.IsChecked == true && Application.Current is App app)
            {
                app.Settings.IgnoredUpdateVersion = release.TagName;
                SaveAppSettings();
                _availableUpdate = null;
                UpdateBadgeDot.Visibility = Visibility.Collapsed;
                ToolTipService.SetToolTip(MoreButton, "更多选项");
                SyncMd3UpdateBadge(false);
            }
        }
        finally
        {
            dialogClosed = true;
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
