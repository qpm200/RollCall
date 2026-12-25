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

    public sealed class ChenEasterEggState
    {
        public const double BaseProbability = 0.05;
        public const double MinProbability = 0.02;
        public const double MaxProbability = 0.10;
        public const double MissIncrement = 0.02;
        public const int BoostMissThreshold = 6;
        public static readonly TimeSpan CooldownRecoveryDuration = TimeSpan.FromMinutes(10);

        public bool IsEnabled { get; set; }
        public double CurrentProbability { get; set; }
        public int ConsecutiveMisses { get; set; }
        public DateTime? LastHitUtc { get; set; }

        public ChenEasterEggState()
        {
            IsEnabled = true;
            CurrentProbability = BaseProbability;
            ConsecutiveMisses = 0;
            LastHitUtc = null;
        }

        public ChenEasterEggState Clone()
        {
            return new ChenEasterEggState
            {
                IsEnabled = IsEnabled,
                CurrentProbability = CurrentProbability,
                ConsecutiveMisses = ConsecutiveMisses,
                LastHitUtc = LastHitUtc
            };
        }
    }

    public sealed class DynamicWeightSnapshot
    {
        public const int CurrentVersion = 1;

        public int Version { get; set; }
        public int TotalDraws { get; set; }
        public string LastSelectedName { get; set; }
        public List<string> RecentDraws { get; set; }
        public ChenEasterEggState ChenState { get; set; }
        public List<StudentDrawRecord> Students { get; set; }

        public DynamicWeightSnapshot()
        {
            Version = CurrentVersion;
            TotalDraws = 0;
            LastSelectedName = string.Empty;
            RecentDraws = new List<string>();
            ChenState = new ChenEasterEggState();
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
            double balanceMultiplier = 1.0)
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
            FinalProbability = finalProbability;
        }
    }
}
