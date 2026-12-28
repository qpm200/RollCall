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

    private CancellationTokenSource BeginOperationCts()
    {
        var cts = new CancellationTokenSource();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _activeCts, cts);
        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Best-effort cancellation of already-completed operation CTS.
            }
            catch (AggregateException ex)
            {
                Helpers.AppLogger.Warn("InstallerWindow", "Cancellation callback faulted while replacing operation CTS.", ex);
            }
        }

        return cts;
    }

    private void EndOperationCts(CancellationTokenSource cts)
    {
        Interlocked.CompareExchange(ref _activeCts, null, cts);
        cts.Dispose();
    }

    private void CancelActiveOperation()
    {
        CancellationTokenSource? current = Interlocked.Exchange(ref _activeCts, null);
        if (current is not null)
        {
            try
            {
                current.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Best-effort cancellation of already-completed operation CTS.
            }
            catch (AggregateException ex)
            {
                Helpers.AppLogger.Warn("InstallerWindow", "Cancellation callback faulted while cancelling operation CTS.", ex);
            }
        }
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
        catch (Exception ex)
        {
            AppLogger.Warn("InstallerWindow.Icons", "Failed to load installer brand icon.", ex);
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
        CancelActiveOperation();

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

}
