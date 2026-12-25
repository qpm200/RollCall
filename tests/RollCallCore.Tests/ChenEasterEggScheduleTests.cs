using System;
using Xunit;

namespace RollCallCore.Tests
{
    public class ChenEasterEggScheduleTests
    {
        // 2026-12-21 is a Monday, so day offsets can be derived from it.
        private static readonly DateTime MondayMidnight =
            new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Local);

        private static DateTime At(DayOfWeek day, int hour, int minute, int second = 0)
        {
            int offset = ((int)day + 7 - (int)DayOfWeek.Monday) % 7;
            return MondayMidnight.AddDays(offset).AddHours(hour).AddMinutes(minute).AddSeconds(second);
        }

        [Theory]
        // 周一至周五：08:10-08:50
        [InlineData(DayOfWeek.Monday, 8, 9, 59, false)]
        [InlineData(DayOfWeek.Monday, 8, 10, 0, true)]
        [InlineData(DayOfWeek.Monday, 8, 49, 59, true)]
        [InlineData(DayOfWeek.Monday, 8, 50, 0, false)]
        // 09:00-09:40
        [InlineData(DayOfWeek.Tuesday, 8, 59, 59, false)]
        [InlineData(DayOfWeek.Tuesday, 9, 0, 0, true)]
        [InlineData(DayOfWeek.Tuesday, 9, 40, 0, false)]
        // 10:30-11:10 与 11:20-12:00（中间 10 分钟课间关闭）
        [InlineData(DayOfWeek.Wednesday, 10, 29, 59, false)]
        [InlineData(DayOfWeek.Wednesday, 10, 30, 0, true)]
        [InlineData(DayOfWeek.Wednesday, 11, 10, 0, false)]
        [InlineData(DayOfWeek.Thursday, 11, 20, 0, true)]
        [InlineData(DayOfWeek.Thursday, 12, 0, 0, false)]
        // 下午 14:20-15:00 / 15:15-15:55 / 16:05-16:45 / 16:55-17:35
        [InlineData(DayOfWeek.Friday, 12, 30, 0, false)]
        [InlineData(DayOfWeek.Friday, 14, 20, 0, true)]
        [InlineData(DayOfWeek.Friday, 15, 0, 0, false)]
        [InlineData(DayOfWeek.Friday, 15, 15, 0, true)]
        [InlineData(DayOfWeek.Friday, 15, 55, 0, false)]
        [InlineData(DayOfWeek.Friday, 16, 5, 0, true)]
        [InlineData(DayOfWeek.Friday, 16, 45, 0, false)]
        [InlineData(DayOfWeek.Friday, 16, 55, 0, true)]
        [InlineData(DayOfWeek.Friday, 17, 34, 59, true)]
        [InlineData(DayOfWeek.Friday, 17, 35, 0, false)]
        // 周六：07:40-08:20 / 08:30-09:10 / 09:20-10:00 / 10:30-11:10 / 11:20-12:00
        //       13:30-14:10 / 14:20-15:00
        [InlineData(DayOfWeek.Saturday, 7, 39, 59, false)]
        [InlineData(DayOfWeek.Saturday, 7, 40, 0, true)]
        [InlineData(DayOfWeek.Saturday, 8, 20, 0, false)]
        [InlineData(DayOfWeek.Saturday, 8, 30, 0, true)]
        [InlineData(DayOfWeek.Saturday, 9, 20, 0, true)]
        [InlineData(DayOfWeek.Saturday, 10, 0, 0, false)]
        [InlineData(DayOfWeek.Saturday, 12, 0, 0, false)]
        [InlineData(DayOfWeek.Saturday, 13, 30, 0, true)]
        [InlineData(DayOfWeek.Saturday, 14, 10, 0, false)]
        [InlineData(DayOfWeek.Saturday, 14, 20, 0, true)]
        [InlineData(DayOfWeek.Saturday, 15, 0, 0, false)]
        // 周日全天关闭
        [InlineData(DayOfWeek.Sunday, 8, 30, 0, false)]
        [InlineData(DayOfWeek.Sunday, 9, 0, 0, false)]
        [InlineData(DayOfWeek.Sunday, 14, 30, 0, false)]
        public void IsActiveAt_MatchesTimetable(DayOfWeek day, int hour, int minute, int second, bool expected)
        {
            Assert.Equal(expected, ChenEasterEggSchedule.IsActiveAt(At(day, hour, minute, second)));
        }

        [Fact]
        public void HasScheduleFor_IsTrueMondayToSaturdayAndFalseOnSunday()
        {
            Assert.True(ChenEasterEggSchedule.HasScheduleFor(DayOfWeek.Monday));
            Assert.True(ChenEasterEggSchedule.HasScheduleFor(DayOfWeek.Friday));
            Assert.True(ChenEasterEggSchedule.HasScheduleFor(DayOfWeek.Saturday));
            Assert.False(ChenEasterEggSchedule.HasScheduleFor(DayOfWeek.Sunday));
        }

        [Fact]
        public void IsActiveAt_EveryWindowStartIsOpenAndEveryWindowEndIsClosed()
        {
            int[][] weekdayStarts =
            {
                new[] { 8, 10 }, new[] { 9, 0 }, new[] { 10, 30 }, new[] { 11, 20 },
                new[] { 14, 20 }, new[] { 15, 15 }, new[] { 16, 5 }, new[] { 16, 55 }
            };
            int[][] weekdayEnds =
            {
                new[] { 8, 50 }, new[] { 9, 40 }, new[] { 11, 10 }, new[] { 12, 0 },
                new[] { 15, 0 }, new[] { 15, 55 }, new[] { 16, 45 }, new[] { 17, 35 }
            };

            for (int i = 0; i < weekdayStarts.Length; i++)
            {
                DateTime open = At(DayOfWeek.Monday, weekdayStarts[i][0], weekdayStarts[i][1]);
                DateTime closed = At(DayOfWeek.Monday, weekdayEnds[i][0], weekdayEnds[i][1]);
                Assert.True(ChenEasterEggSchedule.IsActiveAt(open));
                Assert.False(ChenEasterEggSchedule.IsActiveAt(closed));
            }
        }

        [Fact]
        public void TryGetActiveLessonId_MapsSameClassConsistentlyAndTransitionsAcrossPeriods()
        {
            Assert.True(ChenEasterEggSchedule.TryGetActiveLessonId(At(DayOfWeek.Monday, 8, 10, 0), out string id1Start));
            Assert.True(ChenEasterEggSchedule.TryGetActiveLessonId(At(DayOfWeek.Monday, 8, 49, 59), out string id1End));
            Assert.Equal("2026-12-21-W01", id1Start);
            Assert.Equal(id1Start, id1End);

            Assert.False(ChenEasterEggSchedule.TryGetActiveLessonId(At(DayOfWeek.Monday, 8, 55, 0), out string breakId));
            Assert.Equal(string.Empty, breakId);

            Assert.True(ChenEasterEggSchedule.TryGetActiveLessonId(At(DayOfWeek.Monday, 9, 0, 0), out string id2));
            Assert.Equal("2026-12-21-W02", id2);
            Assert.NotEqual(id1Start, id2);

            Assert.True(ChenEasterEggSchedule.TryGetActiveLessonId(At(DayOfWeek.Saturday, 7, 45, 0), out string sat1));
            Assert.Equal("2026-12-26-S01", sat1);

            Assert.False(ChenEasterEggSchedule.TryGetActiveLessonId(At(DayOfWeek.Sunday, 9, 0, 0), out string sunId));
            Assert.Equal(string.Empty, sunId);
        }
    }
}