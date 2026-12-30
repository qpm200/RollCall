#nullable enable
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Controls.Material3;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using RollCallApp.WinUI3.ViewModels;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
{
    private static readonly SolidColorBrush s_md3TransparentBrush = new(Colors.Transparent);

    private WindowBoundsAnimator? _boundsAnimator;
    private AppUiStyle _activeUiStyle = AppUiStyle.WinUI;
    private Md3ThemeBrushes? _md3Brushes;
    private Md3ExpressiveMenu? _md3Menu;
#if INCLUDE_CI_TOOLS
    private FrameworkElement? _md3PreviewMenuOverlay;
#endif
    private bool _md3Realized;
    private bool _md3DialRealized;
    private bool _styleMorphPulseRealized;
    private int _styleSwitchVersion;
    private bool _isMd3DialExpanded;
    private int _md3IdleBadgeIndex;

    internal bool IsMaterial3Style => _activeUiStyle == AppUiStyle.Material3;

    internal Md3ThemeBrushes? CurrentMd3Brushes => _md3Brushes;

    private void EnsureMd3SubtreeRealized()
    {
        if (_md3Realized)
        {
            return;
        }

        IsMd3Loaded = true;
        Bindings?.Initialize();
        Bindings?.Update();
        _md3Realized = true;

        TransparentWindowHelper.AttachEmptySpaceDrag(this, Md3TopBar);

        Md3IdleShapeHost.SetStaticShape(MaterialShapes.InteractiveBadgeCycle[0]);
        Md3IdleShapeHost.AmbientSpinRadPerSec = 0.22;
        Md3EmptyShapeHost.SetStaticShape(MaterialShapeKind.Cookie7Sided);

        Md3AutoExcludeBtn.Click += (_, _) => SetAutoExcludeMode(!_session.DrawAndExcludeMode);
        Md3PinBtn.Click += (_, _) => ToggleAlwaysOnTop();
        Md3MoreBtn.Click += (_, _) => ShowMd3ExpressiveMenu(Md3MoreBtn);
        Md3MinBtn.Click += (_, _) => WindowHelper.MinimizeWindow(this);
        Md3CloseBtn.Click += (_, _) => Close();
        Md3RootContainer.RightTapped += (_, args) =>
        {
            if (IsMaterial3Style)
            {
                ShowMd3ExpressiveMenu(Md3MoreBtn);
                args.Handled = true;
            }
        };

        Md3ActionRow.PrimaryClick += (_, _) => ToggleRolling();
        Md3ActionRow.StrikeClick += (_, _) => OnTempExcludeClick(Md3ActionRow, new RoutedEventArgs());
        Md3ActionRow.ResetClick += (_, _) => OnTempResetClick(Md3ActionRow, new RoutedEventArgs());

        SyncMd3Title(Title);
        SyncMd3UpdateBadge(_availableUpdate is not null, _availableUpdate?.TagName);
        if (!string.IsNullOrWhiteSpace(_lastStatusNoticeTip))
        {
            SyncMd3StatusTooltip(_lastStatusNoticeTip);
        }

        ApplyMd3ThemeBrushes();
    }

    private void EnsureMd3DialRealized()
    {
        EnsureMd3SubtreeRealized();
        if (_md3DialRealized)
        {
            return;
        }

        IsMd3DialLoaded = true;
        Bindings?.Initialize();
        Bindings?.Update();
        _md3DialRealized = true;
        Md3DialPresenter.PhaseChanged += OnMd3DialPhaseChanged;
        Md3DialPresenter.ReadyToCollapse += OnMd3DialReadyToCollapse;
        if (_md3Brushes is not null)
        {
            Md3DialPresenter.ApplyTheme(_md3Brushes);
        }
    }

    private void SyncMd3IdleAnimationState()
    {
        if (!_md3Realized)
        {
            return;
        }

        bool shouldAnimate = IsMaterial3Style && !_isClosed && !_isWindowMinimized;
        Md3IdleShapeHost.SetAnimationActive(shouldAnimate && !_isMd3DialExpanded);
        Md3StatusWave.SetAnimationActive(shouldAnimate);
    }

    private void SyncMd3StatusTooltip(string? noticeTip)
    {
        _lastStatusNoticeTip = noticeTip;
        if (!_md3Realized)
        {
            return;
        }

        ToolTipService.SetToolTip(Md3TopBar, noticeTip);
        ToolTipService.SetToolTip(Md3StageCard, noticeTip);
    }

    private void ShowMd3ExpressiveMenu(FrameworkElement anchor)
    {
        if (_isClosed || _md3Brushes is null)
        {
            return;
        }

        _md3Menu ??= new Md3ExpressiveMenu(CreateMenuBindings());
        _md3Menu.ShowAt(anchor, _md3Brushes, this);
    }

    private void CleanupMaterial3View()
    {
        if (_md3DialRealized)
        {
            Md3DialPresenter.PhaseChanged -= OnMd3DialPhaseChanged;
            Md3DialPresenter.ReadyToCollapse -= OnMd3DialReadyToCollapse;
            Md3DialPresenter.ResetToCompact();
        }

        if (_md3Realized)
        {
            Md3IdleShapeHost.SetAnimationActive(false);
            Md3StatusWave.SetAnimationActive(false);
        }

        _md3Menu?.Dispose();
        _md3Menu = null;
    }

    private void OnMd3IdleBadgeTapped(object sender, TappedRoutedEventArgs e)
    {
        if (!_md3Realized)
        {
            return;
        }

        _md3IdleBadgeIndex = (_md3IdleBadgeIndex + 1) % MaterialShapes.InteractiveBadgeCycle.Length;
        Md3IdleShapeHost.MorphToShape(MaterialShapes.InteractiveBadgeCycle[_md3IdleBadgeIndex], animate: UiMotion.IsEnabled);
        e.Handled = true;
    }

    private void OnAppUiStyleChanged(AppUiStyle style)
    {
        if (_isClosed)
        {
            return;
        }

        ApplyActiveUiStyle(style, animate: true);
    }

    private void OnAppMonetSeedChanged(MonetSeedPreset preset)
    {
        if (_isClosed || !IsMaterial3Style || !_md3Realized)
        {
            return;
        }

        ApplyMd3ThemeBrushes();
        WindowMotionHelper.PlayThemeCrossDissolve(RootGrid);
    }

    private void OnUiStyleSelectedFromMenu(AppUiStyle style)
    {
        var app = (App)Application.Current;
        if (app.CurrentUiStyle == style)
        {
            return;
        }

        app.SetUiStyle(style);
        SaveAppSettings();
    }

    private void OnMonetSeedSelectedFromMenu(MonetSeedPreset preset)
    {
        var app = (App)Application.Current;
        if (app.CurrentMonetSeed == preset)
        {
            return;
        }

        app.SetMonetSeed(preset);
        SaveAppSettings();
    }

    private void ApplyActiveUiStyle(AppUiStyle style, bool animate)
    {
        if (animate && UiMotion.IsEnabled && _activeUiStyle != style)
        {
            _ = TransitionUiStyleAsync(style);
            return;
        }

        _styleSwitchVersion++;
        ApplyActiveUiStyleImmediate(style, playEntrance: false);
    }

    private async Task TransitionUiStyleAsync(AppUiStyle style)
    {
        int version = ++_styleSwitchVersion;
        _edgeAutoHide.Pause();
        try
        {
            // Stage 1: ~95ms smooth fade-out + subtle scale-down masks Win32 DWM chrome swaps cleanly.
            await WindowMotionHelper.PlayStyleSwitchOutAsync(RootGrid);
            if (_isClosed || version != _styleSwitchVersion)
            {
                return;
            }

            // Stage 2: swap chrome, realize target subtree, resize, and spring-enter.
            ApplyActiveUiStyleImmediate(style, playEntrance: true);
        }
        finally
        {
            if (!_isClosed && !_isSecondaryWindowOpen && !_isMd3DialExpanded && !_isLiquidGlassExpanded && !_isLiquidGlassMenuExpanded)
            {
                _edgeAutoHide.Resume();
            }
        }
    }

    private void ApplyActiveUiStyleImmediate(AppUiStyle style, bool playEntrance)
    {
        if (_activeUiStyle != style)
        {
            _md3Menu?.Close();
            if (_lgRealized)
            {
                LiquidGlassRootContainer.CloseMenu(animate: false);
            }

            CancelActiveAnimationAndFinalize(immediateMd3Collapse: true);
        }

        _activeUiStyle = style;
        bool isWinUi = style == AppUiStyle.WinUI;
        bool isMd3 = style == AppUiStyle.Material3;
        bool isLiquid = style == AppUiStyle.LiquidGlass;

        EnsureStyleSubtreeRealized(style);

        if (_winUiRealized)
        {
            WinUiRootContainer.Visibility = isWinUi ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_md3Realized)
        {
            Md3RootContainer.Visibility = isMd3 ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_lgRealized)
        {
            LiquidGlassRootContainer.Visibility = isLiquid ? Visibility.Visible : Visibility.Collapsed;
            LiquidGlassRootContainer.SetActive(isLiquid && !_isWindowMinimized);
        }

        if (isWinUi)
        {
            _contextMenu ??= BuildContextMenu();
            RootGrid.ContextFlyout = _contextMenu;
        }
        else
        {
            RootGrid.ContextFlyout = null;
        }

        var app = (App)Application.Current;
        WindowHelper.ApplyWindowChromeForStyle(
            this,
            style,
            _winUiRealized ? AppTitleBar : null,
            resizable: false,
            minimizable: true,
            tallTitleBar: true);
        WindowHelper.TryApplyBackdropForStyle(
            this,
            style,
            app.CurrentBackdropMaterial,
            keepActiveWhenUnfocused: true);

        if (isLiquid && _lgRealized)
        {
            RootGrid.Background = s_md3TransparentBrush;
            TransparentWindowHelper.EnableDynamicGapClickThrough(this, LiquidGlassRootContainer.HitTestInteractive);
        }
        else
        {
            TransparentWindowHelper.DisableDynamicGapClickThrough(this);
        }

        // Configure EdgeAutoHide: Liquid Glass uses Top-Edge-Only Dynamic Island pill (accounting for 24dp shadow inset).
        _edgeAutoHide.ConfigureStyleMode(
            dynamicIslandTopOnly: isLiquid,
            topInsetDip: isLiquid ? UiStyleWindowMetrics.LiquidGlassShadowMarginDip : 0);

        UpdateThemeAwareVisuals();
        UpdatePinVisual(animate: false);
        UpdateAutoExcludeModeVisual();
        SyncMd3Title(Title);
        SyncAllStylesUpdateBadge(_availableUpdate is not null, _availableUpdate?.TagName);
        SyncIdleAnimationGating();

        RollCallUiState currentState = _session.ComputeUiState();
        ApplyUiState(currentState, syncDisplay: true);

        WindowSizeDip targetSize = UiStyleWindowMetrics.GetMainWindowSize(style, expanded: false);
        _boundsAnimator?.ClearCompactAnchor();

        if (playEntrance && UiMotion.IsEnabled)
        {
            _edgeAutoHide.Pause();
            _boundsAnimator?.AnimateToDipSize(
                targetSize.Width,
                targetSize.Height,
                animate: true,
                returnToSavedCompactAnchor: false,
                onCompleted: () =>
                {
                    if (!_isClosed && !_isSecondaryWindowOpen && !_isMd3DialExpanded && !_isLiquidGlassExpanded && !_isLiquidGlassMenuExpanded)
                    {
                        _edgeAutoHide.Resume();
                    }

                    if (isLiquid && _lgRealized)
                    {
                        LiquidGlassRootContainer.RefreshBackdrop();
                    }
                });

            if (isLiquid && _lgRealized)
            {
                LiquidGlassRootContainer.RefreshBackdrop();
            }

            WindowMotionHelper.PlayStyleSwitchIn(RootGrid, style);

            if (isMd3)
            {
                if (!_styleMorphPulseRealized)
                {
                    IsStyleMorphPulseLoaded = true;
                    Bindings?.Initialize();
                    Bindings?.Update();
                    _styleMorphPulseRealized = true;
                }

                if (_md3Brushes is not null)
                {
                    StyleMorphPulseHost.ShapeFill = _md3Brushes.PrimaryContainer;
                }

                StyleMorphPulseHost.PlayStyleMorphPulse();
            }
        }
        else
        {
            RootGrid.Opacity = 1.0;
            if (RootGrid.RenderTransform is CompositeTransform ct)
            {
                ct.ScaleX = 1.0;
                ct.ScaleY = 1.0;
                ct.TranslateY = 0.0;
            }

            _boundsAnimator?.AnimateToDipSize(targetSize.Width, targetSize.Height, animate: false);
            if (isLiquid && _lgRealized)
            {
                LiquidGlassRootContainer.RefreshBackdrop();
            }
        }

        if (isLiquid)
        {
            RootGrid.Focus(FocusState.Programmatic);
        }
    }

    private void ApplyMd3ThemeBrushes()
    {
        if (!_md3Realized)
        {
            return;
        }

        var app = (App)Application.Current;
        bool isDark = WindowHelper.IsDarkTheme(RootGrid, app.CurrentTheme);
        Md3ThemeBrushes brushes = app.CreateMd3Brushes(isDark);
        _md3Brushes = brushes;

        Md3RootContainer.Background = brushes.SurfaceLow;
        if (IsMaterial3Style)
        {
            RootGrid.Background = brushes.SurfaceLow;
        }
        else if (IsLiquidGlassStyle)
        {
            RootGrid.Background = s_md3TransparentBrush;
        }
        else
        {
            RootGrid.Background = null;
        }

        Md3TitleText.Foreground = brushes.OnSurfaceVariant;
        Md3StageCard.Background = brushes.SurfaceContainer;
        Md3CompactNameText.Foreground = brushes.OnSurface;

        Md3IdleShapeHost.ShapeFill = brushes.TertiaryContainer;
        Md3IdleBadgeIcon.Foreground = brushes.OnTertiaryContainer;
        Md3EmptyShapeHost.ShapeFill = brushes.SurfaceHighest;
        Md3EmptyText.Foreground = brushes.OnSurfaceVariant;
        Md3UpdateBadgeDot.Fill = brushes.Primary;
        if (_styleMorphPulseRealized)
        {
            StyleMorphPulseHost.ShapeFill = brushes.PrimaryContainer;
        }

        Md3MoreBtn.ApplyColors(s_md3TransparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3MoreIcon.Foreground = brushes.OnSurfaceVariant;
        Md3MinBtn.ApplyColors(s_md3TransparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3MinIcon.Foreground = brushes.OnSurfaceVariant;
        Md3CloseBtn.ApplyColors(s_md3TransparentBrush, brushes.OnSurfaceVariant, brushes.SubtleHover);
        Md3CloseIcon.Foreground = brushes.OnSurfaceVariant;

        SyncMd3TopBarToggles();

        Md3StrikeOverlay.ApplyTheme(brushes);
        Md3StatusWave.ApplyTheme(brushes);
        if (_md3DialRealized)
        {
            Md3DialPresenter.ApplyTheme(brushes);
        }

        Md3ActionRow.ApplyTheme(brushes);
    }

    private void SyncMd3TopBarToggles()
    {
        SyncLiquidGlassTopBar();
        if (!_md3Realized || _md3Brushes is null)
        {
            return;
        }

        bool autoExclude = _session.DrawAndExcludeMode;
        Md3AutoExcludeBtn.ApplyColors(
            autoExclude ? _md3Brushes.PrimaryContainer : s_md3TransparentBrush,
            autoExclude ? _md3Brushes.OnPrimaryContainer : _md3Brushes.OnSurfaceVariant,
            _md3Brushes.SubtleHover);
        Md3AutoExcludeIcon.Foreground = autoExclude ? _md3Brushes.OnPrimaryContainer : _md3Brushes.OnSurfaceVariant;
        ToolTipService.SetToolTip(
            Md3AutoExcludeBtn,
            autoExclude ? "抽一个划掉一个（已开启）" : "抽一个划掉一个（当前已关闭）");

        Md3PinBtn.ApplyColors(
            _alwaysOnTop ? _md3Brushes.PrimaryContainer : s_md3TransparentBrush,
            _alwaysOnTop ? _md3Brushes.OnPrimaryContainer : _md3Brushes.OnSurfaceVariant,
            _md3Brushes.SubtleHover);
        Md3PinIcon.Glyph = _alwaysOnTop ? "\uE840" : "\uE718";
        Md3PinIcon.Foreground = _alwaysOnTop ? _md3Brushes.OnPrimaryContainer : _md3Brushes.OnSurfaceVariant;
        ToolTipService.SetToolTip(
            Md3PinBtn,
            _alwaysOnTop ? "窗口已置顶，点击取消 (Alt+P)" : "固定在最上层 (Alt+P)");
    }

    private void SyncMd3Title(string title)
    {
        string resolved = string.IsNullOrWhiteSpace(title) ? AppSettings.DefaultWindowTitle : title;
        if (_md3Realized)
        {
            Md3TitleText.Text = resolved;
        }

        SyncLiquidGlassTitle(resolved);
    }

    private void SyncMd3UpdateBadge(bool visible, string? tagName = null)
    {
        if (_md3Realized)
        {
            Md3UpdateBadgeDot.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(
                Md3MoreBtn,
                visible && !string.IsNullOrWhiteSpace(tagName) ? $"更多选项 · 发现新版本 {tagName}" : "更多选项");
        }
    }

    private void SyncMd3UiState(RollCallUiState state, bool syncDisplay)
    {
        if (!_md3Realized)
        {
            return;
        }

        if (syncDisplay && !_isMd3DialExpanded)
        {
            ShowMd3CompactDisplay(state.DisplayName, state.IsEmptyPool);
        }

        Md3ActionRow.SetStrikeButtonState(state.TempExcludeButtonText, animate: UiMotion.IsEnabled && IsMaterial3Style);
        Md3ActionRow.IsStrikeEnabled = state.CanTempExclude && !_isMd3DialExpanded;
        Md3ActionRow.IsResetEnabled = state.CanTempReset && !_isMd3DialExpanded;

        switch (state.ActionButtonState)
        {
            case SessionActionButtonState.Rolling:
                Md3ActionRow.IsPrimaryEnabled = true;
                Md3ActionRow.SetPrimaryState(Md3PrimaryActionVisual.Stop);
                break;

            case SessionActionButtonState.Revealing:
                bool canSkip = _md3DialRealized && Md3DialPresenter.Phase == DualRingDialPhase.Locking;
                Md3ActionRow.IsPrimaryEnabled = canSkip;
                Md3ActionRow.SetPrimaryState(canSkip ? Md3PrimaryActionVisual.Skip : Md3PrimaryActionVisual.Done);
                break;

            default:
                Md3ActionRow.IsPrimaryEnabled = true;
                Md3ActionRow.SetPrimaryState(Md3PrimaryActionVisual.Ready);
                break;
        }
    }

    private void ShowMd3CompactDisplay(string text, bool isEmptyState)
    {
        if (!_md3Realized)
        {
            return;
        }

        Md3CompactNameText.Text = text;
        Md3CompactNameText.FontSize = text.Length >= 6 ? 22 : (text.Length >= 5 ? 25 : 30);
        Md3CompactNameText.Opacity = 1.0;

        if (_isMd3DialExpanded)
        {
            return;
        }

        if (_md3DialRealized)
        {
            Md3DialPresenter.Visibility = Visibility.Collapsed;
        }

        if (isEmptyState)
        {
            Md3CompactReadout.Visibility = Visibility.Collapsed;
            Md3EmptyOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            Md3EmptyOverlay.Visibility = Visibility.Collapsed;
            Md3CompactReadout.Visibility = Visibility.Visible;
        }
    }

    private void ToggleRollingForMaterial3()
    {
        CancelTempStrikeoutAnimation();

        // Allow clicking "直出" (or pressing Space) during sequential character locking to snap all hands immediately.
        if (_session.CanFastForwardReveal && _md3DialRealized && Md3DialPresenter.Phase == DualRingDialPhase.Locking)
        {
            Md3DialPresenter.FastForwardLockAll();
            Md3ActionRow.IsPrimaryEnabled = false;
            Md3ActionRow.SetPrimaryState(Md3PrimaryActionVisual.Done);
            return;
        }

        bool canRevealWithDial(string _) => ShouldUseReelAnimation && _isMd3DialExpanded && _md3DialRealized;

        RollToggleOutcome outcome = _session.ToggleRolling(canRevealWithDial, stageWinnerForDial: true);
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
                    ExpandAndStartMd3Dial(outcome.UiState);
                }
                else
                {
                    Md3StatusWave.SetDialState(DualRingDialPhase.Spinning);
                    ApplyUiState(outcome.UiState, syncDisplay: false);
                }

                return;

            case RollToggleOutcomeKind.StopWithReveal:
                EnsureMd3DialRealized();
                Md3DialPresenter.BeginLocking(outcome.DisplayText);
                Md3StatusWave.SetDialState(DualRingDialPhase.Locking);
                ApplyUiState(outcome.UiState, syncDisplay: false);
                return;

            case RollToggleOutcomeKind.StopImmediate:
                if (_isMd3DialExpanded)
                {
                    CollapseMd3Dial(animate: false);
                }

                Md3StatusWave.SetDialState(DualRingDialPhase.Compact);
                ApplyUiState(outcome.UiState, syncDisplay: true);
                return;
        }
    }

    private void ExpandAndStartMd3Dial(RollCallUiState rollingState)
    {
        EnsureMd3DialRealized();
        _edgeAutoHide.Pause();
        if (!_isMd3DialExpanded)
        {
            _boundsAnimator?.CaptureCompactAnchor();
            _isMd3DialExpanded = true;
        }

        SyncMd3IdleAnimationState();
        Md3CompactReadout.Visibility = Visibility.Collapsed;
        Md3EmptyOverlay.Visibility = Visibility.Collapsed;
        Md3DialPresenter.Visibility = Visibility.Visible;
        UiMotion.AnimateScaleFadeIn(Md3DialPresenter, fromScale: 0.90, durationMs: 220);

        string[] pool = _session.GetActivePoolNames();
        Md3DialPresenter.StartSpinning(pool, _session.LastStagedWinner);
        Md3StatusWave.SetDialState(DualRingDialPhase.Spinning);

        WindowSizeDip expanded = UiStyleWindowMetrics.MainMd3Expanded;
        _boundsAnimator?.AnimateToDipSize(expanded.Width, expanded.Height, animate: true);
        ApplyUiState(rollingState, syncDisplay: false);
    }

    private void OnMd3DialPhaseChanged(DualRingDialPhase phase)
    {
        if (_isClosed || !IsMaterial3Style || !_md3Realized)
        {
            return;
        }

        Md3StatusWave.SetDialState(phase);

        if (phase == DualRingDialPhase.Celebrating)
        {
            Md3ActionRow.IsPrimaryEnabled = false;
            Md3ActionRow.SetPrimaryState(Md3PrimaryActionVisual.Done);
        }
    }

    private void OnMd3DialReadyToCollapse()
    {
        if (_isClosed || !IsMaterial3Style)
        {
            return;
        }

        CollapseMd3Dial(animate: true);
        RollCallUiState ui = _session.CompleteReveal();
        ApplyUiState(ui, syncDisplay: true);
    }

    private void CollapseMd3Dial(bool animate)
    {
        _isMd3DialExpanded = false;
        if (_md3DialRealized)
        {
            Md3DialPresenter.ResetToCompact();
            Md3DialPresenter.Visibility = Visibility.Collapsed;
        }

        if (_md3Realized)
        {
            Md3StatusWave.SetDialState(DualRingDialPhase.Compact);
            SyncMd3IdleAnimationState();
            ShowMd3CompactDisplay(_session.CurrentDisplayName, _session.ActiveNameCount == 0 && _session.CurrentDisplayName == EmptyPoolDisplayText);
            if (animate && UiMotion.IsEnabled && Md3CompactReadout.Visibility == Visibility.Visible)
            {
                UiMotion.AnimateScaleFadeIn(Md3CompactReadout, fromScale: 0.93, durationMs: 190);
            }
        }

        WindowSizeDip compact = UiStyleWindowMetrics.MainMd3Compact;
        _boundsAnimator?.AnimateToDipSize(
            compact.Width,
            compact.Height,
            animate: animate,
            returnToSavedCompactAnchor: true,
            onCompleted: () =>
            {
                if (!_isClosed && !_isSecondaryWindowOpen && !_isMd3DialExpanded)
                {
                    _edgeAutoHide.Resume();
                }
            });

        if (!animate && !_isClosed && !_isSecondaryWindowOpen)
        {
            _edgeAutoHide.Resume();
        }
    }

    private void CancelMd3StrikeoutVisuals()
    {
        if (!_md3Realized)
        {
            return;
        }

        UiMotion.StopAnimation(Md3CompactNameText, "Opacity");
        UiMotion.StopAnimation(Md3StrikeOverlay, "Opacity");
        Md3CompactNameText.Opacity = 1.0;
        Md3StrikeOverlay.ResetHidden();
    }

    private async Task RunMd3StrikeoutAnimationAsync(string nextDisplay)
    {
        CancelTempStrikeoutAnimation();
        if (!_md3Realized)
        {
            _session.CommitTempStrikeoutDisplay(nextDisplay);
            ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
            return;
        }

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

            double textWidth = Math.Max(72.0, Md3CompactNameText.ActualWidth + 18.0);

            UiMotion.AnimateOpacity(Md3CompactNameText, 0.45, 140);
            await Task.Delay(140, ct);

            Md3StrikeOverlay.PlayStrike(textWidth);
            await Task.Delay(340, ct);

            UiMotion.AnimateOpacity(Md3CompactNameText, 0.0, 180);
            UiMotion.AnimateOpacity(Md3StrikeOverlay, 0.0, 180);
            await Task.Delay(190, ct);

            if (ct.IsCancellationRequested || _isClosed)
            {
                return;
            }

            Md3StrikeOverlay.ResetHidden();
            _session.CommitTempStrikeoutDisplay(nextDisplay);
            ShowStaticDisplay(nextDisplay);

            Md3CompactNameText.Opacity = 0.0;
            UiMotion.AnimateOpacity(Md3CompactNameText, 1.0, 160, from: 0.0);
            await Task.Delay(170, ct);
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
    internal void HideMd3PreviewMenuOverlay()
    {
        if (_md3PreviewMenuOverlay is not null)
        {
            RootGrid.Children.Remove(_md3PreviewMenuOverlay);
            _md3PreviewMenuOverlay = null;
        }
    }

    internal void SetMd3PreviewCascadingMenu(string openSubmenuKey = "monet")
    {
        HideMd3PreviewMenuOverlay();
        SetMd3PreviewCompact("苏玉婷", showEmptyState: false);

        // Expand window height to host the full MD3 cascading menu snapshot cleanly inside RenderTargetBitmap
        _boundsAnimator?.AnimateToDipSize(372, 430, animate: false);

        if (_md3Brushes is not null)
        {
            _md3Menu ??= new Md3ExpressiveMenu(CreateMenuBindings());
            _md3PreviewMenuOverlay = _md3Menu.BuildVisualSnapshot(_md3Brushes, openSubmenuKey);
            RootGrid.Children.Add(_md3PreviewMenuOverlay);
        }
    }

    internal void SetMd3PreviewCompact(string displayName, bool showEmptyState = false)
    {
        HideMd3PreviewMenuOverlay();
        ApplyActiveUiStyle(AppUiStyle.Material3, animate: false);
        _isMd3DialExpanded = false;
        if (_md3DialRealized)
        {
            Md3DialPresenter.ResetToCompact();
            Md3DialPresenter.Visibility = Visibility.Collapsed;
        }

        Md3StatusWave.SnapStaticPreview(amplitude: 1.5, phaseRad: 0.7);
        ShowMd3CompactDisplay(displayName, isEmptyState: showEmptyState);

        bool hasWinner = !showEmptyState &&
                         displayName != RollCallSessionController.InitialDisplayText &&
                         displayName != EmptyPoolDisplayText;
        Md3ActionRow.SetPrimaryState(Md3PrimaryActionVisual.Ready);
        Md3ActionRow.IsPrimaryEnabled = true;
        Md3ActionRow.SetStrikeButtonState("划掉", animate: false);
        Md3ActionRow.IsStrikeEnabled = hasWinner;
        Md3ActionRow.IsResetEnabled = false;
    }

    internal void SetMd3PreviewDialSpinning(string sampleWinner)
    {
        HideMd3PreviewMenuOverlay();
        ApplyActiveUiStyle(AppUiStyle.Material3, animate: false);
        EnsureMd3DialRealized();
        _isMd3DialExpanded = true;
        Md3CompactReadout.Visibility = Visibility.Collapsed;
        Md3EmptyOverlay.Visibility = Visibility.Collapsed;
        Md3DialPresenter.Visibility = Visibility.Visible;
        Md3DialPresenter.SnapPreviewSpinning(_session.GetActivePoolNames(), sampleWinner);
        Md3StatusWave.SetDialState(DualRingDialPhase.Spinning);
        Md3StatusWave.SnapStaticPreview(amplitude: 3.8, phaseRad: 1.2);
        Md3ActionRow.SetPrimaryState(Md3PrimaryActionVisual.Stop);
        Md3ActionRow.IsPrimaryEnabled = true;
        Md3ActionRow.IsStrikeEnabled = false;
        Md3ActionRow.IsResetEnabled = false;

        WindowSizeDip expanded = UiStyleWindowMetrics.MainMd3Expanded;
        _boundsAnimator?.AnimateToDipSize(expanded.Width, expanded.Height, animate: false);
    }

    internal void SetMd3PreviewDialLocked(string sampleWinner)
    {
        HideMd3PreviewMenuOverlay();
        ApplyActiveUiStyle(AppUiStyle.Material3, animate: false);
        EnsureMd3DialRealized();
        _isMd3DialExpanded = true;
        Md3CompactReadout.Visibility = Visibility.Collapsed;
        Md3EmptyOverlay.Visibility = Visibility.Collapsed;
        Md3DialPresenter.Visibility = Visibility.Visible;
        Md3DialPresenter.SnapPreviewLocked(_session.GetActivePoolNames(), sampleWinner);
        Md3StatusWave.SetDialState(DualRingDialPhase.Celebrating);
        Md3StatusWave.SnapStaticPreview(amplitude: 0.4, phaseRad: 0.0);
        Md3ActionRow.SetPrimaryState(Md3PrimaryActionVisual.Done);
        Md3ActionRow.IsPrimaryEnabled = false;
        Md3ActionRow.IsStrikeEnabled = false;
        Md3ActionRow.IsResetEnabled = false;

        WindowSizeDip expanded = UiStyleWindowMetrics.MainMd3Expanded;
        _boundsAnimator?.AnimateToDipSize(expanded.Width, expanded.Height, animate: false);
    }
#endif
}
