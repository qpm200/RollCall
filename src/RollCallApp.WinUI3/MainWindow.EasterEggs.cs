using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using RollCallCore;

namespace RollCallApp.WinUI3;

public sealed partial class MainWindow : Window
{
    private void OnNameCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_isClosed || _isSecondaryWindowOpen || _rollService.IsRolling || _isRevealing || _isDeveloperAnimating)
        {
            return;
        }

        if (_isDeveloperShowing)
        {
            BeginDeveloperRollBack();
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        _developerTapTimestampsUtc.RemoveAll(t => nowUtc - t > DeveloperEasterEggTapWindow);
        _developerTapTimestampsUtc.Add(nowUtc);

        if (_developerTapTimestampsUtc.Count < DeveloperEasterEggTapCount)
        {
            return;
        }

        _developerTapTimestampsUtc.Clear();
        StartDeveloperEasterEgg();
    }

    private void StartDeveloperEasterEgg()
    {
        if (_isClosed)
        {
            return;
        }

        CancelTempStrikeoutAnimation();
        StopDeveloperHoldTimer();
        _developerTapTimestampsUtc.Clear();

        if (ShouldUseReelAnimation)
        {
            _isDeveloperAnimating = true;
            _isDeveloperShowing = false;
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
            UpdateActionButtonState(ActionButtonVisualState.Revealing);
            ReelPresenter.StartDeveloperEasterEgg();
        }
        else
        {
            _isDeveloperAnimating = false;
            _isDeveloperShowing = true;
            ShowStaticDisplay(DeveloperEasterEggDisplayText);
            UpdateActionButtonState(ActionButtonVisualState.Ready);
            StartDeveloperHoldTimer();
        }
    }

    private void OnDeveloperChoreographyCompleted(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _isDeveloperAnimating = false;
        _isDeveloperShowing = true;
        _currentDisplayName = DeveloperEasterEggDisplayText;
        DisplayNameText.Text = DeveloperEasterEggDisplayText;
        _developerTapTimestampsUtc.Clear();
        UpdateActionButtonState(ActionButtonVisualState.Ready);
        StartDeveloperHoldTimer();
    }

    private void StartDeveloperHoldTimer()
    {
        StopDeveloperHoldTimer();
        _developerHoldTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Motion.SlotReelPhysics.DeveloperHoldDurationSeconds)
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
        if (_isClosed || !_isDeveloperShowing)
        {
            return;
        }

        BeginDeveloperRollBack();
    }

    private void BeginDeveloperRollBack()
    {
        StopDeveloperHoldTimer();
        if (_isClosed || !_isDeveloperShowing)
        {
            return;
        }

        _isDeveloperShowing = false;
        _developerTapTimestampsUtc.Clear();
        bool isEmpty = _rollService.NameCount == 0;
        string targetText = isEmpty ? EmptyPoolDisplayText : InitialDisplayText;

        if (ShouldUseReelAnimation && ReelPresenter.IsDeveloperShowing)
        {
            _isDeveloperAnimating = true;
            UpdateActionButtonState(ActionButtonVisualState.Revealing);
            ReelPresenter.StartDeveloperRollBack(InitialDisplayText, returnToEmptyState: isEmpty);
        }
        else
        {
            ShowStaticDisplay(targetText, isEmptyState: isEmpty);
            UpdateActionButtonState(ActionButtonVisualState.Ready);
        }
    }

    private void OnDeveloperRollBackCompleted(object? sender, bool returnToEmpty)
    {
        if (_isClosed)
        {
            return;
        }

        _isDeveloperAnimating = false;
        _isDeveloperShowing = false;
        bool isEmpty = _rollService.NameCount == 0 || returnToEmpty;
        if (isEmpty)
        {
            ShowStaticDisplay(EmptyPoolDisplayText, isEmptyState: true);
        }
        else
        {
            _currentDisplayName = InitialDisplayText;
            DisplayNameText.Text = InitialDisplayText;
            DisplayNameText.FontSize = 35;
            EmptyRosterOverlay.Visibility = Visibility.Collapsed;
            DisplayNameText.Visibility = Visibility.Collapsed;
            ReelPresenter.Visibility = Visibility.Visible;
        }

        UpdateActionButtonState(ActionButtonVisualState.Ready);
    }

    /// <summary>
    /// Silently synchronizes both the easter egg flag and lesson lifecycle with ChenEasterEggSchedule:
    /// open and track the period's LessonId during class hours, close and commit the lesson
    /// during breaks/after school/Sunday, without showing any visible indicator on screen.
    /// </summary>
    private void ApplyChenEasterEggScheduleFromClock()
    {
        if (_isClosed || _rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        bool stateChanged = false;
        if (ChenEasterEggSchedule.TryGetActiveLessonId(DateTime.Now, out string lessonId))
        {
            if (!statsProvider.IsChenEasterEggEnabled)
            {
                statsProvider.SetChenEasterEggEnabled(true);
                stateChanged = true;
            }

            if (statsProvider.BeginLesson(lessonId))
            {
                stateChanged = true;
            }
        }
        else
        {
            if (statsProvider.EndLesson())
            {
                stateChanged = true;
            }

            if (statsProvider.IsChenEasterEggEnabled)
            {
                statsProvider.SetChenEasterEggEnabled(false);
                stateChanged = true;
            }
        }

        if (stateChanged)
        {
            EnqueueWeightStateSave();
        }
    }

    /// <summary>
    /// Re-checks the timetable every 30 seconds so a session that runs across a window
    /// boundary silently commits/opens lesson windows at the right minute.
    /// </summary>
    private void StartChenEasterEggScheduleTimer()
    {
        if (_easterEggScheduleTimer != null)
        {
            return;
        }

        _easterEggScheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _easterEggScheduleTimer.Tick += OnChenEasterEggScheduleTimerTick;
        _easterEggScheduleTimer.Start();
    }

    private void OnChenEasterEggScheduleTimerTick(object? sender, object e)
    {
        if (_isClosed)
        {
            _easterEggScheduleTimer?.Stop();
            return;
        }

        ApplyChenEasterEggScheduleFromClock();
    }

}
