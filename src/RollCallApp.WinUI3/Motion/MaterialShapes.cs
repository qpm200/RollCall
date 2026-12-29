#nullable enable
using System;

namespace RollCallApp.WinUI3.Motion;

public enum MaterialShapeKind
{
    Circle = 0,
    Cookie7Sided = 1,
    Cookie8Sided = 2,
    SoftBurst = 3,
    Clover4Leaf = 4,
    Sunny = 5,
    Pill = 6
}

public readonly record struct ShapePoint(double X, double Y);

/// <summary>
/// Pure-C# Google Material 3 Expressive continuous polar shape generator and morph interpolator.
/// Every shape is strictly star-shaped, 2pi-periodic, and bounded in radius, so linear radial
/// morphing between any two shapes is guaranteed non-self-intersecting and smooth.
/// </summary>
public static class MaterialShapes
{
    public const int DefaultPointCount = 84;

    public static readonly MaterialShapeKind[] InteractiveBadgeCycle = new[]
    {
        MaterialShapeKind.Cookie7Sided,
        MaterialShapeKind.SoftBurst,
        MaterialShapeKind.Clover4Leaf,
        MaterialShapeKind.Sunny,
        MaterialShapeKind.Pill
    };

    public static readonly MaterialShapeKind[] DialLockSequence = new[]
    {
        MaterialShapeKind.SoftBurst,
        MaterialShapeKind.Cookie7Sided,
        MaterialShapeKind.Clover4Leaf,
        MaterialShapeKind.Sunny
    };

    public static readonly MaterialShapeKind[] DialHubSpinSequence = new[]
    {
        MaterialShapeKind.Clover4Leaf,
        MaterialShapeKind.Cookie7Sided,
        MaterialShapeKind.SoftBurst
    };

    public static string GetDisplayName(MaterialShapeKind kind) => kind switch
    {
        MaterialShapeKind.Cookie7Sided => "七瓣曲奇",
        MaterialShapeKind.Cookie8Sided => "八瓣曲奇",
        MaterialShapeKind.SoftBurst => "十角柔星",
        MaterialShapeKind.Clover4Leaf => "四叶草",
        MaterialShapeKind.Sunny => "十二瓣太阳",
        MaterialShapeKind.Pill => "横胶囊",
        _ => "正圆"
    };

    public static double EvaluateRadius(MaterialShapeKind shape, double thetaRad)
    {
        return shape switch
        {
            MaterialShapeKind.Clover4Leaf =>
                0.75 + 0.28 * Math.Pow(0.5 + 0.5 * Math.Cos(4.0 * thetaRad), 0.65),
            MaterialShapeKind.Cookie7Sided =>
                0.85 + 0.17 * Math.Pow(0.5 + 0.5 * Math.Cos(7.0 * thetaRad), 0.70),
            MaterialShapeKind.Cookie8Sided =>
                0.86 + 0.16 * Math.Pow(0.5 + 0.5 * Math.Cos(8.0 * thetaRad), 0.72),
            MaterialShapeKind.SoftBurst =>
                0.78 + 0.24 * Math.Pow(0.5 + 0.5 * Math.Cos(10.0 * thetaRad), 1.35),
            MaterialShapeKind.Sunny =>
                0.84 + 0.18 * (0.5 + 0.5 * Math.Cos(12.0 * thetaRad)),
            MaterialShapeKind.Pill => EvaluatePillRadius(thetaRad),
            _ => 1.0
        };
    }

    public static ShapePoint[] BuildInterpolatedPolygon(
        MaterialShapeKind fromShape,
        MaterialShapeKind toShape,
        double morphProgress,
        double rotationRad,
        double centerX,
        double centerY,
        double baseRadius,
        int pointCount = DefaultPointCount)
    {
        int count = Math.Max(12, pointCount);
        double safeRadius = Math.Max(0.0, baseRadius);
        double t = Math.Clamp(morphProgress, -0.25, 1.25);

        var points = new ShapePoint[count];
        double step = (Math.PI * 2.0) / count;
        for (int i = 0; i < count; i++)
        {
            double theta = i * step;
            double rA = EvaluateRadius(fromShape, theta);
            double rB = EvaluateRadius(toShape, theta);
            double rNorm = Math.Max(0.15, rA + (rB - rA) * t);
            double r = safeRadius * rNorm;
            double angle = theta + rotationRad;
            points[i] = new ShapePoint(
                centerX + Math.Cos(angle) * r,
                centerY + Math.Sin(angle) * r);
        }

        return points;
    }

    private static double EvaluatePillRadius(double thetaRad)
    {
        double c = Math.Abs(Math.Cos(thetaRad)) * 0.88;
        double s = Math.Abs(Math.Sin(thetaRad)) * 1.16;
        double denom = Math.Pow(Math.Pow(c, 4.2) + Math.Pow(s, 4.2) + 1e-5, 1.0 / 4.2);
        return Math.Min(1.16, 1.0 / denom);
    }
}
