#nullable enable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Styling;
using RollCallCore;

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
public sealed class RollCallDialogWindow : Window
{
    private readonly RollCallDialogView _view;

    public RollCallDialogWindow(Window owner, RollCallDialogRequest request, AppUiStyle? overrideStyle = null, bool? overrideDark = null)
    {
        _view = new RollCallDialogView(this, owner, request, overrideStyle, overrideDark);
    }

    public static async Task<RollCallDialogResult> ShowStyledAsync(
        Window owner,
        FrameworkElement ownerRoot,
        RollCallDialogRequest request)
    {
        TransparentWindowHelper.PushClickThroughBlock(owner);
        try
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
        finally
        {
            TransparentWindowHelper.PopClickThroughBlock(owner);
        }
    }

    public RollCallDialogController Controller => _view.Controller;

    public Task<RollCallDialogResult> ShowAndWaitAsync() => _view.ShowAndWaitAsync();

    internal bool GetToggleChecked() => _view.GetToggleChecked();

    internal void SetDownloadProgress(double fraction01, string statusText) =>
        _view.SetDownloadProgress(fraction01, statusText);

    internal void SetDownloadingState(bool downloading, string? primaryLabel, string? closeLabel) =>
        _view.SetDownloadingState(downloading, primaryLabel, closeLabel);

    internal void ForceCloseWithOutcome(RollCallDialogOutcome outcome) =>
        _view.ForceCloseWithOutcome(outcome);

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => _view.RootElement;

    internal void SetPreviewWallpaper(bool enabled) => _view.SetPreviewWallpaper(enabled);

    internal void SnapPreviewProgress(double fraction, string statusText) =>
        _view.SnapPreviewProgress(fraction, statusText);
#endif
}
