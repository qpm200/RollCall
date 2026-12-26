using System;
using System.Collections.Generic;
using System.Globalization;

namespace RollCallCore
{
    public enum RollingDigitSlotKind
    {
        Unchanged = 0,
        Rolling = 1,
        Appearing = 2,
        Disappearing = 3
    }

    public sealed class RollingDigitSlotPlan
    {
        public RollingDigitSlotKind Kind { get; }
        public int OldDigit { get; }
        public int NewDigit { get; }
        public int[] Digits { get; }

        public RollingDigitSlotPlan(RollingDigitSlotKind kind, int oldDigit, int newDigit, int[] digits)
        {
            Kind = kind;
            OldDigit = oldDigit;
            NewDigit = newDigit;
            Digits = digits ?? new int[0];
        }
    }

    public sealed class RollingNumberTransitionPlan
    {
        public int FromValue { get; }
        public int ToValue { get; }
        public bool IsIncreasing { get; }
        public bool HasChange { get; }
        public RollingDigitSlotPlan[] Slots { get; }

        public RollingNumberTransitionPlan(
            int fromValue,
            int toValue,
            bool isIncreasing,
            bool hasChange,
            RollingDigitSlotPlan[] slots)
        {
            FromValue = fromValue;
            ToValue = toValue;
            IsIncreasing = isIncreasing;
            HasChange = hasChange;
            Slots = slots ?? new RollingDigitSlotPlan[0];
        }
    }

    /// <summary>
    /// Pure algorithmic planner for directional, monotonic, zero-overshoot rolling number
    /// transitions (e.g., KPI counters in Roster Manager and Leaderboard).
    /// </summary>
    public static class RollingNumberPlanner
    {
        public const int DefaultMaxSteps = 4;

        /// <summary>
        /// Strictly monotonic Cubic-Out deceleration curve (zero overshoot, C2 smooth settle).
        /// </summary>
        public static double CubicOut(double t)
        {
            if (double.IsNaN(t) || t <= 0.0)
            {
                return 0.0;
            }

            if (t >= 1.0)
            {
                return 1.0;
            }

            double inv = 1.0 - t;
            return 1.0 - (inv * inv * inv);
        }

        /// <summary>
        /// Strictly monotonic Quint-Out deceleration curve (silky minimalist settle, zero overshoot).
        /// </summary>
        public static double QuintOut(double t)
        {
            if (double.IsNaN(t) || t <= 0.0)
            {
                return 0.0;
            }

            if (t >= 1.0)
            {
                return 1.0;
            }

            double inv = 1.0 - t;
            double inv2 = inv * inv;
            return 1.0 - (inv2 * inv2 * inv);
        }

        public static RollingNumberTransitionPlan BuildPlan(
            int fromValue,
            int toValue,
            int maxSteps = DefaultMaxSteps)
        {
            int from = fromValue < 0 ? 0 : fromValue;
            int to = toValue < 0 ? 0 : toValue;
            int clampedMaxSteps = maxSteps < 1 ? 1 : maxSteps;

            string prevStr = from.ToString(CultureInfo.InvariantCulture);
            string nextStr = to.ToString(CultureInfo.InvariantCulture);

            if (from == to)
            {
                var staticSlots = new RollingDigitSlotPlan[nextStr.Length];
                for (int i = 0; i < nextStr.Length; i++)
                {
                    int digit = nextStr[i] - '0';
                    staticSlots[i] = new RollingDigitSlotPlan(
                        RollingDigitSlotKind.Unchanged,
                        digit,
                        digit,
                        new[] { digit });
                }

                return new RollingNumberTransitionPlan(from, to, isIncreasing: false, hasChange: false, staticSlots);
            }

            bool increasing = to > from;
            int delta = Math.Abs(to - from);
            int maxLen = Math.Max(prevStr.Length, nextStr.Length);
            string prevPad = prevStr.PadLeft(maxLen, ' ');
            string nextPad = nextStr.PadLeft(maxLen, ' ');
            var slots = new RollingDigitSlotPlan[maxLen];

            for (int i = 0; i < maxLen; i++)
            {
                char oldCh = prevPad[i];
                char newCh = nextPad[i];

                if (oldCh == ' ' && newCh != ' ')
                {
                    int newDigit = newCh - '0';
                    slots[i] = new RollingDigitSlotPlan(
                        RollingDigitSlotKind.Appearing,
                        -1,
                        newDigit,
                        new[] { newDigit });
                }
                else if (oldCh != ' ' && newCh == ' ')
                {
                    int oldDigit = oldCh - '0';
                    slots[i] = new RollingDigitSlotPlan(
                        RollingDigitSlotKind.Disappearing,
                        oldDigit,
                        -1,
                        new[] { oldDigit });
                }
                else if (oldCh == newCh)
                {
                    int digit = newCh - '0';
                    slots[i] = new RollingDigitSlotPlan(
                        RollingDigitSlotKind.Unchanged,
                        digit,
                        digit,
                        new[] { digit });
                }
                else
                {
                    int oldDigit = oldCh - '0';
                    int newDigit = newCh - '0';
                    bool isOnesPlace = i == maxLen - 1;
                    int slotCap = (delta >= 10 && isOnesPlace)
                        ? clampedMaxSteps
                        : Math.Max(1, clampedMaxSteps - 1);
                    int[] seq = BuildDigitSequence(oldDigit, newDigit, increasing, slotCap);
                    slots[i] = new RollingDigitSlotPlan(
                        RollingDigitSlotKind.Rolling,
                        oldDigit,
                        newDigit,
                        seq);
                }
            }

            return new RollingNumberTransitionPlan(from, to, increasing, hasChange: true, slots);
        }

        public static int[] BuildDigitSequence(int fromDigit, int toDigit, bool increasing, int maxSteps)
        {
            int from = ((fromDigit % 10) + 10) % 10;
            int to = ((toDigit % 10) + 10) % 10;
            if (from == to)
            {
                return new[] { from };
            }

            int cap = maxSteps < 1 ? 1 : maxSteps;
            int diff = increasing
                ? (to - from + 10) % 10
                : (from - to + 10) % 10;
            int steps = Math.Min(diff, cap);

            var path = new List<int>(steps + 1) { from };
            for (int s = 1; s < steps; s++)
            {
                int offset = (int)Math.Round((double)(diff * s) / steps);
                int digit = increasing
                    ? (from + offset) % 10
                    : (from - offset + 20) % 10;
                if (digit != path[path.Count - 1] && digit != to)
                {
                    path.Add(digit);
                }
            }

            path.Add(to);
            return path.ToArray();
        }
    }
}
