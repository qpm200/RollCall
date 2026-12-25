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
        public void UnifiedAlgorithmConstants_MatchVerifiedConfiguration()
        {
            Assert.Equal(5, DynamicWeightEngine.ChenAntiRepeatExemptionWindow);
            Assert.Equal(100, DynamicWeightEngine.RecentHistoryLimit);
            Assert.Equal(0.35, DynamicWeightEngine.PerturbationRatio, 6);
            Assert.Equal(0.50, DynamicWeightEngine.BalanceStrengthBeta, 6);
            Assert.Equal(4.0, DynamicWeightEngine.MaxBalanceDeviation, 6);
            Assert.Equal(0.70, DynamicWeightEngine.CooldownAmplitude, 6);
            Assert.Equal(0.82, DynamicWeightEngine.CooldownDecay, 6);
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
        public void Stage1ChenWenjun_StateMachine_HitDropsToMinAndRecoversAfterCooldown()
        {
            var engine = new DynamicWeightEngine();
            var roster = new[] { "陈文俊", "张三" };
            var t0 = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc);

            Assert.Equal(ChenEasterEggState.BaseProbability, engine.GetCurrentChenProbability(t0), 6);
            Assert.Equal(0.05, engine.GetCurrentChenProbability(t0), 6);

            // A roll below the base probability takes him straight away.
            string pick1 = engine.SelectNext(roster, new SequenceRandom(0.01), t0);
            Assert.Equal("陈文俊", pick1);
            Assert.Equal(ChenEasterEggState.MinProbability, engine.GetCurrentChenProbability(t0.AddMinutes(1)), 6);
            Assert.Equal(0.02, engine.GetCurrentChenProbability(t0.AddMinutes(1)), 6);

            // Still at the floor right before the recovery mark...
            Assert.Equal(0.02, engine.GetCurrentChenProbability(t0.AddMinutes(9)), 6);
            // ...and back to base once the 10-minute cooldown has elapsed.
            Assert.Equal(ChenEasterEggState.BaseProbability, engine.GetCurrentChenProbability(t0.AddMinutes(10)), 6);
            Assert.Equal(0.05, engine.GetCurrentChenProbability(t0.AddMinutes(10)), 6);
        }

        [Fact]
        public void Stage1ChenWenjun_SitsOutFiveDrawsAfterHitThenEscalatesOnMiss()
        {
            var engine = new DynamicWeightEngine();
            var roster = new[] { "陈文俊", "张三", "李四" };
            var t0 = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc);

            Assert.Equal("陈文俊", engine.SelectNext(roster, new SequenceRandom(0.01), t0));

            // The next five draws must never land on him, even with a roll of exactly 0.
            for (int i = 1; i <= DynamicWeightEngine.ChenAntiRepeatExemptionWindow; i++)
            {
                string picked = engine.SelectNext(roster, new SequenceRandom(0.0), t0.AddSeconds(i));
                Assert.NotEqual("陈文俊", picked);
            }

            // While he sits out, the priority probability is frozen at the floor.
            Assert.Equal(0.02, engine.GetCurrentChenProbability(t0.AddSeconds(6)), 6);

            // The draw right after the window puts him back in the priority pool.
            Assert.Equal("陈文俊", engine.SelectNext(roster, new SequenceRandom(0.0), t0.AddSeconds(7)));

            // Skip the window again, then a miss escalates the probability by one step.
            for (int i = 8; i <= 12; i++)
            {
                engine.SelectNext(roster, new SequenceRandom(0.0), t0.AddSeconds(i));
            }

            engine.SelectNext(roster, new SequenceRandom(0.99), t0.AddSeconds(13));
            Assert.Equal(ChenEasterEggState.MinProbability + ChenEasterEggState.MissIncrement,
                engine.GetCurrentChenProbability(t0.AddSeconds(14)), 6);
            Assert.Equal(0.04, engine.GetCurrentChenProbability(t0.AddSeconds(14)), 6);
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
                    ChenState = new ChenEasterEggState
                    {
                        CurrentProbability = 0.05,
                        ConsecutiveMisses = 2,
                        LastHitUtc = hitUtc
                    },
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
                Assert.Equal(0.05, loaded.ChenState.CurrentProbability, 6);
                Assert.Equal(2, loaded.ChenState.ConsecutiveMisses);
                Assert.NotNull(loaded.ChenState.LastHitUtc);
                Assert.Equal(hitUtc, loaded.ChenState.LastHitUtc.Value.ToUniversalTime());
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
                Assert.True(System.Threading.SpinWait.SpinUntil(() => System.Threading.Volatile.Read(ref nameChangedCount) >= 1, 1000));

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