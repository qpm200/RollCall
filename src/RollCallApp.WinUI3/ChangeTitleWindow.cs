#nullable enable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RollCallApp.WinUI3.Helpers;
using RollCallCore;

namespace RollCallApp.WinUI3;

public sealed class ChangeTitleWindow : Window
{
    private readonly ChangeTitleView _view;

    public ChangeTitleWindow(Window owner, string currentTitle, string defaultTitle = AppSettings.DefaultWindowTitle)
    {
        _view = new ChangeTitleView(this, owner, currentTitle, defaultTitle);
    }

    public Task<string?> ShowAndWaitAsync() => _view.ShowAndWaitAsync();

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => _view.RootElement;

    internal void EnsureActiveChromeForCapture() => _view.EnsureActiveChromeForCapture();

    internal void SetLiquidGlassPreviewWallpaper(bool enabled) => _view.SetLiquidGlassPreviewWallpaper(enabled);
#endif
}
