using System;
using System.Collections.Generic;

namespace RollCallCore
{
    public interface IRollCallService : IDisposable
    {
        bool IsRolling { get; }
        int NameCount { get; }
        int TotalRosterCount { get; }
        void LoadNames(IEnumerable<string> names);
        void LoadRoster(IEnumerable<RosterEntry> entries);
        RosterEntry[] GetRoster();
        void StartRolling();
        void StopRolling();
        void CancelRolling();
        string CurrentName { get; }
        event Action<string> NameChanged;
    }

    public interface IRollCallStatsProvider
    {
        int TotalDrawCount { get; }
        bool IsChenEasterEggEnabled { get; }
        string CurrentLessonId { get; }
        DrawScenario CurrentScenario { get; }
        bool DrawAndExcludeMode { get; set; }
        int RemainingPoolCount { get; }
        int TemporarilyExcludedCount { get; }
        bool IsTemporarilyExcluded(string name);
        bool TemporarilyExclude(string name);
        int ResetTemporaryExclusions();
        void ApplyFontMetricsFilter(FontMetricsFilterData filter);
        RosterEntry[] MergeVisibleEditsWithHiddenEntries(IEnumerable<RosterEntry> editedVisibleEntries);
        bool ApplyImportedRoster(IEnumerable<RosterEntry> importedEntries);
        LeaderboardItem[] GetLeaderboard();
        DynamicWeightSnapshot ExportWeightState();
        void ImportWeightState(DynamicWeightSnapshot snapshot);
        void ResetWeightState();
        void ResetScenarioLearning();
        void NotifyRosterSelectionEdit(int activeCount, int totalRosterCount, bool usedExcludeAll);
        bool ToggleChenEasterEgg();
        void SetChenEasterEggEnabled(bool enabled);
        bool BeginLesson(string lessonId, int drawTarget = 0);
        bool EndLesson(string lessonId = null);
    }
}