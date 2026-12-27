using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using Xunit;

namespace RollCallCore.Tests
{
    public class MemoryRollCallServiceTests
    {
        [Fact]
        public void LoadNames_DoesNotRaiseNameChanged()
        {
            using (var service = new MemoryRollCallService(new Random(1)))
            {
                int eventCount = 0;
                service.NameChanged += _ => Interlocked.Increment(ref eventCount);

                service.LoadNames(new[] { "张三", "李四", "王五" });

                Assert.Equal(3, service.NameCount);
                Assert.Equal(0, Volatile.Read(ref eventCount));
                Assert.Equal(string.Empty, service.CurrentName);
            }
        }

        [Fact]
        public void LoadNames_ExcludesSunXiaochuan()
        {
            using (var service = new MemoryRollCallService(new Random(7)))
            {
                var emitted = new ConcurrentQueue<string>();
                service.NameChanged += name => emitted.Enqueue(name);

                service.LoadNames(new[] { "张三", "孙笑川", "李四" });
                Assert.Equal(2, service.NameCount);

                for (int i = 0; i < 50; i++)
                {
                    service.StartRolling();
                    service.StopRolling();
                    Assert.NotEqual("孙笑川", service.CurrentName);
                }

                Assert.DoesNotContain("孙笑川", emitted);
            }
        }

        [Fact]
        public void IsBuiltInExcludedName_MatchesExactOrTrimmedOnly()
        {
            Assert.True(MemoryRollCallService.IsBuiltInExcludedName("孙笑川"));
            Assert.True(MemoryRollCallService.IsBuiltInExcludedName("  孙笑川\t "));
            Assert.False(MemoryRollCallService.IsBuiltInExcludedName("张三"));
            Assert.False(MemoryRollCallService.IsBuiltInExcludedName(""));
            Assert.False(MemoryRollCallService.IsBuiltInExcludedName(null));
        }

        [Fact]
        public void LoadNames_AddsLuoYuhaoWhenZengPeiyangPresent_WithoutDuplicate()
        {
            using (var service = new MemoryRollCallService(new Random(11)))
            {
                service.LoadNames(new[] { "曾沛洋" });
                Assert.Equal(2, service.NameCount);

                service.StartRolling();
                service.StopRolling();
                string first = service.CurrentName;

                service.StartRolling();
                service.StopRolling();
                string second = service.CurrentName;

                Assert.Contains("曾沛洋", new[] { first, second });
                Assert.Contains("罗宇豪", new[] { first, second });

                service.LoadNames(new[] { "曾沛洋", "罗宇豪" });
                Assert.Equal(2, service.NameCount);
            }
        }

        [Fact]
        public void StartRolling_WithEmptyList_RemainsNotRolling()
        {
            using (var service = new MemoryRollCallService())
            {
                service.LoadNames(Array.Empty<string>());

                service.StartRolling();

                Assert.False(service.IsRolling);
            }
        }

        [Fact]
        public void StartAndStopRolling_RaisesNameChangedAndPreventsConsecutiveDuplicates()
        {
            using (var service = new MemoryRollCallService(new Random(23)))
            {
                int eventCount = 0;
                service.NameChanged += _ => Interlocked.Increment(ref eventCount);
                service.LoadNames(new[] { "张三", "李四", "王五" });

                string previous = null;
                for (int i = 0; i < 25; i++)
                {
                    service.StartRolling();
                    Assert.True(service.IsRolling);

                    service.StopRolling();
                    Assert.False(service.IsRolling);

                    string current = service.CurrentName;
                    Assert.False(string.IsNullOrEmpty(current));
                    if (previous != null)
                    {
                        Assert.NotEqual(previous, current);
                    }
                    previous = current;
                }

                Assert.True(Volatile.Read(ref eventCount) >= 25);
            }
        }

        [Fact]
        public void StopRolling_WithChenWenjunAndHighRandomDouble_SelectsChenWenjunWithoutStage1Override()
        {
            var lowRollRandom = new FixedDoubleRandom(0.01, 0);
            using (var service = new MemoryRollCallService(lowRollRandom))
            {
                service.LoadNames(new[] { "张三", "李四", "陈文俊" });
                service.StartRolling();
                service.StopRolling();

                // Unified pool does not hijack low random rolls via Stage 1.
                Assert.Equal("张三", service.CurrentName);
            }

            var highRollRandom = new FixedDoubleRandom(0.99, 0);
            using (var service = new MemoryRollCallService(highRollRandom))
            {
                string lastEventName = null;
                service.NameChanged += name => lastEventName = name;
                service.LoadNames(new[] { "张三", "李四", "陈文俊" });

                service.StartRolling();
                service.StopRolling();

                Assert.Equal("陈文俊", service.CurrentName);
                Assert.Equal("陈文俊", lastEventName);
            }
        }

        [Fact]
        public void StopRolling_WithChenWenjun_StaysLowProfileNearUniformShareAcrossLessons()
        {
            string[] names = Enumerable.Range(1, 19)
                .Select(i => "学生" + i)
                .Concat(new[] { "陈文俊" })
                .ToArray();

            using (var service = new MemoryRollCallService(new Random(42)))
            {
                service.LoadNames(names);

                const int lessons = 100;
                const int drawsPerLesson = 10;
                int chenHits = 0;
                for (int lesson = 0; lesson < lessons; lesson++)
                {
                    service.BeginLesson("L-" + lesson, drawsPerLesson);
                    for (int i = 0; i < drawsPerLesson; i++)
                    {
                        service.StartRolling();
                        service.StopRolling();
                        if (service.CurrentName == "陈文俊")
                        {
                            chenHits++;
                        }
                    }

                    service.EndLesson("L-" + lesson);
                }

                // Uniform share in a 20-name roster is 1/20 = 5%. In low-profile mode CWJ stays
                // modestly close to uniform (< 1.5x, i.e. 3.5%-8.5%) while lifting per-lesson coverage.
                double rate = (double)chenHits / (lessons * drawsPerLesson);
                Assert.InRange(rate, 0.035, 0.09);
            }
        }

        [Fact]
        public void StopRolling_StopsTimerAndPreventsStaleCallbacks()
        {
            using (var service = new MemoryRollCallService(new Random(99)))
            using (var firstTick = new ManualResetEventSlim(false))
            {
                int eventCount = 0;
                service.NameChanged += _ =>
                {
                    Interlocked.Increment(ref eventCount);
                    firstTick.Set();
                };
                service.LoadNames(new[] { "张三", "李四", "王五" });

                service.StartRolling();
                Assert.True(firstTick.Wait(TimeSpan.FromSeconds(10)), "Expected at least one rolling tick.");

                service.StopRolling();
                // Allow any in-flight ThreadPool callback that already left the lock to finish.
                Thread.Sleep(100);
                int countAfterStop = Volatile.Read(ref eventCount);

                Thread.Sleep(180);
                int countAfterWait = Volatile.Read(ref eventCount);

                Assert.Equal(countAfterStop, countAfterWait);
            }
        }

        [Fact]
        public void StartAndStopRolling_RapidCycles_RemainsConsistentAndStopsCleanly()
        {
            string[] names = { "张三", "李四", "王五", "赵六", "钱七" };
            using (var service = new MemoryRollCallService(new Random(123)))
            {
                int eventCount = 0;
                var emitted = new ConcurrentQueue<string>();
                service.NameChanged += name =>
                {
                    Interlocked.Increment(ref eventCount);
                    emitted.Enqueue(name);
                };
                service.LoadNames(names);

                for (int i = 0; i < 50; i++)
                {
                    service.StartRolling();
                    if (i % 5 == 0)
                    {
                        Thread.Sleep(5);
                    }
                    else if (i % 2 == 0)
                    {
                        Thread.Yield();
                    }

                    service.StopRolling();
                    Assert.False(service.IsRolling);
                    Assert.Contains(service.CurrentName, names);
                }

                // Allow any in-flight callback that already left the lock to finish.
                Thread.Sleep(100);
                int countAfterStop = Volatile.Read(ref eventCount);

                Thread.Sleep(120);
                int countAfterWait = Volatile.Read(ref eventCount);

                Assert.False(service.IsRolling);
                Assert.True(countAfterStop >= 50);
                Assert.Equal(countAfterStop, countAfterWait);
                Assert.All(emitted, name => Assert.Contains(name, names));
            }
        }

        [Fact]
        public void LoadNames_EmptyListWhileRolling_StopsRollingCleanly()
        {
            using (var service = new MemoryRollCallService(new Random(31)))
            {
                service.LoadNames(new[] { "张三", "李四" });
                service.StartRolling();
                Assert.True(service.IsRolling);

                service.LoadNames(Array.Empty<string>());

                Assert.False(service.IsRolling);
                Assert.Equal(0, service.NameCount);
            }
        }

        [Fact]
        public void Dispose_IsIdempotentAndPreventsSubsequentRolling()
        {
            var service = new MemoryRollCallService(new Random(5));
            service.LoadNames(new[] { "张三", "李四" });

            service.Dispose();
            service.Dispose();

            service.StartRolling();
            Assert.False(service.IsRolling);
        }

        [Fact]
        public void LoadRoster_ExcludesCrossedOutEntriesFromDrawing_AndExposesFullRosterSnapshot()
        {
            using (var service = new MemoryRollCallService(new Random(17)))
            {
                var emitted = new ConcurrentQueue<string>();
                service.NameChanged += name => emitted.Enqueue(name);

                service.LoadRoster(new[]
                {
                    new RosterEntry("苏玉婷", false),
                    new RosterEntry("陈思枚", true),
                    new RosterEntry("黄馨莹", false)
                });

                Assert.Equal(3, service.TotalRosterCount);
                Assert.Equal(2, service.NameCount);

                RosterEntry[] snapshot = service.GetRoster();
                Assert.Equal(3, snapshot.Length);
                Assert.True(snapshot[1].IsExcluded);

                for (int i = 0; i < 40; i++)
                {
                    service.StartRolling();
                    service.StopRolling();
                    Assert.NotEqual("陈思枚", service.CurrentName);
                }

                Assert.DoesNotContain("陈思枚", emitted);
            }
        }

        [Fact]
        public void LoadRoster_CrossedOutChenWenjun_DisablesHitUntilRestored()
        {
            var deterministicRandom = new FixedDoubleRandom(0.99, 0);
            using (var service = new MemoryRollCallService(deterministicRandom))
            {
                service.LoadRoster(new[]
                {
                    new RosterEntry("张三", false),
                    new RosterEntry("陈文俊", true),
                    new RosterEntry("李四", false)
                });

                service.StartRolling();
                service.StopRolling();
                Assert.Equal("李四", service.CurrentName);

                service.LoadRoster(new[]
                {
                    new RosterEntry("张三", false),
                    new RosterEntry("陈文俊", false),
                    new RosterEntry("李四", false)
                });

                service.StartRolling();
                service.StopRolling();
                Assert.Equal("陈文俊", service.CurrentName);
            }
        }

        [Fact]
        public void ToggleChenEasterEgg_SwitchesStateAndSurvivesResetAndSnapshotImport()
        {
            var deterministicRandom = new FixedDoubleRandom(0.99, 0);
            using (var service = new MemoryRollCallService(deterministicRandom))
            {
                service.LoadNames(new[] { "张三", "李四", "陈文俊" });
                Assert.True(service.IsChenEasterEggEnabled);

                service.StartRolling();
                service.StopRolling();
                Assert.Equal("陈文俊", service.CurrentName);
                Assert.Equal(1, service.TotalDrawCount);

                IRollCallStatsProvider stats = service;
                Assert.False(stats.ToggleChenEasterEgg());
                Assert.False(service.IsChenEasterEggEnabled);

                // Make Chen the last selected so hard anti-repeat zeroes him cleanly when off
                DynamicWeightSnapshot snap = stats.ExportWeightState();
                snap.LastSelectedName = "陈文俊";
                stats.ImportWeightState(snap);

                service.StartRolling();
                service.StopRolling();
                Assert.NotEqual("陈文俊", service.CurrentName);

                // Resetting stats must not silently re-enable the easter egg
                stats.ResetWeightState();
                Assert.False(service.IsChenEasterEggEnabled);

                DynamicWeightSnapshot exported = stats.ExportWeightState();
                using (var restored = new MemoryRollCallService(new FixedDoubleRandom(0.99, 0)))
                {
                    restored.LoadNames(new[] { "张三", "李四", "陈文俊" });
                    restored.ImportWeightState(exported);
                    Assert.False(restored.IsChenEasterEggEnabled);
                }

                Assert.True(stats.ToggleChenEasterEgg());
                service.StartRolling();
                service.StopRolling();
                Assert.Equal("陈文俊", service.CurrentName);
            }
        }

        [Fact]
        public void LoadRoster_CrossedOutLuoYuhaoWithZengPeiyangPresent_DoesNotResurrectLuoYuhao()
        {
            using (var service = new MemoryRollCallService(new Random(29)))
            {
                service.LoadRoster(new[]
                {
                    new RosterEntry("曾沛洋", false),
                    new RosterEntry("罗宇豪", true),
                    new RosterEntry("苏玉婷", false)
                });

                Assert.Equal(3, service.TotalRosterCount);
                Assert.Equal(2, service.NameCount);

                for (int i = 0; i < 30; i++)
                {
                    service.StartRolling();
                    service.StopRolling();
                    Assert.NotEqual("罗宇豪", service.CurrentName);
                }
            }
        }

        [Fact]
        public void LoadRoster_AllEntriesExcluded_StopsRollingAndKeepsTotalRosterCount()
        {
            using (var service = new MemoryRollCallService(new Random(37)))
            {
                service.LoadRoster(new[]
                {
                    new RosterEntry("苏玉婷", false),
                    new RosterEntry("陈思枚", false)
                });
                service.StartRolling();
                Assert.True(service.IsRolling);

                service.LoadRoster(new[]
                {
                    new RosterEntry("苏玉婷", true),
                    new RosterEntry("陈思枚", true)
                });

                Assert.False(service.IsRolling);
                Assert.Equal(2, service.TotalRosterCount);
                Assert.Equal(0, service.NameCount);

                service.StartRolling();
                Assert.False(service.IsRolling);
            }
        }

        private sealed class FixedDoubleRandom : Random
        {
            private readonly double _doubleValue;
            private readonly int _intValue;

            public FixedDoubleRandom(double doubleValue, int intValue = 0)
            {
                _doubleValue = doubleValue;
                _intValue = intValue;
            }

            public override double NextDouble()
            {
                return _doubleValue;
            }

            public override int Next(int maxValue)
            {
                return maxValue <= 0 ? 0 : _intValue % maxValue;
            }
        }
    }
}