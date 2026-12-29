using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
#if NET9_0_OR_GREATER
using System.Threading.Tasks;
#else
using System.Timers;
#endif

namespace RollCallCore
{
    public class MemoryRollCallService : IRollCallService, IRollCallStatsProvider, IPreDrawRollCallService
    {
#if NET9_0_OR_GREATER
        private readonly Lock _syncLock = new();
        private readonly Lock _emitLock = new();
        private RollingSession _rollingSession;
        private long _sessionId;
#else
        private readonly object _syncLock = new object();
        private readonly object _emitLock = new object();
        private System.Timers.Timer _timer;
        private long _sessionId;
#endif
        private readonly Random _random;
        private readonly Func<DateTime> _utcNowProvider;
        private readonly DynamicWeightEngine _weightEngine = new DynamicWeightEngine();
        private readonly HashSet<string> _temporarilyExcluded = new HashSet<string>(StringComparer.Ordinal);
        private List<RosterEntry> _rawRoster = new List<RosterEntry>();
        private List<RosterEntry> _roster = new List<RosterEntry>();
        private List<string> _names = new List<string>();
        private FontMetricsFilterData _fontFilter = FontMetricsFilterData.Empty;
        private bool _drawAndExcludeMode;
        private string _currentName = string.Empty;
        private bool _isRolling;
        private bool _disposed;
        private long _stagedSessionId;
        private string _stagedWinner;
        private DynamicWeightSnapshot _stagedPostSnapshot;

        public MemoryRollCallService() : this(null, null)
        {
        }

        public MemoryRollCallService(Random random) : this(random, null)
        {
        }

        public MemoryRollCallService(Random random, Func<DateTime> utcNowProvider)
        {
#if NET9_0_OR_GREATER
            _random = random ?? Random.Shared;
#else
            _random = random ?? new Random();
#endif
            _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
        }

        public bool IsRolling
        {
            get
            {
                lock (_syncLock)
                {
                    return _isRolling;
                }
            }
        }

        public int NameCount
        {
            get
            {
                lock (_syncLock)
                {
                    return _names.Count;
                }
            }
        }

        public int TotalRosterCount
        {
            get
            {
                lock (_syncLock)
                {
                    return _roster.Count;
                }
            }
        }

        public string CurrentName
        {
            get
            {
                lock (_syncLock)
                {
                    return _currentName;
                }
            }
        }

        public int TotalDrawCount
        {
            get
            {
                lock (_syncLock)
                {
                    return _weightEngine.TotalDraws;
                }
            }
        }

        public bool DrawAndExcludeMode
        {
            get
            {
                lock (_syncLock)
                {
                    return _drawAndExcludeMode;
                }
            }
            set
            {
                lock (_syncLock)
                {
                    _drawAndExcludeMode = value;
                }
            }
        }

        public int RemainingPoolCount
        {
            get
            {
                lock (_syncLock)
                {
                    return CountRemainingPoolLocked();
                }
            }
        }

        public int TemporarilyExcludedCount
        {
            get
            {
                lock (_syncLock)
                {
                    return _temporarilyExcluded.Count;
                }
            }
        }

        public event Action<string> NameChanged;

        public void LoadNames(IEnumerable<string> names)
        {
            IEnumerable<RosterEntry> entries = (names ?? Enumerable.Empty<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => new RosterEntry(n, false));
            LoadRoster(entries);
        }

        public void LoadRoster(IEnumerable<RosterEntry> entries)
        {
            List<RosterEntry> normalizedRaw = NormalizeRawEntries(entries);

#if NET9_0_OR_GREATER
            RollingSession sessionToCancel = null;
            lock (_syncLock)
            {
                _rawRoster = normalizedRaw;
                _currentName = string.Empty;
                RebuildVisibleRosterLocked();
                if (CountRemainingPoolLocked() == 0 && _isRolling)
                {
                    _isRolling = false;
                    Interlocked.Increment(ref _sessionId);
                    sessionToCancel = _rollingSession;
                    _rollingSession = null;
                }
            }

            sessionToCancel?.Cancel();
#else
            lock (_syncLock)
            {
                _rawRoster = normalizedRaw;
                _currentName = string.Empty;
                RebuildVisibleRosterLocked();
                if (CountRemainingPoolLocked() == 0 && _isRolling)
                {
                    _isRolling = false;
                    Interlocked.Increment(ref _sessionId);
                    DisposeTimerLocked();
                }
            }
#endif
        }

        public bool IsTemporarilyExcluded(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            lock (_syncLock)
            {
                return _temporarilyExcluded.Contains(name.Trim());
            }
        }

        public bool TemporarilyExclude(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string trimmed = name.Trim();
            lock (_syncLock)
            {
                if (!_names.Contains(trimmed))
                {
                    return false;
                }

                return _temporarilyExcluded.Add(trimmed);
            }
        }

        public int ResetTemporaryExclusions()
        {
            lock (_syncLock)
            {
                int cleared = _temporarilyExcluded.Count;
                _temporarilyExcluded.Clear();
                return cleared;
            }
        }

        public void ApplyFontMetricsFilter(FontMetricsFilterData filter)
        {
            FontMetricsFilterData effective = filter ?? FontMetricsFilterData.Empty;
#if NET9_0_OR_GREATER
            RollingSession sessionToCancel = null;
            lock (_syncLock)
            {
                _fontFilter = effective;
                RebuildVisibleRosterLocked();
                if (CountRemainingPoolLocked() == 0 && _isRolling)
                {
                    _isRolling = false;
                    Interlocked.Increment(ref _sessionId);
                    sessionToCancel = _rollingSession;
                    _rollingSession = null;
                }
            }

            sessionToCancel?.Cancel();
#else
            lock (_syncLock)
            {
                _fontFilter = effective;
                RebuildVisibleRosterLocked();
                if (CountRemainingPoolLocked() == 0 && _isRolling)
                {
                    _isRolling = false;
                    Interlocked.Increment(ref _sessionId);
                    DisposeTimerLocked();
                }
            }
#endif
        }

        public RosterEntry[] MergeVisibleEditsWithHiddenEntries(IEnumerable<RosterEntry> editedVisibleEntries)
        {
            lock (_syncLock)
            {
                var merged = new List<RosterEntry>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                if (editedVisibleEntries != null)
                {
                    foreach (RosterEntry entry in editedVisibleEntries)
                    {
                        if (entry == null || string.IsNullOrWhiteSpace(entry.Name))
                        {
                            continue;
                        }

                        string trimmed = entry.Name.Trim();
                        if (IsBuiltInExcludedName(trimmed) || !seen.Add(trimmed))
                        {
                            continue;
                        }

                        merged.Add(new RosterEntry(trimmed, entry.IsExcluded));
                    }
                }

                if (_fontFilter != null && _fontFilter.ExcludedNames.Count > 0 && _rawRoster.Count > 0)
                {
                    for (int i = 0; i < _rawRoster.Count; i++)
                    {
                        RosterEntry raw = _rawRoster[i];
                        if (!_fontFilter.IsExcluded(raw.Name))
                        {
                            continue;
                        }

                        if (!seen.Add(raw.Name))
                        {
                            continue;
                        }

                        int insertAt = i <= merged.Count ? i : merged.Count;
                        merged.Insert(insertAt, new RosterEntry(raw.Name, raw.IsExcluded));
                    }
                }

                return merged.ToArray();
            }
        }

        public bool ApplyImportedRoster(IEnumerable<RosterEntry> importedEntries)
        {
            List<RosterEntry> normalizedRaw = NormalizeRawEntries(importedEntries);
            bool resetCounts;

#if NET9_0_OR_GREATER
            RollingSession sessionToCancel = null;
            lock (_syncLock)
            {
                List<string> previousVisibleNames = _roster.Select(e => e.Name).ToList();
                _rawRoster = normalizedRaw;
                _temporarilyExcluded.Clear();
                _currentName = string.Empty;
                RebuildVisibleRosterLocked();

                List<string> currentVisibleNames = _roster.Select(e => e.Name).ToList();
                resetCounts = _weightEngine.ResetCountsIfDifferentClass(previousVisibleNames, currentVisibleNames);
                _weightEngine.SyncRosterStudents(_names);
                _weightEngine.UpdateRosterContext(_names.Count, _roster.Count);

                if (CountRemainingPoolLocked() == 0 && _isRolling)
                {
                    _isRolling = false;
                    Interlocked.Increment(ref _sessionId);
                    sessionToCancel = _rollingSession;
                    _rollingSession = null;
                }
            }

            sessionToCancel?.Cancel();
#else
            lock (_syncLock)
            {
                List<string> previousVisibleNames = _roster.Select(e => e.Name).ToList();
                _rawRoster = normalizedRaw;
                _temporarilyExcluded.Clear();
                _currentName = string.Empty;
                RebuildVisibleRosterLocked();

                List<string> currentVisibleNames = _roster.Select(e => e.Name).ToList();
                resetCounts = _weightEngine.ResetCountsIfDifferentClass(previousVisibleNames, currentVisibleNames);
                _weightEngine.SyncRosterStudents(_names);
                _weightEngine.UpdateRosterContext(_names.Count, _roster.Count);

                if (CountRemainingPoolLocked() == 0 && _isRolling)
                {
                    _isRolling = false;
                    Interlocked.Increment(ref _sessionId);
                    DisposeTimerLocked();
                }
            }
#endif
            return resetCounts;
        }

        public static bool IsBuiltInExcludedName(string name)
        {
            return string.Equals((name ?? string.Empty).Trim(), "孙笑川", StringComparison.Ordinal);
        }

        private static List<RosterEntry> NormalizeRawEntries(IEnumerable<RosterEntry> entries)
        {
            var normalized = new List<RosterEntry>();
            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            if (entries != null)
            {
                foreach (RosterEntry raw in entries)
                {
                    if (raw == null || string.IsNullOrWhiteSpace(raw.Name))
                    {
                        continue;
                    }

                    string trimmed = raw.Name.Trim();
                    if (IsBuiltInExcludedName(trimmed) || !seenNames.Add(trimmed))
                    {
                        continue;
                    }

                    normalized.Add(new RosterEntry(trimmed, raw.IsExcluded));
                }
            }

            return normalized;
        }

        private void RebuildVisibleRosterLocked()
        {
            var visible = new List<RosterEntry>(_rawRoster.Count);
            var seenVisible = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _rawRoster.Count; i++)
            {
                RosterEntry raw = _rawRoster[i];
                if (_fontFilter != null && _fontFilter.IsExcluded(raw.Name))
                {
                    continue;
                }

                if (seenVisible.Add(raw.Name))
                {
                    visible.Add(new RosterEntry(raw.Name, raw.IsExcluded));
                }
            }

            bool hasActiveZeng = visible.Any(e => !e.IsExcluded && e.Name == "曾沛洋");
            bool hasAnyLuo = seenVisible.Contains("罗宇豪");
            bool luoFilteredOut = _fontFilter != null && _fontFilter.IsExcluded("罗宇豪");
            if (hasActiveZeng && !hasAnyLuo && !luoFilteredOut)
            {
                visible.Add(new RosterEntry("罗宇豪", false));
                seenVisible.Add("罗宇豪");
            }

            List<string> activeNames = visible
                .Where(e => !e.IsExcluded)
                .Select(e => e.Name)
                .ToList();

            _roster = visible;
            _names = activeNames;

            if (_temporarilyExcluded.Count > 0)
            {
                var activeSet = new HashSet<string>(activeNames, StringComparer.Ordinal);
                _temporarilyExcluded.RemoveWhere(n => !activeSet.Contains(n));
            }

            _weightEngine.SetReducedWeightNames(_fontFilter != null ? _fontFilter.ReducedWeightNames : null);
            _weightEngine.SyncRosterStudents(activeNames);
            _weightEngine.UpdateRosterContext(activeNames.Count, visible.Count);
            ClearStagedDrawLocked();
        }

        private int CountRemainingPoolLocked()
        {
            if (_names.Count == 0)
            {
                return 0;
            }

            if (_temporarilyExcluded.Count == 0)
            {
                return _names.Count;
            }

            int remaining = 0;
            for (int i = 0; i < _names.Count; i++)
            {
                if (!_temporarilyExcluded.Contains(_names[i]))
                {
                    remaining++;
                }
            }

            return remaining;
        }

        public RosterEntry[] GetRoster()
        {
            lock (_syncLock)
            {
                return _roster.ToArray();
            }
        }

        public LeaderboardItem[] GetLeaderboard()
        {
            lock (_syncLock)
            {
                return _weightEngine.GetLeaderboard(_roster);
            }
        }

        public DynamicWeightSnapshot ExportWeightState()
        {
            lock (_syncLock)
            {
                return _weightEngine.ExportSnapshot();
            }
        }

        public void ImportWeightState(DynamicWeightSnapshot snapshot)
        {
            lock (_syncLock)
            {
                ClearStagedDrawLocked();
                _weightEngine.ImportSnapshot(snapshot);
                _weightEngine.SetReducedWeightNames(_fontFilter != null ? _fontFilter.ReducedWeightNames : null);
                _weightEngine.SyncRosterStudents(_names);
                _weightEngine.UpdateRosterContext(_names.Count, _roster.Count);
            }
        }

        public void ResetWeightState()
        {
            lock (_syncLock)
            {
                ClearStagedDrawLocked();
                _weightEngine.Reset();
                _weightEngine.SetReducedWeightNames(_fontFilter != null ? _fontFilter.ReducedWeightNames : null);
                _weightEngine.SyncRosterStudents(_names);
                _weightEngine.UpdateRosterContext(_names.Count, _roster.Count);
            }
        }

        public DrawScenario CurrentScenario
        {
            get
            {
                lock (_syncLock)
                {
                    return _weightEngine.CurrentScenario;
                }
            }
        }

        public void ResetScenarioLearning()
        {
            lock (_syncLock)
            {
                _weightEngine.ResetScenarioLearning();
            }
        }

        public void NotifyRosterSelectionEdit(int activeCount, int totalRosterCount, bool usedExcludeAll)
        {
            lock (_syncLock)
            {
                _weightEngine.NotifyRosterSelectionEdit(activeCount, totalRosterCount, usedExcludeAll);
            }
        }

        public bool IsChenEasterEggEnabled
        {
            get
            {
                lock (_syncLock)
                {
                    return _weightEngine.IsChenEasterEggEnabled;
                }
            }
        }

        public bool ToggleChenEasterEgg()
        {
            lock (_syncLock)
            {
                bool next = !_weightEngine.IsChenEasterEggEnabled;
                _weightEngine.SetChenEasterEggEnabled(next);
                return next;
            }
        }

        public void SetChenEasterEggEnabled(bool enabled)
        {
            lock (_syncLock)
            {
                _weightEngine.SetChenEasterEggEnabled(enabled);
            }
        }

        public string CurrentLessonId
        {
            get
            {
                lock (_syncLock)
                {
                    return _weightEngine.CurrentLessonId;
                }
            }
        }

        public bool BeginLesson(string lessonId, int drawTarget = 0)
        {
            lock (_syncLock)
            {
                return _weightEngine.BeginLesson(lessonId, drawTarget);
            }
        }

        public bool EndLesson(string lessonId = null)
        {
            lock (_syncLock)
            {
                return _weightEngine.EndLesson(lessonId);
            }
        }

        public void StartRolling()
        {
#if NET9_0_OR_GREATER
            lock (_syncLock)
            {
                if (_disposed || _isRolling || CountRemainingPoolLocked() == 0) return;

                ClearStagedDrawLocked();
                long sessionId = Interlocked.Increment(ref _sessionId);
                var session = new RollingSession();
                _rollingSession = session;
                _isRolling = true;
                _ = RunPeriodicLoopAsync(session, sessionId);
            }
#else
            lock (_syncLock)
            {
                if (_disposed || _isRolling || CountRemainingPoolLocked() == 0) return;

                ClearStagedDrawLocked();
                Interlocked.Increment(ref _sessionId);
                _timer = new System.Timers.Timer(50) { AutoReset = true };
                _timer.Elapsed += OnTick;
                _isRolling = true;
                _timer.Start();
            }
#endif
        }

        public string StartRollingWithStagedWinner()
        {
#if NET9_0_OR_GREATER
            lock (_syncLock)
            {
                if (_disposed || _isRolling || CountRemainingPoolLocked() == 0) return null;

                ClearStagedDrawLocked();
                IList<string> candidates = GetRemainingCandidatesLocked();
                if (candidates.Count == 0) return null;

                bool suppressScenarioLearning = _temporarilyExcluded.Count > 0 || _drawAndExcludeMode;
                DynamicWeightEngine stagedEngine = _weightEngine.Clone();
                string stagedWinner = stagedEngine.SelectNext(candidates, _random, _utcNowProvider(), suppressScenarioLearning);
                if (string.IsNullOrEmpty(stagedWinner)) return null;

                long sessionId = Interlocked.Increment(ref _sessionId);
                _stagedSessionId = sessionId;
                _stagedWinner = stagedWinner;
                _stagedPostSnapshot = stagedEngine.ExportSnapshot();

                var session = new RollingSession();
                _rollingSession = session;
                _isRolling = true;
                _ = RunPeriodicLoopAsync(session, sessionId);
                return stagedWinner;
            }
#else
            lock (_syncLock)
            {
                if (_disposed || _isRolling || CountRemainingPoolLocked() == 0) return null;

                ClearStagedDrawLocked();
                IList<string> candidates = GetRemainingCandidatesLocked();
                if (candidates.Count == 0) return null;

                bool suppressScenarioLearning = _temporarilyExcluded.Count > 0 || _drawAndExcludeMode;
                DynamicWeightEngine stagedEngine = _weightEngine.Clone();
                string stagedWinner = stagedEngine.SelectNext(candidates, _random, _utcNowProvider(), suppressScenarioLearning);
                if (string.IsNullOrEmpty(stagedWinner)) return null;

                long sessionId = Interlocked.Increment(ref _sessionId);
                _stagedSessionId = sessionId;
                _stagedWinner = stagedWinner;
                _stagedPostSnapshot = stagedEngine.ExportSnapshot();

                _timer = new System.Timers.Timer(50) { AutoReset = true };
                _timer.Elapsed += OnTick;
                _isRolling = true;
                _timer.Start();
                return stagedWinner;
            }
#endif
        }

        public void StopRolling()
        {
            string selected = null;
#if NET9_0_OR_GREATER
            RollingSession sessionToCancel;
            lock (_syncLock)
            {
                if (!_isRolling) return;
                long finishedSessionId = Volatile.Read(ref _sessionId);
                _isRolling = false;
                Interlocked.Increment(ref _sessionId);
                sessionToCancel = _rollingSession;
                _rollingSession = null;
                selected = SelectFinalNameLocked(finishedSessionId);
            }

            sessionToCancel?.Cancel();
#else
            lock (_syncLock)
            {
                if (!_isRolling) return;
                long finishedSessionId = Interlocked.Read(ref _sessionId);
                _isRolling = false;
                Interlocked.Increment(ref _sessionId);
                DisposeTimerLocked();
                selected = SelectFinalNameLocked(finishedSessionId);
            }
#endif

            if (selected != null)
            {
                lock (_emitLock)
                {
                    NameChanged?.Invoke(selected);
                }
            }
        }

        public void CancelRolling()
        {
#if NET9_0_OR_GREATER
            RollingSession sessionToCancel;
            lock (_syncLock)
            {
                ClearStagedDrawLocked();
                if (!_isRolling) return;
                _isRolling = false;
                Interlocked.Increment(ref _sessionId);
                sessionToCancel = _rollingSession;
                _rollingSession = null;
            }

            sessionToCancel?.Cancel();
#else
            lock (_syncLock)
            {
                ClearStagedDrawLocked();
                if (!_isRolling) return;
                _isRolling = false;
                Interlocked.Increment(ref _sessionId);
                DisposeTimerLocked();
            }
#endif
        }

        public void Dispose()
        {
#if NET9_0_OR_GREATER
            RollingSession sessionToCancel;
            lock (_syncLock)
            {
                ClearStagedDrawLocked();
                if (_disposed) return;
                _disposed = true;
                _isRolling = false;
                Interlocked.Increment(ref _sessionId);
                sessionToCancel = _rollingSession;
                _rollingSession = null;
            }

            sessionToCancel?.Cancel();
#else
            lock (_syncLock)
            {
                ClearStagedDrawLocked();
                if (_disposed) return;
                _disposed = true;
                _isRolling = false;
                Interlocked.Increment(ref _sessionId);
                DisposeTimerLocked();
            }
#endif
        }

        private void ClearStagedDrawLocked()
        {
            _stagedSessionId = 0;
            _stagedWinner = null;
            _stagedPostSnapshot = null;
        }

        private IList<string> GetRemainingCandidatesLocked()
        {
            if (_names.Count == 0)
            {
                return new string[0];
            }

            if (_temporarilyExcluded.Count == 0)
            {
                return _names;
            }

            var remaining = new List<string>(_names.Count);
            for (int i = 0; i < _names.Count; i++)
            {
                string name = _names[i];
                if (!_temporarilyExcluded.Contains(name))
                {
                    remaining.Add(name);
                }
            }

            return remaining;
        }

        private string SelectFinalNameLocked(long finishedSessionId)
        {
            IList<string> candidates = GetRemainingCandidatesLocked();
            if (candidates.Count == 0)
            {
                ClearStagedDrawLocked();
                return null;
            }

            string selected;
            if (_stagedWinner != null &&
                _stagedPostSnapshot != null &&
                _stagedSessionId == finishedSessionId &&
                candidates.Contains(_stagedWinner))
            {
                _weightEngine.ImportSnapshot(_stagedPostSnapshot);
                _weightEngine.SetReducedWeightNames(_fontFilter != null ? _fontFilter.ReducedWeightNames : null);
                _weightEngine.SyncRosterStudents(_names);
                _weightEngine.UpdateRosterContext(_names.Count, _roster.Count);
                selected = _stagedWinner;
            }
            else
            {
                bool suppressScenarioLearning = _temporarilyExcluded.Count > 0 || _drawAndExcludeMode;
                selected = _weightEngine.SelectNext(candidates, _random, _utcNowProvider(), suppressScenarioLearning);
            }

            ClearStagedDrawLocked();

            if (selected != null)
            {
                _currentName = selected;
                if (_drawAndExcludeMode)
                {
                    _temporarilyExcluded.Add(selected);
                }
            }

            return selected;
        }

#if NET9_0_OR_GREATER
        private async Task RunPeriodicLoopAsync(RollingSession session, long sessionId)
        {
            try
            {
                using (session)
                {
                    if (session.IsCancellationRequested) return;

                    using (var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50)))
                    {
                        try
                        {
                            while (await timer.WaitForNextTickAsync(session.Token).ConfigureAwait(false))
                            {
                                string selected;
                                lock (_syncLock)
                                {
                                    if (!_isRolling || _disposed || Volatile.Read(ref _sessionId) != sessionId || _names.Count == 0)
                                    {
                                        break;
                                    }

                                    selected = _names[_random.Next(_names.Count)];
                                    _currentName = selected;
                                }

                                lock (_emitLock)
                                {
                                    if (Volatile.Read(ref _sessionId) == sessionId && !_disposed)
                                    {
                                        try
                                        {
                                            NameChanged?.Invoke(selected);
                                        }
                                        catch
                                        {
                                        }
                                    }
                                }
                            }
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                }
            }
            finally
            {
                lock (_syncLock)
                {
                    if (Volatile.Read(ref _sessionId) == sessionId)
                    {
                        _isRolling = false;
                        _rollingSession = null;
                    }
                }
            }
        }

        private sealed class RollingSession : IDisposable
        {
            private readonly Lock _ctsLock = new();
            private readonly CancellationTokenSource _cts = new();
            private bool _disposed;

            public CancellationToken Token => _cts.Token;

            public bool IsCancellationRequested
            {
                get
                {
                    lock (_ctsLock)
                    {
                        return _disposed || _cts.IsCancellationRequested;
                    }
                }
            }

            public void Cancel()
            {
                lock (_ctsLock)
                {
                    if (_disposed) return;
                    _cts.Cancel();
                }
            }

            public void Dispose()
            {
                lock (_ctsLock)
                {
                    if (_disposed) return;
                    _disposed = true;
                    _cts.Dispose();
                }
            }
        }
#else
        private void DisposeTimerLocked()
        {
            if (_timer != null)
            {
                _timer.Elapsed -= OnTick;
                _timer.Stop();
                _timer.Dispose();
                _timer = null;
            }
        }

        private void OnTick(object sender, ElapsedEventArgs e)
        {
            string selected;
            long sessionSnapshot;
            lock (_syncLock)
            {
                if (!_isRolling || _disposed || _names.Count == 0) return;
                sessionSnapshot = Interlocked.Read(ref _sessionId);
                selected = _names[_random.Next(_names.Count)];
                _currentName = selected;
            }

            lock (_emitLock)
            {
                if (Interlocked.Read(ref _sessionId) == sessionSnapshot && !_disposed)
                {
                    try
                    {
                        NameChanged?.Invoke(selected);
                    }
                    catch
                    {
                    }
                }
            }
        }
#endif
    }
}