using System;
using System.Collections.Generic;
using System.Linq;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.ViewModels;
using Xunit;

namespace RollCallCore.Tests
{
    public class DualRingDialTests
    {
        private static readonly string[] SampleClass = new[]
        {
            "陈文俊", "陈思宇", "陈嘉豪", "陈欣怡", "陈若曦",
            "王宇轩", "王思涵", "王明哲", "王致远",
            "李思远", "李浩然", "李佳怡", "李知行",
            "张明明", "张子墨", "张欣妍", "张景澄",
            "林岚", "林子涵", "林嘉琪", "周辰", "周雨桐"
        };

        [Fact]
        public void DualRingDialLayout_Max24Slots_UniqueChars_AlwaysContainsWinner()
        {
            DualRingDialLayout layout = DualRingDialLayout.Build(SampleClass, guaranteedWinner: "张明明", deterministicSeed: 42);

            Assert.Equal(DualRingDialLayout.MaxDialCharacters, layout.Nodes.Count);
            Assert.True(layout.HasInnerRing);
            Assert.Equal(layout.Nodes.Count, layout.Nodes.Select(n => n.Character).Distinct().Count());

            Assert.True(layout.TryGetNode('张', out _));
            Assert.True(layout.TryGetNode('明', out _));

            Assert.Equal(12, layout.Nodes.Count(n => n.RingIndex == 0));
            Assert.Equal(12, layout.Nodes.Count(n => n.RingIndex == 1));
        }

        [Fact]
        public void DualRingDialLayout_SmallRosterUnder12Chars_UsesOuterRingOnly()
        {
            DualRingDialLayout layout = DualRingDialLayout.Build(new[] { "林岚", "周辰" }, guaranteedWinner: "林岚", deterministicSeed: 7);

            Assert.Equal(4, layout.Nodes.Count);
            Assert.False(layout.HasInnerRing);
            Assert.All(layout.Nodes, n => Assert.Equal(0, n.RingIndex));
            Assert.True(layout.TryGetNode('林', out _));
            Assert.True(layout.TryGetNode('岚', out _));
        }

        [Fact]
        public void DualRingDialPhysics_SequentialLockDetectsDuplicateCharAndRaisesReadyToCollapse()
        {
            DualRingDialLayout layout = DualRingDialLayout.Build(SampleClass, guaranteedWinner: "张明明", deterministicSeed: 99);
            var physics = new DualRingDialPhysics();
            bool collapsed = false;
            physics.ReadyToCollapse += () => collapsed = true;

            physics.StartSpinning(layout);
            for (int i = 0; i < 30; i++)
            {
                physics.Step(1.0 / 60.0);
            }

            Assert.Equal(DualRingDialPhase.Spinning, physics.Phase);
            DialHubVisualState spinHub = physics.GetHubVisualState();
            Assert.True(spinHub.RadiusDip > 10.0);

            physics.BeginLocking("张明明");
            for (int i = 0; i < 360 && !collapsed; i++)
            {
                physics.Step(1.0 / 60.0);
            }

            Assert.True(collapsed);
            Assert.Equal(DualRingDialPhase.Collapsing, physics.Phase);
            Assert.Equal(3, physics.Hands.Count);
            Assert.All(physics.Hands, h => Assert.True(h.IsLocked));

            // Verify exact angular landing (< 1e-4 rad) and distinct lock shapes
            Assert.True(layout.TryGetNode('张', out DialCharNode zhang));
            Assert.True(layout.TryGetNode('明', out DialCharNode ming));
            Assert.InRange(Math.Abs(physics.Hands[0].AngleRad - zhang.AngleRad), 0.0, 1e-4);
            Assert.InRange(Math.Abs(physics.Hands[1].AngleRad - ming.AngleRad), 0.0, 1e-4);
            Assert.InRange(Math.Abs(physics.Hands[2].AngleRad - ming.AngleRad), 0.0, 1e-4);
            Assert.Equal(MaterialShapeKind.SoftBurst, physics.Hands[0].LockShape);
            Assert.Equal(MaterialShapeKind.Cookie7Sided, physics.Hands[1].LockShape);
            Assert.Equal(MaterialShapeKind.Clover4Leaf, physics.Hands[2].LockShape);

            Dictionary<char, int> counts = physics.GetLockedCharCounts();
            Assert.Equal(1, counts['张']);
            Assert.Equal(2, counts['明']);
        }

        [Fact]
        public void DualRingDialPhysics_FastForwardLockAll_LocksAllHandsImmediately()
        {
            DualRingDialLayout layout = DualRingDialLayout.Build(SampleClass, guaranteedWinner: "陈文俊", deterministicSeed: 11);
            var physics = new DualRingDialPhysics();
            physics.StartSpinning(layout);
            physics.BeginLocking("陈文俊");
            physics.FastForwardLockAll();

            Assert.Equal(DualRingDialPhase.Celebrating, physics.Phase);
            Assert.Equal(3, physics.Hands.Count);
            Assert.All(physics.Hands, h =>
            {
                Assert.True(h.IsLocked);
                Assert.InRange(h.TiltRad, 0.15, 0.25);
            });
        }

        [Fact]
        public void MemoryRollCallService_StagedPreDraw_CancelDoesNotPolluteWeightsAndStopCommitsExactWinner()
        {
            using var service = new MemoryRollCallService(new Random(12345));
            service.LoadNames(SampleClass);

            // 1. Start staged pre-draw, then cancel -> zero draw count or weight mutation!
            string staged1 = service.StartRollingWithStagedWinner();
            Assert.False(string.IsNullOrEmpty(staged1));
            Assert.Equal(0, service.TotalDrawCount);
            service.CancelRolling();
            Assert.Equal(0, service.TotalDrawCount);
            Assert.False(service.IsRolling);

            // 2. Start staged pre-draw, then stop -> commits exact staged winner!
            string staged2 = service.StartRollingWithStagedWinner();
            Assert.False(string.IsNullOrEmpty(staged2));
            Assert.Equal(0, service.TotalDrawCount);
            service.StopRolling();

            Assert.Equal(staged2, service.CurrentName);
            Assert.Equal(1, service.TotalDrawCount);
            LeaderboardItem winnerRow = service.GetLeaderboard().Single(x => x.Name == staged2);
            Assert.Equal(1, winnerRow.DrawCount);
        }
    }
}
