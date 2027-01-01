#nullable enable
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RollCallApp.WinUI3.Controls.LiquidGlass;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using RollCallApp.WinUI3.ViewModels;
using Windows.Graphics;

namespace RollCallApp.WinUI3;

public sealed partial class MainView : UserControl
{
    private bool _lgRealized;
    private bool _isLiquidGlassExpanded;
    private bool _isLiquidGlassMenuExpanded;
    private bool _lgExpandPausedEdgeHide;
    private bool _lgMenuPausedEdgeHide;
    private PointInt32? _lgPreMenuPos;

    internal bool IsLiquidGlassStyle => _activeUiStyle == AppUiStyle.LiquidGlass;

    private void EnsureLiquidGlassSubtreeRealized()
    {
        if (_lgRealized)
        {
            return;
        }

        FindName(nameof(LiquidGlassRootContainer));
        _lgRealized = true;

        LiquidGlassRootContainer.AttachHost(_hostWindow, CreateMenuBindings());
        LiquidGlassRootContainer.PrimaryClicked += ToggleRolling;
        LiquidGlassRootContainer.StrikeClicked += () => OnTempExcludeClick(LiquidGlassRootContainer, new RoutedEventArgs());
        LiquidGlassRootContainer.ResetClicked += () => OnTempResetClick(LiquidGlassRootContainer, new RoutedEventArgs());
        LiquidGlassRootContainer.AutoExcludeClicked += () => SetAutoExcludeMode(!_session.DrawAndExcludeMode);
        LiquidGlassRootContainer.PinClicked += ToggleAlwaysOnTop;
        LiquidGlassRootContainer.MinimizeClicked += () => WindowHelper.MinimizeWindow(_hostWindow);
        LiquidGlassRootContainer.CloseClicked += () => _hostWindow.Close();
        LiquidGlassRootContainer.HeroTapped += OnLiquidGlassHeroTapped;
        LiquidGlassRootContainer.RevealSettled += OnLiquidGlassRevealSettled;
        LiquidGlassRootContainer.MenuOpenChanged += OnLiquidGlassMenuOpenChanged;
        LiquidGlassRootContainer.DynamicIslandInteractionRequested += OnLiquidGlassDynamicIslandInteractionRequested;

        ApplyLiquidGlassThemeAndState();
        if (!string.IsNullOrWhiteSpace(_lastStatusNoticeTip))
        {
            LiquidGlassRootContainer.SetStatusTooltip(_lastStatusNoticeTip);
        }
    }

    private void CleanupLiquidGlassView()
    {
        TransparentWindowHelper.DisableDynamicGapClickThrough(_hostWindow);
        if (_lgRealized)
        {
            LiquidGlassRootContainer.DynamicIslandInteractionRequested -= OnLiquidGlassDynamicIslandInteractionRequested;
            LiquidGlassRootContainer.Cleanup();
        }
    }

    private void SyncLiquidGlassIdleState()
    {
        if (!_lgRealized)
        {
            return;
        }

        LiquidGlassRootContainer.SetActive(IsLiquidGlassStyle && !_isClosed && !_isWindowMinimized);
    }

    private void SetLiquidGlassModalBlocked(bool blocked)
    {
        if (_lgRealized)
        {
            LiquidGlassRootContainer.SetModalBlocked(blocked);
        }
    }

    private void SyncLiquidGlassStatusTooltip(string? noticeTip)
    {
        _lastStatusNoticeTip = noticeTip;
        if (_lgRealized)
        {
            LiquidGlassRootContainer.SetStatusTooltip(noticeTip);
        }
    }

    private void OnEdgeDynamicIslandDockedChanged(bool docked)
    {
        if (_isClosed || !IsLiquidGlassStyle || !_lgRealized)
        {
            return;
        }

        LiquidGlassRootContainer.SetDynamicIslandDocked(docked, animate: UiMotion.IsEnabled);
        if (!docked)
        {
            LiquidGlassRootContainer.RefreshBackdrop();
        }
    }

    private void OnEdgeRestoredFromEdge()
    {
        if (_isClosed || !IsLiquidGlassStyle || !_lgRealized)
        {
            return;
        }

        LiquidGlassRootContainer.RefreshBackdrop();
    }

    private void OnLiquidGlassDynamicIslandInteractionRequested()
    {
        if (!_isClosed)
        {
            _edgeAutoHide.ForceShowFromEdge();
        }
    }

    private void OnAppLiquidGlassDesktopRefractionChanged(bool enabled)
    {
        if (_isClosed || !IsLiquidGlassStyle || !_lgRealized)
        {
            return;
        }

        ApplyLiquidGlassThemeAndState();
    }

    private void ApplyLiquidGlassThemeAndState()
    {
        if (!_lgRealized)
        {
            return;
        }

        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);
        LiquidGlassRootContainer.ApplyTheme(isDark, app.CurrentLiquidGlassDesktopRefraction);
        LiquidGlassRootContainer.SetTitle(_hostWindow.Title);
        LiquidGlassRootContainer.SetTopBarState(_session.DrawAndExcludeMode, _alwaysOnTop, _availableUpdate is not null);
    }

    private void SyncLiquidGlassUiState(RollCallUiState state, bool syncDisplay)
    {
        if (!_lgRealized)
        {
            return;
        }

        LiquidGlassRootContainer.SyncUiState(state, syncDisplay && !_isLiquidGlassExpanded);
    }

    private void SyncLiquidGlassTitle(string title)
    {
        if (_lgRealized)
        {
            LiquidGlassRootContainer.SetTitle(title);
        }
    }

    private void SyncLiquidGlassTopBar()
    {
        if (_lgRealized)
        {
            LiquidGlassRootContainer.SetTopBarState(_session.DrawAndExcludeMode, _alwaysOnTop, _availableUpdate is not null);
        }
    }

    private void OnLiquidGlassHeroTapped()
    {
        if (_isClosed || _isSecondaryWindowOpen || !IsLiquidGlassStyle || _isLiquidGlassExpanded || !_lgRealized)
        {
            return;
        }

        switch (_session.RegisterNameCardTap(DateTime.UtcNow))
        {
            case CardTapOutcomeKind.RollBackDeveloper:
                StopDeveloperHoldTimer();
                (bool isEmpty, string targetText) = _session.BeginDeveloperRollBack();
                _session.SetStaticDisplayState(targetText);
                ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
                if (isEmpty)
                {
                    LiquidGlassRootContainer.SetStaticDisplay(EmptyPoolDisplayText, isEmptyPool: true);
                }
                break;

            case CardTapOutcomeKind.TriggerDeveloperEgg:
                CancelTempStrikeoutAnimation();
                StopDeveloperHoldTimer();
                _session.BeginDeveloperEgg(animated: false);
                ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
                StartDeveloperHoldTimer();
                break;
        }
    }

    private void ToggleRollingForLiquidGlass()
    {
        CancelTempStrikeoutAnimation();

        if (_edgeAutoHide.IsHiddenAtEdge)
        {
            _edgeAutoHide.ForceShowFromEdge(animate: false);
        }

        // Allow Space (or clicking primary button) during spotlight braking/holding to fast-forward settle.
        if (_session.CanFastForwardReveal &&
            _lgRealized &&
            LiquidGlassRootContainer.SpotlightPhase is LiquidGlassSpotlightPhase.Braking or LiquidGlassSpotlightPhase.Holding)
        {
            LiquidGlassRootContainer.FastForwardSpotlight();
            return;
        }

        bool canRevealWithSpotlight(string _) => ShouldUseReelAnimation && _isLiquidGlassExpanded && _lgRealized;
        RollToggleOutcome outcome = _session.ToggleRolling(canRevealWithSpotlight, stageWinnerForDial: false);
        if (outcome.ClearedDeveloperShow)
        {
            StopDeveloperHoldTimer();
        }

        switch (outcome.Kind)
        {
            case RollToggleOutcomeKind.IgnoredBusy:
                return;

            case RollToggleOutcomeKind.EmptyRosterAlert:
                _ = ShowEmptyRosterAlertAsync();
                return;

            case RollToggleOutcomeKind.RoundExhausted:
                ApplyUiState(outcome.UiState, syncDisplay: true);
                return;

            case RollToggleOutcomeKind.StartRolling:
                if (ShouldUseReelAnimation)
                {
                    ExpandAndStartLiquidGlassSpotlight(outcome.UiState);
                }
                else
                {
                    ApplyUiState(outcome.UiState, syncDisplay: false);
                }

                return;

            case RollToggleOutcomeKind.StopWithReveal:
                if (_lgRealized)
                {
                    LiquidGlassRootContainer.BeginSpotlightBraking(outcome.DisplayText);
                }

                ApplyUiState(outcome.UiState, syncDisplay: false);
                return;

            case RollToggleOutcomeKind.StopImmediate:
                if (_isLiquidGlassExpanded)
                {
                    CollapseLiquidGlassIsland(animate: false);
                }

                ApplyUiState(outcome.UiState, syncDisplay: true);
                return;
        }
    }

    private void ExpandAndStartLiquidGlassSpotlight(RollCallUiState rollingState)
    {
        EnsureLiquidGlassSubtreeRealized();
        if (_edgeAutoHide.IsHiddenAtEdge)
        {
            _edgeAutoHide.ForceShowFromEdge(animate: false);
        }

        if (!_lgExpandPausedEdgeHide)
        {
            _lgExpandPausedEdgeHide = true;
            _edgeAutoHide.Pause();
        }

        if (_isLiquidGlassMenuExpanded)
        {
            LiquidGlassRootContainer.CloseMenu(animate: false);
        }

        if (!_isLiquidGlassExpanded)
        {
            _boundsAnimator?.CaptureCompactAnchor();
            _isLiquidGlassExpanded = true;
        }

        string[] pool = _session.GetActivePoolNames();
        LiquidGlassRootContainer.StartSpotlightRolling(pool);

        WindowSizeDip expanded = UiStyleWindowMetrics.MainLiquidGlassExpanded;
        _boundsAnimator?.AnimateToDipSize(expanded.Width, expanded.Height, animate: true);
        ApplyUiState(rollingState, syncDisplay: false);
    }

    private void OnLiquidGlassRevealSettled()
    {
        if (_isClosed || !IsLiquidGlassStyle)
        {
            return;
        }

        CollapseLiquidGlassIsland(animate: true);
        RollCallUiState ui = _session.CompleteReveal();
        ApplyUiState(ui, syncDisplay: true);
    }

    private void ReleaseLiquidGlassExpandEdgePause()
    {
        if (_lgExpandPausedEdgeHide)
        {
            _lgExpandPausedEdgeHide = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void ReleaseLiquidGlassMenuEdgePause()
    {
        if (_lgMenuPausedEdgeHide)
        {
            _lgMenuPausedEdgeHide = false;
            if (!_isClosed)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void CollapseLiquidGlassIsland(bool animate)
    {
        _isLiquidGlassExpanded = false;
        if (_lgRealized)
        {
            bool isEmpty = _session.ActiveNameCount == 0 && _session.CurrentDisplayName == EmptyPoolDisplayText;
            LiquidGlassRootContainer.ResetSpotlightToIdle(_session.CurrentDisplayName, isEmpty);
        }

        WindowSizeDip compact = UiStyleWindowMetrics.MainLiquidGlassCompact;
        _boundsAnimator?.AnimateToDipSize(
            compact.Width,
            compact.Height,
            animate: animate,
            returnToSavedCompactAnchor: true,
            onCompleted: () =>
            {
                ReleaseLiquidGlassExpandEdgePause();
                if (!_isClosed && _lgRealized)
                {
                    LiquidGlassRootContainer.RefreshBackdrop();
                }
            });

        if (!animate)
        {
            ReleaseLiquidGlassExpandEdgePause();
        }
    }

    private void OnLiquidGlassMenuOpenChanged(bool open)
    {
        if (_isClosed || !_lgRealized)
        {
            ReleaseLiquidGlassMenuEdgePause();
            return;
        }

        if (!IsLiquidGlassStyle)
        {
            _isLiquidGlassMenuExpanded = false;
            _lgPreMenuPos = null;
            ReleaseLiquidGlassMenuEdgePause();
            return;
        }

        _isLiquidGlassMenuExpanded = open;
        double scale = WindowHelper.GetScaleFactor(_hostWindow);

        if (open)
        {
            if (!_lgMenuPausedEdgeHide)
            {
                _lgMenuPausedEdgeHide = true;
                _edgeAutoHide.Pause();
            }

            PointInt32 currentPos = _hostWindow.AppWindow.Position;
            _lgPreMenuPos = currentPos;

            WindowSizeDip menuSize = UiStyleWindowMetrics.MainLiquidGlassMenuOpen;
            int wPx = Math.Max(1, (int)Math.Round(menuSize.Width * scale));
            int hPx = Math.Max(1, (int)Math.Round(menuSize.Height * scale));

            int targetX = currentPos.X;
            int targetY = currentPos.Y;
            DisplayArea? display = DisplayArea.GetFromWindowId(_hostWindow.AppWindow.Id, DisplayAreaFallback.Primary);
            if (display is not null)
            {
                RectInt32 wa = display.WorkArea;
                if (targetX + wPx > wa.X + wa.Width)
                {
                    targetX = Math.Max(wa.X, wa.X + wa.Width - wPx);
                }

                if (targetY + hPx > wa.Y + wa.Height)
                {
                    targetY = Math.Max(wa.Y, wa.Y + wa.Height - hPx);
                }

                if (targetX < wa.X) targetX = wa.X;
                if (targetY < wa.Y) targetY = wa.Y;
            }

            if (targetX != currentPos.X || targetY != currentPos.Y)
            {
                _hostWindow.AppWindow.MoveAndResize(new RectInt32(targetX, targetY, wPx, hPx));
            }
            else
            {
                _hostWindow.AppWindow.Resize(new SizeInt32(wPx, hPx));
            }

            RootGrid.Focus(FocusState.Programmatic);
            LiquidGlassRootContainer.RefreshBackdrop();
        }
        else
        {
            WindowSizeDip target = _isLiquidGlassExpanded
                ? UiStyleWindowMetrics.MainLiquidGlassExpanded
                : UiStyleWindowMetrics.MainLiquidGlassCompact;
            int wPx = Math.Max(1, (int)Math.Round(target.Width * scale));
            int hPx = Math.Max(1, (int)Math.Round(target.Height * scale));

            if (_lgPreMenuPos is PointInt32 savedPos &&
                (savedPos.X != _hostWindow.AppWindow.Position.X || savedPos.Y != _hostWindow.AppWindow.Position.Y))
            {
                _hostWindow.AppWindow.MoveAndResize(new RectInt32(savedPos.X, savedPos.Y, wPx, hPx));
            }
            else
            {
                _hostWindow.AppWindow.Resize(new SizeInt32(wPx, hPx));
            }

            _lgPreMenuPos = null;
            ReleaseLiquidGlassMenuEdgePause();
            LiquidGlassRootContainer.RefreshBackdrop();
        }
    }

    private void CancelLiquidGlassStrikeoutVisuals()
    {
        if (_lgRealized)
        {
            LiquidGlassRootContainer.CancelStrikeoutTransition();
        }
    }

    private Task RunLiquidGlassStrikeoutAnimationAsync(string nextDisplay)
    {
        CancelTempStrikeoutAnimation();
        if (!_lgRealized || !UiMotion.IsEnabled)
        {
            _session.CommitTempStrikeoutDisplay(nextDisplay);
            ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
            return Task.CompletedTask;
        }

        // Smooth 60-120fps CompositionTarget.Rendering choreography inside LiquidGlassFloatingMainPresenter.
        bool nextIsEmpty = nextDisplay == EmptyPoolDisplayText;
        LiquidGlassRootContainer.PlayStrikeoutTransition(nextDisplay, nextIsEmpty, () =>
        {
            if (!_isClosed)
            {
                _session.CommitTempStrikeoutDisplay(nextDisplay);
            }
        });
        return Task.CompletedTask;
    }

#if INCLUDE_CI_TOOLS
    internal void SetLiquidGlassPreviewFloating(string displayName, bool isDark)
    {
        ApplyActiveUiStyle(AppUiStyle.LiquidGlass, animate: false);
        _isLiquidGlassExpanded = false;
        _isLiquidGlassMenuExpanded = false;
        LiquidGlassRootContainer.SetPreviewWallpaper(true);
        LiquidGlassRootContainer.SnapPreviewIdle(displayName, isDark, autoExclude: false, pinned: true);

        WindowSizeDip compact = UiStyleWindowMetrics.MainLiquidGlassCompact;
        _boundsAnimator?.AnimateToDipSize(compact.Width, compact.Height, animate: false);
    }

    internal void SetLiquidGlassPreviewDynamicIsland(string displayName, bool isDark)
    {
        ApplyActiveUiStyle(AppUiStyle.LiquidGlass, animate: false);
        _isLiquidGlassExpanded = false;
        _isLiquidGlassMenuExpanded = false;
        LiquidGlassRootContainer.SetPreviewWallpaper(true);
        LiquidGlassRootContainer.SnapPreviewDynamicIsland(displayName, isDark);

        WindowSizeDip compact = UiStyleWindowMetrics.MainLiquidGlassCompact;
        _boundsAnimator?.AnimateToDipSize(compact.Width, compact.Height, animate: false);
    }

    internal void SetLiquidGlassPreviewSpotlightRolling(string centerName, bool isDark)
    {
        ApplyActiveUiStyle(AppUiStyle.LiquidGlass, animate: false);
        _isLiquidGlassExpanded = true;
        _isLiquidGlassMenuExpanded = false;
        LiquidGlassRootContainer.SetPreviewWallpaper(true);
        LiquidGlassRootContainer.SnapPreviewSpotlightRolling(_session.GetActivePoolNames(), centerName, isDark);

        WindowSizeDip expanded = UiStyleWindowMetrics.MainLiquidGlassExpanded;
        _boundsAnimator?.AnimateToDipSize(expanded.Width, expanded.Height, animate: false);
    }

    internal void SetLiquidGlassPreviewCascadingMenu(string openSubmenuKey = "style")
    {
        ApplyActiveUiStyle(AppUiStyle.LiquidGlass, animate: false);
        _isLiquidGlassExpanded = false;
        _isLiquidGlassMenuExpanded = true;
        LiquidGlassRootContainer.SetPreviewWallpaper(true);
        LiquidGlassRootContainer.SnapPreviewCascadingMenu(openSubmenuKey);

        WindowSizeDip menuOpen = UiStyleWindowMetrics.MainLiquidGlassMenuOpen;
        _boundsAnimator?.AnimateToDipSize(menuOpen.Width, menuOpen.Height, animate: false);
    }

    internal void ClearLiquidGlassPreviewWallpaper()
    {
        if (_lgRealized)
        {
            LiquidGlassRootContainer.SetPreviewWallpaper(false);
        }
    }

    internal bool IsLiquidGlassGpuShaderActive => _lgRealized && LiquidGlassRootContainer.IsGpuShaderActive;
#endif
}
