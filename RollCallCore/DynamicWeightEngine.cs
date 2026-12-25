using System;
using System.Collections.Generic;
using System.Linq;

namespace RollCallCore
{
    /// <summary>
    /// Two-stage dynamic weight selection engine:
    /// Stage 1: Independent priority probability pool for "陈文俊" when present and active
    ///          (15% base, drops to 5% after hit, recovers to 15% after 10 min, +5% per miss,
    ///           boosts to 30% at 4 consecutive misses, capped at 30%).
    /// Stage 2: Remaining active students enter a unified maximum-entropy Boltzmann pool:
    ///          - Base + session/day fortune perturbation: P_base = 1/M, name-bound zero-sum delta_i
    ///            in [-0.35*P_base, +0.35*P_base], fixed per app session (refreshes on restart or new day).
    ///          - Unified bilateral equilibrium multiplier (merges long-term count &amp; wait-gap):
    ///            E_i = exp(-0.50 * clamp(effectiveCount_i - avgEffective, -4, +4)).
    ///          - Smooth exponential short-term cooldown (replaces fixed-window penalty):
    ///            C_i = 0 for immediately previous pick when M &gt; 1, else 1 - 0.70 * 0.82^(gap - 1).
    ///          - Final weight w_i = max(0, P_base + delta_i) * E_i * C_i, then normalized.
    /// Easter egg: "陈文俊" priority pool can be toggled on/off via SetChenEasterEggEnabled (default on).
    ///             When enabled, 陈文俊 only enters the Stage 1 priority pool once he has been
    ///             absent from the last ChenAntiRepeatExemptionWindow draws; right after a hit he
    ///             sits out that window and competes in the normal Stage 2 pool instead, so the
    ///             easter egg can never fire twice inside 5 consecutive draws.
    /// </summary>
    public sealed class DynamicWeightEngine
    {
        public const string PriorityStudentName = "陈文俊";
        /// <summary>
        /// Number of draws 陈文俊 sits out after being selected: while the gap since his last
        /// draw is smaller than this value he is not eligible for the Stage 1 priority pool.
        /// </summary>
        public const int ChenAntiRepeatExemptionWindow = 5;
        public const int RecentHistoryLimit = 100;
        public const double PerturbationRatio = 0.35;
        public const double BalanceStrengthBeta = 0.50;
        public const double MaxBalanceDeviation = 4.0;
        public const double CooldownAmplitude = 0.70;
        public const double CooldownDecay = 0.82;

        private readonly Dictionary<string, StudentDrawRecord> _records =
            new Dictionary<string, StudentDrawRecord>(StringComparer.Ordinal);
        private readonly List<string> _recentDraws = new List<string>(RecentHistoryLimit);
        private ChenEasterEggState _chenState = new ChenEasterEggState();
        private long _sessionSalt;
        private int _totalDraws;
        private string _lastSelectedName = string.Empty;

        public DynamicWeightEngine()
            : this(GenerateSessionSalt())
        {
        }

        public DynamicWeightEngine(long sessionSalt)
        {
            _sessionSalt = sessionSalt == 0 ? unchecked((long)0x9E3779B97F4A7C15UL) : sessionSalt;
        }

        public int TotalDraws => _totalDraws;
        public string LastSelectedName => _lastSelectedName;
        public long SessionSalt => _sessionSalt;
        public bool IsChenEasterEggEnabled => _chenState.IsEnabled;

        public void SetChenEasterEggEnabled(bool enabled)
        {
            _chenState.IsEnabled = enabled;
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

        public double GetCurrentChenProbability(DateTime nowUtc)
        {
            double p = SanitizeProbability(_chenState.CurrentProbability);
            if (_chenState.LastHitUtc.HasValue &&
                (nowUtc - _chenState.LastHitUtc.Value) >= ChenEasterEggState.CooldownRecoveryDuration &&
                p < ChenEasterEggState.BaseProbability)
            {
                p = ChenEasterEggState.BaseProbability;
            }

            if (_chenState.ConsecutiveMisses >= ChenEasterEggState.BoostMissThreshold)
            {
                return ChenEasterEggState.MaxProbability;
            }

            return Clamp(p, ChenEasterEggState.MinProbability, ChenEasterEggState.MaxProbability);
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

            // Compute average effective draw count among existing known students in this roster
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

            if (uniqueActive.Count == 1)
            {
                string only = uniqueActive[0];
                if (string.Equals(only, PriorityStudentName, StringComparison.Ordinal) && _chenState.IsEnabled)
                {
                    RecordChenHit(nowUtc);
                }

                RecordDraw(only, nowUtc);
                return only;
            }

            // Stage 1: Independent priority probability pool for 陈文俊
            // (skipped when disabled, or while he is still sitting out the post-hit window)
            bool hasChen = IsChenPriorityActive() && seen.Contains(PriorityStudentName);
            IList<string> stage2Pool = uniqueActive;
            if (hasChen)
            {
                double pChen = PrepareChenProbabilityForEvaluation(nowUtc);
                double roll = random.NextDouble();
                if (roll < pChen)
                {
                    RecordChenHit(nowUtc);
                    RecordDraw(PriorityStudentName, nowUtc);
                    return PriorityStudentName;
                }

                RecordChenMiss(pChen);

                // Stage 2 excludes 陈文俊 so independent判定 does not double-count into the weighted pool
                var remaining = new List<string>(uniqueActive.Count - 1);
                for (int i = 0; i < uniqueActive.Count; i++)
                {
                    if (!string.Equals(uniqueActive[i], PriorityStudentName, StringComparison.Ordinal))
                    {
                        remaining.Add(uniqueActive[i]);
                    }
                }

                stage2Pool = remaining;
            }

            if (stage2Pool.Count == 0)
            {
                RecordDraw(uniqueActive[0], nowUtc);
                return uniqueActive[0];
            }

            if (stage2Pool.Count == 1)
            {
                string onlyRemaining = stage2Pool[0];
                RecordDraw(onlyRemaining, nowUtc);
                return onlyRemaining;
            }

            // Stage 2: Unified Boltzmann equilibrium + smooth cooldown + session-fixed perturbation
            long sessionDaySeed = ComputeSessionDaySeed(nowUtc);
            CandidateProbability[] distribution = ComputePoolProbabilities(stage2Pool, sessionDaySeed);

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

            RecordDraw(winner, nowUtc);
            return winner;
        }

        /// <summary>
        /// Computes the exact per-student dynamic probability breakdown for a candidate pool.
        /// Pure read-only calculation (does not mutate engine state).
        /// </summary>
        public CandidateProbability[] ComputePoolProbabilities(IList<string> candidates, long timeSeed)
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
                    new CandidateProbability(candidates[0], 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0)
                };
            }

            double baseProb = 1.0 / m;
            double maxAbsDelta = baseProb * PerturbationRatio;
            double[] deltas = GenerateNameBoundZeroSumPerturbations(candidates, maxAbsDelta, timeSeed);

            double[] effectiveCounts = new double[m];
            double totalEffective = 0.0;
            for (int i = 0; i < m; i++)
            {
                string lookup = (candidates[i] ?? string.Empty).Trim();
                StudentDrawRecord rec;
                double eff = _records.TryGetValue(lookup, out rec) ? GetEffectiveCount(rec) : 0.0;
                effectiveCounts[i] = eff;
                totalEffective += eff;
            }

            double avgEffective = totalEffective / m;
            double[] balanceArr = new double[m];
            double[] cooldownArr = new double[m];
            double[] rawWeights = new double[m];
            double totalWeight = 0.0;

            bool hardAntiRepeatApplies = m > 1 && !string.IsNullOrEmpty(_lastSelectedName);
            for (int i = 0; i < m; i++)
            {
                string name = (candidates[i] ?? string.Empty).Trim();
                double balance = ComputeBalanceMultiplier(effectiveCounts[i], avgEffective);
                double cooldown;

                // 陈文俊 sits out the draws right after a hit: he is neither in the Stage 1
                // priority pool nor eligible in Stage 2, so a hit can never repeat inside
                // ChenAntiRepeatExemptionWindow consecutive draws.
                bool chenSittingOut = _chenState.IsEnabled &&
                    string.Equals(name, PriorityStudentName, StringComparison.Ordinal) &&
                    !IsChenPriorityActive();

                if (chenSittingOut ||
                    (hardAntiRepeatApplies &&
                     string.Equals(name, _lastSelectedName, StringComparison.Ordinal)))
                {
                    cooldown = 0.0;
                    rawWeights[i] = 0.0;
                }
                else
                {
                    cooldown = ComputeCooldownFactor(name);
                    double p0 = Math.Max(0.0, baseProb + deltas[i]);
                    rawWeights[i] = p0 * balance * cooldown;
                    totalWeight += rawWeights[i];
                }

                balanceArr[i] = balance;
                cooldownArr[i] = cooldown;
            }

            // Defensive fallback if all weights somehow evaluated to 0
            if (totalWeight <= 0.0)
            {
                for (int i = 0; i < m; i++)
                {
                    rawWeights[i] = 1.0;
                }

                totalWeight = m;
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
                    balance);
            }

            return result;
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
                double u = NextUnitDouble(ref state) * 2.0 - 1.0; // [-1.0, +1.0)
                raw[i] = u;
                sum += u;
            }

            double mean = sum / count;
            double maxAbs = 0.0;
            for (int i = 0; i < count; i++)
            {
                double centered = raw[i] - mean;
                raw[i] = centered;
                double abs = Math.Abs(centered);
                if (abs > maxAbs)
                {
                    maxAbs = abs;
                }
            }

            double scale = maxAbs > 1.0 ? (1.0 / maxAbs) : 1.0;
            for (int i = 0; i < count; i++)
            {
                deltas[i] = raw[i] * scale * maxAbsDelta;
            }

            return deltas;
        }

        /// <summary>
        /// Generates a bounded zero-sum perturbation array via paired symmetric sampling so every
        /// entry strictly satisfies |delta_i| &lt;= maxAbsDelta and sum(delta_i) == 0.
        /// </summary>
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

        public LeaderboardItem[] GetLeaderboard(IEnumerable<RosterEntry> fullRoster)
        {
            if (fullRoster == null)
            {
                return new LeaderboardItem[0];
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var rows = new List<LeaderboardItem>();
            foreach (RosterEntry entry in fullRoster)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Name))
                {
                    continue;
                }

                string name = entry.Name.Trim();
                if (!seen.Add(name))
                {
                    continue;
                }

                StudentDrawRecord rec;
                int count = 0;
                DateTime? lastUtc = null;
                if (_records.TryGetValue(name, out rec))
                {
                    count = rec.DrawCount;
                    lastUtc = rec.LastDrawUtc;
                }

                rows.Add(new LeaderboardItem(0, name, count, entry.IsExcluded, lastUtc));
            }

            rows.Sort((a, b) =>
            {
                int cmp = b.DrawCount.CompareTo(a.DrawCount);
                if (cmp != 0) return cmp;

                if (a.IsExcluded != b.IsExcluded)
                {
                    return a.IsExcluded ? 1 : -1;
                }

                return StringComparer.Ordinal.Compare(a.Name, b.Name);
            });

            var ranked = new LeaderboardItem[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                LeaderboardItem r = rows[i];
                ranked[i] = new LeaderboardItem(i + 1, r.Name, r.DrawCount, r.IsExcluded, r.LastDrawUtc);
            }

            return ranked;
        }

        public DynamicWeightSnapshot ExportSnapshot()
        {
            var snapshot = new DynamicWeightSnapshot
            {
                Version = DynamicWeightSnapshot.CurrentVersion,
                TotalDraws = _totalDraws,
                LastSelectedName = _lastSelectedName ?? string.Empty,
                RecentDraws = new List<string>(_recentDraws),
                ChenState = _chenState.Clone(),
                Students = _records.Values
                    .OrderBy(r => r.Name, StringComparer.Ordinal)
                    .Select(r => r.Clone())
                    .ToList()
            };
            return snapshot;
        }

        public void ImportSnapshot(DynamicWeightSnapshot snapshot)
        {
            Reset();
            if (snapshot == null)
            {
                return;
            }

            _totalDraws = Math.Max(0, snapshot.TotalDraws);
            _lastSelectedName = string.IsNullOrWhiteSpace(snapshot.LastSelectedName)
                ? string.Empty
                : snapshot.LastSelectedName.Trim();

            if (snapshot.RecentDraws != null)
            {
                int take = Math.Min(RecentHistoryLimit, snapshot.RecentDraws.Count);
                for (int i = 0; i < take; i++)
                {
                    string n = snapshot.RecentDraws[i];
                    if (!string.IsNullOrWhiteSpace(n))
                    {
                        _recentDraws.Add(n.Trim());
                    }
                }
            }

            if (snapshot.ChenState != null)
            {
                _chenState = new ChenEasterEggState
                {
                    IsEnabled = snapshot.ChenState.IsEnabled,
                    CurrentProbability = SanitizeProbability(snapshot.ChenState.CurrentProbability),
                    ConsecutiveMisses = Math.Max(0, snapshot.ChenState.ConsecutiveMisses),
                    LastHitUtc = snapshot.ChenState.LastHitUtc
                };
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
            _records.Clear();
            _recentDraws.Clear();
            _chenState = new ChenEasterEggState { IsEnabled = chenEnabled };
            _totalDraws = 0;
            _lastSelectedName = string.Empty;
        }

        private static double ComputeBalanceMultiplier(double effectiveCount, double avgEffective)
        {
            double diff = Clamp(effectiveCount - avgEffective, -MaxBalanceDeviation, MaxBalanceDeviation);
            return Math.Exp(-BalanceStrengthBeta * diff);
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

        /// <summary>
        /// Whether 陈文俊 is currently eligible for the Stage 1 priority pool.
        /// Requires the easter egg to be on and his last draw (if any) to be at least
        /// ChenAntiRepeatExemptionWindow draws in the past, so a hit always buys him
        /// a full 5-draw rest during which he competes as an ordinary candidate.
        /// </summary>
        private bool IsChenPriorityActive()
        {
            if (!_chenState.IsEnabled)
            {
                return false;
            }

            int lastRound = GetLastDrawRound(PriorityStudentName);
            if (lastRound < 0)
            {
                return true;
            }

            return (_totalDraws - lastRound) >= ChenAntiRepeatExemptionWindow;
        }

        private double PrepareChenProbabilityForEvaluation(DateTime nowUtc)
        {
            double p = SanitizeProbability(_chenState.CurrentProbability);
            if (_chenState.LastHitUtc.HasValue &&
                (nowUtc - _chenState.LastHitUtc.Value) >= ChenEasterEggState.CooldownRecoveryDuration &&
                p < ChenEasterEggState.BaseProbability)
            {
                p = ChenEasterEggState.BaseProbability;
                _chenState.CurrentProbability = p;
            }

            if (_chenState.ConsecutiveMisses >= ChenEasterEggState.BoostMissThreshold)
            {
                p = ChenEasterEggState.MaxProbability;
                _chenState.CurrentProbability = p;
            }

            return Clamp(p, ChenEasterEggState.MinProbability, ChenEasterEggState.MaxProbability);
        }

        private void RecordChenHit(DateTime nowUtc)
        {
            _chenState.CurrentProbability = ChenEasterEggState.MinProbability;
            _chenState.ConsecutiveMisses = 0;
            _chenState.LastHitUtc = nowUtc;
        }

        private void RecordChenMiss(double evaluatedProbability)
        {
            _chenState.ConsecutiveMisses++;
            if (_chenState.ConsecutiveMisses >= ChenEasterEggState.BoostMissThreshold)
            {
                _chenState.CurrentProbability = ChenEasterEggState.MaxProbability;
            }
            else
            {
                _chenState.CurrentProbability = Clamp(
                    evaluatedProbability + ChenEasterEggState.MissIncrement,
                    ChenEasterEggState.MinProbability,
                    ChenEasterEggState.MaxProbability);
            }
        }

        private void RecordDraw(string winner, DateTime nowUtc)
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

            _recentDraws.Insert(0, winner);
            if (_recentDraws.Count > RecentHistoryLimit)
            {
                _recentDraws.RemoveAt(_recentDraws.Count - 1);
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

        private static double SanitizeProbability(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return ChenEasterEggState.BaseProbability;
            }

            return Clamp(value, ChenEasterEggState.MinProbability, ChenEasterEggState.MaxProbability);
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
                // Deterministic 64-bit FNV-1a hash of UTF-16 chars mixed with session seed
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
            // 53-bit precision uniform double in [0.0, 1.0)
            return (NextUInt64(ref state) >> 11) * (1.0 / (1UL << 53));
        }
    }
}