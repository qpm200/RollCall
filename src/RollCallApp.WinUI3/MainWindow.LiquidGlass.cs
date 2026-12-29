#nullable enable
using Microsoft.UI.Xaml;
using RollCallApp.WinUI3.Controls.LiquidGlass;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using RollCallApp.WinUI3.ViewModels;
using Windows.Graphics;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
{
    private bool _isLiquidGlassExpanded;
    private bool _isLiquidGlassMenuExpanded;

    internal bool IsLiquidGlassStyle => _activeUiStyle == AppUiStyle.LiquidGlass;

    private void InitializeLiquidGlassView()
    {
        LiquidGlassRootContainer.AttachHost(this, CreateMenuBindings());
        LiquidGlassRootContainer.PrimaryClicked += ToggleRolling;
        LiquidGlassRootContainer.StrikeClicked += () => OnTempExcludeClick(LiquidGlassRootContainer, new RoutedEventArgs());
        LiquidGlassRootContainer.ResetClicked += () => OnTempResetClick(LiquidGlassRootContainer, new RoutedEventArgs());
        LiquidGlassRootContainer.AutoExcludeClicked += () => SetAutoExcludeMode(!_session.DrawAndExcludeMode);
        LiquidGlassRootContainer.PinClicked += ToggleAlwaysOnTop;
        LiquidGlassRootContainer.MinimizeClicked += () => WindowHelper.MinimizeWindow(this);
        LiquidGlassRootContainer.CloseClicked += Close;
        LiquidGlassRootContainer.HeroTapped += OnLiquidGlassHeroTapped;
        LiquidGlassRootContainer.RevealSettled += OnLiquidGlassRevealSettled;
        LiquidGlassRootContainer.MenuOpenChanged += OnLiquidGlassMenuOpenChanged;
    }

    private void CleanupLiquidGlassView()
    {
        TransparentWindowHelper.DisableDynamicGapClickThrough(this);
        LiquidGlassRootContainer.Cleanup();
    }

    private void OnAppLiquidGlassDesktopRefractionChanged(bool enabled)
    {
        if (_isClosed)
        {
            return;
        }

        ApplyLiquidGlassThemeAndState();
    }

    private void ApplyLiquidGlassThemeAndState()
    {
        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);
        LiquidGlassRootContainer.ApplyTheme(isDark, app.CurrentLiquidGlassDesktopRefraction);
        LiquidGlassRootContainer.SetTitle(Title);
        LiquidGlassRootContainer.SetTopBarState(_session.DrawAndExcludeMode, _alwaysOnTop, _availableUpdate is not null);
    }

    private void SyncLiquidGlassUiState(RollCallUiState state, bool syncDisplay)
    {
        LiquidGlassRootContainer.SyncUiState(state, syncDisplay && !_isLiquidGlassExpanded);
    }

    private void SyncLiquidGlassTitle(string title)
    {
        LiquidGlassRootContainer.SetTitle(title);
    }

    private void SyncLiquidGlassTopBar()
    {
        LiquidGlassRootContainer.SetTopBarState(_session.DrawAndExcludeMode, _alwaysOnTop, _availableUpdate is not null);
    }

    private void OnLiquidGlassHeroTapped()
    {
        if (_isClosed || _isSecondaryWindowOpen || !IsLiquidGlassStyle || _isLiquidGlassExpanded)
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

        bool canRevealWithSpotlight(string _) => ShouldUseReelAnimation && _isLiquidGlassExpanded;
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
                LiquidGlassRootContainer.BeginSpotlightBraking(outcome.DisplayText);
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
        _edgeAutoHide.Pause();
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

    private void CollapseLiquidGlassIsland(bool animate)
    {
        _isLiquidGlassExpanded = false;
        bool isEmpty = _session.ActiveNameCount == 0 && _session.CurrentDisplayName == EmptyPoolDisplayText;
        LiquidGlassRootContainer.ResetSpotlightToIdle(_session.CurrentDisplayName, isEmpty);

        WindowSizeDip compact = UiStyleWindowMetrics.MainLiquidGlassCompact;
        _boundsAnimator?.AnimateToDipSize(
            compact.Width,
            compact.Height,
            animate: animate,
            returnToSavedCompactAnchor: true,
            onCompleted: () =>
            {
                if (!_isClosed && !_isSecondaryWindowOpen && !_isLiquidGlassExpanded && !_isLiquidGlassMenuExpanded)
                {
                    _edgeAutoHide.Resume();
                    LiquidGlassRootContainer.RefreshBackdrop();
                }
            });

        if (!animate && !_isClosed && !_isSecondaryWindowOpen && !_isLiquidGlassMenuExpanded)
        {
            _edgeAutoHide.Resume();
        }
    }

    private void OnLiquidGlassMenuOpenChanged(bool open)
    {
        if (_isClosed || !IsLiquidGlassStyle)
        {
            return;
        }

        _isLiquidGlassMenuExpanded = open;
        double scale = WindowHelper.GetScaleFactor(this);

        if (open)
        {
            _edgeAutoHide.Pause();
            WindowSizeDip menuSize = UiStyleWindowMetrics.MainLiquidGlassMenuOpen;
            int wPx = Math.Max(1, (int)Math.Round(menuSize.Width * scale));
            int hPx = Math.Max(1, (int)Math.Round(menuSize.Height * scale));
            // Keep top-left position anchored so the floating pills NEVER jump when [⋮] menu opens downward!
            AppWindow.Resize(new SizeInt32(wPx, hPx));
            LiquidGlassRootContainer.RefreshBackdrop();
        }
        else
        {
            WindowSizeDip target = _isLiquidGlassExpanded
                ? UiStyleWindowMetrics.MainLiquidGlassExpanded
                : UiStyleWindowMetrics.MainLiquidGlassCompact;
            int wPx = Math.Max(1, (int)Math.Round(target.Width * scale));
            int hPx = Math.Max(1, (int)Math.Round(target.Height * scale));
            AppWindow.Resize(new SizeInt32(wPx, hPx));

            if (!_isSecondaryWindowOpen && !_isLiquidGlassExpanded)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void CancelLiquidGlassStrikeoutVisuals()
    {
        LiquidGlassRootContainer.SetStrikeoutVisual(textOpacity: 1.0, lineProgress: 0.0);
    }

    private async Task RunLiquidGlassStrikeoutAnimationAsync(string nextDisplay)
    {
        CancelTempStrikeoutAnimation();
        var cts = new CancellationTokenSource();
        _strikeoutCts = cts;
        CancellationToken ct = cts.Token;

        try
        {
            if (!UiMotion.IsEnabled)
            {
                _session.CommitTempStrikeoutDisplay(nextDisplay);
                ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
                return;
            }

            // Stage 1: dim name & draw Apple crimson strike line smoothly
            for (int step = 1; step <= 10; step++)
            {
                double t = step / 10.0;
                LiquidGlassRootContainer.SetStrikeoutVisual(1.0 - 0.52 * t, t);
                await Task.Delay(22, ct);
            }

            await Task.Delay(170, ct);

            // Stage 2: fade out cleanly
            for (int step = 1; step <= 7; step++)
            {
                double t = step / 7.0;
                LiquidGlassRootContainer.SetStrikeoutVisual(0.48 * (1.0 - t), 1.0 - t);
                await Task.Delay(22, ct);
            }

            if (ct.IsCancellationRequested || _isClosed)
            {
                return;
            }

            _session.CommitTempStrikeoutDisplay(nextDisplay);
            ShowStaticDisplay(nextDisplay, isEmptyState: nextDisplay == EmptyPoolDisplayText);

            // Stage 3: crisp fade-in of next display
            for (int step = 1; step <= 6; step++)
            {
                LiquidGlassRootContainer.SetStrikeoutVisual(step / 6.0, 0.0);
                await Task.Delay(22, ct);
            }

            LiquidGlassRootContainer.SetStrikeoutVisual(1.0, 0.0);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Interlocked.CompareExchange(ref _strikeoutCts, null, cts);
            cts.Dispose();
        }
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
        LiquidGlassRootContainer.SetPreviewWallpaper(false);
    }

    internal bool IsLiquidGlassGpuShaderActive => LiquidGlassRootContainer.IsGpuShaderActive;
#endif
}
