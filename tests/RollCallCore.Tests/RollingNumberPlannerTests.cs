using System;
using RollCallCore;
using Xunit;

namespace RollCallCore.Tests
{
    public class RollingNumberPlannerTests
    {
        [Fact]
        public void EasingCurves_AreStrictlyMonotonicWithZeroOvershootAndExactEndpoints()
        {
            Assert.Equal(0.0, RollingNumberPlanner.CubicOut(-0.5), 10);
            Assert.Equal(0.0, RollingNumberPlanner.CubicOut(0.0), 10);
            Assert.Equal(1.0, RollingNumberPlanner.CubicOut(1.0), 10);
            Assert.Equal(1.0, RollingNumberPlanner.CubicOut(1.5), 10);

            Assert.Equal(0.0, RollingNumberPlanner.QuintOut(-0.5), 10);
            Assert.Equal(0.0, RollingNumberPlanner.QuintOut(0.0), 10);
            Assert.Equal(1.0, RollingNumberPlanner.QuintOut(1.0), 10);
            Assert.Equal(1.0, RollingNumberPlanner.QuintOut(1.5), 10);

            double prevCubic = 0.0;
            double prevQuint = 0.0;
            for (int i = 1; i <= 100; i++)
            {
                double t = i / 100.0;
                double c = RollingNumberPlanner.CubicOut(t);
                double q = RollingNumberPlanner.QuintOut(t);
                Assert.True(c > prevCubic && c <= 1.0, $"CubicOut must be strictly increasing in (0,1]: t={t}, c={c}, prev={prevCubic}");
                Assert.True(q > prevQuint && q <= 1.0, $"QuintOut must be strictly increasing in (0,1]: t={t}, q={q}, prev={prevQuint}");
                prevCubic = c;
                prevQuint = q;
            }
        }

        [Fact]
        public void BuildPlan_EqualValues_ProducesStaticUnchangedSlots()
        {
            RollingNumberTransitionPlan plan = RollingNumberPlanner.BuildPlan(38, 38);
            Assert.False(plan.HasChange);
            Assert.Equal(2, plan.Slots.Length);
            Assert.Equal(RollingDigitSlotKind.Unchanged, plan.Slots[0].Kind);
            Assert.Equal(3, plan.Slots[0].NewDigit);
            Assert.Equal(RollingDigitSlotKind.Unchanged, plan.Slots[1].Kind);
            Assert.Equal(8, plan.Slots[1].NewDigit);
        }

        [Fact]
        public void BuildPlan_SingleStepIncrementAndDecrement_RespectsDirectionAndOnlyRollsChangedDigit()
        {
            RollingNumberTransitionPlan inc = RollingNumberPlanner.BuildPlan(35, 36);
            Assert.True(inc.HasChange);
            Assert.True(inc.IsIncreasing);
            Assert.Equal(2, inc.Slots.Length);
            Assert.Equal(RollingDigitSlotKind.Unchanged, inc.Slots[0].Kind);
            Assert.Equal(RollingDigitSlotKind.Rolling, inc.Slots[1].Kind);
            Assert.Equal(new[] { 5, 6 }, inc.Slots[1].Digits);

            RollingNumberTransitionPlan dec = RollingNumberPlanner.BuildPlan(36, 35);
            Assert.True(dec.HasChange);
            Assert.False(dec.IsIncreasing);
            Assert.Equal(RollingDigitSlotKind.Unchanged, dec.Slots[0].Kind);
            Assert.Equal(RollingDigitSlotKind.Rolling, dec.Slots[1].Kind);
            Assert.Equal(new[] { 6, 5 }, dec.Slots[1].Digits);
        }

        [Fact]
        public void BuildPlan_WidthExpansionAndContraction_MarksAppearingAndDisappearingSlots()
        {
            RollingNumberTransitionPlan expand = RollingNumberPlanner.BuildPlan(9, 10);
            Assert.True(expand.IsIncreasing);
            Assert.Equal(2, expand.Slots.Length);
            Assert.Equal(RollingDigitSlotKind.Appearing, expand.Slots[0].Kind);
            Assert.Equal(1, expand.Slots[0].NewDigit);
            Assert.Equal(RollingDigitSlotKind.Rolling, expand.Slots[1].Kind);
            Assert.Equal(new[] { 9, 0 }, expand.Slots[1].Digits);

            RollingNumberTransitionPlan contract = RollingNumberPlanner.BuildPlan(10, 9);
            Assert.False(contract.IsIncreasing);
            Assert.Equal(2, contract.Slots.Length);
            Assert.Equal(RollingDigitSlotKind.Disappearing, contract.Slots[0].Kind);
            Assert.Equal(1, contract.Slots[0].OldDigit);
            Assert.Equal(RollingDigitSlotKind.Rolling, contract.Slots[1].Kind);
            Assert.Equal(new[] { 0, 9 }, contract.Slots[1].Digits);
        }

        [Fact]
        public void BuildPlan_LargeJump38To0And0To38_CapsStepsToAtMostFour()
        {
            RollingNumberTransitionPlan down = RollingNumberPlanner.BuildPlan(38, 0);
            Assert.False(down.IsIncreasing);
            Assert.Equal(2, down.Slots.Length);
            Assert.Equal(RollingDigitSlotKind.Disappearing, down.Slots[0].Kind);
            Assert.Equal(3, down.Slots[0].OldDigit);
            Assert.Equal(RollingDigitSlotKind.Rolling, down.Slots[1].Kind);
            Assert.Equal(8, down.Slots[1].Digits[0]);
            Assert.Equal(0, down.Slots[1].Digits[down.Slots[1].Digits.Length - 1]);
            Assert.InRange(down.Slots[1].Digits.Length, 2, RollingNumberPlanner.DefaultMaxSteps + 1);

            RollingNumberTransitionPlan up = RollingNumberPlanner.BuildPlan(0, 38);
            Assert.True(up.IsIncreasing);
            Assert.Equal(2, up.Slots.Length);
            Assert.Equal(RollingDigitSlotKind.Appearing, up.Slots[0].Kind);
            Assert.Equal(3, up.Slots[0].NewDigit);
            Assert.Equal(RollingDigitSlotKind.Rolling, up.Slots[1].Kind);
            Assert.Equal(0, up.Slots[1].Digits[0]);
            Assert.Equal(8, up.Slots[1].Digits[up.Slots[1].Digits.Length - 1]);
            Assert.InRange(up.Slots[1].Digits.Length, 2, RollingNumberPlanner.DefaultMaxSteps + 1);
        }

        [Fact]
        public void BuildPlan_NegativeInputsClampCleanlyToZero()
        {
            RollingNumberTransitionPlan plan = RollingNumberPlanner.BuildPlan(-5, 12);
            Assert.Equal(0, plan.FromValue);
            Assert.Equal(12, plan.ToValue);
            Assert.True(plan.IsIncreasing);
            Assert.Equal(RollingDigitSlotKind.Appearing, plan.Slots[0].Kind);
            Assert.Equal(1, plan.Slots[0].NewDigit);
        }
    }
}
