#nullable enable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.ViewModels;
using RollCallCore;

namespace RollCallApp.WinUI3;

public sealed class MainWindow : Window
{
    internal const string EmptyPoolDisplayText = RollCallSessionController.EmptyPoolDisplayText;

    private readonly MainView _view;

    internal MainWindow(
        IRollCallService rollService,
        IRosterStore rosterStore,
        IWeightStateStore? weightStore = null,
        string? initialRosterPath = null,
        AppSettings? initialSettings = null)
    {
        _view = new MainView(this, rollService, rosterStore, weightStore, initialRosterPath, initialSettings);
    }

    internal void WakeFromAnotherInstance() => _view.WakeFromAnotherInstance();

#if INCLUDE_CI_TOOLS
    internal Grid RootElement => _view.RootElement;

    internal void PauseEdgeAutoHide() => _view.PauseEdgeAutoHide();

    internal void EnsureActiveChromeForCapture() => _view.EnsureActiveChromeForCapture();

    internal void SetPreviewState(
        string displayName,
        bool isRolling,
        int activeCount,
        int totalCount,
        bool showEmptyState = false) =>
        _view.SetPreviewState(displayName, isRolling, activeCount, totalCount, showEmptyState);

    internal void SetDropOverlayPreviewForCapture(bool visible) => _view.SetDropOverlayPreviewForCapture(visible);

    internal void HideMd3PreviewMenuOverlay() => _view.HideMd3PreviewMenuOverlay();

    internal void SetMd3PreviewCascadingMenu(string openSubmenuKey = "monet") => _view.SetMd3PreviewCascadingMenu(openSubmenuKey);

    internal void SetMd3PreviewCompact(string displayName, bool showEmptyState = false) => _view.SetMd3PreviewCompact(displayName, showEmptyState);

    internal void SetMd3PreviewDialSpinning(string sampleWinner) => _view.SetMd3PreviewDialSpinning(sampleWinner);

    internal void SetMd3PreviewDialLocked(string sampleWinner) => _view.SetMd3PreviewDialLocked(sampleWinner);

    internal void SetLiquidGlassPreviewFloating(string displayName, bool isDark) => _view.SetLiquidGlassPreviewFloating(displayName, isDark);

    internal void SetLiquidGlassPreviewDynamicIsland(string displayName, bool isDark) => _view.SetLiquidGlassPreviewDynamicIsland(displayName, isDark);

    internal void SetLiquidGlassPreviewSpotlightRolling(string centerName, bool isDark) => _view.SetLiquidGlassPreviewSpotlightRolling(centerName, isDark);

    internal void SetLiquidGlassPreviewCascadingMenu(string openSubmenuKey = "style") => _view.SetLiquidGlassPreviewCascadingMenu(openSubmenuKey);

    internal void ClearLiquidGlassPreviewWallpaper() => _view.ClearLiquidGlassPreviewWallpaper();

    internal bool IsLiquidGlassGpuShaderActive => _view.IsLiquidGlassGpuShaderActive;
#endif
}
