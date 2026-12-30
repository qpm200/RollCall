#nullable enable
using System;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using Xunit;

namespace RollCallCore.Tests;

public class LiquidGlassTests
{
    [Fact]
    public void UiStyleHelper_ParsesAndFormatsLiquidGlass()
    {
        Assert.Equal(AppUiStyle.LiquidGlass, UiStyleHelper.ParseStyle("LiquidGlass"));
        Assert.Equal(AppUiStyle.LiquidGlass, UiStyleHelper.ParseStyle("ios"));
        Assert.Equal(AppUiStyle.LiquidGlass, UiStyleHelper.ParseStyle("apple"));
        Assert.Equal("LiquidGlass", UiStyleHelper.ToSettingValue(AppUiStyle.LiquidGlass));
        Assert.Equal("Apple 液态玻璃", UiStyleHelper.GetStyleDisplayName(AppUiStyle.LiquidGlass));
        Assert.Equal("液态玻璃", UiStyleHelper.GetStyleShortName(AppUiStyle.LiquidGlass));

        WindowSizeDip compact = UiStyleWindowMetrics.GetMainWindowSize(AppUiStyle.LiquidGlass, expanded: false);
        WindowSizeDip expanded = UiStyleWindowMetrics.GetMainWindowSize(AppUiStyle.LiquidGlass, expanded: true);
        Assert.Equal(420 + 48, compact.Width);
        Assert.Equal(188 + 48, compact.Height);
        Assert.Equal(468 + 48, expanded.Width);
        Assert.Equal(218 + 48, expanded.Height);
    }

    [Theory]
    [InlineData(0.0, 420.0, 188.0, 39.0)]
    [InlineData(1.0, 468.0, 218.0, 34.0)]
    public void IslandLayout_HasEightNonOverlappingCapsules_AndAccurateGapClickThrough(
        double expandT,
        double expectedCoreW,
        double expectedCoreH,
        double expectedHeroR)
    {
        double canvasW = expectedCoreW + 48.0;
        double canvasH = expectedCoreH + 48.0;
        LiquidGlassIslandFrame frame = LiquidGlassIslandLayout.Compute(canvasW, canvasH, expandT);

        Assert.Equal(expectedCoreW, frame.CoreWidth);
        Assert.Equal(expectedCoreH, frame.CoreHeight);
        Assert.Equal(expectedHeroR, frame.HeroPill.Radius);

        GlassRoundedRect[] capsules = frame.GetAllCapsules();
        Assert.Equal(8, capsules.Length);

        // Verify pairwise zero overlap across all 8 separated floating capsules
        for (int i = 0; i < capsules.Length; i++)
        {
            Assert.True(capsules[i].EffectiveRadius <= Math.Min(capsules[i].Width, capsules[i].Height) * 0.5 + 1e-6);
            for (int j = i + 1; j < capsules.Length; j++)
            {
                Assert.False(capsules[i].Intersects(capsules[j]), $"Capsule {i} overlapped capsule {j}");
            }
        }

        // Center of every capsule must hit (non-click-through)
        foreach (GlassRoundedRect c in capsules)
        {
            Assert.True(LiquidGlassIslandLayout.HitTestFloatingIslands(frame, c.CenterX, c.CenterY));
        }

        // Open desktop air between TitlePill and TogglePill in Top Row MUST click-through!
        double gapTopX = (frame.TitlePill.Right + frame.TogglePill.X) * 0.5;
        double gapTopY = frame.TitlePill.CenterY;
        Assert.False(LiquidGlassIslandLayout.HitTestFloatingIslands(frame, gapTopX, gapTopY));
        Assert.Equal(LiquidGlassHitPart.Gap, LiquidGlassIslandLayout.HitTestPart(frame, gapTopX, gapTopY));

        // Vertical air gap between Top Row and Hero Capsule MUST click-through!
        double gapMidY = (frame.TitlePill.Bottom + frame.HeroPill.Y) * 0.5;
        Assert.False(LiquidGlassIslandLayout.HitTestFloatingIslands(frame, frame.HeroPill.CenterX, gapMidY));

        // Vertical air gap between Hero Capsule and Bottom Row MUST click-through!
        double gapBotY = (frame.HeroPill.Bottom + frame.PrimaryPill.Y) * 0.5;
        Assert.False(LiquidGlassIslandLayout.HitTestFloatingIslands(frame, frame.HeroPill.CenterX, gapBotY));

        // Outer shadow margin MUST click-through when menu is closed
        Assert.False(LiquidGlassIslandLayout.HitTestFloatingIslands(frame, 4.0, 4.0));

        // When menu is open or dragging, window MUST intercept clicks (no accidental fall-through)
        Assert.True(LiquidGlassIslandLayout.HitTestFloatingIslands(frame, gapTopX, gapTopY, menuOpen: true));
        Assert.True(LiquidGlassIslandLayout.HitTestFloatingIslands(frame, gapTopX, gapTopY, isDragging: true));
    }

    [Fact]
    public void Optics_CircularBevelZeroAtCenter_MonotonicAtRim_AndOrthogonalDispersion()
    {
        var hero = new GlassRoundedRect(24.0, 72.0, 420.0, 78.0, 39.0);
        LiquidGlassMaterialSpec spec = LiquidGlassMaterialSpec.CreateHeroPane(isDark: false, liveRefraction: true);

        // Center of hero capsule has inset = 39dp > 20dp bevel -> strictly 0 shift & 0 dispersion
        OpticalSampleResult center = LiquidGlassOptics.Evaluate(hero, hero.CenterX, hero.CenterY, spec);
        Assert.Equal(1.0, center.Coverage, precision: 6);
        Assert.Equal(0.0, center.ShiftXDip, precision: 6);
        Assert.Equal(0.0, center.ShiftYDip, precision: 6);
        Assert.Equal(0.0, center.DispersionXDip, precision: 6);
        Assert.Equal(0.0, center.DispersionYDip, precision: 6);

        // Near top rim (inset = 2dp vs 8dp): refraction magnitude decreases monotonically moving inward
        OpticalSampleResult nearRim = LiquidGlassOptics.Evaluate(hero, hero.CenterX, hero.Y + 2.0, spec);
        OpticalSampleResult midBevel = LiquidGlassOptics.Evaluate(hero, hero.CenterX, hero.Y + 8.0, spec);
        Assert.True(Math.Abs(nearRim.ShiftYDip) > Math.Abs(midBevel.ShiftYDip));
        Assert.True(Math.Abs(midBevel.ShiftYDip) > 0.0);

        // Orthogonal dispersion normal.yx: on top edge (nx=0, ny=-1), dispersion is purely horizontal (DispersionX != 0, DispersionY == 0)
        Assert.True(Math.Abs(nearRim.DispersionXDip) > 0.5);
        Assert.Equal(0.0, nearRim.DispersionYDip, precision: 6);

        // Beyond PartReachDip (10.5dp), dispersion is strictly 0
        OpticalSampleResult deepInside = LiquidGlassOptics.Evaluate(hero, hero.CenterX, hero.Y + 12.0, spec);
        Assert.Equal(0.0, deepInside.DispersionXDip, precision: 6);
        Assert.Equal(0.0, deepInside.DispersionYDip, precision: 6);

        // iOS 27 0.67dp dark side hairline is stronger on lateral edge than top edge
        OpticalSampleResult sideEdge = LiquidGlassOptics.Evaluate(hero, hero.X + 0.3, hero.CenterY, spec);
        OpticalSampleResult topEdge = LiquidGlassOptics.Evaluate(hero, hero.CenterX, hero.Y + 0.3, spec);
        Assert.True(sideEdge.DarkHairline > topEdge.DarkHairline);

        // Raised transparent LensContent droplet has zero milky tint and outward shift near bevel
        LiquidGlassMaterialSpec dropletSpec = LiquidGlassMaterialSpec.CreateSpotlightDroplet(isDark: false);
        Assert.Equal(0.0, dropletSpec.TintA, precision: 6);
        GlassRoundedRect droplet = LiquidGlassIslandLayout.ComputeSpotlightDropletRect(hero, dropletScale: 1.0);
        OpticalSampleResult dropletLip = LiquidGlassOptics.Evaluate(droplet, droplet.CenterX, droplet.Y + 4.0, dropletSpec);
        Assert.True(dropletLip.ShiftYDip < 0.0); // Outward along ny = -1
        Assert.True(Math.Abs(dropletLip.DispersionXDip) > 1.0);
    }

    [Fact]
    public void SpotlightPhysics_BrakesAccuratelyToWinner_TriggersTaptic_AndCollapses()
    {
        var physics = new LiquidGlassSpotlightPhysics();
        string[] roster = new[] { "苏玉婷", "陈思枚", "陈文俊", "黄馨莹", "张学诚", "徐婧雯" };

        int tapticEvents = 0;
        bool settled = false;
        physics.TapticTick += () => tapticEvents++;
        physics.RevealSettled += () => settled = true;

        physics.StartRolling(roster);
        Assert.Equal(LiquidGlassSpotlightPhase.Rolling, physics.Phase);

        for (int i = 0; i < 45; i++)
        {
            physics.Step(1.0 / 60.0);
        }

        Assert.True(tapticEvents >= 2);
        Assert.True(physics.ExpandProgress > 0.7);
        Assert.True(physics.DropletPresence > 0.7);

        physics.BeginBraking("张学诚");
        Assert.Equal(LiquidGlassSpotlightPhase.Braking, physics.Phase);

        // Step past the 1.05s brake window
        for (int i = 0; i < 70; i++)
        {
            physics.Step(1.0 / 60.0);
        }

        Assert.Equal(LiquidGlassSpotlightPhase.Holding, physics.Phase);
        Assert.Equal("张学诚", physics.GetCurrentCenterName());
        double fracErr = Math.Abs(physics.ScrollPosition - Math.Round(physics.ScrollPosition));
        Assert.True(fracErr < 1e-4, $"Expected landing accuracy < 1e-4, got {fracErr}");

        // Continue through hold + collapse until RevealSettled fires
        for (int i = 0; i < 180 && !settled; i++)
        {
            physics.Step(1.0 / 60.0);
        }

        Assert.True(settled);
        Assert.Equal(LiquidGlassSpotlightPhase.Idle, physics.Phase);
        Assert.Equal(0.0, physics.ExpandProgress, precision: 4);
    }

    [Fact]
    public void SpotlightPhysics_HandlesEmptyPoolSafely()
    {
        var physics = new LiquidGlassSpotlightPhysics();
        physics.StartRolling(Array.Empty<string>());
        Assert.Equal(LiquidGlassSpotlightPhase.Idle, physics.Phase);
        Assert.Empty(physics.GetVisibleCards());
    }

    [Fact]
    public void MenuPhysics_RecedesParent095_UnfoldsChild112_ClampsViewport_AndRotatesChevron90Deg()
    {
        var menu = new LiquidGlassMenuPhysics();
        LiquidGlassMenuEntry[] rootItems = new[]
        {
            new LiquidGlassMenuEntry("refract", "桌面 58dp 实时折射", IsChecked: true),
            new LiquidGlassMenuEntry("sep1", "", IsSeparator: true),
            new LiquidGlassMenuEntry("style", "界面风格", Detail: "液态玻璃", HasSubmenu: true, SubmenuKey: "style"),
            new LiquidGlassMenuEntry("theme", "外观主题", Detail: "跟随系统", HasSubmenu: true, SubmenuKey: "theme")
        };
        LiquidGlassMenuEntry[] styleItems = new[]
        {
            new LiquidGlassMenuEntry("style_winui", "Windows 11 (Fluent)"),
            new LiquidGlassMenuEntry("style_md3", "Android Material 3"),
            new LiquidGlassMenuEntry("style_lg", "Apple 液态玻璃", IsChecked: true)
        };

        menu.OpenRoot(rootItems, widthDip: 210.0, animate: false);
        Assert.True(menu.IsOpen);
        Assert.Equal(1, menu.Depth);

        menu.PushSubmenu("style", styleItems, parentRowIndex: 2, widthDip: 180.0, animate: false);
        Assert.Equal(2, menu.Depth);

        var anchor = new GlassRoundedRect(340.0, 24.0, 36.0, 36.0, 18.0);
        ComputedMenuCardLayout[] layouts = menu.ComputeCardLayouts(anchor, viewportWidth: 468.0, viewportHeight: 520.0);
        Assert.Equal(2, layouts.Length);

        // Parent recedes to 0.95^1 with 90-degree (pi/2) chevron turn
        Assert.Equal(0.95, layouts[0].Scale, precision: 3);
        Assert.True(layouts[0].DimOverlayAlpha > 0.05);
        Assert.Equal(Math.PI * 0.5, layouts[0].ChevronTurnRad, precision: 4);

        // Child unfolds horizontally by 1.12x, stays clamped within viewport, and NEVER overlaps parent card
        Assert.Equal(Math.Round(180.0 * 1.12), layouts[1].Rect.Width, precision: 1);
        Assert.False(layouts[0].Rect.Intersects(layouts[1].Rect), "Cascading submenu must not overlap receding parent menu");
        Assert.True(layouts[1].Rect.X >= 12.0 - 0.5);
        Assert.True(layouts[1].Rect.Right <= 468.0 - 12.0 + 0.5);
        Assert.True(layouts[1].Rect.Y >= 12.0 - 0.5);
        Assert.True(layouts[1].Rect.Bottom <= 520.0 - 12.0 + 0.5);

        // Pop submenu returns parent back to scale 1.0 and chevron 0 rad
        menu.PopSubmenu(animate: false);
        Assert.Equal(1, menu.Depth);
        ComputedMenuCardLayout[] popped = menu.ComputeCardLayouts(anchor, viewportWidth: 468.0, viewportHeight: 520.0);
        Assert.Equal(1.0, popped[0].Scale, precision: 4);
        Assert.Equal(0.0, popped[0].ChevronTurnRad, precision: 4);
    }

    [Fact]
    public void SpringSolver_ConvergesCleanlyUnderAllApplePresets()
    {
        LiquidGlassSpringSpec[] presets = new[]
        {
            LiquidGlassSpringSpec.PressSwell,
            LiquidGlassSpringSpec.IslandExpand,
            LiquidGlassSpringSpec.TapticDetent,
            LiquidGlassSpringSpec.SwitchPos,
            LiquidGlassSpringSpec.SwitchLift,
            LiquidGlassSpringSpec.Jelly,
            LiquidGlassSpringSpec.MenuOpen,
            LiquidGlassSpringSpec.MenuCorners,
            LiquidGlassSpringSpec.MenuUnfold
        };

        foreach (LiquidGlassSpringSpec spec in presets)
        {
            var s = new LiquidGlassSpring(spec, 0.0) { Target = 1.0 };
            for (int i = 0; i < 240; i++)
            {
                s.Step(1.0 / 60.0);
            }

            Assert.True(Math.Abs(s.Value - 1.0) < 0.01, $"Spring ({spec.Stiffness}/{spec.Damping}) did not converge: {s.Value}");
        }
    }

    [Fact]
    public void DynamicIsland_CenteredPillGeometry_AndHitTesting()
    {
        double canvasW = LiquidGlassIslandLayout.CoreCompactWidth + LiquidGlassIslandLayout.DefaultShadowMargin * 2.0;
        GlassRoundedRect pill = LiquidGlassIslandLayout.ComputeDockedDynamicIslandRect(canvasW, topOriginOffsetY: 24.0);

        Assert.Equal(LiquidGlassIslandLayout.DynamicIslandWidth, pill.Width);
        Assert.Equal(LiquidGlassIslandLayout.DynamicIslandHeight, pill.Height);
        Assert.Equal(LiquidGlassIslandLayout.DynamicIslandRadius, pill.Radius);
        Assert.Equal(24.0, pill.Y);
        Assert.True(Math.Abs(pill.CenterX - canvasW * 0.5) <= 1.0);

        // Center and near-edge inside hit slop must hit; surrounding transparent sky must click-through
        Assert.True(LiquidGlassIslandLayout.HitTestDockedDynamicIsland(canvasW, pill.CenterX, pill.CenterY));
        Assert.True(LiquidGlassIslandLayout.HitTestDockedDynamicIsland(canvasW, pill.X - 2.0, pill.CenterY));
        Assert.False(LiquidGlassIslandLayout.HitTestDockedDynamicIsland(canvasW, 10.0, pill.CenterY));
        Assert.False(LiquidGlassIslandLayout.HitTestDockedDynamicIsland(canvasW, pill.CenterX, pill.Bottom + 20.0));
    }

    [Fact]
    public void MenuPhysics_KeyboardNavigation_SkipsSeparators_OpensAndPopsSubmenu()
    {
        var menu = new LiquidGlassMenuPhysics();
        LiquidGlassMenuEntry[] rootItems = new[]
        {
            new LiquidGlassMenuEntry("item0", "名册管理"),
            new LiquidGlassMenuEntry("sep", "", IsSeparator: true),
            new LiquidGlassMenuEntry("style", "界面风格", HasSubmenu: true, SubmenuKey: "style"),
            new LiquidGlassMenuEntry("close", "检查更新")
        };
        LiquidGlassMenuEntry[] subItems = new[]
        {
            new LiquidGlassMenuEntry("sub_winui", "Windows 11"),
            new LiquidGlassMenuEntry("sub_lg", "Apple 液态玻璃", IsChecked: true)
        };

        menu.OpenRoot(rootItems, widthDip: 210.0, animate: false);

        Assert.True(menu.MoveSelection(1));
        Assert.Equal("item0", menu.GetSelectedEntry(out int cardIdx, out int rowIdx)?.Id);
        Assert.Equal(0, cardIdx);
        Assert.Equal(0, rowIdx);

        // Next Down must skip separator (index 1) and land on "style" (index 2)
        Assert.True(menu.MoveSelection(1));
        Assert.Equal("style", menu.GetSelectedEntry(out _, out rowIdx)?.Id);
        Assert.Equal(2, rowIdx);

        // Right arrow opens submenu and selects first submenu entry
        Assert.True(menu.TryOpenSelectedSubmenu(_ => subItems, widthDip: 178.0, animate: false));
        Assert.Equal(2, menu.Depth);
        Assert.Equal("sub_winui", menu.GetSelectedEntry(out cardIdx, out rowIdx)?.Id);
        Assert.Equal(1, cardIdx);
        Assert.Equal(0, rowIdx);

        // Up wraps around inside submenu
        Assert.True(menu.MoveSelection(-1));
        Assert.Equal("sub_lg", menu.GetSelectedEntry(out _, out _)?.Id);

        // Pop submenu restores selection on parent
        menu.PopSubmenu(animate: false);
        Assert.Equal(1, menu.Depth);
        Assert.Equal("style", menu.GetSelectedEntry(out _, out _)?.Id);
    }

    [Fact]
    public void Optics_ComputeMaxSamplerOffsetPx_StrictlyBoundsActualShiftPlusDispersion()
    {
        var hero = new GlassRoundedRect(24.0, 72.0, 420.0, 78.0, 39.0);
        var droplet = LiquidGlassIslandLayout.ComputeSpotlightDropletRect(hero, dropletScale: 1.0);
        LiquidGlassMaterialSpec[] specs = new[]
        {
            LiquidGlassMaterialSpec.CreateHeroPane(isDark: false, liveRefraction: true),
            LiquidGlassMaterialSpec.CreateHeroPane(isDark: true, liveRefraction: true),
            LiquidGlassMaterialSpec.CreateFloatingPill(isDark: false, liveRefraction: true),
            LiquidGlassMaterialSpec.CreateMenuCard(isDark: false, liveRefraction: true),
            LiquidGlassMaterialSpec.CreateSheetPanel(isDark: false, liveRefraction: true),
            LiquidGlassMaterialSpec.CreateSpotlightDroplet(isDark: false)
        };

        foreach (double dpiScale in new[] { 1.0, 1.5, 2.0 })
        {
            foreach (LiquidGlassMaterialSpec spec in specs)
            {
                GlassRoundedRect rect = spec.Mode == LiquidGlassOpticsMode.RaisedTransparentLens ? droplet : hero;
                double zoom = spec.Mode == LiquidGlassOpticsMode.RaisedTransparentLens
                    ? LiquidGlassOptics.DropletTextMagnification
                    : 1.0;
                int maxOffsetPx = LiquidGlassOptics.ComputeMaxSamplerOffsetPx(rect, spec, dpiScale, zoom);

                // Sample across bevel & corner points and confirm |shift| + 0.5*|disp| never exceeds maxOffsetPx
                for (int ix = 0; ix <= 12; ix++)
                {
                    for (int iy = 0; iy <= 8; iy++)
                    {
                        double px = rect.X + rect.Width * (ix / 12.0);
                        double py = rect.Y + rect.Height * (iy / 8.0);
                        OpticalSampleResult sample = LiquidGlassOptics.Evaluate(rect, px, py, spec);
                        double totalDipX = Math.Abs(sample.ShiftXDip) + 0.5 * Math.Abs(sample.DispersionXDip);
                        double totalDipY = Math.Abs(sample.ShiftYDip) + 0.5 * Math.Abs(sample.DispersionYDip);
                        double worstPx = Math.Max(totalDipX, totalDipY) * dpiScale;
                        Assert.True(worstPx <= maxOffsetPx, $"Offset {worstPx:F2}px exceeded bound {maxOffsetPx}px");
                    }
                }
            }
        }
    }

    [Fact]
    public void SpotlightPhysics_FastForwardReveal_SnapsToWinnerAndSettlesQuickly()
    {
        var physics = new LiquidGlassSpotlightPhysics();
        string[] roster = new[] { "苏玉婷", "陈思枚", "陈文俊", "张学诚" };
        bool settled = false;
        physics.RevealSettled += () => settled = true;

        physics.StartRolling(roster);
        for (int i = 0; i < 20; i++) physics.Step(1.0 / 60.0);

        physics.BeginBraking("张学诚");
        Assert.Equal(LiquidGlassSpotlightPhase.Braking, physics.Phase);

        physics.FastForwardReveal(holdSeconds: 0.14);
        Assert.Equal(LiquidGlassSpotlightPhase.Holding, physics.Phase);
        Assert.Equal("张学诚", physics.GetCurrentCenterName());

        // Zero-alloc Span API matches card count cleanly
        var buffer = new SpotlightCardSample[5];
        int count = physics.FillVisibleCards(buffer);
        Assert.InRange(count, 1, 5);

        for (int i = 0; i < 120 && !settled; i++) physics.Step(1.0 / 60.0);
        Assert.True(settled);
    }
}
