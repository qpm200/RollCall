using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.ViewModels;
using Windows.System;

namespace RollCallApp.WinUI3;

public sealed partial class MainView : UserControl
{
    private bool _winUiShowingStrikeCount;

    private void ApplyUiState(RollCallUiState state, bool syncDisplay)
    {
        if (syncDisplay)
        {
            ShowStaticDisplay(state.DisplayName, isEmptyState: state.IsEmptyPool);
        }

        if (_winUiRealized)
        {
            UpdateActionButtonVisual(state.ActionButtonState);
            UpdateWinUiTempExcludeButton(
                state.TempExcludeButtonText,
                animate: UiMotion.IsEnabled && !IsMaterial3Style && !IsLiquidGlassStyle);
            TempExcludeButton.IsEnabled = state.CanTempExclude;
            TempResetButton.IsEnabled = state.CanTempReset;
        }

        SyncMd3UiState(state, syncDisplay);
        SyncLiquidGlassUiState(state, syncDisplay);
    }

    private void UpdateWinUiTempExcludeButton(string label, bool animate)
    {
        if (!_winUiRealized)
        {
            return;
        }

        string resolved = string.IsNullOrEmpty(label) ? "划掉" : label;
        if (TryParseRemainingCountLabel(resolved, out int remaining))
        {
            bool wasShowingCount = _winUiShowingStrikeCount;
            _winUiShowingStrikeCount = true;
            TempExcludePlainText.Visibility = Visibility.Collapsed;
            TempExcludeCountPanel.Visibility = Visibility.Visible;

            if (!animate || !UiMotion.IsEnabled)
            {
                TempExcludeRollingCount.SnapToValue(remaining);
            }
            else if (!wasShowingCount)
            {
                TempExcludeRollingCount.SnapToValue(remaining + 1);
                TempExcludeRollingCount.SetValue(remaining, animate: true);
                UiMotion.AnimateOpacity(TempExcludeCountPanel, 1.0, 150, from: 0.35);
            }
            else
            {
                TempExcludeRollingCount.SetValue(remaining, animate: true);
            }
        }
        else
        {
            _winUiShowingStrikeCount = false;
            TempExcludePlainText.Text = resolved;
            TempExcludeCountPanel.Visibility = Visibility.Collapsed;
            TempExcludePlainText.Visibility = Visibility.Visible;
        }
    }

    private static bool TryParseRemainingCountLabel(string text, out int count)
    {
        if (text.Length >= 4 &&
            text.StartsWith("剩余", StringComparison.Ordinal) &&
            text.EndsWith("人", StringComparison.Ordinal) &&
            int.TryParse(text.AsSpan(2, text.Length - 3), out count) &&
            count >= 0)
        {
            return true;
        }

        count = 0;
        return false;
    }

    private void PlayWinUiPrimaryPressPulse()
    {
        if (!_winUiRealized || !UiMotion.IsEnabled || !ActionButton.IsEnabled)
        {
            return;
        }

        UiMotion.AnimateScale(
            ActionButton,
            from: 1.0,
            to: 0.96,
            durationMs: 75,
            onCompleted: () =>
            {
                if (!_isClosed && _winUiRealized)
                {
                    UiMotion.AnimateScale(ActionButton, from: 0.96, to: 1.0, durationMs: 115);
                }
            });
    }

    private void UpdateActionButtonVisual(SessionActionButtonState state)
    {
        if (!_winUiRealized)
        {
            return;
        }

        switch (state)
        {
            case SessionActionButtonState.Rolling:
                ActionButton.IsEnabled = true;
                ActionButtonIcon.Visibility = Visibility.Visible;
                ActionButtonIcon.Glyph = "\uE71A";
                ActionButtonText.Text = "停止";
                ActionButton.Background = _rollingButtonBackground;
                ActionButton.Foreground = _rollingButtonForeground;
                break;

            case SessionActionButtonState.Revealing:
                ActionButton.IsEnabled = false;
                ActionButtonIcon.Visibility = Visibility.Collapsed;
                ActionButtonText.Text = "揭晓中…";
                ActionButton.ClearValue(Control.BackgroundProperty);
                ActionButton.ClearValue(Control.ForegroundProperty);
                break;

            default:
                ActionButton.IsEnabled = true;
                ActionButtonIcon.Visibility = Visibility.Visible;
                ActionButtonIcon.Glyph = "\uE768";
                ActionButtonText.Text = "点名";
                ActionButton.ClearValue(Control.BackgroundProperty);
                ActionButton.ClearValue(Control.ForegroundProperty);
                break;
        }
    }

    private void ShowStaticDisplay(string text, bool isEmptyState = false)
    {
        _session.SetStaticDisplayState(text);
        ShowMd3CompactDisplay(text, isEmptyState);
        if (_lgRealized && !_isLiquidGlassExpanded)
        {
            LiquidGlassRootContainer.SetStaticDisplay(text, isEmptyState);
        }

        if (!_winUiRealized)
        {
            return;
        }

        DisplayNameText.Text = text;
        DisplayNameText.FontSize = string.Equals(text, RollCallSessionController.DeveloperEasterEggDisplayText, StringComparison.Ordinal) ? 27 : 35;

        if (isEmptyState)
        {
            ReelPresenter.ForceCompleteTo(string.Empty);
            ReelPresenter.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            EmptyRosterOverlay.Visibility = Visibility.Visible;
            return;
        }

        EmptyRosterOverlay.Visibility = Visibility.Collapsed;
        if (ShouldUseReelAnimation && ReelPresenter.CanDisplayAsReels(text))
        {
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
            ReelPresenter.Opacity = 1.0;
            ReelPresenter.SetStaticText(text);
        }
        else
        {
            ReelPresenter.ForceCompleteTo(string.Empty);
            ReelPresenter.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Visible;
            DisplayNameText.Opacity = 1.0;
        }
    }

    private void CancelTempStrikeoutAnimation()
    {
        CancellationTokenSource? activeStrikeout = Interlocked.Exchange(ref _strikeoutCts, null);
        if (activeStrikeout is not null)
        {
            try { activeStrikeout.Cancel(); } catch (ObjectDisposedException) { }
        }

        if (_winUiRealized)
        {
            UiMotion.StopAnimation(ReelPresenter, "Opacity");
            UiMotion.StopAnimation(DisplayNameText, "Opacity");
            UiMotion.StopAnimation(TempStrikeLine, "Opacity");
            UiMotion.StopAnimation(TempStrikeLine, "Transform.ScaleX");

            ReelPresenter.Opacity = 1.0;
            DisplayNameText.Opacity = 1.0;
            TempStrikeLine.Opacity = 0.0;
            UiMotion.EnsureCompositeTransform(TempStrikeLine).ScaleX = 0.0;
        }

        CancelMd3StrikeoutVisuals();
        CancelLiquidGlassStrikeoutVisuals();
    }

    private async void OnTempExcludeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_isClosed)
            {
                return;
            }

            TempExcludeOutcome outcome = _session.TryTemporarilyExcludeCurrentWinner();
            ApplyUiState(outcome.UiState, syncDisplay: false);
            if (!outcome.Succeeded)
            {
                return;
            }

            if (IsMaterial3Style)
            {
                await RunMd3StrikeoutAnimationAsync(outcome.NextDisplayText);
            }
            else if (IsLiquidGlassStyle)
            {
                await RunLiquidGlassStrikeoutAnimationAsync(outcome.NextDisplayText);
            }
            else
            {
                await RunTempStrikeoutAnimationAsync(outcome.NextDisplayText);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.TempExclude", "Failed to temporarily exclude current name.", ex);
            if (!_isClosed)
            {
                ApplyUiState(_session.ComputeUiState(), syncDisplay: false);
            }
        }
    }

    private async Task RunTempStrikeoutAnimationAsync(string nextDisplay)
    {
        CancelTempStrikeoutAnimation();
        if (!_winUiRealized)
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

            UIElement textHost = ReelPresenter.Visibility == Visibility.Visible
                ? ReelPresenter
                : DisplayNameText;

            double visualSpan = ReelPresenter.Visibility == Visibility.Visible
                ? ReelPresenter.GetCurrentVisualSpanWidth()
                : Math.Max(60.0, DisplayNameText.ActualWidth);
            double cardLimit = NameCardBorder.ActualWidth > 40.0 ? NameCardBorder.ActualWidth - 36.0 : 300.0;
            TempStrikeLine.Width = Math.Clamp(visualSpan + 16.0, 56.0, Math.Max(90.0, cardLimit));

            CompositeTransform lineTransform = UiMotion.EnsureCompositeTransform(TempStrikeLine);
            lineTransform.ScaleX = 0.0;
            TempStrikeLine.Opacity = 0.0;

            // Stage 1: dim name
            UiMotion.AnimateOpacity(textHost, 0.48, 150);
            await Task.Delay(150, ct);

            // Stage 2: left-to-right red strikeout matched to text span
            TempStrikeLine.Opacity = 1.0;
            UiMotion.AnimateTransformProperty(TempStrikeLine, lineTransform, "ScaleX", 1.0, 220, from: 0.0);
            await Task.Delay(340, ct);

            // Stage 3: fade out both text & strikeout
            UiMotion.AnimateOpacity(textHost, 0.0, 190);
            UiMotion.AnimateOpacity(TempStrikeLine, 0.0, 190);
            await Task.Delay(200, ct);

            if (ct.IsCancellationRequested || _isClosed)
            {
                return;
            }

            // Stage 4: reset strikeout & fade in ready/exhausted prompt
            lineTransform.ScaleX = 0.0;
            TempStrikeLine.Opacity = 0.0;
            _session.CommitTempStrikeoutDisplay(nextDisplay);
            ShowStaticDisplay(nextDisplay);

            UIElement nextHost = ReelPresenter.Visibility == Visibility.Visible
                ? ReelPresenter
                : DisplayNameText;
            nextHost.Opacity = 0.0;
            UiMotion.AnimateOpacity(nextHost, 1.0, 160, from: 0.0);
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

    private void OnTempResetClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _session.IsBusy)
        {
            return;
        }

        CancelTempStrikeoutAnimation();
        RollCallUiState ui = _session.ResetTemporaryExclusions();
        if (_session.ActiveNameCount > 0)
        {
            _lastEmptyCardTip = null;
            if (_winUiRealized)
            {
                ToolTipService.SetToolTip(NameCardBorder, null);
            }
        }

        if (IsLiquidGlassStyle && _lgRealized)
        {
            LiquidGlassRootContainer.PlayResetSpin();
        }
        else if (!IsMaterial3Style && _winUiRealized && UiMotion.IsEnabled)
        {
            CompositeTransform resetTransform = UiMotion.EnsureCompositeTransform(TempResetIcon);
            UiMotion.AnimateTransformProperty(
                TempResetIcon,
                resetTransform,
                "Rotation",
                360.0,
                380,
                from: 0.0,
                onCompleted: () => resetTransform.Rotation = 0.0);
        }

        ApplyUiState(ui, syncDisplay: _session.ActiveNameCount > 0);
    }

    private void OnReelRevealCompleted(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        ApplyUiState(_session.CompleteReveal(), syncDisplay: false);
    }

    private void OnNameChangedFromCore(string name)
    {
        if (_isClosed || string.IsNullOrEmpty(name))
        {
            return;
        }

        if (_session.IsRevealing || (_session.IsRolling && ShouldUseReelAnimation))
        {
            return;
        }

        long snapshotGen = _session.CurrentDrawGeneration;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed && !_session.IsRevealing && _session.CurrentDrawGeneration == snapshotGen)
            {
                _session.SetDisplayNameFromCore(name);
                ShowStaticDisplay(name);
            }
        });
    }

    private void OnActionButtonClick(object sender, RoutedEventArgs e) => ToggleRolling();

    private void OnRootGridKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Route full keyboard navigation (Up/Down/Left/Right/Enter/Space/Esc) to Liquid Glass cascading menu first.
        if (IsLiquidGlassStyle && _lgRealized && LiquidGlassRootContainer.HandleKeyDown(e.Key))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Space && e.OriginalSource is not Button)
        {
            bool canFastForward = _session.CanFastForwardReveal &&
                                  ((IsMaterial3Style && _md3DialRealized && Md3DialPresenter.Phase == DualRingDialPhase.Locking) ||
                                   (IsLiquidGlassStyle && _lgRealized &&
                                    LiquidGlassRootContainer.SpotlightPhase is LiquidGlassSpotlightPhase.Braking or LiquidGlassSpotlightPhase.Holding) ||
                                   (!IsMaterial3Style && !IsLiquidGlassStyle && _winUiRealized && ReelPresenter.IsBusy));

            bool canSpaceAct = !_session.IsDeveloperAnimating && (!_session.IsRevealing || canFastForward);
            if (canSpaceAct)
            {
                if (IsMaterial3Style && _md3Realized)
                {
                    Md3ActionRow.PlayPrimaryPressPulse();
                }
                else if (IsLiquidGlassStyle && _lgRealized)
                {
                    LiquidGlassRootContainer.TriggerPrimaryPressPulse();
                }
                else if (_winUiRealized)
                {
                    PlayWinUiPrimaryPressPulse();
                }

                ToggleRolling();
            }

            e.Handled = true;
        }
    }

    private void ToggleRolling()
    {
        if (_edgeAutoHide.IsHiddenAtEdge)
        {
            _edgeAutoHide.ForceShowFromEdge(animate: false);
        }

        if (IsMaterial3Style)
        {
            ToggleRollingForMaterial3();
            return;
        }

        if (IsLiquidGlassStyle)
        {
            ToggleRollingForLiquidGlass();
            return;
        }

        if (!_winUiRealized)
        {
            return;
        }

        CancelTempStrikeoutAnimation();

        // Support Space fast-forward reveal on WinUI slot reels too.
        if (_session.CanFastForwardReveal && ReelPresenter.IsBusy)
        {
            string winner = _session.CurrentDisplayName;
            ReelPresenter.ForceCompleteTo(winner);
            ApplyUiState(_session.CompleteReveal(), syncDisplay: false);
            return;
        }

        bool canUseReelsForWinner(string winner) =>
            ShouldUseReelAnimation && ReelPresenter.IsRolling && ReelPresenter.CanDisplayAsReels(winner);

        bool wasRolling = _session.IsRolling;
        RollToggleOutcome outcome = _session.ToggleRolling(canUseReelsForWinner);
        if (outcome.ClearedDeveloperShow)
        {
            StopDeveloperHoldTimer();
            DisplayNameText.FontSize = 35;
        }

        switch (outcome.Kind)
        {
            case RollToggleOutcomeKind.IgnoredBusy:
                return;

            case RollToggleOutcomeKind.StopWithReveal:
                DisplayNameText.Text = outcome.DisplayText;
                ApplyUiState(outcome.UiState, syncDisplay: false);
                ReelPresenter.StopWithTarget(outcome.DisplayText);
                return;

            case RollToggleOutcomeKind.StopImmediate:
                ApplyUiState(outcome.UiState, syncDisplay: true);
                return;

            case RollToggleOutcomeKind.EmptyRosterAlert:
                if (outcome.ClearedDeveloperShow)
                {
                    ReelPresenter.CancelDeveloperEasterEgg();
                }

                _ = ShowEmptyRosterAlertAsync();
                return;

            case RollToggleOutcomeKind.RoundExhausted:
                if (outcome.ClearedDeveloperShow)
                {
                    ReelPresenter.CancelDeveloperEasterEgg();
                }

                ApplyUiState(outcome.UiState, syncDisplay: true);
                return;

            case RollToggleOutcomeKind.StartRolling:
                if (!wasRolling && outcome.UiState.ActionButtonState == SessionActionButtonState.Rolling)
                {
                    if (ShouldUseReelAnimation)
                    {
                        EmptyRosterOverlay.Visibility = Visibility.Collapsed;
                        DisplayNameText.Visibility = Visibility.Collapsed;
                        ReelPresenter.Visibility = Visibility.Visible;
                        ReelPresenter.Opacity = 1.0;
                        ReelPresenter.StartRolling();
                    }
                    else if (outcome.ClearedDeveloperShow)
                    {
                        ReelPresenter.CancelDeveloperEasterEgg();
                    }
                }

                ApplyUiState(outcome.UiState, syncDisplay: false);
                return;
        }
    }

    private void CancelActiveAnimationAndFinalize(bool immediateMd3Collapse = false)
    {
        CancelTempStrikeoutAnimation();
        StopDeveloperHoldTimer();

        bool dialActive = _isMd3DialExpanded || (_md3DialRealized && Md3DialPresenter.Phase != DualRingDialPhase.Compact);
        bool liquidActive = _isLiquidGlassExpanded || (_lgRealized && LiquidGlassRootContainer.SpotlightPhase != LiquidGlassSpotlightPhase.Idle);
        bool winUiBusy = _winUiRealized && (ReelPresenter.IsDeveloperChoreographyActive || ReelPresenter.IsBusy);
        bool presenterBusy = winUiBusy || dialActive || liquidActive;
        (bool hadDev, bool abortedSpin, bool wasRevealing, RollCallUiState ui) = _session.CancelActiveDrawAndSettle(presenterBusy);

        if ((hadDev || abortedSpin) && _winUiRealized)
        {
            ReelPresenter.ForceCompleteTo(string.Empty);
        }

        if (dialActive)
        {
            CollapseMd3Dial(animate: !immediateMd3Collapse);
        }

        if (liquidActive)
        {
            CollapseLiquidGlassIsland(animate: !immediateMd3Collapse);
        }

        ApplyUiState(ui, syncDisplay: hadDev || abortedSpin || wasRevealing);
    }

    private void OnNameCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_isClosed || _isSecondaryWindowOpen || !_winUiRealized)
        {
            return;
        }

        switch (_session.RegisterNameCardTap(DateTime.UtcNow))
        {
            case CardTapOutcomeKind.RollBackDeveloper:
                BeginDeveloperRollBack();
                break;

            case CardTapOutcomeKind.TriggerDeveloperEgg:
                StartDeveloperEasterEgg();
                break;
        }
    }

    private void StartDeveloperEasterEgg()
    {
        if (_isClosed || !_winUiRealized)
        {
            return;
        }

        CancelTempStrikeoutAnimation();
        StopDeveloperHoldTimer();

        bool animated = ShouldUseReelAnimation;
        _session.BeginDeveloperEgg(animated);

        if (animated)
        {
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
            ApplyUiState(_session.ComputeUiState(), syncDisplay: false);
            ReelPresenter.StartDeveloperEasterEgg();
        }
        else
        {
            ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
            StartDeveloperHoldTimer();
        }
    }

    private void OnDeveloperChoreographyCompleted(object? sender, EventArgs e)
    {
        if (_isClosed || !_winUiRealized)
        {
            return;
        }

        RollCallUiState ui = _session.CompleteDeveloperChoreography();
        DisplayNameText.Text = ui.DisplayName;
        ApplyUiState(ui, syncDisplay: false);
        StartDeveloperHoldTimer();
    }

    private void StartDeveloperHoldTimer()
    {
        StopDeveloperHoldTimer();
        _developerHoldTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(SlotReelPhysics.DeveloperHoldDurationSeconds)
        };
        _developerHoldTimer.Tick += OnDeveloperHoldTimerTick;
        _developerHoldTimer.Start();
    }

    private void StopDeveloperHoldTimer()
    {
        if (_developerHoldTimer is null)
        {
            return;
        }

        _developerHoldTimer.Stop();
        _developerHoldTimer.Tick -= OnDeveloperHoldTimerTick;
        _developerHoldTimer = null;
    }

    private void OnDeveloperHoldTimerTick(object? sender, object e)
    {
        StopDeveloperHoldTimer();
        if (_isClosed || !_session.IsDeveloperShowing)
        {
            return;
        }

        BeginDeveloperRollBack();
    }

    private void BeginDeveloperRollBack()
    {
        StopDeveloperHoldTimer();
        if (_isClosed || !_session.IsDeveloperShowing)
        {
            return;
        }

        (bool isEmpty, string targetText) = _session.BeginDeveloperRollBack();
        if (_winUiRealized && ShouldUseReelAnimation && ReelPresenter.IsDeveloperShowing)
        {
            _session.SetDeveloperAnimating(true);
            ApplyUiState(_session.ComputeUiState(), syncDisplay: false);
            ReelPresenter.StartDeveloperRollBack(RollCallSessionController.InitialDisplayText, returnToEmptyState: isEmpty);
        }
        else
        {
            _session.SetStaticDisplayState(targetText);
            ApplyUiState(_session.ComputeUiState(), syncDisplay: true);
        }
    }

    private void OnDeveloperRollBackCompleted(object? sender, bool returnToEmpty)
    {
        if (_isClosed || !_winUiRealized)
        {
            return;
        }

        RollCallUiState ui = _session.CompleteDeveloperRollBack(returnToEmpty);
        if (ui.IsEmptyPool)
        {
            ApplyUiState(ui, syncDisplay: true);
        }
        else
        {
            DisplayNameText.Text = ui.DisplayName;
            DisplayNameText.FontSize = 35;
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
            ApplyUiState(ui, syncDisplay: false);
        }
    }
}
