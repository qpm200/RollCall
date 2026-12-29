using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using Windows.System;

namespace RollCallApp.WinUI3;

public sealed partial class ChangeTitleWindow : Window
{
    private static readonly SolidColorBrush s_transparentBrush = new(Colors.Transparent);

    private readonly Window _owner;
    private readonly string _defaultTitle;
    private readonly TaskCompletionSource<string?> _tcs = new();
    private AppUiStyle _activeStyle = AppUiStyle.WinUI;
    private Md3ThemeBrushes? _md3Brushes;
    private bool _resultSet;

    private bool IsMaterial3Style => _activeStyle == AppUiStyle.Material3;
    private TextBox ActiveTitleBox => IsMaterial3Style ? Md3TitleTextBox : TitleTextBox;

    public ChangeTitleWindow(Window owner, string currentTitle, string defaultTitle = AppSettings.DefaultWindowTitle)
    {
        _owner = owner;
        _defaultTitle = defaultTitle;

        InitializeComponent();
        TransparentWindowHelper.AttachEmptySpaceDrag(this, Md3TopBar);
        Md3HeaderShape.SetStaticShape(MaterialShapeKind.Cookie7Sided);
        Md3CloseBtn.Click += (_, _) => Cancel();
        Md3CancelBtn.Click += (_, _) => Cancel();
        Md3ConfirmBtn.Click += (_, _) => Confirm();
        Md3ResetDefaultBtn.Click += (_, _) => ResetToDefaultTitle();

        var app = (App)Application.Current;
        _activeStyle = app.CurrentUiStyle;
        WindowSizeDip size = UiStyleWindowMetrics.GetChangeTitleWindowSize(_activeStyle);
        WindowHelper.TryApplyBackdropForStyle(this, _activeStyle, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: false);

        WindowHelper.ConfigureOwnedChildWindow(
            this,
            owner,
            AppTitleBar,
            size.Width,
            size.Height,
            resizable: false,
            modal: true,
            tallTitleBar: false);

        WindowHelper.ApplyTheme(this, RootGrid, app.CurrentTheme);
        ApplyStyleChromeAndBrushes(_activeStyle);

        TitleTextBox.Text = currentTitle;
        Md3TitleTextBox.Text = currentTitle;
        RootGrid.Loaded += (_, _) =>
        {
            TextBox box = ActiveTitleBox;
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };

        app.ThemeChanged += OnAppThemeChanged;
        app.BackdropMaterialChanged += OnBackdropMaterialChanged;
        app.UiStyleChanged += OnUiStyleChanged;
        app.MonetSeedChanged += OnMonetSeedChanged;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_resultSet)
            {
                WindowHelper.ApplyTheme(this, RootGrid, ((App)Application.Current).CurrentTheme);
                ApplyMd3Brushes();
            }
        };
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;
    }

    public Task<string?> ShowAndWaitAsync()
    {
        AppWindow.Show();
        Activate();
        return _tcs.Task;
    }

    private void ApplyStyleChromeAndBrushes(AppUiStyle style)
    {
        _activeStyle = style;
        bool isMd3 = style == AppUiStyle.Material3;
        WinUiRootContainer.Visibility = isMd3 ? Visibility.Collapsed : Visibility.Visible;
        Md3RootContainer.Visibility = isMd3 ? Visibility.Visible : Visibility.Collapsed;

        var app = (App)Application.Current;
        WindowHelper.ApplyWindowChromeForStyle(this, style, AppTitleBar, resizable: false, minimizable: false, tallTitleBar: false);
        WindowHelper.TryApplyBackdropForStyle(this, style, app.CurrentBackdropMaterial, keepActiveWhenUnfocused: false);
        ApplyMd3Brushes();
    }

    private void ApplyMd3Brushes()
    {
        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);
        Md3ThemeBrushes brushes = app.CreateMd3Brushes(isDark);
        _md3Brushes = brushes;

        Md3RootContainer.Background = brushes.SurfaceLow;
        RootGrid.Background = IsMaterial3Style ? brushes.SurfaceLow : null;

        Md3HeaderShape.ShapeFill = brushes.TertiaryContainer;
        Md3HeaderIcon.Foreground = brushes.OnTertiaryContainer;
        Md3TopTitle.Foreground = brushes.OnSurface;
        Md3CloseBtn.ApplyColors(s_transparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3CloseIcon.Foreground = brushes.OnSurfaceVariant;

        Md3FieldLabel.Foreground = brushes.OnSurfaceVariant;
        Md3InputCard.Background = brushes.SurfaceContainer;
        Md3InputCard.BorderBrush = Md3TitleTextBox.FocusState != FocusState.Unfocused ? brushes.Primary : s_transparentBrush;
        Md3TitleTextBox.Foreground = brushes.OnSurface;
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
        if (_md3Brushes is not null)
        {
            Md3InputCard.BorderBrush = _md3Brushes.Primary;
        }
    }

    private void OnMd3TitleLostFocus(object sender, RoutedEventArgs e)
    {
        Md3InputCard.BorderBrush = s_transparentBrush;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        WindowHelper.ApplyTitleBarActivationVisual(AppTitleBar, args);
        Md3TopTitle.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.68 : 1.0;
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        WindowHelper.ApplyTheme(this, RootGrid, theme);
        ApplyMd3Brushes();
    }

    private void OnBackdropMaterialChanged(AppBackdropMaterial material)
    {
        if (!_resultSet)
        {
            WindowHelper.TryApplyBackdropForStyle(this, _activeStyle, material, keepActiveWhenUnfocused: false);
        }
    }

    private void OnUiStyleChanged(AppUiStyle style)
    {
        if (_resultSet) return;
        string current = ActiveTitleBox.Text;
        ApplyStyleChromeAndBrushes(style);
        TitleTextBox.Text = current;
        Md3TitleTextBox.Text = current;
    }

    private void OnMonetSeedChanged(MonetSeedPreset _)
    {
        if (!_resultSet) ApplyMd3Brushes();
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
        TextBox box = ActiveTitleBox;
        bool changed = !string.Equals(box.Text, _defaultTitle, StringComparison.Ordinal);
        TitleTextBox.Text = _defaultTitle;
        Md3TitleTextBox.Text = _defaultTitle;
        box.Focus(FocusState.Programmatic);
        box.SelectAll();

        if (changed && UiMotion.IsEnabled)
        {
            UiMotion.AnimateOpacity(box, 1.0, UiMotion.ResetDefaultFadeDurationMs, from: 0.45);
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => Confirm();

    private void OnCancelClick(object sender, RoutedEventArgs e) => Cancel();

    private void Confirm()
    {
        Complete(ActiveTitleBox.Text);
        Close();
    }

    private void Cancel()
    {
        Complete(null);
        Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        var app = (App)Application.Current;
        app.ThemeChanged -= OnAppThemeChanged;
        app.BackdropMaterialChanged -= OnBackdropMaterialChanged;
        app.UiStyleChanged -= OnUiStyleChanged;
        app.MonetSeedChanged -= OnMonetSeedChanged;
        Complete(null);
        try
        {
            _owner.Activate();
        }
        catch (Exception ex)
        {
            Helpers.AppLogger.Warn("ChangeTitleWindow", "Failed to reactivate owner window on close.", ex);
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
    internal Microsoft.UI.Xaml.Controls.Grid RootElement => RootGrid;

    internal void EnsureActiveChromeForCapture()
    {
        AppTitleBar.Opacity = 1.0;
        Md3TopTitle.Opacity = 1.0;
    }
#endif
}
