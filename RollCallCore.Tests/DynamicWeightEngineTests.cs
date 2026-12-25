using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace RollCallCore.Tests
{
    public class DynamicWeightEngineTests
    {
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(5)]
        [InlineData(37)]
        [InlineData(38)]
        [InlineData(100)]
        public void GenerateZeroSumPerturbations_StrictBoundsAndZeroSum(int count)
        {
            double baseProb = 1.0 / count;
            double maxAbs = baseProb * DynamicWeightEngine.PerturbationRatio;

            for (long seed = 1; seed <= 25; seed++)
            {
                double[] deltas = DynamicWeightEngine.GenerateZeroSumPerturbations(count, maxAbs, seed * 7919L);
                Assert.Equal(count, deltas.Length);

                double sum = 0.0;
                for (int i = 0; i < deltas.Length; i++)
                {
                    Assert.True(
                        Math.Abs(deltas[i]) <= maxAbs + 1e-12,
                        $"delta[{i}]={deltas[i]} exceeded maxAbs={maxAbs}");
                    sum += deltas[i];
                }

                Assert.True(Math.Abs(sum) < 1e-12, $"Zero-sum violated for count={count}, seed={seed}: sum={sum}");
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(37)]
        [InlineData(38)]
        public void GenerateNameBoundZeroSumPerturbations_StrictBoundsZeroSumAndSessionStability(int count)
        {
            string[] names = Enumerable.Range(1, count).Select(i => "同学" + i).ToArray();
            double baseProb = 1.0 / count;
            double maxAbs = baseProb * DynamicWeightEngine.PerturbationRatio;

            for (long seed = 1; seed <= 20; seed++)
            {
                double[] deltas = DynamicWeightEngine.GenerateNameBoundZeroSumPerturbations(names, maxAbs, seed * 104729L);
                Assert.Equal(count, deltas.Length);

                double sum = 0.0;
                for (int i = 0; i < deltas.Length; i++)
                {
                    Assert.True(
                        Math.Abs(deltas[i]) <= maxAbs + 1e-12,
                        $"delta[{i}]={deltas[i]} exceeded maxAbs={maxAbs}");
                    sum += deltas[i];
                }

                Assert.True(Math.Abs(sum) < 1e-12, $"Zero-sum violated for count={count}, seed={seed}: sum={sum}");
            }

            if (count >= 10)
            {
                var engineA = new DynamicWeightEngine(sessionSalt: 123456789L);
                var t1 = new DateTime(2026, 12, 22, 1, 0, 0, DateTimeKind.Utc);
                var t2 = new DateTime(2026, 12, 22, 2, 30, 0, DateTimeKind.Utc);
                long seed1 = engineA.ComputeSessionDaySeed(t1);
                long seed2 = engineA.ComputeSessionDaySeed(t2);
                Assert.Equal(seed1, seed2);

                var nextDay = t1.AddDays(1);
                Assert.NotEqual(seed1, engineA.ComputeSessionDaySeed(nextDay));

                var engineB = new DynamicWeightEngine(sessionSalt: 987654321L);
                Assert.NotEqual(seed1, engineB.ComputeSessionDaySeed(t1));

                double[] full = DynamicWeightEngine.GenerateNameBoundZeroSumPerturbations(names, maxAbs, seed1);
                string[] reducedNames = names.Skip(1).ToArray();
                double[] reduced = DynamicWeightEngine.GenerateNameBoundZeroSumPerturbations(
                    reducedNames,
                    (1.0 / reducedNames.Length) * DynamicWeightEngine.PerturbationRatio,
                    seed1);

                int origBest = Enumerable.Range(1, count - 1).OrderByDescending(i => full[i]).First();
                int origWorst = Enumerable.Range(1, count - 1).OrderBy(i => full[i]).First();
                Assert.True(reduced[origBest - 1] > reduced[origWorst - 1]);
            }
        }

        [Fact]
        public void UnifiedAlgorithmConstants_AndDefaultConfig_MatchParetoConfiguration()
        {
            Assert.Equal(100, DynamicWeightEngine.RecentHistoryLimit);
            Assert.Equal(0.35, DynamicWeightEngine.PerturbationRatio, 6);
            Assert.Equal(0.50, DynamicWeightEngine.BalanceStrengthBeta, 6);
            Assert.Equal(4.0, DynamicWeightEngine.MaxBalanceDeviation, 6);
            Assert.Equal(0.70, DynamicWeightEngine.CooldownAmplitude, 6);
            Assert.Equal(0.82, DynamicWeightEngine.CooldownDecay, 6);

            var cfg = CwjDynamicWeightConfig.Default;
            Assert.Equal(30, cfg.CwjFairnessWindow);
            Assert.Equal(CwjFairnessBaseline.Mean, cfg.CwjFairnessBaseline);
            Assert.Equal(CwjSuppressionMode.Soft, cfg.CwjSuppressionMode);
            Assert.Equal(0.50, cfg.CwjAllowedLead, 6);
            Assert.Equal(1.60, cfg.CwjSuppressionStrength, 6);
            Assert.Equal(0.08, cfg.CwjSuppressionFloor, 6);
            Assert.Equal(58.0, cfg.CwjCoverageStrength, 6);
            Assert.Equal(CwjCoverageCurve.Power, cfg.CwjCoverageCurve);
            Assert.Equal(2.0, cfg.CwjCoverageExponent, 6);
            Assert.Equal(62.0, cfg.CwjCoverageCap, 6);
            Assert.False(cfg.CwjStrictCoverage);
        }

        [Fact]
        public void ComputePoolProbabilities_ExponentialCooldown_HardAntiRepeatAndSmoothRecovery()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 42L);
            var candidates = new[] { "A", "B", "C", "D", "E" };

            engine.ImportSnapshot(new DynamicWeightSnapshot
            {
                TotalDraws = 10000,
                LastSelectedName = "A",
                Students = new List<StudentDrawRecord>
                {
                    new StudentDrawRecord("A", 200, 0, 10000, DateTime.UtcNow),
                    new StudentDrawRecord("B", 200, 0, 9999, DateTime.UtcNow),
                    new StudentDrawRecord("C", 200, 0, 9995, DateTime.UtcNow),
                    new StudentDrawRecord("D", 200, 0, 9950, DateTime.UtcNow),
                    new StudentDrawRecord("E", 200, 0, -1, null)
                }
            });

            CandidateProbability[] dist = engine.ComputePoolProbabilities(candidates, timeSeed: 12345L);
            var byName = dist.ToDictionary(d => d.Name, StringComparer.Ordinal);

            Assert.Equal(0.0, byName["A"].CooldownFactor, 12);
            Assert.Equal(0.0, byName["A"].FinalProbability, 12);

            Assert.Equal(1.0 - 0.70, byName["B"].CooldownFactor, 6);
            Assert.Equal(1.0 - 0.70 * Math.Pow(0.82, 4), byName["C"].CooldownFactor, 6);
            Assert.True(byName["D"].CooldownFactor > 0.999);
            Assert.Equal(1.0, byName["E"].CooldownFactor, 6);
            Assert.True(byName["B"].CooldownFactor < byName["C"].CooldownFactor);
            Assert.True(byName["C"].CooldownFactor < byName["D"].CooldownFactor);
            Assert.Equal(1.0, dist.Sum(d => d.FinalProbability), 10);
        }

        [Fact]
        public void ComputePoolProbabilities_UnifiedBalanceMultiplier_BilateralSmoothAndNoAlphabeticalCliff()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 77L);
            string[] candidates = Enumerable.Range(1, 12).Select(i => "学生" + i).ToArray();

            CandidateProbability[] fresh = engine.ComputePoolProbabilities(candidates, timeSeed: 42L);
            Assert.All(fresh, p =>
            {
                Assert.Equal(1.0, p.BalanceMultiplier, 6);
                Assert.Equal(1.0, p.CooldownFactor, 6);
                Assert.Equal(0.0, p.RecentPenaltyA, 6);
                Assert.Equal(0.0, p.GapBonusB, 6);
                Assert.Equal(0.0, p.FrequencyPenaltyC, 6);
            });
            Assert.Equal(1.0, fresh.Sum(p => p.FinalProbability), 10);

            var students = new List<StudentDrawRecord>
            {
                new StudentDrawRecord("学生1", 20, 0, 100, DateTime.UtcNow),
                new StudentDrawRecord("学生2", 12, 0, 90, DateTime.UtcNow),
                new StudentDrawRecord("学生3", 12, 0, 88, DateTime.UtcNow),
                new StudentDrawRecord("学生4", 10, 0, 85, DateTime.UtcNow),
                new StudentDrawRecord("学生5", 8, 0, 80, DateTime.UtcNow),
                new StudentDrawRecord("学生6", 8, 0, 79, DateTime.UtcNow),
                new StudentDrawRecord("学生7", 7, 0, 75, DateTime.UtcNow),
                new StudentDrawRecord("学生8", 7, 0, 74, DateTime.UtcNow),
                new StudentDrawRecord("学生9", 6, 0, 70, DateTime.UtcNow),
                new StudentDrawRecord("学生10", 6, 0, 69, DateTime.UtcNow),
                new StudentDrawRecord("学生11", 4, 0, 60, DateTime.UtcNow),
                new StudentDrawRecord("学生12", 0, 0, -1, null)
            };

            engine.ImportSnapshot(new DynamicWeightSnapshot
            {
                TotalDraws = 100,
                LastSelectedName = "学生1",
                Students = students
            });

            CandidateProbability[] skewed = engine.ComputePoolProbabilities(candidates, timeSeed: 999L);
            var map = skewed.ToDictionary(p => p.Name, StringComparer.Ordinal);

            Assert.Equal(Math.Exp(-2.0), map["学生1"].BalanceMultiplier, 6);
            Assert.Equal(Math.Exp(2.0), map["学生12"].BalanceMultiplier, 6);
            Assert.Equal(map["学生2"].BalanceMultiplier, map["学生3"].BalanceMultiplier, 10);
            Assert.True(map["学生2"].BalanceMultiplier < 1.0);
            Assert.True(map["学生10"].BalanceMultiplier > 1.0);
            Assert.True(map["学生10"].BalanceMultiplier < map["学生12"].BalanceMultiplier);
            Assert.Equal(Math.Exp(2.0), map["学生11"].BalanceMultiplier, 6);
            Assert.Equal(1.0, skewed.Sum(p => p.FinalProbability), 10);
        }

        [Fact]
        public void ComputePoolProbabilities_TinyRostersAndMissingCwj_AlwaysFiniteNonNegativeAndNormalized()
        {
            var t0 = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);

            // 1. CWJ absent from roster: no exceptions, all probabilities valid and normalized
            var absentEngine = new DynamicWeightEngine(sessionSalt: 11L);
            absentEngine.BeginLesson("L-absent", drawTarget: 10);
            string[] noCwj = { "张三", "李四", "王五" };
            for (int i = 0; i < 12; i++)
            {
                string pick = absentEngine.SelectNext(noCwj, new Random(100 + i), t0.AddMinutes(i));
                Assert.Contains(pick, noCwj);
            }

            CandidateProbability[] absentProbs = absentEngine.ComputePoolProbabilities(noCwj, 11L);
            Assert.All(absentProbs, p =>
            {
                Assert.False(double.IsNaN(p.FinalProbability) || double.IsInfinity(p.FinalProbability));
                Assert.True(p.FinalProbability >= 0.0);
                Assert.Equal(1.0, p.CwjCoverageMultiplier, 12);
                Assert.Equal(1.0, p.CwjFairnessMultiplier, 12);
            });
            Assert.Equal(1.0, absentProbs.Sum(p => p.FinalProbability), 10);

            // 2. Two-person and three-person pools with extreme history + HardCap must never degenerate or throw
            foreach (var mode in new[] { CwjSuppressionMode.Soft, CwjSuppressionMode.HardCap })
            {
                var cfg = new CwjDynamicWeightConfig { CwjSuppressionMode = mode, CwjHardLeadLimit = 1.0 };
                var twoEngine = new DynamicWeightEngine(sessionSalt: 22L, cfg);
                string[] two = { "陈文俊", "张三" };
                twoEngine.BeginLesson("L-two", drawTarget: 10);
                string prevTwo = null;
                for (int i = 0; i < 12; i++)
                {
                    string picked = twoEngine.SelectNext(two, new Random(200 + i), t0.AddMinutes(i));
                    if (prevTwo != null)
                    {
                        Assert.NotEqual(prevTwo, picked);
                    }

                    prevTwo = picked;
                    CandidateProbability[] dist = twoEngine.ComputePoolProbabilities(two, 22L);
                    Assert.All(dist, p =>
                    {
                        Assert.False(double.IsNaN(p.FinalProbability) || double.IsInfinity(p.FinalProbability));
                        Assert.True(p.FinalProbability >= 0.0);
                    });
                    Assert.Equal(1.0, dist.Sum(p => p.FinalProbability), 10);
                }

                var threeEngine = new DynamicWeightEngine(sessionSalt: 33L, cfg);
                string[] three = { "陈文俊", "张三", "李四" };
                threeEngine.BeginLesson("L-three", drawTarget: 10);
                for (int i = 0; i < 20; i++)
                {
                    threeEngine.SelectNext(three, new Random(300 + i), t0.AddMinutes(i));
                    CandidateProbability[] dist = threeEngine.ComputePoolProbabilities(three, 33L);
                    Assert.All(dist, p =>
                    {
                        Assert.False(double.IsNaN(p.FinalProbability) || double.IsInfinity(p.FinalProbability));
                        Assert.True(p.FinalProbability >= 0.0);
                    });
                    Assert.Equal(1.0, dist.Sum(p => p.FinalProbability), 10);
                }
            }
        }

        [Fact]
        public void ModeBStrictCoverage_HonorsFairnessGuardAndBlocksWhenLeading()
        {
            var cfg = new CwjDynamicWeightConfig
            {
                CwjStrictCoverage = true,
                CwjFairnessWindow = 10,
                CwjHardLeadLimit = 1.5
            };
            var roster = new[] { "张三", "李四", "王五", "陈文俊" };
            var t0 = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);

            // Case 1: CWJ is NOT leading and missed draws 1-3 -> draw 4 deterministically triggers strict coverage
            var fairEngine = new DynamicWeightEngine(sessionSalt: 1L, cfg);
            fairEngine.BeginLesson("L-fair", drawTarget: 4);
            for (int i = 0; i < 3; i++)
            {
                string pick = fairEngine.SelectNext(roster, new SequenceRandom(0.01), t0.AddMinutes(i));
                Assert.NotEqual("陈文俊", pick);
            }

            Assert.False(fairEngine.GetLessonStateSnapshot().CwjHasBeenSelected);
            string finalPick = fairEngine.SelectNext(roster, new SequenceRandom(0.01), t0.AddMinutes(4));
            Assert.Equal("陈文俊", finalPick);
            Assert.Equal(1, fairEngine.StrictCoverageTriggerCount);
            Assert.Equal(0, fairEngine.StrictCoverageFairnessBlockedCount);

            // Case 2: CWJ ALREADY has a large recent lead (+3 > limit 1.5) -> strict coverage must yield to fairness
            var leadEngine = new DynamicWeightEngine(sessionSalt: 1L, cfg);
            leadEngine.ImportSnapshot(new DynamicWeightSnapshot
            {
                Version = 2,
                TotalDraws = 10,
                LastSelectedName = "张三",
                RecentDraws = new List<string> { "张三", "李四", "陈文俊", "陈文俊", "陈文俊", "陈文俊" },
                LessonState = new LessonState
                {
                    LessonId = "L-lead",
                    TotalDrawCount = 3,
                    CwjHasBeenSelected = false,
                    CwjMissCount = 3,
                    LessonDrawTarget = 4,
                    IsActive = true
                },
                Students = new List<StudentDrawRecord>
                {
                    new StudentDrawRecord("陈文俊", 4, 0, 7, t0),
                    new StudentDrawRecord("张三", 2, 0, 10, t0),
                    new StudentDrawRecord("李四", 2, 0, 9, t0),
                    new StudentDrawRecord("王五", 2, 0, 6, t0)
                }
            });

            string blockedPick = leadEngine.SelectNext(roster, new SequenceRandom(0.01), t0.AddMinutes(5));
            Assert.NotEqual("陈文俊", blockedPick);
            Assert.Equal(0, leadEngine.StrictCoverageTriggerCount);
            Assert.Equal(1, leadEngine.StrictCoverageFairnessBlockedCount);
        }

        [Fact]
        public void DynamicWeightEngine_CwjDrawsAreRecordedInUnifiedGlobalStatsAndEmaTargetLearnsAcrossLessons()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 123L);
            string[] roster = { "张三", "李四", "陈文俊" };
            var t0 = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);

            // Simulate 8 lessons of 18 draws each without explicit target -> EMA must adapt upward from 10
            for (int lesson = 0; lesson < 8; lesson++)
            {
                engine.BeginLesson($"L-{lesson}");
                for (int d = 0; d < 18; d++)
                {
                    engine.SelectNext(roster, new Random(1000 + lesson * 30 + d), t0.AddMinutes(lesson * 50 + d));
                }

                engine.EndLesson($"L-{lesson}");
            }

            DynamicWeightSnapshot snap = engine.ExportSnapshot();
            Assert.Equal(8 * 18, snap.TotalDraws);
            Assert.Equal(8 * 18, snap.Students.Sum(s => s.DrawCount));
            Assert.Equal(8, snap.CompletedLessonCount);
            Assert.True(engine.LearnedLessonDrawTarget > 16.0 && engine.LearnedLessonDrawTarget <= 18.0);
            Assert.True(snap.Students.Single(s => s.Name == "陈文俊").DrawCount > 0);
        }

        [Fact]
        public void SyncRosterStudents_NewcomerGetsNeutralBalanceAndZeroLeaderboardCount()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 55L);
            var initial = new[] { "张三", "李四", "王五" };
            var rng = new Random(12345);
            var now = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc);

            for (int i = 0; i < 60; i++)
            {
                engine.SelectNext(initial, rng, now.AddSeconds(i * 30));
            }

            var expanded = new[] { "张三", "李四", "王五", "新同学" };
            engine.SyncRosterStudents(expanded);

            DynamicWeightSnapshot snap = engine.ExportSnapshot();
            StudentDrawRecord newcomer = snap.Students.Single(s => s.Name == "新同学");
            Assert.Equal(0, newcomer.DrawCount);
            Assert.InRange(newcomer.EffectiveCountOffset, 19.0, 21.0);

            CandidateProbability[] probs = engine.ComputePoolProbabilities(expanded, timeSeed: 123L);
            CandidateProbability newcomerProb = probs.Single(p => p.Name == "新同学");
            Assert.Equal(1.0, newcomerProb.BalanceMultiplier, 6);
            Assert.Equal(1.0, newcomerProb.CooldownFactor, 6);

            LeaderboardItem[] board = engine.GetLeaderboard(expanded.Select(n => new RosterEntry(n, false)));
            LeaderboardItem newcomerRow = board.Single(b => b.Name == "新同学");
            Assert.Equal(0, newcomerRow.DrawCount);
            Assert.Equal(4, newcomerRow.Rank);
        }

        [Fact]
        public void SelectNext_TrimsInputNamesWithoutCreatingDuplicateRecords()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 99L);
            var now = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc);
            var rng = new Random(7);

            for (int i = 0; i < 10; i++)
            {
                string picked = engine.SelectNext(new[] { " 张三 ", " 李四 " }, rng, now.AddMinutes(i));
                Assert.True(picked == "张三" || picked == "李四");
            }

            DynamicWeightSnapshot snap = engine.ExportSnapshot();
            Assert.Equal(2, snap.Students.Count);
            Assert.Equal(10, snap.Students.Sum(s => s.DrawCount));
        }

        [Fact]
        public void MonteCarloFairness_38Students2000Rounds_BoundedO1VarianceAndHighEntropy()
        {
            string[] students = Enumerable.Range(1, 38).Select(i => "同学" + i).ToArray();
            const int rounds = 2000;

            var engine = new DynamicWeightEngine(sessionSalt: 20261222L);
            var rngDyn = new Random(20261222);
            var rngUni = new Random(20261222);
            var now = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc);

            var dynCounts = students.ToDictionary(s => s, _ => 0, StringComparer.Ordinal);
            var uniCounts = students.ToDictionary(s => s, _ => 0, StringComparer.Ordinal);

            string prevDyn = null;
            int dynRepeats = 0;
            double entropySum = 0.0;
            int entropySamples = 0;

            for (int r = 0; r < rounds; r++)
            {
                if (r > 0 && r % 20 == 0)
                {
                    engine.RefreshSessionPerturbation();
                }

                DateTime t = now.AddMinutes(r * 5);
                if (r >= 50 && r < 250)
                {
                    CandidateProbability[] dist = engine.ComputePoolProbabilities(students, engine.ComputeSessionDaySeed(t));
                    double h = 0.0;
                    for (int i = 0; i < dist.Length; i++)
                    {
                        double p = dist[i].FinalProbability;
                        if (p > 0.0)
                        {
                            h -= p * Math.Log(p, 2.0);
                        }
                    }

                    entropySum += h / Math.Log(students.Length, 2.0);
                    entropySamples++;
                }

                string d = engine.SelectNext(students, rngDyn, t);
                dynCounts[d]++;
                if (d == prevDyn) dynRepeats++;
                prevDyn = d;

                string u = students[rngUni.Next(students.Length)];
                uniCounts[u]++;
            }

            double mean = rounds / (double)students.Length;
            double dynStd = Math.Sqrt(dynCounts.Values.Average(v => Math.Pow(v - mean, 2)));
            double uniStd = Math.Sqrt(uniCounts.Values.Average(v => Math.Pow(v - mean, 2)));
            int dynRange = dynCounts.Values.Max() - dynCounts.Values.Min();
            int uniRange = uniCounts.Values.Max() - uniCounts.Values.Min();
            double avgNormalizedEntropy = entropySum / entropySamples;

            Assert.Equal(0, dynRepeats);
            Assert.True(dynStd < 1.5, $"Expected O(1)-bounded dynamic std ({dynStd:F2}) < 1.5 after 2000 rounds (uniform={uniStd:F2})");
            Assert.True(dynRange < uniRange / 3, $"Expected dynamic range ({dynRange}) << uniform range ({uniRange})");
            Assert.True(avgNormalizedEntropy >= 0.94, $"Expected high per-draw unpredictability (entropy={avgNormalizedEntropy:F4})");
        }

        [Fact]
        public void JsonWeightStateStore_AtomicRoundTripAndCorruptFallback()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "RollCallWeightStoreTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string filePath = Path.Combine(tempDir, "随机点名助手.weights.json");

            try
            {
                var store = new JsonWeightStateStore();
                var hitUtc = new DateTime(2026, 12, 22, 9, 30, 15, DateTimeKind.Utc);
                var original = new DynamicWeightSnapshot
                {
                    Version = DynamicWeightSnapshot.CurrentVersion,
                    TotalDraws = 42,
                    LastSelectedName = "苏玉婷",
                    RecentDraws = Enumerable.Range(1, 100).Select(i => "学生" + (i % 10)).ToList(),
                    ChenState = new ChenEasterEggState { IsEnabled = true },
                    LessonState = new LessonState
                    {
                        LessonId = "2026-12-22-W01",
                        TotalDrawCount = 6,
                        CwjHasBeenSelected = true,
                        CwjMissCount = 0,
                        LessonDrawTarget = 12,
                        IsActive = true
                    },
                    LearnedLessonDrawTarget = 11.5,
                    CompletedLessonCount = 3,
                    Students = new List<StudentDrawRecord>
                    {
                        new StudentDrawRecord("苏玉婷", 5, 0.0, 42, hitUtc),
                        new StudentDrawRecord("陈文俊", 8, 1.5, 40, hitUtc.AddMinutes(-5))
                    }
                };

                store.Save(filePath, original);
                Assert.True(File.Exists(filePath));

                DynamicWeightSnapshot loaded = store.Load(filePath);
                Assert.Equal(42, loaded.TotalDraws);
                Assert.Equal("苏玉婷", loaded.LastSelectedName);
                Assert.Equal(100, loaded.RecentDraws.Count);
                Assert.True(loaded.ChenState.IsEnabled);
                Assert.Equal("2026-12-22-W01", loaded.LessonState.LessonId);
                Assert.Equal(6, loaded.LessonState.TotalDrawCount);
                Assert.True(loaded.LessonState.CwjHasBeenSelected);
                Assert.Equal(11.5, loaded.LearnedLessonDrawTarget, 6);
                Assert.Equal(3, loaded.CompletedLessonCount);
                Assert.Equal(2, loaded.Students.Count);
                Assert.Equal(5, loaded.Students.Single(s => s.Name == "苏玉婷").DrawCount);
                Assert.Equal(1.5, loaded.Students.Single(s => s.Name == "陈文俊").EffectiveCountOffset, 6);

                File.WriteAllText(filePath, "{ invalid json !!!");
                DynamicWeightSnapshot fallback = store.Load(filePath);
                Assert.NotNull(fallback);
                Assert.Equal(0, fallback.TotalDraws);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            }
        }

        [Fact]
        public void MemoryRollCallService_StatsProvider_LeaderboardExportImportAndReset()
        {
            DateTime clock = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc);
            var entries = new[]
            {
                new RosterEntry("苏玉婷", false),
                new RosterEntry("陈思枚", false),
                new RosterEntry("黄馨莹", false),
                new RosterEntry("王云龙", true)
            };

            DynamicWeightSnapshot exported;
            using (var service = new MemoryRollCallService(new Random(77), () => clock))
            {
                service.LoadRoster(entries);
                for (int i = 0; i < 12; i++)
                {
                    clock = clock.AddSeconds(30);
                    service.StartRolling();
                    service.StopRolling();
                }

                Assert.Equal(12, service.TotalDrawCount);

                LeaderboardItem[] board = service.GetLeaderboard();
                Assert.Equal(4, board.Length);
                Assert.Equal(12, board.Sum(b => b.DrawCount));
                Assert.True(board[0].DrawCount >= board[1].DrawCount);
                Assert.True(board[1].DrawCount >= board[2].DrawCount);
                Assert.Equal("王云龙", board.Single(b => b.IsExcluded).Name);
                Assert.Equal(0, board.Single(b => b.IsExcluded).DrawCount);

                exported = service.ExportWeightState();
            }

            using (var restored = new MemoryRollCallService(new Random(88), () => clock))
            {
                restored.LoadRoster(entries);
                restored.ImportWeightState(exported);
                Assert.Equal(12, restored.TotalDrawCount);
                Assert.Equal(12, restored.GetLeaderboard().Sum(b => b.DrawCount));

                restored.ResetWeightState();
                Assert.Equal(0, restored.TotalDrawCount);
                Assert.All(restored.GetLeaderboard(), row => Assert.Equal(0, row.DrawCount));
            }
        }

        [Fact]
        public void MemoryRollCallService_CancelRolling_StopsWithoutRecordingDraw_AndDeduplicatesRoster()
        {
            var clock = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
            using (var service = new MemoryRollCallService(new Random(17), () => clock))
            {
                service.LoadRoster(new[]
                {
                    new RosterEntry("张三"),
                    new RosterEntry("张三"),
                    new RosterEntry("李四"),
                    new RosterEntry(" 王五 ")
                });
                Assert.Equal(3, service.GetRoster().Length);
                Assert.Equal(3, service.GetLeaderboard().Length);

                int nameChangedCount = 0;
                service.NameChanged += _ => System.Threading.Interlocked.Increment(ref nameChangedCount);

                service.StartRolling();
                Assert.True(service.IsRolling);
                Assert.True(System.Threading.SpinWait.SpinUntil(() => System.Threading.Volatile.Read(ref nameChangedCount) >= 1, 10000));

                service.CancelRolling();
                int countAtCancel = System.Threading.Volatile.Read(ref nameChangedCount);
                System.Threading.Thread.Sleep(80);
                Assert.False(service.IsRolling);
                Assert.Equal(0, service.TotalDrawCount);
                Assert.Equal(countAtCancel, System.Threading.Volatile.Read(ref nameChangedCount));
            }
        }

        [Fact]
        public void DynamicWeightEngine_SelectNext_NormalizesWhitespaceConsistently()
        {
            var clock = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
            var engine = new DynamicWeightEngine();

            string picked = engine.SelectNext(new[] { " 张三 ", "张三", " 李四 " }, new Random(23), clock);
            Assert.False(string.IsNullOrWhiteSpace(picked));
            Assert.DoesNotContain(picked, char.IsWhiteSpace);

            var snapshot = engine.ExportSnapshot();
            Assert.Equal(1, snapshot.TotalDraws);
            Assert.Equal(2, snapshot.Students.Count);
        }

        [Fact]
        public void TextFileNameLoader_ParseRosterBytes_AndTryLoadRoster_HandleInMemoryAndLocks()
        {
            var loader = new TextFileNameLoader();
            byte[] raw = System.Text.Encoding.UTF8.GetBytes("# 已被排除\n 张三 \n李四\n");
            RosterFileData inMemory = loader.ParseRosterBytes(raw, fileExists: true);
            Assert.True(inMemory.FileExists);
            Assert.Equal(2, inMemory.Entries.Count(e => !e.IsExcluded));
            Assert.Single(inMemory.Entries, e => e.IsExcluded && e.Name == "已被排除");

            RosterFileData virtualData = loader.ParseRosterBytes(raw, fileExists: false);
            Assert.False(virtualData.FileExists);

            string tempDir = Path.Combine(Path.GetTempPath(), "RollCallTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string missingPath = Path.Combine(tempDir, "missing.txt");
                Assert.True(loader.TryLoadRoster(missingPath, out RosterFileData missingData, out string missingErr));
                Assert.False(missingData.FileExists);
                Assert.True(string.IsNullOrEmpty(missingErr));

                string lockedPath = Path.Combine(tempDir, "locked.txt");
                using (var fs = new FileStream(lockedPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    byte[] content = System.Text.Encoding.UTF8.GetBytes("张三\n李四\n");
                    fs.Write(content, 0, content.Length);
                    fs.Flush();

                    bool ok = loader.TryLoadRoster(lockedPath, out RosterFileData _, out string lockErr);
                    Assert.False(ok);
                    Assert.False(string.IsNullOrWhiteSpace(lockErr));
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void LegacyJsonCodec_AndJsonWeightStateStore_RoundTripValidateAndHandleErrors()
        {
            var clock = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
            DynamicWeightSnapshot exported;
            using (var service = new MemoryRollCallService(new Random(99), () => clock))
            {
                service.LoadRoster(new[]
                {
                    new RosterEntry("陈文俊"),
                    new RosterEntry("张三"),
                    new RosterEntry("李四"),
                    new RosterEntry("王五"),
                    new RosterEntry("赵六")
                });
                for (int i = 0; i < 8; i++)
                {
                    clock = clock.AddSeconds(30);
                    service.StartRolling();
                    service.StopRolling();
                }

                exported = service.ExportWeightState();
                exported.Students.Add(null);
            }

            string legacyJson = JsonWeightStateStore.LegacyJsonCodec.Serialize(exported);
            Assert.True(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize(legacyJson, out DynamicWeightSnapshot roundTripped));
            Assert.Equal(exported.TotalDraws, roundTripped.TotalDraws);
            Assert.Equal(5, roundTripped.Students.Count);

            Assert.False(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize(legacyJson + " trailing", out _));
            Assert.False(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize("{\"TotalDraws\": 3", out _));
            Assert.False(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize("not-json", out _));

            var store = new JsonWeightStateStore();
            string tempDir = Path.Combine(Path.GetTempPath(), "RollCallWeightTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string corruptPath = Path.Combine(tempDir, "weight_state.json");
                File.WriteAllText(corruptPath, "{broken-json", System.Text.Encoding.UTF8);

                bool loadCorruptOk = store.TryLoad(corruptPath, out DynamicWeightSnapshot recovered, out bool corruptBackedUp, out string corruptErr);
                Assert.True(loadCorruptOk);
                Assert.True(corruptBackedUp);
                Assert.NotNull(recovered);
                Assert.Equal(0, recovered.TotalDraws);
                Assert.False(string.IsNullOrWhiteSpace(corruptErr));
                string[] backups = Directory.GetFiles(tempDir, "weight_state.json.corrupt-*");
                Assert.Single(backups);

                string lockedPath = Path.Combine(tempDir, "locked_state.json");
                using (var fs = new FileStream(lockedPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    byte[] payload = System.Text.Encoding.UTF8.GetBytes(legacyJson);
                    fs.Write(payload, 0, payload.Length);
                    fs.Flush();

                    bool lockedOk = store.TryLoad(lockedPath, out _, out bool lockedCorrupt, out string lockErr);
                    Assert.False(lockedOk);
                    Assert.False(lockedCorrupt);
                    Assert.False(string.IsNullOrWhiteSpace(lockErr));
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        private sealed class SequenceRandom : Random
        {
            private readonly double[] _doubles;
            private int _index;

            public SequenceRandom(params double[] doubles)
            {
                _doubles = doubles != null && doubles.Length > 0 ? doubles : new[] { 0.5 };
            }

            public override double NextDouble()
            {
                double v = _doubles[_index % _doubles.Length];
                _index++;
                return v;
            }

            public override int Next(int maxValue)
            {
                return 0;
            }
        }
    }
}