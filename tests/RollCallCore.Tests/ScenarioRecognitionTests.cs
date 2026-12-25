using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RollCallCore;
using Xunit;

namespace RollCallCore.Tests
{
    public class ScenarioRecognitionTests
    {
        private static List<string> CreateClassRoster(int count, bool includeCwj = true)
        {
            var list = new List<string>(count);
            if (includeCwj && count > 0)
            {
                list.Add(DynamicWeightEngine.PriorityStudentName);
            }

            int idx = 1;
            while (list.Count < count)
            {
                list.Add("学生" + idx.ToString("D2"));
                idx++;
            }

            return list;
        }

        [Fact]
        public void NormalClass_FullRosterNormalCadence_PreservesExactBaselineConstants()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 42L);
            List<string> roster = CreateClassRoster(38);
            engine.UpdateRosterContext(roster.Count, roster.Count);

            var rng = new Random(1001);
            DateTime t = new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 6; i++)
            {
                engine.SelectNext(roster, rng, t);
                t = t.AddSeconds(75);
            }

            ScenarioStrategyModulation mod = engine.EvaluateCurrentScenario(roster.Count, roster.Count, t);
            Assert.Equal(DrawScenario.NormalClass, engine.CurrentScenario);
            Assert.Equal(DrawScenario.NormalClass, mod.DominantScenario);
            Assert.Equal(DynamicWeightEngine.BalanceStrengthBeta, mod.EffectiveBalanceBeta, 10);
            Assert.Equal(DynamicWeightEngine.PerturbationRatio, mod.EffectivePerturbationRatio, 10);
            Assert.Equal(0.0, mod.LocalSubsetPenaltyStrength, 10);
            Assert.Equal(1.0, mod.BurstRepeatPenaltyFactor, 10);
            Assert.Equal(1.0, mod.CwjCoverageScale, 10);
        }

        [Fact]
        public void NormalClass_ZeroDeltaSyntheticLoop_DoesNotTriggerRapidBurst()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 77L);
            List<string> roster = CreateClassRoster(38);
            engine.UpdateRosterContext(roster.Count, roster.Count);

            var rng = new Random(2026);
            DateTime fixedTime = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 30; i++)
            {
                engine.SelectNext(roster, rng, fixedTime);
            }

            Assert.Equal(DrawScenario.NormalClass, engine.CurrentScenario);
            ScenarioLearningState state = engine.GetScenarioLearningStateSnapshot();
            Assert.Equal(0, state.BurstObservations);
        }

        [Fact]
        public void SmallPoolSubset_NaturallySmallFullClass_StaysNormalClass()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 88L);
            List<string> smallClass = CreateClassRoster(6, includeCwj: false);
            engine.UpdateRosterContext(smallClass.Count, smallClass.Count);

            var rng = new Random(3003);
            DateTime t = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 8; i++)
            {
                engine.SelectNext(smallClass, rng, t);
                t = t.AddMinutes(2);
            }

            Assert.Equal(DrawScenario.NormalClass, engine.CurrentScenario);
            ScenarioStrategyModulation mod = engine.EvaluateCurrentScenario(smallClass.Count, smallClass.Count, t);
            Assert.Equal(0.0, mod.SmallPoolConfidence, 10);
            Assert.Equal(0.0, mod.LocalSubsetPenaltyStrength, 10);
        }

        [Fact]
        public void SmallPoolSubset_ExcludeAllThenPickFive_ActivatesNoReplacementAndTruthfullyRecordsGlobalStats()
        {
            List<string> fullRoster = CreateClassRoster(38);
            List<string> subset = fullRoster.Take(5).ToList(); // Includes 陈文俊 + 4 peers

            double totalUniqueAcrossTrials = 0.0;
            const int trials = 40;

            for (int trial = 0; trial < trials; trial++)
            {
                var engine = new DynamicWeightEngine(sessionSalt: 500L + trial);
                // Seed a huge historical count on subset[1] so baseline global balance would strongly avoid it
                var preSnap = new DynamicWeightSnapshot
                {
                    Version = DynamicWeightSnapshot.CurrentVersion,
                    TotalDraws = 30,
                    Students = new List<StudentDrawRecord>
                    {
                        new StudentDrawRecord(subset[1], drawCount: 30, lastDrawRound: 1)
                    }
                };
                engine.ImportSnapshot(preSnap);
                engine.BeginLesson("lesson-small-pool", drawTarget: 6);
                engine.NotifyRosterSelectionEdit(subset.Count, fullRoster.Count, usedExcludeAll: true);

                Assert.Equal(DrawScenario.SmallPoolSubset, engine.CurrentScenario);

                DateTime t = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
                ScenarioStrategyModulation mod = engine.EvaluateCurrentScenario(subset.Count, fullRoster.Count, t);
                Assert.Equal(DrawScenario.SmallPoolSubset, mod.DominantScenario);
                Assert.True(mod.EffectiveBalanceBeta < 0.15, $"Expected weakened global beta, got {mod.EffectiveBalanceBeta}");
                Assert.True(mod.LocalSubsetPenaltyStrength > 3.0, $"Expected strong local subset penalty, got {mod.LocalSubsetPenaltyStrength}");
                Assert.True(mod.CwjCoverageScale < 0.25, $"Expected attenuated CWJ coverage scale, got {mod.CwjCoverageScale}");

                var rng = new Random(4000 + trial);
                var picked = new HashSet<string>(StringComparer.Ordinal);
                for (int d = 0; d < subset.Count; d++)
                {
                    string winner = engine.SelectNext(subset, rng, t);
                    Assert.Contains(winner, subset);
                    picked.Add(winner);
                    t = t.AddSeconds(35);
                }

                totalUniqueAcrossTrials += picked.Count;

                // Truthful global accounting: 30 pre-existing + 5 subset draws = 35
                Assert.Equal(35, engine.TotalDraws);
                RosterEntry[] rosterEntries = fullRoster.Select(n => new RosterEntry(n, !subset.Contains(n))).ToArray();
                LeaderboardItem[] board = engine.GetLeaderboard(rosterEntries);
                int sumCounts = board.Sum(item => item.DrawCount);
                Assert.Equal(35, sumCounts);

                // Restoring the whole roster immediately leaves SmallPoolSubset
                engine.NotifyRosterSelectionEdit(fullRoster.Count, fullRoster.Count, usedExcludeAll: false);
                Assert.Equal(DrawScenario.NormalClass, engine.CurrentScenario);
            }

            double avgUniqueInFiveDraws = totalUniqueAcrossTrials / trials;
            Assert.True(
                avgUniqueInFiveDraws >= 4.60,
                $"SmallPoolSubset approximate no-replacement should cover >= 4.60/5 unique students on average, got {avgUniqueInFiveDraws:F2}");
        }

        [Fact]
        public void RapidBurst_ShortIntervalDrawsActivateSuppressRepeatsAndResetAfterCalmPause()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 901L);
            List<string> roster = CreateClassRoster(20);
            engine.UpdateRosterContext(roster.Count, roster.Count);

            var rng = new Random(5555);
            DateTime t = new DateTime(2026, 12, 25, 11, 0, 0, DateTimeKind.Utc);

            var burstPicked = new List<string>();
            for (int i = 0; i < 8; i++)
            {
                burstPicked.Add(engine.SelectNext(roster, rng, t));
                t = t.AddSeconds(4);
            }

            Assert.Equal(DrawScenario.RapidBurst, engine.CurrentScenario);
            ScenarioStrategyModulation burstMod = engine.EvaluateCurrentScenario(roster.Count, roster.Count, t);
            Assert.Equal(DrawScenario.RapidBurst, burstMod.DominantScenario);
            Assert.True(burstMod.BurstConfidence >= 0.70, $"Expected high burst confidence, got {burstMod.BurstConfidence}");
            Assert.True(burstMod.BurstRepeatPenaltyFactor < 0.35, $"Expected strong burst repeat suppression, got {burstMod.BurstRepeatPenaltyFactor}");
            Assert.True(burstMod.CwjCoverageScale < 0.60, $"Expected attenuated CWJ coverage scale in burst, got {burstMod.CwjCoverageScale}");

            // With burst suppression active over 20 students, 8 rapid draws should have high diversity
            Assert.True(burstPicked.Distinct(StringComparer.Ordinal).Count() >= 6);

            // Calm pause (> 45s) cleanly returns to NormalClass
            DateTime afterPause = t.AddSeconds(75);
            ScenarioStrategyModulation calmMod = engine.EvaluateCurrentScenario(roster.Count, roster.Count, afterPause);
            Assert.Equal(DrawScenario.NormalClass, calmMod.DominantScenario);
            Assert.Equal(0.0, calmMod.BurstConfidence, 10);
            Assert.Equal(1.0, calmMod.BurstRepeatPenaltyFactor, 10);
        }

        [Fact]
        public void OnlineLearning_AdaptsPrototypesAndPersistsAcrossJsonStoreAndLegacyCodec()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 1234L);
            List<string> fullRoster = CreateClassRoster(38);
            List<string> subset = fullRoster.Take(6).ToList();
            var rng = new Random(6060);
            DateTime t = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

            // 1. Train NormalClass with slower 180s cadence
            engine.UpdateRosterContext(fullRoster.Count, fullRoster.Count);
            for (int i = 0; i < 6; i++)
            {
                engine.SelectNext(fullRoster, rng, t);
                t = t.AddSeconds(180);
            }

            // 2. Train RapidBurst with fast 4s cadence
            t = t.AddMinutes(5);
            for (int i = 0; i < 8; i++)
            {
                engine.SelectNext(fullRoster, rng, t);
                t = t.AddSeconds(4);
            }

            // 3. Train SmallPoolSubset with 6-person group
            t = t.AddMinutes(5);
            engine.NotifyRosterSelectionEdit(subset.Count, fullRoster.Count, usedExcludeAll: true);
            for (int i = 0; i < 5; i++)
            {
                engine.SelectNext(subset, rng, t);
                t = t.AddSeconds(40);
            }

            ScenarioLearningState learned = engine.GetScenarioLearningStateSnapshot();
            Assert.True(learned.NormalObservations >= 5);
            Assert.True(learned.BurstObservations >= 5);
            Assert.True(learned.SmallPoolObservations >= 4);
            Assert.True(learned.LearnedNormalIntervalSec > ScenarioLearningState.DefaultNormalIntervalSec);
            Assert.True(learned.LearnedBurstIntervalSec < ScenarioLearningState.DefaultBurstIntervalSec);
            Assert.True(learned.LearnedSmallPoolMaxCount < ScenarioLearningState.DefaultSmallPoolMaxCount);

            // Round-trip through JsonWeightStateStore (System.Text.Json on net6/net10)
            string tempFile = Path.Combine(Path.GetTempPath(), "rollcall-scenario-v3-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new JsonWeightStateStore();
                DynamicWeightSnapshot exported = engine.ExportSnapshot();
                Assert.Equal(DynamicWeightSnapshot.CurrentVersion, exported.Version);
                store.Save(tempFile, exported);

                DynamicWeightSnapshot loaded = store.Load(tempFile);
                Assert.Equal(DynamicWeightSnapshot.CurrentVersion, loaded.Version);
                Assert.NotNull(loaded.ScenarioState);
                Assert.Equal(learned.NormalObservations, loaded.ScenarioState.NormalObservations);
                Assert.Equal(learned.BurstObservations, loaded.ScenarioState.BurstObservations);
                Assert.Equal(learned.SmallPoolObservations, loaded.ScenarioState.SmallPoolObservations);
                Assert.Equal(learned.LearnedNormalIntervalSec, loaded.ScenarioState.LearnedNormalIntervalSec, 6);
                Assert.Equal(learned.LearnedBurstIntervalSec, loaded.ScenarioState.LearnedBurstIntervalSec, 6);
                Assert.Equal(learned.LearnedSmallPoolMaxCount, loaded.ScenarioState.LearnedSmallPoolMaxCount, 6);

                var restoredEngine = new DynamicWeightEngine(sessionSalt: 9999L);
                restoredEngine.ImportSnapshot(loaded);
                ScenarioLearningState restoredState = restoredEngine.GetScenarioLearningStateSnapshot();
                Assert.Equal(learned.BurstObservations, restoredState.BurstObservations);
                Assert.Equal(learned.LearnedBurstIntervalSec, restoredState.LearnedBurstIntervalSec, 6);

                // Round-trip via LegacyJsonCodec (net40 path)
                string legacyJson = JsonWeightStateStore.LegacyJsonCodec.Serialize(exported);
                Assert.True(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize(legacyJson, out DynamicWeightSnapshot legacyLoaded));
                Assert.Equal(DynamicWeightSnapshot.CurrentVersion, legacyLoaded.Version);
                Assert.NotNull(legacyLoaded.ScenarioState);
                Assert.Equal(learned.NormalObservations, legacyLoaded.ScenarioState.NormalObservations);
                Assert.Equal(learned.BurstObservations, legacyLoaded.ScenarioState.BurstObservations);
                Assert.Equal(learned.SmallPoolObservations, legacyLoaded.ScenarioState.SmallPoolObservations);
                Assert.Equal(learned.LearnedNormalIntervalSec, legacyLoaded.ScenarioState.LearnedNormalIntervalSec, 6);
                Assert.Equal(learned.LearnedBurstIntervalSec, legacyLoaded.ScenarioState.LearnedBurstIntervalSec, 6);
                Assert.Equal(learned.LearnedSmallPoolMaxCount, legacyLoaded.ScenarioState.LearnedSmallPoolMaxCount, 6);
                Assert.Equal(learned.LearnedSmallPoolMaxRatio, legacyLoaded.ScenarioState.LearnedSmallPoolMaxRatio, 6);
                Assert.Equal(learned.CurrentScenario, legacyLoaded.ScenarioState.CurrentScenario);
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
        }

        [Fact]
        public void Migration_LegacyV1AndV2Snapshots_LoadCleanlyWithDefaultScenarioState()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), "rollcall-v2-mig-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                const string legacyV2Json = @"{
  ""Version"": 2,
  ""TotalDraws"": 14,
  ""LastSelectedName"": ""学生02"",
  ""RecentDraws"": [""学生02"", ""学生01""],
  ""ChenState"": { ""IsEnabled"": true },
  ""LessonState"": {
    ""LessonId"": ""2026-12-25#1"",
    ""TotalDrawCount"": 4,
    ""CwjHasBeenSelected"": false,
    ""CwjMissCount"": 4,
    ""LessonDrawTarget"": 10,
    ""IsActive"": true
  },
  ""LearnedLessonDrawTarget"": 9.5,
  ""CompletedLessonCount"": 3,
  ""Students"": [
    { ""Name"": ""学生01"", ""DrawCount"": 7, ""EffectiveCountOffset"": 0, ""LastDrawRound"": 13, ""LastDrawUtc"": ""2026-12-25T08:00:00Z"" },
    { ""Name"": ""学生02"", ""DrawCount"": 7, ""EffectiveCountOffset"": 0, ""LastDrawRound"": 14, ""LastDrawUtc"": ""2026-12-25T08:01:00Z"" }
  ]
}";
                File.WriteAllText(tempFile, legacyV2Json);

                var store = new JsonWeightStateStore();
                bool ok = store.TryLoad(tempFile, out DynamicWeightSnapshot loaded, out bool corruptBackedUp, out string errorMessage);
                Assert.True(ok);
                Assert.False(corruptBackedUp);
                Assert.Null(errorMessage);
                Assert.Equal(2, loaded.Version);
                Assert.Equal(14, loaded.TotalDraws);
                Assert.NotNull(loaded.ScenarioState);

                Assert.True(JsonWeightStateStore.LegacyJsonCodec.TryDeserialize(legacyV2Json, out DynamicWeightSnapshot legacyLoaded));
                Assert.Equal(2, legacyLoaded.Version);
                Assert.Equal(14, legacyLoaded.TotalDraws);
                Assert.NotNull(legacyLoaded.ScenarioState);

                foreach (DynamicWeightSnapshot snap in new[] { loaded, legacyLoaded })
                {
                    var engine = new DynamicWeightEngine(sessionSalt: 55L);
                    engine.ImportSnapshot(snap);
                    Assert.Equal(14, engine.TotalDraws);
                    Assert.Equal("2026-12-25#1", engine.CurrentLessonId);
                    Assert.Equal(9.5, engine.LearnedLessonDrawTarget, 6);
                    Assert.Equal(DrawScenario.NormalClass, engine.CurrentScenario);
                    Assert.Equal(ScenarioLearningState.DefaultBurstIntervalSec, engine.GetScenarioLearningStateSnapshot().LearnedBurstIntervalSec, 6);
                }
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
        }

        [Fact]
        public void ResetWeightState_PreservesLearnedPrototypes_WhileResetScenarioLearningClearsThem()
        {
            DateTime clock = new DateTime(2026, 12, 25, 13, 0, 0, DateTimeKind.Utc);
            using var service = new MemoryRollCallService(new Random(7070), () => clock);

            List<string> roster = CreateClassRoster(30);
            service.LoadNames(roster);

            // Trigger several rapid burst draws via StartRolling/StopRolling
            for (int i = 0; i < 6; i++)
            {
                service.StartRolling();
                service.StopRolling();
                clock = clock.AddSeconds(4);
            }

            Assert.Equal(6, service.TotalDrawCount);
            Assert.Equal(DrawScenario.RapidBurst, service.CurrentScenario);

            DynamicWeightSnapshot beforeReset = service.ExportWeightState();
            Assert.True(beforeReset.ScenarioState.BurstObservations >= 3);
            double learnedBurstBefore = beforeReset.ScenarioState.LearnedBurstIntervalSec;
            Assert.True(learnedBurstBefore < ScenarioLearningState.DefaultBurstIntervalSec);

            // Clearing Leaderboard records preserves learned prototypes but resets transient burst cadence
            service.ResetWeightState();
            Assert.Equal(0, service.TotalDrawCount);
            Assert.Equal(DrawScenario.NormalClass, service.CurrentScenario);

            DynamicWeightSnapshot afterLeaderboardReset = service.ExportWeightState();
            Assert.Equal(beforeReset.ScenarioState.BurstObservations, afterLeaderboardReset.ScenarioState.BurstObservations);
            Assert.Equal(learnedBurstBefore, afterLeaderboardReset.ScenarioState.LearnedBurstIntervalSec, 6);
            Assert.Equal(0, afterLeaderboardReset.ScenarioState.BurstStreakCount);
            Assert.Null(afterLeaderboardReset.ScenarioState.LastDrawUtc);

            // Explicit ResetScenarioLearning clears learned prototypes back to defaults
            service.ResetScenarioLearning();
            DynamicWeightSnapshot afterLearningReset = service.ExportWeightState();
            Assert.Equal(0, afterLearningReset.ScenarioState.BurstObservations);
            Assert.Equal(ScenarioLearningState.DefaultBurstIntervalSec, afterLearningReset.ScenarioState.LearnedBurstIntervalSec, 6);
        }
    }
}
