#nullable enable
using System;
using System.Collections.Generic;

namespace RollCallApp.WinUI3.Motion;

public enum DualRingDialPhase
{
    Compact = 0,
    Spinning = 1,
    Locking = 2,
    Celebrating = 3,
    Collapsing = 4
}

public sealed class DialHandState
{
    public int Index { get; init; }
    public double AngleRad { get; set; }
    public double RadiusDip { get; set; }
    public double AngularVelocityRadPerSec { get; set; } = 4.3;
    public bool IsLocked { get; set; }
    public double SpawnProgress { get; set; }
    public char? HoverChar { get; set; }
    public DialCharNode? TargetNode { get; set; }
    public double StartAngleRad { get; set; }
    public double EndAngleRad { get; set; }
    public double StartRadiusDip { get; set; }
    public double EndRadiusDip { get; set; }
    public double DurationSec { get; set; } = 0.64;
    public double ElapsedSec { get; set; }
    public double SoftenFactor { get; set; }
    public MaterialShapeKind LockShape { get; set; } = MaterialShapeKind.SoftBurst;
    public Md3SpringState ShapeMorphSpring { get; } = new(Md3SpringState.ShapeMorph, 0.0);
    public double TiltRad { get; set; }

    public double EffectiveRadiusDip => RadiusDip * Md3SpringState.EffectsEaseOut(SpawnProgress);
}

public readonly record struct DialHubVisualState(
    MaterialShapeKind FromShape,
    MaterialShapeKind ToShape,
    double MorphT,
    double RadiusDip,
    double RotationRad);

/// <summary>
/// Pure-C# deterministic state machine for the Android 16 Material 3 Expressive 24-character
/// dual-ring clock dial:
/// - Smooth scanning hand + rotating morphing center hub (Clover4 -> Cookie7 -> SoftBurst)
/// - Sequential Emphasized Decelerate per-character locking + Spatial Spring shape morph + 12deg tilt
/// - Softened previous hand trails, duplicate-char ring support, fast-forward lock, and collapse callback
/// </summary>
public sealed class DualRingDialPhysics
{
    public const double DefaultSpinOmegaRadPerSec = 4.3;
    public const double NextHandDelaySec = 0.135;
    public const double DefaultCelebrateHoldSec = 0.68;
    public const double LockedTiltRad = 0.21; // ~12 degrees

    private readonly List<DialHandState> _hands = new();
    private double _spinElapsedSec;
    private double _hubElapsedSec;
    private double _hubRotationRad;
    private double _nextHandCountdownSec;
    private bool _waitingForNextHand;
    private double _celebrateElapsedSec;
    private double _celebrateHoldSec = DefaultCelebrateHoldSec;
    private string _targetWinner = string.Empty;
    private char[] _targetChars = Array.Empty<char>();
    private int _activeHandIndex = -1;

    public DualRingDialPhase Phase { get; private set; } = DualRingDialPhase.Compact;
    public DualRingDialLayout? Layout { get; private set; }
    public IReadOnlyList<DialHandState> Hands => _hands;
    public string TargetWinner => _targetWinner;
    public IReadOnlyList<char> TargetChars => _targetChars;
    public int ActiveHandIndex => _activeHandIndex;

    public event Action? TilesChanged;
    public event Action? ReadyToCollapse;

    public void ResetToCompact(DualRingDialLayout? idleLayout = null)
    {
        if (idleLayout is not null)
        {
            Layout = idleLayout;
        }

        Phase = DualRingDialPhase.Compact;
        _hands.Clear();
        _targetWinner = string.Empty;
        _targetChars = Array.Empty<char>();
        _activeHandIndex = -1;
        _spinElapsedSec = 0.0;
        _waitingForNextHand = false;
        _nextHandCountdownSec = 0.0;
        _celebrateElapsedSec = 0.0;
    }

    public void StartSpinning(DualRingDialLayout layout, double initialAngleRad = -Math.PI * 0.5)
    {
        ArgumentNullException.ThrowIfNull(layout);

        Layout = layout;
        Phase = DualRingDialPhase.Spinning;
        _hands.Clear();
        _targetWinner = string.Empty;
        _targetChars = Array.Empty<char>();
        _activeHandIndex = 0;
        _spinElapsedSec = 0.0;
        _waitingForNextHand = false;
        _nextHandCountdownSec = 0.0;
        _celebrateElapsedSec = 0.0;

        double initialRadius = DualRingDialLayout.OuterRadiusDip;
        DialCharNode? near = layout.FindNearestNode(initialAngleRad, initialRadius);
        _hands.Add(new DialHandState
        {
            Index = 0,
            AngleRad = initialAngleRad,
            RadiusDip = initialRadius,
            AngularVelocityRadPerSec = DefaultSpinOmegaRadPerSec,
            IsLocked = false,
            SpawnProgress = 0.0,
            HoverChar = near?.Character,
            LockShape = MaterialShapes.DialLockSequence[0]
        });

        TilesChanged?.Invoke();
    }

    public void BeginLocking(string winnerName)
    {
        if (Layout is null || Layout.Nodes.Count == 0)
        {
            return;
        }

        string trimmed = (winnerName ?? string.Empty).Trim();
        var chars = new List<char>(trimmed.Length);
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (!char.IsWhiteSpace(trimmed[i]))
            {
                chars.Add(trimmed[i]);
            }
        }

        if (chars.Count == 0)
        {
            chars.Add(Layout.Nodes[0].Character);
        }

        _targetWinner = trimmed;
        _targetChars = chars.ToArray();
        _waitingForNextHand = false;
        _nextHandCountdownSec = 0.0;
        Phase = DualRingDialPhase.Locking;

        if (_hands.Count == 0)
        {
            _hands.Add(new DialHandState
            {
                Index = 0,
                AngleRad = -Math.PI * 0.5,
                RadiusDip = DualRingDialLayout.OuterRadiusDip,
                SpawnProgress = 1.0
            });
        }

        BeginLockForHand(0);
    }

    public void FastForwardLockAll(double holdSeconds = 0.34)
    {
        if (Layout is null || Layout.Nodes.Count == 0 || _targetChars.Length == 0)
        {
            return;
        }

        _waitingForNextHand = false;
        _nextHandCountdownSec = 0.0;

        for (int i = 0; i < _targetChars.Length; i++)
        {
            char ch = _targetChars[i];
            DialCharNode targetNode = ResolveTargetNode(ch);
            MaterialShapeKind shape = MaterialShapes.DialLockSequence[i % MaterialShapes.DialLockSequence.Length];

            if (i >= _hands.Count)
            {
                var hand = new DialHandState
                {
                    Index = i,
                    AngleRad = targetNode.AngleRad,
                    RadiusDip = targetNode.RadiusDip,
                    IsLocked = true,
                    SpawnProgress = 1.0,
                    HoverChar = ch,
                    TargetNode = targetNode,
                    StartAngleRad = targetNode.AngleRad,
                    EndAngleRad = targetNode.AngleRad,
                    StartRadiusDip = targetNode.RadiusDip,
                    EndRadiusDip = targetNode.RadiusDip,
                    DurationSec = 0.4,
                    ElapsedSec = 0.4,
                    SoftenFactor = 0.0,
                    LockShape = shape,
                    TiltRad = LockedTiltRad
                };
                hand.ShapeMorphSpring.Snap(1.0);
                _hands.Add(hand);
            }
            else
            {
                DialHandState h = _hands[i];
                h.AngleRad = targetNode.AngleRad;
                h.RadiusDip = targetNode.RadiusDip;
                h.TargetNode = targetNode;
                h.HoverChar = ch;
                h.IsLocked = true;
                h.SpawnProgress = 1.0;
                h.SoftenFactor = 0.0;
                h.LockShape = shape;
                h.ShapeMorphSpring.Target = 1.0;
                h.ShapeMorphSpring.Snap(1.0);
                h.TiltRad = LockedTiltRad;
            }
        }

        _activeHandIndex = _targetChars.Length - 1;
        EnterCelebration(holdSeconds);
    }

    /// <summary>
    /// Snap directly to a static locked preview (used for reduced-motion mode &amp; CI screenshots).
    /// </summary>
    public void SnapToLockedPreview(DualRingDialLayout layout, string winnerName)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Layout = layout;
        _hands.Clear();
        BeginLocking(winnerName);
        FastForwardLockAll(holdSeconds: 999.0);
    }

    public void MarkCollapsing()
    {
        Phase = DualRingDialPhase.Collapsing;
    }

    public void Step(double dtSeconds)
    {
        if (dtSeconds <= 0.0 || double.IsNaN(dtSeconds) || double.IsInfinity(dtSeconds))
        {
            return;
        }

        double dt = Math.Min(dtSeconds, 0.05);
        _hubElapsedSec += dt;
        double hubSpinRate = Phase == DualRingDialPhase.Spinning ? 2.4 : 0.65;
        _hubRotationRad += dt * hubSpinRate;

        if (Layout is null)
        {
            return;
        }

        if (Phase == DualRingDialPhase.Spinning && _hands.Count > 0)
        {
            _spinElapsedSec += dt;
            DialHandState h = _hands[0];
            h.SpawnProgress = Math.Min(1.0, h.SpawnProgress + dt * 4.2);
            h.AngleRad += h.AngularVelocityRadPerSec * dt;

            if (Layout.HasInnerRing)
            {
                double mid = (DualRingDialLayout.OuterRadiusDip + DualRingDialLayout.InnerRadiusDip) * 0.5;
                double amp = (DualRingDialLayout.OuterRadiusDip - DualRingDialLayout.InnerRadiusDip) * 0.5;
                h.RadiusDip = mid + Math.Cos(_spinElapsedSec * 2.1) * amp;
            }
            else
            {
                h.RadiusDip = DualRingDialLayout.OuterRadiusDip;
            }

            DialCharNode? near = Layout.FindNearestNode(h.AngleRad, h.RadiusDip);
            char? prev = h.HoverChar;
            h.HoverChar = near?.Character;
            if (h.HoverChar != prev)
            {
                TilesChanged?.Invoke();
            }
        }
        else if (Phase == DualRingDialPhase.Locking)
        {
            int latestIdx = _hands.Count - 1;
            for (int i = 0; i < _hands.Count; i++)
            {
                double targetSoften = i < latestIdx ? 1.0 : 0.0;
                _hands[i].SoftenFactor += (targetSoften - _hands[i].SoftenFactor) * Math.Min(1.0, dt * 8.0);
                if (_hands[i].IsLocked)
                {
                    double morph = _hands[i].ShapeMorphSpring.Step(dt);
                    _hands[i].TiltRad = LockedTiltRad * Math.Max(0.0, morph);
                }
            }

            if (_waitingForNextHand)
            {
                _nextHandCountdownSec -= dt;
                if (_nextHandCountdownSec <= 0.0)
                {
                    _waitingForNextHand = false;
                    if (_activeHandIndex >= 0 && _activeHandIndex < _targetChars.Length)
                    {
                        BeginLockForHand(_activeHandIndex);
                    }
                }

                return;
            }

            if (_activeHandIndex >= 0 && _activeHandIndex < _hands.Count)
            {
                DialHandState h = _hands[_activeHandIndex];
                if (!h.IsLocked && h.TargetNode is not null)
                {
                    h.ElapsedSec += dt;
                    h.SpawnProgress = Math.Min(1.0, h.SpawnProgress + dt * 5.0);
                    double t = Math.Clamp(h.ElapsedSec / Math.Max(1e-4, h.DurationSec), 0.0, 1.0);
                    h.AngleRad = h.StartAngleRad + (h.EndAngleRad - h.StartAngleRad) * Md3SpringState.EmphasizedDecelerate(t);
                    h.RadiusDip = h.StartRadiusDip + (h.EndRadiusDip - h.StartRadiusDip) * Md3SpringState.EffectsEaseOut(Math.Min(1.0, t * 1.25));

                    DialCharNode? near = Layout.FindNearestNode(h.AngleRad, h.RadiusDip);
                    char? prev = h.HoverChar;
                    h.HoverChar = near?.Character;
                    if (h.HoverChar != prev)
                    {
                        TilesChanged?.Invoke();
                    }

                    if (t >= 1.0)
                    {
                        h.AngleRad = h.TargetNode.AngleRad;
                        h.RadiusDip = h.TargetNode.RadiusDip;
                        h.HoverChar = h.TargetNode.Character;
                        h.IsLocked = true;
                        h.ShapeMorphSpring.Target = 1.0;
                        TilesChanged?.Invoke();

                        if (_activeHandIndex + 1 < _targetChars.Length)
                        {
                            _activeHandIndex++;
                            _waitingForNextHand = true;
                            _nextHandCountdownSec = NextHandDelaySec;
                        }
                        else
                        {
                            EnterCelebration(DefaultCelebrateHoldSec);
                        }
                    }
                }
            }
        }
        else if (Phase == DualRingDialPhase.Celebrating)
        {
            for (int i = 0; i < _hands.Count; i++)
            {
                _hands[i].SoftenFactor += (0.0 - _hands[i].SoftenFactor) * Math.Min(1.0, dt * 7.0);
                double morph = _hands[i].ShapeMorphSpring.Step(dt);
                _hands[i].TiltRad = LockedTiltRad * Math.Max(0.0, morph);
            }

            _celebrateElapsedSec += dt;
            if (_celebrateElapsedSec >= _celebrateHoldSec)
            {
                Phase = DualRingDialPhase.Collapsing;
                ReadyToCollapse?.Invoke();
            }
        }
    }

    public DialHubVisualState GetHubVisualState()
    {
        MaterialShapeKind[] seq = MaterialShapes.DialHubSpinSequence;
        double phase = (_hubElapsedSec * 0.8) % seq.Length;
        int idxA = (int)Math.Floor(phase) % seq.Length;
        int idxB = (idxA + 1) % seq.Length;
        double morphT = phase - Math.Floor(phase);

        double radius = Phase switch
        {
            DualRingDialPhase.Spinning => 13.5,
            DualRingDialPhase.Locking => 8.5,
            _ => 4.5
        };

        return new DialHubVisualState(seq[idxA], seq[idxB], morphT, radius, _hubRotationRad);
    }

    public Dictionary<char, int> GetLockedCharCounts()
    {
        var counts = new Dictionary<char, int>();
        for (int i = 0; i < _hands.Count; i++)
        {
            DialHandState h = _hands[i];
            if (h.IsLocked && h.TargetNode is not null)
            {
                char ch = h.TargetNode.Character;
                counts[ch] = counts.TryGetValue(ch, out int existing) ? existing + 1 : 1;
            }
        }

        return counts;
    }

    private void BeginLockForHand(int handIdx)
    {
        DialCharNode targetNode = ResolveTargetNode(_targetChars[handIdx]);
        MaterialShapeKind shape = MaterialShapes.DialLockSequence[handIdx % MaterialShapes.DialLockSequence.Length];

        if (handIdx == 0)
        {
            DialHandState h = _hands[0];
            double cur = NormalizeAngle(h.AngleRad);
            double tgt = NormalizeAngle(targetNode.AngleRad);
            double delta = tgt - cur;
            if (delta <= 0.25) delta += Math.PI * 2.0;
            if (delta < Math.PI * 0.75) delta += Math.PI * 2.0;

            h.TargetNode = targetNode;
            h.StartAngleRad = h.AngleRad;
            h.EndAngleRad = h.AngleRad + delta;
            h.StartRadiusDip = h.RadiusDip;
            h.EndRadiusDip = targetNode.RadiusDip;
            h.DurationSec = 0.64;
            h.ElapsedSec = 0.0;
            h.IsLocked = false;
            h.LockShape = shape;
            h.ShapeMorphSpring.Snap(0.0);
        }
        else
        {
            DialHandState prev = _hands[handIdx - 1];
            double baseAngle = prev.EndAngleRad;
            double cur = NormalizeAngle(baseAngle);
            double tgt = NormalizeAngle(targetNode.AngleRad);
            double delta = tgt - cur;
            if (delta <= 0.14) delta += Math.PI * 2.0;
            if (delta < Math.PI * 0.5) delta += Math.PI * 2.0;

            _hands.Add(new DialHandState
            {
                Index = handIdx,
                AngleRad = baseAngle,
                RadiusDip = 20.0,
                IsLocked = false,
                SpawnProgress = 0.0,
                HoverChar = null,
                TargetNode = targetNode,
                StartAngleRad = baseAngle,
                EndAngleRad = baseAngle + delta,
                StartRadiusDip = 20.0,
                EndRadiusDip = targetNode.RadiusDip,
                DurationSec = handIdx == 1 ? 0.56 : 0.50,
                ElapsedSec = 0.0,
                SoftenFactor = 0.0,
                LockShape = shape
            });
        }

        _activeHandIndex = handIdx;
        TilesChanged?.Invoke();
    }

    private void EnterCelebration(double holdSec)
    {
        Phase = DualRingDialPhase.Celebrating;
        _celebrateElapsedSec = 0.0;
        _celebrateHoldSec = Math.Max(0.05, holdSec);
        TilesChanged?.Invoke();
    }

    private DialCharNode ResolveTargetNode(char ch)
    {
        if (Layout is not null && Layout.TryGetNode(ch, out DialCharNode? found) && found is not null)
        {
            return found;
        }

        return Layout!.Nodes[0];
    }

    private static double NormalizeAngle(double angle)
    {
        const double tau = Math.PI * 2.0;
        return ((angle % tau) + tau) % tau;
    }
}
