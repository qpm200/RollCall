#nullable enable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RollCallCore;

namespace RollCallApp.WinUI3;

public sealed class RosterManagerWindow : Window
{
    private readonly RosterManagerView _view;

    public bool UsedExcludeAll => _view.UsedExcludeAll;
    public bool ImportedNewRoster => _view.ImportedNewRoster;

    public RosterManagerWindow(
        Window owner,
        IEnumerable<RosterEntry> entries,
        string rosterFilePath,
        bool fileExists,
        string? noticeMessage = null)
    {
        _view = new RosterManagerView(this, owner, entries, rosterFilePath, fileExists, noticeMessage);
    }

    public Task<RosterEntry[]?> ShowAndWaitAsync() => _view.ShowAndWaitAsync();

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => _view.RootElement;

    internal void EnsureActiveChromeForCapture() => _view.EnsureActiveChromeForCapture();

    internal void SetFilterForCapture(string keyword, bool onlyExcluded) => _view.SetFilterForCapture(keyword, onlyExcluded);

    internal void SetLiquidGlassPreviewWallpaper(bool enabled) => _view.SetLiquidGlassPreviewWallpaper(enabled);
#endif
}
