#nullable enable
using System;

namespace RollCallApp.WinUI3.Motion;

public sealed record WavyProgressLayout(
    ShapePoint[] FilledWavePoints,
    bool HasRemainingTrack,
    double TrackStartX,
    double TrackEndX,
    double CenterY,
    double StopDotCenterX);

/// <summary>
/// Pure-C# generator for Android 16 Material 3 Expressive wavy / squiggly lines:
/// - Main-window status track (idle gentle breath -> dial-speed synced rolling wave -> calm straight line)
/// - Monochrome wavy strikeout curve across excluded student name
/// - Leaderboard WavyLinearProgressBar (wavy active segment + clean M3 gap + flat remaining track + stop dot)
/// </summary>
public static class WavyCurveMath
{
    public static ShapePoint[] BuildWavePolyline(
        double startX,
        double endX,
        double centerY,
        double amplitude,
        double spatialFrequency,
        double phaseRad,
        double stepPx = 2.5)
    {
        if (endX <= startX)
        {
            return new[] { new ShapePoint(startX, centerY), new ShapePoint(startX, centerY) };
        }

        double safeStep = Math.Max(0.5, stepPx);
        double safeAmp = Math.Max(0.0, amplitude);
        double span = endX - startX;
        int segments = Math.Max(1, (int)Math.Ceiling(span / safeStep));
        var pts = new ShapePoint[segments + 1];

        for (int i = 0; i <= segments; i++)
        {
            double x = i == segments ? endX : startX + (span * i / segments);
            double y = safeAmp <= 1e-6
                ? centerY
                : centerY + Math.Sin(x * spatialFrequency - phaseRad) * safeAmp;
            pts[i] = new ShapePoint(x, y);
        }

        return pts;
    }

    /// <summary>
    /// Computes the M3 2024+ / Expressive gapped wavy linear progress bar layout.
    /// </summary>
    public static WavyProgressLayout BuildLinearProgress(
        double totalWidth,
        double height,
        double progress,
        double amplitude,
        double phaseRad,
        double strokeWidth = 3.5,
        double gapWidth = 6.0,
        double wavelengthPx = 26.0)
    {
        double w = Math.Max(12.0, totalWidth);
        double centerY = height * 0.5;
        double pad = Math.Max(2.0, strokeWidth * 0.65);
        double stopDotRadius = Math.Max(1.8, strokeWidth * 0.52);
        double stopDotX = Math.Max(pad, w - stopDotRadius - 1.0);
        double usableEnd = Math.Max(pad, stopDotX - stopDotRadius - 2.0);
        double clampedProgress = Math.Clamp(progress, 0.0, 1.0);

        double fillEndX = clampedProgress <= 1e-6
            ? pad
            : Math.Clamp(pad + (usableEnd - pad) * clampedProgress, pad + 3.0, usableEnd);

        double freq = (Math.PI * 2.0) / Math.Max(8.0, wavelengthPx);
        ShapePoint[] filledPoints = clampedProgress <= 1e-6
            ? Array.Empty<ShapePoint>()
            : BuildWavePolyline(pad, fillEndX, centerY, amplitude, freq, phaseRad, stepPx: 2.0);

        double trackStartX = clampedProgress <= 1e-6 ? pad : fillEndX + gapWidth;
        double trackEndX = stopDotX - stopDotRadius - 3.0;
        bool hasTrack = trackEndX > trackStartX + 1.5;

        return new WavyProgressLayout(
            filledPoints,
            hasTrack,
            trackStartX,
            trackEndX,
            centerY,
            stopDotX);
    }

    public static double ResolveTargetStatusWaveAmplitude(DualRingDialPhase phase) => phase switch
    {
        DualRingDialPhase.Spinning => 3.4,
        DualRingDialPhase.Locking => 1.3,
        DualRingDialPhase.Celebrating => 0.0,
        _ => 1.15
    };

    public static double ResolveWaveAngularSpeed(DualRingDialPhase phase, double dialOmegaRadPerSec) => phase switch
    {
        DualRingDialPhase.Spinning => Math.Max(5.5, dialOmegaRadPerSec * 1.8),
        DualRingDialPhase.Locking => 3.8,
        DualRingDialPhase.Celebrating => 0.5,
        _ => 1.4
    };
}
