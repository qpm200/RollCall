using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace RollCallCore.Tests
{
    public class ChenEasterEggMergeTests
    {
        [Fact]
        public void UnifiedPool_RemovesStage1AndFiveDrawSitOut_NoSpecialPrivilegeWithZeroRoll()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 777L);
            string[] candidates = { "张三", "陈文俊", "李四" };
            var t0 = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);

            // Under the refactored unified engine there is NO Stage 1 stealing low random rolls:
            // a near-zero roll picks index 0 ("张三"), not "陈文俊".
            string first = engine.SelectNext(candidates, new SequenceRandom(0.001), t0);
            Assert.Equal("张三", first);

            // Conversely, when "陈文俊" hits and another student is drawn next, CWJ obeys normal
            // smooth cooldown (gap = 1 -> 1 - 0.70 * 0.82^0 = 0.30), NOT a special 5-draw zero-weight ban.
            engine.SelectNext(candidates, new SequenceRandom(0.50), t0.AddMinutes(1)); // picks "陈文俊"
            engine.SelectNext(candidates, new SequenceRandom(0.01), t0.AddMinutes(2)); // picks "张三"

            CandidateProbability[] probs = engine.ComputePoolProbabilities(candidates, timeSeed: 777L);
            CandidateProbability chen = probs.Single(p => p.Name == "陈文俊");
            Assert.Equal(1.0 - 0.70, chen.CooldownFactor, 6);
            Assert.True(chen.FinalProbability > 0.0);
            Assert.Equal(1.0, probs.Sum(p => p.FinalProbability), 10);
        }

        [Fact]
        public void ChenEasterEggToggle_OffMakesCwjMathematicallyIdenticalToOrdinaryStudent()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 20261224L);
            string[] roster = { "张三", "陈文俊", "李四" };
            engine.BeginLesson("2026-12-24-W01", drawTarget: 10);

            // Advance 8 misses inside the lesson and give CWJ short-term lead history
            engine.ImportSnapshot(new DynamicWeightSnapshot
            {
                Version = DynamicWeightSnapshot.CurrentVersion,
                TotalDraws = 15,
                LastSelectedName = "张三",
                RecentDraws = Enumerable.Repeat("陈文俊", 6).Concat(Enumerable.Repeat("李四", 9)).ToList(),
                ChenState = new ChenEasterEggState { IsEnabled = false },
                LessonState = new LessonState
                {
                    LessonId = "2026-12-24-W01",
                    TotalDrawCount = 8,
                    CwjHasBeenSelected = false,
                    CwjMissCount = 8,
                    LessonDrawTarget = 10,
                    IsActive = true
                },
                Students = new List<StudentDrawRecord>
                {
                    new StudentDrawRecord("张三", 5, 0, 15, null),
                    new StudentDrawRecord("陈文俊", 5, 0, 10, null),
                    new StudentDrawRecord("李四", 5, 0, 10, null)
                }
            });

            CandidateProbability[] off = engine.ComputePoolProbabilities(roster, timeSeed: 123L);
            CandidateProbability chenOff = off.Single(p => p.Name == "陈文俊");
            Assert.False(engine.IsChenEasterEggEnabled);
            Assert.Equal(1.0, chenOff.CwjCoverageMultiplier, 12);
            Assert.Equal(1.0, chenOff.CwjFairnessMultiplier, 12);
            Assert.Equal(1.0, off.Sum(p => p.FinalProbability), 10);
        }

        [Fact]
        public void ChenEasterEgg_ShortTermLeadSuppresses_BehindNotPenalized()
        {
            var cfg = new CwjDynamicWeightConfig
            {
                CwjFairnessWindow = 20,
                CwjFairnessBaseline = CwjFairnessBaseline.Mean,
                CwjAllowedLead = 0.5,
                CwjSuppressionStrength = 1.6,
                CwjSuppressionFloor = 0.08
            };
            var engine = new DynamicWeightEngine(sessionSalt: 888L, cfg);
            string[] roster = { "陈文俊", "张三", "李四", "王五" };

            // Case 1: CWJ is leading within recent window (6 draws out of 12 vs mean 3 -> D = +3)
            engine.ImportSnapshot(new DynamicWeightSnapshot
            {
                Version = DynamicWeightSnapshot.CurrentVersion,
                TotalDraws = 12,
                LastSelectedName = "张三",
                RecentDraws = new List<string>
                {
                    "张三", "陈文俊", "陈文俊", "陈文俊", "李四", "陈文俊",
                    "王五", "陈文俊", "李四", "陈文俊", "王五", "李四"
                },
                Students = new List<StudentDrawRecord>
                {
                    new StudentDrawRecord("陈文俊", 6, 0, 11, null),
                    new StudentDrawRecord("张三", 1, 0, 12, null),
                    new StudentDrawRecord("李四", 3, 0, 8, null),
                    new StudentDrawRecord("王五", 2, 0, 6, null)
                }
            });

            CandidateProbability[] leading = engine.ComputePoolProbabilities(roster, timeSeed: 888L);
            CandidateProbability chenLead = leading.Single(p => p.Name == "陈文俊");
            Assert.True(chenLead.CwjFairnessMultiplier < 0.15, $"Expected strong suppression when D=+3, got {chenLead.CwjFairnessMultiplier}");
            Assert.True(chenLead.CwjFairnessMultiplier >= cfg.CwjSuppressionFloor - 1e-12);

            // Case 2: CWJ is behind in recent window (0 draws out of 12) -> zero fairness penalty (F = 1.0)
            engine.ImportSnapshot(new DynamicWeightSnapshot
            {
                Version = DynamicWeightSnapshot.CurrentVersion,
                TotalDraws = 12,
                LastSelectedName = "张三",
                RecentDraws = Enumerable.Repeat("李四", 6).Concat(Enumerable.Repeat("王五", 6)).ToList(),
                Students = new List<StudentDrawRecord>
                {
                    new StudentDrawRecord("陈文俊", 0, 0, -1, null),
                    new StudentDrawRecord("张三", 4, 0, 12, null),
                    new StudentDrawRecord("李四", 4, 0, 10, null),
                    new StudentDrawRecord("王五", 4, 0, 9, null)
                }
            });

            CandidateProbability[] behind = engine.ComputePoolProbabilities(roster, timeSeed: 888L);
            CandidateProbability chenBehind = behind.Single(p => p.Name == "陈文俊");
            Assert.Equal(1.0, chenBehind.CwjFairnessMultiplier, 12);
        }

        [Fact]
        public void ChenEasterEgg_LessonCoverageCompensatesBeforeHit_ResetsToOneOnHit_AndResetsOnNewLesson()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 999L);
            string[] roster = Enumerable.Range(1, 9).Select(i => "学生" + i).Concat(new[] { "陈文俊" }).ToArray();
            var t0 = new DateTime(2026, 12, 24, 1, 0, 0, DateTimeKind.Utc);

            Assert.True(engine.BeginLesson("2026-12-24-W01", drawTarget: 10));
            // Idempotent re-begin with same LessonId must preserve state
            Assert.False(engine.BeginLesson("2026-12-24-W01"));

            CandidateProbability startProb = engine.ComputePoolProbabilities(roster, 999L).Single(p => p.Name == "陈文俊");
            Assert.Equal(1.0, startProb.CwjCoverageMultiplier, 6);

            // Miss CWJ 7 times in the lesson -> progress 0.7 -> coverage boost significantly > 1.0
            for (int i = 0; i < 7; i++)
            {
                engine.SelectNext(roster, new SequenceRandom(0.01), t0.AddMinutes(i + 1));
            }

            LessonState midLesson = engine.GetLessonStateSnapshot();
            Assert.False(midLesson.CwjHasBeenSelected);
            Assert.Equal(7, midLesson.TotalDrawCount);
            Assert.Equal(7, midLesson.CwjMissCount);

            CandidateProbability lateProb = engine.ComputePoolProbabilities(roster, 999L).Single(p => p.Name == "陈文俊");
            Assert.True(lateProb.CwjCoverageMultiplier > 15.0);

            // Select CWJ once -> coverage compensation immediately returns to 1.0 for rest of lesson
            string hit = engine.SelectNext(roster, new SequenceRandom(0.99), t0.AddMinutes(8));
            Assert.Equal("陈文俊", hit);
            Assert.True(engine.GetLessonStateSnapshot().CwjHasBeenSelected);
            Assert.Equal(0, engine.GetLessonStateSnapshot().CwjMissCount);

            CandidateProbability postHit = engine.ComputePoolProbabilities(roster, 999L).Single(p => p.Name == "陈文俊");
            Assert.Equal(1.0, postHit.CwjCoverageMultiplier, 12);

            // Switching to a new LessonId resets coverage flags and learns from the completed 8-draw lesson
            double learnedBefore = engine.LearnedLessonDrawTarget;
            Assert.True(engine.BeginLesson("2026-12-24-W02"));
            LessonState nextLesson = engine.GetLessonStateSnapshot();
            Assert.False(nextLesson.CwjHasBeenSelected);
            Assert.Equal(0, nextLesson.TotalDrawCount);
            Assert.Equal(0, nextLesson.CwjMissCount);
            Assert.Equal(1, engine.CompletedLessonCount);
            Assert.True(engine.LearnedLessonDrawTarget < learnedBefore);
        }

        [Fact]
        public void SnapshotV2AndLegacyV1Migration_PersistAcrossBothCodecsWithoutDoubleCounting()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "RollCallChenMigrationTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var store = new JsonWeightStateStore();
                string v2Path = Path.Combine(tempDir, "weights_v2.json");

                var engine = new DynamicWeightEngine(sessionSalt: 42L);
                engine.BeginLesson("2026-12-24-W03");
                string[] roster = { "张三", "李四", "陈文俊" };
                engine.SelectNext(roster, new SequenceRandom(0.01), new DateTime(2026, 12, 24, 3, 0, 0, DateTimeKind.Utc));
                engine.EndLesson("2026-12-24-W03");
                engine.BeginLesson("2026-12-24-W04");
                engine.SelectNext(roster, new SequenceRandom(0.01), new DateTime(2026, 12, 24, 4, 0, 0, DateTimeKind.Utc));

                DynamicWeightSnapshot exported = engine.ExportSnapshot();
                Assert.Equal(DynamicWeightSnapshot.CurrentVersion, exported.Version);
                Assert.Equal(2, exported.TotalDraws);
                Assert.Equal(1, exported.CompletedLessonCount);
                Assert.True(exported.LessonState.IsActive);
                Assert.Equal("2026-12-24-W04", exported.LessonState.LessonId);

                // Round-trip via System.Text.Json
                store.Save(v2Path, exported);
                DynamicWeightSnapshot loaded = store.Load(v2Path);
                Assert.Equal(2, loaded.TotalDraws);
                Assert.Equal(exported.LearnedLessonDrawTarget, loaded.LearnedLessonDrawTarget, 6);
                Assert.Equal(1, loaded.CompletedLessonCount);
                Assert.Equal("2026-12-24-W04", loaded.LessonState.LessonId);
                Assert.True(loaded.LessonState.IsActive);

                // Round-trip via LegacyJsonCodec (net40 path)
                string legacyText = JsonWeightStateStore.LegacyJsonCodec.Serialize(exported);
                Assert.True(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize(legacyText, out DynamicWeightSnapshot legacyLoaded));
                Assert.Equal(exported.TotalDraws, legacyLoaded.TotalDraws);
                Assert.Equal(exported.LessonState.LessonId, legacyLoaded.LessonState.LessonId);
                Assert.Equal(exported.LearnedLessonDrawTarget, legacyLoaded.LearnedLessonDrawTarget, 6);
                Assert.Equal(exported.CompletedLessonCount, legacyLoaded.CompletedLessonCount);

                // Migrate legacy v1 snapshot (with deprecated CurrentProbability / ConsecutiveMisses / LastHitUtc)
                string v1Json =
                    "{\n" +
                    "  \"Version\": 1,\n" +
                    "  \"TotalDraws\": 12,\n" +
                    "  \"LastSelectedName\": \"陈文俊\",\n" +
                    "  \"RecentDraws\": [\"陈文俊\", \"张三\", \"李四\"],\n" +
                    "  \"ChenState\": { \"IsEnabled\": false, \"CurrentProbability\": 0.10, \"ConsecutiveMisses\": 4, \"LastHitUtc\": \"2026-12-22T09:00:00Z\" },\n" +
                    "  \"Students\": [\n" +
                    "    { \"Name\": \"陈文俊\", \"DrawCount\": 5, \"EffectiveCountOffset\": 0, \"LastDrawRound\": 12, \"LastDrawUtc\": null },\n" +
                    "    { \"Name\": \"张三\", \"DrawCount\": 4, \"EffectiveCountOffset\": 0, \"LastDrawRound\": 11, \"LastDrawUtc\": null },\n" +
                    "    { \"Name\": \"李四\", \"DrawCount\": 3, \"EffectiveCountOffset\": 0, \"LastDrawRound\": 10, \"LastDrawUtc\": null }\n" +
                    "  ]\n" +
                    "}";

                string v1Path = Path.Combine(tempDir, "legacy_v1.json");
                File.WriteAllText(v1Path, v1Json);
                DynamicWeightSnapshot v1Stj = store.Load(v1Path);
                Assert.True(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize(v1Json, out DynamicWeightSnapshot v1Legacy));

                foreach (DynamicWeightSnapshot migratedSnap in new[] { v1Stj, v1Legacy })
                {
                    var migratedEngine = new DynamicWeightEngine(sessionSalt: 55L);
                    migratedEngine.ImportSnapshot(migratedSnap);
                    DynamicWeightSnapshot after = migratedEngine.ExportSnapshot();

                    Assert.Equal(12, after.TotalDraws);
                    Assert.Equal(5, after.Students.Single(s => s.Name == "陈文俊").DrawCount);
                    Assert.False(migratedEngine.IsChenEasterEggEnabled);
                    Assert.False(migratedEngine.IsLessonActive);
                    Assert.Equal(0, after.LessonState.TotalDrawCount);
                    Assert.Equal(CwjDynamicWeightConfig.Default.DefaultLessonDrawTarget, after.LearnedLessonDrawTarget, 6);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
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