using System;
using System.Collections.Generic;

namespace RollCallCore
{
    /// <summary>
    /// Automatically inferred classroom draw scenario.
    /// </summary>
    public enum DrawScenario
    {
        NormalClass = 0,
        SmallPoolSubset = 1,
        RapidBurst = 2
    }

    /// <summary>
    /// Persisted online-learning prototype state for adaptive scenario recognition.
    /// Survives app restarts and Leaderboard draw-count resets; reset explicitly via
    /// <see cref="IRollCallStatsProvider.ResetScenarioLearning"/>.
    /// </summary>
    public sealed class ScenarioLearningState
    {
        public const double DefaultNormalIntervalSec = 90.0;
        public const double DefaultBurstIntervalSec = 12.0;
        public const double DefaultSmallPoolMaxCount = 10.0;
        public const double DefaultSmallPoolMaxRatio = 0.38;
        public const double DefaultNormalActiveRatio = 0.92;

        public double LearnedNormalIntervalSec { get; set; }
        public double LearnedBurstIntervalSec { get; set; }
        public double LearnedSmallPoolMaxCount { get; set; }
        public double LearnedSmallPoolMaxRatio { get; set; }
        public double LearnedNormalActiveRatio { get; set; }

        public int NormalObservations { get; set; }
        public int SmallPoolObservations { get; set; }
        public int BurstObservations { get; set; }

        public DrawScenario CurrentScenario { get; set; }
        public double NormalConfidence { get; set; }
        public double SmallPoolConfidence { get; set; }
        public double BurstConfidence { get; set; }

        public DateTime? LastDrawUtc { get; set; }
        public int BurstStreakCount { get; set; }
        public double RecentRosterEditBoost { get; set; }

        public ScenarioLearningState()
        {
            LearnedNormalIntervalSec = DefaultNormalIntervalSec;
            LearnedBurstIntervalSec = DefaultBurstIntervalSec;
            LearnedSmallPoolMaxCount = DefaultSmallPoolMaxCount;
            LearnedSmallPoolMaxRatio = DefaultSmallPoolMaxRatio;
            LearnedNormalActiveRatio = DefaultNormalActiveRatio;
            NormalObservations = 0;
            SmallPoolObservations = 0;
            BurstObservations = 0;
            CurrentScenario = DrawScenario.NormalClass;
            NormalConfidence = 1.0;
            SmallPoolConfidence = 0.0;
            BurstConfidence = 0.0;
            LastDrawUtc = null;
            BurstStreakCount = 0;
            RecentRosterEditBoost = 0.0;
        }

        public ScenarioLearningState Clone()
        {
            return new ScenarioLearningState
            {
                LearnedNormalIntervalSec = Clamp(LearnedNormalIntervalSec, 25.0, 600.0, DefaultNormalIntervalSec),
                LearnedBurstIntervalSec = Clamp(LearnedBurstIntervalSec, 3.0, 35.0, DefaultBurstIntervalSec),
                LearnedSmallPoolMaxCount = Clamp(LearnedSmallPoolMaxCount, 4.0, 16.0, DefaultSmallPoolMaxCount),
                LearnedSmallPoolMaxRatio = Clamp(LearnedSmallPoolMaxRatio, 0.15, 0.60, DefaultSmallPoolMaxRatio),
                LearnedNormalActiveRatio = Clamp(LearnedNormalActiveRatio, 0.65, 1.0, DefaultNormalActiveRatio),
                NormalObservations = NormalObservations < 0 ? 0 : NormalObservations,
                SmallPoolObservations = SmallPoolObservations < 0 ? 0 : SmallPoolObservations,
                BurstObservations = BurstObservations < 0 ? 0 : BurstObservations,
                CurrentScenario = Enum.IsDefined(typeof(DrawScenario), CurrentScenario)
                    ? CurrentScenario
                    : DrawScenario.NormalClass,
                NormalConfidence = Clamp(NormalConfidence, 0.0, 1.0, 1.0),
                SmallPoolConfidence = Clamp(SmallPoolConfidence, 0.0, 1.0, 0.0),
                BurstConfidence = Clamp(BurstConfidence, 0.0, 1.0, 0.0),
                LastDrawUtc = LastDrawUtc,
                BurstStreakCount = BurstStreakCount < 0 ? 0 : Math.Min(BurstStreakCount, 50),
                RecentRosterEditBoost = Clamp(RecentRosterEditBoost, 0.0, 1.0, 0.0)
            };
        }

        private static double Clamp(double value, double min, double max, double fallback)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return fallback;
            }

            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }

    /// <summary>
    /// Smooth strategy modulation factors produced by <see cref="AdaptiveScenarioRecognizer"/>
    /// for a single draw evaluation.
    /// </summary>
    public sealed class ScenarioStrategyModulation
    {
        public static readonly ScenarioStrategyModulation NormalDefault = new ScenarioStrategyModulation(
            DrawScenario.NormalClass,
            1.0,
            0.0,
            0.0,
            DynamicWeightEngine.BalanceStrengthBeta,
            DynamicWeightEngine.PerturbationRatio,
            0.0,
            1.0,
            1.0);

        public DrawScenario DominantScenario { get; }
        public double NormalConfidence { get; }
        public double SmallPoolConfidence { get; }
        public double BurstConfidence { get; }

        public double EffectiveBalanceBeta { get; }
        public double EffectivePerturbationRatio { get; }
        public double LocalSubsetPenaltyStrength { get; }
        public double BurstRepeatPenaltyFactor { get; }
        public double CwjCoverageScale { get; }

        public ScenarioStrategyModulation(
            DrawScenario dominantScenario,
            double normalConfidence,
            double smallPoolConfidence,
            double burstConfidence,
            double effectiveBalanceBeta,
            double effectivePerturbationRatio,
            double localSubsetPenaltyStrength,
            double burstRepeatPenaltyFactor,
            double cwjCoverageScale)
        {
            DominantScenario = dominantScenario;
            NormalConfidence = normalConfidence;
            SmallPoolConfidence = smallPoolConfidence;
            BurstConfidence = burstConfidence;
            EffectiveBalanceBeta = effectiveBalanceBeta;
            EffectivePerturbationRatio = effectivePerturbationRatio;
            LocalSubsetPenaltyStrength = localSubsetPenaltyStrength;
            BurstRepeatPenaltyFactor = burstRepeatPenaltyFactor;
            CwjCoverageScale = cwjCoverageScale;
        }
    }

    /// <summary>
    /// Silent background online-learning scenario recognizer.
    /// Infers NormalClass vs SmallPoolSubset vs RapidBurst from active pool size/ratio,
    /// roster edit signals (e.g. Exclude-All followed by manual subset picking), and draw
    /// cadence intervals, continuously adapting class-specific prototypes via persisted EMA.
    /// </summary>
    public sealed class AdaptiveScenarioRecognizer
    {
        private const double MinHumanBurstIntervalSec = 0.35;
        private const double ActivationDeadZone = 0.08;

        private ScenarioLearningState _state = new ScenarioLearningState();

        public ScenarioLearningState ExportState()
        {
            return _state.Clone();
        }

        public void ImportState(ScenarioLearningState state)
        {
            _state = state != null ? state.Clone() : new ScenarioLearningState();
        }

        public void ResetLearning()
        {
            _state = new ScenarioLearningState();
        }

        /// <summary>
        /// Clears transient session cadence (last draw timestamp, burst streak, edit hint)
        /// while preserving all learned EMA prototypes and observation counts.
        /// Used when clearing Leaderboard draw records.
        /// </summary>
        public void ResetTransientCadence()
        {
            _state.LastDrawUtc = null;
            _state.BurstStreakCount = 0;
            _state.RecentRosterEditBoost = 0.0;
            _state.CurrentScenario = DrawScenario.NormalClass;
            _state.NormalConfidence = 1.0;
            _state.SmallPoolConfidence = 0.0;
            _state.BurstConfidence = 0.0;
        }

        public DrawScenario CurrentScenario => _state.CurrentScenario;

        /// <summary>
        /// Feeds roster manager editing actions (especially Exclude-All -> selective picking)
        /// into the scenario recognizer so SmallPoolSubset activates immediately on draw #1.
        /// </summary>
        public void NotifyRosterEdit(int activeCount, int totalRosterCount, bool usedExcludeAll)
        {
            int denom = Math.Max(activeCount, totalRosterCount);
            double ratio = denom > 0 ? (double)activeCount / denom : 1.0;

            if (activeCount >= 2 && denom > activeCount)
            {
                bool isSmallSubset = activeCount <= _state.LearnedSmallPoolMaxCount * 1.25 ||
                                     ratio <= _state.LearnedSmallPoolMaxRatio * 1.15;
                if (usedExcludeAll && isSmallSubset)
                {
                    _state.RecentRosterEditBoost = 1.0;
                    _state.CurrentScenario = DrawScenario.SmallPoolSubset;
                    _state.SmallPoolConfidence = 0.92;
                    _state.NormalConfidence = 0.08;
                    _state.BurstConfidence = 0.0;
                    return;
                }

                if (ratio <= _state.LearnedSmallPoolMaxRatio && activeCount <= 16)
                {
                    _state.RecentRosterEditBoost = Math.Max(_state.RecentRosterEditBoost, 0.72);
                    return;
                }
            }

            if (ratio >= 0.75)
            {
                _state.RecentRosterEditBoost = 0.0;
                if (_state.CurrentScenario == DrawScenario.SmallPoolSubset)
                {
                    _state.CurrentScenario = DrawScenario.NormalClass;
                    _state.NormalConfidence = 1.0;
                    _state.SmallPoolConfidence = 0.0;
                    _state.BurstConfidence = 0.0;
                }
            }
        }

        /// <summary>
        /// Pure read-only evaluation of current scenario posterior and smooth strategy modulation.
        /// </summary>
        public ScenarioStrategyModulation Evaluate(int activeCount, int totalRosterCount, DateTime nowUtc)
        {
            if (activeCount <= 1)
            {
                return ScenarioStrategyModulation.NormalDefault;
            }

            int denom = Math.Max(activeCount, totalRosterCount);
            double activeRatio = denom > 0 ? (double)activeCount / denom : 1.0;
            double dtSeconds = _state.LastDrawUtc.HasValue
                ? (nowUtc - _state.LastDrawUtc.Value).TotalSeconds
                : -1.0;

            double burstThreshold = Math.Max(8.0, _state.LearnedBurstIntervalSec * 1.65);
            double calmPauseThreshold = Math.Max(45.0, _state.LearnedBurstIntervalSec * 2.60);
            bool isRapidInterval = dtSeconds >= MinHumanBurstIntervalSec && dtSeconds <= burstThreshold;
            bool isCalmPause = dtSeconds < 0.0 || dtSeconds > calmPauseThreshold;

            // 1. Log-evidence for NormalClass
            double ratioDiffNormal = Math.Max(0.0, _state.LearnedNormalActiveRatio - activeRatio);
            double scoreNormal = 1.40 - 3.20 * ratioDiffNormal;
            if (dtSeconds >= burstThreshold || dtSeconds < 0.0)
            {
                scoreNormal += 0.90;
            }
            else if (dtSeconds < MinHumanBurstIntervalSec)
            {
                // Synthetic zero-dt loops stay in NormalClass unless SmallPoolSubset applies.
                scoreNormal += 0.90;
            }

            // 2. Log-evidence for SmallPoolSubset (requires genuine subset of larger roster or edit boost)
            double scoreSmallPool = -9.0;
            bool hasSubsetContext = denom > activeCount || _state.RecentRosterEditBoost > 0.10;
            if (hasSubsetContext && activeCount >= 2)
            {
                double maxRatio = _state.LearnedSmallPoolMaxRatio;
                double maxCount = _state.LearnedSmallPoolMaxCount;

                double ratioEvidence = (maxRatio - activeRatio) / Math.Max(0.08, maxRatio * 0.45);
                double countEvidence = (maxCount - activeCount) / Math.Max(2.0, maxCount * 0.35);

                // Clamp individual evidence terms so Softmax stays smooth and well-conditioned.
                ratioEvidence = Math.Max(-3.5, Math.Min(3.5, ratioEvidence));
                countEvidence = Math.Max(-3.5, Math.Min(3.5, countEvidence));

                scoreSmallPool = 0.25 + 1.35 * ratioEvidence + 1.05 * countEvidence + 3.80 * _state.RecentRosterEditBoost;

                // If user restored almost the whole roster (>75%), suppress small-pool strongly.
                if (activeRatio >= 0.75)
                {
                    scoreSmallPool = -9.0;
                }
            }

            // 3. Log-evidence for RapidBurst (short human-cadence consecutive draws)
            double scoreBurst = -9.0;
            if (isRapidInterval && !isCalmPause)
            {
                double speedRatio = (burstThreshold - dtSeconds) / Math.Max(1.0, burstThreshold);
                int effectiveStreak = _state.BurstStreakCount + 1;
                // Require either a 2nd+ rapid draw in a row or a very fast consecutive draw (< 0.75 * learned burst).
                if (effectiveStreak >= 2 || dtSeconds <= _state.LearnedBurstIntervalSec * 0.85)
                {
                    scoreBurst = 0.65 + 2.40 * speedRatio + Math.Min(2.40, 0.75 * effectiveStreak);
                }
                else
                {
                    scoreBurst = -0.35 + 1.40 * speedRatio;
                }
            }

            // Softmax normalization
            double maxScore = Math.Max(scoreNormal, Math.Max(scoreSmallPool, scoreBurst));
            double eNormal = Math.Exp(scoreNormal - maxScore);
            double eSmall = Math.Exp(scoreSmallPool - maxScore);
            double eBurst = Math.Exp(scoreBurst - maxScore);
            double sum = eNormal + eSmall + eBurst;

            double pNormal = eNormal / sum;
            double pSmall = eSmall / sum;
            double pBurst = eBurst / sum;

            // Dead-zone snap so pure NormalClass retains exact baseline dynamic-weight constants
            double mSmall = pSmall < ActivationDeadZone ? 0.0 : pSmall;
            double mBurst = pBurst < ActivationDeadZone ? 0.0 : pBurst;
            double mNormal = Math.Max(0.0, 1.0 - mSmall - mBurst);
            double mSum = mNormal + mSmall + mBurst;
            if (mSum > 0.0)
            {
                mNormal /= mSum;
                mSmall /= mSum;
                mBurst /= mSum;
            }
            else
            {
                mNormal = 1.0;
                mSmall = 0.0;
                mBurst = 0.0;
            }

            DrawScenario dominant = DrawScenario.NormalClass;
            if (mSmall >= mNormal && mSmall >= mBurst && mSmall > 0.0)
            {
                dominant = DrawScenario.SmallPoolSubset;
            }
            else if (mBurst >= mNormal && mBurst > mSmall && mBurst > 0.0)
            {
                dominant = DrawScenario.RapidBurst;
            }

            double effectiveBeta = DynamicWeightEngine.BalanceStrengthBeta * mNormal
                + 0.05 * mSmall
                + 0.25 * mBurst;
            double effectivePerturb = DynamicWeightEngine.PerturbationRatio * mNormal
                + 0.22 * mSmall
                + 0.28 * mBurst;
            double localSubsetStrength = 4.20 * mSmall;
            double burstRepeatFactor = Math.Max(0.06, 1.0 - 0.94 * mBurst);
            double cwjScale = Math.Max(0.0, Math.Min(1.0, 1.0 - 0.90 * mSmall - 0.65 * mBurst));

            return new ScenarioStrategyModulation(
                dominant,
                mNormal,
                mSmall,
                mBurst,
                effectiveBeta,
                effectivePerturb,
                localSubsetStrength,
                burstRepeatFactor,
                cwjScale);
        }

        /// <summary>
        /// Records a completed valid draw, updating burst streak, edit-hint decay,
        /// and online EMA prototypes for future sessions.
        /// </summary>
        public ScenarioStrategyModulation ObserveDraw(int activeCount, int totalRosterCount, DateTime nowUtc)
        {
            ScenarioStrategyModulation modulation = Evaluate(activeCount, totalRosterCount, nowUtc);

            int denom = Math.Max(activeCount, totalRosterCount);
            double activeRatio = denom > 0 ? (double)activeCount / denom : 1.0;
            double dtSeconds = _state.LastDrawUtc.HasValue
                ? (nowUtc - _state.LastDrawUtc.Value).TotalSeconds
                : -1.0;

            double burstThreshold = Math.Max(8.0, _state.LearnedBurstIntervalSec * 1.65);
            double calmPauseThreshold = Math.Max(45.0, _state.LearnedBurstIntervalSec * 2.60);

            if (dtSeconds >= MinHumanBurstIntervalSec && dtSeconds <= burstThreshold)
            {
                _state.BurstStreakCount = Math.Min(50, _state.BurstStreakCount + 1);
            }
            else if (dtSeconds < 0.0 || dtSeconds > calmPauseThreshold)
            {
                _state.BurstStreakCount = 0;
            }

            // Online EMA prototype learning on confident draws
            if (modulation.NormalConfidence >= 0.70)
            {
                _state.NormalObservations++;
                if (dtSeconds >= 25.0 && dtSeconds <= 600.0)
                {
                    _state.LearnedNormalIntervalSec = Clamp(
                        Ema(_state.LearnedNormalIntervalSec, dtSeconds, 0.12),
                        25.0,
                        600.0);
                }

                if (denom > 0 && activeRatio >= 0.60)
                {
                    _state.LearnedNormalActiveRatio = Clamp(
                        Ema(_state.LearnedNormalActiveRatio, activeRatio, 0.10),
                        0.65,
                        1.0);
                }
            }
            else if (modulation.SmallPoolConfidence >= 0.65)
            {
                _state.SmallPoolObservations++;
                double targetMaxCount = Math.Max(4.0, Math.Min(16.0, activeCount + 2.0));
                _state.LearnedSmallPoolMaxCount = Clamp(
                    Ema(_state.LearnedSmallPoolMaxCount, targetMaxCount, 0.12),
                    4.0,
                    16.0);

                if (denom > activeCount)
                {
                    double targetMaxRatio = Math.Min(0.60, activeRatio + 0.12);
                    _state.LearnedSmallPoolMaxRatio = Clamp(
                        Ema(_state.LearnedSmallPoolMaxRatio, targetMaxRatio, 0.12),
                        0.15,
                        0.60);
                }
            }
            else if (modulation.BurstConfidence >= 0.65)
            {
                _state.BurstObservations++;
                if (dtSeconds >= 0.5 && dtSeconds <= 35.0)
                {
                    double targetBurst = Math.Max(4.0, Math.Min(35.0, dtSeconds * 1.25));
                    _state.LearnedBurstIntervalSec = Clamp(
                        Ema(_state.LearnedBurstIntervalSec, targetBurst, 0.15),
                        3.0,
                        35.0);
                }
            }

            // Decay roster edit boost gently while active subset remains small; clear on full roster
            if (activeRatio >= 0.75)
            {
                _state.RecentRosterEditBoost = 0.0;
            }
            else if (_state.RecentRosterEditBoost > 0.0)
            {
                _state.RecentRosterEditBoost *= 0.85;
                if (_state.RecentRosterEditBoost < 0.02)
                {
                    _state.RecentRosterEditBoost = 0.0;
                }
            }

            _state.CurrentScenario = modulation.DominantScenario;
            _state.NormalConfidence = modulation.NormalConfidence;
            _state.SmallPoolConfidence = modulation.SmallPoolConfidence;
            _state.BurstConfidence = modulation.BurstConfidence;
            _state.LastDrawUtc = nowUtc;

            return modulation;
        }

        public bool IsCalmPause(DateTime nowUtc)
        {
            if (!_state.LastDrawUtc.HasValue)
            {
                return true;
            }

            double dtSeconds = (nowUtc - _state.LastDrawUtc.Value).TotalSeconds;
            double calmPauseThreshold = Math.Max(45.0, _state.LearnedBurstIntervalSec * 2.60);
            return dtSeconds < 0.0 || dtSeconds > calmPauseThreshold;
        }

        private static double Ema(double current, double observation, double alpha)
        {
            return (1.0 - alpha) * current + alpha * observation;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
