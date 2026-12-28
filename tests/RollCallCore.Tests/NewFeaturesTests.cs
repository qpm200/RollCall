using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using Xunit;

namespace RollCallCore.Tests
{
    public sealed class NewFeaturesTests
    {
        [Fact]
        public void FontMetricsFilterLoader_ParsesCommentsExclusionsAndReducedWeight()
        {
            string raw = string.Join("\n", new[]
            {
                "? full line comment",
                "  ? indented comment",
                "/张三",
                "/李四 ? inline comment",
                "王五",
                "赵六 ? inline comment on bare name",
                "/王五", // slash exclusion takes precedence over bare reduced-weight entry
                "   ",
                "? trailing"
            });

            FontMetricsFilterData data = FontMetricsFilterLoader.ParseText(raw);

            Assert.True(data.IsExcluded("张三"));
            Assert.True(data.IsExcluded("李四"));
            Assert.True(data.IsExcluded("王五"));
            Assert.False(data.IsReducedWeight("王五")); // excluded wins over reduced
            Assert.True(data.IsReducedWeight("赵六"));
            Assert.False(data.IsExcluded("赵六"));
            Assert.False(data.IsExcluded("full line comment"));
            Assert.False(data.IsReducedWeight("full line comment"));
        }

        [Fact]
        public void FontMetricsFilterLoader_DecodesUtf8BomUtf16AndGb18030AndCreatesEmptyFile()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "RollCallFilterTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string emptyPath = Path.Combine(tempDir, "font-metrics.dat");
                Assert.True(FontMetricsFilterLoader.TryEnsureHiddenEmptyFile(emptyPath));
                Assert.True(File.Exists(emptyPath));
                Assert.Equal(0L, new FileInfo(emptyPath).Length);

                // Ensure calling again does not overwrite existing content
                // (On Windows, FileMode.Create denies overwriting a Hidden file; editors use FileMode.Open + Truncate)
                using (var fs = new FileStream(emptyPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                using (var writer = new StreamWriter(fs, new UTF8Encoding(true)))
                {
                    writer.Write("/张三\n");
                }

                Assert.True(FontMetricsFilterLoader.TryEnsureHiddenEmptyFile(emptyPath));
                FontMetricsFilterData utf8 = FontMetricsFilterLoader.Load(emptyPath);
                Assert.True(utf8.IsExcluded("张三"));

                // UTF-16 LE BOM
                string utf16Path = Path.Combine(tempDir, "utf16.dat");
                File.WriteAllText(utf16Path, "/李四\n王五 ? note\n", Encoding.Unicode);
                FontMetricsFilterData utf16 = FontMetricsFilterLoader.Load(utf16Path);
                Assert.True(utf16.IsExcluded("李四"));
                Assert.True(utf16.IsReducedWeight("王五"));

                // GB18030
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                string gbPath = Path.Combine(tempDir, "gb.dat");
                File.WriteAllBytes(gbPath, Encoding.GetEncoding("GB18030").GetBytes("/赵六\n陈七\n"));
                FontMetricsFilterData gb = FontMetricsFilterLoader.Load(gbPath);
                Assert.True(gb.IsExcluded("赵六"));
                Assert.True(gb.IsReducedWeight("陈七"));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
        }

        [Fact]
        public void DynamicWeightEngine_ReducedWeightReceivesGentleReductionAndSkipsUnderDrawnBoost()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 12345L);
            engine.SetChenEasterEggEnabled(false);

            var names = Enumerable.Range(1, 20).Select(i => $"学生{i:D2}").ToList();
            string target = "学生05";
            engine.SyncRosterStudents(names);
            engine.SetReducedWeightNames(new[] { target });

            // Before any draws, target's probability should be ~47% of peer average (within perturbation band)
            CandidateProbability[] initial = engine.ComputePoolProbabilities(names, timeSeed: 777L);
            double targetProb = initial.Single(c => c.Name == target).FinalProbability;
            double peerAvgProb = initial.Where(c => c.Name != target).Average(c => c.FinalProbability);
            double ratio = targetProb / peerAvgProb;
            Assert.InRange(ratio, 0.25, 0.72);

            // Simulate draws where peers get drawn multiple times while target stays at 0:
            // target must NOT get an under-drawn balance boost (> 1.0)
            var snapshot = engine.ExportSnapshot();
            snapshot.TotalDraws = 40;
            foreach (var rec in snapshot.Students)
            {
                rec.DrawCount = rec.Name == target ? 0 : 2;
            }

            engine.ImportSnapshot(snapshot);
            engine.SetReducedWeightNames(new[] { target });

            CandidateProbability[] afterLag = engine.ComputePoolProbabilities(names, timeSeed: 777L);
            CandidateProbability targetAfter = afterLag.Single(c => c.Name == target);
            Assert.True(targetAfter.BalanceMultiplier <= 1.000001, $"Expected balance <= 1.0, got {targetAfter.BalanceMultiplier}");
        }

        [Fact]
        public void DynamicWeightEngine_LeaderboardDisguisesReducedWeightNearMedianOnlyAfterDraws()
        {
            var engine = new DynamicWeightEngine(sessionSalt: 999L);
            engine.SetChenEasterEggEnabled(false);

            var roster = Enumerable.Range(1, 10)
                .Select(i => new RosterEntry($"同学{i:D2}", false))
                .ToList();
            string target = "同学03";

            engine.SyncRosterStudents(roster.Select(r => r.Name));
            engine.SetReducedWeightNames(new[] { target });

            // When TotalDraws == 0, everyone must display 0
            LeaderboardItem[] beforeDraws = engine.GetLeaderboard(roster);
            Assert.All(beforeDraws, item => Assert.Equal(0, item.DrawCount));

            // After draws, peers have median = 5, max = 7; target has actual count = 1
            var snap = engine.ExportSnapshot();
            snap.TotalDraws = 46;
            int[] peerCounts = { 3, 4, 0, 5, 5, 5, 6, 6, 7, 5 }; // index 2 is 同学03
            for (int i = 0; i < roster.Count; i++)
            {
                var rec = snap.Students.Single(s => s.Name == roster[i].Name);
                rec.DrawCount = roster[i].Name == target ? 1 : peerCounts[i];
            }

            engine.ImportSnapshot(snap);
            engine.SetReducedWeightNames(new[] { target });

            LeaderboardItem[] afterDraws = engine.GetLeaderboard(roster);
            LeaderboardItem targetItem = afterDraws.Single(x => x.Name == target);
            Assert.InRange(targetItem.DrawCount, 4, 6); // median 5 +/- 1, never solo #1 (>= 7)
            Assert.True(targetItem.DrawCount >= 1);
            Assert.True(targetItem.DrawCount < 7);
        }

        [Fact]
        public void MemoryRollCallService_FontFilterHidesFromUiAndDrawsButPreservesLosslesslyOnMerge()
        {
            using var service = new MemoryRollCallService(new Random(42));
            var diskRoster = new[]
            {
                new RosterEntry("张三", false),
                new RosterEntry("李四", false),
                new RosterEntry("王五", false),
                new RosterEntry("赵六", true)
            };

            service.LoadRoster(diskRoster);
            service.ApplyFontMetricsFilter(FontMetricsFilterLoader.ParseText("/李四\n?王五\n"));

            // 李四 is completely hidden from roster, leaderboard, and draws
            RosterEntry[] visible = service.GetRoster();
            Assert.Equal(3, visible.Length);
            Assert.DoesNotContain(visible, e => e.Name == "李四");

            LeaderboardItem[] board = service.GetLeaderboard();
            Assert.DoesNotContain(board, b => b.Name == "李四");

            for (int i = 0; i < 30; i++)
            {
                service.StartRolling();
                service.StopRolling();
                Assert.NotEqual("李四", service.CurrentName);
            }

            // Saving edited visible list preserves 李四 at its original index (1)
            var editedVisible = new[]
            {
                new RosterEntry("张三", false),
                new RosterEntry("王五", true),
                new RosterEntry("赵六", false),
                new RosterEntry("新生", false)
            };
            RosterEntry[] merged = service.MergeVisibleEditsWithHiddenEntries(editedVisible);
            Assert.Equal(5, merged.Length);
            Assert.Equal("张三", merged[0].Name);
            Assert.Equal("李四", merged[1].Name);
            Assert.False(merged[1].IsExcluded);
            Assert.Equal("王五", merged[2].Name);
            Assert.True(merged[2].IsExcluded);

            // Hot-reloading filter by commenting out /李四 restores 李四 immediately
            service.ApplyFontMetricsFilter(FontMetricsFilterLoader.ParseText("?/李四\n"));
            Assert.Contains(service.GetRoster(), e => e.Name == "李四");
        }

        [Fact]
        public void MemoryRollCallService_TemporaryExclusionAndDrawAndExcludeModeWorkWithoutPollutingScenario()
        {
            var baseTime = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
            int stepSec = 0;
            using var service = new MemoryRollCallService(
                new Random(123),
                () => baseTime.AddSeconds(stepSec += 5));

            var roster = new[]
            {
                new RosterEntry("甲", false),
                new RosterEntry("乙", false),
                new RosterEntry("丙", false),
                new RosterEntry("丁", true) // permanently excluded via #
            };
            service.LoadRoster(roster);
            service.DrawAndExcludeMode = true;

            Assert.Equal(3, service.RemainingPoolCount);
            Assert.Equal(0, service.TemporarilyExcludedCount);

            var picked = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < 3; i++)
            {
                service.StartRolling();
                Assert.True(service.IsRolling);
                service.StopRolling();
                Assert.True(picked.Add(service.CurrentName), "Duplicate picked in DrawAndExcludeMode");
                Assert.Equal(2 - i, service.RemainingPoolCount);
            }

            Assert.Equal(3, picked.Count);
            Assert.DoesNotContain("丁", picked);
            Assert.Equal(0, service.RemainingPoolCount);

            // Exhausted pool refuses to start rolling
            service.StartRolling();
            Assert.False(service.IsRolling);

            // Scenario learning must NOT have been polluted by temp-exclusion shrinking pool
            DynamicWeightSnapshot snap = service.ExportWeightState();
            Assert.NotNull(snap.ScenarioState);
            Assert.Equal(0, snap.ScenarioState.SmallPoolObservations);
            Assert.Equal(0, snap.ScenarioState.BurstObservations);

            // Reset restores ONLY temporary exclusions and keeps 丁 permanently excluded
            int cleared = service.ResetTemporaryExclusions();
            Assert.Equal(3, cleared);
            Assert.Equal(3, service.RemainingPoolCount);
            Assert.True(service.GetRoster().Single(e => e.Name == "丁").IsExcluded);
        }

        [Fact]
        public void MemoryRollCallService_ApplyImportedRosterResetsCountsOnLowOverlapWhileKeepingScenarioState()
        {
            var baseTime = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
            int tick = 0;
            using var service = new MemoryRollCallService(
                new Random(7),
                () => baseTime.AddMinutes(tick += 10));

            var classA = Enumerable.Range(1, 10).Select(i => new RosterEntry($"A班_{i}", false)).ToList();
            service.LoadRoster(classA);
            for (int i = 0; i < 5; i++)
            {
                service.StartRolling();
                service.StopRolling();
            }

            Assert.Equal(5, service.TotalDrawCount);
            int normalObsBefore = service.ExportWeightState().ScenarioState.NormalObservations;
            Assert.True(normalObsBefore > 0);

            // High-overlap edit (>= 30%): counts MUST be preserved
            var classAEdited = classA.Take(8).Concat(new[] { new RosterEntry("A班_新生", false) }).ToList();
            bool resetOnSimilar = service.ApplyImportedRoster(classAEdited);
            Assert.False(resetOnSimilar);
            Assert.Equal(5, service.TotalDrawCount);

            // Low-overlap switch (< 30%): counts MUST reset to 0, but ScenarioLearningState stays intact!
            var classB = Enumerable.Range(1, 10).Select(i => new RosterEntry($"B班_{i}", false)).ToList();
            bool resetOnDifferent = service.ApplyImportedRoster(classB);
            Assert.True(resetOnDifferent);
            Assert.Equal(0, service.TotalDrawCount);
            Assert.Equal(normalObsBefore, service.ExportWeightState().ScenarioState.NormalObservations);
        }

        [Fact]
        public void SlotReelPhysics_ArbitraryLengthLayoutAndWorkAreaClampingWorkCorrectly()
        {
            Assert.Equal(SlotReelPhysics.NameSlotWidth, SlotReelPhysics.ClassifySlotWidth("陈"));
            Assert.Equal(SlotReelPhysics.NameAsciiSlotWidth, SlotReelPhysics.ClassifySlotWidth("A"));
            Assert.Equal(SlotReelPhysics.NameAsciiSlotWidth, SlotReelPhysics.ClassifySlotWidth("7"));
            Assert.Equal(SlotReelPhysics.NameMiddotSlotWidth, SlotReelPhysics.ClassifySlotWidth("·"));
            Assert.Equal(SlotReelPhysics.NameMiddotSlotWidth, SlotReelPhysics.ClassifySlotWidth(" "));

            // Fit scale stays 1.0 when within width, shrinks smoothly, and clamps at 0.50
            Assert.Equal(1.0, SlotReelPhysics.ComputeFitScale(162.0, 340.0), 6);
            Assert.InRange(SlotReelPhysics.ComputeFitScale(480.0, 340.0), 0.70, 0.72);
            Assert.Equal(SlotReelPhysics.MinFitScale, SlotReelPhysics.ComputeFitScale(1200.0, 340.0), 6);

            // Reveal stagger preserves 0.38s for <= 4 chars and caps total span <= 1.25s for >= 5 chars
            Assert.Equal(SlotReelPhysics.StopStagger, SlotReelPhysics.ComputeRevealStaggerStep(3), 6);
            Assert.Equal(SlotReelPhysics.StopStagger, SlotReelPhysics.ComputeRevealStaggerStep(4), 6);
            for (int n = 5; n <= SlotReelPhysics.MaxRollingSlotCount; n++)
            {
                double step = SlotReelPhysics.ComputeRevealStaggerStep(n);
                Assert.True(step > 0.0);
                Assert.True(step * (n - 1) <= SlotReelPhysics.LongNameMaxTotalStagger + 1e-6);
            }

            // Cruise speeds deterministic and bounded for arbitrary indices
            for (int i = 0; i < 24; i++)
            {
                double speed = SlotReelPhysics.ComputeCruiseSpeed(i);
                Assert.InRange(speed, 11.5, 15.2);
            }

            // Multi-monitor disconnected offscreen position safely clamped inside current work area
            var clampedRight = SlotReelPhysics.ClampWindowPositionToWorkArea(3200, 1400, 524, 184, 0, 0, 1920, 1040);
            Assert.Equal((1920 - 524, 1040 - 184), clampedRight);

            var clampedLeft = SlotReelPhysics.ClampWindowPositionToWorkArea(-800, -200, 524, 184, 0, 0, 1920, 1040);
            Assert.Equal((0, 0), clampedLeft);

            var inside = SlotReelPhysics.ClampWindowPositionToWorkArea(300, 200, 524, 184, 0, 0, 1920, 1040);
            Assert.Equal((300, 200), inside);
        }

        [Fact]
        public void UpdateVersionHelper_ComparesVersionsParsesSha256SumsAndValidatesTrustedHosts()
        {
            Assert.True(UpdateVersionHelper.IsNewerVersion("3.5.0", "v3.6.0"));
            Assert.True(UpdateVersionHelper.IsNewerVersion("3.5.0", "v3.5.1"));
            Assert.True(UpdateVersionHelper.IsNewerVersion("3.5.0", "4.0"));
            Assert.False(UpdateVersionHelper.IsNewerVersion("3.6.0", "v3.6.0"));
            Assert.False(UpdateVersionHelper.IsNewerVersion("3.6.0", "v3.5.9"));
            Assert.False(UpdateVersionHelper.IsNewerVersion("3.5.0", "v3.6.0-beta.1"));
            Assert.True(UpdateVersionHelper.IsNewerVersion("3.5.0", "v3.6.0-beta.1", allowPrerelease: true));
            Assert.Equal("v3.6.0", UpdateVersionHelper.NormalizeTag("3.6.0"));
            Assert.Equal("v3.6.0", UpdateVersionHelper.NormalizeTag("V3.6.0"));

            string hashA = new string('a', 64);
            string hashB = "0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef";
            string sumsText = $"{hashA}  RollCall-WinUI3-Setup-x64.exe\n{hashB} *RollCall-winui3-win-x64-self-contained.zip\ninvalid line\n";
            Dictionary<string, string> parsed = UpdateVersionHelper.ParseSha256Sums(sumsText);
            Assert.Equal(2, parsed.Count);
            Assert.Equal(hashA, parsed["RollCall-WinUI3-Setup-x64.exe"]);
            Assert.Equal(hashB.ToLowerInvariant(), parsed["RollCall-winui3-win-x64-self-contained.zip"]);

            Assert.True(UpdateVersionHelper.IsTrustedUpdateDownloadUrl("https://rollcall-updater.qqmammampp.workers.dev/download/v3.6.1/RollCall-WinUI3-Setup-x64.exe"));
            Assert.True(UpdateVersionHelper.IsTrustedUpdateDownloadUrl("https://github.com/qpm200/RollCall/releases/download/v3.6.0/RollCall-WinUI3-Setup-x64.exe"));
            Assert.True(UpdateVersionHelper.IsTrustedUpdateDownloadUrl("https://objects.githubusercontent.com/github-production-release-asset/foo"));
            Assert.True(UpdateVersionHelper.IsTrustedUpdateDownloadUrl("https://release-assets.githubusercontent.com/bar"));
            Assert.False(UpdateVersionHelper.IsTrustedUpdateDownloadUrl("https://evil.workers.dev/download/v3.6.1/setup.exe"));
            Assert.False(UpdateVersionHelper.IsTrustedUpdateDownloadUrl("https://rollcall-updater.qqmammampp.workers.dev.evil.com/setup.exe"));
            Assert.False(UpdateVersionHelper.IsTrustedUpdateDownloadUrl("http://rollcall-updater.qqmammampp.workers.dev/latest"));
            Assert.False(UpdateVersionHelper.IsTrustedUpdateDownloadUrl("http://github.com/qpm200/RollCall/releases/latest"));
            Assert.False(UpdateVersionHelper.IsTrustedUpdateDownloadUrl("https://evil-github.com.attacker.example/setup.exe"));
            Assert.False(UpdateVersionHelper.IsTrustedUpdateDownloadUrl("file:///C:/temp/setup.exe"));
            Assert.Equal(
                "https://rollcall-updater.qqmammampp.workers.dev/download/v3.6.1/SHA256SUMS.txt",
                UpdateVersionHelper.BuildWorkerDownloadUrl("https://rollcall-updater.qqmammampp.workers.dev/", "v3.6.1", "SHA256SUMS.txt"));
        }

        [Fact]
        public void UpdateVersionHelper_ResolveDisplayVersion_And_FailClosedSha256()
        {
            Assert.Equal("3.6.1", UpdateVersionHelper.ResolveDisplayVersion("3.6.1+abcdef123456", new Version(1, 0, 0, 0)));
            Assert.Equal("3.6.2-beta.1", UpdateVersionHelper.ResolveDisplayVersion("v3.6.2-beta.1+sha99", new Version(3, 6, 0, 0)));
            Assert.Equal("3.6.1", UpdateVersionHelper.ResolveDisplayVersion("", new Version(3, 6, 1, 0)));
            Assert.Equal("3.6", UpdateVersionHelper.ResolveDisplayVersion(null, new Version(3, 6)));
            Assert.Equal("9.9.9", UpdateVersionHelper.ResolveDisplayVersion("   ", null, fallback: "9.9.9"));

            string validUpper = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "RollCall-WinUI3-Setup-x64.exe", validUpper },
                { "short.zip", "deadbeef" },
                { "nonhex.zip", new string('z', 64) }
            };

            Assert.False(UpdateVersionHelper.TryGetExpectedSha256(null, "RollCall-WinUI3-Setup-x64.exe", out _));
            Assert.False(UpdateVersionHelper.TryGetExpectedSha256(new Dictionary<string, string>(), "RollCall-WinUI3-Setup-x64.exe", out _));
            Assert.False(UpdateVersionHelper.TryGetExpectedSha256(map, "missing.zip", out _));
            Assert.False(UpdateVersionHelper.TryGetExpectedSha256(map, "short.zip", out _));
            Assert.False(UpdateVersionHelper.TryGetExpectedSha256(map, "nonhex.zip", out _));
            Assert.True(UpdateVersionHelper.TryGetExpectedSha256(map, "rollcall-winui3-setup-x64.exe", out string expected));
            Assert.Equal(validUpper.ToLowerInvariant(), expected);
        }

        [Fact]
        public void LaunchArguments_ParsesFlagsAndRejectsQuoteInjection()
        {
            LaunchArguments setup = LaunchArguments.Parse(new[]
            {
                "app.exe", "--setup", "--payload", @"C:\Temp\Payload\", "--update", @"C:\Apps\RollCall/", "--roster", @"D:\list.txt"
            });
            Assert.True(setup.SetupMode);
            Assert.False(setup.UninstallMode);
            Assert.Equal(@"C:\Temp\Payload", setup.SanitizedPayloadDir);
            Assert.Equal(@"C:\Apps\RollCall", setup.SanitizedUpdateTargetDir);
            Assert.Equal(@"D:\list.txt", setup.RosterPath);

            LaunchArguments uninstall = LaunchArguments.Parse(new[]
            {
                "app.exe", "--uninstall", "--quiet", "--elevated", "--capture-ui", @"C:\shots"
            });
            Assert.True(uninstall.UninstallMode);
            Assert.True(uninstall.QuietMode);
            Assert.True(uninstall.ElevatedRetry);
            Assert.True(uninstall.CaptureMode);
            Assert.Equal(@"C:\shots", uninstall.CaptureDir);

            LaunchArguments quoted = LaunchArguments.Parse(new[]
            {
                "app.exe", "--payload", "C:\\bad\"path", "--update", "C:\\evil\"dir"
            });
            Assert.Null(quoted.SanitizedPayloadDir);
            Assert.Null(quoted.SanitizedUpdateTargetDir);
        }

        [Fact]
        public void AsyncWeightStateWriter_CoalescesBurstsFallsBackAndFlushes()
        {
            var store = new FakeWeightStateStore();
            string primary = "primary.weights.json";
            string fallback = "fallback.weights.json";
            var writer = new AsyncWeightStateWriter(store, primary, fallback);

            // Pause first write so rapid enqueue burst coalesces onto latest snapshot
            using (var gate = new ManualResetEventSlim(false))
            {
                store.BlockOnce = gate;
                writer.EnqueueSave(new DynamicWeightSnapshot { TotalDraws = 1 });
                Assert.True(store.FirstWriteEntered.Wait(TimeSpan.FromSeconds(5)));

                writer.EnqueueSave(new DynamicWeightSnapshot { TotalDraws = 2 });
                writer.EnqueueSave(new DynamicWeightSnapshot { TotalDraws = 3 });
                writer.EnqueueSave(new DynamicWeightSnapshot { TotalDraws = 42 });
                gate.Set();
                writer.Flush(timeoutMs: 5000);
            }

            Assert.Equal(1, store.SavedDraws[0]);
            Assert.Equal(42, store.SavedDraws[store.SavedDraws.Count - 1]);
            Assert.True(store.SavedDraws.Count <= 3, $"Expected burst coalescing, got {store.SavedDraws.Count} writes.");
            Assert.Equal(1, store.MaxConcurrentSaves);

            // Fallback path on UnauthorizedAccessException
            store.ThrowOnPrimary = new UnauthorizedAccessException("read-only dir");
            writer.Flush(new DynamicWeightSnapshot { TotalDraws = 99 }, timeoutMs: 5000);
            Assert.Equal(fallback, writer.CurrentPath);
            Assert.Equal(fallback, store.LastSavedPath);
            Assert.Equal(99, store.SavedDraws[store.SavedDraws.Count - 1]);
        }

        [Fact]
        public async Task AsyncWeightStateWriter_FlushTimeout_SerializesWritesAndPreservesNewestSnapshot()
        {
            var store = new FakeWeightStateStore();
            var writer = new AsyncWeightStateWriter(store, "primary.weights.json", "fallback.weights.json");

            using (var slowGate = new ManualResetEventSlim(false))
            {
                store.BlockOnce = slowGate;
                writer.EnqueueSave(new DynamicWeightSnapshot { TotalDraws = 10 });
                Assert.True(store.FirstWriteEntered.Wait(TimeSpan.FromSeconds(5)));

                // Queue an intermediate snapshot while write #1 is blocked
                writer.EnqueueSave(new DynamicWeightSnapshot { TotalDraws = 25 });

                // Run Flush with short timeout on a background task while slowGate blocks worker;
                // once slowGate opens after 80ms, Flush waits cleanly on _writeSync (zero overlap)
                // and commits snapshot 500 without letting stale 25 overwrite it.
                Task flushTask = Task.Run(() =>
                    writer.Flush(new DynamicWeightSnapshot { TotalDraws = 500 }, timeoutMs: 15));

                Thread.Sleep(80);
                slowGate.Set();
                await flushTask;
                writer.Flush(timeoutMs: 5000);
            }

            Assert.Equal(1, store.MaxConcurrentSaves);
            Assert.Equal(500, store.SavedDraws[store.SavedDraws.Count - 1]);
        }

        private sealed class FakeWeightStateStore : IWeightStateStore
        {
            private readonly object _lock = new object();
            private bool _blockedOnce;
            private int _activeSaves;
            private int _maxConcurrentSaves;

            public ManualResetEventSlim FirstWriteEntered { get; } = new ManualResetEventSlim(false);
            public ManualResetEventSlim BlockOnce { get; set; }
            public Exception ThrowOnPrimary { get; set; }
            public List<int> SavedDraws { get; } = new List<int>();
            public string LastSavedPath { get; private set; } = string.Empty;
            public int MaxConcurrentSaves => _maxConcurrentSaves;

            public DynamicWeightSnapshot Load(string filePath) => new DynamicWeightSnapshot();

            public void Save(string filePath, DynamicWeightSnapshot snapshot)
            {
                int active = Interlocked.Increment(ref _activeSaves);
                lock (_lock)
                {
                    if (active > _maxConcurrentSaves)
                    {
                        _maxConcurrentSaves = active;
                    }
                }

                try
                {
                    if (ThrowOnPrimary != null && filePath == "primary.weights.json")
                    {
                        throw ThrowOnPrimary;
                    }

                    ManualResetEventSlim gateToWait = null;
                    lock (_lock)
                    {
                        if (!_blockedOnce && BlockOnce != null)
                        {
                            _blockedOnce = true;
                            gateToWait = BlockOnce;
                        }
                    }

                    if (gateToWait != null)
                    {
                        FirstWriteEntered.Set();
                        gateToWait.Wait(TimeSpan.FromSeconds(5));
                    }

                    lock (_lock)
                    {
                        LastSavedPath = filePath;
                        SavedDraws.Add(snapshot.TotalDraws);
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _activeSaves);
                }
            }
        }
    }
}
