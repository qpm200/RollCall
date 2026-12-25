using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace StandaloneRollCall;

internal static class Program
{
    private sealed record RunStats(
        int Draws,
        int Students,
        double Mean,
        double Std,
        int Min,
        int Max,
        int Range,
        int ZeroCount,
        double AvgEntropyNormM,
        double AvgEntropyNormM1,
        int ConsecutiveRepeats,
        double Rep5RatePct,
        int GapP50,
        int GapP95,
        int GapP99,
        int GapMax,
        double ClampRatePct,
        long ClampHits);

    private static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        int? customDraws = null;
        int studentCount = 38;
        int seed = 20261225;
        int refreshEvery = 20;
        int multiTrials = 50;
        string? rosterPath = null;
        bool checkDeltas = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--draws" when i + 1 < args.Length && int.TryParse(args[++i], out int d):
                    customDraws = Math.Max(1, d);
                    break;
                case "--students" when i + 1 < args.Length && int.TryParse(args[++i], out int s):
                    studentCount = Math.Max(2, s);
                    break;
                case "--seed" when i + 1 < args.Length && int.TryParse(args[++i], out int sd):
                    seed = sd;
                    break;
                case "--refresh-every" when i + 1 < args.Length && int.TryParse(args[++i], out int rf):
                    refreshEvery = Math.Max(0, rf);
                    break;
                case "--multi" when i + 1 < args.Length && int.TryParse(args[++i], out int mt):
                    multiTrials = Math.Max(1, mt);
                    break;
                case "--roster" when i + 1 < args.Length:
                    rosterPath = args[++i];
                    break;
                case "--check-deltas":
                    checkDeltas = true;
                    break;
            }
        }

        string[] roster = LoadRoster(rosterPath, studentCount);

        if (checkDeltas)
        {
            double[] d = StandaloneRollCallAlgorithm.GenerateNameBoundZeroSumPerturbations(
                roster,
                (1.0 / roster.Length) * StandaloneRollCallAlgorithm.PerturbationRatio,
                seed);
            for (int i = 0; i < Math.Min(5, d.Length); i++)
            {
                Console.WriteLine($"{roster[i]}: {(d[i] >= 0 ? "+" : "")}{d[i]:F12}");
            }

            double sum = d.Sum();
            Console.WriteLine($"sum={(sum >= 0 ? "+" : "")}{sum:E12}");
            return;
        }

        Console.WriteLine("======================================================================");
        Console.WriteLine("RollCall Standalone Pure Fair Formula Test (from origin/main v3.4.0)");
        Console.WriteLine($"Students: {roster.Length} | Refresh fortune every: {(refreshEvery > 0 ? $"{refreshEvery} draws" : "never")} | Base seed: {seed}");
        Console.WriteLine("Easter egg: OFF | Scenario recognition: OFF (pure W_i = (P_base+δ)*E*C)");
        Console.WriteLine("======================================================================\n");

        if (customDraws.HasValue)
        {
            RunStats stats = RunOnce(roster, customDraws.Value, seed, refreshEvery, printCheckpoints: true);
            PrintStats($"Custom Run ({customDraws.Value:N0} draws, seed={seed})", stats);
            return;
        }

        // Default suite: 100 draws (single snapshot + 50-seed mean) + 10,000 draws (snapshot + checkpoints)
        RunStats r100 = RunOnce(roster, 100, seed, refreshEvery, printCheckpoints: false);
        PrintStats($"100 draws (single snapshot, seed={seed})", r100);

        var multi100 = new List<RunStats>(multiTrials);
        for (int t = 0; t < multiTrials; t++)
        {
            multi100.Add(RunOnce(roster, 100, seed + t * 1009, refreshEvery, printCheckpoints: false));
        }

        Console.WriteLine($"--- 100 draws ({multiTrials}-seed average) ---");
        Console.WriteLine($"  Avg std={multi100.Average(x => x.Std):F4} | Avg range={multi100.Average(x => x.Range):F2} | Avg min={multi100.Average(x => x.Min):F2} | Avg max={multi100.Average(x => x.Max):F2} | Avg zeros={multi100.Average(x => x.ZeroCount):F2}");
        Console.WriteLine($"  Avg H/Hmax={multi100.Average(x => x.AvgEntropyNormM):F5} | Avg H/H(M-1)={multi100.Average(x => x.AvgEntropyNormM1):F5} | Avg rep5={multi100.Average(x => x.Rep5RatePct):F2}% | Repeats={multi100.Sum(x => x.ConsecutiveRepeats)}");
        Console.WriteLine($"  Avg Gap: p50={multi100.Average(x => x.GapP50):F1}, p95={multi100.Average(x => x.GapP95):F1}, max={multi100.Average(x => x.GapMax):F1} | Avg clamp(|dev|>=4)={multi100.Average(x => x.ClampRatePct):F4}%\n");

        RunStats r10000 = RunOnce(roster, 10_000, seed, refreshEvery, printCheckpoints: true);
        PrintStats($"10,000 draws (single snapshot, seed={seed})", r10000);
    }

    private static string[] LoadRoster(string? path, int count)
    {
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            string[] lines = File.ReadAllLines(path, Encoding.UTF8)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('#'))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (lines.Length >= 2)
            {
                return lines;
            }
        }

        return Enumerable.Range(1, count).Select(i => $"同学{i}").ToArray();
    }

    private static RunStats RunOnce(string[] roster, int draws, int seed, int refreshEvery, bool printCheckpoints)
    {
        int m = roster.Length;
        double log2M = Math.Log2(m);
        double log2M1 = Math.Log2(m - 1);

        var algo = new StandaloneRollCallAlgorithm(sessionSalt: seed * 0x9E3779B9L + 17L);
        var rng = new Random(seed);
        var saltRng = new Random(seed ^ 0x5A5A5A5);
        DateTime nowUtc = new(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc);

        var recent5 = new Queue<string>(6);
        var prevRound = new Dictionary<string, int>(StringComparer.Ordinal);
        var gaps = new List<int>(draws);
        var checkpoints = new HashSet<int> { 100, 1000, 5000, 10000, 100000, draws };

        string? lastWinner = null;
        int repeats = 0;
        int rep5Hits = 0;
        double hSum = 0.0;
        long clampHits = 0;

        if (printCheckpoints)
        {
            Console.WriteLine($"--- Checkpoints ({draws:N0} draws, seed={seed}) ---");
        }

        for (int r = 1; r <= draws; r++)
        {
            int t = r - 1;
            if (refreshEvery > 0 && t > 0 && (t % refreshEvery) == 0)
            {
                long nextSalt = ((long)saltRng.Next() << 32) ^ (uint)saltRng.Next();
                algo.SetSessionSalt(nextSalt);
            }

            (string winner, StandaloneRollCallAlgorithm.CandidateDistribution[] dist) =
                algo.SelectNextWithDistribution(roster, rng, nowUtc);

            double h = 0.0;
            for (int i = 0; i < dist.Length; i++)
            {
                if (dist[i].IsClamped)
                {
                    clampHits++;
                }

                double p = dist[i].FinalProb;
                if (p > 0.0)
                {
                    h -= p * Math.Log2(p);
                }
            }

            hSum += h;

            if (lastWinner == winner)
            {
                repeats++;
            }

            if (recent5.Contains(winner))
            {
                rep5Hits++;
            }

            if (prevRound.TryGetValue(winner, out int prev))
            {
                gaps.Add(r - prev);
            }

            prevRound[winner] = r;
            lastWinner = winner;
            recent5.Enqueue(winner);
            if (recent5.Count > 5)
            {
                recent5.Dequeue();
            }

            if (printCheckpoints && checkpoints.Contains(r))
            {
                int[] snap = roster.Select(algo.GetDrawCount).ToArray();
                double avg = (double)r / m;
                double sd = Math.Sqrt(snap.Average(c => (c - avg) * (c - avg)));
                int mn = snap.Min();
                int mx = snap.Max();
                Console.WriteLine($"  T={r,7:N0} | mean={avg,7:F2} | std={sd,6:F4} | min={mn,4} | max={mx,4} | range={mx - mn,2}");
            }
        }

        if (printCheckpoints)
        {
            Console.WriteLine();
        }

        int[] finalCounts = roster.Select(algo.GetDrawCount).ToArray();
        double mean = (double)draws / m;
        double std = Math.Sqrt(finalCounts.Average(c => (c - mean) * (c - mean)));
        double avgH = hSum / draws;

        gaps.Sort();
        int Quantile(double q) => gaps.Count == 0 ? 0 : gaps[Math.Min(gaps.Count - 1, (int)Math.Ceiling(q * gaps.Count) - 1)];

        return new RunStats(
            Draws: draws,
            Students: m,
            Mean: mean,
            Std: std,
            Min: finalCounts.Min(),
            Max: finalCounts.Max(),
            Range: finalCounts.Max() - finalCounts.Min(),
            ZeroCount: finalCounts.Count(c => c == 0),
            AvgEntropyNormM: avgH / log2M,
            AvgEntropyNormM1: avgH / log2M1,
            ConsecutiveRepeats: repeats,
            Rep5RatePct: 100.0 * rep5Hits / draws,
            GapP50: Quantile(0.50),
            GapP95: Quantile(0.95),
            GapP99: Quantile(0.99),
            GapMax: gaps.Count == 0 ? 0 : gaps[^1],
            ClampRatePct: 100.0 * clampHits / ((double)draws * m),
            ClampHits: clampHits);
    }

    private static void PrintStats(string title, RunStats s)
    {
        Console.WriteLine($"--- {title} ---");
        Console.WriteLine($"  mean={s.Mean:F2} | std={s.Std:F4} | min={s.Min} | max={s.Max} | range={s.Range} | zeros={s.ZeroCount}");
        Console.WriteLine($"  H/Hmax={s.AvgEntropyNormM:F5} | H/H(M-1)={s.AvgEntropyNormM1:F5} | repeats={s.ConsecutiveRepeats} | rep5={s.Rep5RatePct:F2}%");
        Console.WriteLine($"  Gap: p50={s.GapP50}, p95={s.GapP95}, p99={s.GapP99}, max={s.GapMax} | clamp(|dev|>=4)={s.ClampRatePct:F4}% ({s.ClampHits}/{((long)s.Draws * s.Students):N0})\n");
    }
}
