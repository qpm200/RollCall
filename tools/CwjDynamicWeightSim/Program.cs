using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RollCallCore;

namespace CwjDynamicWeightSim;

/// <summary>
/// Reproducible multi-objective simulation &amp; Pareto optimization harness for the
/// CWJ dynamic weight mechanism refactor (Stages 4, 5, and 6).
///
/// Training seeds (parameter sweep only):   1001..1016 (16 seeds)
/// Independent verification seeds (CRN):    20001..20032 (32 seeds)
/// Fully independent per-algorithm seeds:   30001..30032 / 40001..40032 / 50001..50032 / 60001..60032
/// </summary>
internal static class Program
{
    private const string CwjName = DynamicWeightEngine.PriorityStudentName;
    private static readonly int[] TrainSeeds = Enumerable.Range(1001, 16).ToArray();
    private static readonly int[] VerifySeedsCrn = Enumerable.Range(20001, 32).ToArray();

    private static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("======================================================================");
        Console.WriteLine("RollCall CWJ Dynamic Weight Multi-Objective Simulation & Verification");
        Console.WriteLine("======================================================================");

        // 1. Fairness study (Stage 4): Median vs Mean, Soft vs HardCap
        RunStage4FairnessStudy();

        // 2. Coverage study (Stage 5): Linear vs Power vs Exp, Mode A vs Mode B, EMA Learner
        RunStage5CoverageStudy();

        // 3. Stage 6 Parameter Sweep on Training Seeds (1001..1016) & Pareto Frontier
        CwjDynamicWeightConfig bestConfig = RunStage6ParetoSweep();

        // 4. Stage 6 Final Verification on 32 Brand-New Independent Seeds (20001..20032 + non-CRN)
        RunStage6FinalVerification(bestConfig);

        // 5. All 12 Scenarios Matrix (Spec 8.2) on 32 Independent Seeds
        RunAll12Scenarios(bestConfig);
    }

    private static string[] MakeRoster(int count, bool includeCwj = true)
    {
        var list = new List<string>(count);
        if (includeCwj && count >= 1)
        {
            list.Add(CwjName);
        }

        int idx = 1;
        while (list.Count < count)
        {
            list.Add($"学生{idx:00}");
            idx++;
        }

        return list.ToArray();
    }

    // ------------------------------------------------------------------
    // Faithful Legacy Baseline Engine (plan-a v3.2.1 Stage 1 + 5-draw sit-out)
    // ------------------------------------------------------------------
    private sealed class LegacyBaselineEngine
    {
        private const int SitOutWindow = 5;
        private const double BaseProb = 0.05;
        private const double MinProb = 0.02;
        private const double MaxProb = 0.10;
        private const double MissInc = 0.02;
        private const int BoostMiss = 6;
        private static readonly TimeSpan Recovery = TimeSpan.FromMinutes(10);

        private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _lastRound = new(StringComparer.Ordinal);
        private readonly List<string> _recent = new(100);
        private readonly long _salt;
        private int _totalDraws;
        private string _lastSelected = string.Empty;
        private double _pChen = BaseProb;
        private int _misses;
        private DateTime? _lastHitUtc;

        public LegacyBaselineEngine(long salt) => _salt = salt == 0 ? 1L : salt;

        public string SelectNext(string[] active, Random rng, DateTime nowUtc)
        {
            if (active.Length == 1)
            {
                Record(active[0], nowUtc, active[0] == CwjName);
                return active[0];
            }

            bool hasCwj = Array.IndexOf(active, CwjName) >= 0;
            bool stage1Eligible = hasCwj && (!_lastRound.TryGetValue(CwjName, out int lr) || (_totalDraws - lr) >= SitOutWindow);

            IList<string> stage2Pool = active;
            if (stage1Eligible)
            {
                double p = _pChen;
                if (_lastHitUtc.HasValue && (nowUtc - _lastHitUtc.Value) >= Recovery && p < BaseProb)
                {
                    p = BaseProb;
                    _pChen = p;
                }

                if (_misses >= BoostMiss)
                {
                    p = MaxProb;
                    _pChen = p;
                }

                if (rng.NextDouble() < p)
                {
                    _pChen = MinProb;
                    _misses = 0;
                    _lastHitUtc = nowUtc;
                    Record(CwjName, nowUtc, true);
                    return CwjName;
                }

                _misses++;
                _pChen = _misses >= BoostMiss ? MaxProb : Math.Clamp(p + MissInc, MinProb, MaxProb);
                stage2Pool = active.Where(n => n != CwjName).ToArray();
            }

            if (stage2Pool.Count == 1)
            {
                Record(stage2Pool[0], nowUtc, false);
                return stage2Pool[0];
            }

            int m = stage2Pool.Count;
            double baseProb = 1.0 / m;
            double[] deltas = DynamicWeightEngine.GenerateNameBoundZeroSumPerturbations(
                stage2Pool,
                baseProb * DynamicWeightEngine.PerturbationRatio,
                _salt ^ nowUtc.Date.Ticks);

            double avg = stage2Pool.Average(n => _counts.TryGetValue(n, out int c) ? c : 0.0);
            double[] weights = new double[m];
            double totalW = 0.0;
            for (int i = 0; i < m; i++)
            {
                string name = stage2Pool[i];
                bool sittingOut = name == CwjName && !stage1Eligible;
                if (sittingOut || (m > 1 && name == _lastSelected))
                {
                    weights[i] = 0.0;
                    continue;
                }

                double cnt = _counts.TryGetValue(name, out int c) ? c : 0.0;
                double bal = Math.Exp(-DynamicWeightEngine.BalanceStrengthBeta * Math.Clamp(cnt - avg, -4.0, 4.0));
                double cd = 1.0;
                if (_totalDraws > 0 && _lastRound.TryGetValue(name, out int r))
                {
                    int gap = Math.Max(1, _totalDraws - r);
                    cd = Math.Clamp(1.0 - DynamicWeightEngine.CooldownAmplitude * Math.Pow(DynamicWeightEngine.CooldownDecay, gap - 1), 0.05, 1.0);
                }

                double w = Math.Max(0.0, baseProb + deltas[i]) * bal * cd;
                weights[i] = w;
                totalW += w;
            }

            if (totalW <= 0.0)
            {
                Array.Fill(weights, 1.0);
                totalW = m;
            }

            double u = rng.NextDouble() * totalW;
            double cum = 0.0;
            string winner = stage2Pool[m - 1];
            for (int i = 0; i < m; i++)
            {
                cum += weights[i];
                if (u < cum)
                {
                    winner = stage2Pool[i];
                    break;
                }
            }

            Record(winner, nowUtc, false);
            return winner;
        }

        private void Record(string winner, DateTime nowUtc, bool _)
        {
            _totalDraws++;
            _lastSelected = winner;
            _counts[winner] = (_counts.TryGetValue(winner, out int c) ? c : 0) + 1;
            _lastRound[winner] = _totalDraws;
            _recent.Insert(0, winner);
            if (_recent.Count > 100) _recent.RemoveAt(_recent.Count - 1);
        }
    }

    private sealed class RunMetrics
    {
        public double GlobalSd;
        public double GlobalEntropy;
        public double CwjCoverage;
        public double OtherAvgCoverage;
        public double CwjRatio;
        public double CwjMeanLead;
        public double CwjP95Lead;
        public double CwjMaxLead;
        public int CwjMaxDrawMissStreak;
        public int CwjMaxLessonMissStreak;
        public int CwjConsecutiveRepeats;
        public double CwjCumDiffFromPeers;
        public double LessonDist0;
        public double LessonDist1;
        public double LessonDist2Plus;
        public int StrictTriggers;
        public int StrictBlocked;
        public double FinalLearnedTarget;
    }

    private sealed class AggregatedMetrics
    {
        public string Label;
        public CwjDynamicWeightConfig Config;
        public double SdMean, SdStd, SdCi95, SdWorst;
        public double EntropyMean, EntropyStd, EntropyWorst;
        public double CovMean, CovStd, CovCi95, CovP05, CovWorst;
        public double OtherCovMean;
        public double RatioMean, RatioStd, RatioCi95, RatioP95, RatioWorst;
        public double LeadMean, LeadP95Mean, LeadMaxMean, LeadMaxWorst;
        public double MaxDrawMissMean, MaxDrawMissWorst;
        public double MaxLessonMissMean, MaxLessonMissWorst;
        public double ConsecutiveRepeatsTotal;
        public double CumDiffMean;
        public double Dist0Mean, Dist1Mean, Dist2PlusMean;
        public double StrictTriggersMean, StrictBlockedMean;
        public double FinalLearnedTargetMean;
    }

    private static RunMetrics SimulateSingleSeed(
        string algoKind, // "Baseline", "Unified", "Proposed"
        CwjDynamicWeightConfig config,
        int seed,
        int rosterSize,
        int lessons,
        int drawsPerLesson,
        bool includeCwj = true,
        bool explicitLessonTarget = false,
        bool unknownLesson = false,
        int[] customLessonLengths = null,
        int preSeedCwjLead = 0,
        int preSeedCwjMisses = 0,
        bool restartEvery3Draws = false,
        int evalFairnessWindow = 30)
    {
        string[] roster = MakeRoster(rosterSize, includeCwj);
        var rng = new Random(seed);
        long salt = (long)seed * 6364136223846793005L + 1442695040888963407L;
        DateTime clock = new DateTime(2026, 12, 21, 0, 10, 0, DateTimeKind.Utc); // Monday 08:10 local (+8)

        LegacyBaselineEngine legacy = algoKind == "Baseline" ? new LegacyBaselineEngine(salt) : null;
        DynamicWeightEngine engine = null;
        if (algoKind == "Unified")
        {
            var uniCfg = new CwjDynamicWeightConfig
            {
                CwjFairnessWindow = evalFairnessWindow,
                CwjSuppressionStrength = 0.0,
                CwjCoverageStrength = 0.0,
                CwjStrictCoverage = false
            };
            engine = new DynamicWeightEngine(salt, uniCfg);
        }
        else if (algoKind == "Proposed")
        {
            engine = new DynamicWeightEngine(salt, config);
        }

        // Optional pre-seeding for stress scenarios (Spec 8.2)
        if (engine != null && includeCwj && (preSeedCwjLead > 0 || preSeedCwjMisses > 0))
        {
            var snap = new DynamicWeightSnapshot { Version = 2 };
            int drawIdx = 0;
            for (int i = 0; i < preSeedCwjLead; i++)
            {
                drawIdx++;
                snap.RecentDraws.Insert(0, CwjName);
                snap.TotalDraws++;
                snap.LastSelectedName = CwjName;
            }

            if (preSeedCwjLead > 0)
            {
                snap.Students.Add(new StudentDrawRecord(CwjName, preSeedCwjLead, 0.0, drawIdx, clock));
                // Add one non-CWJ draw right after so hard anti-repeat doesn't mask lead test on draw 1
                if (roster.Length > 1)
                {
                    drawIdx++;
                    snap.RecentDraws.Insert(0, roster[1]);
                    snap.TotalDraws++;
                    snap.LastSelectedName = roster[1];
                    snap.Students.Add(new StudentDrawRecord(roster[1], 1, 0.0, drawIdx, clock));
                }
            }

            for (int i = 0; i < preSeedCwjMisses; i++)
            {
                string other = roster[(i % Math.Max(1, roster.Length - 1)) + 1];
                drawIdx++;
                snap.RecentDraws.Insert(0, other);
                snap.TotalDraws++;
                snap.LastSelectedName = other;
            }

            if (preSeedCwjMisses > 0)
            {
                snap.LessonState = new LessonState
                {
                    LessonId = "pre-seeded",
                    TotalDrawCount = preSeedCwjMisses,
                    CwjHasBeenSelected = false,
                    CwjMissCount = preSeedCwjMisses,
                    LessonDrawTarget = drawsPerLesson,
                    IsActive = true
                };
            }

            engine.ImportSnapshot(snap);
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string s in roster) counts[s] = 0;

        var windowDraws = new Queue<string>(evalFairnessWindow + 2);
        var windowCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string s in roster) windowCounts[s] = 0;

        var cwjLeads = new List<double>(lessons * drawsPerLesson);
        int cwjCoveredLessons = 0;
        double otherCoveredLessonsSum = 0.0;
        int dist0 = 0, dist1 = 0, dist2Plus = 0;
        int curDrawMiss = 0, maxDrawMiss = 0;
        int curLessonMiss = 0, maxLessonMiss = 0;
        int cwjRepeats = 0;
        string prevWinner = null;
        int totalValidDraws = 0;
        var store = new JsonWeightStateStore();

        for (int lesson = 0; lesson < lessons; lesson++)
        {
            int thisLessonDraws = customLessonLengths != null
                ? customLessonLengths[lesson % customLessonLengths.Length]
                : drawsPerLesson;

            if (engine != null && !unknownLesson)
            {
                engine.BeginLesson($"L-{lesson + 1:0000}", explicitLessonTarget ? thisLessonDraws : 0);
            }

            int cwjHitsThisLesson = 0;
            var hitSet = new HashSet<string>(StringComparer.Ordinal);

            for (int d = 0; d < thisLessonDraws; d++)
            {
                clock = clock.AddMinutes(3);
                string winner = algoKind == "Baseline"
                    ? legacy.SelectNext(roster, rng, clock)
                    : engine.SelectNext(roster, rng, clock);

                totalValidDraws++;
                counts[winner]++;
                hitSet.Add(winner);

                if (prevWinner == CwjName && winner == CwjName)
                {
                    cwjRepeats++;
                }

                prevWinner = winner;

                if (winner == CwjName)
                {
                    cwjHitsThisLesson++;
                    curDrawMiss = 0;
                }
                else
                {
                    curDrawMiss++;
                    if (curDrawMiss > maxDrawMiss) maxDrawMiss = curDrawMiss;
                }

                // Track standardized rolling window lead (mean baseline over active roster)
                windowDraws.Enqueue(winner);
                windowCounts[winner]++;
                if (windowDraws.Count > evalFairnessWindow)
                {
                    string removed = windowDraws.Dequeue();
                    windowCounts[removed]--;
                }

                if (includeCwj && windowDraws.Count >= Math.Min(10, evalFairnessWindow))
                {
                    double winAvg = (double)windowDraws.Count / rosterSize;
                    double lead = windowCounts[CwjName] - winAvg;
                    cwjLeads.Add(lead);
                }

                // Simulate mid-lesson restart persistence round-trip
                if (restartEvery3Draws && engine != null && (d + 1) % 3 == 0)
                {
                    DynamicWeightSnapshot exported = engine.ExportSnapshot();
                    string json = System.Text.Json.JsonSerializer.Serialize(exported);
                    DynamicWeightSnapshot reloaded = System.Text.Json.JsonSerializer.Deserialize<DynamicWeightSnapshot>(json);
                    if (reloaded == null)
                    {
                        throw new InvalidOperationException("Restart deserialization failed during simulation.");
                    }

                    var fresh = new DynamicWeightEngine(salt + totalValidDraws, config);
                    fresh.ImportSnapshot(reloaded);
                    engine = fresh;
                }
            }

            if (engine != null && !unknownLesson)
            {
                engine.EndLesson($"L-{lesson + 1:0000}");
            }

            clock = clock.AddMinutes(15); // class break

            if (cwjHitsThisLesson > 0)
            {
                cwjCoveredLessons++;
                curLessonMiss = 0;
            }
            else
            {
                curLessonMiss++;
                if (curLessonMiss > maxLessonMiss) maxLessonMiss = curLessonMiss;
            }

            if (cwjHitsThisLesson == 0) dist0++;
            else if (cwjHitsThisLesson == 1) dist1++;
            else dist2Plus++;

            int otherHits = 0;
            foreach (string s in roster)
            {
                if (s != CwjName && hitSet.Contains(s)) otherHits++;
            }

            int otherCount = includeCwj ? Math.Max(1, rosterSize - 1) : rosterSize;
            otherCoveredLessonsSum += (double)otherHits / otherCount;
        }

        double[] allCounts = roster.Select(s => (double)counts[s]).ToArray();
        double meanCount = allCounts.Average();
        double variance = allCounts.Average(c => (c - meanCount) * (c - meanCount));
        double sd = Math.Sqrt(variance);

        // Normalized Shannon entropy H / log(M)
        double h = 0.0;
        if (rosterSize > 1 && totalValidDraws > 0)
        {
            foreach (double c in allCounts)
            {
                if (c > 0)
                {
                    double p = c / totalValidDraws;
                    h -= p * Math.Log(p);
                }
            }

            h /= Math.Log(rosterSize);
        }
        else
        {
            h = 1.0;
        }

        double cwjCount = includeCwj ? counts[CwjName] : 0.0;
        double uniformExp = (double)totalValidDraws / rosterSize;
        double peerMean = includeCwj && rosterSize > 1
            ? roster.Where(s => s != CwjName).Average(s => (double)counts[s])
            : meanCount;

        cwjLeads.Sort();
        double p95Lead = cwjLeads.Count > 0 ? cwjLeads[(int)Math.Floor(0.95 * (cwjLeads.Count - 1))] : 0.0;
        double maxLead = cwjLeads.Count > 0 ? cwjLeads[cwjLeads.Count - 1] : 0.0;
        double meanLead = cwjLeads.Count > 0 ? cwjLeads.Average() : 0.0;

        return new RunMetrics
        {
            GlobalSd = sd,
            GlobalEntropy = h,
            CwjCoverage = (double)cwjCoveredLessons / lessons,
            OtherAvgCoverage = otherCoveredLessonsSum / lessons,
            CwjRatio = uniformExp > 0 ? cwjCount / uniformExp : 0.0,
            CwjMeanLead = meanLead,
            CwjP95Lead = p95Lead,
            CwjMaxLead = maxLead,
            CwjMaxDrawMissStreak = maxDrawMiss,
            CwjMaxLessonMissStreak = maxLessonMiss,
            CwjConsecutiveRepeats = cwjRepeats,
            CwjCumDiffFromPeers = cwjCount - peerMean,
            LessonDist0 = (double)dist0 / lessons,
            LessonDist1 = (double)dist1 / lessons,
            LessonDist2Plus = (double)dist2Plus / lessons,
            StrictTriggers = engine?.StrictCoverageTriggerCount ?? 0,
            StrictBlocked = engine?.StrictCoverageFairnessBlockedCount ?? 0,
            FinalLearnedTarget = engine?.LearnedLessonDrawTarget ?? 0.0
        };
    }

    private static AggregatedMetrics Aggregate(string label, CwjDynamicWeightConfig cfg, List<RunMetrics> runs)
    {
        static (double mean, double std, double ci95) Stats(IEnumerable<double> vals)
        {
            double[] arr = vals.ToArray();
            double m = arr.Average();
            double sd = arr.Length > 1
                ? Math.Sqrt(arr.Sum(x => (x - m) * (x - m)) / (arr.Length - 1))
                : 0.0;
            double ci = arr.Length > 1 ? 1.96 * sd / Math.Sqrt(arr.Length) : 0.0;
            return (m, sd, ci);
        }

        static double Quantile(IEnumerable<double> vals, double q)
        {
            double[] arr = vals.OrderBy(x => x).ToArray();
            int idx = (int)Math.Clamp(Math.Floor(q * (arr.Length - 1)), 0, arr.Length - 1);
            return arr[idx];
        }

        var sdS = Stats(runs.Select(r => r.GlobalSd));
        var hS = Stats(runs.Select(r => r.GlobalEntropy));
        var covS = Stats(runs.Select(r => r.CwjCoverage));
        var ratS = Stats(runs.Select(r => r.CwjRatio));

        return new AggregatedMetrics
        {
            Label = label,
            Config = cfg?.Clone(),
            SdMean = sdS.mean,
            SdStd = sdS.std,
            SdCi95 = sdS.ci95,
            SdWorst = runs.Max(r => r.GlobalSd),
            EntropyMean = hS.mean,
            EntropyStd = hS.std,
            EntropyWorst = runs.Min(r => r.GlobalEntropy),
            CovMean = covS.mean,
            CovStd = covS.std,
            CovCi95 = covS.ci95,
            CovP05 = Quantile(runs.Select(r => r.CwjCoverage), 0.05),
            CovWorst = runs.Min(r => r.CwjCoverage),
            OtherCovMean = runs.Average(r => r.OtherAvgCoverage),
            RatioMean = ratS.mean,
            RatioStd = ratS.std,
            RatioCi95 = ratS.ci95,
            RatioP95 = Quantile(runs.Select(r => r.CwjRatio), 0.95),
            RatioWorst = runs.Max(r => r.CwjRatio),
            LeadMean = runs.Average(r => r.CwjMeanLead),
            LeadP95Mean = runs.Average(r => r.CwjP95Lead),
            LeadMaxMean = runs.Average(r => r.CwjMaxLead),
            LeadMaxWorst = runs.Max(r => r.CwjMaxLead),
            MaxDrawMissMean = runs.Average(r => r.CwjMaxDrawMissStreak),
            MaxDrawMissWorst = runs.Max(r => r.CwjMaxDrawMissStreak),
            MaxLessonMissMean = runs.Average(r => r.CwjMaxLessonMissStreak),
            MaxLessonMissWorst = runs.Max(r => r.CwjMaxLessonMissStreak),
            ConsecutiveRepeatsTotal = runs.Sum(r => r.CwjConsecutiveRepeats),
            CumDiffMean = runs.Average(r => r.CwjCumDiffFromPeers),
            Dist0Mean = runs.Average(r => r.LessonDist0),
            Dist1Mean = runs.Average(r => r.LessonDist1),
            Dist2PlusMean = runs.Average(r => r.LessonDist2Plus),
            StrictTriggersMean = runs.Average(r => r.StrictTriggers),
            StrictBlockedMean = runs.Average(r => r.StrictBlocked),
            FinalLearnedTargetMean = runs.Average(r => r.FinalLearnedTarget)
        };
    }

    private static AggregatedMetrics Evaluate(
        string label,
        string algoKind,
        CwjDynamicWeightConfig cfg,
        int[] seeds,
        int rosterSize = 38,
        int lessons = 200,
        int drawsPerLesson = 10,
        bool includeCwj = true,
        bool explicitTarget = false,
        bool unknownLesson = false,
        int[] customLessonLengths = null,
        int preSeedLead = 0,
        int preSeedMisses = 0,
        bool restartEvery3 = false)
    {
        var runs = new List<RunMetrics>(seeds.Length);
        foreach (int s in seeds)
        {
            runs.Add(SimulateSingleSeed(
                algoKind, cfg, s, rosterSize, lessons, drawsPerLesson,
                includeCwj, explicitTarget, unknownLesson, customLessonLengths,
                preSeedLead, preSeedMisses, restartEvery3));
        }

        return Aggregate(label, cfg, runs);
    }

    private static void PrintRow(AggregatedMetrics m)
    {
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "{0,-30} | Cov={1,5:P1}±{2,4:P1} | Ratio={3,4:F2}x (max {4,4:F2}x) | SD={5,5:F2} | H={6,6:F4} | Lead(avg/p95/max)={7,5:+0.00;-0.00;0.00}/{8,4:F2}/{9,4:F2} | Dist(0/1/2+)={10,4:P0}/{11,4:P0}/{12,4:P0} | Rep={13,2:F0}",
            m.Label,
            m.CovMean, m.CovCi95,
            m.RatioMean, m.RatioWorst,
            m.SdMean, m.EntropyMean,
            m.LeadMean, m.LeadP95Mean, m.LeadMaxMean,
            m.Dist0Mean, m.Dist1Mean, m.Dist2PlusMean,
            m.ConsecutiveRepeatsTotal));
    }

    // ------------------------------------------------------------------
    // Stage 4: Short-Term Fairness Study (Median vs Mean, Soft vs HardCap)
    // ------------------------------------------------------------------
    private static void RunStage4FairnessStudy()
    {
        Console.WriteLine("\n=== STAGE 4: SHORT-TERM FAIRNESS STUDY (16 Train Seeds, 38 students x 200 lessons x 10 draws) ===");
        var candidates = new (string name, CwjDynamicWeightConfig cfg)[]
        {
            ("Soft-Mean-W30-d0.75-a1.0", new CwjDynamicWeightConfig { CwjFairnessBaseline = CwjFairnessBaseline.Mean, CwjSuppressionMode = CwjSuppressionMode.Soft, CwjFairnessWindow = 30, CwjAllowedLead = 0.75, CwjSuppressionStrength = 1.0, CwjCoverageStrength = 12.0, CwjCoverageCurve = CwjCoverageCurve.Power, CwjCoverageExponent = 2.5, CwjCoverageCap = 25.0 }),
            ("Soft-Median-W30-d0.75-a1.0", new CwjDynamicWeightConfig { CwjFairnessBaseline = CwjFairnessBaseline.Median, CwjSuppressionMode = CwjSuppressionMode.Soft, CwjFairnessWindow = 30, CwjAllowedLead = 0.75, CwjSuppressionStrength = 1.0, CwjCoverageStrength = 12.0, CwjCoverageCurve = CwjCoverageCurve.Power, CwjCoverageExponent = 2.5, CwjCoverageCap = 25.0 }),
            ("HardCap-Mean-W30-lim1.5", new CwjDynamicWeightConfig { CwjFairnessBaseline = CwjFairnessBaseline.Mean, CwjSuppressionMode = CwjSuppressionMode.HardCap, CwjFairnessWindow = 30, CwjAllowedLead = 0.75, CwjHardLeadLimit = 1.5, CwjSuppressionStrength = 1.0, CwjCoverageStrength = 12.0, CwjCoverageCurve = CwjCoverageCurve.Power, CwjCoverageExponent = 2.5, CwjCoverageCap = 25.0 }),
            ("HardCap-Median-W30-lim1.5", new CwjDynamicWeightConfig { CwjFairnessBaseline = CwjFairnessBaseline.Median, CwjSuppressionMode = CwjSuppressionMode.HardCap, CwjFairnessWindow = 30, CwjAllowedLead = 0.75, CwjHardLeadLimit = 1.5, CwjSuppressionStrength = 1.0, CwjCoverageStrength = 12.0, CwjCoverageCurve = CwjCoverageCurve.Power, CwjCoverageExponent = 2.5, CwjCoverageCap = 25.0 }),
        };

        foreach (var (name, cfg) in candidates)
        {
            PrintRow(Evaluate(name, "Proposed", cfg, TrainSeeds));
        }

        Console.WriteLine("--- Small-roster (M=2, M=3) Soft vs HardCap safety check ---");
        foreach (int m in new[] { 2, 3, 10 })
        {
            var soft = Evaluate($"Soft(M={m})", "Proposed", candidates[0].cfg, TrainSeeds, rosterSize: m, lessons: 100, drawsPerLesson: 10);
            var hard = Evaluate($"HardCap(M={m})", "Proposed", candidates[2].cfg, TrainSeeds, rosterSize: m, lessons: 100, drawsPerLesson: 10);
            PrintRow(soft);
            PrintRow(hard);
        }
    }

    // ------------------------------------------------------------------
    // Stage 5: Coverage Curve & Mode A vs Mode B Study
    // ------------------------------------------------------------------
    private static void RunStage5CoverageStudy()
    {
        Console.WriteLine("\n=== STAGE 5: COVERAGE CURVES & MODE A vs MODE B (16 Train Seeds, 38 students x 200 lessons x 10 draws) ===");
        var curves = new (string name, CwjDynamicWeightConfig cfg)[]
        {
            ("Linear(g=28)", new CwjDynamicWeightConfig { CwjCoverageCurve = CwjCoverageCurve.Linear, CwjCoverageStrength = 28.0, CwjCoverageCap = 32.0, CwjFairnessWindow = 30, CwjAllowedLead = 0.5, CwjSuppressionStrength = 1.4 }),
            ("Power(q=1.5, g=40)", new CwjDynamicWeightConfig { CwjCoverageCurve = CwjCoverageCurve.Power, CwjCoverageExponent = 1.5, CwjCoverageStrength = 40.0, CwjCoverageCap = 36.0, CwjFairnessWindow = 30, CwjAllowedLead = 0.5, CwjSuppressionStrength = 1.4 }),
            ("Power(q=2.0, g=56)", new CwjDynamicWeightConfig { CwjCoverageCurve = CwjCoverageCurve.Power, CwjCoverageExponent = 2.0, CwjCoverageStrength = 56.0, CwjCoverageCap = 40.0, CwjFairnessWindow = 30, CwjAllowedLead = 0.5, CwjSuppressionStrength = 1.4 }),
            ("Power(q=2.5, g=75)", new CwjDynamicWeightConfig { CwjCoverageCurve = CwjCoverageCurve.Power, CwjCoverageExponent = 2.5, CwjCoverageStrength = 75.0, CwjCoverageCap = 45.0, CwjFairnessWindow = 30, CwjAllowedLead = 0.5, CwjSuppressionStrength = 1.4 }),
            ("Exp(k=2.5, g=56)", new CwjDynamicWeightConfig { CwjCoverageCurve = CwjCoverageCurve.Exponential, CwjCoverageExponent = 2.5, CwjCoverageStrength = 56.0, CwjCoverageCap = 40.0, CwjFairnessWindow = 30, CwjAllowedLead = 0.5, CwjSuppressionStrength = 1.4 }),
            ("ModeB-Strict(lim=1.5)", new CwjDynamicWeightConfig { CwjCoverageCurve = CwjCoverageCurve.Power, CwjCoverageExponent = 2.0, CwjCoverageStrength = 56.0, CwjCoverageCap = 40.0, CwjStrictCoverage = true, CwjHardLeadLimit = 1.5, CwjFairnessWindow = 30, CwjAllowedLead = 0.5, CwjSuppressionStrength = 1.4 }),
            ("ModeB-Strict(lim=1.0)", new CwjDynamicWeightConfig { CwjCoverageCurve = CwjCoverageCurve.Power, CwjCoverageExponent = 2.0, CwjCoverageStrength = 56.0, CwjCoverageCap = 40.0, CwjStrictCoverage = true, CwjHardLeadLimit = 1.0, CwjFairnessWindow = 30, CwjAllowedLead = 0.5, CwjSuppressionStrength = 1.4 }),
        };

        foreach (var (name, cfg) in curves)
        {
            var res = Evaluate(name, "Proposed", cfg, TrainSeeds);
            PrintRow(res);
            if (cfg.CwjStrictCoverage)
            {
                Console.WriteLine($"    -> Mode B stats: triggers/200lessons={res.StrictTriggersMean:F1}, fairness-blocked/200lessons={res.StrictBlockedMean:F1}");
            }
        }
    }

    // ------------------------------------------------------------------
    // Stage 6: Multi-Objective Pareto Sweep on Training Seeds
    // ------------------------------------------------------------------
    private static CwjDynamicWeightConfig RunStage6ParetoSweep()
    {
        Console.WriteLine("\n=== STAGE 6A: MULTI-OBJECTIVE PARETO SWEEP (16 Train Seeds: 1001..1016) ===");

        var baselineTrain = Evaluate("Baseline(Train)", "Baseline", null, TrainSeeds);
        var unifiedTrain = Evaluate("Unified(Train)", "Unified", null, TrainSeeds);
        PrintRow(baselineTrain);
        PrintRow(unifiedTrain);

        int[] windows = { 20, 30, 40 };
        double[] d0s = { 0.5, 0.75, 1.0 };
        double[] alphas = { 0.8, 1.2, 1.6 };
        (CwjCoverageCurve curve, double exp, string tag, double[] gammas)[] curveFamilies =
        {
            (CwjCoverageCurve.Linear, 1.0, "Lin", new[] { 12.0, 20.0, 28.0, 36.0 }),
            (CwjCoverageCurve.Power, 1.5, "Pow1.5", new[] { 20.0, 32.0, 42.0, 54.0 }),
            (CwjCoverageCurve.Power, 2.0, "Pow2", new[] { 28.0, 44.0, 58.0, 72.0 }),
            (CwjCoverageCurve.Exponential, 2.5, "Exp2.5", new[] { 28.0, 44.0, 58.0, 72.0 })
        };

        var specs = new List<(string label, CwjDynamicWeightConfig cfg)>();
        foreach (int w in windows)
        foreach (double d0 in d0s)
        foreach (double alpha in alphas)
        foreach (var (curve, exp, tag, gs) in curveFamilies)
        foreach (double gamma in gs)
        {
            var cfg = new CwjDynamicWeightConfig
            {
                CwjFairnessWindow = w,
                CwjFairnessBaseline = CwjFairnessBaseline.Mean,
                CwjSuppressionMode = CwjSuppressionMode.Soft,
                CwjAllowedLead = d0,
                CwjHardLeadLimit = 1.5,
                CwjSuppressionStrength = alpha,
                CwjSuppressionFloor = 0.08,
                CwjCoverageCurve = curve,
                CwjCoverageExponent = exp,
                CwjCoverageStrength = gamma,
                CwjCoverageCap = Math.Max(30.0, gamma + 4.0),
                CwjCoverageTarget = 0.35,
                CwjStrictCoverage = false
            };

            string label = $"W{w}-d{d0:0.##}-a{alpha:0.#}-{tag}-g{gamma:0.#}";
            specs.Add((label, cfg));
        }

        var resultsArr = new AggregatedMetrics[specs.Count];
        System.Threading.Tasks.Parallel.For(0, specs.Count, i =>
        {
            resultsArr[i] = Evaluate(specs[i].label, "Proposed", specs[i].cfg, TrainSeeds);
        });
        var allResults = resultsArr.ToList();

        Console.WriteLine($"Evaluated {allResults.Count} configurations on training seeds.");

        // Compute non-dominated Pareto frontier over 4 objectives:
        // minimize SdMean, minimize LeadP95Mean, maximize EntropyMean, maximize CovMean
        var pareto = new List<AggregatedMetrics>();
        foreach (var a in allResults)
        {
            bool dominated = false;
            foreach (var b in allResults)
            {
                if (ReferenceEquals(a, b)) continue;
                bool geAll = b.SdMean <= a.SdMean &&
                             b.LeadP95Mean <= a.LeadP95Mean &&
                             b.EntropyMean >= a.EntropyMean &&
                             b.CovMean >= a.CovMean;
                bool gtOne = b.SdMean < a.SdMean ||
                             b.LeadP95Mean < a.LeadP95Mean ||
                             b.EntropyMean > a.EntropyMean ||
                             b.CovMean > a.CovMean;
                if (geAll && gtOne)
                {
                    dominated = true;
                    break;
                }
            }

            if (!dominated) pareto.Add(a);
        }

        Console.WriteLine($"Pareto frontier size: {pareto.Count} non-dominated configurations.");

        // Filter feasible set matching low-profile target:
        // RatioMean < 1.45, CovMean in [0.31, 0.39], EntropyMean >= 0.996
        var lowProfile = allResults
            .Where(m => m.RatioMean < 1.45 && m.CovMean >= 0.31 && m.CovMean <= 0.39 && m.EntropyMean >= 0.996)
            .OrderBy(m => m.LeadMaxMean)
            .ThenBy(m => m.SdMean)
            .ThenByDescending(m => m.CovMean)
            .ToList();

        var paretoLowProfile = pareto
            .Where(m => m.RatioMean < 1.45 && m.CovMean >= 0.31 && m.CovMean <= 0.39 && m.EntropyMean >= 0.996)
            .OrderByDescending(m => m.CovMean)
            .ThenBy(m => m.SdMean)
            .ToList();

        if (lowProfile.Count == 0)
        {
            lowProfile = allResults
                .OrderBy(m => Math.Abs(m.CovMean - 0.35))
                .ThenBy(m => m.SdMean)
                .ToList();
        }

        Console.WriteLine($"\n--- Top Low-Profile Pareto Candidates (Ratio < 1.45x, Cov in [31%, 39%], H >= 0.996) [pareto={paretoLowProfile.Count}, total={lowProfile.Count}] ---");
        foreach (var m in (paretoLowProfile.Count > 0 ? paretoLowProfile : lowProfile).Take(16))
        {
            PrintRow(m);
        }

        // Also print representative full Pareto frontier across coverage levels
        Console.WriteLine("\n--- Representative Pareto Frontier Across Coverage Spectrum ---");
        foreach (var m in pareto.OrderBy(x => x.CovMean).Where((_, idx) => idx % Math.Max(1, pareto.Count / 14) == 0).Take(14))
        {
            PrintRow(m);
        }

        // Select recommended low-profile Pareto winner in sweet spot [33%, 37%], Ratio <= 1.38x, preferring non-linear Power late-lesson curve if tied on Pareto frontier
        AggregatedMetrics chosen = (paretoLowProfile.Count > 0 ? paretoLowProfile : lowProfile)
            .Where(m => m.CovMean >= 0.33 && m.CovMean <= 0.37 && m.RatioMean <= 1.40)
            .OrderBy(m => m.Config.CwjCoverageCurve == CwjCoverageCurve.Power ? 0 : 1)
            .ThenBy(m => m.LeadMaxMean)
            .ThenBy(m => m.SdMean)
            .FirstOrDefault()
            ?? (paretoLowProfile.Count > 0 ? paretoLowProfile.First() : lowProfile.First());

        Console.WriteLine($"\n>>> SELECTED RECOMMENDED CONFIG: {chosen.Label}");
        PrintRow(chosen);
        return chosen.Config;
    }

    // ------------------------------------------------------------------
    // Stage 6B: Final Independent 32-Seed Verification (20001..20032)
    // ------------------------------------------------------------------
    private static void RunStage6FinalVerification(CwjDynamicWeightConfig bestConfig)
    {
        Console.WriteLine("\n=== STAGE 6B: FINAL VERIFICATION ON 32 NEW INDEPENDENT SEEDS (20001..20032, CRN PAIRED) ===");
        var modeBCfg = bestConfig.Clone();
        modeBCfg.CwjStrictCoverage = true;
        modeBCfg.CwjHardLeadLimit = 1.5;

        var resBase = Evaluate("Baseline (v3.2.1 Stage1+5)", "Baseline", null, VerifySeedsCrn);
        var resUni = Evaluate("Unified (No CWJ Boost)", "Unified", null, VerifySeedsCrn);
        var resPropA = Evaluate("Proposed-ModeA (Default)", "Proposed", bestConfig, VerifySeedsCrn);
        var resPropB = Evaluate("Proposed-ModeB (Strict)", "Proposed", modeBCfg, VerifySeedsCrn);

        PrintRow(resBase);
        PrintRow(resUni);
        PrintRow(resPropA);
        PrintRow(resPropB);

        Console.WriteLine("\n--- Detailed Verification Stats (32 CRN Seeds) ---");
        foreach (var m in new[] { resBase, resUni, resPropA, resPropB })
        {
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "[{0}]\n  Cov={1:P2} ± {2:P2} (SD={3:P2}, P05={4:P2}, Worst={5:P2}) | OtherCov={6:P2}\n  Ratio={7:F3}x ± {8:F3} (P95={9:F3}x, Worst={10:F3}x) | CumDiff={11:+0.00;-0.00;0.00}\n  GlobalSD={12:F3} ± {13:F3} (Worst={14:F3}) | Entropy={15:F5} (Worst={16:F5})\n  Lead: Mean={17:+0.000;-0.000;0.000}, P95={18:F3}, MaxMean={19:F3}, MaxWorst={20:F3}\n  MissStreak: MaxDraw={21:F1} (Worst={22:F0}), MaxLesson={23:F1} (Worst={24:F0})\n  LessonHitsDist: 0={25:P2}, 1={26:P2}, >=2={27:P2} | ConsecRepeats={28:F0} | StrictTrig={29:F1}, Blocked={30:F1}",
                m.Label,
                m.CovMean, m.CovCi95, m.CovStd, m.CovP05, m.CovWorst, m.OtherCovMean,
                m.RatioMean, m.RatioCi95, m.RatioP95, m.RatioWorst, m.CumDiffMean,
                m.SdMean, m.SdCi95, m.SdWorst, m.EntropyMean, m.EntropyWorst,
                m.LeadMean, m.LeadP95Mean, m.LeadMaxMean, m.LeadMaxWorst,
                m.MaxDrawMissMean, m.MaxDrawMissWorst, m.MaxLessonMissMean, m.MaxLessonMissWorst,
                m.Dist0Mean, m.Dist1Mean, m.Dist2PlusMean, m.ConsecutiveRepeatsTotal,
                m.StrictTriggersMean, m.StrictBlockedMean));
        }

        Console.WriteLine("\n=== NON-CRN FULLY INDEPENDENT 32-SEED CHECK (Disjoint Seeds Per Algorithm) ===");
        var indBase = Evaluate("Baseline (Seeds 30001..32)", "Baseline", null, Enumerable.Range(30001, 32).ToArray());
        var indUni = Evaluate("Unified  (Seeds 40001..32)", "Unified", null, Enumerable.Range(40001, 32).ToArray());
        var indProp = Evaluate("Proposed (Seeds 50001..32)", "Proposed", bestConfig, Enumerable.Range(50001, 32).ToArray());
        PrintRow(indBase);
        PrintRow(indUni);
        PrintRow(indProp);
    }

    // ------------------------------------------------------------------
    // All 12 Scenarios Matrix (Spec 8.2) on 32 Independent Seeds
    // ------------------------------------------------------------------
    private static void RunAll12Scenarios(CwjDynamicWeightConfig bestConfig)
    {
        Console.WriteLine("\n=== ALL 12 SCENARIOS MATRIX (32 Independent Seeds: 20001..20032) ===");
        PrintRow(Evaluate("S01: 38人标准(10抽/节)", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 38, lessons: 200, drawsPerLesson: 10));
        PrintRow(Evaluate("S02: 20人中等(10抽/节)", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 20, lessons: 200, drawsPerLesson: 10));
        PrintRow(Evaluate("S03: 10人小池(10抽/节)", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 10, lessons: 200, drawsPerLesson: 10));
        PrintRow(Evaluate("S04: 3人极小池(10抽/节)", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 3, lessons: 100, drawsPerLesson: 10));
        PrintRow(Evaluate("S05: 2人边界(10抽/节)", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 2, lessons: 100, drawsPerLesson: 10));
        PrintRow(Evaluate("S06: CWJ不在名单(37人)", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 37, lessons: 100, drawsPerLesson: 10, includeCwj: false));
        PrintRow(Evaluate("S07: CWJ初始领先+4", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 38, lessons: 50, drawsPerLesson: 10, preSeedLead: 4));
        PrintRow(Evaluate("S08: CWJ初始未中20轮", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 38, lessons: 50, drawsPerLesson: 10, preSeedMisses: 20));
        var s09 = Evaluate("S09: 多节动态课长(5/10/15/20)", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 38, lessons: 120, drawsPerLesson: 10, customLessonLengths: new[] { 5, 10, 15, 20 });
        PrintRow(s09);
        Console.WriteLine($"    -> EMA LearnedLessonDrawTarget after mixed lessons: {s09.FinalLearnedTargetMean:F2}");
        PrintRow(Evaluate("S10: 应用每3抽重启恢复", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 38, lessons: 40, drawsPerLesson: 10, restartEvery3: true));
        PrintRow(Evaluate("S11: 课程目标未知(无Begin)", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 38, lessons: 100, drawsPerLesson: 10, unknownLesson: true));
        PrintRow(Evaluate("S12: 课程提前结束(4抽/节)", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 38, lessons: 100, drawsPerLesson: 4));

        Console.WriteLine("\n--- Lesson Length Sensitivity (38 students, EMA learned vs explicit, 32 seeds) ---");
        foreach (int len in new[] { 5, 10, 15, 20 })
        {
            var uni = Evaluate($"Unified(len={len})", "Unified", null, VerifySeedsCrn, rosterSize: 38, lessons: 150, drawsPerLesson: len);
            var propEma = Evaluate($"Proposed-EMA(len={len})", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 38, lessons: 150, drawsPerLesson: len, explicitTarget: false);
            var propExp = Evaluate($"Proposed-Exp(len={len})", "Proposed", bestConfig, VerifySeedsCrn, rosterSize: 38, lessons: 150, drawsPerLesson: len, explicitTarget: true);
            PrintRow(uni);
            PrintRow(propEma);
            Console.WriteLine($"    -> EMA converged target for len={len}: {propEma.FinalLearnedTargetMean:F2}");
            PrintRow(propExp);
        }
    }
}
