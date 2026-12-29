#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using RollCallApp.WinUI3.Helpers;
using RollCallCore;

namespace RollCallApp.WinUI3.ViewModels;

internal enum SessionActionButtonState
{
    Ready,
    Rolling,
    Revealing
}

internal enum RollToggleOutcomeKind
{
    IgnoredBusy,
    StartRolling,
    StopWithReveal,
    StopImmediate,
    EmptyRosterAlert,
    RoundExhausted
}

internal enum CardTapOutcomeKind
{
    None,
    TriggerDeveloperEgg,
    RollBackDeveloper
}

internal sealed record RollCallUiState(
    SessionActionButtonState ActionButtonState,
    string DisplayName,
    bool IsEmptyPool,
    bool DrawAndExcludeMode,
    string TempExcludeButtonText,
    bool CanTempExclude,
    bool CanTempReset);

internal sealed record InitialLoadOutcome(
    bool RosterLoadedOk,
    string? RosterError,
    bool WeightLoadedOk,
    bool WeightCorruptBackedUp,
    string? WeightError,
    string[] ActiveNames,
    RollCallUiState UiState);

internal sealed record FontMetricsReloadOutcome(
    bool Reloaded,
    string[] ActiveNames,
    bool ShouldShowEmptyState,
    bool ShouldShowInitialState,
    RollCallUiState UiState);

internal sealed record RollToggleOutcome(
    RollToggleOutcomeKind Kind,
    string DisplayText,
    bool ClearedDeveloperShow,
    RollCallUiState UiState);

internal sealed record TempExcludeOutcome(
    bool Succeeded,
    int RemainingCount,
    string NextDisplayText,
    RollCallUiState UiState);

internal sealed record RosterApplyOutcome(
    RosterEntry[] EntriesToSave,
    string[] ActiveNames,
    bool ShowEmptyState,
    bool ResetDisplayToInitial,
    bool ClearEmptyToolTip,
    RollCallUiState UiState);

internal sealed record RosterSaveOutcome(
    bool SavedToPrimary,
    bool SavedToFallback,
    string ActiveRosterPath,
    string? NoticeTip,
    string? ModalErrorMessage);

/// <summary>
/// Pure-C# UI-independent coordinator owning all RollCall session state,
/// draw/reveal/exclusion state transitions, timetable easter egg sync,
/// and roster/weight persistence orchestration.
/// Kept compatible with net6.0 linked compilation in RollCallCore.Tests.
/// </summary>
internal sealed class RollCallSessionController
{
    public const string InitialDisplayText = "准备点名";
    public const string RoundExhaustedDisplayText = "本轮已抽完";
    public const string EmptyPoolDisplayText = "暂无可抽";
    public const string DeveloperEasterEggDisplayText = "开发者：陈消元";
    public const int DeveloperEasterEggTapCount = 5;
    public static readonly TimeSpan DeveloperEasterEggTapWindow = TimeSpan.FromSeconds(3);

    public static readonly string[] DefaultStudents = new[]
    {
        "张三", "李四", "王五", "赵六", "钱七", "孙八", "周九", "吴十"
    };

    private readonly IRollCallService _rollService;
    private readonly IRosterStore _rosterStore;
    private readonly IWeightStateStore _weightStateStore;
    private readonly AsyncWeightStateWriter _weightStateWriter;
    private readonly Action<string, string, Exception?>? _log;
    private readonly List<DateTime> _developerTapTimestampsUtc = new();

    private string _rosterFilePath;
    private string _fontMetricsFilePath;
    private DateTime _lastFontMetricsWriteUtc = DateTime.MinValue;
    private Encoding _rosterEncoding = new UTF8Encoding(false);
    private string _rosterNewLine = "\r\n";
    private bool _rosterFileExists;
    private bool _rosterReadBlocked;
    private bool _weightReadBlocked;

    private string _currentDisplayName = InitialDisplayText;
    private string _preRollDisplayName = InitialDisplayText;
    private long _drawGeneration;
    private volatile bool _isRevealing;
    private bool _isDeveloperAnimating;
    private bool _isDeveloperShowing;
    private bool _showingRemainingOnExcludeButton;

    public RollCallSessionController(
        IRollCallService rollService,
        IRosterStore rosterStore,
        IWeightStateStore weightStateStore,
        AsyncWeightStateWriter weightStateWriter,
        string initialRosterPath,
        string initialFontMetricsPath,
        Action<string, string, Exception?>? log = null)
    {
        _rollService = rollService ?? throw new ArgumentNullException(nameof(rollService));
        _rosterStore = rosterStore ?? throw new ArgumentNullException(nameof(rosterStore));
        _weightStateStore = weightStateStore ?? throw new ArgumentNullException(nameof(weightStateStore));
        _weightStateWriter = weightStateWriter ?? throw new ArgumentNullException(nameof(weightStateWriter));
        _rosterFilePath = initialRosterPath ?? throw new ArgumentNullException(nameof(initialRosterPath));
        _fontMetricsFilePath = initialFontMetricsPath ?? string.Empty;
        _log = log;
    }

    public IRollCallService RollService => _rollService;
    public string RosterFilePath => _rosterFilePath;
    public bool RosterFileExists => _rosterFileExists;
    public bool RosterReadBlocked => _rosterReadBlocked;
    public bool WeightReadBlocked => _weightReadBlocked;
    public string WeightStatePath => _weightStateWriter.CurrentPath;
    public string CurrentDisplayName => _currentDisplayName;
    public string PreRollDisplayName => _preRollDisplayName;
    public long CurrentDrawGeneration => Interlocked.Read(ref _drawGeneration);
    public bool IsRolling => _rollService.IsRolling;
    public bool IsRevealing => _isRevealing;
    public bool IsDeveloperAnimating => _isDeveloperAnimating;
    public bool IsDeveloperShowing => _isDeveloperShowing;
    public bool IsBusy => _rollService.IsRolling || _isRevealing || _isDeveloperAnimating;
    public bool ShowingRemainingOnExcludeButton => _showingRemainingOnExcludeButton;
    public int ActiveNameCount => _rollService.NameCount;
    public int TotalRosterCount => _rollService.TotalRosterCount;

    public bool DrawAndExcludeMode
    {
        get => _rollService is IRollCallStatsProvider sp && sp.DrawAndExcludeMode;
        set
        {
            if (_rollService is IRollCallStatsProvider sp)
            {
                sp.DrawAndExcludeMode = value;
            }
        }
    }

    public int RemainingPoolCount =>
        _rollService is IRollCallStatsProvider sp ? sp.RemainingPoolCount : _rollService.NameCount;

    public string[] GetActivePoolNames()
    {
        return _rollService.GetRoster()
            .Where(e => !e.IsExcluded && !string.IsNullOrWhiteSpace(e.Name))
            .Select(e => e.Name)
            .ToArray();
    }

    public RosterEntry[] GetRosterSnapshot() => _rollService.GetRoster();

    public (LeaderboardItem[] Items, int TotalDraws) GetLeaderboardSnapshot()
    {
        if (_rollService is IRollCallStatsProvider sp)
        {
            return (sp.GetLeaderboard(), sp.TotalDrawCount);
        }

        return (Array.Empty<LeaderboardItem>(), 0);
    }

    public (LeaderboardItem[] Items, int TotalDraws) ResetDrawStatistics()
    {
        if (_rollService is not IRollCallStatsProvider sp)
        {
            return (Array.Empty<LeaderboardItem>(), 0);
        }

        sp.ResetWeightState();
        EnqueueWeightStateSave();
        return (sp.GetLeaderboard(), sp.TotalDrawCount);
    }

    public InitialLoadOutcome LoadInitialState(DateTime? initialLocalNow = null)
    {
        RosterFileData fileData;
        bool loadedOk = true;
        string? readError = null;
        if (_rosterStore is TextFileNameLoader strictLoader)
        {
            loadedOk = strictLoader.TryLoadRoster(_rosterFilePath, out fileData, out readError);
        }
        else
        {
            fileData = _rosterStore.LoadRoster(_rosterFilePath);
        }

        _rosterEncoding = fileData.DetectedEncoding;
        _rosterNewLine = fileData.NewLine;
        _rosterFileExists = fileData.FileExists;
        _rosterReadBlocked = !loadedOk;

        if (loadedOk && fileData.Entries.Length > 0)
        {
            _rollService.LoadRoster(fileData.Entries);
        }

        if (loadedOk && _rollService.TotalRosterCount == 0)
        {
            _rollService.LoadNames(DefaultStudents);
        }

        ReloadFontMetricsIfChanged(force: true);
        (bool weightOk, bool weightCorrupt, string? weightErr) = LoadWeightStateFromDisk();

        if (initialLocalNow.HasValue)
        {
            ApplyChenEasterEggSchedule(initialLocalNow.Value);
        }

        if (!loadedOk || _rollService.NameCount == 0)
        {
            _currentDisplayName = EmptyPoolDisplayText;
        }
        else
        {
            _currentDisplayName = InitialDisplayText;
        }

        return new InitialLoadOutcome(
            loadedOk,
            readError,
            weightOk,
            weightCorrupt,
            weightErr,
            GetActivePoolNames(),
            ComputeUiState());
    }

    public FontMetricsReloadOutcome ReloadFontMetricsIfChanged(bool force = false)
    {
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            return new FontMetricsReloadOutcome(false, GetActivePoolNames(), false, false, ComputeUiState());
        }

        try
        {
            DateTime currentWriteUtc = string.IsNullOrWhiteSpace(_fontMetricsFilePath)
                ? DateTime.MinValue
                : FontMetricsFilterLoader.GetLastWriteUtcOrMin(_fontMetricsFilePath);
            if (!force && currentWriteUtc == _lastFontMetricsWriteUtc)
            {
                return new FontMetricsReloadOutcome(false, GetActivePoolNames(), false, false, ComputeUiState());
            }

            _lastFontMetricsWriteUtc = currentWriteUtc;
            FontMetricsFilterData filter = string.IsNullOrWhiteSpace(_fontMetricsFilePath)
                ? FontMetricsFilterData.Empty
                : FontMetricsFilterLoader.Load(_fontMetricsFilePath);
            statsProvider.ApplyFontMetricsFilter(filter);

            bool showEmpty = false;
            bool showInitial = false;
            if (!_rollService.IsRolling && !_isRevealing && !_isDeveloperAnimating && !_isDeveloperShowing && !_rosterReadBlocked)
            {
                if (_rollService.NameCount == 0)
                {
                    _currentDisplayName = EmptyPoolDisplayText;
                    showEmpty = true;
                }
                else if (_currentDisplayName == EmptyPoolDisplayText)
                {
                    _currentDisplayName = InitialDisplayText;
                    showInitial = true;
                }
            }

            return new FontMetricsReloadOutcome(true, GetActivePoolNames(), showEmpty, showInitial, ComputeUiState());
        }
        catch (Exception ex)
        {
            _log?.Invoke("SessionController.FontMetrics", $"Failed to reload font-metrics filter from '{_fontMetricsFilePath}'.", ex);
            return new FontMetricsReloadOutcome(false, GetActivePoolNames(), false, false, ComputeUiState());
        }
    }

    public bool CanTemporarilyExcludeCurrentWinner()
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

    public RollCallUiState ComputeUiState()
    {
        SessionActionButtonState actionState = _rollService.IsRolling
            ? SessionActionButtonState.Rolling
            : ((_isRevealing || _isDeveloperAnimating) ? SessionActionButtonState.Revealing : SessionActionButtonState.Ready);
        bool busy = _rollService.IsRolling || _isRevealing || _isDeveloperAnimating;

        string excludeText = "划掉";
        bool canExclude = false;
        bool canReset = false;

        if (_rollService is IRollCallStatsProvider statsProvider)
        {
            int remaining = statsProvider.RemainingPoolCount;
            canReset = !busy && statsProvider.TemporarilyExcludedCount > 0;
            if (_showingRemainingOnExcludeButton)
            {
                excludeText = $"剩余{remaining}人";
                canExclude = false;
            }
            else
            {
                excludeText = "划掉";
                canExclude = !busy && CanTemporarilyExcludeCurrentWinner();
            }
        }

        bool isEmptyPool = _rollService.NameCount == 0 && _currentDisplayName == EmptyPoolDisplayText;
        return new RollCallUiState(
            actionState,
            _currentDisplayName,
            isEmptyPool,
            DrawAndExcludeMode,
            excludeText,
            canExclude,
            canReset);
    }

    public void SetDisplayNameFromCore(string name)
    {
        _currentDisplayName = name;
    }

    public void SetStaticDisplayState(string text)
    {
        _currentDisplayName = text;
    }

    public string? LastStagedWinner { get; private set; }

    public RollToggleOutcome ToggleRolling(
        Func<string, bool> shouldRevealWinnerWithReels,
        bool stageWinnerForDial = false)
    {
        if (_isRevealing || _isDeveloperAnimating)
        {
            return new RollToggleOutcome(RollToggleOutcomeKind.IgnoredBusy, _currentDisplayName, false, ComputeUiState());
        }

        bool clearedDevShow = _isDeveloperShowing;
        if (clearedDevShow)
        {
            _isDeveloperShowing = false;
            _developerTapTimestampsUtc.Clear();
        }

        if (_rollService.IsRolling)
        {
            LastStagedWinner = null;
            _rollService.StopRolling();
            EnqueueWeightStateSave();
            Interlocked.Increment(ref _drawGeneration);

            string winner = string.IsNullOrWhiteSpace(_rollService.CurrentName)
                ? InitialDisplayText
                : _rollService.CurrentName;
            bool revealWithReels = shouldRevealWinnerWithReels(winner);

            if (revealWithReels)
            {
                _isRevealing = true;
                _currentDisplayName = winner;
                return new RollToggleOutcome(RollToggleOutcomeKind.StopWithReveal, winner, clearedDevShow, ComputeUiState());
            }

            _isRevealing = false;
            _currentDisplayName = winner;
            if (DrawAndExcludeMode)
            {
                _showingRemainingOnExcludeButton = true;
            }

            return new RollToggleOutcome(RollToggleOutcomeKind.StopImmediate, winner, clearedDevShow, ComputeUiState());
        }

        ReloadFontMetricsIfChanged();

        if (_rollService.NameCount == 0)
        {
            return new RollToggleOutcome(RollToggleOutcomeKind.EmptyRosterAlert, EmptyPoolDisplayText, clearedDevShow, ComputeUiState());
        }

        if (_rollService is IRollCallStatsProvider statsProvider && statsProvider.RemainingPoolCount == 0)
        {
            _showingRemainingOnExcludeButton = true;
            _currentDisplayName = RoundExhaustedDisplayText;
            return new RollToggleOutcome(RollToggleOutcomeKind.RoundExhausted, RoundExhaustedDisplayText, clearedDevShow, ComputeUiState());
        }

        // Starting a fresh draw resets 剩余X人 back to 划掉
        _showingRemainingOnExcludeButton = false;
        _preRollDisplayName = clearedDevShow ? InitialDisplayText : _currentDisplayName;
        Interlocked.Increment(ref _drawGeneration);
        if (stageWinnerForDial && _rollService is IPreDrawRollCallService preDrawService)
        {
            LastStagedWinner = preDrawService.StartRollingWithStagedWinner();
        }
        else
        {
            LastStagedWinner = null;
            _rollService.StartRolling();
        }

        return new RollToggleOutcome(RollToggleOutcomeKind.StartRolling, _currentDisplayName, clearedDevShow, ComputeUiState());
    }

    public bool CanFastForwardReveal => _isRevealing && !_isDeveloperAnimating;

    public RollCallUiState CompleteReveal()
    {
        _isRevealing = false;
        LastStagedWinner = null;
        if (DrawAndExcludeMode)
        {
            _showingRemainingOnExcludeButton = true;
        }

        return ComputeUiState();
    }

    public TempExcludeOutcome TryTemporarilyExcludeCurrentWinner()
    {
        if (_rollService.IsRolling || _isRevealing || _isDeveloperAnimating || _isDeveloperShowing)
        {
            return new TempExcludeOutcome(false, RemainingPoolCount, _currentDisplayName, ComputeUiState());
        }

        if (_rollService is not IRollCallStatsProvider statsProvider || !CanTemporarilyExcludeCurrentWinner())
        {
            return new TempExcludeOutcome(false, RemainingPoolCount, _currentDisplayName, ComputeUiState());
        }

        if (!statsProvider.TemporarilyExclude(_currentDisplayName))
        {
            return new TempExcludeOutcome(false, statsProvider.RemainingPoolCount, _currentDisplayName, ComputeUiState());
        }

        _showingRemainingOnExcludeButton = true;
        int remaining = statsProvider.RemainingPoolCount;
        string nextDisplay = remaining == 0 ? RoundExhaustedDisplayText : InitialDisplayText;
        return new TempExcludeOutcome(true, remaining, nextDisplay, ComputeUiState());
    }

    public void CommitTempStrikeoutDisplay(string nextDisplay)
    {
        _currentDisplayName = nextDisplay;
    }

    public RollCallUiState ResetTemporaryExclusions()
    {
        if (_rollService is IRollCallStatsProvider statsProvider)
        {
            statsProvider.ResetTemporaryExclusions();
        }

        _showingRemainingOnExcludeButton = false;
        if (_rollService.NameCount > 0)
        {
            _currentDisplayName = InitialDisplayText;
        }

        return ComputeUiState();
    }

    public CardTapOutcomeKind RegisterNameCardTap(DateTime utcNow)
    {
        if (_rollService.IsRolling || _isRevealing || _isDeveloperAnimating)
        {
            return CardTapOutcomeKind.None;
        }

        if (_isDeveloperShowing)
        {
            return CardTapOutcomeKind.RollBackDeveloper;
        }

        _developerTapTimestampsUtc.RemoveAll(t => utcNow - t > DeveloperEasterEggTapWindow);
        _developerTapTimestampsUtc.Add(utcNow);
        if (_developerTapTimestampsUtc.Count < DeveloperEasterEggTapCount)
        {
            return CardTapOutcomeKind.None;
        }

        _developerTapTimestampsUtc.Clear();
        return CardTapOutcomeKind.TriggerDeveloperEgg;
    }

    public void BeginDeveloperEgg(bool animated)
    {
        _developerTapTimestampsUtc.Clear();
        if (animated)
        {
            _isDeveloperAnimating = true;
            _isDeveloperShowing = false;
        }
        else
        {
            _isDeveloperAnimating = false;
            _isDeveloperShowing = true;
            _currentDisplayName = DeveloperEasterEggDisplayText;
        }
    }

    public RollCallUiState CompleteDeveloperChoreography()
    {
        _isDeveloperAnimating = false;
        _isDeveloperShowing = true;
        _currentDisplayName = DeveloperEasterEggDisplayText;
        _developerTapTimestampsUtc.Clear();
        return ComputeUiState();
    }

    public (bool ReturnToEmpty, string TargetText) BeginDeveloperRollBack()
    {
        if (!_isDeveloperShowing)
        {
            return (false, _currentDisplayName);
        }

        _isDeveloperShowing = false;
        _developerTapTimestampsUtc.Clear();
        bool isEmpty = _rollService.NameCount == 0;
        string targetText = isEmpty ? EmptyPoolDisplayText : InitialDisplayText;
        return (isEmpty, targetText);
    }

    public void SetDeveloperAnimating(bool value)
    {
        _isDeveloperAnimating = value;
    }

    public RollCallUiState CompleteDeveloperRollBack(bool returnToEmpty)
    {
        _isDeveloperAnimating = false;
        _isDeveloperShowing = false;
        bool isEmpty = _rollService.NameCount == 0 || returnToEmpty;
        _currentDisplayName = isEmpty ? EmptyPoolDisplayText : InitialDisplayText;
        return ComputeUiState();
    }

    public bool ApplyChenEasterEggSchedule(DateTime localNow)
    {
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            return false;
        }

        bool stateChanged = false;
        if (ChenEasterEggSchedule.TryGetActiveLessonId(localNow, out string lessonId))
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

        return stateChanged;
    }

    public (bool HadDeveloperActive, bool AbortedMidSpin, bool WasRevealing, RollCallUiState UiState) CancelActiveDrawAndSettle(bool presenterBusy)
    {
        bool wasDeveloperActive = _isDeveloperAnimating || _isDeveloperShowing;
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

        bool wasRevealing = _isRevealing || presenterBusy;
        _isRevealing = false;

        if (wasDeveloperActive)
        {
            _currentDisplayName = _rollService.NameCount == 0 ? EmptyPoolDisplayText : InitialDisplayText;
        }
        else if (abortedMidSpin)
        {
            _currentDisplayName = string.IsNullOrWhiteSpace(_preRollDisplayName) ? InitialDisplayText : _preRollDisplayName;
        }
        else if (wasRevealing)
        {
            _currentDisplayName = !string.IsNullOrWhiteSpace(_rollService.CurrentName)
                ? _rollService.CurrentName
                : _currentDisplayName;
        }

        return (wasDeveloperActive, abortedMidSpin, wasRevealing, ComputeUiState());
    }

    public RosterApplyOutcome ApplyRosterEdits(
        RosterEntry[] updated,
        bool importedNewRoster,
        bool usedExcludeAll,
        Action<string>? backupToBak = null)
    {
        RosterEntry[] mergedToSave = updated;
        if (_rollService is IRollCallStatsProvider statsProvider)
        {
            mergedToSave = importedNewRoster
                ? updated
                : statsProvider.MergeVisibleEditsWithHiddenEntries(updated);

            if (importedNewRoster)
            {
                backupToBak?.Invoke(_rosterFilePath);
                statsProvider.ApplyImportedRoster(mergedToSave);
                _showingRemainingOnExcludeButton = false;
            }
            else
            {
                _rollService.LoadRoster(mergedToSave);
                statsProvider.NotifyRosterSelectionEdit(
                    _rollService.NameCount,
                    _rollService.TotalRosterCount,
                    usedExcludeAll);
            }
        }
        else
        {
            _rollService.LoadRoster(mergedToSave);
        }

        if (importedNewRoster)
        {
            _rosterReadBlocked = false;
            ReloadFontMetricsIfChanged(force: true);
        }

        bool showEmpty = _rollService.NameCount == 0;
        bool resetToInitial = false;
        bool clearToolTip = false;
        if (showEmpty)
        {
            _currentDisplayName = EmptyPoolDisplayText;
        }
        else if (importedNewRoster ||
                 _currentDisplayName == EmptyPoolDisplayText ||
                 (_currentDisplayName != InitialDisplayText &&
                  _currentDisplayName != RoundExhaustedDisplayText &&
                  !_rollService.GetRoster().Any(entry => !entry.IsExcluded && entry.Name == _currentDisplayName)))
        {
            _currentDisplayName = InitialDisplayText;
            resetToInitial = true;
            clearToolTip = true;
        }

        return new RosterApplyOutcome(
            mergedToSave,
            GetActivePoolNames(),
            showEmpty,
            resetToInitial,
            clearToolTip,
            ComputeUiState());
    }

    public RosterSaveOutcome SaveRosterWithFallback(
        RosterEntry[] updated,
        string exeRosterPath,
        string localFallbackPath,
        Func<string, string> weightPathForRoster)
    {
        try
        {
            _rosterStore.SaveRoster(_rosterFilePath, updated, _rosterEncoding, _rosterNewLine);
            _rosterFileExists = true;
            return new RosterSaveOutcome(true, false, _rosterFilePath, null, null);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            string? fallbackErr = null;
            if (string.Equals(_rosterFilePath, exeRosterPath, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(localFallbackPath))
            {
                try
                {
                    _rosterStore.SaveRoster(localFallbackPath, updated, _rosterEncoding, _rosterNewLine);
                    _rosterFilePath = localFallbackPath;
                    _rosterFileExists = true;
                    _weightStateWriter.UpdatePath(weightPathForRoster(localFallbackPath));
                    EnqueueWeightStateSave();
                    return new RosterSaveOutcome(
                        false,
                        true,
                        localFallbackPath,
                        $"安装目录只读，名单已保存至：{localFallbackPath}",
                        null);
                }
                catch (Exception fbEx)
                {
                    _log?.Invoke("SessionController.SaveRoster", $"Fallback save to '{localFallbackPath}' failed.", fbEx);
                    fallbackErr = fbEx.Message;
                }
            }

            _log?.Invoke("SessionController.SaveRoster", $"Failed to save roster to '{_rosterFilePath}'.", ex);
            string errMsg = fallbackErr is null
                ? $"名册已在当前会话生效，但写回文件失败：{ex.Message}"
                : $"名册已在当前会话生效，但写回原目录与用户目录均失败：{ex.Message}；回退失败：{fallbackErr}";
            return new RosterSaveOutcome(false, false, _rosterFilePath, errMsg, errMsg);
        }
    }

    public void EnqueueWeightStateSave()
    {
        if (_weightReadBlocked || _rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        _weightStateWriter.EnqueueSave(statsProvider.ExportWeightState());
    }

    public void FlushWeightStateSave()
    {
        if (_weightReadBlocked || _rollService is not IRollCallStatsProvider statsProvider)
        {
            return;
        }

        _weightStateWriter.Flush(statsProvider.ExportWeightState());
    }

    private (bool LoadedOk, bool CorruptBackedUp, string? ErrorMessage) LoadWeightStateFromDisk()
    {
        if (_rollService is not IRollCallStatsProvider statsProvider)
        {
            return (true, false, null);
        }

        try
        {
            if (_weightStateStore is JsonWeightStateStore strictStore)
            {
                bool loadedOk = strictStore.TryLoad(
                    _weightStateWriter.CurrentPath,
                    out DynamicWeightSnapshot snapshot,
                    out bool corruptBackedUp,
                    out string? errorMessage);
                if (!loadedOk)
                {
                    _weightReadBlocked = true;
                    return (false, corruptBackedUp, errorMessage);
                }

                _weightReadBlocked = false;
                statsProvider.ImportWeightState(snapshot);
                return (true, corruptBackedUp, errorMessage);
            }

            DynamicWeightSnapshot fallbackSnapshot = _weightStateStore.Load(_weightStateWriter.CurrentPath);
            statsProvider.ImportWeightState(fallbackSnapshot);
            return (true, false, null);
        }
        catch (Exception ex)
        {
            _log?.Invoke("SessionController.WeightLoad", $"Failed to load weight state from '{_weightStateWriter.CurrentPath}'.", ex);
            return (false, false, ex.Message);
        }
    }
}
