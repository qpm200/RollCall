#nullable enable
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Controls.LiquidGlass;
using RollCallApp.WinUI3.Controls.Material3;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using Windows.System;
using Windows.UI;

namespace RollCallApp.WinUI3;

public enum RollCallDialogOutcome
{
    Closed = 0,
    Primary = 1,
    Secondary = 2
}

public sealed class RollCallDialogRequest
{
    public required string Title { get; init; }
    public string? Subtitle { get; init; }
    public string? Message { get; init; }
    public string? NotesText { get; init; }
    public string? IconGlyph { get; init; }
    public string? PrimaryButtonText { get; init; }
    public string? SecondaryButtonText { get; init; }
    public string? CloseButtonText { get; init; } = "关闭";
    public bool IsPrimaryDestructive { get; init; }
    public bool IsBusyIndeterminate { get; init; }
    public string? BusyText { get; init; }
    public string? ToggleLabel { get; init; }
    public bool PreferStandaloneOnWinUI { get; init; }
    public double WidthDip { get; init; } = 400.0;
    public double HeightDip { get; init; } = 240.0;

    /// <summary>
    /// Optional intercept handler when Primary button is clicked.
    /// Return true to keep the dialog open (e.g. during live update download), false to close with Primary outcome.
    /// </summary>
    public Func<RollCallDialogController, bool>? OnPrimaryIntercept { get; init; }
    public Action? OnClosing { get; init; }
}

public sealed class RollCallDialogResult
{
    public RollCallDialogOutcome Outcome { get; init; }
    public bool IsToggleChecked { get; init; }
}

/// <summary>
/// Live UI controller exposed to long-running dialog workflows (such as in-app update download/verify).
/// </summary>
public sealed class RollCallDialogController
{
    private readonly RollCallDialogWindow _window;

    internal RollCallDialogController(RollCallDialogWindow window)
    {
        _window = window;
    }

    public bool IsToggleChecked => _window.GetToggleChecked();

    public void SetProgress(double fraction01, string statusText) =>
        _window.SetDownloadProgress(fraction01, statusText);

    public void SetDownloadingState(bool downloading, string? primaryLabel = null, string? closeLabel = null) =>
        _window.SetDownloadingState(downloading, primaryLabel, closeLabel);

    public void ForceClose(RollCallDialogOutcome outcome = RollCallDialogOutcome.Closed) =>
        _window.ForceCloseWithOutcome(outcome);
}

/// <summary>
/// Unified standalone 3-style modal dialog window covering WinUI Fluent, Android 16 Material 3 Expressive,
/// and Apple Liquid Glass v5 across all in-app confirmation, notice, busy-check, and update release flows.
/// </summary>
public sealed partial class RollCallDialogWindow : Window
{
    private readonly Window _owner;
    private readonly RollCallDialogRequest _request;
    private readonly RollCallDialogController _controller;
    private readonly TaskCompletionSource<RollCallDialogResult> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AppUiStyle _style;
    private readonly bool _isDark;
    private bool _isClosingAnimated;
    private bool _isClosed;
    private RollCallDialogOutcome _outcome = RollCallDialogOutcome.Closed;
    private bool _hasEntered;
    private double _lastProgressFraction;

    public bool IsWinUiLoaded { get; private set; }
    public bool IsMd3Loaded { get; private set; }
    public bool IsLiquidGlassLoaded { get; private set; }

    public RollCallDialogWindow(Window owner, RollCallDialogRequest request, AppUiStyle? overrideStyle = null, bool? overrideDark = null)
    {
        _owner = owner;
        _request = request;
        _controller = new RollCallDialogController(this);
        InitializeComponent();

        var app = (App)Application.Current;
        _style = overrideStyle ?? app.CurrentUiStyle;
        ElementTheme effectiveTheme = overrideDark.HasValue
            ? (overrideDark.Value ? ElementTheme.Dark : ElementTheme.Light)
            : app.CurrentTheme;
        _isDark = overrideDark ?? WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);

        Title = request.Title;
        int wDip = (int)Math.Ceiling(Math.Max(340.0, request.WidthDip) + (_style == AppUiStyle.LiquidGlass ? 28.0 : 0.0));
        int hDip = (int)Math.Ceiling(Math.Max(188.0, request.HeightDip) + (_style == AppUiStyle.LiquidGlass ? 28.0 : 0.0));

        WindowHelper.TryApplyBackdropForStyle(this, _style, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: false);
        WindowHelper.ConfigureOwnedChildWindow(
            this,
            owner,
            titleBarElement: null,
            widthDip: wDip,
            heightDip: hDip,
            resizable: false,
            modal: true,
            tallTitleBar: false);
        WindowHelper.ApplyWindowChromeForStyle(this, _style, winUiTitleBar: null, resizable: false, minimizable: false, tallTitleBar: false);
        WindowHelper.ApplyTheme(this, RootGrid, effectiveTheme);

        RealizeAndPopulateStyleTree();
        WindowMotionHelper.PrepareWindowEntrance(RootGrid, _style);

        RootGrid.Loaded += OnRootLoaded;
        RootGrid.KeyDown += OnRootKeyDown;
        Closed += OnWindowClosed;
    }

    public static async Task<RollCallDialogResult> ShowStyledAsync(
        Window owner,
        FrameworkElement ownerRoot,
        RollCallDialogRequest request)
    {
        var app = (App)Application.Current;
        if (app.CurrentUiStyle == AppUiStyle.WinUI &&
            !request.PreferStandaloneOnWinUI &&
            !request.IsBusyIndeterminate &&
            request.OnPrimaryIntercept is null &&
            ownerRoot.XamlRoot is not null)
        {
            var cd = new ContentDialog
            {
                Title = request.Title,
                Content = request.Message ?? string.Empty,
                PrimaryButtonText = request.PrimaryButtonText ?? string.Empty,
                SecondaryButtonText = request.SecondaryButtonText ?? string.Empty,
                CloseButtonText = request.CloseButtonText ?? "知道了",
                DefaultButton = !string.IsNullOrEmpty(request.PrimaryButtonText)
                    ? ContentDialogButton.Primary
                    : ContentDialogButton.Close,
                RequestedTheme = ownerRoot.ActualTheme,
                XamlRoot = ownerRoot.XamlRoot
            };
            ContentDialogResult r = await cd.ShowAsync();
            RollCallDialogOutcome outcome = r switch
            {
                ContentDialogResult.Primary => RollCallDialogOutcome.Primary,
                ContentDialogResult.Secondary => RollCallDialogOutcome.Secondary,
                _ => RollCallDialogOutcome.Closed
            };
            return new RollCallDialogResult { Outcome = outcome, IsToggleChecked = false };
        }

        var dlg = new RollCallDialogWindow(owner, request);
        return await dlg.ShowAndWaitAsync();
    }

    public RollCallDialogController Controller => _controller;

    public Task<RollCallDialogResult> ShowAndWaitAsync()
    {
        AppWindow.Show();
        Activate();
        return _tcs.Task;
    }

    internal bool GetToggleChecked() => _style switch
    {
        AppUiStyle.Material3 => Md3ToggleSwitch?.IsOn ?? false,
        AppUiStyle.LiquidGlass => LgToggleSwitch?.IsOn ?? false,
        _ => WinUiToggleCheck?.IsChecked == true
    };

    internal void SetDownloadProgress(double fraction01, string statusText)
    {
        if (_isClosed)
        {
            return;
        }

        double clamped = Math.Clamp(fraction01, 0.0, 1.0);
        _lastProgressFraction = clamped;
        switch (_style)
        {
            case AppUiStyle.Material3:
                if (Md3ProgressPanel is not null) Md3ProgressPanel.Visibility = Visibility.Visible;
                if (Md3ProgressStatus is not null) Md3ProgressStatus.Text = statusText;
                if (Md3ProgressBar is not null)
                {
                    Md3ProgressBar.Progress = clamped;
                    Md3ProgressBar.SetAnimationActive(true);
                }

                break;

            case AppUiStyle.LiquidGlass:
                if (LgProgressPanel is not null) LgProgressPanel.Visibility = Visibility.Visible;
                if (LgProgressStatus is not null) LgProgressStatus.Text = statusText;
                UpdateLgProgressFillWidth();
                break;

            default:
                if (WinUiProgressPanel is not null) WinUiProgressPanel.Visibility = Visibility.Visible;
                if (WinUiProgressStatus is not null) WinUiProgressStatus.Text = statusText;
                if (WinUiProgressBar is not null) WinUiProgressBar.Value = clamped * 100.0;
                break;
        }
    }

    internal void SetDownloadingState(bool downloading, string? primaryLabel, string? closeLabel)
    {
        if (_isClosed)
        {
            return;
        }

        switch (_style)
        {
            case AppUiStyle.Material3:
                if (Md3PrimaryButton is not null) Md3PrimaryButton.IsEnabled = !downloading;
                if (Md3SecondaryButton is not null) Md3SecondaryButton.IsEnabled = !downloading;
                if (Md3ToggleSwitch is not null) Md3ToggleSwitch.IsEnabled = !downloading;
                if (primaryLabel is not null && Md3PrimaryText is not null) Md3PrimaryText.Text = primaryLabel;
                if (closeLabel is not null && Md3CloseText is not null) Md3CloseText.Text = closeLabel;
                if (Md3ProgressBar is not null) Md3ProgressBar.SetAnimationActive(downloading);
                break;

            case AppUiStyle.LiquidGlass:
                if (LgPrimaryButton is not null) LgPrimaryButton.IsEnabled = !downloading;
                if (LgSecondaryButton is not null) LgSecondaryButton.IsEnabled = !downloading;
                if (LgToggleSwitch is not null) LgToggleSwitch.IsEnabled = !downloading;
                if (primaryLabel is not null && LgPrimaryText is not null) LgPrimaryText.Text = primaryLabel;
                if (closeLabel is not null && LgCloseText is not null) LgCloseText.Text = closeLabel;
                break;

            default:
                if (WinUiPrimaryButton is not null) WinUiPrimaryButton.IsEnabled = !downloading;
                if (WinUiSecondaryButton is not null) WinUiSecondaryButton.IsEnabled = !downloading;
                if (WinUiToggleCheck is not null) WinUiToggleCheck.IsEnabled = !downloading;
                if (primaryLabel is not null && WinUiPrimaryButton is not null) WinUiPrimaryButton.Content = primaryLabel;
                if (closeLabel is not null && WinUiCloseButton is not null) WinUiCloseButton.Content = closeLabel;
                break;
        }
    }

    internal void ForceCloseWithOutcome(RollCallDialogOutcome outcome)
    {
        if (_isClosed)
        {
            return;
        }

        _outcome = outcome;
        _ = CloseGracefullyAsync();
    }

    private void RealizeAndPopulateStyleTree()
    {
        var app = (App)Application.Current;

        if (_style == AppUiStyle.Material3)
        {
            IsMd3Loaded = true;
            Bindings?.Initialize();
            Bindings?.Update();
            Md3ThemeBrushes brushes = app.CreateMd3Brushes(_isDark);
            RootGrid.Background = brushes.SurfaceLow;

            Md3DialogSurface.Background = brushes.SurfaceHigh;
            Md3DialogSurface.BorderBrush = brushes.OutlineVariant;
            Md3IconBadge.Background = _request.IsPrimaryDestructive ? brushes.ErrorContainer : brushes.PrimaryContainer;
            Md3TitleIcon.Glyph = string.IsNullOrEmpty(_request.IconGlyph)
                ? (_request.IsPrimaryDestructive ? "\uE74D" : "\uE946")
                : _request.IconGlyph;
            Md3TitleIcon.Foreground = _request.IsPrimaryDestructive ? brushes.OnErrorContainer : brushes.OnPrimaryContainer;

            Md3TitleText.Text = _request.Title;
            Md3TitleText.Foreground = brushes.OnSurface;

            if (!string.IsNullOrWhiteSpace(_request.Subtitle))
            {
                Md3SubtitleText.Text = _request.Subtitle;
                Md3SubtitleText.Foreground = brushes.OnSurfaceVariant;
                Md3SubtitleText.Visibility = Visibility.Visible;
            }

            if (_request.IsBusyIndeterminate)
            {
                Md3BusyPanel.Visibility = Visibility.Visible;
                Md3BusyText.Text = _request.BusyText ?? "请稍候…";
                Md3BusyText.Foreground = brushes.OnSurfaceVariant;
                Md3BusyWave.ApplyTheme(brushes);
                Md3BusyWave.SetDialState(DualRingDialPhase.Spinning);
                Md3BusyWave.SetAnimationActive(true);
            }

            if (!string.IsNullOrWhiteSpace(_request.Message))
            {
                Md3MessageText.Text = _request.Message;
                Md3MessageText.Foreground = brushes.OnSurfaceVariant;
                Md3MessageText.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(_request.NotesText))
            {
                Md3NotesCard.Background = brushes.SurfaceHighest;
                Md3NotesText.Text = _request.NotesText;
                Md3NotesText.Foreground = brushes.OnSurface;
                Md3NotesCard.Visibility = Visibility.Visible;
            }

            Md3ProgressStatus.Foreground = brushes.OnSurfaceVariant;
            Md3ProgressBar.ApplyTheme(brushes);

            if (!string.IsNullOrWhiteSpace(_request.ToggleLabel))
            {
                Md3ToggleLabel.Text = _request.ToggleLabel;
                Md3ToggleLabel.Foreground = brushes.OnSurfaceVariant;
                Md3ToggleSwitch.ApplyTheme(brushes);
                Md3ToggleRow.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(_request.SecondaryButtonText))
            {
                Md3SecondaryText.Text = _request.SecondaryButtonText;
                Md3SecondaryText.Foreground = brushes.Primary;
                Md3SecondaryButton.ApplyColors(new SolidColorBrush(Colors.Transparent), brushes.Primary, brushes.SubtleHover);
                Md3SecondaryButton.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(_request.CloseButtonText))
            {
                Md3CloseText.Text = _request.CloseButtonText;
                Md3CloseText.Foreground = brushes.OnSecondaryContainer;
                Md3CloseButton.ApplyColors(brushes.SecondaryContainer, brushes.OnSecondaryContainer, brushes.SubtleHover);
                Md3CloseButton.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(_request.PrimaryButtonText))
            {
                Md3PrimaryText.Text = _request.PrimaryButtonText;
                if (_request.IsPrimaryDestructive)
                {
                    Md3PrimaryText.Foreground = brushes.OnErrorContainer;
                    Md3PrimaryButton.ApplyColors(brushes.ErrorContainer, brushes.OnErrorContainer, brushes.SubtleHover);
                }
                else
                {
                    Md3PrimaryText.Foreground = brushes.OnPrimary;
                    Md3PrimaryButton.ApplyColors(brushes.Primary, brushes.OnPrimary, brushes.SubtleHover);
                }

                Md3PrimaryButton.Visibility = Visibility.Visible;
            }

            TransparentWindowHelper.AttachEmptySpaceDrag(this, Md3DialogRoot);
            return;
        }

        if (_style == AppUiStyle.LiquidGlass)
        {
            IsLiquidGlassLoaded = true;
            Bindings?.Initialize();
            Bindings?.Update();
            RootGrid.Background = new SolidColorBrush(Colors.Transparent);

            LgDialogBackdrop.AttachWindow(this);
            LgDialogBackdrop.SetActive(true);
            LgDialogBackdrop.ApplyTheme(_isDark, app.CurrentLiquidGlassDesktopRefraction);
            TransparentWindowHelper.EnableDynamicGapClickThrough(this, LgDialogBackdrop.HitTestSheet);
            TransparentWindowHelper.AttachEmptySpaceDrag(this, LiquidGlassDialogRoot, () => LgDialogBackdrop.RefreshSurface());

            var primaryInk = new SolidColorBrush(_isDark ? Color.FromArgb(245, 250, 252, 255) : Color.FromArgb(240, 18, 24, 38));
            var secondaryInk = new SolidColorBrush(_isDark ? Color.FromArgb(190, 215, 224, 242) : Color.FromArgb(185, 50, 60, 82));
            var appleBlue = new SolidColorBrush(_isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255));
            var destructiveRed = new SolidColorBrush(_isDark ? Color.FromArgb(255, 255, 92, 84) : Color.FromArgb(255, 226, 48, 38));

            LgTitleText.Text = _request.Title;
            LgTitleText.Foreground = primaryInk;

            if (!string.IsNullOrWhiteSpace(_request.Subtitle))
            {
                LgSubtitleText.Text = _request.Subtitle;
                LgSubtitleText.Foreground = secondaryInk;
                LgSubtitleText.Visibility = Visibility.Visible;
            }

            if (_request.IsBusyIndeterminate)
            {
                LgBusyPanel.Visibility = Visibility.Visible;
                LgBusyRing.IsActive = true;
                LgBusyText.Text = _request.BusyText ?? "请稍候…";
                LgBusyText.Foreground = secondaryInk;
            }

            if (!string.IsNullOrWhiteSpace(_request.Message))
            {
                LgMessageText.Text = _request.Message;
                LgMessageText.Foreground = secondaryInk;
                LgMessageText.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(_request.NotesText))
            {
                LgNotesCard.Background = new SolidColorBrush(_isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(64, 255, 255, 255));
                LgNotesCard.BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(42, 18, 28, 46));
                LgNotesText.Text = _request.NotesText;
                LgNotesText.Foreground = primaryInk;
                LgNotesCard.Visibility = Visibility.Visible;
            }

            LgProgressStatus.Foreground = secondaryInk;
            LgProgressTrack.Background = new SolidColorBrush(_isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(32, 18, 28, 46));
            LgProgressFill.Background = appleBlue;
            LgProgressTrack.SizeChanged += (_, _) => UpdateLgProgressFillWidth();

            if (!string.IsNullOrWhiteSpace(_request.ToggleLabel))
            {
                LgToggleLabel.Text = _request.ToggleLabel;
                LgToggleLabel.Foreground = secondaryInk;
                LgToggleSwitch.ApplyTheme(_isDark);
                LgToggleRow.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(_request.SecondaryButtonText))
            {
                LgSecondaryText.Text = _request.SecondaryButtonText;
                LgSecondaryText.Foreground = primaryInk;
                LgSecondaryButton.ApplyTheme(_isDark);
                LgSecondaryButton.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(_request.CloseButtonText))
            {
                LgCloseText.Text = _request.CloseButtonText;
                LgCloseText.Foreground = primaryInk;
                LgCloseButton.ApplyTheme(_isDark);
                LgCloseButton.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(_request.PrimaryButtonText))
            {
                LgPrimaryText.Text = _request.PrimaryButtonText;
                LgPrimaryText.Foreground = _request.IsPrimaryDestructive ? destructiveRed : appleBlue;
                LgPrimaryButton.IsDestructive = _request.IsPrimaryDestructive;
                LgPrimaryButton.IsAccent = !_request.IsPrimaryDestructive;
                LgPrimaryButton.ApplyTheme(_isDark);
                LgPrimaryButton.Visibility = Visibility.Visible;
            }

            return;
        }

        // WinUI Fluent standalone layout
        IsWinUiLoaded = true;
        Bindings?.Initialize();
        Bindings?.Update();
        WinUiTitleText.Text = _request.Title;

        if (_request.IsBusyIndeterminate)
        {
            WinUiBusyPanel.Visibility = Visibility.Visible;
            WinUiBusyRing.IsActive = true;
            WinUiBusyText.Text = _request.BusyText ?? "请稍候…";
        }

        if (!string.IsNullOrWhiteSpace(_request.Message))
        {
            WinUiMessageText.Text = _request.Message;
            WinUiMessageText.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(_request.NotesText))
        {
            WinUiNotesText.Text = _request.NotesText;
            WinUiNotesCard.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(_request.ToggleLabel))
        {
            WinUiToggleCheck.Content = _request.ToggleLabel;
            WinUiToggleCheck.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(_request.SecondaryButtonText))
        {
            WinUiSecondaryButton.Content = _request.SecondaryButtonText;
            WinUiSecondaryButton.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(_request.CloseButtonText))
        {
            WinUiCloseButton.Content = _request.CloseButtonText;
            WinUiCloseButton.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(_request.PrimaryButtonText))
        {
            WinUiPrimaryButton.Content = _request.PrimaryButtonText;
            WinUiPrimaryButton.Visibility = Visibility.Visible;
        }
    }

    private void UpdateLgProgressFillWidth()
    {
        if (LgProgressTrack is not null && LgProgressFill is not null && LgProgressTrack.ActualWidth > 1.0)
        {
            LgProgressFill.Width = LgProgressTrack.ActualWidth * Math.Clamp(_lastProgressFraction, 0.0, 1.0);
        }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        if (_hasEntered)
        {
            return;
        }

        _hasEntered = true;
        if (_style == AppUiStyle.LiquidGlass && LgDialogBackdrop is not null)
        {
            LgDialogBackdrop.RefreshSurface();
        }

        WindowMotionHelper.PlayWindowEntrance(RootGrid, _style);
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && !string.IsNullOrWhiteSpace(_request.PrimaryButtonText))
        {
            bool primaryEnabled = _style switch
            {
                AppUiStyle.Material3 => Md3PrimaryButton?.IsEnabled == true,
                AppUiStyle.LiquidGlass => LgPrimaryButton?.IsEnabled == true,
                _ => WinUiPrimaryButton?.IsEnabled == true
            };
            if (primaryEnabled)
            {
                e.Handled = true;
                HandlePrimaryClick();
            }
        }
    }

    private void OnEscapeAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        HandleCloseClick();
    }

    private void OnWinUiPrimaryClick(object sender, RoutedEventArgs e) => HandlePrimaryClick();
    private void OnWinUiSecondaryClick(object sender, RoutedEventArgs e) => HandleSecondaryClick();
    private void OnWinUiCloseClick(object sender, RoutedEventArgs e) => HandleCloseClick();

    private void OnCustomPrimaryClick(object? sender, EventArgs e) => HandlePrimaryClick();
    private void OnCustomSecondaryClick(object? sender, EventArgs e) => HandleSecondaryClick();
    private void OnCustomCloseClick(object? sender, EventArgs e) => HandleCloseClick();

    private void OnLgPrimaryClick(object? sender, RoutedEventArgs e) => HandlePrimaryClick();
    private void OnLgSecondaryClick(object? sender, RoutedEventArgs e) => HandleSecondaryClick();
    private void OnLgCloseClick(object? sender, RoutedEventArgs e) => HandleCloseClick();

    private void HandlePrimaryClick()
    {
        if (_request.OnPrimaryIntercept is not null && _request.OnPrimaryIntercept(_controller))
        {
            return;
        }

        _outcome = RollCallDialogOutcome.Primary;
        _ = CloseGracefullyAsync();
    }

    private void HandleSecondaryClick()
    {
        _outcome = RollCallDialogOutcome.Secondary;
        _ = CloseGracefullyAsync();
    }

    private void HandleCloseClick()
    {
        _outcome = RollCallDialogOutcome.Closed;
        _ = CloseGracefullyAsync();
    }

    private async Task CloseGracefullyAsync()
    {
        if (_isClosingAnimated || _isClosed)
        {
            return;
        }

        _isClosingAnimated = true;
        try
        {
            await WindowMotionHelper.PlayWindowExitAsync(RootGrid, _style);
        }
        catch
        {
        }

        if (!_isClosed)
        {
            Close();
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        _request.OnClosing?.Invoke();

        if (Md3BusyWave is not null) Md3BusyWave.SetAnimationActive(false);
        if (Md3ProgressBar is not null) Md3ProgressBar.SetAnimationActive(false);

        TransparentWindowHelper.DisableDynamicGapClickThrough(this);
        if (LgDialogBackdrop is not null)
        {
            LgDialogBackdrop.SetActive(false);
            LgDialogBackdrop.Cleanup();
        }

        _tcs.TrySetResult(new RollCallDialogResult
        {
            Outcome = _outcome,
            IsToggleChecked = GetToggleChecked()
        });

        try
        {
            _owner.Activate();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("RollCallDialogWindow", "Failed reactivating owner window on dialog close.", ex);
        }
    }

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => RootGrid;

    internal void SetPreviewWallpaper(bool enabled)
    {
        if (LgDialogBackdrop is not null)
        {
            LgDialogBackdrop.SetPreviewWallpaper(enabled);
        }
    }

    internal void SnapPreviewProgress(double fraction, string statusText)
    {
        SetDownloadProgress(fraction, statusText);
        if (Md3ProgressBar is not null)
        {
            Md3ProgressBar.SetAnimationActive(false);
        }
    }
#endif
}
