using System;
using System.Collections.Generic;

namespace StandaloneRollCall;

/// <summary>
/// Extracted pure fair core formula from origin/main (v3.4.0, commit 008ec4c).
/// Zero WinUI, IO, persistence, CWJ easter egg, or AdaptiveScenarioRecognizer dependencies.
///
/// Formula for active pool of size M:
///   W_i = 0                                               if M > 1 and i == lastSelected
///   W_i = max(0, P_base + delta_i) * E_i * C_i            otherwise
///
/// where:
///   P_base  = 1 / M
///   delta_i = name-bound zero-sum perturbation in [-0.35 * P_base, +0.35 * P_base],
///             fixed per session and local calendar date (refreshed on restart / midnight).
///   E_i     = exp(-0.50 * clamp(effectiveCount_i - avgEffective, -4, +4))
///   C_i     = 1.0 if never drawn, else clamp(1 - 0.70 * 0.82^(gap - 1), 0.05, 1.0)
///   P_i     = W_i / sum(W)
/// </summary>
public sealed class StandaloneRollCallAlgorithm
{
    public const double PerturbationRatio = 0.35;
    public const double BalanceStrengthBeta = 0.50;
    public const double MaxBalanceDeviation = 4.0;
    public const double CooldownAmplitude = 0.70;
    public const double CooldownDecay = 0.82;
    public const double MinCooldownFactor = 0.05;

    private sealed class StudentRecord
    {
        public int DrawCount;
        public double EffectiveCountOffset;
        public int LastDrawRound = -1;
        public double EffectiveCount => DrawCount + EffectiveCountOffset;
    }

    private readonly Dictionary<string, StudentRecord> _records = new(StringComparer.Ordinal);
    private long _sessionSalt;
    private int _totalDraws;
    private string _lastSelectedName = string.Empty;

    public int TotalDraws => _totalDraws;
    public string LastSelectedName => _lastSelectedName;
    public long SessionSalt => _sessionSalt;

    public StandaloneRollCallAlgorithm(long? sessionSalt = null)
    {
        long salt = sessionSalt ?? GenerateSessionSalt();
        _sessionSalt = salt == 0 ? unchecked((long)0x9E3779B97F4A7C15UL) : salt;
    }

    /// <summary>
    /// Refreshes the in-memory session salt (simulates an app restart).
    /// </summary>
    public void RefreshSessionPerturbation()
    {
        long next = GenerateSessionSalt();
        if (next == _sessionSalt)
        {
            next = unchecked(_sessionSalt ^ (long)0x9E3779B97F4A7C15UL);
        }

        _sessionSalt = next == 0 ? 1L : next;
    }

    /// <summary>
    /// Sets a deterministic salt (useful for reproducible tests).
    /// </summary>
    public void SetSessionSalt(long salt)
    {
        _sessionSalt = salt == 0 ? unchecked((long)0x9E3779B97F4A7C15UL) : salt;
    }

    public long ComputeSessionDaySeed(DateTime nowUtc)
    {
        long dayTicks = GetLocalDateTicks(nowUtc);
        return MixSessionDaySeed(_sessionSalt, dayTicks);
    }

    public void Reset()
    {
        _records.Clear();
        _totalDraws = 0;
        _lastSelectedName = string.Empty;
    }

    public int GetDrawCount(string name) =>
        _records.TryGetValue(name.Trim(), out StudentRecord? rec) ? rec.DrawCount : 0;

    public int GetLastDrawRound(string name) =>
        _records.TryGetValue(name.Trim(), out StudentRecord? rec) ? rec.LastDrawRound : -1;

    public void SyncRoster(IEnumerable<string> activeNames)
    {
        var incoming = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in activeNames)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string trimmed = raw.Trim();
            if (seen.Add(trimmed))
            {
                incoming.Add(trimmed);
            }
        }

        if (incoming.Count == 0)
        {
            return;
        }

        double sumExisting = 0.0;
        int existingCount = 0;
        foreach (string name in incoming)
        {
            if (_records.TryGetValue(name, out StudentRecord? existing))
            {
                sumExisting += existing.EffectiveCount;
                existingCount++;
            }
        }

        double baselineOffset = (existingCount > 0 && _totalDraws > 0)
            ? (sumExisting / existingCount)
            : 0.0;

        foreach (string name in incoming)
        {
            if (!_records.ContainsKey(name))
            {
                _records[name] = new StudentRecord
                {
                    EffectiveCountOffset = baselineOffset
                };
            }
        }
    }

    public readonly record struct CandidateDistribution(
        string Name,
        double BaseProb,
        double Delta,
        double BalanceE,
        double CooldownC,
        double FinalProb,
        bool IsClamped);

    public CandidateDistribution[] ComputeProbabilities(IList<string> candidates, long sessionDaySeed)
    {
        int m = candidates.Count;
        if (m == 0)
        {
            return Array.Empty<CandidateDistribution>();
        }

        if (m == 1)
        {
            return [new CandidateDistribution(candidates[0], 1.0, 0.0, 1.0, 1.0, 1.0, false)];
        }

        double baseProb = 1.0 / m;
        double maxAbsDelta = baseProb * PerturbationRatio;
        double[] deltas = GenerateNameBoundZeroSumPerturbations(candidates, maxAbsDelta, sessionDaySeed);

        double[] effectiveCounts = new double[m];
        double totalEffective = 0.0;
        for (int i = 0; i < m; i++)
        {
            string key = candidates[i].Trim();
            double eff = _records.TryGetValue(key, out StudentRecord? rec) ? rec.EffectiveCount : 0.0;
            effectiveCounts[i] = eff;
            totalEffective += eff;
        }

        double avgEffective = totalEffective / m;
        double[] rawWeights = new double[m];
        double[] balances = new double[m];
        double[] cooldowns = new double[m];
        bool[] clamped = new bool[m];
        double totalWeight = 0.0;

        bool hardAntiRepeat = m > 1 && !string.IsNullOrEmpty(_lastSelectedName);
        for (int i = 0; i < m; i++)
        {
            string name = candidates[i].Trim();
            double rawDiff = effectiveCounts[i] - avgEffective;
            clamped[i] = rawDiff < -MaxBalanceDeviation || rawDiff > MaxBalanceDeviation;
            double diff = Clamp(rawDiff, -MaxBalanceDeviation, MaxBalanceDeviation);
            double balance = Math.Exp(-BalanceStrengthBeta * diff);
            double cooldown;

            if (hardAntiRepeat && string.Equals(name, _lastSelectedName, StringComparison.Ordinal))
            {
                cooldown = 0.0;
                rawWeights[i] = 0.0;
            }
            else
            {
                cooldown = ComputeCooldownFactor(name);
                double p0 = Math.Max(0.0, baseProb + deltas[i]);
                rawWeights[i] = p0 * balance * cooldown;
                totalWeight += rawWeights[i];
            }

            balances[i] = balance;
            cooldowns[i] = cooldown;
        }

        if (totalWeight <= 0.0)
        {
            for (int i = 0; i < m; i++)
            {
                rawWeights[i] = 1.0;
            }

            totalWeight = m;
        }

        var result = new CandidateDistribution[m];
        for (int i = 0; i < m; i++)
        {
            result[i] = new CandidateDistribution(
                candidates[i],
                baseProb,
                deltas[i],
                balances[i],
                cooldowns[i],
                rawWeights[i] / totalWeight,
                clamped[i]);
        }

        return result;
    }

    public (string Winner, CandidateDistribution[] Distribution) SelectNextWithDistribution(
        IList<string> activeNames,
        Random random,
        DateTime nowUtc)
    {
        var unique = new List<string>(activeNames.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < activeNames.Count; i++)
        {
            string raw = activeNames[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string trimmed = raw.Trim();
            if (seen.Add(trimmed))
            {
                unique.Add(trimmed);
            }
        }

        if (unique.Count == 0)
        {
            throw new ArgumentException("Active roster must contain at least one non-empty name.", nameof(activeNames));
        }

        SyncRoster(unique);

        if (unique.Count == 1)
        {
            string only = unique[0];
            RecordDraw(only);
            return (only, [new CandidateDistribution(only, 1.0, 0.0, 1.0, 1.0, 1.0, false)]);
        }

        long seed = ComputeSessionDaySeed(nowUtc);
        CandidateDistribution[] dist = ComputeProbabilities(unique, seed);

        double sample = random.NextDouble();
        double cumulative = 0.0;
        string winner = dist[^1].Name;
        for (int i = 0; i < dist.Length; i++)
        {
            cumulative += dist[i].FinalProb;
            if (sample < cumulative)
            {
                winner = dist[i].Name;
                break;
            }
        }

        RecordDraw(winner);
        return (winner, dist);
    }

    public string SelectNext(IList<string> activeNames, Random random, DateTime nowUtc) =>
        SelectNextWithDistribution(activeNames, random, nowUtc).Winner;

    /// <summary>
    /// Exact port of origin/main DynamicWeightEngine.GenerateNameBoundZeroSumPerturbations.
    /// Guarantees |delta_i| &lt;= maxAbsDelta and sum(delta_i) == 0.
    /// </summary>
    public static double[] GenerateNameBoundZeroSumPerturbations(IList<string> candidates, double maxAbsDelta, long seed)
    {
        int count = candidates.Count;
        double[] deltas = new double[count];
        if (count <= 1 || maxAbsDelta <= 0.0 || double.IsNaN(maxAbsDelta) || double.IsInfinity(maxAbsDelta))
        {
            return deltas;
        }

        double[] raw = new double[count];
        double sum = 0.0;
        for (int i = 0; i < count; i++)
        {
            string key = candidates[i].Trim();
            ulong state = MixNameSeed(seed, key);
            double u = NextUnitDouble(ref state) * 2.0 - 1.0;
            raw[i] = u;
            sum += u;
        }

        double mean = sum / count;
        double maxAbs = 0.0;
        for (int i = 0; i < count; i++)
        {
            raw[i] -= mean;
            double abs = Math.Abs(raw[i]);
            if (abs > maxAbs)
            {
                maxAbs = abs;
            }
        }

        double scale = maxAbs > 1.0 ? (maxAbsDelta / maxAbs) : maxAbsDelta;
        for (int i = 0; i < count; i++)
        {
            deltas[i] = raw[i] * scale;
        }

        return deltas;
    }

    private double ComputeCooldownFactor(string name)
    {
        if (_totalDraws <= 0)
        {
            return 1.0;
        }

        int lastRound = GetLastDrawRound(name);
        if (lastRound < 0)
        {
            return 1.0;
        }

        int gap = Math.Max(1, _totalDraws - lastRound);
        double suppression = CooldownAmplitude * Math.Pow(CooldownDecay, gap - 1);
        return Clamp(1.0 - suppression, MinCooldownFactor, 1.0);
    }

    private void RecordDraw(string winner)
    {
        _totalDraws++;
        _lastSelectedName = winner;
        if (!_records.TryGetValue(winner, out StudentRecord? rec))
        {
            rec = new StudentRecord();
            _records[winner] = rec;
        }

        rec.DrawCount++;
        rec.LastDrawRound = _totalDraws;
    }

    private static double Clamp(double value, double min, double max) =>
        value < min ? min : (value > max ? max : value);

    private static long GenerateSessionSalt()
    {
        byte[] bytes = Guid.NewGuid().ToByteArray();
        long lo = BitConverter.ToInt64(bytes, 0);
        long hi = BitConverter.ToInt64(bytes, 8);
        long salt = MixSessionDaySeed(lo ^ DateTime.UtcNow.Ticks, hi);
        return salt == 0 ? 1L : salt;
    }

    private static long GetLocalDateTicks(DateTime nowUtc)
    {
        if (nowUtc.Ticks > TimeSpan.TicksPerDay && nowUtc.Ticks < DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay)
        {
            DateTime utc = nowUtc.Kind == DateTimeKind.Utc
                ? nowUtc
                : DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
            return utc.ToLocalTime().Date.Ticks;
        }

        return nowUtc.Date.Ticks;
    }

    private static long MixSessionDaySeed(long a, long b)
    {
        unchecked
        {
            ulong z = (ulong)a ^ ((ulong)b * 0x9E3779B97F4A7C15UL) ^ 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return (long)(z ^ (z >> 31));
        }
    }

    public static ulong MixNameSeed(long seed, string name)
    {
        unchecked
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                h ^= (byte)(c & 0xFF);
                h *= 1099511628211UL;
                h ^= (byte)(c >> 8);
                h *= 1099511628211UL;
            }

            ulong state = (ulong)seed ^ (h * 0x9E3779B97F4A7C15UL);
            return state == 0 ? 0x9E3779B97F4A7C15UL : state;
        }
    }

    public static ulong NextUInt64(ref ulong state)
    {
        unchecked
        {
            ulong z = state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    public static double NextUnitDouble(ref ulong state) =>
        (NextUInt64(ref state) >> 11) * (1.0 / (1UL << 53));
}
