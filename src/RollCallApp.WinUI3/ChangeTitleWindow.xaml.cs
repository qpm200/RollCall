using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using RollCallApp.WinUI3.Helpers;
using Windows.System;

namespace RollCallApp.WinUI3;

public sealed partial class ChangeTitleWindow : Window
{
    private const int WindowWidthDip = 420;
    private const int WindowHeightDip = 248;

    private readonly Window _owner;
    private readonly string _defaultTitle;
    private readonly TaskCompletionSource<string?> _tcs = new();
    private bool _resultSet;

    public ChangeTitleWindow(Window owner, string currentTitle, string defaultTitle = "随机点名助手")
    {
        _owner = owner;
        _defaultTitle = defaultTitle;

        InitializeComponent();
        WindowHelper.TryApplySystemBackdrop(this);

        WindowHelper.ConfigureOwnedChildWindow(
            this,
            owner,
            AppTitleBar,
            WindowWidthDip,
            WindowHeightDip,
            resizable: false,
            modal: true,
            tallTitleBar: false);

        var app = (App)Application.Current;
        WindowHelper.ApplyTheme(this, RootGrid, app.CurrentTheme);

        TitleTextBox.Text = currentTitle;
        RootGrid.Loaded += (_, _) =>
        {
            TitleTextBox.Focus(FocusState.Programmatic);
            TitleTextBox.SelectAll();
        };

        app.ThemeChanged += OnAppThemeChanged;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (!_resultSet)
            {
                WindowHelper.ApplyTheme(this, RootGrid, ((App)Application.Current).CurrentTheme);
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

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        WindowHelper.ApplyTitleBarActivationVisual(AppTitleBar, args);
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        WindowHelper.ApplyTheme(this, RootGrid, theme);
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

    private void OnResetDefaultClick(object sender, RoutedEventArgs e)
    {
        TitleTextBox.Text = _defaultTitle;
        TitleTextBox.Focus(FocusState.Programmatic);
        TitleTextBox.SelectAll();
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => Confirm();

    private void OnCancelClick(object sender, RoutedEventArgs e) => Cancel();

    private void Confirm()
    {
        Complete(TitleTextBox.Text);
        Close();
    }

    private void Cancel()
    {
        Complete(null);
        Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        ((App)Application.Current).ThemeChanged -= OnAppThemeChanged;
        Complete(null);
        try
        {
            _owner.Activate();
        }
        catch
        {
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

    internal Microsoft.UI.Xaml.Controls.Grid RootElement => RootGrid;

    internal void EnsureActiveChromeForCapture() => AppTitleBar.Opacity = 1.0;
}
