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
        public void ChenAntiRepeatExemptionWindow_NoLongerGrantsPoolPrivilegesAndStaysSymmetricWhenDisabled()
        {
            Assert.Equal(5, DynamicWeightEngine.ChenAntiRepeatExemptionWindow);

            var engine = new DynamicWeightEngine(sessionSalt: 777L);
            engine.ImportSnapshot(new DynamicWeightSnapshot
            {
                TotalDraws = 7,
                LastSelectedName = "陈文俊",
                RecentDraws = new List<string>
                {
                    "陈文俊",
                    "陈文俊",
                    "张三",
                    "李四",
                    "陈文俊",
                    "陈文俊",
                    "张三"
                },
                Students = new List<StudentDrawRecord>
                {
                    new StudentDrawRecord("陈文俊", 4, 0, 7, null),
                    new StudentDrawRecord("张三", 2, 0, 5, null),
                    new StudentDrawRecord("李四", 1, 0, 4, null)
                }
            });

            string[] candidates = { "陈文俊", "张三", "李四" };

            // Inside the post-hit window he is just an ordinary candidate, so the hard
            // anti-repeat rule zeroes him out exactly like it would for anyone else.
            CandidateProbability[] on = engine.ComputePoolProbabilities(candidates, timeSeed: 777L);
            var onByName = on.ToDictionary(p => p.Name, StringComparer.Ordinal);

            Assert.True(engine.IsChenEasterEggEnabled);
            Assert.Equal(0.0, onByName["陈文俊"].CooldownFactor, 12);
            Assert.Equal(0.0, onByName["陈文俊"].FinalProbability, 12);
            Assert.Equal(1.0, on.Sum(p => p.FinalProbability), 10);

            // Disabling the easter egg yields the very same numbers: no hidden privilege.
            engine.SetChenEasterEggEnabled(false);
            CandidateProbability[] off = engine.ComputePoolProbabilities(candidates, timeSeed: 777L);
            var offByName = off.ToDictionary(p => p.Name, StringComparer.Ordinal);
            Assert.False(engine.IsChenEasterEggEnabled);
            Assert.Equal(0.0, offByName["陈文俊"].CooldownFactor, 12);
            Assert.Equal(0.0, offByName["陈文俊"].FinalProbability, 12);

            // Even once his window has elapsed he uses the plain smooth cooldown curve,
            // i.e. he is no longer exempt from suppression: gap = 5 -> 1 - 0.70 * 0.82^4.
            engine.SetChenEasterEggEnabled(true);
            engine.ImportSnapshot(new DynamicWeightSnapshot
            {
                TotalDraws = 7,
                LastSelectedName = "张三",
                ChenState = new ChenEasterEggState { IsEnabled = true },
                Students = new List<StudentDrawRecord>
                {
                    new StudentDrawRecord("陈文俊", 1, 0, 2, null),
                    new StudentDrawRecord("张三", 1, 0, 7, null),
                    new StudentDrawRecord("李四", 1, 0, 4, null)
                }
            });

            CandidateProbability[] outsideWindow = engine.ComputePoolProbabilities(candidates, timeSeed: 777L);
            CandidateProbability chen = outsideWindow.Single(p => p.Name == "陈文俊");
            Assert.Equal(1.0 - 0.70 * Math.Pow(0.82, 4), chen.CooldownFactor, 6);
        }

        [Fact]
        public void ChenEasterEggToggle_DisabledSkipsStage1AndFreezesProbabilityState()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 20261224L);
            string[] roster = { "陈文俊", "张三", "李四" };
            var t0 = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);

            string hit = engine.SelectNext(roster, new SequenceRandom(0.01), t0);
            Assert.Equal("陈文俊", hit);
            Assert.Equal(0.02, engine.ExportSnapshot().ChenState.CurrentProbability, 6);

            engine.SetChenEasterEggEnabled(false);
            string pickedWhileOff = engine.SelectNext(roster, new SequenceRandom(0.01, 0.99), t0.AddMinutes(20));
            Assert.NotEqual("陈文俊", pickedWhileOff);

            DynamicWeightSnapshot snap = engine.ExportSnapshot();
            Assert.Equal(0, snap.ChenState.ConsecutiveMisses);
            Assert.Equal(0.02, snap.ChenState.CurrentProbability, 6);
            Assert.Equal(t0, snap.ChenState.LastHitUtc);

            // Re-enabling does not fast-forward the 5-draw sit-out window, so he still stays out.
            engine.SetChenEasterEggEnabled(true);
            string duringWindow = engine.SelectNext(roster, new SequenceRandom(0.0), t0.AddMinutes(25));
            Assert.NotEqual("陈文俊", duringWindow);
            Assert.Equal(0.02, engine.ExportSnapshot().ChenState.CurrentProbability, 6);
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