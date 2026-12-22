using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using RollCallApp.WinUI3.Helpers;
using Windows.System;

namespace RollCallApp.WinUI3;

public sealed partial class ChangeTitleWindow : Window
{
    private const int WindowWidthDip = 420;
    private const int WindowHeightDip = 156;

    private readonly TaskCompletionSource<string?> _tcs = new();
    private bool _resultSet;

    public ChangeTitleWindow(Window owner, string currentTitle)
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var app = (App)Application.Current;
        WindowHelper.ConfigureFixedWindow(this, WindowWidthDip, WindowHeightDip, alwaysOnTop: true, owner);
        WindowHelper.ApplyTheme(this, RootGrid, app.CurrentTheme);

        TitleTextBox.Text = currentTitle;
        RootGrid.Loaded += (_, _) =>
        {
            TitleTextBox.Focus(FocusState.Programmatic);
            TitleTextBox.SelectAll();
        };

        app.ThemeChanged += OnAppThemeChanged;
        Closed += OnWindowClosed;
    }

    public Task<string?> ShowAndWaitAsync()
    {
        Activate();
        return _tcs.Task;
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
}
