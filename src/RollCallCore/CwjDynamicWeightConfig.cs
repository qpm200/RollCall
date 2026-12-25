using System;

namespace RollCallCore
{
    public enum CwjCoverageCurve
    {
        Linear = 0,
        Power = 1,
        Exponential = 2
    }

    public enum CwjFairnessBaseline
    {
        Median = 0,
        Mean = 1
    }

    public enum CwjSuppressionMode
    {
        Soft = 0,
        HardCap = 1
    }

    /// <summary>
    /// Centralized, immutable-style parameter set for the unified CWJ dynamic weight mechanism.
    /// Defaults are calibrated via multi-objective Pareto optimization and 32-seed independent
    /// verification for the low-profile target (CWJ long-term ratio &lt; 1.5x, 38-student 10-draw
    /// per-lesson coverage ~30%-40%, near-zero impact on global SD and entropy).
    /// </summary>
    public sealed class CwjDynamicWeightConfig
    {
        public static readonly CwjDynamicWeightConfig Default = new CwjDynamicWeightConfig();

        /// <summary>Short-term rolling window size N (measured in valid draws).</summary>
        public int CwjFairnessWindow { get; set; }

        /// <summary>Baseline statistic for computing CWJ short-term lead D (Median vs Mean).</summary>
        public CwjFairnessBaseline CwjFairnessBaseline { get; set; }

        /// <summary>Suppression mode: Soft exponential decay (default) or HardCap (benchmark alternative).</summary>
        public CwjSuppressionMode CwjSuppressionMode { get; set; }

        /// <summary>Allowed short-term lead d_0 before suppression activates.</summary>
        public double CwjAllowedLead { get; set; }

        /// <summary>Hard lead threshold used only when CwjSuppressionMode == HardCap or Mode B fairness guard.</summary>
        public double CwjHardLeadLimit { get; set; }

        /// <summary>Exponential suppression strength alpha in F(D) = max(floor, exp(-alpha * max(0, D - d_0))).</summary>
        public double CwjSuppressionStrength { get; set; }

        /// <summary>Lower bound floor for soft suppression so weights remain positive and finite.</summary>
        public double CwjSuppressionFloor { get; set; }

        /// <summary>Coverage compensation strength gamma in R(u) = 1 + gamma * curve(u).</summary>
        public double CwjCoverageStrength { get; set; }

        /// <summary>Coverage compensation curve shape (Linear / Power / Exponential).</summary>
        public CwjCoverageCurve CwjCoverageCurve { get; set; }

        /// <summary>Curve shape exponent q (for Power) or rate k (for Exponential).</summary>
        public double CwjCoverageExponent { get; set; }

        /// <summary>Maximum allowed coverage multiplier R_max so compensation never overrides equilibrium infinitely.</summary>
        public double CwjCoverageCap { get; set; }

        /// <summary>Target per-lesson CWJ coverage rate (documentation / optimization reference).</summary>
        public double CwjCoverageTarget { get; set; }

        /// <summary>
        /// False = Mode A (pure dynamic-weight soft coverage, default).
        /// True = Mode B (conditional strict coverage on the final draw of a lesson when fairness allows).
        /// </summary>
        public bool CwjStrictCoverage { get; set; }

        /// <summary>Cold-start prior for expected draws per lesson before EMA learning converges.</summary>
        public double DefaultLessonDrawTarget { get; set; }

        /// <summary>Lower clamp bound for EMA-learned lesson draw target.</summary>
        public double MinLessonDrawTarget { get; set; }

        /// <summary>Upper clamp bound for EMA-learned lesson draw target.</summary>
        public double MaxLessonDrawTarget { get; set; }

        /// <summary>EMA learning rate lambda when updating LearnedLessonDrawTarget after a completed lesson.</summary>
        public double LessonTargetEmaAlpha { get; set; }

        public CwjDynamicWeightConfig()
        {
            // Calibrated via Stage 6 Pareto optimization (16 train seeds 1001..1016) and verified on
            // 32 independent seeds (20001..20032 CRN + 50001..50032 non-CRN) for the low-profile target:
            //   W30-d0.5-a1.6-Pow2-g58 (38-student 10-draw: Cov=35.89%, Ratio=1.366x, H=0.99948, P95Lead=1.211).
            CwjFairnessWindow = 30;
            CwjFairnessBaseline = CwjFairnessBaseline.Mean;
            CwjSuppressionMode = CwjSuppressionMode.Soft;
            CwjAllowedLead = 0.50;
            CwjHardLeadLimit = 1.50;
            CwjSuppressionStrength = 1.60;
            CwjSuppressionFloor = 0.08;
            CwjCoverageStrength = 58.0;
            CwjCoverageCurve = CwjCoverageCurve.Power;
            CwjCoverageExponent = 2.0;
            CwjCoverageCap = 62.0;
            CwjCoverageTarget = 0.35;
            CwjStrictCoverage = false;
            DefaultLessonDrawTarget = 10.0;
            MinLessonDrawTarget = 3.0;
            MaxLessonDrawTarget = 40.0;
            LessonTargetEmaAlpha = 0.25;
        }

        public CwjDynamicWeightConfig Clone()
        {
            return new CwjDynamicWeightConfig
            {
                CwjFairnessWindow = CwjFairnessWindow,
                CwjFairnessBaseline = CwjFairnessBaseline,
                CwjSuppressionMode = CwjSuppressionMode,
                CwjAllowedLead = CwjAllowedLead,
                CwjHardLeadLimit = CwjHardLeadLimit,
                CwjSuppressionStrength = CwjSuppressionStrength,
                CwjSuppressionFloor = CwjSuppressionFloor,
                CwjCoverageStrength = CwjCoverageStrength,
                CwjCoverageCurve = CwjCoverageCurve,
                CwjCoverageExponent = CwjCoverageExponent,
                CwjCoverageCap = CwjCoverageCap,
                CwjCoverageTarget = CwjCoverageTarget,
                CwjStrictCoverage = CwjStrictCoverage,
                DefaultLessonDrawTarget = DefaultLessonDrawTarget,
                MinLessonDrawTarget = MinLessonDrawTarget,
                MaxLessonDrawTarget = MaxLessonDrawTarget,
                LessonTargetEmaAlpha = LessonTargetEmaAlpha
            };
        }

        public CwjDynamicWeightConfig Sanitize()
        {
            var c = Clone();
            if (c.CwjFairnessWindow < 2) c.CwjFairnessWindow = 2;
            if (c.CwjFairnessWindow > 200) c.CwjFairnessWindow = 200;
            if (double.IsNaN(c.CwjAllowedLead) || double.IsInfinity(c.CwjAllowedLead) || c.CwjAllowedLead < 0.0) c.CwjAllowedLead = 0.0;
            if (double.IsNaN(c.CwjHardLeadLimit) || double.IsInfinity(c.CwjHardLeadLimit) || c.CwjHardLeadLimit < 0.5) c.CwjHardLeadLimit = 0.5;
            if (double.IsNaN(c.CwjSuppressionStrength) || double.IsInfinity(c.CwjSuppressionStrength) || c.CwjSuppressionStrength < 0.0) c.CwjSuppressionStrength = 0.0;
            if (double.IsNaN(c.CwjSuppressionFloor) || double.IsInfinity(c.CwjSuppressionFloor)) c.CwjSuppressionFloor = 0.08;
            if (c.CwjSuppressionFloor < 0.01) c.CwjSuppressionFloor = 0.01;
            if (c.CwjSuppressionFloor > 1.0) c.CwjSuppressionFloor = 1.0;
            if (double.IsNaN(c.CwjCoverageStrength) || double.IsInfinity(c.CwjCoverageStrength) || c.CwjCoverageStrength < 0.0) c.CwjCoverageStrength = 0.0;
            if (double.IsNaN(c.CwjCoverageExponent) || double.IsInfinity(c.CwjCoverageExponent) || c.CwjCoverageExponent <= 0.0) c.CwjCoverageExponent = 1.0;
            if (double.IsNaN(c.CwjCoverageCap) || double.IsInfinity(c.CwjCoverageCap) || c.CwjCoverageCap < 1.0) c.CwjCoverageCap = 1.0;
            if (double.IsNaN(c.CwjCoverageTarget) || double.IsInfinity(c.CwjCoverageTarget)) c.CwjCoverageTarget = 0.35;
            if (c.CwjCoverageTarget < 0.0) c.CwjCoverageTarget = 0.0;
            if (c.CwjCoverageTarget > 1.0) c.CwjCoverageTarget = 1.0;
            if (double.IsNaN(c.MinLessonDrawTarget) || double.IsInfinity(c.MinLessonDrawTarget) || c.MinLessonDrawTarget < 1.0) c.MinLessonDrawTarget = 1.0;
            if (double.IsNaN(c.MaxLessonDrawTarget) || double.IsInfinity(c.MaxLessonDrawTarget) || c.MaxLessonDrawTarget < c.MinLessonDrawTarget) c.MaxLessonDrawTarget = Math.Max(40.0, c.MinLessonDrawTarget);
            if (double.IsNaN(c.DefaultLessonDrawTarget) || double.IsInfinity(c.DefaultLessonDrawTarget)) c.DefaultLessonDrawTarget = 10.0;
            if (c.DefaultLessonDrawTarget < c.MinLessonDrawTarget) c.DefaultLessonDrawTarget = c.MinLessonDrawTarget;
            if (c.DefaultLessonDrawTarget > c.MaxLessonDrawTarget) c.DefaultLessonDrawTarget = c.MaxLessonDrawTarget;
            if (double.IsNaN(c.LessonTargetEmaAlpha) || double.IsInfinity(c.LessonTargetEmaAlpha)) c.LessonTargetEmaAlpha = 0.25;
            if (c.LessonTargetEmaAlpha < 0.01) c.LessonTargetEmaAlpha = 0.01;
            if (c.LessonTargetEmaAlpha > 1.0) c.LessonTargetEmaAlpha = 1.0;
            return c;
        }
    }
}
