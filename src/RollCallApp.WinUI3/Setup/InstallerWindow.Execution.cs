using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RollCallApp.WinUI3.Helpers;
using Windows.Foundation;
using Windows.UI;

namespace RollCallApp.WinUI3.Setup;

public sealed partial class InstallerWindow : Window
{
    private async Task BeginInstallationAsync()
    {
        if (_isInstalling)
        {
            return;
        }

        _isInstalling = true;
        _installFinished = false;
        CloseOrbButton.IsEnabled = false;
        UpdateFooterButtons();

        string targetDir = string.IsNullOrWhiteSpace(InstallPathBox.Text)
            ? InstallerEngine.PreferredDefaultInstallDirectory
            : InstallPathBox.Text.Trim();

        InstallReelPresenter.StartInstallProgress();
        UpdateStageWord(0.0);

        CancellationTokenSource cts = BeginOperationCts();

        var progress = new Progress<double>(p => InstallReelPresenter.SetRealInstallProgress(p));
        var options = new InstallOptions(
            PayloadDirectory: _payloadDirectory,
            TargetDirectory: targetDir,
            CreateDesktopShortcut: _createDesktopShortcut,
            CreateStartMenuShortcut: _createStartMenuShortcut,
            CustomRosterBytes: _customRosterBytes);

        InstallResult result;
        try
        {
            result = await InstallerEngine.InstallAsync(options, progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            result = new InstallResult(false, "安装已取消", string.Empty, string.Empty, false);
        }
        catch (Exception ex)
        {
            AppLogger.Error("InstallerWindow.Install", "InstallAsync failed.", ex);
            result = new InstallResult(false, ex.Message, string.Empty, string.Empty, false);
        }
        finally
        {
            EndOperationCts(cts);
        }

        if (_isClosed)
        {
            return;
        }

        if (result.Success)
        {
            _installedExePath = result.InstalledExePath;
            InstallReelPresenter.NotifyRealInstallCompleted();
        }
        else
        {
            _isInstalling = false;
            CloseOrbButton.IsEnabled = true;
            InstallReelPresenter.StopProgressLoop();
            SetStageWord(_directUpdateMode ? $"更新失败：{result.ErrorMessage}" : $"安装失败：{result.ErrorMessage}");
            BackButton.Visibility = _directUpdateMode ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void OnReelProgressChanged(object? sender, double pct)
    {
        if (_isClosed)
        {
            return;
        }

        ProgressThreadScale.ScaleX = Math.Clamp(pct / 100.0, 0.0, 1.0);
        UpdateStageWord(pct);
    }

    private async void OnReelInstallCompleted(object? sender, EventArgs e)
    {
        try
        {
            if (_isClosed)
            {
                return;
            }

            _isInstalling = false;
            _installFinished = true;
            CloseOrbButton.IsEnabled = true;
            ProgressThreadScale.ScaleX = 1.0;

            if (_directUpdateMode)
            {
                SetStageWord("更新完成，正在启动新版…");
                UpdateFooterButtons();
                await Task.Delay(760);
                if (!_isClosed)
                {
                    if (!string.IsNullOrWhiteSpace(_installedExePath) && File.Exists(_installedExePath))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(_installedExePath)
                            {
                                WorkingDirectory = Path.GetDirectoryName(_installedExePath) ?? string.Empty,
                                UseShellExecute = true
                            });
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Error("InstallerWindow.UpdateLaunch", "Failed to relaunch updated app.", ex);
                        }
                    }

                    Close();
                }

                return;
            }

            SetStageWord("安装完成");
            UpdateFooterButtons();

            await Task.Delay(920);
            if (!_isClosed && _currentStep == 3)
            {
                TransitionToStep(4);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("InstallerWindow.InstallCompleted", "Error in OnReelInstallCompleted.", ex);
        }
    }

    private void UpdateStageWord(double pct)
    {
        string word = _directUpdateMode
            ? pct switch
            {
                < 10.0 => "准备更新",
                < 48.0 => "释放组件",
                < 78.0 => "更新程序",
                < 100.0 => "更新注册",
                _ => "更新完成"
            }
            : pct switch
            {
                < 10.0 => "准备安装",
                < 48.0 => "释放组件",
                < 76.0 => "写入程序",
                < 92.0 => "导入名单",
                < 100.0 => "注册应用",
                _ => "安装完成"
            };
        SetStageWord(word);
    }

    private void SetStageWord(string word)
    {
        if (InstallStageWord.Text != word)
        {
            InstallStageWord.Text = word;
            InstallStageWordShadow.Text = word;
        }
    }


    // =========================================================================
    // Deterministic Preview Hooks for CI --capture-ui Screenshots
    // =========================================================================

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => RootCanvas;

    internal void SetCaptureWallpaper(bool darkDesktop)
    {
        _isDarkDesktop = darkDesktop;
        CaptureWallpaperLayer.Visibility = Visibility.Visible;

        var bg = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        if (darkDesktop)
        {
            bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 8, 20, 42), Offset = 0.0 });
            bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 14, 42, 86), Offset = 0.42 });
            bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 17, 56, 112), Offset = 0.68 });
            bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 9, 24, 52), Offset = 1.0 });
        }
        else
        {
            bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 224, 238, 252), Offset = 0.0 });
            bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 202, 226, 249), Offset = 0.44 });
            bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 184, 214, 246), Offset = 0.72 });
            bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 212, 232, 250), Offset = 1.0 });
        }

        CaptureWallpaperBase.Background = bg;
        ApplyAdaptiveBareTheme(darkDesktop);
    }

    internal void SetPreviewStepForCapture(
        int stepIndex,
        bool uninstallPreview = false,
        double progressPct = 0.0,
        bool progressSpinning = false,
        string? stageWord = null,
        string? sampleUrl = null,
        string? sampleUrlStatus = null)
    {
        InstallReelPresenter.StopProgressLoop();
        PathErrorPill.Visibility = Visibility.Collapsed;

        for (int i = 0; i < _stepPanels.Length; i++)
        {
            _stepPanels[i].Visibility = Visibility.Collapsed;
            _stepPanels[i].Opacity = 1.0;
            _stepTransforms[i].TranslateX = 0;
            _stepTransforms[i].ScaleX = 1.0;
            _stepTransforms[i].ScaleY = 1.0;
        }

        UninstallPanel.Visibility = Visibility.Collapsed;

        if (uninstallPreview)
        {
            DotStepperPanel.Visibility = Visibility.Collapsed;
            UninstallPanel.Visibility = Visibility.Visible;
            UninstallTitle.Text = "卸载应用";
            UninstallTitleShadow.Text = "卸载应用";
            KeepRosterPill.Visibility = Visibility.Visible;
            PrimaryActionButton.Visibility = Visibility.Visible;
            PrimaryActionButton.Background = new SolidColorBrush(Color.FromArgb(255, 196, 43, 28));
            PrimaryActionButton.Content = "卸载";
            BackButton.Visibility = Visibility.Collapsed;
            SkipButton.Visibility = Visibility.Collapsed;
            return;
        }

        _currentStep = Math.Clamp(stepIndex, 0, _stepPanels.Length - 1);
        DotStepperPanel.Visibility = Visibility.Visible;
        _stepPanels[_currentStep].Visibility = Visibility.Visible;
        UpdateDots(animate: false);

        if (_currentStep == 2 && !string.IsNullOrWhiteSpace(sampleUrl))
        {
            _loadedRosterInput = sampleUrl.Trim();
            RosterUrlBox.Text = sampleUrl;
            ShowRosterStatus("ok", sampleUrlStatus ?? "✓ 已识别 38 人");
        }
        else if (_currentStep == 3)
        {
            InstallReelPresenter.SetPreviewProgressFrame(progressPct, progressSpinning);
            ProgressThreadFill.Width = 240.0 * Math.Clamp(progressPct / 100.0, 0.0, 1.0);
            SetStageWord(stageWord ?? (progressPct >= 99.9 ? "安装完成" : "释放组件"));
        }
        else if (_currentStep == 4)
        {
            SparklePrimaryTransform.ScaleX = 1.0;
            SparklePrimaryTransform.ScaleY = 1.0;
            SparklePrimaryTransform.Rotation = 0.0;
            DoneSparklePrimary.Opacity = 0.96;
            SparkleSecondaryTransform.ScaleX = 1.0;
            SparkleSecondaryTransform.ScaleY = 1.0;
            SparkleSecondaryTransform.Rotation = 0.0;
            DoneSparkleSecondary.Opacity = 0.96;
        }

        _installFinished = _currentStep == 3 && !progressSpinning && progressPct >= 99.9;
        UpdateFooterButtons();
    }
#endif
}
