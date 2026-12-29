#nullable enable
using System;
using System.Collections.Generic;

namespace RollCallApp.WinUI3.Motion;

public sealed record DialCharNode(
    char Character,
    int RingIndex,
    int SlotIndex,
    double AngleRad,
    double RadiusDip,
    double X,
    double Y,
    double PuckRadiusDip,
    double FontSizeDip);

/// <summary>
/// AOSP 24-hour TimePicker dual-ring static character dial layout (12 outer + 12 inner = 24 slots).
/// Guarantees every unique character of the staged winner is placed on the static face before
/// expansion so characters never shift or swap during spinning or locking.
/// </summary>
public sealed class DualRingDialLayout
{
    public const int OuterSlotCount = 12;
    public const int InnerSlotCount = 12;
    public const int MaxDialCharacters = OuterSlotCount + InnerSlotCount;

    public const double DialSizeDip = 264.0;
    public const double CenterDip = DialSizeDip * 0.5;
    public const double FaceRadiusDip = 126.0;
    public const double OuterRadiusDip = 99.0;
    public const double InnerRadiusDip = 60.0;
    public const double OuterPuckRadiusDip = 19.0;
    public const double InnerPuckRadiusDip = 15.5;
    public const double OuterFontSizeDip = 15.5;
    public const double InnerFontSizeDip = 13.5;

    private readonly Dictionary<char, DialCharNode> _charLookup;

    public IReadOnlyList<DialCharNode> Nodes { get; }
    public bool HasInnerRing { get; }

    private DualRingDialLayout(List<DialCharNode> nodes, Dictionary<char, DialCharNode> lookup, bool hasInner)
    {
        Nodes = nodes;
        _charLookup = lookup;
        HasInnerRing = hasInner;
    }

    public bool TryGetNode(char ch, out DialCharNode? node) => _charLookup.TryGetValue(ch, out node);

    public DialCharNode? FindNearestNode(double angleRad, double radiusDip)
    {
        if (Nodes.Count == 0)
        {
            return null;
        }

        double tipX = CenterDip + Math.Cos(angleRad) * radiusDip;
        double tipY = CenterDip + Math.Sin(angleRad) * radiusDip;
        DialCharNode? best = null;
        double bestDistSq = double.PositiveInfinity;

        for (int i = 0; i < Nodes.Count; i++)
        {
            DialCharNode node = Nodes[i];
            double dx = node.X - tipX;
            double dy = node.Y - tipY;
            double d2 = dx * dx + dy * dy;
            if (d2 < bestDistSq)
            {
                bestDistSq = d2;
                best = node;
            }
        }

        return best;
    }

    public static DualRingDialLayout Build(
        IReadOnlyList<string> rosterNames,
        string? guaranteedWinner = null,
        int? deterministicSeed = null)
    {
        var allUnique = new List<char>(64);
        var seenAll = new HashSet<char>();

        if (rosterNames is not null)
        {
            for (int i = 0; i < rosterNames.Count; i++)
            {
                string? raw = rosterNames[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string trimmed = raw.Trim();
                for (int c = 0; c < trimmed.Length; c++)
                {
                    char ch = trimmed[c];
                    if (!char.IsWhiteSpace(ch) && seenAll.Add(ch))
                    {
                        allUnique.Add(ch);
                    }
                }
            }
        }

        var chosen = new List<char>(MaxDialCharacters);
        var used = new HashSet<char>();

        // 1. Guarantee every non-whitespace character from guaranteedWinner is included first.
        if (!string.IsNullOrWhiteSpace(guaranteedWinner))
        {
            string trimmedWinner = guaranteedWinner.Trim();
            for (int i = 0; i < trimmedWinner.Length && chosen.Count < MaxDialCharacters; i++)
            {
                char ch = trimmedWinner[i];
                if (!char.IsWhiteSpace(ch) && used.Add(ch))
                {
                    chosen.Add(ch);
                }
            }
        }

        // 2. Evenly sample remaining unique characters up to 24 total.
        var rest = new List<char>(allUnique.Count);
        for (int i = 0; i < allUnique.Count; i++)
        {
            char ch = allUnique[i];
            if (!used.Contains(ch))
            {
                rest.Add(ch);
            }
        }

        int maxSlots = Math.Min(MaxDialCharacters, chosen.Count + rest.Count);
        if (rest.Count > 0 && chosen.Count < maxSlots)
        {
            double step = (double)rest.Count / Math.Max(1, maxSlots - chosen.Count);
            double cursor = 0.0;
            int guard = 0;
            while (chosen.Count < maxSlots && guard < rest.Count * 4)
            {
                char candidate = rest[(int)Math.Floor(cursor) % rest.Count];
                if (used.Add(candidate))
                {
                    chosen.Add(candidate);
                }

                cursor += Math.Max(1.0, step);
                guard++;
            }

            if (chosen.Count < maxSlots)
            {
                for (int i = 0; i < rest.Count && chosen.Count < maxSlots; i++)
                {
                    if (used.Add(rest[i]))
                    {
                        chosen.Add(rest[i]);
                    }
                }
            }
        }

        // 3. Shuffle characters evenly around outer 12 & inner 12 positions.
        var rng = deterministicSeed.HasValue ? new Random(deterministicSeed.Value) : new Random();
        for (int i = chosen.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (chosen[i], chosen[j]) = (chosen[j], chosen[i]);
        }

        int outerCount = Math.Min(OuterSlotCount, chosen.Count);
        int innerCount = Math.Max(0, chosen.Count - outerCount);
        var nodes = new List<DialCharNode>(chosen.Count);
        var lookup = new Dictionary<char, DialCharNode>(chosen.Count);

        for (int i = 0; i < outerCount; i++)
        {
            double angle = (i / (double)OuterSlotCount) * (Math.PI * 2.0) - (Math.PI * 0.5);
            double x = CenterDip + Math.Cos(angle) * OuterRadiusDip;
            double y = CenterDip + Math.Sin(angle) * OuterRadiusDip;
            var node = new DialCharNode(
                chosen[i],
                RingIndex: 0,
                SlotIndex: i,
                AngleRad: angle,
                RadiusDip: OuterRadiusDip,
                X: x,
                Y: y,
                PuckRadiusDip: OuterPuckRadiusDip,
                FontSizeDip: OuterFontSizeDip);
            nodes.Add(node);
            lookup[node.Character] = node;
        }

        for (int i = 0; i < innerCount; i++)
        {
            double angle = (i / (double)InnerSlotCount) * (Math.PI * 2.0) - (Math.PI * 0.5);
            double x = CenterDip + Math.Cos(angle) * InnerRadiusDip;
            double y = CenterDip + Math.Sin(angle) * InnerRadiusDip;
            var node = new DialCharNode(
                chosen[outerCount + i],
                RingIndex: 1,
                SlotIndex: i,
                AngleRad: angle,
                RadiusDip: InnerRadiusDip,
                X: x,
                Y: y,
                PuckRadiusDip: InnerPuckRadiusDip,
                FontSizeDip: InnerFontSizeDip);
            nodes.Add(node);
            lookup[node.Character] = node;
        }

        return new DualRingDialLayout(nodes, lookup, innerCount > 0);
    }
}
