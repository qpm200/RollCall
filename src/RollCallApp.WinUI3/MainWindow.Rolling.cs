using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.ViewModels;
using Windows.System;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
{
    private void ApplyUiState(RollCallUiState state, bool syncDisplay)
    {
        if (syncDisplay)
        {
            ShowStaticDisplay(state.DisplayName, isEmptyState: state.IsEmptyPool);
        }

        UpdateActionButtonVisual(state.ActionButtonState);
        TempExcludeButton.Content = state.TempExcludeButtonText;
        TempExcludeButton.IsEnabled = state.CanTempExclude;
        TempResetButton.IsEnabled = state.CanTempReset;
        SyncMd3UiState(state, syncDisplay);
        SyncLiquidGlassUiState(state, syncDisplay);
    }

    private void UpdateActionButtonVisual(SessionActionButtonState state)
    {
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
        if (!_isLiquidGlassExpanded)
        {
            LiquidGlassRootContainer.SetStaticDisplay(text, isEmptyState);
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

        UiMotion.StopAnimation(ReelPresenter, "Opacity");
        UiMotion.StopAnimation(DisplayNameText, "Opacity");
        UiMotion.StopAnimation(TempStrikeLine, "Opacity");
        UiMotion.StopAnimation(TempStrikeLine, "Transform.ScaleX");

        ReelPresenter.Opacity = 1.0;
        DisplayNameText.Opacity = 1.0;
        TempStrikeLine.Opacity = 0.0;
        UiMotion.EnsureCompositeTransform(TempStrikeLine).ScaleX = 0.0;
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
            ToolTipService.SetToolTip(NameCardBorder, null);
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
        if (e.Key == VirtualKey.Space && e.OriginalSource is not Button)
        {
            bool canSpaceAct = !_session.IsDeveloperAnimating &&
                               (!_session.IsRevealing || (IsMaterial3Style && Md3DialPresenter.Phase == DualRingDialPhase.Locking));
            if (canSpaceAct)
            {
                ToggleRolling();
            }

            e.Handled = true;
        }
    }

    private void ToggleRolling()
    {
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

        CancelTempStrikeoutAnimation();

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

        bool dialActive = _isMd3DialExpanded || Md3DialPresenter.Phase != DualRingDialPhase.Compact;
        bool liquidActive = _isLiquidGlassExpanded || LiquidGlassRootContainer.SpotlightPhase != LiquidGlassSpotlightPhase.Idle;
        bool presenterBusy = ReelPresenter.IsDeveloperChoreographyActive || ReelPresenter.IsBusy || dialActive || liquidActive;
        (bool hadDev, bool abortedSpin, bool wasRevealing, RollCallUiState ui) = _session.CancelActiveDrawAndSettle(presenterBusy);

        if (hadDev || abortedSpin)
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
        if (_isClosed || _isSecondaryWindowOpen)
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
        if (_isClosed)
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
        if (_isClosed)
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
        if (ShouldUseReelAnimation && ReelPresenter.IsDeveloperShowing)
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
        if (_isClosed)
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
