#nullable enable
using System;
using System.Collections.Generic;

namespace RollCallApp.WinUI3.Motion;

public enum LiquidGlassSpotlightPhase
{
    Idle = 0,
    Rolling = 1,
    Braking = 2,
    Holding = 3,
    Collapsing = 4
}

public readonly record struct SpotlightCardSample(
    string Name,
    double OffsetXDip,
    double NormalizedDistance,
    bool IsCenterCandidate);

/// <summary>
/// Pure-C# deterministic physics for the Apple Liquid Glass v5 wide 3-card spotlight stream
/// + pure transparent LensContent convex water droplet:
/// - Wide 156dp card pitch so left/right neighbors sit strictly outside the 174dp central water droplet
/// - Crossing-line Taptic tick bounce + specular gleam sweep
/// - Smooth 1.05s Apple quintic spring brake landing within 1e-4 on the target winner
/// - Brief celebration hold -> water droplet melt-back -> island collapse callback
/// </summary>
public sealed class LiquidGlassSpotlightPhysics
{
    public const double CardPitchDip = 156.0;
    public const double CruiseCardsPerSec = 9.2;
    public const double BrakeDurationSec = 1.05;
    public const double HoldDurationSec = 0.62;
    public const double CollapseDurationSec = 0.34;

    private string[] _pool = Array.Empty<string>();
    private double _scrollPosition;
    private int _lastTickIndex;
    private double _brakeStartPos;
    private double _brakeEndPos;
    private double _brakeElapsedSec;
    private double _holdElapsedSec;
    private double _collapseElapsedSec;
    private string _targetWinner = string.Empty;
    private int _targetSlotIndex;

    private readonly LiquidGlassSpring _expandSpring = new(LiquidGlassSpringSpec.IslandExpand, 0.0);
    private readonly LiquidGlassSpring _dropletSpring = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _tapticSpring = new(LiquidGlassSpringSpec.TapticDetent, 1.0);

    public LiquidGlassSpotlightPhase Phase { get; private set; } = LiquidGlassSpotlightPhase.Idle;
    public double ScrollPosition => _scrollPosition;
    public double ExpandProgress => LiquidGlassSpring.Clamp01(_expandSpring.Value);
    public double DropletPresence => LiquidGlassSpring.Clamp01(_dropletSpring.Value);
    public double TapticScale => Math.Clamp(_tapticSpring.Value, 0.92, 1.12);
    public double GleamProgress { get; private set; } = 1.0;
    public int TapticTriggerCount { get; private set; }
    public string TargetWinner => _targetWinner;

    public event Action? TapticTick;
    public event Action? RevealSettled;

    public void ResetToIdle(string displayName = "")
    {
        Phase = LiquidGlassSpotlightPhase.Idle;
        _targetWinner = displayName ?? string.Empty;
        _expandSpring.Snap(0.0);
        _dropletSpring.Snap(0.0);
        _tapticSpring.Snap(1.0);
        GleamProgress = 1.0;
        _brakeElapsedSec = 0.0;
        _holdElapsedSec = 0.0;
        _collapseElapsedSec = 0.0;
    }

    public void StartRolling(IReadOnlyList<string> rosterNames)
    {
        _pool = SanitizePool(rosterNames);
        if (_pool.Length == 0)
        {
            ResetToIdle();
            return;
        }

        Phase = LiquidGlassSpotlightPhase.Rolling;
        _targetWinner = string.Empty;
        _scrollPosition = _scrollPosition % _pool.Length;
        if (_scrollPosition < 0.0) _scrollPosition += _pool.Length;
        _lastTickIndex = (int)Math.Round(_scrollPosition);

        _expandSpring.Target = 1.0;
        _dropletSpring.Target = 1.0;
        _tapticSpring.Target = 1.0;
        GleamProgress = 1.0;
        TapticTriggerCount = 0;
    }

    public void BeginBraking(string winnerName)
    {
        if (_pool.Length == 0)
        {
            _pool = new[] { string.IsNullOrWhiteSpace(winnerName) ? "准备点名" : winnerName.Trim() };
        }

        _targetWinner = string.IsNullOrWhiteSpace(winnerName) ? _pool[0] : winnerName.Trim();

        // Ensure winner is present in the rolling strip
        int winnerIdx = -1;
        for (int i = 0; i < _pool.Length; i++)
        {
            if (string.Equals(_pool[i], _targetWinner, StringComparison.Ordinal))
            {
                winnerIdx = i;
                break;
            }
        }

        if (winnerIdx < 0)
        {
            var expanded = new string[_pool.Length + 1];
            Array.Copy(_pool, expanded, _pool.Length);
            expanded[_pool.Length] = _targetWinner;
            _pool = expanded;
            winnerIdx = _pool.Length - 1;
        }

        // Travel forward 4..6 cards before landing precisely on winnerIdx (modulo pool length)
        double currentFloor = Math.Floor(_scrollPosition);
        int baseSlot = (int)currentFloor + 5;
        int mod = ((baseSlot % _pool.Length) + _pool.Length) % _pool.Length;
        int deltaToWinner = (winnerIdx - mod + _pool.Length) % _pool.Length;
        if (deltaToWinner == 0)
        {
            deltaToWinner = Math.Min(_pool.Length, 4);
        }

        _targetSlotIndex = baseSlot + deltaToWinner;
        _brakeStartPos = _scrollPosition;
        _brakeEndPos = _targetSlotIndex;
        _brakeElapsedSec = 0.0;
        _holdElapsedSec = 0.0;
        _collapseElapsedSec = 0.0;

        _expandSpring.Target = 1.0;
        _dropletSpring.Target = 1.0;
        Phase = LiquidGlassSpotlightPhase.Braking;
    }

    public void FastForwardReveal(double holdSeconds = 0.16)
    {
        if (Phase == LiquidGlassSpotlightPhase.Braking)
        {
            _scrollPosition = _brakeEndPos;
            _lastTickIndex = _targetSlotIndex;
            _tapticSpring.AddImpulse(0.95);
            GleamProgress = 0.0;
            TapticTriggerCount++;
            TapticTick?.Invoke();
            Phase = LiquidGlassSpotlightPhase.Holding;
            _holdElapsedSec = Math.Max(0.0, HoldDurationSec - Math.Clamp(holdSeconds, 0.04, HoldDurationSec));
        }
        else if (Phase == LiquidGlassSpotlightPhase.Holding)
        {
            _holdElapsedSec = HoldDurationSec;
        }
    }

    /// <summary>
    /// Snaps straight to a crystal-clear mid-roll spotlight frame for CI screenshots.
    /// </summary>
    public void SnapPreviewRolling(IReadOnlyList<string> rosterNames, string centerName)
    {
        _pool = SanitizePool(rosterNames);
        if (_pool.Length == 0)
        {
            _pool = new[] { "苏玉婷", "陈思枚", "张学诚" };
        }

        int idx = 0;
        for (int i = 0; i < _pool.Length; i++)
        {
            if (string.Equals(_pool[i], centerName, StringComparison.Ordinal))
            {
                idx = i;
                break;
            }
        }

        Phase = LiquidGlassSpotlightPhase.Rolling;
        _targetWinner = _pool[idx];
        _scrollPosition = idx;
        _lastTickIndex = idx;
        _expandSpring.Snap(1.0);
        _dropletSpring.Snap(1.0);
        _tapticSpring.Snap(1.025);
        GleamProgress = 0.42;
    }

    public bool IsAnimating =>
        Phase != LiquidGlassSpotlightPhase.Idle ||
        !_expandSpring.IsSettled() ||
        !_dropletSpring.IsSettled() ||
        !_tapticSpring.IsSettled() ||
        GleamProgress < 1.0;

    public void Step(double dtSeconds)
    {
        if (dtSeconds <= 0.0 || double.IsNaN(dtSeconds) || double.IsInfinity(dtSeconds))
        {
            return;
        }

        double dt = Math.Min(dtSeconds, 0.028);

        _expandSpring.Step(dt);
        _dropletSpring.Step(dt);
        _tapticSpring.Step(dt);

        if (GleamProgress < 1.0)
        {
            GleamProgress = Math.Min(1.0, GleamProgress + dt / 0.34);
        }

        switch (Phase)
        {
            case LiquidGlassSpotlightPhase.Rolling:
                _scrollPosition += CruiseCardsPerSec * dt;
                CheckTapticCrossing(impulseStrength: 0.45);
                break;

            case LiquidGlassSpotlightPhase.Braking:
                _brakeElapsedSec += dt;
                double t = LiquidGlassSpring.Clamp01(_brakeElapsedSec / BrakeDurationSec);
                double eased = LiquidGlassSpring.AppleEaseOutQuint(t);
                _scrollPosition = _brakeStartPos + (_brakeEndPos - _brakeStartPos) * eased;
                CheckTapticCrossing(impulseStrength: 0.62 * (1.0 - t * 0.4));

                if (t >= 1.0)
                {
                    _scrollPosition = _brakeEndPos;
                    _lastTickIndex = _targetSlotIndex;
                    _tapticSpring.AddImpulse(1.25);
                    GleamProgress = 0.0;
                    TapticTriggerCount++;
                    TapticTick?.Invoke();
                    Phase = LiquidGlassSpotlightPhase.Holding;
                    _holdElapsedSec = 0.0;
                }
                break;

            case LiquidGlassSpotlightPhase.Holding:
                _holdElapsedSec += dt;
                if (_holdElapsedSec >= HoldDurationSec)
                {
                    Phase = LiquidGlassSpotlightPhase.Collapsing;
                    _collapseElapsedSec = 0.0;
                    _dropletSpring.Target = 0.0;
                    _expandSpring.Target = 0.0;
                }
                break;

            case LiquidGlassSpotlightPhase.Collapsing:
                _collapseElapsedSec += dt;
                if (_collapseElapsedSec >= CollapseDurationSec &&
                    _expandSpring.IsSettled(0.01, 0.05) &&
                    _dropletSpring.IsSettled(0.01, 0.05))
                {
                    _expandSpring.Snap(0.0);
                    _dropletSpring.Snap(0.0);
                    _tapticSpring.Snap(1.0);
                    Phase = LiquidGlassSpotlightPhase.Idle;
                    RevealSettled?.Invoke();
                }
                break;
        }
    }

    /// <summary>
    /// Fills a caller-provided 5-element span with visible cards around the current scroll position
    /// without heap allocation. Returns the number of entries written (0 or 5).
    /// </summary>
    public int FillVisibleCards(Span<SpotlightCardSample> destination)
    {
        if (_pool.Length == 0 || destination.Length < 5)
        {
            return 0;
        }

        int centerSlot = (int)Math.Round(_scrollPosition);
        for (int i = 0; i < 5; i++)
        {
            int slot = centerSlot + (i - 2);
            int poolIdx = ((slot % _pool.Length) + _pool.Length) % _pool.Length;
            double deltaCards = slot - _scrollPosition;
            destination[i] = new SpotlightCardSample(
                _pool[poolIdx],
                OffsetXDip: deltaCards * CardPitchDip,
                NormalizedDistance: Math.Abs(deltaCards),
                IsCenterCandidate: Math.Abs(deltaCards) < 0.5);
        }

        return 5;
    }

    /// <summary>
    /// Returns visible cards around the current scroll position (typically 3 cards: left, center, right)
    /// spaced by 156dp so side neighbors never intrude into the central droplet area.
    /// </summary>
    public SpotlightCardSample[] GetVisibleCards()
    {
        if (_pool.Length == 0)
        {
            return Array.Empty<SpotlightCardSample>();
        }

        var result = new SpotlightCardSample[5];
        FillVisibleCards(result);
        return result;
    }

    public string GetCurrentCenterName()
    {
        if (_pool.Length == 0)
        {
            return _targetWinner;
        }

        int slot = (int)Math.Round(_scrollPosition);
        int poolIdx = ((slot % _pool.Length) + _pool.Length) % _pool.Length;
        return _pool[poolIdx];
    }

    private void CheckTapticCrossing(double impulseStrength)
    {
        int currentIndex = (int)Math.Round(_scrollPosition);
        if (currentIndex != _lastTickIndex)
        {
            _lastTickIndex = currentIndex;
            _tapticSpring.AddImpulse(impulseStrength);
            GleamProgress = 0.0;
            TapticTriggerCount++;
            TapticTick?.Invoke();
        }
    }

    private static string[] SanitizePool(IReadOnlyList<string>? raw)
    {
        if (raw is null || raw.Count == 0)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            string s = (raw[i] ?? string.Empty).Trim();
            if (s.Length > 0)
            {
                list.Add(s);
            }
        }

        return list.ToArray();
    }
}
