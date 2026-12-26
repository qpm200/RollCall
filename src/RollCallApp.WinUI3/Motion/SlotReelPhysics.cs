using System;

namespace RollCallApp.WinUI3.Motion;

/// <summary>
/// Pure math &amp; physics blueprint shared 1:1 by MainWindow's 777 name-draw reels
/// and InstallerWindow's 0% -&gt; 10.0% -&gt; 100% progress reels.
/// </summary>
public static class SlotReelPhysics
{
    // Geometry & timing constants (1:1 match with approved prototypes)
    public const double NameCellHeight = 54.0;
    public const double NameSlotWidth = 54.0;
    public const double NameAsciiSlotWidth = 29.0;
    public const double NameMiddotSlotWidth = 22.0;
    public const int MaxRollingSlotCount = 20;
    public const double MinFitScale = 0.50;
    public const double LongNameMaxTotalStagger = 1.25;
    public const double FanOutStaggerStep = 0.026;
    public const double LongNameMorphDuration = 0.44;
    public const double LongNameSettleRatio = 0.85;

    public const double ProgressCellHeight = 124.0;
    public const double ProgressDigitWidth = 74.0;
    public const double ProgressDotWidth = 30.0;
    public const double ProgressPercentWidth = 66.0;

    public const double StartDuration = 0.34;
    public const double StartStagger = 0.045;
    public const double MergeDelay4To3 = 0.42;
    public const double SplitDelay2To3 = 0.36;
    public const double FusionDuration = 0.90;
    public const double FissionDuration = 0.88;
    public const double TwoCharFusionDelay = 0.46;
    public const double TwoCharFusionDuration = 0.86;
    public const double StopStagger = 0.38;

    public const double InstallerFissionDuration = 0.86;
    public const double InstallerFusionDuration = 0.84;
    public const double InstallerStopStagger = 0.28;

    public const double SpringZeta = 0.80;
    public const double SpringOmega = 9.2;
    public const double AccentFlashDuration = 0.28;
    public const double GroupBounceDuration = 0.34;
    public const double GroupBouncePeak = 0.045;

    // Developer easter egg ("开发者：陈消元") 7-slot compact geometry & collision choreography timing
    public const double DeveloperCompactScale = 29.0 / 35.0;
    public const double DeveloperCharSlotWidth = 42.0;
    public const double DeveloperColonSlotWidth = 24.0;
    public const double DeveloperDrawSpinDuration = 0.96;
    public const double DeveloperPauseBeforeShiftDuration = 0.20;
    public const double DeveloperShiftLeftDuration = 0.26;
    public const double DeveloperSlideInDelay = 0.06;
    public const double DeveloperSlideInDuration = 0.30;
    public const double DeveloperSlideStartOffset = 240.0;
    public const double DeveloperContactPenetrationX = 8.0;
    public const double DeveloperImpactSettleDuration = 0.48;
    public const double DeveloperSeparateDuration = 0.36;
    public const double DeveloperColonAppearDelay = 0.10;
    public const double DeveloperColonRollDuration = 0.26;
    public const double DeveloperHoldDurationSeconds = 5.0;
    public const double DeveloperRollBackSpinDuration = 0.56;

    public static readonly double[] CruiseSpeeds = new[] { 13.2, 14.5, 12.7, 13.9 };

    public static double ClassifySlotWidth(string grapheme)
    {
        if (string.IsNullOrEmpty(grapheme))
        {
            return NameSlotWidth;
        }

        if (grapheme.Length == 1)
        {
            char c = grapheme[0];
            if (char.IsWhiteSpace(c) || c is '·' or '•' or '・' or '.' or '-' or '—' or '\'' or '’' or ':' or '：')
            {
                return NameMiddotSlotWidth;
            }

            if (c <= 0x7E)
            {
                return NameAsciiSlotWidth;
            }
        }

        return NameSlotWidth;
    }

    public static bool IsNarrowAsciiGrapheme(string grapheme)
    {
        return !string.IsNullOrEmpty(grapheme) && grapheme.Length == 1 && grapheme[0] <= 0x7E;
    }

    public static double[] ComputeSlotWidths(ReadOnlySpan<string> graphemes)
    {
        double[] widths = new double[graphemes.Length];
        for (int i = 0; i < graphemes.Length; i++)
        {
            widths[i] = ClassifySlotWidth(graphemes[i]);
        }

        return widths;
    }

    public static double ComputeTotalWidth(ReadOnlySpan<double> widths)
    {
        double sum = 0.0;
        for (int i = 0; i < widths.Length; i++)
        {
            sum += widths[i];
        }

        return sum;
    }

    public static double ComputeFitScale(double totalNaturalWidth, double availableWidth)
    {
        if (!IsFiniteNumber(totalNaturalWidth) || !IsFiniteNumber(availableWidth) ||
            totalNaturalWidth <= 1.0 || availableWidth <= 1.0)
        {
            return 1.0;
        }

        if (totalNaturalWidth <= availableWidth)
        {
            return 1.0;
        }

        return Math.Max(MinFitScale, Math.Min(1.0, availableWidth / totalNaturalWidth));
    }

    public static double ComputeRevealStaggerStep(int slotCount)
    {
        if (slotCount <= 1)
        {
            return 0.0;
        }

        if (slotCount <= 4)
        {
            return StopStagger;
        }

        return Math.Min(StopStagger, LongNameMaxTotalStagger / (slotCount - 1));
    }

    public static double ComputeCruiseSpeed(int slotIndex)
    {
        int idx = Math.Max(0, slotIndex);
        if (idx < CruiseSpeeds.Length)
        {
            return CruiseSpeeds[idx];
        }

        double baseSpeed = CruiseSpeeds[idx % CruiseSpeeds.Length];
        double offset = (((idx / CruiseSpeeds.Length) % 3) - 1) * 0.35;
        return Math.Max(11.5, Math.Min(15.2, baseSpeed + offset));
    }

    public static (int X, int Y) ClampWindowPositionToWorkArea(
        int x,
        int y,
        int width,
        int height,
        int workX,
        int workY,
        int workWidth,
        int workHeight)
    {
        int safeW = Math.Max(1, width);
        int safeH = Math.Max(1, height);
        int maxX = Math.Max(workX, workX + workWidth - safeW);
        int maxY = Math.Max(workY, workY + workHeight - safeH);
        int clampedX = Math.Max(workX, Math.Min(maxX, x));
        int clampedY = Math.Max(workY, Math.Min(maxY, y));
        return (clampedX, clampedY);
    }

    public static double Clamp01(double value) => value <= 0.0 ? 0.0 : (value >= 1.0 ? 1.0 : value);

    public static double CubicBezier(double t, double x1, double y1, double x2, double y2)
    {
        if (t <= 0.0) return 0.0;
        if (t >= 1.0) return 1.0;

        double u = t;
        for (int i = 0; i < 6; i++)
        {
            double inv = 1.0 - u;
            double x = 3.0 * inv * inv * u * x1 + 3.0 * inv * u * u * x2 + u * u * u;
            double dx = 3.0 * inv * inv * x1 + 6.0 * inv * u * (x2 - x1) + 3.0 * u * u * (1.0 - x2);
            if (Math.Abs(dx) < 1e-6)
            {
                break;
            }

            u = Clamp01(u - (x - t) / dx);
        }

        double invFinal = 1.0 - u;
        return 3.0 * invFinal * invFinal * u * y1 + 3.0 * invFinal * u * u * y2 + u * u * u;
    }

    public static double MagneticMergeEase(double t) => CubicBezier(t, 0.52, 0.02, 0.25, 1.0);

    public static double FissionEase(double t) => CubicBezier(t, 0.28, 0.02, 0.20, 1.0);

    public static double FluentEase(double t) => CubicBezier(t, 0.1, 0.9, 0.2, 1.0);

    public static double Smoothstep(double edge0, double edge1, double x)
    {
        if (Math.Abs(edge1 - edge0) < 1e-9)
        {
            return x >= edge1 ? 1.0 : 0.0;
        }

        double t = Clamp01((x - edge0) / (edge1 - edge0));
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>
    /// Computes C1-continuous cubic inhale (slight upward anticipation) and acceleration to cruise velocity.
    /// </summary>
    public static (double DeltaCells, double VelocityCellsPerSec) EvaluateInhale(double u, double cruiseSpeed)
    {
        double clampedU = Clamp01(u);
        const double uMin = 0.39;
        double totalV = cruiseSpeed * StartDuration;
        double a = totalV / (3.0 - 3.0 * uMin);
        double b = -1.5 * uMin * a;

        double delta = a * clampedU * clampedU * clampedU + b * clampedU * clampedU;
        double vel = (3.0 * a * clampedU * clampedU + 2.0 * b * clampedU) / StartDuration;
        return (delta, vel);
    }

    private static bool IsFiniteNumber(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    /// <summary>
    /// Computes the underdamped spring coefficients so a rolling reel lands cleanly on <paramref name="targetCell"/>
    /// with a silk ~3px overshoot.
    /// </summary>
    public static (double A, double B, double Wd) ComputeSpringCoefficients(
        double currentPos,
        double currentVel,
        int targetCell,
        double zeta = SpringZeta,
        double omega = SpringOmega)
    {
        double safePos = IsFiniteNumber(currentPos) ? currentPos : targetCell;
        double safeVel = IsFiniteNumber(currentVel) ? currentVel : 0.0;
        double safeZeta = IsFiniteNumber(zeta) ? Math.Max(0.05, Math.Min(0.99, zeta)) : SpringZeta;
        double safeOmega = IsFiniteNumber(omega) ? Math.Max(0.5, omega) : SpringOmega;
        double x0 = safePos - targetCell;
        double wd = safeOmega * Math.Sqrt(1.0 - safeZeta * safeZeta);
        double a = x0;
        double b = (safeVel + safeZeta * safeOmega * x0) / wd;
        return (a, b, wd);
    }

    public static double EvaluateSpringDisplacement(
        double t,
        double a,
        double b,
        double zeta = SpringZeta,
        double omega = SpringOmega)
    {
        double safeA = IsFiniteNumber(a) ? a : 0.0;
        double safeB = IsFiniteNumber(b) ? b : 0.0;
        double safeZeta = IsFiniteNumber(zeta) ? Math.Max(0.05, Math.Min(0.99, zeta)) : SpringZeta;
        double safeOmega = IsFiniteNumber(omega) ? Math.Max(0.5, omega) : SpringOmega;
        double safeT = IsFiniteNumber(t) ? Math.Max(0.0, t) : 0.0;
        double wd = safeOmega * Math.Sqrt(1.0 - safeZeta * safeZeta);
        double decay = Math.Exp(-safeZeta * safeOmega * safeT);
        return decay * (safeA * Math.Cos(wd * safeT) + safeB * Math.Sin(wd * safeT));
    }

    public static int ChooseNameStopTargetCell(double currentPos, double currentVel)
    {
        double v0 = Math.Max(5.5, currentVel);
        double idealD = Math.Max(1.6, (v0 / (SpringZeta * SpringOmega)) * 1.05);
        return (int)Math.Ceiling(currentPos + idealD);
    }

    public static int ChooseDigitStopTargetCell(double currentPos, double currentVel, int targetDigit)
    {
        double v0 = Math.Max(5.0, currentVel);
        int normalizedDigit = ((targetDigit % 10) + 10) % 10;
        int candidate = (int)Math.Ceiling(currentPos + Math.Max(1.2, (v0 / (SpringZeta * SpringOmega)) * 0.95));
        while (((candidate % 10) + 10) % 10 != normalizedDigit)
        {
            candidate++;
        }

        return candidate;
    }

    public static double EqualSlotX(int index, int count, double slotWidth = NameSlotWidth)
    {
        return (index - (count - 1) / 2.0) * slotWidth;
    }

    public static double[] ComputeCenteredSlotPositions(ReadOnlySpan<double> widths)
    {
        double total = 0.0;
        for (int i = 0; i < widths.Length; i++)
        {
            total += widths[i];
        }

        double[] xs = new double[widths.Length];
        double cursor = -total / 2.0;
        for (int i = 0; i < widths.Length; i++)
        {
            xs[i] = cursor + widths[i] / 2.0;
            cursor += widths[i];
        }

        return xs;
    }

    public static double EvaluateAccentFlash(double elapsedSeconds)
    {
        if (elapsedSeconds < 0.0 || elapsedSeconds >= AccentFlashDuration)
        {
            return 0.0;
        }

        double p = elapsedSeconds / AccentFlashDuration;
        double rise = Math.Sin(Math.Min(1.0, p / 0.25) * (Math.PI / 2.0));
        double fall = 1.0 - FluentEase(Math.Max(0.0, (p - 0.15) / 0.85));
        return Clamp01(rise * fall);
    }

    public static double EvaluateGroupBounceScale(double elapsedSeconds)
    {
        if (elapsedSeconds < 0.0 || elapsedSeconds >= GroupBounceDuration)
        {
            return 1.0;
        }

        double p = elapsedSeconds / GroupBounceDuration;
        return 1.0 + GroupBouncePeak * Math.Sin(Math.PI * p) * Math.Exp(-2.2 * p);
    }

    public static double ComputeVerticalEdgeFade(double offsetY, double halfViewportHeight)
    {
        if (halfViewportHeight <= 1.0)
        {
            return 1.0;
        }

        double norm = Math.Abs(offsetY) / halfViewportHeight;
        return 1.0 - Smoothstep(0.52, 0.98, norm);
    }

    /// <summary>
    /// Failed-braking deceleration ease for the incoming "陈消元" group sliding in from the right:
    /// fast entry with constant braking (s'' &lt; 0), yet retains ~32% residual impact velocity at t = 1
    /// so it visibly slams into "者" without stopping in time.
    /// </summary>
    public static double EvaluateSlideInEase(double t)
    {
        double clamped = Clamp01(IsFiniteNumber(t) ? t : 0.0);
        return (clamped - 0.34 * clamped * clamped) / 0.66;
    }

    /// <summary>
    /// 6 contiguous compact slots: "开发者" [-105,-63,-21] touching "陈消元" [21,63,105] flush at x = 0.
    /// </summary>
    public static double[] ComputeDeveloperPreImpactXs()
    {
        return ComputeCenteredSlotPositions(new[]
        {
            DeveloperCharSlotWidth,
            DeveloperCharSlotWidth,
            DeveloperCharSlotWidth,
            DeveloperCharSlotWidth,
            DeveloperCharSlotWidth,
            DeveloperCharSlotWidth
        });
    }

    /// <summary>
    /// 7 final centered slots ("开发者：陈消元") with narrow 24 DIP colon slot at center (total width 276 DIP).
    /// </summary>
    public static double[] ComputeDeveloperFinalXs()
    {
        return ComputeCenteredSlotPositions(new[]
        {
            DeveloperCharSlotWidth,
            DeveloperCharSlotWidth,
            DeveloperCharSlotWidth,
            DeveloperColonSlotWidth,
            DeveloperCharSlotWidth,
            DeveloperCharSlotWidth,
            DeveloperCharSlotWidth
        });
    }

    /// <summary>
    /// Normalized underdamped elastic impact response for the struck group ("开发者").
    /// Peaks at +1.0 near tPeak (~0.058s), rebounds past neutral, and settles cleanly.
    /// </summary>
    public static (double OffsetX, double ScaleX, double ScaleY, double SkewDeg) EvaluateImpactDeformation(
        double elapsedSeconds,
        double peakPushX,
        double peakSquash,
        double peakSkewDeg = 0.0,
        double reboundBoost = 1.0,
        double decayRate = 7.5,
        double angularFreq = 21.0)
    {
        double safeT = IsFiniteNumber(elapsedSeconds) ? elapsedSeconds : 0.0;
        if (safeT <= 0.0)
        {
            return (0.0, 1.0, 1.0, 0.0);
        }

        double safeDecay = IsFiniteNumber(decayRate) ? Math.Max(1.0, decayRate) : 7.5;
        double safeFreq = IsFiniteNumber(angularFreq) ? Math.Max(1.0, angularFreq) : 21.0;
        double safePush = IsFiniteNumber(peakPushX) ? Math.Max(-80.0, Math.Min(80.0, peakPushX)) : 0.0;
        double safeSquash = IsFiniteNumber(peakSquash) ? Math.Max(0.0, Math.Min(0.35, peakSquash)) : 0.0;
        double safeSkew = IsFiniteNumber(peakSkewDeg) ? Math.Max(-25.0, Math.Min(25.0, peakSkewDeg)) : 0.0;
        double safeRebound = IsFiniteNumber(reboundBoost) ? Math.Max(0.0, Math.Min(2.5, reboundBoost)) : 1.0;

        double env = Math.Exp(-safeDecay * safeT);
        if (env < 1e-4)
        {
            return (0.0, 1.0, 1.0, 0.0);
        }

        double tPeak = Math.Atan(safeFreq / safeDecay) / safeFreq;
        double normPeak = Math.Exp(-safeDecay * tPeak) * Math.Sin(safeFreq * tPeak);
        if (Math.Abs(normPeak) < 1e-6)
        {
            return (0.0, 1.0, 1.0, 0.0);
        }

        double rawWave = (env * Math.Sin(safeFreq * safeT)) / normPeak;
        double posWave = rawWave >= 0.0 ? rawWave : rawWave * safeRebound;
        double offsetX = safePush * posWave;
        double squash = safeSquash * rawWave;
        double scaleX = Math.Max(0.66, Math.Min(1.30, 1.0 - squash));
        double scaleY = Math.Max(0.74, Math.Min(1.30, 1.0 + squash * 0.78));
        double skewDeg = safeSkew * rawWave;
        return (offsetX, scaleX, scaleY, skewDeg);
    }

    /// <summary>
    /// C1-continuous momentum-driven crash and rear-end pileup response for the incoming
    /// failed-braking group ("陈消元"): starts at -contactPenetrationX with leftward velocity,
    /// crushes face-to-face into "者", then bounces back right and settles cleanly.
    /// </summary>
    public static (double OffsetX, double ScaleX, double ScaleY, double SkewDeg) EvaluateIncomingCrashDeformation(
        double elapsedSeconds,
        double contactPenetrationX,
        double sinAmplitudeX,
        double peakSquash,
        double peakSkewDeg,
        double decayRate = 7.5,
        double angularFreq = 21.0)
    {
        double safePen = IsFiniteNumber(contactPenetrationX) ? Math.Max(0.0, Math.Min(40.0, contactPenetrationX)) : 0.0;
        double safeT = IsFiniteNumber(elapsedSeconds) ? elapsedSeconds : 0.0;
        if (safeT <= 0.0)
        {
            return (-safePen, 1.0, 1.0, 0.0);
        }

        double safeDecay = IsFiniteNumber(decayRate) ? Math.Max(1.0, decayRate) : 7.5;
        double safeFreq = IsFiniteNumber(angularFreq) ? Math.Max(1.0, angularFreq) : 21.0;
        double safeSinAmp = IsFiniteNumber(sinAmplitudeX) ? Math.Max(-80.0, Math.Min(80.0, sinAmplitudeX)) : 0.0;
        double safeSquash = IsFiniteNumber(peakSquash) ? Math.Max(0.0, Math.Min(0.35, peakSquash)) : 0.0;
        double safeSkew = IsFiniteNumber(peakSkewDeg) ? Math.Max(-25.0, Math.Min(25.0, peakSkewDeg)) : 0.0;

        double env = Math.Exp(-safeDecay * safeT);
        if (env < 1e-4)
        {
            return (0.0, 1.0, 1.0, 0.0);
        }

        double cosW = Math.Cos(safeFreq * safeT);
        double sinW = Math.Sin(safeFreq * safeT);
        double tPeak = Math.Atan(safeFreq / safeDecay) / safeFreq;
        double normPeak = Math.Exp(-safeDecay * tPeak) * Math.Sin(safeFreq * tPeak);
        double normWave = Math.Abs(normPeak) > 1e-6 ? (env * sinW) / normPeak : 0.0;

        double offsetX = env * (-safePen * cosW + safeSinAmp * sinW);
        double squash = safeSquash * normWave;
        double scaleX = Math.Max(0.68, Math.Min(1.26, 1.0 - squash));
        double scaleY = Math.Max(0.76, Math.Min(1.28, 1.0 + squash * 0.78));
        double skewDeg = safeSkew * normWave;
        return (offsetX, scaleX, scaleY, skewDeg);
    }
}


