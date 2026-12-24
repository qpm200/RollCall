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
    /// Stage 2: Remaining active students enter a single dynamic weighted pool:
    ///          P_base = 1/M, bounded zero-sum time-seed perturbation delta_i in [-0.14*P_base, +0.14*P_base],
    ///          relative multipliers a_i in [-0.67, 0] (recent 20 draws), b_i in [0, +0.30] (round gap),
    ///          c_i in [-0.31, -0.124] (top-K above-average draw counts descending),
    ///          mid-term 100-round multiplier n_i in [0.75, 1.25] (prop_2mu relative to expected window count),
    ///          hard anti-repeat (0 weight for immediately previous pick when M > 1), then normalized.
    /// Easter egg: "陈文俊" priority pool can be toggled on/off via SetChenEasterEggEnabled (default on).
    ///             While enabled, 陈文俊's anti-repeat exemption covers the last 5 draws: he is exempt from
    ///             hard anti-repeat zeroing and the a_i contributions from draws within the last 5 positions.
    /// </summary>
    public sealed class DynamicWeightEngine
    {
        public const string PriorityStudentName = "陈文俊";
        public const int ChenAntiRepeatExemptionWindow = 5;
        public const int RecentWindowSize = 20;
        public const int MidTermWindowSize = 100;
        public const double PerturbationRatio = 0.14;
        public const double MaxRecentPenalty = -0.67;
        public const double MaxGapBonus = 0.30;
        public const double MaxFrequencyPenalty = -0.31;
        public const double MinFrequencyPenalty = -0.124;
        public const int MaxFrequencyPenaltyRankCount = 10;
        public const double MinMultiplierFloor = 0.10;
        public const double MidTermMinMultiplier = 0.75;
        public const double MidTermMaxMultiplier = 1.25;

        private readonly Dictionary<string, StudentDrawRecord> _records =
            new Dictionary<string, StudentDrawRecord>(StringComparer.Ordinal);
        private readonly List<string> _recentDraws = new List<string>(MidTermWindowSize);
        private ChenEasterEggState _chenState = new ChenEasterEggState();
        private int _totalDraws;
        private string _lastSelectedName = string.Empty;

        public int TotalDraws => _totalDraws;
        public string LastSelectedName => _lastSelectedName;
        public bool IsChenEasterEggEnabled => _chenState.IsEnabled;

        public void SetChenEasterEggEnabled(bool enabled)
        {
            _chenState.IsEnabled = enabled;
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
                string n = activeNames[i];
                if (!string.IsNullOrWhiteSpace(n))
                {
                    string trimmed = n.Trim();
                    if (seen.Add(trimmed))
                    {
                        uniqueActive.Add(trimmed);
                    }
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

            // Stage 1: Independent priority probability pool for 陈文俊 (skipped when easter egg disabled)
            bool hasChen = _chenState.IsEnabled && seen.Contains(PriorityStudentName);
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

            // Stage 2: Dynamic weighted pool for remaining students
            long timeSeed = MixTimeSeed(nowUtc.Ticks, _totalDraws, stage2Pool.Count);
            CandidateProbability[] distribution = ComputePoolProbabilities(stage2Pool, timeSeed);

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
                    new CandidateProbability(candidates[0], 1.0, 0.0, 0.0, 0.0, 0.0, 1.0)
                };
            }

            double baseProb = 1.0 / m;
            double maxAbsDelta = baseProb * PerturbationRatio;
            double[] deltas = GenerateZeroSumPerturbations(m, maxAbsDelta, timeSeed);

            // Precompute parameter a_i in [-0.67, 0] from recent 20 draws
            // Easter-egg exemption: while enabled, Chen Wenjun is exempt from a_i contributions in the last 5 draws.
            var recentPenalties = new Dictionary<string, double>(StringComparer.Ordinal);
            int recentPenaltyCount = Math.Min(RecentWindowSize, _recentDraws.Count);
            for (int idx = 0; idx < recentPenaltyCount; idx++)
            {
                // idx == 0 is the most recent draw (rank k = 1), idx == 19 is oldest in a-window (rank k = 20)
                int k = idx + 1;
                string recentName = _recentDraws[idx];
                if (_chenState.IsEnabled &&
                    k <= ChenAntiRepeatExemptionWindow &&
                    string.Equals(recentName, PriorityStudentName, StringComparison.Ordinal))
                {
                    continue;
                }

                double contribution = MaxRecentPenalty * ((RecentWindowSize + 1 - k) / (double)RecentWindowSize);
                double acc;
                if (recentPenalties.TryGetValue(recentName, out acc))
                {
                    recentPenalties[recentName] = Math.Max(MaxRecentPenalty, acc + contribution);
                }
                else
                {
                    recentPenalties[recentName] = Math.Max(MaxRecentPenalty, contribution);
                }
            }

            // Precompute mid-term 100-round counts for n_i in [0.75, 1.25] (prop_2mu)
            var candidateSet = new HashSet<string>(candidates, StringComparer.Ordinal);
            var midTermCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            int midTermPoolDraws = 0;
            int midTermWindowCount = Math.Min(MidTermWindowSize, _recentDraws.Count);
            for (int idx = 0; idx < midTermWindowCount; idx++)
            {
                string drawName = _recentDraws[idx];
                if (!candidateSet.Contains(drawName))
                {
                    continue;
                }

                midTermPoolDraws++;
                int existingCnt;
                midTermCounts[drawName] = midTermCounts.TryGetValue(drawName, out existingCnt)
                    ? existingCnt + 1
                    : 1;
            }

            double midTermExpected = midTermPoolDraws > 0 ? (midTermPoolDraws / (double)m) : 0.0;

            // Precompute parameter c_i in [-0.31, -0.124] for top-K above-average total draw counts (descending)
            double[] effectiveCounts = new double[m];
            double totalEffective = 0.0;
            for (int i = 0; i < m; i++)
            {
                StudentDrawRecord rec;
                double eff = _records.TryGetValue(candidates[i], out rec) ? GetEffectiveCount(rec) : 0.0;
                effectiveCounts[i] = eff;
                totalEffective += eff;
            }

            double avgEffective = totalEffective / m;
            var highFreqIndices = new List<int>();
            for (int i = 0; i < m; i++)
            {
                if (effectiveCounts[i] > avgEffective + 1e-9 && effectiveCounts[i] > 0.0)
                {
                    highFreqIndices.Add(i);
                }
            }

            highFreqIndices.Sort((i1, i2) =>
            {
                int cmp = effectiveCounts[i2].CompareTo(effectiveCounts[i1]);
                if (cmp != 0) return cmp;

                int r1 = GetLastDrawRound(candidates[i1]);
                int r2 = GetLastDrawRound(candidates[i2]);
                cmp = r2.CompareTo(r1);
                if (cmp != 0) return cmp;

                return StringComparer.Ordinal.Compare(candidates[i1], candidates[i2]);
            });

            int maxPenaltySlots = Math.Min(MaxFrequencyPenaltyRankCount, Math.Max(1, m / 3));
            int penaltyCount = Math.Min(maxPenaltySlots, highFreqIndices.Count);
            double[] cPenalties = new double[m];
            for (int rank = 0; rank < penaltyCount; rank++)
            {
                int idx = highFreqIndices[rank];
                cPenalties[idx] = penaltyCount == 1
                    ? MaxFrequencyPenalty
                    : MaxFrequencyPenalty + (MinFrequencyPenalty - MaxFrequencyPenalty) * (rank / (double)(penaltyCount - 1));
            }

            // Compute raw weights w_i = (P_base + delta_i) * max(0.10, 1 + a_i + b_i + c_i) * n_i
            // Hard anti-repeat: if M > 1 and candidate was just selected in the immediately previous draw, weight = 0
            double[] aArr = new double[m];
            double[] bArr = new double[m];
            double[] nArr = new double[m];
            double[] rawWeights = new double[m];
            double totalWeight = 0.0;

            bool hardAntiRepeatApplies = m > 1 && !string.IsNullOrEmpty(_lastSelectedName);
            for (int i = 0; i < m; i++)
            {
                string name = candidates[i];
                double aVal;
                if (!recentPenalties.TryGetValue(name, out aVal))
                {
                    aVal = 0.0;
                }

                double bVal = ComputeGapBonus(name, m);
                double cVal = cPenalties[i];

                double nVal = 1.0;
                if (midTermExpected > 0.0)
                {
                    int cnt100;
                    midTermCounts.TryGetValue(name, out cnt100);
                    nVal = Clamp(
                        1.0 + 0.25 * (midTermExpected - cnt100) / midTermExpected,
                        MidTermMinMultiplier,
                        MidTermMaxMultiplier);
                }

                aArr[i] = aVal;
                bArr[i] = bVal;
                nArr[i] = nVal;

                bool exemptFromHardAntiRepeat = _chenState.IsEnabled &&
                    string.Equals(name, PriorityStudentName, StringComparison.Ordinal);
                if (hardAntiRepeatApplies &&
                    !exemptFromHardAntiRepeat &&
                    string.Equals(name, _lastSelectedName, StringComparison.Ordinal))
                {
                    rawWeights[i] = 0.0;
                }
                else
                {
                    double p0 = Math.Max(0.0, baseProb + deltas[i]);
                    double multiplier = Math.Max(MinMultiplierFloor, 1.0 + aVal + bVal + cVal);
                    rawWeights[i] = p0 * multiplier * nVal;
                    totalWeight += rawWeights[i];
                }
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
                result[i] = new CandidateProbability(
                    candidates[i],
                    baseProb,
                    deltas[i],
                    aArr[i],
                    bArr[i],
                    cPenalties[i],
                    rawWeights[i] / totalWeight,
                    nArr[i]);
            }

            return result;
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

            // Fisher-Yates shuffle driven by SplitMix64 time seed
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
                // Last 3 shuffled elements form a strictly bounded zero-sum triple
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
            _lastSelectedName = snapshot.LastSelectedName ?? string.Empty;

            if (snapshot.RecentDraws != null)
            {
                int take = Math.Min(MidTermWindowSize, snapshot.RecentDraws.Count);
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
            if (_recentDraws.Count > MidTermWindowSize)
            {
                _recentDraws.RemoveAt(_recentDraws.Count - 1);
            }
        }

        private double ComputeGapBonus(string name, int poolSize)
        {
            if (_totalDraws <= 0)
            {
                return 0.0;
            }

            int lastRound = GetLastDrawRound(name);
            int gap;
            if (lastRound < 0)
            {
                // Never drawn yet: if newly joined student carries an effective count offset,
                // cap initial gap to half pool size so newcomers don't get spammed immediately.
                StudentDrawRecord rec;
                bool isNewcomerWithOffset = _records.TryGetValue(name, out rec) && rec.EffectiveCountOffset > 0.0;
                gap = isNewcomerWithOffset ? Math.Min(_totalDraws, Math.Max(1, poolSize / 2)) : _totalDraws;
            }
            else
            {
                gap = Math.Max(0, _totalDraws - lastRound);
            }

            double normalized = gap / (double)Math.Max(1, poolSize);
            return Clamp(MaxGapBonus * normalized, 0.0, MaxGapBonus);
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

        private static long MixTimeSeed(long ticks, int totalDraws, int poolSize)
        {
            unchecked
            {
                ulong z = (ulong)ticks ^ ((ulong)(uint)totalDraws * 0x9E3779B97F4A7C15UL) ^ ((ulong)(uint)poolSize * 0xBF58476D1CE4E5B9UL);
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return (long)(z ^ (z >> 31));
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
