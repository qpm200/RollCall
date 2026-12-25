using System;

namespace RollCallCore
{
    /// <summary>
    /// Timetable that decides whether the 陈文俊 easter egg may run at a given local time.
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
            int[] starts;
            int[] ends;
            if (!TryGetWindows(localNow.DayOfWeek, out starts, out ends))
            {
                return false;
            }

            double minutes = localNow.TimeOfDay.TotalMinutes;
            for (int i = 0; i < starts.Length; i++)
            {
                if (minutes >= starts[i] && minutes < ends[i])
                {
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
            return TryGetWindows(day, out starts, out ends);
        }

        private static bool TryGetWindows(DayOfWeek day, out int[] starts, out int[] ends)
        {
            if (day >= DayOfWeek.Monday && day <= DayOfWeek.Friday)
            {
                starts = WeekdayStarts;
                ends = WeekdayEnds;
                return true;
            }

            if (day == DayOfWeek.Saturday)
            {
                starts = SaturdayStarts;
                ends = SaturdayEnds;
                return true;
            }

            starts = null;
            ends = null;
            return false;
        }
    }
}