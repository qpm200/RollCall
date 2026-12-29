#nullable enable
using System;

namespace RollCallApp.WinUI3.Motion;

/// <summary>
/// Parameters for an Apple iOS 26/27 harmonic spring curve (stiffness k, damping c).
/// </summary>
public readonly record struct LiquidGlassSpringSpec(double Stiffness, double Damping)
{
    /// <summary>Independent capsule PressSwell droplet transformation.</summary>
    public static readonly LiquidGlassSpringSpec PressSwell = new(380.0, 21.0);

    /// <summary>Dynamic Island main capsule expansion (420x188 &lt;-&gt; 468x218).</summary>
    public static readonly LiquidGlassSpringSpec IslandExpand = new(230.0, 23.5);

    /// <summary>Crisp Taptic tick bounce when a student card crosses the droplet center line.</summary>
    public static readonly LiquidGlassSpringSpec TapticDetent = new(520.0, 26.0);

    /// <summary>IosLiquidSwitch horizontal thumb slide.</summary>
    public static readonly LiquidGlassSpringSpec SwitchPos = new(340.0, 24.0);

    /// <summary>IosLiquidSwitch vertical droplet lift (24x24 -&gt; 40x40).</summary>
    public static readonly LiquidGlassSpringSpec SwitchLift = new(440.0, 26.0);

    /// <summary>IosFloatingTabDock jelly drag morphing (low stiffness, lively bounce).</summary>
    public static readonly LiquidGlassSpringSpec Jelly = new(100.0, 8.0);

    /// <summary>Cascading glass menu open/close scale and drop.</summary>
    public static readonly LiquidGlassSpringSpec MenuOpen = new(320.0, 26.8);

    /// <summary>Fast corner-radius morph from circular button to glass card.</summary>
    public static readonly LiquidGlassSpringSpec MenuCorners = new(480.0, 44.0);

    /// <summary>Submenu 1.12x horizontal unfold and parent 0.95^d recede.</summary>
    public static readonly LiquidGlassSpringSpec MenuUnfold = new(340.0, 29.0);
}

/// <summary>
/// Dual-substep semi-implicit Euler harmonic spring solver tuned for silky 60-120fps
/// Apple Liquid Glass motion with guaranteed stability under frame-time spikes.
/// </summary>
public sealed class LiquidGlassSpring
{
    public LiquidGlassSpringSpec Spec { get; }
    public double Value { get; private set; }
    public double Velocity { get; private set; }
    public double Target { get; set; }

    public LiquidGlassSpring(LiquidGlassSpringSpec spec, double initialValue = 0.0)
    {
        Spec = spec;
        Value = initialValue;
        Target = initialValue;
        Velocity = 0.0;
    }

    public void Snap(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0.0;
    }

    public void AddImpulse(double velocityDelta)
    {
        Velocity += velocityDelta;
    }

    public bool IsSettled(double positionEpsilon = 0.001, double velocityEpsilon = 0.01)
    {
        return Math.Abs(Value - Target) <= positionEpsilon &&
               Math.Abs(Velocity) <= velocityEpsilon;
    }

    public double Step(double dtSeconds)
    {
        if (dtSeconds <= 0.0 || double.IsNaN(dtSeconds) || double.IsInfinity(dtSeconds))
        {
            return Value;
        }

        // Clamp delta and integrate in 2 substeps for unconditional numerical stability
        double clampedDt = Math.Min(dtSeconds, 0.032);
        double subDt = clampedDt * 0.5;

        for (int i = 0; i < 2; i++)
        {
            double displacement = Value - Target;
            double accel = -Spec.Stiffness * displacement - Spec.Damping * Velocity;
            Velocity += accel * subDt;
            Value += Velocity * subDt;
        }

        if (IsSettled(0.0004, 0.004))
        {
            Value = Target;
            Velocity = 0.0;
        }

        return Value;
    }

    public static double Clamp01(double v) => v < 0.0 ? 0.0 : (v > 1.0 ? 1.0 : v);

    public static double Lerp(double a, double b, double t) => a + (b - a) * t;

    public static double SmoothStep(double edge0, double edge1, double x)
    {
        if (Math.Abs(edge1 - edge0) < 1e-9)
        {
            return x >= edge1 ? 1.0 : 0.0;
        }

        double t = Clamp01((x - edge0) / (edge1 - edge0));
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>
    /// Smooth quintic deceleration curve matching Apple's physical spring-braking wheel feel.
    /// </summary>
    public static double AppleEaseOutQuint(double t)
    {
        double u = 1.0 - Clamp01(t);
        double u2 = u * u;
        return 1.0 - (u2 * u2 * u);
    }
}
