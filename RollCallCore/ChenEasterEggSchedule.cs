using System;
using System.Globalization;

namespace RollCallCore
{
    /// <summary>
    /// Timetable that decides whether the 陈文俊 easter egg may run at a given local time
    /// and maps each 40-minute class period to a stable, restart-persistent LessonId.
    /// Every window is half-open, i.e. [start, end): 08:10 is open, 08:50 is already closed.
    ///
    /// 周一至周五: 08:10-08:50 / 09:00-09:40 / 10:30-11:10 / 11:20-12:00
    ///             14:20-15:00 / 15:15-15:55 / 16:05-16:45 / 16:55-17:35
    /// 周六:       07:40-08:20 / 08:30-09:10 / 09:20-10:00 / 10:30-11:10 / 11:20-12:00
    ///             13:30-14:10 / 14:20-15:00
    /// 周日:       全天关闭
    /// </summary>
    public static class ChenEasterEggSchedule
    {
        // Minutes after local midnight; starts[i] pairs with ends[i].
        private static readonly int[] WeekdayStarts = { 490, 540, 630, 680, 860, 915, 965, 1015 };
        private static readonly int[] WeekdayEnds = { 530, 580, 670, 720, 900, 955, 1005, 1055 };

        private static readonly int[] SaturdayStarts = { 460, 510, 560, 630, 680, 810, 860 };
        private static readonly int[] SaturdayEnds = { 500, 550, 600, 670, 720, 850, 900 };

        /// <summary>
        /// Whether the easter egg is allowed to run at the given local clock time.
        /// </summary>
        public static bool IsActiveAt(DateTime localNow)
        {
            string _;
            return TryGetActiveLessonId(localNow, out _);
        }

        /// <summary>
        /// Returns true and outputs a deterministic per-period LessonId (e.g. "2026-12-25-W01"
        /// or "2026-12-26-S03") when localNow falls inside a scheduled class window.
        /// Returns false and empty string outside class hours (breaks, after school, Sunday).
        /// </summary>
        public static bool TryGetActiveLessonId(DateTime localNow, out string lessonId)
        {
            TimeSpan _;
            TimeSpan __;
            return TryGetActiveLessonWindow(localNow, out lessonId, out _, out __);
        }

        /// <summary>
        /// Returns the active lesson ID and half-open [start, end) time-of-day bounds for localNow.
        /// </summary>
        public static bool TryGetActiveLessonWindow(
            DateTime localNow,
            out string lessonId,
            out TimeSpan windowStart,
            out TimeSpan windowEnd)
        {
            lessonId = string.Empty;
            windowStart = TimeSpan.Zero;
            windowEnd = TimeSpan.Zero;

            int[] starts;
            int[] ends;
            string dayPrefix;
            if (!TryGetWindows(localNow.DayOfWeek, out starts, out ends, out dayPrefix))
            {
                return false;
            }

            double minutes = localNow.TimeOfDay.TotalMinutes;
            for (int i = 0; i < starts.Length; i++)
            {
                if (minutes >= starts[i] && minutes < ends[i])
                {
                    lessonId = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:yyyy-MM-dd}-{1}{2:00}",
                        localNow.Date,
                        dayPrefix,
                        i + 1);
                    windowStart = TimeSpan.FromMinutes(starts[i]);
                    windowEnd = TimeSpan.FromMinutes(ends[i]);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Whether the given day has any open window at all (Sunday returns false).
        /// </summary>
        public static bool HasScheduleFor(DayOfWeek day)
        {
            int[] starts;
            int[] ends;
            string dayPrefix;
            return TryGetWindows(day, out starts, out ends, out dayPrefix);
        }

        private static bool TryGetWindows(DayOfWeek day, out int[] starts, out int[] ends, out string dayPrefix)
        {
            if (day >= DayOfWeek.Monday && day <= DayOfWeek.Friday)
            {
                starts = WeekdayStarts;
                ends = WeekdayEnds;
                dayPrefix = "W";
                return true;
            }

            if (day == DayOfWeek.Saturday)
            {
                starts = SaturdayStarts;
                ends = SaturdayEnds;
                dayPrefix = "S";
                return true;
            }

            starts = null;
            ends = null;
            dayPrefix = string.Empty;
            return false;
        }
    }
}