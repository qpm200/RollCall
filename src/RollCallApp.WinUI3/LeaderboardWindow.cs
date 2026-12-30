#nullable enable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RollCallApp.WinUI3.Models;
using RollCallCore;

namespace RollCallApp.WinUI3;

public sealed class LeaderboardWindow : Window
{
    private readonly LeaderboardView _view;

    public LeaderboardWindow(
        Window owner,
        IEnumerable<LeaderboardItem> items,
        int totalDraws,
        Func<(LeaderboardItem[] Items, int TotalDraws)>? onResetRequested = null)
    {
        _view = new LeaderboardView(this, owner, items, totalDraws, onResetRequested);
    }

    public Task ShowAndWaitAsync() => _view.ShowAndWaitAsync();

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => _view.RootElement;

    internal void EnsureActiveChromeForCapture() => _view.EnsureActiveChromeForCapture();

    internal void SetLiquidGlassPreviewWallpaper(bool enabled) => _view.SetLiquidGlassPreviewWallpaper(enabled);
#endif
}
