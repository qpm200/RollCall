using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallCore;
using Windows.System;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
{
    private void RefreshReelPools()
    {
        IEnumerable<string> activeNames = _rollService.GetRoster()
            .Where(e => !e.IsExcluded && !string.IsNullOrWhiteSpace(e.Name))
            .Select(e => e.Name);
        ReelPresenter.UpdatePools(activeNames);
    }

    private bool CanTemporarilyExcludeCurrentWinner()
    {
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_currentDisplayName) ||
            _currentDisplayName == InitialDisplayText ||
            _currentDisplayName == RoundExhaustedDisplayText ||
            _currentDisplayName == EmptyPoolDisplayText ||
            _currentDisplayName == DeveloperEasterEggDisplayText ||
            _isDeveloperShowing ||
            _isDeveloperAnimating)
        {
            return false;
        }

        return _rollService.GetRoster().Any(e => !e.IsExcluded && e.Name == _currentDisplayName) &&
               !statsProvider.IsTemporarilyExcluded(_currentDisplayName);
    }

    private void UpdateTempControlStates()
    {
        bool busy = _rollService.IsRolling || _isRevealing || _isDeveloperAnimating;
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            TempExcludeButton.Content = "划掉";
            TempExcludeButton.IsEnabled = false;
            TempResetButton.IsEnabled = false;
            return;
        }

        int remaining = statsProvider.RemainingPoolCount;
        int tempCount = statsProvider.TemporarilyExcludedCount;
        TempResetButton.IsEnabled = !busy && tempCount > 0;

        if (_showingRemainingOnExcludeButton)
        {
            TempExcludeButton.Content = $"剩余{remaining}人";
            TempExcludeButton.IsEnabled = false;
        }
        else
        {
            TempExcludeButton.Content = "划掉";
            TempExcludeButton.IsEnabled = !busy && CanTemporarilyExcludeCurrentWinner();
        }
    }

    private void CancelTempStrikeoutAnimation()
    {
        CancellationTokenSource? activeStrikeout = Interlocked.Exchange(ref _strikeoutCts, null);
        if (activeStrikeout is not null)
        {
            try { activeStrikeout.Cancel(); } catch { }
        }

        UiMotion.StopAnimation(ReelPresenter, "Opacity");
        UiMotion.StopAnimation(DisplayNameText, "Opacity");
        UiMotion.StopAnimation(TempStrikeLine, "Opacity");
        UiMotion.StopAnimation(TempStrikeLine, "Transform.ScaleX");

        ReelPresenter.Opacity = 1.0;
        DisplayNameText.Opacity = 1.0;
        TempStrikeLine.Opacity = 0.0;
        UiMotion.EnsureCompositeTransform(TempStrikeLine).ScaleX = 0.0;
    }

    private async void OnTempExcludeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_isClosed || _rollService.IsRolling || _isRevealing || _isDeveloperAnimating || _isDeveloperShowing)
            {
                return;
            }

            if (_rollService is not IRollCallStatsProvider statsProvider || !CanTemporarilyExcludeCurrentWinner())
            {
                return;
            }

            string targetName = _currentDisplayName;
            if (!statsProvider.TemporarilyExclude(targetName))
            {
                UpdateTempControlStates();
                return;
            }

            // Immediately switch button text to 剩余X人 while strikeout plays (and stay as 剩余X人 until next draw or 重置)
            _showingRemainingOnExcludeButton = true;
            int remaining = statsProvider.RemainingPoolCount;
            UpdateTempControlStates();

            await RunTempStrikeoutAnimationAsync(remaining);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.TempExclude", "Failed to temporarily exclude current name.", ex);
            if (!_isClosed)
            {
                UpdateTempControlStates();
            }
        }
    }

    private async Task RunTempStrikeoutAnimationAsync(int remaining)
    {
        CancelTempStrikeoutAnimation();
        var cts = new CancellationTokenSource();
        _strikeoutCts = cts;
        CancellationToken ct = cts.Token;

        string nextDisplay = remaining == 0 ? RoundExhaustedDisplayText : InitialDisplayText;

        try
        {
            if (!UiMotion.IsEnabled)
            {
                ShowStaticDisplay(nextDisplay);
                UpdateTempControlStates();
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
        if (_isClosed || _rollService.IsRolling || _isRevealing || _isDeveloperAnimating)
        {
            return;
        }

        CancelTempStrikeoutAnimation();
        if (_rollService is IRollCallStatsProvider statsProvider)
        {
            statsProvider.ResetTemporaryExclusions();
        }

        _showingRemainingOnExcludeButton = false;
        if (_rollService.NameCount > 0)
        {
            ShowStaticDisplay(InitialDisplayText);
            ToolTipService.SetToolTip(NameCardBorder, null);
        }

        UpdateTempControlStates();
    }

    private void ShowStaticDisplay(string text, bool isEmptyState = false)
    {
        _currentDisplayName = text;
        DisplayNameText.Text = text;
        DisplayNameText.FontSize = string.Equals(text, DeveloperEasterEggDisplayText, StringComparison.Ordinal) ? 27 : 35;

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

    private void UpdateActionButtonState(ActionButtonVisualState state)
    {
        switch (state)
        {
            case ActionButtonVisualState.Rolling:
                ActionButton.IsEnabled = true;
                ActionButtonIcon.Visibility = Visibility.Visible;
                ActionButtonIcon.Glyph = "\uE71A";
                ActionButtonText.Text = "停止";
                ActionButton.Background = _rollingButtonBackground;
                ActionButton.Foreground = _rollingButtonForeground;
                break;

            case ActionButtonVisualState.Revealing:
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

        UpdateTempControlStates();
    }

    private void OnReelRevealCompleted(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _isRevealing = false;
        if (IsDrawAndExcludeEnabled())
        {
            _showingRemainingOnExcludeButton = true;
        }

        UpdateActionButtonState(ActionButtonVisualState.Ready);
    }

    private void OnNameChangedFromCore(string name)
    {
        if (_isClosed || string.IsNullOrEmpty(name))
        {
            return;
        }

        if (_isRevealing || (_rollService.IsRolling && ShouldUseReelAnimation))
        {
            return;
        }

        long snapshotGen = Volatile.Read(ref _drawGeneration);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed && !_isRevealing && Volatile.Read(ref _drawGeneration) == snapshotGen)
            {
                ShowStaticDisplay(name);
            }
        });
    }

    private void OnActionButtonClick(object sender, RoutedEventArgs e)
    {
        ToggleRolling();
    }

    // 连点名字卡片 5 次（3 秒内）触发纯展示「开发者：陈消元」特殊抽取；不影响任何动态权重与统计。

    private void OnRootGridKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Space && e.OriginalSource is not Button)
        {
            if (!_isRevealing && !_isDeveloperAnimating)
            {
                ToggleRolling();
            }

            e.Handled = true;
        }
    }

    private void ToggleRolling()
    {
        if (_isRevealing || _isDeveloperAnimating)
        {
            return;
        }

        CancelTempStrikeoutAnimation();

        bool exitingDeveloperShow = _isDeveloperShowing;
        if (exitingDeveloperShow)
        {
            StopDeveloperHoldTimer();
            _isDeveloperShowing = false;
            _developerTapTimestampsUtc.Clear();
            DisplayNameText.FontSize = 35;
        }

        if (_rollService.IsRolling)
        {
            bool expectReelReveal = ShouldUseReelAnimation && ReelPresenter.IsRolling;
            if (expectReelReveal)
            {
                _isRevealing = true;
            }

            _rollService.StopRolling();
            EnqueueWeightStateSave();
            Interlocked.Increment(ref _drawGeneration);

            string winner = string.IsNullOrWhiteSpace(_rollService.CurrentName)
                ? InitialDisplayText
                : _rollService.CurrentName;

            if (expectReelReveal && ReelPresenter.CanDisplayAsReels(winner))
            {
                _currentDisplayName = winner;
                DisplayNameText.Text = winner;
                UpdateActionButtonState(ActionButtonVisualState.Revealing);
                ReelPresenter.StopWithTarget(winner);
            }
            else
            {
                _isRevealing = false;
                ShowStaticDisplay(winner);
                if (IsDrawAndExcludeEnabled())
                {
                    _showingRemainingOnExcludeButton = true;
                }

                UpdateActionButtonState(ActionButtonVisualState.Ready);
            }

            return;
        }

        // Hot-reload discreet filter before starting a new draw
        ReloadFontMetricsIfChanged();

        if (_rollService.NameCount == 0)
        {
            if (exitingDeveloperShow)
            {
                ReelPresenter.CancelDeveloperEasterEgg();
            }

            _ = ShowEmptyRosterAlertAsync();
            return;
        }

        if (_rollService is IRollCallStatsProvider statsProvider && statsProvider.RemainingPoolCount == 0)
        {
            if (exitingDeveloperShow)
            {
                ReelPresenter.CancelDeveloperEasterEgg();
            }

            _showingRemainingOnExcludeButton = true;
            ShowStaticDisplay(RoundExhaustedDisplayText);
            UpdateTempControlStates();
            return;
        }

        // Starting a fresh draw resets 剩余X人 back to 划掉
        _showingRemainingOnExcludeButton = false;
        _preRollDisplayName = exitingDeveloperShow ? InitialDisplayText : _currentDisplayName;
        Interlocked.Increment(ref _drawGeneration);
        if (ShouldUseReelAnimation)
        {
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
            ReelPresenter.Opacity = 1.0;
            ReelPresenter.StartRolling();
            _rollService.StartRolling();
            UpdateActionButtonState(_rollService.IsRolling ? ActionButtonVisualState.Rolling : ActionButtonVisualState.Ready);
        }
        else
        {
            if (exitingDeveloperShow)
            {
                ReelPresenter.CancelDeveloperEasterEgg();
            }

            _rollService.StartRolling();
            UpdateActionButtonState(_rollService.IsRolling ? ActionButtonVisualState.Rolling : ActionButtonVisualState.Ready);
        }
    }

    private void CancelActiveAnimationAndFinalize()
    {
        CancelTempStrikeoutAnimation();
        StopDeveloperHoldTimer();
        bool wasDeveloperActive = _isDeveloperAnimating || _isDeveloperShowing || ReelPresenter.IsDeveloperChoreographyActive;
        _isDeveloperAnimating = false;
        _isDeveloperShowing = false;
        _developerTapTimestampsUtc.Clear();

        bool abortedMidSpin = false;
        if (_rollService.IsRolling)
        {
            _rollService.CancelRolling();
            abortedMidSpin = true;
        }

        Interlocked.Increment(ref _drawGeneration);

        if (wasDeveloperActive)
        {
            _isRevealing = false;
            bool isEmpty = _rollService.NameCount == 0;
            ReelPresenter.ForceCompleteTo(string.Empty);
            ShowStaticDisplay(isEmpty ? EmptyPoolDisplayText : InitialDisplayText, isEmptyState: isEmpty);
        }
        else if (abortedMidSpin)
        {
            _isRevealing = false;
            string restored = string.IsNullOrWhiteSpace(_preRollDisplayName) ? InitialDisplayText : _preRollDisplayName;
            ReelPresenter.ForceCompleteTo(string.Empty);
            ShowStaticDisplay(restored, isEmptyState: _rollService.NameCount == 0 && restored == EmptyPoolDisplayText);
        }
        else if (_isRevealing || ReelPresenter.IsBusy)
        {
            _isRevealing = false;
            string settled = !string.IsNullOrWhiteSpace(_rollService.CurrentName)
                ? _rollService.CurrentName
                : _currentDisplayName;
            ShowStaticDisplay(settled, isEmptyState: _rollService.NameCount == 0 && settled == EmptyPoolDisplayText);
        }

        UpdateActionButtonState(ActionButtonVisualState.Ready);
    }

}
