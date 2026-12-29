using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RollCallCore
{
    /// <summary>
    /// Unified single-stage dynamic weight selection engine:
    /// - All active students (including "陈文俊") share the same Boltzmann dynamic weight pool:
    ///     W_i = max(0, P_base + delta_i) * E_i * C_i * R_i * F_i
    ///   where:
    ///     * P_base = 1/M, name-bound zero-sum delta_i in [-0.35*P_base, +0.35*P_base],
    ///       fixed per app session and refreshed on restart or midnight rollover.
    ///     * E_i = exp(-0.50 * clamp(effectiveCount_i - avgEffective, -4, +4))
    ///       (unified bilateral long-term equilibrium).
    ///     * C_i = 0 for immediately previous pick when M &gt; 1 (hard anti-repeat),
    ///       else clamp(1 - 0.70 * 0.82^(gap - 1), 0.05, 1.0) (smooth exponential cooldown).
    /// - For ordinary students, or whenever the CWJ easter egg is disabled, R_i = 1 and F_i = 1.
    /// - For "陈文俊" when the easter egg is enabled:
    ///     * F_i (short-term fairness suppression): computed over the rolling window of recent valid
    ///       draws to curb short-term lead above peers.
    ///     * R_i (lesson coverage compensation): gentle progress-driven boost ONLY while CWJ has
    ///       not yet been selected in the current lesson; resets to 1.0 immediately once selected.
    /// - Lesson expected draw count is explicitly configurable per lesson or dynamically learned
    ///   via persisted EMA across completed lessons.
    /// </summary>
    public sealed class DynamicWeightEngine
    {
        public const string PriorityStudentName = "陈文俊";
        public const int RecentHistoryLimit = 100;
        public const double PerturbationRatio = 0.35;
        public const double BalanceStrengthBeta = 0.50;
        public const double MaxBalanceDeviation = 4.0;
        public const double CooldownAmplitude = 0.70;
        public const double CooldownDecay = 0.82;
        public const double ReducedWeightFactor = 0.47;
        public const double DefaultClassOverlapResetThreshold = 0.30;

        private readonly Dictionary<string, StudentDrawRecord> _records =
            new Dictionary<string, StudentDrawRecord>(StringComparer.Ordinal);
        private readonly List<string> _recentDraws = new List<string>(RecentHistoryLimit);
        private readonly HashSet<string> _reducedWeightNames =
            new HashSet<string>(StringComparer.Ordinal);
        private readonly AdaptiveScenarioRecognizer _scenarioRecognizer = new AdaptiveScenarioRecognizer();
        private readonly Dictionary<string, int> _subsetCycleCounts =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<string> _burstRecentDraws = new List<string>(8);
        private readonly CwjDynamicWeightConfig _config;
        private ChenEasterEggState _chenState = new ChenEasterEggState();
        private LessonState _lessonState = new LessonState();
        private double _learnedLessonDrawTarget;
        private int _completedLessonCount;
        private long _sessionSalt;
        private int _totalDraws;
        private string _lastSelectedName = string.Empty;
        private int _strictCoverageTriggerCount;
        private int _strictCoverageFairnessBlockedCount;
        private int _knownRosterTotalCount;
        private string _activeSubsetSignature = string.Empty;

        public DynamicWeightEngine()
            : this(GenerateSessionSalt(), null)
        {
        }

        public DynamicWeightEngine(long sessionSalt)
            : this(sessionSalt, null)
        {
        }

        public DynamicWeightEngine(long sessionSalt, CwjDynamicWeightConfig config)
        {
            _config = (config ?? CwjDynamicWeightConfig.Default).Sanitize();
            _learnedLessonDrawTarget = _config.DefaultLessonDrawTarget;
            _sessionSalt = sessionSalt == 0 ? unchecked((long)0x9E3779B97F4A7C15UL) : sessionSalt;
        }

        public int TotalDraws => _totalDraws;
        public string LastSelectedName => _lastSelectedName;
        public long SessionSalt => _sessionSalt;
        public bool IsChenEasterEggEnabled => _chenState.IsEnabled;
        public CwjDynamicWeightConfig Config => _config.Clone();
        public string CurrentLessonId => _lessonState.IsActive ? _lessonState.LessonId : string.Empty;
        public bool IsLessonActive => _lessonState.IsActive;
        public double LearnedLessonDrawTarget => _learnedLessonDrawTarget;
        public int CompletedLessonCount => _completedLessonCount;
        public int StrictCoverageTriggerCount => _strictCoverageTriggerCount;
        public int StrictCoverageFairnessBlockedCount => _strictCoverageFairnessBlockedCount;
        public DrawScenario CurrentScenario => _scenarioRecognizer.CurrentScenario;

        public LessonState GetLessonStateSnapshot()
        {
            return _lessonState.Clone();
        }

        public ScenarioLearningState GetScenarioLearningStateSnapshot()
        {
            return _scenarioRecognizer.ExportState();
        }

        internal DynamicWeightEngine Clone()
        {
            var copy = new DynamicWeightEngine(_sessionSalt, _config);
            copy.ImportSnapshot(ExportSnapshot());
            copy.SetReducedWeightNames(_reducedWeightNames);
            copy._knownRosterTotalCount = _knownRosterTotalCount;
            copy._activeSubsetSignature = _activeSubsetSignature;
            foreach (KeyValuePair<string, int> kv in _subsetCycleCounts)
            {
                copy._subsetCycleCounts[kv.Key] = kv.Value;
            }

            copy._burstRecentDraws.Clear();
            copy._burstRecentDraws.AddRange(_burstRecentDraws);
            copy._strictCoverageTriggerCount = _strictCoverageTriggerCount;
            copy._strictCoverageFairnessBlockedCount = _strictCoverageFairnessBlockedCount;
            return copy;
        }

        public void SetReducedWeightNames(IEnumerable<string> names)
        {
            _reducedWeightNames.Clear();
            if (names == null)
            {
                return;
            }

            foreach (string raw in names)
            {
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    _reducedWeightNames.Add(raw.Trim());
                }
            }
        }

        public static double ComputeRosterOverlapRatio(
            IEnumerable<string> previousNames,
            IEnumerable<string> incomingNames)
        {
            var prevSet = new HashSet<string>(StringComparer.Ordinal);
            if (previousNames != null)
            {
                foreach (string raw in previousNames)
                {
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        prevSet.Add(raw.Trim());
                    }
                }
            }

            var nextSet = new HashSet<string>(StringComparer.Ordinal);
            if (incomingNames != null)
            {
                foreach (string raw in incomingNames)
                {
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        nextSet.Add(raw.Trim());
                    }
                }
            }

            if (prevSet.Count == 0 || nextSet.Count == 0)
            {
                return 1.0;
            }

            int intersection = 0;
            foreach (string name in nextSet)
            {
                if (prevSet.Contains(name))
                {
                    intersection++;
                }
            }

            int union = prevSet.Count + nextSet.Count - intersection;
            return union <= 0 ? 1.0 : (double)intersection / union;
        }

        /// <summary>
        /// When replacing the roster with a substantially different class (low Jaccard overlap),
        /// resets draw counts to prevent mismatched Leaderboard totals while preserving learned
        /// scenario prototypes.
        /// </summary>
        public bool ResetCountsIfDifferentClass(
            IEnumerable<string> previousRosterNames,
            IEnumerable<string> incomingRosterNames,
            double minOverlapThreshold = DefaultClassOverlapResetThreshold)
        {
            if (_totalDraws <= 0)
            {
                SyncRosterStudents(incomingRosterNames);
                return false;
            }

            double overlap = ComputeRosterOverlapRatio(previousRosterNames, incomingRosterNames);
            if (overlap < minOverlapThreshold)
            {
                Reset();
                SyncRosterStudents(incomingRosterNames);
                return true;
            }

            SyncRosterStudents(incomingRosterNames);
            return false;
        }

        public void UpdateRosterContext(int activeCount, int totalRosterCount)
        {
            int normalizedTotal = Math.Max(0, Math.Max(activeCount, totalRosterCount));
            _knownRosterTotalCount = normalizedTotal;
        }

        public void NotifyRosterSelectionEdit(int activeCount, int totalRosterCount, bool usedExcludeAll)
        {
            int normalizedTotal = Math.Max(0, Math.Max(activeCount, totalRosterCount));
            _knownRosterTotalCount = normalizedTotal;
            _activeSubsetSignature = string.Empty;
            _subsetCycleCounts.Clear();
            _scenarioRecognizer.NotifyRosterEdit(activeCount, normalizedTotal, usedExcludeAll);
        }

        public void ResetScenarioLearning()
        {
            _scenarioRecognizer.ResetLearning();
            _activeSubsetSignature = string.Empty;
            _subsetCycleCounts.Clear();
            _burstRecentDraws.Clear();
        }

        public ScenarioStrategyModulation EvaluateCurrentScenario(int activeCount, int totalRosterCount, DateTime nowUtc)
        {
            return _scenarioRecognizer.Evaluate(activeCount, Math.Max(activeCount, totalRosterCount), nowUtc);
        }

        public void SetChenEasterEggEnabled(bool enabled)
        {
            _chenState.IsEnabled = enabled;
        }

        /// <summary>
        /// Begins a lesson period. Calling with the same active lessonId is idempotent (preserves
        /// persisted draw count and coverage status across app restarts within the same class).
        /// Switching to a different lessonId commits the previous active lesson into the EMA
        /// draw-target learner and resets per-lesson coverage state.
        /// </summary>
        public bool BeginLesson(string lessonId, int drawTarget = 0)
        {
            string normalizedId = string.IsNullOrWhiteSpace(lessonId)
                ? "lesson-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)
                : lessonId.Trim();

            if (_lessonState.IsActive &&
                string.Equals(_lessonState.LessonId, normalizedId, StringComparison.Ordinal))
            {
                if (drawTarget > 0)
                {
                    _lessonState.LessonDrawTarget = drawTarget;
                }

                return false;
            }

            if (_lessonState.IsActive)
            {
                CommitCompletedLesson();
            }

            _lessonState = new LessonState
            {
                LessonId = normalizedId,
                TotalDrawCount = 0,
                CwjHasBeenSelected = false,
                CwjMissCount = 0,
                LessonDrawTarget = drawTarget > 0 ? drawTarget : 0,
                IsActive = true
            };
            return true;
        }

        /// <summary>
        /// Ends the current lesson period and feeds its actual valid draw count into the EMA
        /// lesson draw-target learner (if at least 1 valid draw occurred).
        /// </summary>
        public bool EndLesson(string lessonId = null)
        {
            if (!_lessonState.IsActive)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(lessonId) &&
                !string.Equals(_lessonState.LessonId, lessonId.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            CommitCompletedLesson();
            _lessonState.IsActive = false;
            return true;
        }

        /// <summary>
        /// Resolves the effective expected draw count T_eff for coverage progress:
        /// 1. Explicit per-lesson target if configured (&gt; 0);
        /// 2. Persisted EMA-learned target (initialized to DefaultLessonDrawTarget);
        /// 3. Strictly bounded in [MinLessonDrawTarget, MaxLessonDrawTarget] and &gt;= 1.0.
        /// </summary>
        public double GetEffectiveLessonDrawTarget()
        {
            if (_lessonState.IsActive && _lessonState.LessonDrawTarget > 0)
            {
                return Math.Max(1.0, (double)_lessonState.LessonDrawTarget);
            }

            return Clamp(_learnedLessonDrawTarget, Math.Max(1.0, _config.MinLessonDrawTarget), _config.MaxLessonDrawTarget);
        }

        /// <summary>
        /// Refreshes the in-memory session salt used by the zero-sum fortune perturbation.
        /// Called automatically on every process restart (salt is never persisted).
        /// </summary>
        public void RefreshSessionPerturbation()
        {
            long next = GenerateSessionSalt();
            if (next == _sessionSalt)
            {
                next = unchecked(_sessionSalt ^ (long)0x9E3779B97F4A7C15UL);
            }

            _sessionSalt = next == 0 ? 1L : next;
        }

        /// <summary>
        /// Combines the per-restart session salt with the local calendar date so the perturbation
        /// stays fixed within a session on the same day, refreshes on restart, and also refreshes
        /// automatically across midnight if the app stays open overnight.
        /// </summary>
        public long ComputeSessionDaySeed(DateTime nowUtc)
        {
            long dayTicks = GetLocalDateTicks(nowUtc);
            return MixSessionDaySeed(_sessionSalt, dayTicks);
        }

        public void SyncRosterStudents(IEnumerable<string> activeNames)
        {
            if (activeNames == null)
            {
                return;
            }

            var incoming = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in activeNames)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string trimmed = raw.Trim();
                if (seen.Add(trimmed))
                {
                    incoming.Add(trimmed);
                }
            }

            if (incoming.Count == 0)
            {
                return;
            }

            double sumExisting = 0.0;
            int existingCount = 0;
            foreach (string name in incoming)
            {
                StudentDrawRecord existing;
                if (_records.TryGetValue(name, out existing))
                {
                    sumExisting += GetEffectiveCount(existing);
                    existingCount++;
                }
            }

            double baselineOffset = (existingCount > 0 && _totalDraws > 0)
                ? (sumExisting / existingCount)
                : 0.0;

            foreach (string name in incoming)
            {
                if (!_records.ContainsKey(name))
                {
                    _records[name] = new StudentDrawRecord(
                        name,
                        drawCount: 0,
                        effectiveCountOffset: baselineOffset,
                        lastDrawRound: -1,
                        lastDrawUtc: null);
                }
            }
        }

        public string SelectNext(IList<string> activeNames, Random random, DateTime nowUtc)
        {
            return SelectNext(activeNames, random, nowUtc, suppressScenarioLearning: false);
        }

        public string SelectNext(IList<string> activeNames, Random random, DateTime nowUtc, bool suppressScenarioLearning)
        {
            if (activeNames == null || activeNames.Count == 0)
            {
                return null;
            }

            if (random == null)
            {
                throw new ArgumentNullException("random");
            }

            var uniqueActive = new List<string>(activeNames.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < activeNames.Count; i++)
            {
                string raw = activeNames[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string trimmed = raw.Trim();
                if (seen.Add(trimmed))
                {
                    uniqueActive.Add(trimmed);
                }
            }

            if (uniqueActive.Count == 0)
            {
                return null;
            }

            SyncRosterStudents(uniqueActive);
            bool cwjPresent = seen.Contains(PriorityStudentName);
            int effectiveTotal = Math.Max(uniqueActive.Count, _knownRosterTotalCount);

            if (uniqueActive.Count == 1)
            {
                string only = uniqueActive[0];
                RecordDraw(only, cwjPresent, nowUtc);
                if (!suppressScenarioLearning)
                {
                    _scenarioRecognizer.ObserveDraw(1, effectiveTotal, nowUtc);
                }

                return only;
            }

            ScenarioStrategyModulation modulation = suppressScenarioLearning
                ? ScenarioStrategyModulation.NormalDefault
                : _scenarioRecognizer.Evaluate(uniqueActive.Count, effectiveTotal, nowUtc);

            if (!suppressScenarioLearning)
            {
                RefreshSubsetCycleState(uniqueActive);
                if (_scenarioRecognizer.IsCalmPause(nowUtc))
                {
                    _burstRecentDraws.Clear();
                }
            }

            // Optional Mode B (conditional strict coverage on the final draw of a lesson).
            // Disabled by default (Mode A soft coverage is default). Short-term fairness and
            // normal hard anti-repeat strictly take precedence over forced coverage, and
            // non-Normal scenarios attenuate CWJ coverage intervention.
            if (_config.CwjStrictCoverage &&
                _chenState.IsEnabled &&
                cwjPresent &&
                modulation.CwjCoverageScale >= 0.5 &&
                _lessonState.IsActive &&
                !_lessonState.CwjHasBeenSelected)
            {
                int targetDraws = Math.Max(1, (int)Math.Round(GetEffectiveLessonDrawTarget()));
                if (_lessonState.TotalDrawCount >= targetDraws - 1)
                {
                    bool blockedByAntiRepeat = string.Equals(_lastSelectedName, PriorityStudentName, StringComparison.Ordinal);
                    double lead = ComputeShortTermLead(uniqueActive, PriorityStudentName);
                    bool blockedByFairness = lead > _config.CwjHardLeadLimit;

                    if (!blockedByAntiRepeat && !blockedByFairness)
                    {
                        _strictCoverageTriggerCount++;
                        RecordDraw(PriorityStudentName, cwjPresent, nowUtc);
                        if (!suppressScenarioLearning)
                        {
                            ScenarioStrategyModulation strictObs = _scenarioRecognizer.ObserveDraw(uniqueActive.Count, effectiveTotal, nowUtc);
                            UpdateTransientScenarioTrackers(uniqueActive, PriorityStudentName, strictObs);
                        }

                        return PriorityStudentName;
                    }

                    _strictCoverageFairnessBlockedCount++;
                }
            }

            // Unified single-stage dynamic weight sampling across all active candidates
            long sessionDaySeed = ComputeSessionDaySeed(nowUtc);
            CandidateProbability[] distribution = ComputePoolProbabilities(uniqueActive, sessionDaySeed, modulation);

            double sample = random.NextDouble();
            double cumulative = 0.0;
            string winner = distribution[distribution.Length - 1].Name;
            for (int i = 0; i < distribution.Length; i++)
            {
                cumulative += distribution[i].FinalProbability;
                if (sample < cumulative)
                {
                    winner = distribution[i].Name;
                    break;
                }
            }

            RecordDraw(winner, cwjPresent, nowUtc);
            if (!suppressScenarioLearning)
            {
                ScenarioStrategyModulation observed = _scenarioRecognizer.ObserveDraw(uniqueActive.Count, effectiveTotal, nowUtc);
                UpdateTransientScenarioTrackers(uniqueActive, winner, observed);
            }

            return winner;
        }

        /// <summary>
        /// Computes the exact per-student dynamic probability breakdown for a unified candidate pool
        /// under the baseline NormalClass strategy. Pure read-only calculation (does not mutate engine state).
        /// </summary>
        public CandidateProbability[] ComputePoolProbabilities(IList<string> candidates, long timeSeed)
        {
            return ComputePoolProbabilities(candidates, timeSeed, ScenarioStrategyModulation.NormalDefault);
        }

        /// <summary>
        /// Computes the exact per-student dynamic probability breakdown for a unified candidate pool
        /// with optional smooth scenario modulation. Pure read-only calculation (does not mutate engine state).
        /// </summary>
        public CandidateProbability[] ComputePoolProbabilities(
            IList<string> candidates,
            long timeSeed,
            ScenarioStrategyModulation modulation)
        {
            if (candidates == null || candidates.Count == 0)
            {
                return new CandidateProbability[0];
            }

            int m = candidates.Count;
            if (m == 1)
            {
                return new[]
                {
                    new CandidateProbability(candidates[0], 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0)
                };
            }

            ScenarioStrategyModulation mod = modulation ?? ScenarioStrategyModulation.NormalDefault;

            double baseProb = 1.0 / m;
            double maxAbsDelta = baseProb * mod.EffectivePerturbationRatio;
            double[] deltas = GenerateNameBoundZeroSumPerturbations(candidates, maxAbsDelta, timeSeed);

            double[] effectiveCounts = new double[m];
            double totalEffective = 0.0;
            bool cwjInPool = false;
            for (int i = 0; i < m; i++)
            {
                string lookup = (candidates[i] ?? string.Empty).Trim();
                if (string.Equals(lookup, PriorityStudentName, StringComparison.Ordinal))
                {
                    cwjInPool = true;
                }

                StudentDrawRecord rec;
                double eff = _records.TryGetValue(lookup, out rec) ? GetEffectiveCount(rec) : 0.0;
                effectiveCounts[i] = eff;
                totalEffective += eff;
            }

            double avgEffective = totalEffective / m;
            double cwjFairness = 1.0;
            double cwjCoverage = 1.0;
            if (_chenState.IsEnabled && cwjInPool)
            {
                double lead = ComputeShortTermLead(candidates, PriorityStudentName);
                cwjFairness = ComputeFairnessMultiplier(lead, m);
                if (!_lessonState.CwjHasBeenSelected)
                {
                    double progress = ComputeEffectiveCoverageProgress();
                    double rawCoverage = ComputeCoverageMultiplier(progress);
                    cwjCoverage = 1.0 + ((rawCoverage - 1.0) * mod.CwjCoverageScale);
                }
            }

            // Local subset approximate no-replacement preparation
            bool applySubsetLocal = mod.LocalSubsetPenaltyStrength > 0.0 &&
                                    _subsetCycleCounts.Count > 0 &&
                                    string.Equals(_activeSubsetSignature, ComputeSubsetSignature(candidates), StringComparison.Ordinal);
            int minLocalCount = int.MaxValue;
            if (applySubsetLocal)
            {
                for (int i = 0; i < m; i++)
                {
                    string lookup = (candidates[i] ?? string.Empty).Trim();
                    int c;
                    if (!_subsetCycleCounts.TryGetValue(lookup, out c))
                    {
                        c = 0;
                    }

                    if (c < minLocalCount)
                    {
                        minLocalCount = c;
                    }
                }

                if (minLocalCount == int.MaxValue)
                {
                    minLocalCount = 0;
                }
            }

            // Intra-burst repeat suppression preparation
            bool applyBurstSuppression = mod.BurstRepeatPenaltyFactor < 0.999 && _burstRecentDraws.Count > 0;
            HashSet<string> burstSet = null;
            if (applyBurstSuppression)
            {
                burstSet = new HashSet<string>(_burstRecentDraws, StringComparer.Ordinal);
                int unsuppressedEligible = 0;
                for (int i = 0; i < m; i++)
                {
                    string lookup = (candidates[i] ?? string.Empty).Trim();
                    bool isPrev = m > 1 && string.Equals(lookup, _lastSelectedName, StringComparison.Ordinal);
                    if (!isPrev && !burstSet.Contains(lookup))
                    {
                        unsuppressedEligible++;
                    }
                }

                if (unsuppressedEligible == 0)
                {
                    applyBurstSuppression = false;
                }
            }

            double[] balanceArr = new double[m];
            double[] cooldownArr = new double[m];
            double[] coverageArr = new double[m];
            double[] fairnessArr = new double[m];
            double[] rawWeights = new double[m];
            double totalWeight = 0.0;

            bool hardAntiRepeatApplies = m > 1 && !string.IsNullOrEmpty(_lastSelectedName);
            for (int i = 0; i < m; i++)
            {
                string name = (candidates[i] ?? string.Empty).Trim();
                bool isReducedWeight = _reducedWeightNames.Count > 0 && _reducedWeightNames.Contains(name);
                double balance = isReducedWeight
                    ? ComputeBalanceMultiplier(Math.Max(effectiveCounts[i], avgEffective), avgEffective, mod.EffectiveBalanceBeta)
                    : ComputeBalanceMultiplier(effectiveCounts[i], avgEffective, mod.EffectiveBalanceBeta);
                double cooldown;
                double coverage = 1.0;
                double fairness = 1.0;

                if (hardAntiRepeatApplies &&
                    string.Equals(name, _lastSelectedName, StringComparison.Ordinal))
                {
                    cooldown = 0.0;
                    rawWeights[i] = 0.0;
                }
                else
                {
                    cooldown = ComputeCooldownFactor(name);
                    if (_chenState.IsEnabled && string.Equals(name, PriorityStudentName, StringComparison.Ordinal))
                    {
                        coverage = cwjCoverage;
                        fairness = cwjFairness;
                    }

                    double localMultiplier = 1.0;
                    if (applySubsetLocal)
                    {
                        int localCount;
                        if (!_subsetCycleCounts.TryGetValue(name, out localCount))
                        {
                            localCount = 0;
                        }

                        int localExcess = Math.Max(0, localCount - minLocalCount);
                        if (localExcess > 0)
                        {
                            localMultiplier = Math.Exp(-mod.LocalSubsetPenaltyStrength * localExcess);
                        }
                    }

                    double burstMultiplier = 1.0;
                    if (applyBurstSuppression && burstSet.Contains(name))
                    {
                        burstMultiplier = mod.BurstRepeatPenaltyFactor;
                    }

                    double p0 = Math.Max(0.0, baseProb + deltas[i]);
                    double w = p0 * balance * cooldown * coverage * fairness * localMultiplier * burstMultiplier;
                    if (isReducedWeight)
                    {
                        w *= ReducedWeightFactor;
                    }

                    if (double.IsNaN(w) || double.IsInfinity(w) || w < 0.0)
                    {
                        w = 0.0;
                    }

                    rawWeights[i] = w;
                    totalWeight += w;
                }

                balanceArr[i] = balance;
                cooldownArr[i] = cooldown;
                coverageArr[i] = coverage;
                fairnessArr[i] = fairness;
            }

            // Defensive fallback if all weights evaluated to 0 (e.g. extreme HardCap in 2-person pool)
            if (totalWeight <= 0.0 || double.IsNaN(totalWeight) || double.IsInfinity(totalWeight))
            {
                totalWeight = 0.0;
                for (int i = 0; i < m; i++)
                {
                    string name = (candidates[i] ?? string.Empty).Trim();
                    bool isPrev = hardAntiRepeatApplies && string.Equals(name, _lastSelectedName, StringComparison.Ordinal);
                    rawWeights[i] = isPrev ? 0.0 : 1.0;
                    totalWeight += rawWeights[i];
                }

                if (totalWeight <= 0.0)
                {
                    for (int i = 0; i < m; i++)
                    {
                        rawWeights[i] = 1.0;
                    }

                    totalWeight = m;
                }
            }

            var result = new CandidateProbability[m];
            for (int i = 0; i < m; i++)
            {
                double balance = balanceArr[i];
                double cooldown = cooldownArr[i];
                result[i] = new CandidateProbability(
                    candidates[i],
                    baseProb,
                    deltas[i],
                    cooldown - 1.0,
                    Math.Max(0.0, balance - 1.0),
                    Math.Min(0.0, balance - 1.0),
                    rawWeights[i] / totalWeight,
                    balance,
                    cooldown,
                    balance,
                    coverageArr[i],
                    fairnessArr[i]);
            }

            return result;
        }

        /// <summary>
        /// Computes targetName's short-term lead D over the active candidate pool within the
        /// most recent CwjFairnessWindow valid draws. Returns 0 when history is empty or
        /// targetName is absent from activeCandidates.
        /// </summary>
        public double ComputeShortTermLead(IList<string> activeCandidates, string targetName)
        {
            if (activeCandidates == null || activeCandidates.Count == 0 ||
                string.IsNullOrWhiteSpace(targetName) || _recentDraws.Count == 0)
            {
                return 0.0;
            }

            string trimmedTarget = targetName.Trim();
            var countsByName = new Dictionary<string, int>(activeCandidates.Count, StringComparer.Ordinal);
            for (int i = 0; i < activeCandidates.Count; i++)
            {
                string raw = activeCandidates[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string key = raw.Trim();
                if (!countsByName.ContainsKey(key))
                {
                    countsByName[key] = 0;
                }
            }

            if (countsByName.Count == 0 || !countsByName.ContainsKey(trimmedTarget))
            {
                return 0.0;
            }

            int window = Math.Min(_config.CwjFairnessWindow, _recentDraws.Count);
            for (int i = 0; i < window; i++)
            {
                string draw = _recentDraws[i];
                int current;
                if (countsByName.TryGetValue(draw, out current))
                {
                    countsByName[draw] = current + 1;
                }
            }

            int targetCount = countsByName[trimmedTarget];
            double baseline;
            if (_config.CwjFairnessBaseline == CwjFairnessBaseline.Median)
            {
                int[] values = new int[countsByName.Count];
                int idx = 0;
                foreach (int c in countsByName.Values)
                {
                    values[idx++] = c;
                }

                Array.Sort(values);
                int mid = values.Length / 2;
                baseline = (values.Length % 2 == 1)
                    ? values[mid]
                    : (values[mid - 1] + values[mid]) * 0.5;
            }
            else
            {
                double sum = 0.0;
                foreach (int c in countsByName.Values)
                {
                    sum += c;
                }

                baseline = sum / countsByName.Count;
            }

            return targetCount - baseline;
        }

        public double ComputeFairnessMultiplier(double lead, int activePoolCount)
        {
            if (double.IsNaN(lead) || double.IsInfinity(lead) || lead <= _config.CwjAllowedLead)
            {
                return 1.0;
            }

            if (_config.CwjSuppressionMode == CwjSuppressionMode.HardCap &&
                activePoolCount > 2 &&
                lead > _config.CwjHardLeadLimit)
            {
                return 0.0;
            }

            double excess = lead - _config.CwjAllowedLead;
            double factor = Math.Exp(-_config.CwjSuppressionStrength * excess);
            if (double.IsNaN(factor) || double.IsInfinity(factor))
            {
                return _config.CwjSuppressionFloor;
            }

            return Clamp(factor, _config.CwjSuppressionFloor, 1.0);
        }

        public double ComputeEffectiveCoverageProgress()
        {
            double target = GetEffectiveLessonDrawTarget();
            if (_lessonState.IsActive)
            {
                double pTime = Clamp(_lessonState.TotalDrawCount / target, 0.0, 1.0);
                double pMiss = Clamp(_lessonState.CwjMissCount / target, 0.0, 1.0);
                return Clamp(0.5 * pTime + 0.5 * pMiss, 0.0, 1.0);
            }

            // Unknown/unstarted lesson fallback (Spec 5.5): smooth asymptotic miss progress
            int misses = Math.Max(0, _lessonState.CwjMissCount);
            if (misses == 0)
            {
                return 0.0;
            }

            return Clamp(misses / (misses + target), 0.0, 1.0);
        }

        public double ComputeCoverageMultiplier(double progress)
        {
            if (_config.CwjCoverageStrength <= 0.0 || double.IsNaN(progress) || double.IsInfinity(progress))
            {
                return 1.0;
            }

            double u = Clamp(progress, 0.0, 1.0);
            if (u <= 0.0)
            {
                return 1.0;
            }

            double curve;
            switch (_config.CwjCoverageCurve)
            {
                case CwjCoverageCurve.Linear:
                    curve = u;
                    break;
                case CwjCoverageCurve.Exponential:
                    double k = _config.CwjCoverageExponent;
                    if (k < 1e-4)
                    {
                        curve = u;
                    }
                    else
                    {
                        double denom = Math.Exp(k) - 1.0;
                        curve = denom > 0.0 ? (Math.Exp(k * u) - 1.0) / denom : u;
                    }
                    break;
                case CwjCoverageCurve.Power:
                default:
                    curve = Math.Pow(u, _config.CwjCoverageExponent);
                    break;
            }

            double r = 1.0 + (_config.CwjCoverageStrength * curve);
            if (double.IsNaN(r) || double.IsInfinity(r))
            {
                return 1.0;
            }

            return Clamp(r, 1.0, _config.CwjCoverageCap);
        }

        /// <summary>
        /// Generates name-bound bounded zero-sum perturbations so every entry strictly satisfies
        /// |delta_i| &lt;= maxAbsDelta and sum(delta_i) == 0, while excluding/restoring a student
        /// does not reshuffle other students' fortunes within the same session.
        /// </summary>
        public static double[] GenerateNameBoundZeroSumPerturbations(IList<string> candidates, double maxAbsDelta, long seed)
        {
            if (candidates == null || candidates.Count == 0)
            {
                return new double[0];
            }

            int count = candidates.Count;
            double[] deltas = new double[count];
            if (count == 1 || maxAbsDelta <= 0.0 || double.IsNaN(maxAbsDelta) || double.IsInfinity(maxAbsDelta))
            {
                return deltas;
            }

            double[] raw = new double[count];
            double sum = 0.0;
            for (int i = 0; i < count; i++)
            {
                string key = (candidates[i] ?? string.Empty).Trim();
                ulong state = MixNameSeed(seed, key);
                double u = NextUnitDouble(ref state) * 2.0 - 1.0;
                raw[i] = u;
                sum += u;
            }

            double mean = sum / count;
            double maxAbs = 0.0;
            for (int i = 0; i < count; i++)
            {
                raw[i] -= mean;
                double abs = Math.Abs(raw[i]);
                if (abs > maxAbs)
                {
                    maxAbs = abs;
                }
            }

            double scale = maxAbs > 1.0 ? (maxAbsDelta / maxAbs) : maxAbsDelta;
            for (int i = 0; i < count; i++)
            {
                deltas[i] = raw[i] * scale;
            }

            return deltas;
        }

        public static double[] GenerateZeroSumPerturbations(int count, double maxAbsDelta, long timeSeed)
        {
            if (count <= 0)
            {
                return new double[0];
            }

            double[] deltas = new double[count];
            if (count == 1 || maxAbsDelta <= 0.0 || double.IsNaN(maxAbsDelta) || double.IsInfinity(maxAbsDelta))
            {
                return deltas;
            }

            ulong state = unchecked((ulong)timeSeed);
            if (state == 0)
            {
                state = 0x9E3779B97F4A7C15UL;
            }

            int[] order = new int[count];
            for (int i = 0; i < count; i++)
            {
                order[i] = i;
            }

            for (int i = count - 1; i > 0; i--)
            {
                int j = (int)(NextUInt64(ref state) % (ulong)(i + 1));
                int tmp = order[i];
                order[i] = order[j];
                order[j] = tmp;
            }

            int pairEnd = count;
            if ((count & 1) == 1 && count >= 3)
            {
                pairEnd = count - 3;
                double r1 = (NextUnitDouble(ref state) * 2.0 - 1.0) * maxAbsDelta;
                double lowR2 = Math.Max(-maxAbsDelta, -maxAbsDelta - r1);
                double highR2 = Math.Min(maxAbsDelta, maxAbsDelta - r1);
                double r2 = lowR2 + NextUnitDouble(ref state) * (highR2 - lowR2);
                double r3 = -(r1 + r2);

                deltas[order[count - 3]] = r1;
                deltas[order[count - 2]] = r2;
                deltas[order[count - 1]] = r3;
            }

            for (int i = 0; i < pairEnd; i += 2)
            {
                double r = (NextUnitDouble(ref state) * 2.0 - 1.0) * maxAbsDelta;
                deltas[order[i]] = r;
                deltas[order[i + 1]] = -r;
            }

            return deltas;
        }

        public LeaderboardItem[] GetLeaderboard(IEnumerable<RosterEntry> roster)
        {
            var entries = new List<RosterEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (roster != null)
            {
                foreach (RosterEntry entry in roster)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.Name))
                    {
                        continue;
                    }

                    string name = entry.Name.Trim();
                    if (seen.Add(name))
                    {
                        entries.Add(new RosterEntry(name, entry.IsExcluded));
                    }
                }
            }

            bool applyReducedDisplay = _totalDraws > 0 && _reducedWeightNames.Count > 0;
            int peerMedian = 0;
            int peerMax = 0;
            int positivePeers = 0;
            int peerTotal = 0;

            if (applyReducedDisplay)
            {
                var peerCounts = new List<int>(entries.Count);
                for (int i = 0; i < entries.Count; i++)
                {
                    RosterEntry entry = entries[i];
                    if (entry.IsExcluded || _reducedWeightNames.Contains(entry.Name))
                    {
                        continue;
                    }

                    StudentDrawRecord rec;
                    int c = _records.TryGetValue(entry.Name, out rec) ? rec.DrawCount : 0;
                    peerCounts.Add(c);
                }

                if (peerCounts.Count == 0)
                {
                    for (int i = 0; i < entries.Count; i++)
                    {
                        RosterEntry entry = entries[i];
                        if (_reducedWeightNames.Contains(entry.Name))
                        {
                            continue;
                        }

                        StudentDrawRecord rec;
                        int c = _records.TryGetValue(entry.Name, out rec) ? rec.DrawCount : 0;
                        peerCounts.Add(c);
                    }
                }

                peerTotal = peerCounts.Count;
                if (peerTotal > 0)
                {
                    peerCounts.Sort();
                    peerMax = peerCounts[peerTotal - 1];
                    int mid = peerTotal / 2;
                    peerMedian = (peerTotal % 2 == 1)
                        ? peerCounts[mid]
                        : (int)Math.Round((peerCounts[mid - 1] + peerCounts[mid]) * 0.5, MidpointRounding.AwayFromZero);

                    for (int i = 0; i < peerTotal; i++)
                    {
                        if (peerCounts[i] > 0)
                        {
                            positivePeers++;
                        }
                    }
                }
                else
                {
                    applyReducedDisplay = false;
                }
            }

            var rawItems = new List<LeaderboardItem>(entries.Count);
            foreach (RosterEntry entry in entries)
            {
                StudentDrawRecord rec;
                int count = 0;
                DateTime? lastUtc = null;
                if (_records.TryGetValue(entry.Name, out rec))
                {
                    count = rec.DrawCount;
                    lastUtc = rec.LastDrawUtc;
                }

                if (applyReducedDisplay && !entry.IsExcluded && _reducedWeightNames.Contains(entry.Name))
                {
                    int jitter = ComputeDisplayJitter(entry.Name);
                    int target;
                    if (peerMedian > 0)
                    {
                        target = peerMedian + jitter;
                    }
                    else if (positivePeers * 100 >= peerTotal * 35)
                    {
                        target = 1 + (jitter > 0 ? 1 : 0);
                    }
                    else
                    {
                        target = 0;
                    }

                    int cap = peerMax > 1 ? (peerMax - 1) : peerMax;
                    if (target > cap)
                    {
                        target = cap;
                    }

                    if (target < 0)
                    {
                        target = 0;
                    }

                    if (target > count)
                    {
                        count = target;
                    }
                }

                rawItems.Add(new LeaderboardItem(0, entry.Name, count, entry.IsExcluded, lastUtc));
            }

            rawItems.Sort((a, b) =>
            {
                int cmp = b.DrawCount.CompareTo(a.DrawCount);
                if (cmp != 0) return cmp;
                return StringComparer.Ordinal.Compare(a.Name, b.Name);
            });

            var ranked = new LeaderboardItem[rawItems.Count];
            for (int i = 0; i < rawItems.Count; i++)
            {
                LeaderboardItem item = rawItems[i];
                ranked[i] = new LeaderboardItem(i + 1, item.Name, item.DrawCount, item.IsExcluded, item.LastDrawUtc);
            }

            return ranked;
        }

        private static int ComputeDisplayJitter(string name)
        {
            ulong h = MixNameSeed(0x517CC1B727220A95L, name ?? string.Empty);
            int bucket = (int)(h % 3UL);
            return bucket - 1; // -1, 0, or +1
        }

        public DynamicWeightSnapshot ExportSnapshot()
        {
            var snap = new DynamicWeightSnapshot
            {
                Version = DynamicWeightSnapshot.CurrentVersion,
                TotalDraws = _totalDraws,
                LastSelectedName = _lastSelectedName ?? string.Empty,
                RecentDraws = new List<string>(_recentDraws),
                ChenState = _chenState.Clone(),
                LessonState = _lessonState.Clone(),
                ScenarioState = _scenarioRecognizer.ExportState(),
                LearnedLessonDrawTarget = _learnedLessonDrawTarget,
                CompletedLessonCount = _completedLessonCount,
                Students = _records.Values
                    .OrderBy(r => r.Name, StringComparer.Ordinal)
                    .Select(r => r.Clone())
                    .ToList()
            };
            return snap;
        }

        public void ImportSnapshot(DynamicWeightSnapshot snapshot)
        {
            _records.Clear();
            _recentDraws.Clear();
            _chenState = new ChenEasterEggState();
            _lessonState = new LessonState();
            _scenarioRecognizer.ResetLearning();
            _activeSubsetSignature = string.Empty;
            _subsetCycleCounts.Clear();
            _burstRecentDraws.Clear();
            _learnedLessonDrawTarget = _config.DefaultLessonDrawTarget;
            _completedLessonCount = 0;
            _totalDraws = 0;
            _lastSelectedName = string.Empty;
            _strictCoverageTriggerCount = 0;
            _strictCoverageFairnessBlockedCount = 0;

            if (snapshot == null)
            {
                return;
            }

            _totalDraws = snapshot.TotalDraws < 0 ? 0 : snapshot.TotalDraws;
            _lastSelectedName = snapshot.LastSelectedName ?? string.Empty;

            int historyLimit = Math.Max(RecentHistoryLimit, _config.CwjFairnessWindow);
            if (snapshot.RecentDraws != null)
            {
                int limit = Math.Min(snapshot.RecentDraws.Count, historyLimit);
                for (int i = 0; i < limit; i++)
                {
                    string name = snapshot.RecentDraws[i];
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        _recentDraws.Add(name.Trim());
                    }
                }
            }

            if (snapshot.ChenState != null)
            {
                _chenState = new ChenEasterEggState
                {
                    IsEnabled = snapshot.ChenState.IsEnabled
                };
            }

            // Migrate v1 -> v2 conservatively: preserve all draw history and toggle,
            // ignore deprecated Stage 1 fixed-probability fields, and initialize fresh lesson state.
            if (snapshot.Version >= 2)
            {
                if (snapshot.LessonState != null)
                {
                    _lessonState = snapshot.LessonState.Clone();
                }

                if (!double.IsNaN(snapshot.LearnedLessonDrawTarget) &&
                    !double.IsInfinity(snapshot.LearnedLessonDrawTarget) &&
                    snapshot.LearnedLessonDrawTarget > 0.0)
                {
                    _learnedLessonDrawTarget = Clamp(
                        snapshot.LearnedLessonDrawTarget,
                        _config.MinLessonDrawTarget,
                        _config.MaxLessonDrawTarget);
                }

                _completedLessonCount = snapshot.CompletedLessonCount < 0 ? 0 : snapshot.CompletedLessonCount;
            }

            // Migrate v2 -> v3 conservatively: preserve v2 state and load learned scenario prototypes if present.
            if (snapshot.Version >= 3 && snapshot.ScenarioState != null)
            {
                _scenarioRecognizer.ImportState(snapshot.ScenarioState);
            }

            if (snapshot.Students != null)
            {
                foreach (StudentDrawRecord rec in snapshot.Students)
                {
                    if (rec == null || string.IsNullOrWhiteSpace(rec.Name))
                    {
                        continue;
                    }

                    string name = rec.Name.Trim();
                    _records[name] = new StudentDrawRecord(
                        name,
                        rec.DrawCount,
                        rec.EffectiveCountOffset,
                        rec.LastDrawRound,
                        rec.LastDrawUtc);
                }
            }
        }

        public void Reset()
        {
            bool chenEnabled = _chenState == null || _chenState.IsEnabled;
            bool wasLessonActive = _lessonState != null && _lessonState.IsActive;
            string currentLessonId = wasLessonActive ? _lessonState.LessonId : string.Empty;
            int currentTarget = wasLessonActive ? _lessonState.LessonDrawTarget : 0;

            _records.Clear();
            _recentDraws.Clear();
            _activeSubsetSignature = string.Empty;
            _subsetCycleCounts.Clear();
            _burstRecentDraws.Clear();
            _scenarioRecognizer.ResetTransientCadence();
            _chenState = new ChenEasterEggState { IsEnabled = chenEnabled };
            _lessonState = new LessonState
            {
                LessonId = currentLessonId,
                LessonDrawTarget = currentTarget,
                IsActive = wasLessonActive
            };
            _learnedLessonDrawTarget = _config.DefaultLessonDrawTarget;
            _completedLessonCount = 0;
            _totalDraws = 0;
            _lastSelectedName = string.Empty;
            _strictCoverageTriggerCount = 0;
            _strictCoverageFairnessBlockedCount = 0;
        }

        private void RefreshSubsetCycleState(IList<string> activeCandidates)
        {
            string signature = ComputeSubsetSignature(activeCandidates);
            if (!string.Equals(_activeSubsetSignature, signature, StringComparison.Ordinal))
            {
                _activeSubsetSignature = signature;
                _subsetCycleCounts.Clear();
                return;
            }

            if (_subsetCycleCounts.Count == 0)
            {
                return;
            }

            for (int i = 0; i < activeCandidates.Count; i++)
            {
                string key = (activeCandidates[i] ?? string.Empty).Trim();
                int count;
                if (!_subsetCycleCounts.TryGetValue(key, out count) || count <= 0)
                {
                    return;
                }
            }

            // Every member of the active subset has been picked at least once: start a new cycle.
            _subsetCycleCounts.Clear();
        }

        private void UpdateTransientScenarioTrackers(
            IList<string> activeCandidates,
            string winner,
            ScenarioStrategyModulation observed)
        {
            if (observed != null && observed.SmallPoolConfidence > 0.0)
            {
                string signature = ComputeSubsetSignature(activeCandidates);
                if (!string.Equals(_activeSubsetSignature, signature, StringComparison.Ordinal))
                {
                    _activeSubsetSignature = signature;
                    _subsetCycleCounts.Clear();
                }

                int current;
                _subsetCycleCounts.TryGetValue(winner, out current);
                _subsetCycleCounts[winner] = current + 1;

                bool allCovered = true;
                for (int i = 0; i < activeCandidates.Count; i++)
                {
                    string key = (activeCandidates[i] ?? string.Empty).Trim();
                    int c;
                    if (!_subsetCycleCounts.TryGetValue(key, out c) || c <= 0)
                    {
                        allCovered = false;
                        break;
                    }
                }

                if (allCovered)
                {
                    _subsetCycleCounts.Clear();
                }
            }

            _burstRecentDraws.Remove(winner);
            _burstRecentDraws.Insert(0, winner);
            int burstCap = Math.Min(Math.Max(1, activeCandidates.Count - 1), 8);
            while (_burstRecentDraws.Count > burstCap)
            {
                _burstRecentDraws.RemoveAt(_burstRecentDraws.Count - 1);
            }
        }

        private static string ComputeSubsetSignature(IList<string> candidates)
        {
            if (candidates == null || candidates.Count == 0)
            {
                return string.Empty;
            }

            var unique = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<string>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                string raw = candidates[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string trimmed = raw.Trim();
                if (unique.Add(trimmed))
                {
                    list.Add(trimmed);
                }
            }

            list.Sort(StringComparer.Ordinal);
            return string.Join("\u001F", list.ToArray());
        }

        private void CommitCompletedLesson()
        {
            if (_lessonState == null || _lessonState.TotalDrawCount <= 0)
            {
                return;
            }

            double observed = Clamp(_lessonState.TotalDrawCount, _config.MinLessonDrawTarget, _config.MaxLessonDrawTarget);
            if (_completedLessonCount <= 0)
            {
                // Blend first real lesson gently with cold-start prior so a single outlier lesson
                // cannot swing the estimate wildly.
                _learnedLessonDrawTarget = Clamp(
                    ((1.0 - _config.LessonTargetEmaAlpha) * _learnedLessonDrawTarget) + (_config.LessonTargetEmaAlpha * observed),
                    _config.MinLessonDrawTarget,
                    _config.MaxLessonDrawTarget);
            }
            else
            {
                _learnedLessonDrawTarget = Clamp(
                    ((1.0 - _config.LessonTargetEmaAlpha) * _learnedLessonDrawTarget) + (_config.LessonTargetEmaAlpha * observed),
                    _config.MinLessonDrawTarget,
                    _config.MaxLessonDrawTarget);
            }

            _completedLessonCount++;
        }

        private static double ComputeBalanceMultiplier(double effectiveCount, double avgEffective, double beta)
        {
            double diff = Clamp(effectiveCount - avgEffective, -MaxBalanceDeviation, MaxBalanceDeviation);
            return Math.Exp(-beta * diff);
        }

        private double ComputeCooldownFactor(string name)
        {
            if (_totalDraws <= 0)
            {
                return 1.0;
            }

            int lastRound = GetLastDrawRound(name);
            if (lastRound < 0)
            {
                return 1.0;
            }

            int gap = Math.Max(1, _totalDraws - lastRound);
            double suppression = CooldownAmplitude * Math.Pow(CooldownDecay, gap - 1);
            return Clamp(1.0 - suppression, 0.05, 1.0);
        }

        private void RecordDraw(string winner, bool cwjPresentInPool, DateTime nowUtc)
        {
            _totalDraws++;
            _lastSelectedName = winner;

            StudentDrawRecord rec;
            if (!_records.TryGetValue(winner, out rec))
            {
                rec = new StudentDrawRecord(winner);
                _records[winner] = rec;
            }

            rec.DrawCount++;
            rec.LastDrawRound = _totalDraws;
            rec.LastDrawUtc = nowUtc;

            int historyLimit = Math.Max(RecentHistoryLimit, _config.CwjFairnessWindow);
            _recentDraws.Insert(0, winner);
            if (_recentDraws.Count > historyLimit)
            {
                _recentDraws.RemoveAt(_recentDraws.Count - 1);
            }

            if (_lessonState.IsActive)
            {
                _lessonState.TotalDrawCount++;
            }

            if (string.Equals(winner, PriorityStudentName, StringComparison.Ordinal))
            {
                if (_lessonState.IsActive)
                {
                    _lessonState.CwjHasBeenSelected = true;
                }

                _lessonState.CwjMissCount = 0;
            }
            else if (cwjPresentInPool && !_lessonState.CwjHasBeenSelected)
            {
                _lessonState.CwjMissCount++;
            }
        }

        private int GetLastDrawRound(string name)
        {
            StudentDrawRecord rec;
            return _records.TryGetValue(name, out rec) ? rec.LastDrawRound : -1;
        }

        private static double GetEffectiveCount(StudentDrawRecord rec)
        {
            return rec.DrawCount + rec.EffectiveCountOffset;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static long GenerateSessionSalt()
        {
            byte[] guidBytes = Guid.NewGuid().ToByteArray();
            long lo = BitConverter.ToInt64(guidBytes, 0);
            long hi = BitConverter.ToInt64(guidBytes, 8);
            long salt = MixSessionDaySeed(lo ^ DateTime.UtcNow.Ticks, hi);
            return salt == 0 ? 1L : salt;
        }

        private static long GetLocalDateTicks(DateTime nowUtc)
        {
            if (nowUtc.Ticks > TimeSpan.TicksPerDay && nowUtc.Ticks < DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay)
            {
                DateTime utc = nowUtc.Kind == DateTimeKind.Utc
                    ? nowUtc
                    : DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
                return utc.ToLocalTime().Date.Ticks;
            }

            return nowUtc.Date.Ticks;
        }

        private static long MixSessionDaySeed(long a, long b)
        {
            unchecked
            {
                ulong z = (ulong)a ^ ((ulong)b * 0x9E3779B97F4A7C15UL) ^ 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return (long)(z ^ (z >> 31));
            }
        }

        private static ulong MixNameSeed(long seed, string name)
        {
            unchecked
            {
                ulong h = 14695981039346656037UL;
                for (int i = 0; i < name.Length; i++)
                {
                    char c = name[i];
                    h ^= (byte)(c & 0xFF);
                    h *= 1099511628211UL;
                    h ^= (byte)(c >> 8);
                    h *= 1099511628211UL;
                }

                ulong state = ((ulong)seed ^ (h * 0x9E3779B97F4A7C15UL));
                return state == 0 ? 0x9E3779B97F4A7C15UL : state;
            }
        }

        private static ulong NextUInt64(ref ulong state)
        {
            unchecked
            {
                ulong z = (state += 0x9E3779B97F4A7C15UL);
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        private static double NextUnitDouble(ref ulong state)
        {
            return (NextUInt64(ref state) >> 11) * (1.0 / (1UL << 53));
        }
    }
}