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

        [Fact]
        public void Option1Constants_MatchParetoOptimalConfiguration()
        {
            Assert.Equal(20, DynamicWeightEngine.RecentWindowSize);
            Assert.Equal(100, DynamicWeightEngine.MidTermWindowSize);
            Assert.Equal(0.14, DynamicWeightEngine.PerturbationRatio, 6);
            Assert.Equal(-0.67, DynamicWeightEngine.MaxRecentPenalty, 6);
            Assert.Equal(0.30, DynamicWeightEngine.MaxGapBonus, 6);
            Assert.Equal(-0.31, DynamicWeightEngine.MaxFrequencyPenalty, 6);
            Assert.Equal(-0.124, DynamicWeightEngine.MinFrequencyPenalty, 6);
            Assert.Equal(0.10, DynamicWeightEngine.MinMultiplierFloor, 6);
            Assert.Equal(0.75, DynamicWeightEngine.MidTermMinMultiplier, 6);
            Assert.Equal(1.25, DynamicWeightEngine.MidTermMaxMultiplier, 6);
        }

        [Fact]
        public void ComputePoolProbabilities_ParameterA_DecaysOver20RoundsAndExpires()
        {
            var engine = new DynamicWeightEngine();
            var candidates = new[] { "A", "B", "C", "D" };

            // Import snapshot with "A" at index 0 (most recent, k=1) and "B" at index 19 (oldest in a-window, k=20)
            // and "C" at index 20 (outside 20-round a-window, inside 100-round n-window)
            var recent = new List<string>();
            recent.Add("A"); // idx 0 -> k=1
            for (int i = 1; i < 19; i++) recent.Add("D");
            recent.Add("B"); // idx 19 -> k=20
            recent.Add("C"); // idx 20 -> k=21 (expired for a_i)

            engine.ImportSnapshot(new DynamicWeightSnapshot
            {
                TotalDraws = 21,
                LastSelectedName = "A",
                RecentDraws = recent
            });

            CandidateProbability[] dist = engine.ComputePoolProbabilities(candidates, timeSeed: 12345L);
            var byName = dist.ToDictionary(d => d.Name, StringComparer.Ordinal);

            Assert.Equal(-0.67, byName["A"].RecentPenaltyA, 6);
            Assert.Equal(-0.67 * (1.0 / 20.0), byName["B"].RecentPenaltyA, 6);
            Assert.Equal(0.0, byName["C"].RecentPenaltyA, 6);
            // "D" appeared 18 times inside window -> capped at MaxRecentPenalty (-0.67)
            Assert.Equal(-0.67, byName["D"].RecentPenaltyA, 6);

            // Hard anti-repeat: "A" was LastSelectedName, so FinalProbability must be 0
            Assert.Equal(0.0, byName["A"].FinalProbability, 12);
            Assert.Equal(1.0, dist.Sum(d => d.FinalProbability), 10);
        }

        [Fact]
        public void ComputePoolProbabilities_ParameterB_C_And_MidTermN_BehaveAsSpecified()
        {
            var engine = new DynamicWeightEngine();
            string[] candidates = Enumerable.Range(1, 12).Select(i => "学生" + i).ToArray();

            // Fresh state: all counts 0 -> no c penalty, no b bonus, n == 1.0
            CandidateProbability[] fresh = engine.ComputePoolProbabilities(candidates, timeSeed: 42L);
            Assert.All(fresh, p =>
            {
                Assert.Equal(0.0, p.RecentPenaltyA, 6);
                Assert.Equal(0.0, p.GapBonusB, 6);
                Assert.Equal(0.0, p.FrequencyPenaltyC, 6);
                Assert.Equal(1.0, p.MidTermMultiplierN, 6);
            });
            Assert.Equal(1.0, fresh.Sum(p => p.FinalProbability), 10);

            // Build skewed state: 100 draws inside recent window (mu = 100/12 = 8.3333)
            // 学生1 drawn 20 times (>= 2*mu -> n = 0.75, highest draw count -> c = -0.31)
            // 学生2 drawn 15 times (second highest -> c between -0.31 and -0.124)
            // 学生3..11 drawn evenly; 学生12 drawn 0 times (cnt = 0 -> n = 1.25, gap >= M -> b = +0.30)
            var recent = new List<string>();
            for (int i = 0; i < 20; i++) recent.Add("学生1");
            for (int i = 0; i < 15; i++) recent.Add("学生2");
            for (int i = 0; i < 13; i++) recent.Add("学生3");
            for (int i = 0; i < 12; i++) recent.Add("学生4");
            for (int i = 0; i < 8; i++) recent.Add("学生5");
            for (int i = 0; i < 8; i++) recent.Add("学生6");
            for (int i = 0; i < 6; i++) recent.Add("学生7");
            for (int i = 0; i < 6; i++) recent.Add("学生8");
            for (int i = 0; i < 6; i++) recent.Add("学生9");
            for (int i = 0; i < 6; i++) recent.Add("学生10");
            // 学生11 & 学生12 have 0 draws in recent 100

            var students = new List<StudentDrawRecord>
            {
                new StudentDrawRecord("学生1", 20, 0, 100, DateTime.UtcNow),
                new StudentDrawRecord("学生2", 15, 0, 99, DateTime.UtcNow),
                new StudentDrawRecord("学生3", 13, 0, 98, DateTime.UtcNow),
                new StudentDrawRecord("学生4", 12, 0, 97, DateTime.UtcNow),
                new StudentDrawRecord("学生5", 8, 0, 90, DateTime.UtcNow),
                new StudentDrawRecord("学生6", 8, 0, 89, DateTime.UtcNow),
                new StudentDrawRecord("学生7", 6, 0, 85, DateTime.UtcNow),
                new StudentDrawRecord("学生8", 6, 0, 84, DateTime.UtcNow),
                new StudentDrawRecord("学生9", 6, 0, 83, DateTime.UtcNow),
                new StudentDrawRecord("学生10", 6, 0, 82, DateTime.UtcNow),
                new StudentDrawRecord("学生11", 0, 0, -1, null),
                new StudentDrawRecord("学生12", 0, 0, -1, null)
            };

            engine.ImportSnapshot(new DynamicWeightSnapshot
            {
                TotalDraws = 100,
                LastSelectedName = "学生1",
                RecentDraws = recent,
                Students = students
            });

            CandidateProbability[] skewed = engine.ComputePoolProbabilities(candidates, timeSeed: 999L);
            var map = skewed.ToDictionary(p => p.Name, StringComparer.Ordinal);

            // Top K = min(10, max(1, 12/3)) = 4 strictly above average (avg = 100/12 = 8.333)
            Assert.Equal(-0.31, map["学生1"].FrequencyPenaltyC, 6);
            Assert.True(map["学生2"].FrequencyPenaltyC < map["学生3"].FrequencyPenaltyC);
            Assert.Equal(-0.124, map["学生4"].FrequencyPenaltyC, 6);
            Assert.Equal(0.0, map["学生5"].FrequencyPenaltyC, 6);
            Assert.Equal(0.0, map["学生12"].FrequencyPenaltyC, 6);

            // Gap bonus b_i caps at +0.30 for long-waiting 学生12
            Assert.Equal(0.30, map["学生12"].GapBonusB, 6);

            // Mid-term n_i bounds: 学生1 (20 >= 2*8.333) -> 0.75; 学生12 (0) -> 1.25
            Assert.Equal(0.75, map["学生1"].MidTermMultiplierN, 6);
            Assert.Equal(1.25, map["学生12"].MidTermMultiplierN, 6);
            Assert.All(skewed, p => Assert.InRange(p.MidTermMultiplierN, 0.75, 1.25));

            // Normalization
            Assert.Equal(1.0, skewed.Sum(p => p.FinalProbability), 10);
        }

        [Fact]
        public void Stage1ChenWenjun_StateMachine_HitCooldownRecoveryAndMissEscalation()
        {
            var engine = new DynamicWeightEngine();
            var roster = new[] { "陈文俊", "张三" };
            var t0 = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc);

            // Initial probability is 15%
            Assert.Equal(0.15, engine.GetCurrentChenProbability(t0), 6);

            // Hit (0.10 < 0.15) -> returns 陈文俊, drops probability to 5%
            string pick1 = engine.SelectNext(roster, new SequenceRandom(0.10), t0);
            Assert.Equal("陈文俊", pick1);
            Assert.Equal(0.05, engine.GetCurrentChenProbability(t0.AddMinutes(1)), 6);
            Assert.Equal(0.05, engine.GetCurrentChenProbability(t0.AddMinutes(9)), 6);

            // After 10 minutes -> recovers to 15%
            Assert.Equal(0.15, engine.GetCurrentChenProbability(t0.AddMinutes(10)), 6);

            // Now test consecutive misses right after hit (within 10 min, starting at 5%):
            // Miss 1 (0.99 >= 0.05) -> must NOT select 陈文俊 in Stage 2 (selects 张三), prob -> 10%
            string m1 = engine.SelectNext(roster, new SequenceRandom(0.99, 0.0), t0.AddMinutes(1));
            Assert.Equal("张三", m1);
            Assert.Equal(0.10, engine.GetCurrentChenProbability(t0.AddMinutes(2)), 6);

            // Miss 2 -> prob -> 15%
            string m2 = engine.SelectNext(roster, new SequenceRandom(0.99, 0.0), t0.AddMinutes(2));
            Assert.Equal("张三", m2);
            Assert.Equal(0.15, engine.GetCurrentChenProbability(t0.AddMinutes(3)), 6);

            // Miss 3 -> prob -> 20%
            string m3 = engine.SelectNext(roster, new SequenceRandom(0.99, 0.0), t0.AddMinutes(3));
            Assert.Equal("张三", m3);
            Assert.Equal(0.20, engine.GetCurrentChenProbability(t0.AddMinutes(4)), 6);

            // Miss 4 -> 4 consecutive misses jumps directly to 30% cap
            string m4 = engine.SelectNext(roster, new SequenceRandom(0.99, 0.0), t0.AddMinutes(4));
            Assert.Equal("张三", m4);
            Assert.Equal(0.30, engine.GetCurrentChenProbability(t0.AddMinutes(5)), 6);

            // Miss 5 -> remains capped at 30%
            string m5 = engine.SelectNext(roster, new SequenceRandom(0.99, 0.0), t0.AddMinutes(5));
            Assert.Equal("张三", m5);
            Assert.Equal(0.30, engine.GetCurrentChenProbability(t0.AddMinutes(6)), 6);

            // Roll 0.28 < 0.30 -> hits 陈文俊 and resets back to 5%
            string hitAfterBoost = engine.SelectNext(roster, new SequenceRandom(0.28), t0.AddMinutes(6));
            Assert.Equal("陈文俊", hitAfterBoost);
            Assert.Equal(0.05, engine.GetCurrentChenProbability(t0.AddMinutes(7)), 6);
        }

        [Fact]
        public void ChenAntiRepeatExemptionWindow_Is5AndExemptsOnlyRecent5FromPenaltiesAndHardRepeat()
        {
            Assert.Equal(5, DynamicWeightEngine.ChenAntiRepeatExemptionWindow);

            var engine = new DynamicWeightEngine();
            engine.ImportSnapshot(new DynamicWeightSnapshot
            {
                TotalDraws = 7,
                LastSelectedName = "陈文俊",
                RecentDraws = new List<string>
                {
                    "陈文俊", // k=1 (exempt)
                    "陈文俊", // k=2 (exempt)
                    "张三",   // k=3
                    "李四",   // k=4
                    "陈文俊", // k=5 (exempt)
                    "陈文俊", // k=6 -> contribution -0.67 * 15/20 = -0.5025
                    "张三"    // k=7
                }
            });

            string[] candidates = { "陈文俊", "张三", "李四" };
            CandidateProbability[] on = engine.ComputePoolProbabilities(candidates, timeSeed: 777L);
            var onByName = on.ToDictionary(p => p.Name, StringComparer.Ordinal);

            Assert.True(engine.IsChenEasterEggEnabled);
            Assert.Equal(-0.5025, onByName["陈文俊"].RecentPenaltyA, 6);
            Assert.True(onByName["陈文俊"].FinalProbability > 0.0, "Chen should bypass hard anti-repeat while easter egg is enabled");
            Assert.Equal(1.0, on.Sum(p => p.FinalProbability), 10);

            // Turning the easter egg off removes both exemptions for Chen
            engine.SetChenEasterEggEnabled(false);
            CandidateProbability[] off = engine.ComputePoolProbabilities(candidates, timeSeed: 777L);
            var offByName = off.ToDictionary(p => p.Name, StringComparer.Ordinal);
            Assert.False(engine.IsChenEasterEggEnabled);
            Assert.Equal(-0.67, offByName["陈文俊"].RecentPenaltyA, 6);
            Assert.Equal(0.0, offByName["陈文俊"].FinalProbability, 12);
        }

        [Fact]
        public void ChenEasterEggToggle_DisabledSkipsStage1AndFreezesProbabilityState()
        {
            var engine = new DynamicWeightEngine();
            string[] roster = { "陈文俊", "张三", "李四" };
            var t0 = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);

            string hit = engine.SelectNext(roster, new SequenceRandom(0.01), t0);
            Assert.Equal("陈文俊", hit);
            Assert.Equal(0.05, engine.ExportSnapshot().ChenState.CurrentProbability, 6);

            engine.SetChenEasterEggEnabled(false);
            string pickedWhileOff = engine.SelectNext(roster, new SequenceRandom(0.01, 0.99), t0.AddMinutes(20));
            Assert.NotEqual("陈文俊", pickedWhileOff); // 0.01 would have hit Stage 1, and sample 0.99 avoids anti-repeat

            // Drawn within cooldown window so recovery cannot interfere; internal state stays frozen
            DynamicWeightSnapshot snap = engine.ExportSnapshot();
            Assert.Equal(0, snap.ChenState.ConsecutiveMisses);
            Assert.Equal(0.05, snap.ChenState.CurrentProbability, 6);
            Assert.Equal(t0, snap.ChenState.LastHitUtc);

            // Re-enable resumes the saved state
            engine.SetChenEasterEggEnabled(true);
            string hitAgain = engine.SelectNext(roster, new SequenceRandom(0.01), t0.AddMinutes(25));
            Assert.Equal("陈文俊", hitAgain);
            Assert.Equal(0.05, engine.ExportSnapshot().ChenState.CurrentProbability, 6);
        }

        [Fact]
        public void ChenEasterEggToggle_PersistsInBothCodecsAndDefaultsToTrueForLegacySnapshots()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "RollCallChenToggleTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var store = new JsonWeightStateStore();
                string jsonPath = Path.Combine(tempDir, "weights.json");
                var snapshot = new DynamicWeightSnapshot
                {
                    TotalDraws = 3,
                    ChenState = new ChenEasterEggState
                    {
                        IsEnabled = false,
                        CurrentProbability = 0.10,
                        ConsecutiveMisses = 1
                    }
                };

                store.Save(jsonPath, snapshot);
                DynamicWeightSnapshot loaded = store.Load(jsonPath);
                Assert.False(loaded.ChenState.IsEnabled);

                string legacy = JsonWeightStateStore.LegacyJsonCodec.Serialize(snapshot);
                Assert.True(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize(legacy, out DynamicWeightSnapshot legacyLoaded));
                Assert.False(legacyLoaded.ChenState.IsEnabled);

                // Legacy snapshots without IsEnabled default to enabled (true)
                string oldJson = "{\"Version\":1,\"ChenState\":{\"CurrentProbability\":0.15,\"ConsecutiveMisses\":0,\"LastHitUtc\":null}}";
                string oldPath = Path.Combine(tempDir, "old.json");
                File.WriteAllText(oldPath, oldJson);
                Assert.True(store.Load(oldPath).ChenState.IsEnabled);

                Assert.True(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize(oldJson, out DynamicWeightSnapshot oldLegacy));
                Assert.True(oldLegacy.ChenState.IsEnabled);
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
        public void SyncRosterStudents_NewcomerGetsEffectiveOffsetAndZeroLeaderboardCount()
        {
            var engine = new DynamicWeightEngine();
            var initial = new[] { "张三", "李四", "王五" };
            var rng = new Random(12345);
            var now = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc);

            for (int i = 0; i < 60; i++)
            {
                engine.SelectNext(initial, rng, now.AddSeconds(i * 30));
            }

            // Add a newcomer "新同学"
            var expanded = new[] { "张三", "李四", "王五", "新同学" };
            engine.SyncRosterStudents(expanded);

            DynamicWeightSnapshot snap = engine.ExportSnapshot();
            StudentDrawRecord newcomer = snap.Students.Single(s => s.Name == "新同学");
            Assert.Equal(0, newcomer.DrawCount);
            Assert.InRange(newcomer.EffectiveCountOffset, 19.0, 21.0);

            LeaderboardItem[] board = engine.GetLeaderboard(expanded.Select(n => new RosterEntry(n, false)));
            LeaderboardItem newcomerRow = board.Single(b => b.Name == "新同学");
            Assert.Equal(0, newcomerRow.DrawCount);
            Assert.Equal(4, newcomerRow.Rank);
        }

        [Fact]
        public void MonteCarloFairness_38Students2000Rounds_SignificantlyTighterThanUniform()
        {
            string[] students = Enumerable.Range(1, 38).Select(i => "同学" + i).ToArray();
            const int rounds = 2000;

            var engine = new DynamicWeightEngine();
            var rngDyn = new Random(20261222);
            var rngUni = new Random(20261222);
            var now = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc);

            var dynCounts = students.ToDictionary(s => s, _ => 0, StringComparer.Ordinal);
            var uniCounts = students.ToDictionary(s => s, _ => 0, StringComparer.Ordinal);

            string prevDyn = null;
            int dynRepeats = 0;

            for (int r = 0; r < rounds; r++)
            {
                string d = engine.SelectNext(students, rngDyn, now.AddSeconds(r * 30));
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

            Assert.Equal(0, dynRepeats);
            Assert.True(dynStd < uniStd * 0.55, $"Expected dynamic std ({dynStd:F2}) << uniform std ({uniStd:F2})");
            Assert.True(dynRange < uniRange, $"Expected dynamic range ({dynRange}) < uniform range ({uniRange})");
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

                // Corrupt JSON should gracefully return a fresh snapshot instead of crashing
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

            // Import into a brand new service instance and verify persistence + reset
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
            var clock = new System.DateTime(2026, 12, 22, 12, 0, 0, System.DateTimeKind.Utc);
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
            var clock = new System.DateTime(2026, 12, 22, 12, 0, 0, System.DateTimeKind.Utc);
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

            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RollCallTests_" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tempDir);
            try
            {
                string missingPath = System.IO.Path.Combine(tempDir, "missing.txt");
                Assert.True(loader.TryLoadRoster(missingPath, out RosterFileData missingData, out string missingErr));
                Assert.False(missingData.FileExists);
                Assert.True(string.IsNullOrEmpty(missingErr));

                string lockedPath = System.IO.Path.Combine(tempDir, "locked.txt");
                using (var fs = new System.IO.FileStream(lockedPath, System.IO.FileMode.Create, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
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
                if (System.IO.Directory.Exists(tempDir))
                {
                    System.IO.Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void LegacyJsonCodec_AndJsonWeightStateStore_RoundTripValidateAndHandleErrors()
        {
            var clock = new System.DateTime(2026, 12, 22, 12, 0, 0, System.DateTimeKind.Utc);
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
                exported.Students.Add(null); // verify null guard in LegacyJsonCodec.Serialize
            }

            string legacyJson = JsonWeightStateStore.LegacyJsonCodec.Serialize(exported);
            Assert.True(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize(legacyJson, out DynamicWeightSnapshot roundTripped));
            Assert.Equal(exported.TotalDraws, roundTripped.TotalDraws);
            Assert.Equal(5, roundTripped.Students.Count);

            // Trailing tokens / unmatched braces must fail strict validation
            Assert.False(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize(legacyJson + " trailing", out _));
            Assert.False(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize("{\"TotalDraws\": 3", out _));
            Assert.False(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize("not-json", out _));

            var store = new JsonWeightStateStore();
            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RollCallWeightTests_" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tempDir);
            try
            {
                string corruptPath = System.IO.Path.Combine(tempDir, "weight_state.json");
                System.IO.File.WriteAllText(corruptPath, "{broken-json", System.Text.Encoding.UTF8);

                bool loadCorruptOk = store.TryLoad(corruptPath, out DynamicWeightSnapshot recovered, out bool corruptBackedUp, out string corruptErr);
                Assert.True(loadCorruptOk);
                Assert.True(corruptBackedUp);
                Assert.NotNull(recovered);
                Assert.Equal(0, recovered.TotalDraws);
                Assert.False(string.IsNullOrWhiteSpace(corruptErr));
                string[] backups = System.IO.Directory.GetFiles(tempDir, "weight_state.json.corrupt-*");
                Assert.Single(backups);

                string lockedPath = System.IO.Path.Combine(tempDir, "locked_state.json");
                using (var fs = new System.IO.FileStream(lockedPath, System.IO.FileMode.Create, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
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
                if (System.IO.Directory.Exists(tempDir))
                {
                    System.IO.Directory.Delete(tempDir, recursive: true);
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
