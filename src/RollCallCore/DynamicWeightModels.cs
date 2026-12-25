using System;
using System.Collections.Generic;

namespace RollCallCore
{
    public sealed class StudentDrawRecord
    {
        public string Name { get; set; }
        public int DrawCount { get; set; }
        public double EffectiveCountOffset { get; set; }
        public int LastDrawRound { get; set; }
        public DateTime? LastDrawUtc { get; set; }

        public StudentDrawRecord()
        {
            Name = string.Empty;
            LastDrawRound = -1;
        }

        public StudentDrawRecord(
            string name,
            int drawCount = 0,
            double effectiveCountOffset = 0.0,
            int lastDrawRound = -1,
            DateTime? lastDrawUtc = null)
        {
            Name = name ?? string.Empty;
            DrawCount = drawCount < 0 ? 0 : drawCount;
            EffectiveCountOffset = double.IsNaN(effectiveCountOffset) || double.IsInfinity(effectiveCountOffset)
                ? 0.0
                : Math.Max(0.0, effectiveCountOffset);
            LastDrawRound = lastDrawRound < -1 ? -1 : lastDrawRound;
            LastDrawUtc = lastDrawUtc;
        }

        public StudentDrawRecord Clone()
        {
            return new StudentDrawRecord(Name, DrawCount, EffectiveCountOffset, LastDrawRound, LastDrawUtc);
        }
    }

    /// <summary>
    /// Per-lesson coverage tracking state for the unified CWJ dynamic weight engine.
    /// </summary>
    public sealed class LessonState
    {
        public string LessonId { get; set; }
        public int TotalDrawCount { get; set; }
        public bool CwjHasBeenSelected { get; set; }
        public int CwjMissCount { get; set; }
        /// <summary>
        /// Explicit draw target for this lesson. Values &lt;= 0 delegate to the engine's
        /// EMA-learned lesson draw target.
        /// </summary>
        public int LessonDrawTarget { get; set; }
        public bool IsActive { get; set; }

        public LessonState()
        {
            LessonId = string.Empty;
            TotalDrawCount = 0;
            CwjHasBeenSelected = false;
            CwjMissCount = 0;
            LessonDrawTarget = 0;
            IsActive = false;
        }

        public LessonState Clone()
        {
            return new LessonState
            {
                LessonId = LessonId ?? string.Empty,
                TotalDrawCount = TotalDrawCount < 0 ? 0 : TotalDrawCount,
                CwjHasBeenSelected = CwjHasBeenSelected,
                CwjMissCount = CwjMissCount < 0 ? 0 : CwjMissCount,
                LessonDrawTarget = LessonDrawTarget < 0 ? 0 : LessonDrawTarget,
                IsActive = IsActive
            };
        }
    }

    /// <summary>
    /// Persisted toggle state for the CWJ dynamic weight mechanism.
    /// Legacy v1 fixed-probability fields have been removed from runtime state and are safely
    /// ignored during v1 -&gt; v2 snapshot migration.
    /// </summary>
    public sealed class ChenEasterEggState
    {
        public bool IsEnabled { get; set; }

        public ChenEasterEggState()
        {
            IsEnabled = true;
        }

        public ChenEasterEggState Clone()
        {
            return new ChenEasterEggState
            {
                IsEnabled = IsEnabled
            };
        }
    }

    public sealed class DynamicWeightSnapshot
    {
        public const int CurrentVersion = 3;

        public int Version { get; set; }
        public int TotalDraws { get; set; }
        public string LastSelectedName { get; set; }
        public List<string> RecentDraws { get; set; }
        public ChenEasterEggState ChenState { get; set; }
        public LessonState LessonState { get; set; }
        public ScenarioLearningState ScenarioState { get; set; }
        public double LearnedLessonDrawTarget { get; set; }
        public int CompletedLessonCount { get; set; }
        public List<StudentDrawRecord> Students { get; set; }

        public DynamicWeightSnapshot()
        {
            Version = CurrentVersion;
            TotalDraws = 0;
            LastSelectedName = string.Empty;
            RecentDraws = new List<string>();
            ChenState = new ChenEasterEggState();
            LessonState = new LessonState();
            ScenarioState = new ScenarioLearningState();
            LearnedLessonDrawTarget = CwjDynamicWeightConfig.Default.DefaultLessonDrawTarget;
            CompletedLessonCount = 0;
            Students = new List<StudentDrawRecord>();
        }
    }

    public sealed class LeaderboardItem
    {
        public int Rank { get; }
        public string Name { get; }
        public int DrawCount { get; }
        public bool IsExcluded { get; }
        public DateTime? LastDrawUtc { get; }

        public LeaderboardItem(int rank, string name, int drawCount, bool isExcluded, DateTime? lastDrawUtc)
        {
            Rank = rank;
            Name = name ?? string.Empty;
            DrawCount = drawCount < 0 ? 0 : drawCount;
            IsExcluded = isExcluded;
            LastDrawUtc = lastDrawUtc;
        }
    }

    public sealed class CandidateProbability
    {
        public string Name { get; }
        public double BaseProbability { get; }
        public double TimePerturbation { get; }
        public double RecentPenaltyA { get; }
        public double GapBonusB { get; }
        public double FrequencyPenaltyC { get; }
        public double MidTermMultiplierN { get; }
        public double CooldownFactor { get; }
        public double BalanceMultiplier { get; }
        public double CwjCoverageMultiplier { get; }
        public double CwjFairnessMultiplier { get; }
        public double FinalProbability { get; }

        public CandidateProbability(
            string name,
            double baseProbability,
            double timePerturbation,
            double recentPenaltyA,
            double gapBonusB,
            double frequencyPenaltyC,
            double finalProbability,
            double midTermMultiplierN = 1.0,
            double cooldownFactor = 1.0,
            double balanceMultiplier = 1.0,
            double cwjCoverageMultiplier = 1.0,
            double cwjFairnessMultiplier = 1.0)
        {
            Name = name ?? string.Empty;
            BaseProbability = baseProbability;
            TimePerturbation = timePerturbation;
            RecentPenaltyA = recentPenaltyA;
            GapBonusB = gapBonusB;
            FrequencyPenaltyC = frequencyPenaltyC;
            MidTermMultiplierN = midTermMultiplierN;
            CooldownFactor = cooldownFactor;
            BalanceMultiplier = balanceMultiplier;
            CwjCoverageMultiplier = cwjCoverageMultiplier;
            CwjFairnessMultiplier = cwjFairnessMultiplier;
            FinalProbability = finalProbability;
        }
    }
}
