using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using RollCallApp.WinUI3.Helpers;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace RollCallApp.WinUI3.Setup;

public sealed partial class InstallerWindow : Window
{
    private const int WindowWidthDip = 760;
    private const int WindowHeightDip = 520;

    private readonly string _payloadDirectory;
    private readonly bool _uninstallMode;
    private readonly bool _directUpdateMode;
    private readonly Border[] _dots;
    private readonly FrameworkElement[] _stepPanels;
    private readonly CompositeTransform[] _stepTransforms;

    private int _currentStep;
    private bool _createDesktopShortcut = true;
    private bool _createStartMenuShortcut = true;
    private bool _launchAfterInstall = true;
    private bool _keepRosterOnUninstall = true;
    private bool _uninstallDone;
    private bool _isInstalling;
    private bool _isUninstalling;
    private bool _installFinished;
    private bool _isBusyAction;
    private bool _isDarkDesktop;

    private readonly SolidColorBrush _accentBlueBrush = new(Color.FromArgb(255, 0, 103, 192));
    private readonly SolidColorBrush _dangerRedBrush = new(Color.FromArgb(255, 196, 43, 28));
    private readonly SolidColorBrush _tileIdleBorderBrush = new(Color.FromArgb(24, 15, 23, 42));
    private readonly SolidColorBrush _tileIdleBadgeBrush = new(Color.FromArgb(255, 226, 232, 240));
    private readonly SolidColorBrush _dotActiveLightBrush = new(Color.FromArgb(255, 0, 103, 192));
    private readonly SolidColorBrush _dotDoneLightBrush = new(Color.FromArgb(135, 0, 103, 192));
    private readonly SolidColorBrush _dotIdleLightBrush = new(Color.FromArgb(56, 15, 23, 42));
    private readonly SolidColorBrush _dotActiveDarkBrush = new(Color.FromArgb(255, 96, 205, 255));
    private readonly SolidColorBrush _dotDoneDarkBrush = new(Color.FromArgb(165, 96, 205, 255));
    private readonly SolidColorBrush _dotIdleDarkBrush = new(Color.FromArgb(80, 255, 255, 255));
    private readonly SolidColorBrush _bareTextBrush = new();
    private readonly SolidColorBrush _bareMutedBrush = new();
    private readonly SolidColorBrush _bareShadowBrush = new();
    private readonly SolidColorBrush _trackBgBrush = new();

    private byte[]? _customRosterBytes;
    private string _loadedRosterInput = string.Empty;
    private string _installedExePath = string.Empty;
    private CancellationTokenSource? _activeCts;
    private bool _isClosed;

    public InstallerWindow(string? payloadDirectory, bool uninstallMode = false, string? directUpdateTargetDir = null)
    {
        _payloadDirectory = string.IsNullOrWhiteSpace(payloadDirectory)
            ? AppContext.BaseDirectory
            : payloadDirectory;
        _uninstallMode = uninstallMode;
        _directUpdateMode = !uninstallMode && !string.IsNullOrWhiteSpace(directUpdateTargetDir);

        InitializeComponent();

        _dots = [Dot0, Dot1, Dot2, Dot3, Dot4];
        _stepPanels = [Step0Panel, Step1Panel, Step2Panel, Step3Panel, Step4Panel];
        _stepTransforms = [Step0Transform, Step1Transform, Step2Transform, Step3Transform, Step4Transform];

        TransparentWindowHelper.ConfigureFramelessTransparentWindow(this, WindowWidthDip, WindowHeightDip);
        TransparentWindowHelper.AttachEmptySpaceDrag(this, RootCanvas);

        LoadBrandIcons();
        InstallPathBox.Text = _directUpdateMode
            ? directUpdateTargetDir!.Trim()
            : InstallerEngine.PreferredDefaultInstallDirectory;

        _isDarkDesktop = RootCanvas.ActualTheme == ElementTheme.Dark;
        InstallReelPresenter.ConfigureInstallProgressMode(_isDarkDesktop);
        InstallReelPresenter.ProgressChanged += OnReelProgressChanged;
        InstallReelPresenter.InstallProgressCompleted += OnReelInstallCompleted;

        RootCanvas.ActualThemeChanged += (_, _) =>
        {
            if (!_isClosed && CaptureWallpaperLayer.Visibility == Visibility.Collapsed)
            {
                _isDarkDesktop = RootCanvas.ActualTheme == ElementTheme.Dark;
                ApplyAdaptiveBareTheme(_isDarkDesktop);
            }
        };

        Step0Title.Foreground = _bareTextBrush;
        Step1Title.Foreground = _bareTextBrush;
        Step2Title.Foreground = _bareTextBrush;
        Step4Title.Foreground = _bareTextBrush;
        UninstallTitle.Foreground = _bareTextBrush;
        InstallStageWord.Foreground = _bareMutedBrush;
        SkipButton.Foreground = _bareMutedBrush;
        Step0TitleShadow.Foreground = _bareShadowBrush;
        Step1TitleShadow.Foreground = _bareShadowBrush;
        Step2TitleShadow.Foreground = _bareShadowBrush;
        Step4TitleShadow.Foreground = _bareShadowBrush;
        UninstallTitleShadow.Foreground = _bareShadowBrush;
        InstallStageWordShadow.Foreground = _bareShadowBrush;
        ProgressThreadTrack.Background = _trackBgBrush;

        ApplyAdaptiveBareTheme(_isDarkDesktop);
        SyncOptionTilesVisual();
        SyncSwitchVisual(LaunchSwitchTrack, LaunchSwitchThumbTx, _launchAfterInstall, animate: false);
        SyncSwitchVisual(KeepRosterSwitchTrack, KeepRosterThumbTx, _keepRosterOnUninstall, animate: false);

        if (_uninstallMode)
        {
            Title = "卸载 随机点名助手";
            DotStepperPanel.Visibility = Visibility.Collapsed;
            Step0Panel.Visibility = Visibility.Collapsed;
            UninstallPanel.Visibility = Visibility.Visible;
        }
        else if (_directUpdateMode)
        {
            Title = "正在更新 随机点名助手";
            _createDesktopShortcut = false;
            _createStartMenuShortcut = false;
            _launchAfterInstall = true;
            _currentStep = 3;
            DotStepperPanel.Visibility = Visibility.Collapsed;
            Step0Panel.Visibility = Visibility.Collapsed;
            Step3Panel.Visibility = Visibility.Visible;
            bool started = false;
            RootCanvas.Loaded += (_, _) =>
            {
                if (!started && !_isClosed)
                {
                    started = true;
                    _ = BeginInstallationAsync();
                }
            };
        }
        else
        {
            Title = "随机点名助手 安装向导";
            UpdateDots(animate: false);
        }

        UpdateFooterButtons();
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isInstalling || _isUninstalling)
        {
            args.Cancel = true;
        }
    }

    private CancellationTokenSource ResetActiveCts()
    {
        CancellationTokenSource? previous = _activeCts;
        _activeCts = new CancellationTokenSource();
        if (previous is not null)
        {
            try { previous.Cancel(); } catch { }
            try { previous.Dispose(); } catch { }
        }

        return _activeCts;
    }

    private void LoadBrandIcons()
    {
        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app_icon.png");
            if (File.Exists(iconPath))
            {
                var uri = new Uri(iconPath);
                Step0AppIcon.Source = new BitmapImage(uri);
                Step4AppIcon.Source = new BitmapImage(uri);
            }
        }
        catch
        {
        }
    }

    private void ApplyAdaptiveBareTheme(bool isDark)
    {
        _bareTextBrush.Color = isDark ? Colors.White : Color.FromArgb(255, 15, 23, 42);
        _bareMutedBrush.Color = isDark ? Color.FromArgb(190, 255, 255, 255) : Color.FromArgb(156, 15, 23, 42);
        _bareShadowBrush.Color = isDark ? Color.FromArgb(140, 0, 0, 0) : Color.FromArgb(52, 15, 35, 72);
        _trackBgBrush.Color = isDark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(34, 15, 23, 42);

        InstallReelPresenter.SetDesktopSurfaceTheme(isDark);
        UpdateDots(animate: false);
    }

    private void UpdateDots(bool animate)
    {
        SolidColorBrush activeBrush = _isDarkDesktop ? _dotActiveDarkBrush : _dotActiveLightBrush;
        SolidColorBrush doneBrush = _isDarkDesktop ? _dotDoneDarkBrush : _dotDoneLightBrush;
        SolidColorBrush idleBrush = _isDarkDesktop ? _dotIdleDarkBrush : _dotIdleLightBrush;

        for (int i = 0; i < _dots.Length; i++)
        {
            double targetW = i == _currentStep ? 30.0 : 8.0;
            _dots[i].Background = i == _currentStep ? activeBrush : (i < _currentStep ? doneBrush : idleBrush);

            if (animate)
            {
                var sb = new Storyboard();
                var anim = new DoubleAnimation
                {
                    To = targetW,
                    Duration = TimeSpan.FromMilliseconds(340),
                    EnableDependentAnimation = true,
                    EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
                };
                Storyboard.SetTarget(anim, _dots[i]);
                Storyboard.SetTargetProperty(anim, "Width");
                sb.Children.Add(anim);
                sb.Begin();
            }
            else
            {
                _dots[i].Width = targetW;
            }
        }
    }

    private void UpdateFooterButtons()
    {
        BackButton.Visibility = Visibility.Collapsed;
        SkipButton.Visibility = Visibility.Collapsed;
        PrimaryActionButton.Visibility = Visibility.Visible;
        PrimaryActionButton.IsEnabled = true;
        PrimaryActionButton.Background = _accentBlueBrush;

        if (_uninstallMode)
        {
            PrimaryActionButton.Background = _uninstallDone ? _accentBlueBrush : _dangerRedBrush;
            PrimaryActionButton.Content = _uninstallDone ? "关闭" : "卸载";
            return;
        }

        switch (_currentStep)
        {
            case 0:
                PrimaryActionButton.Content = "下一步";
                break;
            case 1:
                BackButton.Visibility = Visibility.Visible;
                PrimaryActionButton.Content = "下一步";
                break;
            case 2:
                BackButton.Visibility = Visibility.Visible;
                SkipButton.Visibility = Visibility.Visible;
                PrimaryActionButton.Content = "开始安装";
                break;
            case 3:
                PrimaryActionButton.Visibility = _installFinished ? Visibility.Visible : Visibility.Collapsed;
                PrimaryActionButton.Content = "继续";
                break;
            case 4:
                PrimaryActionButton.Content = _launchAfterInstall ? "启动" : "完成";
                break;
        }
    }

    private void TransitionToStep(int nextStep)
    {
        if (nextStep < 0 || nextStep >= _stepPanels.Length || nextStep == _currentStep)
        {
            return;
        }

        int prevStep = _currentStep;
        bool forward = nextStep > prevStep;
        _currentStep = nextStep;

        FrameworkElement outPanel = _stepPanels[prevStep];
        CompositeTransform outTx = _stepTransforms[prevStep];
        FrameworkElement inPanel = _stepPanels[nextStep];
        CompositeTransform inTx = _stepTransforms[nextStep];

        double offset = forward ? 52.0 : -52.0;

        var outSb = new Storyboard();
        AddDoubleAnim(outSb, outTx, "TranslateX", 0, -offset, 240, new CubicEase { EasingMode = EasingMode.EaseIn });
        AddDoubleAnim(outSb, outPanel, "Opacity", 1.0, 0.0, 200, null);
        outSb.Completed += (_, _) =>
        {
            if (_currentStep != prevStep)
            {
                outPanel.Visibility = Visibility.Collapsed;
            }
        };
        outSb.Begin();

        inTx.TranslateX = offset;
        inTx.ScaleX = 0.95;
        inTx.ScaleY = 0.95;
        inPanel.Opacity = 0.0;
        inPanel.Visibility = Visibility.Visible;

        var inSb = new Storyboard();
        var springEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.16 };
        AddDoubleAnim(inSb, inTx, "TranslateX", offset, 0, 400, springEase);
        AddDoubleAnim(inSb, inTx, "ScaleX", 0.95, 1.0, 380, springEase);
        AddDoubleAnim(inSb, inTx, "ScaleY", 0.95, 1.0, 380, springEase);
        AddDoubleAnim(inSb, inPanel, "Opacity", 0.0, 1.0, 260, null);
        inSb.Begin();

        UpdateDots(animate: true);
        UpdateFooterButtons();

        if (nextStep == 3)
        {
            _ = BeginInstallationAsync();
        }
        else if (nextStep == 4)
        {
            PlayCompletionSparkles();
        }
    }

    private void PlayCompletionSparkles()
    {
        PlaySparklePop(SparklePrimaryTransform, DoneSparklePrimary, delayMs: 60);
        PlaySparklePop(SparkleSecondaryTransform, DoneSparkleSecondary, delayMs: 180);
    }

    private static void PlaySparklePop(CompositeTransform tx, UIElement el, int delayMs)
    {
        tx.ScaleX = 0.0;
        tx.ScaleY = 0.0;
        tx.Rotation = -28.0;
        el.Opacity = 0.0;

        var sb = new Storyboard { BeginTime = TimeSpan.FromMilliseconds(delayMs) };
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 };
        AddDoubleAnim(sb, tx, "ScaleX", 0.0, 1.0, 560, ease);
        AddDoubleAnim(sb, tx, "ScaleY", 0.0, 1.0, 560, ease);
        AddDoubleAnim(sb, tx, "Rotation", -28.0, 0.0, 560, ease);
        AddDoubleAnim(sb, el, "Opacity", 0.0, 0.96, 260, null);
        sb.Begin();
    }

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

        CancellationTokenSource cts = ResetActiveCts();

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
        catch (Exception ex)
        {
            result = new InstallResult(false, ex.Message, string.Empty, string.Empty, false);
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
                        catch
                        {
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
        catch
        {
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
    // Step 1 / 2 / 3 / 5 & Uninstall Handlers
    // =========================================================================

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
        catch
        {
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
        try
        {
            CancellationTokenSource cts = ResetActiveCts();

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
        finally
        {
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

            _ = ResetActiveCts();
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
        catch
        {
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

        _ = ResetActiveCts();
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
                catch
                {
                }
            }

            Close();
        }
        catch
        {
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

    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
    {
        if (!_isInstalling && !_isUninstalling)
        {
            Close();
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        AppWindow.Closing -= OnAppWindowClosing;
        if (_activeCts is not null)
        {
            try { _activeCts.Cancel(); } catch { }
            try { _activeCts.Dispose(); } catch { }
            _activeCts = null;
        }

        InstallReelPresenter.ProgressChanged -= OnReelProgressChanged;
        InstallReelPresenter.InstallProgressCompleted -= OnReelInstallCompleted;
        InstallReelPresenter.StopProgressLoop();
    }

    private static void AddDoubleAnim(
        Storyboard sb,
        DependencyObject target,
        string property,
        double from,
        double to,
        int durationMs,
        EasingFunctionBase? easing)
    {
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromMilliseconds(durationMs),
            EasingFunction = easing
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }

    // =========================================================================
    // Deterministic Preview Hooks for CI --capture-ui Screenshots
    // =========================================================================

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
}
