#nullable enable
using System;

namespace RollCallApp.WinUI3.Motion;

public readonly record struct Md3SpringSpec(double Stiffness, double DampingRatio);

/// <summary>
/// Deterministic 2-substep semi-implicit Euler harmonic spring solver tuned to Android 16
/// Material 3 Expressive spatial &amp; shape-morph motion tokens, plus zero-overshoot effect curves.
/// </summary>
public sealed class Md3SpringState
{
    public static readonly Md3SpringSpec SpatialFast = new(Stiffness: 420.0, DampingRatio: 0.72);
    public static readonly Md3SpringSpec SpatialDefault = new(Stiffness: 260.0, DampingRatio: 0.72);
    public static readonly Md3SpringSpec ShapeMorph = new(Stiffness: 320.0, DampingRatio: 0.70);
    public static readonly Md3SpringSpec WaveAmplitude = new(Stiffness: 180.0, DampingRatio: 0.72);

    private readonly double _stiffness;
    private readonly double _damping;

    public double Value { get; private set; }
    public double Velocity { get; private set; }
    public double Target { get; set; }

    public Md3SpringState(Md3SpringSpec spec, double initialValue = 0.0)
    {
        if (spec.Stiffness <= 0.0 || double.IsNaN(spec.Stiffness) || double.IsInfinity(spec.Stiffness))
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Spring stiffness must be positive and finite.");
        }

        if (spec.DampingRatio <= 0.0 || double.IsNaN(spec.DampingRatio) || double.IsInfinity(spec.DampingRatio))
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Spring damping ratio must be positive and finite.");
        }

        _stiffness = spec.Stiffness;
        _damping = 2.0 * spec.DampingRatio * Math.Sqrt(spec.Stiffness);
        Value = initialValue;
        Target = initialValue;
        Velocity = 0.0;
    }

    public bool IsSettled(double positionEpsilon = 1e-4, double velocityEpsilon = 1e-3) =>
        Math.Abs(Value - Target) <= positionEpsilon && Math.Abs(Velocity) <= velocityEpsilon;

    public void Snap(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0.0;
    }

    public void Impulse(double deltaVelocity)
    {
        if (!double.IsNaN(deltaVelocity) && !double.IsInfinity(deltaVelocity))
        {
            Velocity += deltaVelocity;
        }
    }

    public double Step(double dtSeconds)
    {
        if (dtSeconds <= 0.0 || double.IsNaN(dtSeconds) || double.IsInfinity(dtSeconds))
        {
            return Value;
        }

        double clamped = Math.Min(dtSeconds, 0.05);
        double sub = clamped * 0.5;
        for (int i = 0; i < 2; i++)
        {
            double force = -_stiffness * (Value - Target) - _damping * Velocity;
            Velocity += force * sub;
            Value += Velocity * sub;
        }

        return Value;
    }

    /// <summary>
    /// Zero-overshoot MD3 Emphasized Decelerate curve for clock-hand braking and effects.
    /// </summary>
    public static double EmphasizedDecelerate(double t)
    {
        double c = Math.Clamp(t, 0.0, 1.0);
        return 1.0 - Math.Pow(1.0 - c, 3.6);
    }

    /// <summary>
    /// Zero-overshoot cubic ease-out for opacity / color / radius convergence.
    /// </summary>
    public static double EffectsEaseOut(double t)
    {
        double c = Math.Clamp(t, 0.0, 1.0);
        double inv = 1.0 - c;
        return 1.0 - inv * inv * inv;
    }
}
