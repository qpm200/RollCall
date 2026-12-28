#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.ViewModels;
using RollCallCore;
using Xunit;

namespace RollCallCore.Tests
{
    public sealed class RollCallSessionControllerTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly List<string> _logs = new List<string>();

        public RollCallSessionControllerTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RollCallSessionTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp test directory cleanup.
            }
        }

        private RollCallSessionController CreateController(
            out MemoryRollCallService service,
            IRosterStore? rosterStore = null,
            IWeightStateStore? weightStore = null,
            string? rosterPath = null,
            string? fontMetricsPath = null)
        {
            service = new MemoryRollCallService();
            string resolvedRosterPath = rosterPath ?? Path.Combine(_tempDir, "roster.txt");
            string weightPath = Path.Combine(_tempDir, "weights.json");
            string fallbackWeightPath = Path.Combine(_tempDir, "fallback.weights.json");
            IWeightStateStore effectiveWeightStore = weightStore ?? new JsonWeightStateStore();
            var writer = new AsyncWeightStateWriter(effectiveWeightStore, weightPath, fallbackWeightPath);

            return new RollCallSessionController(
                service,
                rosterStore ?? new TextFileNameLoader(),
                effectiveWeightStore,
                writer,
                resolvedRosterPath,
                fontMetricsPath ?? Path.Combine(_tempDir, "font-metrics.dat"),
                (ctx, msg, ex) => _logs.Add($"{ctx}:{msg}:{ex?.GetType().Name}"));
        }

        [Fact]
        public void LoadInitialState_PopulatesActiveNamesAndUiState()
        {
            string rosterPath = Path.Combine(_tempDir, "roster.txt");
            File.WriteAllLines(rosterPath, new[] { "张三", "#李四", "王五" }, new UTF8Encoding(false));

            RollCallSessionController controller = CreateController(out MemoryRollCallService service, rosterPath: rosterPath);
            using (service)
            {
                InitialLoadOutcome outcome = controller.LoadInitialState();
                Assert.True(outcome.RosterLoadedOk);
                Assert.True(outcome.WeightLoadedOk);
                Assert.Equal(new[] { "张三", "王五" }, outcome.ActiveNames);
                Assert.Equal(RollCallSessionController.InitialDisplayText, outcome.UiState.DisplayName);
                Assert.False(outcome.UiState.IsEmptyPool);
                Assert.False(outcome.UiState.CanTempExclude);
                Assert.Equal("划掉", outcome.UiState.TempExcludeButtonText);
            }
        }

        [Fact]
        public void LoadInitialState_EmptyExistingFileAndUnreadablePath_ProduceEmptyPoolState()
        {
            string emptyRoster = Path.Combine(_tempDir, "empty.txt");
            File.WriteAllText(emptyRoster, "   \r\n#only comment\r\n", new UTF8Encoding(false));

            RollCallSessionController controller1 = CreateController(out MemoryRollCallService svc1, rosterPath: emptyRoster);
            using (svc1)
            {
                InitialLoadOutcome emptyOutcome = controller1.LoadInitialState();
                Assert.True(emptyOutcome.RosterLoadedOk);
                Assert.True(emptyOutcome.UiState.IsEmptyPool);
                Assert.Equal(RollCallSessionController.EmptyPoolDisplayText, emptyOutcome.UiState.DisplayName);
            }

            // Exclusively locked file triggers a read error in TextFileNameLoader.TryLoadRoster on Linux and Windows
            string lockedRoster = Path.Combine(_tempDir, "locked.txt");
            using (var lockStream = new FileStream(lockedRoster, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                RollCallSessionController controller2 = CreateController(out MemoryRollCallService svc2, rosterPath: lockedRoster);
                using (svc2)
                {
                    InitialLoadOutcome blockedOutcome = controller2.LoadInitialState();
                    Assert.False(blockedOutcome.RosterLoadedOk);
                    Assert.True(controller2.RosterReadBlocked);
                    Assert.Equal(RollCallSessionController.EmptyPoolDisplayText, blockedOutcome.UiState.DisplayName);
                }
            }
        }

        [Fact]
        public void ToggleRolling_And_DrawAndExcludeMode_CycleCleanlyUntilRoundExhausted()
        {
            string rosterPath = Path.Combine(_tempDir, "roster.txt");
            File.WriteAllLines(rosterPath, new[] { "甲同学", "乙同学" }, new UTF8Encoding(false));

            RollCallSessionController controller = CreateController(out MemoryRollCallService service, rosterPath: rosterPath);
            using (service)
            {
                controller.LoadInitialState();
                controller.DrawAndExcludeMode = true;

                // Draw 1: reel reveal path
                RollToggleOutcome start1 = controller.ToggleRolling(_ => true);
                Assert.Equal(RollToggleOutcomeKind.StartRolling, start1.Kind);
                Assert.Equal(SessionActionButtonState.Rolling, start1.UiState.ActionButtonState);
                Assert.True(controller.IsBusy);

                RollToggleOutcome stop1 = controller.ToggleRolling(_ => true);
                Assert.Equal(RollToggleOutcomeKind.StopWithReveal, stop1.Kind);
                Assert.True(controller.IsRevealing);
                Assert.True(controller.IsBusy);

                // Toggling while revealing is ignored safely
                RollToggleOutcome ignored = controller.ToggleRolling(_ => true);
                Assert.Equal(RollToggleOutcomeKind.IgnoredBusy, ignored.Kind);

                RollCallUiState revealedUi = controller.CompleteReveal();
                Assert.False(controller.IsBusy);
                Assert.Equal(SessionActionButtonState.Ready, revealedUi.ActionButtonState);
                Assert.Equal("剩余1人", revealedUi.TempExcludeButtonText);
                Assert.True(revealedUi.CanTempReset);

                // Draw 2: immediate stop path leaves 0 remaining
                controller.ToggleRolling(_ => false);
                RollToggleOutcome stop2 = controller.ToggleRolling(_ => false);
                Assert.Equal(RollToggleOutcomeKind.StopImmediate, stop2.Kind);
                Assert.Equal("剩余0人", stop2.UiState.TempExcludeButtonText);

                // Draw 3: exhausted prompt, then reset
                RollToggleOutcome exhausted = controller.ToggleRolling(_ => true);
                Assert.Equal(RollToggleOutcomeKind.RoundExhausted, exhausted.Kind);
                Assert.Equal(RollCallSessionController.RoundExhaustedDisplayText, exhausted.DisplayText);

                RollCallUiState afterReset = controller.ResetTemporaryExclusions();
                Assert.Equal(RollCallSessionController.InitialDisplayText, afterReset.DisplayName);
                Assert.Equal("划掉", afterReset.TempExcludeButtonText);
                Assert.False(afterReset.CanTempReset);
            }
        }

        [Fact]
        public void TryTemporarilyExcludeCurrentWinner_UpdatesRemainingCountAndBlocksDuplicate()
        {
            string rosterPath = Path.Combine(_tempDir, "roster.txt");
            File.WriteAllLines(rosterPath, new[] { "张三", "李四" }, new UTF8Encoding(false));

            RollCallSessionController controller = CreateController(out MemoryRollCallService service, rosterPath: rosterPath);
            using (service)
            {
                controller.LoadInitialState();
                controller.ToggleRolling(_ => false);
                RollToggleOutcome stop = controller.ToggleRolling(_ => false);

                TempExcludeOutcome excl1 = controller.TryTemporarilyExcludeCurrentWinner();
                Assert.True(excl1.Succeeded);
                Assert.Equal(1, excl1.RemainingCount);
                Assert.Equal(RollCallSessionController.InitialDisplayText, excl1.NextDisplayText);
                Assert.Equal("剩余1人", excl1.UiState.TempExcludeButtonText);
                Assert.True(excl1.UiState.CanTempReset);

                // Same winner cannot be excluded twice
                TempExcludeOutcome dup = controller.TryTemporarilyExcludeCurrentWinner();
                Assert.False(dup.Succeeded);

                controller.CommitTempStrikeoutDisplay(excl1.NextDisplayText);
                Assert.Equal(RollCallSessionController.InitialDisplayText, controller.CurrentDisplayName);

                // Draw and exclude the last remaining student
                controller.ToggleRolling(_ => false);
                controller.ToggleRolling(_ => false);
                TempExcludeOutcome excl2 = controller.TryTemporarilyExcludeCurrentWinner();
                Assert.True(excl2.Succeeded);
                Assert.Equal(0, excl2.RemainingCount);
                Assert.Equal(RollCallSessionController.RoundExhaustedDisplayText, excl2.NextDisplayText);
            }
        }

        [Fact]
        public void RegisterNameCardTap_FiveFastTapsTriggerEgg_GapResetsWindow_AndRollBackRestores()
        {
            string rosterPath = Path.Combine(_tempDir, "roster.txt");
            File.WriteAllLines(rosterPath, new[] { "张三", "李四" }, new UTF8Encoding(false));

            RollCallSessionController controller = CreateController(out MemoryRollCallService service, rosterPath: rosterPath);
            using (service)
            {
                controller.LoadInitialState();
                DateTime t0 = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);

                for (int i = 0; i < 4; i++)
                {
                    Assert.Equal(CardTapOutcomeKind.None, controller.RegisterNameCardTap(t0.AddMilliseconds(i * 150)));
                }

                // Jump past the 3-second tap window -> old taps expire
                DateTime tLate = t0.AddSeconds(5);
                Assert.Equal(CardTapOutcomeKind.None, controller.RegisterNameCardTap(tLate));

                // Next 4 fast taps (total 5 in window) trigger the easter egg
                for (int i = 1; i <= 3; i++)
                {
                    Assert.Equal(CardTapOutcomeKind.None, controller.RegisterNameCardTap(tLate.AddMilliseconds(i * 100)));
                }

                Assert.Equal(CardTapOutcomeKind.TriggerDeveloperEgg, controller.RegisterNameCardTap(tLate.AddMilliseconds(400)));

                controller.BeginDeveloperEgg(animated: true);
                Assert.True(controller.IsDeveloperAnimating);
                RollCallUiState devUi = controller.CompleteDeveloperChoreography();
                Assert.Equal(RollCallSessionController.DeveloperEasterEggDisplayText, devUi.DisplayName);
                Assert.True(controller.IsDeveloperShowing);

                // Tapping while displayed initiates rollback
                Assert.Equal(CardTapOutcomeKind.RollBackDeveloper, controller.RegisterNameCardTap(tLate.AddSeconds(1)));
                (bool returnToEmpty, string targetText) = controller.BeginDeveloperRollBack();
                Assert.False(returnToEmpty);
                Assert.Equal(RollCallSessionController.InitialDisplayText, targetText);

                RollCallUiState afterRollBack = controller.CompleteDeveloperRollBack(returnToEmpty);
                Assert.Equal(RollCallSessionController.InitialDisplayText, afterRollBack.DisplayName);
                Assert.False(controller.IsDeveloperShowing);
            }
        }

        [Fact]
        public void ApplyChenEasterEggSchedule_SynchronizesWithTimetableAndWritesState()
        {
            string rosterPath = Path.Combine(_tempDir, "roster.txt");
            File.WriteAllLines(rosterPath, new[] { "张三", "陈文俊", "李四" }, new UTF8Encoding(false));

            RollCallSessionController controller = CreateController(out MemoryRollCallService service, rosterPath: rosterPath);
            using (service)
            {
                // 2026-12-21 is Monday; 08:20 is inside the first lesson window (08:10-08:50)
                DateTime inLesson = new DateTime(2026, 12, 21, 8, 20, 0, DateTimeKind.Local);
                DateTime outLesson = new DateTime(2026, 12, 21, 12, 30, 0, DateTimeKind.Local);

                controller.LoadInitialState(inLesson);
                Assert.True(((IRollCallStatsProvider)service).IsChenEasterEggEnabled);

                bool changedBack = controller.ApplyChenEasterEggSchedule(outLesson);
                Assert.True(changedBack);
                Assert.False(((IRollCallStatsProvider)service).IsChenEasterEggEnabled);
                controller.FlushWeightStateSave();
            }
        }

        [Fact]
        public void ApplyRosterEdits_And_SaveRosterWithFallback_PreserveHiddenAndHandleReadOnlyTarget()
        {
            string primaryDir = Path.Combine(_tempDir, "appdir");
            string localDir = Path.Combine(_tempDir, "localdir");
            Directory.CreateDirectory(primaryDir);
            Directory.CreateDirectory(localDir);

            string exeRoster = Path.Combine(primaryDir, "roster.txt");
            string localRoster = Path.Combine(localDir, "roster.txt");
            string fontMetrics = Path.Combine(primaryDir, "font-metrics.dat");
            File.WriteAllLines(exeRoster, new[] { "张三", "李四", "隐藏名" }, new UTF8Encoding(false));
            File.WriteAllLines(fontMetrics, new[] { "/隐藏名" }, new UTF8Encoding(false));

            var failingPrimaryStore = new ThrowingPrimaryRosterStore(exeRoster);
            RollCallSessionController controller = CreateController(
                out MemoryRollCallService service,
                rosterStore: failingPrimaryStore,
                rosterPath: exeRoster,
                fontMetricsPath: fontMetrics);
            using (service)
            {
                controller.LoadInitialState();
                Assert.Equal(2, controller.ActiveNameCount);

                // Select a user then remove them in roster edits -> resets display back to InitialDisplayText
                controller.SetDisplayNameFromCore("张三");
                RosterApplyOutcome applied = controller.ApplyRosterEdits(
                    new[] { new RosterEntry("李四", false) },
                    importedNewRoster: false,
                    usedExcludeAll: false);

                Assert.True(applied.ResetDisplayToInitial);
                Assert.Equal(RollCallSessionController.InitialDisplayText, applied.UiState.DisplayName);
                Assert.Contains(applied.EntriesToSave, e => e.Name == "隐藏名");

                RosterSaveOutcome saveOutcome = controller.SaveRosterWithFallback(
                    applied.EntriesToSave,
                    exeRosterPath: exeRoster,
                    localFallbackPath: localRoster,
                    r => Path.Combine(Path.GetDirectoryName(r)!, "fallback-from-roster.weights.json"));

                Assert.False(saveOutcome.SavedToPrimary);
                Assert.True(saveOutcome.SavedToFallback);
                Assert.Equal(localRoster, controller.RosterFilePath);
                Assert.Null(saveOutcome.ModalErrorMessage);
                Assert.NotNull(saveOutcome.NoticeTip);
                Assert.True(File.Exists(localRoster));
            }
        }

        [Fact]
        public void ReloadFontMetricsIfChanged_HotReloadsPoolAndLogsErrorsWithoutThrowing()
        {
            string rosterPath = Path.Combine(_tempDir, "roster.txt");
            string fontMetricsPath = Path.Combine(_tempDir, "font-metrics.dat");
            File.WriteAllLines(rosterPath, new[] { "张三" }, new UTF8Encoding(false));
            File.WriteAllText(fontMetricsPath, string.Empty, new UTF8Encoding(false));

            RollCallSessionController controller = CreateController(
                out MemoryRollCallService service,
                rosterPath: rosterPath,
                fontMetricsPath: fontMetricsPath);
            using (service)
            {
                controller.LoadInitialState();
                Assert.Equal(1, controller.ActiveNameCount);

                // Hot-reload exclusion empties pool cleanly
                File.WriteAllLines(fontMetricsPath, new[] { "/张三" }, new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(fontMetricsPath, DateTime.UtcNow.AddSeconds(5));
                FontMetricsReloadOutcome emptyReload = controller.ReloadFontMetricsIfChanged();
                Assert.True(emptyReload.Reloaded);
                Assert.True(emptyReload.ShouldShowEmptyState);
                Assert.Equal(0, controller.ActiveNameCount);
                Assert.Equal(RollCallSessionController.EmptyPoolDisplayText, emptyReload.UiState.DisplayName);

                // Removing exclusion restores pool and transitions back to InitialDisplayText
                File.WriteAllText(fontMetricsPath, string.Empty, new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(fontMetricsPath, DateTime.UtcNow.AddSeconds(10));
                FontMetricsReloadOutcome restoredReload = controller.ReloadFontMetricsIfChanged();
                Assert.True(restoredReload.Reloaded);
                Assert.True(restoredReload.ShouldShowInitialState);
                Assert.Equal(1, controller.ActiveNameCount);
                Assert.Equal(RollCallSessionController.InitialDisplayText, restoredReload.UiState.DisplayName);
            }

            // Faulting stats provider verifies catch block logs cleanly and does not crash
            var weightStore = new JsonWeightStateStore();
            var throwingService = new ThrowingFontMetricsService();
            var faultController = new RollCallSessionController(
                throwingService,
                new TextFileNameLoader(),
                weightStore,
                new AsyncWeightStateWriter(weightStore, Path.Combine(_tempDir, "fw.json"), Path.Combine(_tempDir, "fw2.json")),
                rosterPath,
                fontMetricsPath,
                (ctx, msg, ex) => _logs.Add($"{ctx}:{msg}:{ex?.GetType().Name}"));

            FontMetricsReloadOutcome faulted = faultController.ReloadFontMetricsIfChanged(force: true);
            Assert.False(faulted.Reloaded);
            Assert.Contains(_logs, line => line.Contains("SessionController.FontMetrics"));
        }

        [Fact]
        public void CancelActiveDrawAndSettle_AbortsSpinAndRestoresPreviousWinner()
        {
            string rosterPath = Path.Combine(_tempDir, "roster.txt");
            File.WriteAllLines(rosterPath, new[] { "张三", "李四" }, new UTF8Encoding(false));

            RollCallSessionController controller = CreateController(out MemoryRollCallService service, rosterPath: rosterPath);
            using (service)
            {
                controller.LoadInitialState();
                controller.SetDisplayNameFromCore("张三");
                long genBefore = controller.CurrentDrawGeneration;

                controller.ToggleRolling(_ => true);
                var cancel = controller.CancelActiveDrawAndSettle(presenterBusy: false);

                Assert.True(cancel.AbortedMidSpin);
                Assert.False(controller.IsRolling);
                Assert.True(controller.CurrentDrawGeneration > genBefore);
                Assert.Equal("张三", cancel.UiState.DisplayName);
            }
        }

        private sealed class ThrowingPrimaryRosterStore : IRosterStore
        {
            private readonly string _blockedPath;
            private readonly TextFileNameLoader _inner = new TextFileNameLoader();

            public ThrowingPrimaryRosterStore(string blockedPath)
            {
                _blockedPath = blockedPath;
            }

            public string[] LoadNames(string filePath) => _inner.LoadNames(filePath);

            public RosterFileData LoadRoster(string filePath) => _inner.LoadRoster(filePath);

            public void SaveRoster(string filePath, IEnumerable<RosterEntry> entries, Encoding? encoding = null, string? newLine = null)
            {
                if (string.Equals(filePath, _blockedPath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new UnauthorizedAccessException("Simulated read-only install directory.");
                }

                _inner.SaveRoster(filePath, entries, encoding, newLine);
            }
        }

        private sealed class ThrowingFontMetricsService : IRollCallService, IRollCallStatsProvider
        {
            public bool IsRolling => false;
            public string CurrentName => string.Empty;
            public int NameCount => 0;
            public int TotalRosterCount => 0;
#pragma warning disable CS0067
            public event Action<string>? NameChanged;
#pragma warning restore CS0067
            public void LoadNames(IEnumerable<string> names) { }
            public void LoadRoster(IEnumerable<RosterEntry> entries) { }
            public RosterEntry[] GetRoster() => Array.Empty<RosterEntry>();
            public void StartRolling() { }
            public void StopRolling() { }
            public void CancelRolling() { }
            public void Dispose() { }

            public int TotalDrawCount => 0;
            public bool IsChenEasterEggEnabled => false;
            public string CurrentLessonId => string.Empty;
            public DrawScenario CurrentScenario => default;
            public bool DrawAndExcludeMode { get; set; }
            public int RemainingPoolCount => 0;
            public int TemporarilyExcludedCount => 0;
            public bool IsTemporarilyExcluded(string name) => false;
            public bool TemporarilyExclude(string name) => false;
            public int ResetTemporaryExclusions() => 0;
            public void ApplyFontMetricsFilter(FontMetricsFilterData filter) =>
                throw new InvalidOperationException("Simulated filter application failure.");
            public RosterEntry[] MergeVisibleEditsWithHiddenEntries(IEnumerable<RosterEntry> editedVisibleEntries) =>
                editedVisibleEntries.ToArray();
            public bool ApplyImportedRoster(IEnumerable<RosterEntry> importedEntries) => true;
            public LeaderboardItem[] GetLeaderboard() => Array.Empty<LeaderboardItem>();
            public DynamicWeightSnapshot ExportWeightState() => new DynamicWeightSnapshot();
            public void ImportWeightState(DynamicWeightSnapshot snapshot) { }
            public void ResetWeightState() { }
            public void ResetScenarioLearning() { }
            public void NotifyRosterSelectionEdit(int activeCount, int totalRosterCount, bool usedExcludeAll) { }
            public bool ToggleChenEasterEgg() => false;
            public void SetChenEasterEggEnabled(bool enabled) { }
            public bool BeginLesson(string lessonId, int drawTarget = 0) => false;
            public bool EndLesson(string? lessonId = null) => false;
        }
    }
}
