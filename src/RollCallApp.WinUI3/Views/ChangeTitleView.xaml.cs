#nullable enable
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using Windows.System;
using Windows.UI;

namespace RollCallApp.WinUI3;

public sealed partial class ChangeTitleView : UserControl
{
    private static readonly SolidColorBrush s_transparentBrush = new(Colors.Transparent);

    private readonly ChangeTitleWindow _hostWindow;
    private readonly Window _owner;
    private readonly string _defaultTitle;
    private readonly TaskCompletionSource<string?> _tcs = new();
    private readonly WindowBoundsAnimator _boundsAnimator;
    private AppUiStyle _activeStyle = AppUiStyle.WinUI;
    private Md3ThemeBrushes? _md3Brushes;
    private SolidColorBrush? _lgFocusBorderBrush;
    private SolidColorBrush? _lgIdleBorderBrush;
    private string _currentTitleText;
    private bool _winUiRealized;
    private bool _md3Realized;
    private bool _lgRealized;
    private bool _resultSet;
    private bool _isClosingAnimated;
    private bool _hasEntered;
    private int _styleSwitchVersion;

    private bool IsMaterial3Style => _activeStyle == AppUiStyle.Material3;
    private bool IsLiquidGlassStyle => _activeStyle == AppUiStyle.LiquidGlass;
    private TextBox? ActiveTitleBox => IsLiquidGlassStyle ? LgTitleTextBox : (IsMaterial3Style ? Md3TitleTextBox : TitleTextBox);

    internal ChangeTitleView(ChangeTitleWindow hostWindow, Window owner, string currentTitle, string defaultTitle = AppSettings.DefaultWindowTitle)
    {
        _hostWindow = hostWindow;
        _owner = owner;
        _defaultTitle = defaultTitle;
        _currentTitleText = currentTitle;

        _hostWindow.Title = "修改标题";
        InitializeComponent();
        _hostWindow.Content = this;

        var app = (App)Application.Current;
        _activeStyle = app.CurrentUiStyle;
        EnsureStyleSubtreeRealized(_activeStyle);

        WindowSizeDip size = UiStyleWindowMetrics.GetChangeTitleWindowSize(_activeStyle);
        WindowHelper.TryApplyBackdropForStyle(_hostWindow, _activeStyle, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: false);

        WindowHelper.ConfigureOwnedChildWindow(
            _hostWindow,
            owner,
            _winUiRealized ? AppTitleBar : null,
            size.Width,
            size.Height,
            resizable: false,
            modal: true,
            tallTitleBar: false);

        _boundsAnimator = new WindowBoundsAnimator(_hostWindow);
        WindowHelper.ApplyTheme(_hostWindow, RootGrid, app.CurrentTheme);
        ApplyStyleChromeAndBrushes(_activeStyle, animateResize: false);

        WindowMotionHelper.PrepareWindowEntrance(RootGrid, _activeStyle);

        RootGrid.Loaded += (_, _) =>
        {
            if (!_hasEntered)
            {
                _hasEntered = true;
                if (IsLiquidGlassStyle && _lgRealized)
                {
                    LgSheetBackdrop.RefreshSurface();
                }

                WindowMotionHelper.PlayWindowEntrance(RootGrid, _activeStyle);
            }

            TextBox? box = ActiveTitleBox;
            if (box is not null)
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            }
        };

        app.ThemeChanged += OnAppThemeChanged;
        app.BackdropMaterialChanged += OnBackdropMaterialChanged;
        app.UiStyleChanged += OnUiStyleChanged;
        app.MonetSeedChanged += OnMonetSeedChanged;
        app.LiquidGlassDesktopRefractionChanged += OnLiquidGlassRefractionChanged;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_resultSet)
            {
                WindowHelper.ApplyTheme(_hostWindow, RootGrid, ((App)Application.Current).CurrentTheme);
                ApplyActiveStyleBrushes();
            }
        };
        _hostWindow.Activated += OnWindowActivated;
        _hostWindow.Closed += OnWindowClosed;
    }

    public Task<string?> ShowAndWaitAsync()
    {
        _hostWindow.AppWindow.Show();
        _hostWindow.Activate();
        return _tcs.Task;
    }

    private void EnsureStyleSubtreeRealized(AppUiStyle style)
    {
        if (style == AppUiStyle.WinUI && !_winUiRealized)
        {
            FindName(nameof(WinUiRootContainer));
            _winUiRealized = true;
            TitleTextBox.Text = _currentTitleText;
        }
        else if (style == AppUiStyle.Material3 && !_md3Realized)
        {
            FindName(nameof(Md3RootContainer));
            _md3Realized = true;
            TransparentWindowHelper.AttachEmptySpaceDrag(_hostWindow, Md3TopBar);
            Md3HeaderShape.SetStaticShape(MaterialShapeKind.Cookie7Sided);
            Md3CloseBtn.Click += (_, _) => Cancel();
            Md3CancelBtn.Click += (_, _) => Cancel();
            Md3ConfirmBtn.Click += (_, _) => Confirm();
            Md3ResetDefaultBtn.Click += (_, _) => ResetToDefaultTitle();
            Md3TitleTextBox.Text = _currentTitleText;
        }
        else if (style == AppUiStyle.LiquidGlass && !_lgRealized)
        {
            FindName(nameof(LiquidGlassRootContainer));
            _lgRealized = true;
            LgSheetBackdrop.AttachWindow(_hostWindow);
            TransparentWindowHelper.AttachEmptySpaceDrag(_hostWindow, LgTopBar, () => LgSheetBackdrop.RefreshSurface());
            LgCloseBtn.Click += (_, _) => Cancel();
            LgCancelBtn.Click += (_, _) => Cancel();
            LgConfirmBtn.Click += (_, _) => Confirm();
            LgResetDefaultBtn.Click += (_, _) => ResetToDefaultTitle();
            LgTitleTextBox.Text = _currentTitleText;
        }
    }

    private void ApplyStyleChromeAndBrushes(AppUiStyle style, bool animateResize)
    {
        _activeStyle = style;
        EnsureStyleSubtreeRealized(style);

        bool isWinUi = style == AppUiStyle.WinUI;
        bool isMd3 = style == AppUiStyle.Material3;
        bool isLiquid = style == AppUiStyle.LiquidGlass;

        if (_winUiRealized) WinUiRootContainer.Visibility = isWinUi ? Visibility.Visible : Visibility.Collapsed;
        if (_md3Realized) Md3RootContainer.Visibility = isMd3 ? Visibility.Visible : Visibility.Collapsed;
        if (_lgRealized)
        {
            LiquidGlassRootContainer.Visibility = isLiquid ? Visibility.Visible : Visibility.Collapsed;
            LgSheetBackdrop.SetActive(isLiquid);
        }

        if (isLiquid && _lgRealized)
        {
            TransparentWindowHelper.EnableDynamicGapClickThrough(_hostWindow, LgSheetBackdrop.HitTestSheet);
        }
        else
        {
            TransparentWindowHelper.DisableDynamicGapClickThrough(_hostWindow);
        }

        var app = (App)Application.Current;
        WindowHelper.ApplyWindowChromeForStyle(_hostWindow, style, _winUiRealized ? AppTitleBar : null, resizable: false, minimizable: false, tallTitleBar: false);
        WindowHelper.TryApplyBackdropForStyle(_hostWindow, style, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: false);

        if (animateResize)
        {
            WindowSizeDip targetSize = UiStyleWindowMetrics.GetChangeTitleWindowSize(style);
            _boundsAnimator.AnimateToDipSize(targetSize.Width, targetSize.Height, animate: UiMotion.IsEnabled);
        }

        ApplyActiveStyleBrushes();
    }

    private void ApplyActiveStyleBrushes()
    {
        if (IsMaterial3Style)
        {
            ApplyMd3Brushes();
        }
        else if (IsLiquidGlassStyle)
        {
            ApplyLiquidGlassBrushes();
        }
        else
        {
            RootGrid.Background = null;
        }
    }

    private void ApplyLiquidGlassBrushes()
    {
        if (!_lgRealized)
        {
            return;
        }

        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);
        if (IsLiquidGlassStyle)
        {
            RootGrid.Background = s_transparentBrush;
        }

        LgSheetBackdrop.ApplyTheme(isDark, app.CurrentLiquidGlassDesktopRefraction);

        var primaryInk = new SolidColorBrush(isDark ? Color.FromArgb(245, 250, 252, 255) : Color.FromArgb(236, 18, 24, 38));
        var secondaryInk = new SolidColorBrush(isDark ? Color.FromArgb(182, 212, 222, 240) : Color.FromArgb(172, 46, 56, 76));
        var accentInk = new SolidColorBrush(isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255));
        _lgFocusBorderBrush = new SolidColorBrush(isDark ? Color.FromArgb(220, 64, 156, 255) : Color.FromArgb(220, 0, 118, 255));
        _lgIdleBorderBrush = new SolidColorBrush(isDark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(52, 20, 30, 50));

        LgTopTitle.Foreground = primaryInk;
        LgFieldLabel.Foreground = secondaryInk;
        LgHintLabel.Foreground = secondaryInk;
        LgTitleTextBox.Foreground = primaryInk;
        LgTitleTextBox.PlaceholderForeground = secondaryInk;
        LgTitleTextBox.SelectionHighlightColor = accentInk;

        LgInputCard.Background = new SolidColorBrush(isDark ? Color.FromArgb(62, 18, 22, 36) : Color.FromArgb(156, 255, 255, 255));
        LgInputCard.BorderBrush = LgTitleTextBox.FocusState != FocusState.Unfocused ? _lgFocusBorderBrush : _lgIdleBorderBrush;

        LgCloseBtn.ApplyTheme(isDark);
        LgCloseIcon.Foreground = secondaryInk;
        LgResetDefaultBtn.ApplyTheme(isDark);
        LgResetDefaultText.Foreground = accentInk;
        LgCancelBtn.ApplyTheme(isDark);
        LgCancelText.Foreground = primaryInk;
        LgConfirmBtn.ApplyTheme(isDark);
        LgConfirmText.Foreground = accentInk;
    }

    private void OnLgTitleGotFocus(object sender, RoutedEventArgs e)
    {
        if (_lgRealized && _lgFocusBorderBrush is not null)
        {
            LgInputCard.BorderBrush = _lgFocusBorderBrush;
        }
    }

    private void OnLgTitleLostFocus(object sender, RoutedEventArgs e)
    {
        if (_lgRealized && _lgIdleBorderBrush is not null)
        {
            LgInputCard.BorderBrush = _lgIdleBorderBrush;
        }
    }

    private void ApplyMd3Brushes()
    {
        if (!_md3Realized)
        {
            return;
        }

        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);
        Md3ThemeBrushes brushes = app.CreateMd3Brushes(isDark);
        _md3Brushes = brushes;

        Md3RootContainer.Background = brushes.SurfaceLow;
        if (IsMaterial3Style)
        {
            RootGrid.Background = brushes.SurfaceLow;
        }

        Md3HeaderShape.ShapeFill = brushes.TertiaryContainer;
        Md3HeaderIcon.Foreground = brushes.OnTertiaryContainer;
        Md3TopTitle.Foreground = brushes.OnSurface;
        Md3CloseBtn.ApplyColors(s_transparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3CloseIcon.Foreground = brushes.OnSurfaceVariant;

        Md3FieldLabel.Foreground = brushes.OnSurfaceVariant;
        Md3InputCard.Background = brushes.SurfaceContainer;
        Md3InputCard.BorderBrush = Md3TitleTextBox.FocusState != FocusState.Unfocused ? brushes.Primary : s_transparentBrush;
        Md3TitleTextBox.Foreground = brushes.OnSurface;
        Md3TitleTextBox.PlaceholderForeground = brushes.OnSurfaceVariant;
        Md3TitleTextBox.SelectionHighlightColor = brushes.Primary;
        Md3HintLabel.Foreground = brushes.OnSurfaceVariant;

        Md3ResetDefaultBtn.ApplyColors(brushes.SecondaryContainer, brushes.OnSecondaryContainer, brushes.SubtleHover);
        Md3ResetDefaultText.Foreground = brushes.OnSecondaryContainer;

        Md3CancelBtn.ApplyColors(brushes.SurfaceHighest, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3CancelText.Foreground = brushes.OnSurfaceVariant;

        Md3ConfirmBtn.ApplyColors(brushes.Primary, brushes.OnPrimary, brushes.SubtleHover);
        Md3ConfirmText.Foreground = brushes.OnPrimary;
    }

    private void OnMd3TitleGotFocus(object sender, RoutedEventArgs e)
    {
        if (_md3Realized && _md3Brushes is not null)
        {
            Md3InputCard.BorderBrush = _md3Brushes.Primary;
        }
    }

    private void OnMd3TitleLostFocus(object sender, RoutedEventArgs e)
    {
        if (_md3Realized)
        {
            Md3InputCard.BorderBrush = s_transparentBrush;
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_winUiRealized) WindowHelper.ApplyTitleBarActivationVisual(AppTitleBar, args);
        if (_md3Realized) Md3TopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.68 : 1.0;
        if (_lgRealized) LgTopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.72 : 1.0;
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        if (_resultSet) return;
        WindowHelper.ApplyTheme(_hostWindow, RootGrid, theme);
        ApplyActiveStyleBrushes();
        WindowMotionHelper.PlayThemeCrossDissolve(RootGrid);
    }

    private void OnBackdropMaterialChanged(AppBackdropMaterial material)
    {
        if (!_resultSet)
        {
            WindowHelper.TryApplyBackdropForStyle(_hostWindow, _activeStyle, material, keepActiveWhenUnfocused: false);
        }
    }

    private void OnUiStyleChanged(AppUiStyle style)
    {
        if (_resultSet || style == _activeStyle)
        {
            return;
        }

        _ = SwitchStyleWithMotionAsync(style);
    }

    private async Task SwitchStyleWithMotionAsync(AppUiStyle style)
    {
        int version = ++_styleSwitchVersion;
        if (ActiveTitleBox is not null)
        {
            _currentTitleText = ActiveTitleBox.Text;
        }

        await WindowMotionHelper.PlayStyleSwitchOutAsync(RootGrid);
        if (_resultSet || version != _styleSwitchVersion)
        {
            return;
        }

        ApplyStyleChromeAndBrushes(style, animateResize: false);
        if (ActiveTitleBox is not null)
        {
            ActiveTitleBox.Text = _currentTitleText;
        }

        if (style == AppUiStyle.LiquidGlass && _lgRealized)
        {
            LgSheetBackdrop.RefreshSurface();
        }

        WindowMotionHelper.PlayStyleSwitchIn(RootGrid, style);
    }

    private void OnMonetSeedChanged(MonetSeedPreset _)
    {
        if (!_resultSet && IsMaterial3Style)
        {
            ApplyMd3Brushes();
            WindowMotionHelper.PlayThemeCrossDissolve(RootGrid);
        }
    }

    private void OnLiquidGlassRefractionChanged(bool _)
    {
        if (!_resultSet && IsLiquidGlassStyle)
        {
            ApplyLiquidGlassBrushes();
        }
    }

    private void OnEscapeAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Cancel();
    }

    private void OnTitleTextBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            Confirm();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            Cancel();
            e.Handled = true;
        }
    }

    private void OnResetDefaultClick(object sender, RoutedEventArgs e) => ResetToDefaultTitle();

    private void ResetToDefaultTitle()
    {
        _currentTitleText = _defaultTitle;
        TextBox? box = ActiveTitleBox;
        bool changed = box is not null && !string.Equals(box.Text, _defaultTitle, StringComparison.Ordinal);
        if (_winUiRealized) TitleTextBox.Text = _defaultTitle;
        if (_md3Realized) Md3TitleTextBox.Text = _defaultTitle;
        if (_lgRealized) LgTitleTextBox.Text = _defaultTitle;
        if (box is not null)
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
            if (changed && UiMotion.IsEnabled)
            {
                UiMotion.AnimateOpacity(box, 1.0, UiMotion.ResetDefaultFadeDurationMs, from: 0.45);
            }
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => Confirm();

    private void OnCancelClick(object sender, RoutedEventArgs e) => Cancel();

    private void Confirm()
    {
        string text = ActiveTitleBox?.Text ?? _currentTitleText;
        _ = CloseGracefullyAsync(text);
    }

    private void Cancel()
    {
        _ = CloseGracefullyAsync(null);
    }

    private async Task CloseGracefullyAsync(string? result)
    {
        if (_isClosingAnimated || _resultSet)
        {
            return;
        }

        _isClosingAnimated = true;
        IsHitTestVisible = false;
        try
        {
            await WindowMotionHelper.PlayWindowExitAsync(RootGrid, _activeStyle);
        }
        catch
        {
        }

        Complete(result);
        _hostWindow.Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _boundsAnimator.Dispose();
        TransparentWindowHelper.DisableDynamicGapClickThrough(_hostWindow);
        if (_lgRealized)
        {
            LgSheetBackdrop.SetActive(false);
            LgSheetBackdrop.Cleanup();
        }

        var app = (App)Application.Current;
        app.ThemeChanged -= OnAppThemeChanged;
        app.BackdropMaterialChanged -= OnBackdropMaterialChanged;
        app.UiStyleChanged -= OnUiStyleChanged;
        app.MonetSeedChanged -= OnMonetSeedChanged;
        app.LiquidGlassDesktopRefractionChanged -= OnLiquidGlassRefractionChanged;
        Complete(null);
        try
        {
            _owner.Activate();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("ChangeTitleWindow", "Failed to reactivate owner window on close.", ex);
        }
    }

    private void Complete(string? result)
    {
        if (_resultSet)
        {
            return;
        }

        _resultSet = true;
        _tcs.TrySetResult(result);
    }

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => RootGrid;

    internal void EnsureActiveChromeForCapture()
    {
        if (_winUiRealized) AppTitleBar.Opacity = 1.0;
        if (_md3Realized) Md3TopTitle.Opacity = 1.0;
        if (_lgRealized) LgTopTitle.Opacity = 1.0;
    }

    internal void SetLiquidGlassPreviewWallpaper(bool enabled)
    {
        if (_lgRealized)
        {
            LgSheetBackdrop.SetActive(true);
            LgSheetBackdrop.SetPreviewWallpaper(enabled);
            ApplyLiquidGlassBrushes();
        }
    }
#endif
}
