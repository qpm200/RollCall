using System;
using System.Collections.Generic;
using System.Linq;
#if NET9_0_OR_GREATER
using System.Threading;
using System.Threading.Tasks;
#else
using System.Timers;
#endif

namespace RollCallCore
{
    public class MemoryRollCallService : IRollCallService, IRollCallStatsProvider
    {
#if NET9_0_OR_GREATER
        private readonly Lock _syncLock = new();
        private RollingSession _rollingSession;
        private long _sessionId;
#else
        private readonly object _syncLock = new object();
        private System.Timers.Timer _timer;
#endif
        private readonly Random _random;
        private readonly Func<DateTime> _utcNowProvider;
        private readonly DynamicWeightEngine _weightEngine = new DynamicWeightEngine();
        private List<RosterEntry> _roster = new List<RosterEntry>();
        private List<string> _names = new List<string>();
        private string _currentName = string.Empty;
        private bool _isRolling;
        private bool _disposed;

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
            var normalized = (entries ?? Enumerable.Empty<RosterEntry>())
                .Where(e => e != null && !string.IsNullOrWhiteSpace(e.Name))
                .Select(e => new RosterEntry(e.Name.Trim(), e.IsExcluded))
                .Where(e => e.Name != "孙笑川")
                .ToList();

            bool hasActiveZeng = normalized.Any(e => !e.IsExcluded && e.Name == "曾沛洋");
            bool hasAnyLuo = normalized.Any(e => e.Name == "罗宇豪");
            if (hasActiveZeng && !hasAnyLuo)
            {
                normalized.Add(new RosterEntry("罗宇豪", false));
            }

            List<string> activeNames = normalized
                .Where(e => !e.IsExcluded)
                .Select(e => e.Name)
                .ToList();

#if NET9_0_OR_GREATER
            RollingSession sessionToCancel = null;
            lock (_syncLock)
            {
                _roster = normalized;
                _names = activeNames;
                _currentName = string.Empty;
                _weightEngine.SyncRosterStudents(activeNames);
                if (activeNames.Count == 0 && _isRolling)
                {
                    _isRolling = false;
                    _sessionId++;
                    sessionToCancel = _rollingSession;
                    _rollingSession = null;
                }
            }

            sessionToCancel?.Cancel();
#else
            lock (_syncLock)
            {
                _roster = normalized;
                _names = activeNames;
                _currentName = string.Empty;
                _weightEngine.SyncRosterStudents(activeNames);
                if (activeNames.Count == 0 && _isRolling)
                {
                    _isRolling = false;
                    if (_timer != null)
                    {
                        _timer.Elapsed -= OnTick;
                        _timer.Stop();
                        _timer.Dispose();
                        _timer = null;
                    }
                }
            }
#endif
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
                _weightEngine.ImportSnapshot(snapshot);
                _weightEngine.SyncRosterStudents(_names);
            }
        }

        public void ResetWeightState()
        {
            lock (_syncLock)
            {
                _weightEngine.Reset();
                _weightEngine.SyncRosterStudents(_names);
            }
        }

        public void StartRolling()
        {
#if NET9_0_OR_GREATER
            lock (_syncLock)
            {
                if (_disposed || _isRolling || _names.Count == 0) return;

                _sessionId++;
                var session = new RollingSession();
                _rollingSession = session;
                _isRolling = true;
                long sessionId = _sessionId;
                _ = RunPeriodicLoopAsync(session, sessionId);
            }
#else
            lock (_syncLock)
            {
                if (_disposed || _isRolling || _names.Count == 0) return;

                _timer = new System.Timers.Timer(50) { AutoReset = true };
                _timer.Elapsed += OnTick;
                _isRolling = true;
                _timer.Start();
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
                _isRolling = false;
                _sessionId++;
                sessionToCancel = _rollingSession;
                _rollingSession = null;
                selected = SelectFinalNameLocked();
            }

            sessionToCancel?.Cancel();
#else
            lock (_syncLock)
            {
                if (!_isRolling) return;
                _isRolling = false;

                if (_timer != null)
                {
                    _timer.Elapsed -= OnTick;
                    _timer.Stop();
                    _timer.Dispose();
                    _timer = null;
                }

                selected = SelectFinalNameLocked();
            }
#endif

            if (selected != null)
            {
                NameChanged?.Invoke(selected);
            }
        }

        public void Dispose()
        {
#if NET9_0_OR_GREATER
            RollingSession sessionToCancel;
            lock (_syncLock)
            {
                if (_disposed) return;
                _disposed = true;
                _isRolling = false;
                _sessionId++;
                sessionToCancel = _rollingSession;
                _rollingSession = null;
            }

            sessionToCancel?.Cancel();
#else
            lock (_syncLock)
            {
                if (_disposed) return;
                _disposed = true;
                _isRolling = false;

                if (_timer != null)
                {
                    _timer.Elapsed -= OnTick;
                    _timer.Stop();
                    _timer.Dispose();
                    _timer = null;
                }
            }
#endif
        }

        private string SelectFinalNameLocked()
        {
            if (_names.Count == 0) return null;

            string selected = _weightEngine.SelectNext(_names, _random, _utcNowProvider());
            if (selected != null)
            {
                _currentName = selected;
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
                                    if (!_isRolling || _disposed || _sessionId != sessionId || _names.Count == 0)
                                    {
                                        break;
                                    }

                                    selected = _names[_random.Next(_names.Count)];
                                    _currentName = selected;
                                }

                                try
                                {
                                    NameChanged?.Invoke(selected);
                                }
                                catch
                                {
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
                    if (_sessionId == sessionId)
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
        private void OnTick(object sender, ElapsedEventArgs e)
        {
            string selected;
            lock (_syncLock)
            {
                if (!_isRolling || _disposed || _names.Count == 0) return;
                selected = _names[_random.Next(_names.Count)];
                _currentName = selected;
            }

            NameChanged?.Invoke(selected);
        }
#endif
    }
}
