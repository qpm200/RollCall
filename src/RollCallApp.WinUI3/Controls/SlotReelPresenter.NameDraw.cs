using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Motion;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;

namespace RollCallApp.WinUI3.Controls;

public sealed partial class SlotReelPresenter : Grid
{
    private sealed class PendingTwoCharFusion
    {
        public double Delay { get; set; }
        public required SlotUnit LockedFirst { get; init; }
        public required SlotUnit MergeLeft { get; init; }
        public required SlotUnit MergeRight { get; init; }
        public required string TargetSecondChar { get; init; }
        public required double FirstTargetX { get; init; }
        public required double SecondTargetX { get; init; }
        public required double FirstTargetWidth { get; init; }
        public required double SecondTargetWidth { get; init; }
        public required SlotPoolKind SecondPoolKind { get; init; }
    }


    // Name draw state
    private bool _isRolling;
    private bool _isRevealing;
    private PendingTwoCharFusion? _pending2CharFusion;
    private double _celebrationT = -1.0;
    private string _currentLogicalText = string.Empty;


    public void ConfigureNameDrawMode()
    {
        StopRenderingLoop();
        _mode = PresenterMode.NameDraw;
        _glyphFontSize = 35.0;
        _glyphFontWeight = FontWeights.SemiBold;
        _cellHeight = SlotReelPhysics.NameCellHeight;
        _enableNakedEdgeFade = true;
        _enableGlyphDropShadow = false;
        _useSurfaceOverride = false;
        SnapFitScale(1.0);
        ClearAllReels();
    }

    public bool CanDisplayAsReels(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        int len = SplitTextElements(text.Trim()).Length;
        return len is >= 1 and <= SlotReelPhysics.MaxRollingSlotCount;
    }

    /// <summary>
    /// Returns the exact visual horizontal width (in DIPs, including current fit-scaling)
    /// occupied by the currently displayed non-removing slots, for strikeout alignment.
    /// </summary>
    public double GetCurrentVisualSpanWidth()
    {
        List<SlotUnit> active = GetActiveReels();
        if (active.Count == 0)
        {
            return 150.0;
        }

        double minLeft = double.PositiveInfinity;
        double maxRight = double.NegativeInfinity;
        for (int i = 0; i < active.Count; i++)
        {
            SlotUnit u = active[i];
            double halfW = u.ToWidth * u.ToBaseScale * 0.5;
            double left = u.ToX - halfW;
            double right = u.ToX + halfW;
            if (left < minLeft) minLeft = left;
            if (right > maxRight) maxRight = right;
        }

        double rawSpan = maxRight - minLeft;
        if (double.IsNaN(rawSpan) || double.IsInfinity(rawSpan) || rawSpan <= 1.0)
        {
            return 150.0;
        }

        double scale = _mode == PresenterMode.InstallProgress ? 1.0 : _targetFitScale;
        return Math.Max(44.0, rawSpan * scale);
    }

    public void SetStaticText(string text)
    {
        StopRenderingLoop();
        ClearDeveloperState();
        _mode = PresenterMode.NameDraw;
        _isRolling = false;
        _isRevealing = false;
        _pending2CharFusion = null;
        _celebrationT = -1.0;
        _currentLogicalText = text;
        _stageTransform.ScaleX = 1.0;
        _stageTransform.ScaleY = 1.0;

        ClearAllReels();

        string[] chars = SplitTextElements(text.Trim());
        int count = Math.Min(SlotReelPhysics.MaxRollingSlotCount, chars.Length);
        if (count == 0)
        {
            SnapFitScale(1.0);
            return;
        }

        double[] widths = SlotReelPhysics.ComputeSlotWidths(chars.AsSpan(0, count));
        double[] xs = SlotReelPhysics.ComputeCenteredSlotPositions(widths);
        _currentLogicalNaturalWidth = SlotReelPhysics.ComputeTotalWidth(widths);
        SnapFitScale(ComputeFitScaleForNaturalWidth(_currentLogicalNaturalWidth));

        for (int i = 0; i < count; i++)
        {
            SlotPoolKind pk = ClassifyPoolKind(chars[i]);
            SlotUnit reel = CreateColumn(
                SlotKind.NameChar,
                chars[i],
                xs[i],
                widths[i],
                i,
                SlotReelPhysics.ComputeCruiseSpeed(i),
                pk);
            reel.DrumPresence = 0.0;
            reel.DrumTarget = 0.0;
            _reels.Add(reel);
        }

        RenderAllReels(1.0);
    }

    public void StartRolling()
    {
        if (_mode != PresenterMode.NameDraw || _isRolling || _isRevealing)
        {
            return;
        }

        bool exitingDeveloperShow = _developerPhase == DeveloperPhase.Showing && _developerLeftCols is { Length: 3 };
        SlotUnit[]? devLeft = exitingDeveloperShow ? _developerLeftCols : null;
        SlotUnit[]? devRight = exitingDeveloperShow ? _developerRightCols : null;
        SlotUnit? devColon = exitingDeveloperShow ? _developerColonCol : null;
        ClearDeveloperState();

        _isRolling = true;
        _isRevealing = false;
        _celebrationT = -1.0;
        _pending2CharFusion = null;

        _currentLogicalNaturalWidth = SlotReelPhysics.NameSlotWidth * 3.0;
        AnimateFitScaleTo(ComputeFitScaleForNaturalWidth(_currentLogicalNaturalWidth), 0.42);

        if (exitingDeveloperShow && devLeft is not null)
        {
            if (devColon is not null)
            {
                devColon.BeginMorph(0.0, 0.0, 0.30, true, SlotMorphRole.MergeDissolve);
            }

            if (devRight is not null)
            {
                for (int i = 0; i < devRight.Length; i++)
                {
                    devRight[i].ResetImpact();
                    devRight[i].BeginMorph(SlotReelPhysics.EqualSlotX(2, 3), 0.0, 0.34, true, SlotMorphRole.MergeDissolve);
                }
            }

            var keep = new List<SlotUnit>(3);
            for (int i = 0; i < devLeft.Length; i++)
            {
                SlotUnit col = devLeft[i];
                col.ResetImpact();
                col.PoolIndex = i;
                col.PoolKind = SlotPoolKind.Cjk;
                col.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(i);
                col.BeginMorph(
                    SlotReelPhysics.EqualSlotX(i, 3),
                    1.0,
                    0.36,
                    false,
                    SlotMorphRole.Normal,
                    toWidth: SlotReelPhysics.NameSlotWidth,
                    toBaseScale: 1.0);
                keep.Add(col);
            }

            BeginInhaleForReels(keep);
            EnsureRenderingLoop();
            return;
        }

        List<SlotUnit> visible = GetActiveReels();
        if (visible.Count == 0 || visible.Count > SlotReelPhysics.MaxRollingSlotCount)
        {
            SetStaticText("准备点名");
            _isRolling = true;
            visible = GetActiveReels();
            _currentLogicalNaturalWidth = SlotReelPhysics.NameSlotWidth * 3.0;
            AnimateFitScaleTo(ComputeFitScaleForNaturalWidth(_currentLogicalNaturalWidth), 0.42);
        }

        // Immediate t=0 ordered alignment into neutral 3 rolling CJK columns (zero delayed lurch, zero length spoilers)
        if (visible.Count == 4)
        {
            // Classic 4->3 magnetic middle converge at t=0
            visible[0].PoolIndex = 0;
            visible[0].PoolKind = SlotPoolKind.Cjk;
            visible[0].CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(0);
            visible[0].BeginMorph(SlotReelPhysics.EqualSlotX(0, 3), 1.0, 0.48, false, SlotMorphRole.Normal, toWidth: SlotReelPhysics.NameSlotWidth, toBaseScale: 1.0);

            visible[1].PoolIndex = 1;
            visible[1].PoolKind = SlotPoolKind.Cjk;
            visible[1].CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(1);
            visible[1].BeginMorph(SlotReelPhysics.EqualSlotX(1, 3), 1.0, 0.48, false, SlotMorphRole.MergeAbsorb, toWidth: SlotReelPhysics.NameSlotWidth, toBaseScale: 1.0);

            visible[2].PoolKind = SlotPoolKind.Cjk;
            visible[2].CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(1) * 0.94;
            visible[2].BeginMorph(SlotReelPhysics.EqualSlotX(1, 3), 0.0, 0.48, true, SlotMorphRole.MergeDissolve, toWidth: SlotReelPhysics.NameSlotWidth, toBaseScale: 1.0);

            visible[3].PoolIndex = 2;
            visible[3].PoolKind = SlotPoolKind.Cjk;
            visible[3].CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(2);
            visible[3].BeginMorph(SlotReelPhysics.EqualSlotX(2, 3), 1.0, 0.48, false, SlotMorphRole.Normal, toWidth: SlotReelPhysics.NameSlotWidth, toBaseScale: 1.0);

            BeginInhaleForReels(visible);
        }
        else if (visible.Count == 2)
        {
            // Classic 2->3 right fission at t=0
            SlotUnit left = visible[0];
            SlotUnit parent = visible[1];
            left.PoolIndex = 0;
            left.PoolKind = SlotPoolKind.Cjk;
            left.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(0);

            parent.PoolIndex = 1;
            parent.PoolKind = SlotPoolKind.Cjk;
            parent.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(1);

            SlotUnit twin = CreateColumn(
                SlotKind.NameChar,
                PickPoolChar(2, SlotPoolKind.Cjk, ""),
                parent.X,
                SlotReelPhysics.NameSlotWidth,
                2,
                SlotReelPhysics.ComputeCruiseSpeed(2),
                SlotPoolKind.Cjk);
            twin.Opacity = 0.0;
            twin.Pos = parent.Pos + 0.35;
            _reels.Add(twin);

            left.BeginMorph(SlotReelPhysics.EqualSlotX(0, 3), 1.0, 0.46, false, SlotMorphRole.Normal, toWidth: SlotReelPhysics.NameSlotWidth, toBaseScale: 1.0);
            parent.BeginMorph(SlotReelPhysics.EqualSlotX(1, 3), 1.0, 0.46, false, SlotMorphRole.FissionParent, toWidth: SlotReelPhysics.NameSlotWidth, toBaseScale: 1.0);
            twin.BeginMorph(SlotReelPhysics.EqualSlotX(2, 3), 1.0, 0.46, false, SlotMorphRole.FissionChild, toWidth: SlotReelPhysics.NameSlotWidth, toBaseScale: 1.0);

            BeginInhaleForReels([left, parent, twin]);
        }
        else if (visible.Count == 1)
        {
            SlotUnit first = visible[0];
            first.PoolIndex = 0;
            first.PoolKind = SlotPoolKind.Cjk;
            first.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(0);
            first.BeginMorph(SlotReelPhysics.EqualSlotX(0, 3), 1.0, 0.42, false, SlotMorphRole.FissionParent, toWidth: SlotReelPhysics.NameSlotWidth, toBaseScale: 1.0);

            var trio = new List<SlotUnit>(3) { first };
            for (int i = 1; i < 3; i++)
            {
                SlotUnit extra = CreateColumn(
                    SlotKind.NameChar,
                    PickPoolChar(i, SlotPoolKind.Cjk, ""),
                    first.X,
                    SlotReelPhysics.NameSlotWidth,
                    i,
                    SlotReelPhysics.ComputeCruiseSpeed(i),
                    SlotPoolKind.Cjk);
                extra.Opacity = 0.0;
                _reels.Add(extra);
                extra.BeginMorph(
                    SlotReelPhysics.EqualSlotX(i, 3),
                    1.0,
                    0.44,
                    false,
                    SlotMorphRole.FissionChild,
                    toWidth: SlotReelPhysics.NameSlotWidth,
                    toBaseScale: 1.0,
                    delay: (i - 1) * 0.03);
                trio.Add(extra);
            }

            BeginInhaleForReels(trio);
        }
        else if (visible.Count >= 5)
        {
            // Ordered non-crossing fold: keep [0..2] strictly on the left, tuck [3..m-1] into slot 2 in reverse order
            int m = visible.Count;
            double tuckTargetX = SlotReelPhysics.EqualSlotX(2, 3);
            for (int i = 0; i < 3; i++)
            {
                SlotUnit col = visible[i];
                col.PoolIndex = i;
                col.PoolKind = SlotPoolKind.Cjk;
                col.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(i);
                col.BeginMorph(
                    SlotReelPhysics.EqualSlotX(i, 3),
                    1.0,
                    0.42,
                    false,
                    i == 2 ? SlotMorphRole.MergeAbsorb : SlotMorphRole.Normal,
                    toWidth: SlotReelPhysics.NameSlotWidth,
                    toBaseScale: 1.0);
            }

            for (int i = 3; i < m; i++)
            {
                SlotUnit extra = visible[i];
                double delay = Math.Min(0.14, (m - 1 - i) * 0.020);
                extra.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(2) * 0.94;
                extra.BeginMorph(
                    tuckTargetX,
                    0.0,
                    0.34,
                    true,
                    SlotMorphRole.MergeDissolve,
                    toWidth: SlotReelPhysics.NameSlotWidth,
                    toBaseScale: 1.0,
                    delay: delay);
            }

            BeginInhaleForReels(visible);
        }
        else
        {
            // Already 3 columns: normalize widths & positions cleanly
            for (int i = 0; i < visible.Count; i++)
            {
                SlotUnit col = visible[i];
                col.PoolIndex = i;
                col.PoolKind = SlotPoolKind.Cjk;
                col.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(i);
                col.BeginMorph(
                    SlotReelPhysics.EqualSlotX(i, 3),
                    1.0,
                    0.30,
                    false,
                    SlotMorphRole.Normal,
                    toWidth: SlotReelPhysics.NameSlotWidth,
                    toBaseScale: 1.0);
            }

            BeginInhaleForReels(visible);
        }

        EnsureRenderingLoop();
    }

    public void StopWithTarget(string targetName)
    {
        if (_mode != PresenterMode.NameDraw || !_isRolling)
        {
            SetStaticText(targetName);
            return;
        }

        _isRolling = false;
        _isRevealing = true;
        _currentLogicalText = targetName;

        string[] targetChars = SplitTextElements(targetName.Trim());
        if (targetChars.Length == 0 || targetChars.Length > SlotReelPhysics.MaxRollingSlotCount)
        {
            ForceCompleteTo(targetName);
            RevealCompleted?.Invoke(this, EventArgs.Empty);
            return;
        }

        int n = targetChars.Length;
        double[] widths = SlotReelPhysics.ComputeSlotWidths(targetChars);
        double[] xs = SlotReelPhysics.ComputeCenteredSlotPositions(widths);
        _currentLogicalNaturalWidth = SlotReelPhysics.ComputeTotalWidth(widths);
        double targetFit = ComputeFitScaleForNaturalWidth(_currentLogicalNaturalWidth);

        List<SlotUnit> active = GetActiveReels();

        if (n == 4 && active.Count == 3)
        {
            // Classic 3->4 center fission
            AnimateFitScaleTo(targetFit, SlotReelPhysics.FissionDuration);
            active = Execute3To4Split(targetChars, widths, xs);
            active[0].StopDelay = 0.0;
            active[0].TargetChar = targetChars[0];
            double postSplitBase = SlotReelPhysics.FissionDuration * 0.78;
            for (int i = 1; i < 4; i++)
            {
                active[i].StopDelay = postSplitBase + (i - 1) * SlotReelPhysics.StopStagger;
                active[i].TargetChar = targetChars[i];
            }
        }
        else if (n == 2 && active.Count >= 3)
        {
            // Classic spoiler-free 3->2 two-beat fusion
            AnimateFitScaleTo(targetFit, SlotReelPhysics.TwoCharFusionDuration);
            active[0].PoolKind = ClassifyPoolKind(targetChars[0]);
            active[0].StopDelay = 0.0;
            active[0].TargetChar = targetChars[0];
            _pending2CharFusion = new PendingTwoCharFusion
            {
                Delay = SlotReelPhysics.TwoCharFusionDelay,
                LockedFirst = active[0],
                MergeLeft = active[1],
                MergeRight = active[2],
                TargetSecondChar = targetChars[1],
                FirstTargetX = xs[0],
                SecondTargetX = xs[1],
                FirstTargetWidth = widths[0],
                SecondTargetWidth = widths[1],
                SecondPoolKind = ClassifyPoolKind(targetChars[1])
            };
        }
        else if (n == 1 && active.Count >= 1)
        {
            AnimateFitScaleTo(targetFit, SlotReelPhysics.FusionDuration * 0.7);
            for (int i = 1; i < active.Count; i++)
            {
                active[i].BeginMorph(xs[0], 0.0, SlotReelPhysics.FusionDuration * 0.7, true, SlotMorphRole.MergeDissolve, toWidth: widths[0]);
            }

            active[0].PoolKind = ClassifyPoolKind(targetChars[0]);
            active[0].BeginMorph(xs[0], 1.0, SlotReelPhysics.FusionDuration * 0.7, false, SlotMorphRole.MergeAbsorb, toWidth: widths[0]);
            active[0].StopDelay = 0.35;
            active[0].TargetChar = targetChars[0];
        }
        else if (n >= 5)
        {
            // Ordered zero-crossing right-edge sequential fan-out:
            // Keep existing [0..keepCount-1] strictly on the left and fan new [keepCount..n-1] rightward.
            int keepCount = Math.Min(active.Count, n);
            var ordered = new List<SlotUnit>(n);
            double morphDur = SlotReelPhysics.LongNameMorphDuration;
            double totalFitDur = morphDur + Math.Max(0, n - keepCount) * SlotReelPhysics.FanOutStaggerStep;
            AnimateFitScaleTo(targetFit, totalFitDur);

            for (int i = 0; i < keepCount; i++)
            {
                SlotUnit col = active[i];
                col.PoolIndex = i;
                col.PoolKind = ClassifyPoolKind(targetChars[i]);
                col.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(i);
                col.BeginMorph(
                    xs[i],
                    1.0,
                    morphDur,
                    false,
                    i == keepCount - 1 && n > keepCount ? SlotMorphRole.FissionParent : SlotMorphRole.Normal,
                    toWidth: widths[i],
                    toBaseScale: 1.0);
                ordered.Add(col);
            }

            if (active.Count > n)
            {
                for (int i = n; i < active.Count; i++)
                {
                    active[i].BeginMorph(xs[n - 1], 0.0, morphDur * 0.8, true, SlotMorphRole.MergeDissolve);
                }
            }

            SlotUnit? rightAnchor = keepCount > 0 ? active[keepCount - 1] : null;
            double anchorX = rightAnchor is not null ? rightAnchor.X : 0.0;
            double anchorPos = rightAnchor is not null ? rightAnchor.Pos : 0.0;

            for (int i = keepCount; i < n; i++)
            {
                SlotPoolKind pk = ClassifyPoolKind(targetChars[i]);
                double speed = SlotReelPhysics.ComputeCruiseSpeed(i);
                SlotUnit child = CreateColumn(
                    SlotKind.NameChar,
                    PickPoolChar(i, pk, ""),
                    anchorX,
                    widths[i],
                    i,
                    speed,
                    pk);
                child.Opacity = 0.0;
                child.Pos = anchorPos + (i - keepCount + 1) * 0.28;
                child.Vel = speed;
                child.State = SlotMotionState.Cruising;
                child.DrumPresence = 1.0;
                child.DrumTarget = 1.0;
                _reels.Add(child);

                double delay = (i - keepCount) * SlotReelPhysics.FanOutStaggerStep;
                child.BeginMorph(
                    xs[i],
                    1.0,
                    morphDur,
                    false,
                    SlotMorphRole.FissionChild,
                    toWidth: widths[i],
                    toBaseScale: 1.0,
                    delay: delay);
                ordered.Add(child);
            }

            // Beat 1: wait until ~85% aligned, then Beat 2: crisp left-to-right ripple lock
            double maxMorphLeft = 0.0;
            for (int i = 0; i < ordered.Count; i++)
            {
                maxMorphLeft = Math.Max(maxMorphLeft, ordered[i].RemainingMorphTime);
            }

            double lockBase = maxMorphLeft * SlotReelPhysics.LongNameSettleRatio;
            double stagger = SlotReelPhysics.ComputeRevealStaggerStep(n);
            for (int i = 0; i < n; i++)
            {
                ordered[i].StopDelay = lockBase + i * stagger;
                ordered[i].TargetChar = targetChars[i];
            }
        }
        else
        {
            // Standard 3-char (or same-length <=4) reveal
            AnimateFitScaleTo(targetFit, 0.34);
            double activeMorphLeft = 0.0;
            int count = Math.Min(active.Count, n);
            for (int i = 0; i < count; i++)
            {
                SlotUnit r = active[i];
                r.PoolKind = ClassifyPoolKind(targetChars[i]);
                if (Math.Abs(r.ToX - xs[i]) > 0.5 || Math.Abs(r.ToWidth - widths[i]) > 0.5)
                {
                    r.BeginMorph(xs[i], 1.0, 0.34, false, SlotMorphRole.Normal, toWidth: widths[i], toBaseScale: 1.0);
                }

                activeMorphLeft = Math.Max(activeMorphLeft, r.RemainingMorphTime);
            }

            double baseDelay = activeMorphLeft * 0.65;
            double stagger = SlotReelPhysics.ComputeRevealStaggerStep(count);
            for (int i = 0; i < count; i++)
            {
                active[i].StopDelay = baseDelay + i * stagger;
                active[i].TargetChar = targetChars[i];
            }
        }

        EnsureRenderingLoop();
    }

    public void ForceCompleteTo(string text)
    {
        if (CanDisplayAsReels(text))
        {
            SetStaticText(text);
        }
        else
        {
            StopRenderingLoop();
            ClearDeveloperState();
            _isRolling = false;
            _isRevealing = false;
            _pending2CharFusion = null;
            _celebrationT = -1.0;
            SnapFitScale(1.0);
            ClearAllReels();
        }
    }

    public void SetPreviewRollingFrame(string centerName)
    {
        StopRenderingLoop();
        _mode = PresenterMode.NameDraw;
        _isRolling = false;
        _isRevealing = false;
        ClearAllReels();

        string[] chars = SplitTextElements(centerName.Trim());
        int count = Math.Clamp(chars.Length, 1, SlotReelPhysics.MaxRollingSlotCount);
        double[] widths = SlotReelPhysics.ComputeSlotWidths(chars.AsSpan(0, count));
        double[] xs = SlotReelPhysics.ComputeCenteredSlotPositions(widths);
        _currentLogicalNaturalWidth = SlotReelPhysics.ComputeTotalWidth(widths);
        SnapFitScale(ComputeFitScaleForNaturalWidth(_currentLogicalNaturalWidth));

        double[] offsets = [0.22, -0.31, 0.36, -0.18];
        for (int i = 0; i < count; i++)
        {
            SlotPoolKind pk = ClassifyPoolKind(chars[i]);
            SlotUnit r = CreateColumn(SlotKind.NameChar, chars[i], xs[i], widths[i], i, SlotReelPhysics.ComputeCruiseSpeed(i), pk);
            r.Pos = offsets[i % offsets.Length];
            r.DrumPresence = 1.0;
            r.DrumTarget = 1.0;
            _reels.Add(r);
        }

        RenderAllReels(1.0);
    }

    private void StepNameDraw(double dt)
    {
        StepFitScale(dt);

        if (_pending2CharFusion is not null)
        {
            _pending2CharFusion.Delay -= dt;
            if (_pending2CharFusion.Delay <= 0.0)
            {
                PendingTwoCharFusion fusion = _pending2CharFusion;
                _pending2CharFusion = null;
                double dur = SlotReelPhysics.TwoCharFusionDuration;
                fusion.LockedFirst.BeginMorph(fusion.FirstTargetX, 1.0, dur, false, SlotMorphRole.Normal, toWidth: fusion.FirstTargetWidth);
                fusion.MergeLeft.PoolKind = fusion.SecondPoolKind;
                fusion.MergeLeft.BeginMorph(fusion.SecondTargetX, 1.0, dur, false, SlotMorphRole.MergeAbsorb, toWidth: fusion.SecondTargetWidth);
                fusion.MergeRight.BeginMorph(fusion.SecondTargetX, 0.0, dur, true, SlotMorphRole.MergeDissolve, toWidth: fusion.SecondTargetWidth);
                fusion.MergeRight.CruiseSpeed = fusion.MergeLeft.CruiseSpeed * 0.94;
                fusion.MergeLeft.TargetChar = fusion.TargetSecondChar;
                fusion.MergeLeft.StopDelay = dur * 0.78;
            }
        }

        bool allDone = _isRevealing && _pending2CharFusion is null;

        for (int i = _reels.Count - 1; i >= 0; i--)
        {
            SlotUnit r = _reels[i];
            if (!r.StepMorph(dt))
            {
                RemoveReelAt(i);
                continue;
            }

            double dpRate = r.DrumTarget > r.DrumPresence ? 10.0 : 5.5;
            r.DrumPresence += (r.DrumTarget - r.DrumPresence) * Math.Min(1.0, dt * dpRate);

            if (r.StopDelay >= 0.0)
            {
                r.StopDelay -= dt;
                if (r.StopDelay <= 0.0)
                {
                    r.StopDelay = -1.0;
                    BeginNameReelDeceleration(r);
                }
            }

            if (r.State == SlotMotionState.Starting)
            {
                if (r.StartDelay > 0.0)
                {
                    r.StartDelay -= dt;
                }
                else
                {
                    r.StartElapsed += dt;
                    double u = Math.Min(1.0, r.StartElapsed / SlotReelPhysics.StartDuration);
                    (double delta, double vel) = SlotReelPhysics.EvaluateInhale(u, r.CruiseSpeed);
                    r.Pos = r.StartOriginPos + delta;
                    r.Vel = vel;
                    if (u >= 1.0)
                    {
                        r.State = SlotMotionState.Cruising;
                        r.Vel = r.CruiseSpeed;
                    }
                }
            }
            else if (r.State == SlotMotionState.Cruising)
            {
                r.Pos += r.CruiseSpeed * dt;
                r.Vel = r.CruiseSpeed;
                r.PruneStrip();
            }
            else if (r.State == SlotMotionState.Decelerating)
            {
                r.SpringT += dt;
                double err = SlotReelPhysics.EvaluateSpringDisplacement(r.SpringT, r.SpringA, r.SpringB);
                r.Pos = r.SpringTarget + err;

                if (r.SpringT > 0.25)
                {
                    r.DrumTarget = 0.0;
                }

                if (!r.HasFlashed && err >= -0.02 && r.SpringT > 0.18)
                {
                    r.HasFlashed = true;
                    r.LockAccentT = 0.0;
                }

                if (r.SpringT > 0.56 && Math.Abs(err) * _cellHeight < 0.35)
                {
                    r.Pos = r.SpringTarget;
                    r.Vel = 0.0;
                    r.State = SlotMotionState.Locked;
                    r.DrumTarget = 0.0;
                }
            }

            if (r.LockAccentT >= 0.0)
            {
                r.LockAccentT += dt;
                if (r.LockAccentT >= SlotReelPhysics.AccentFlashDuration)
                {
                    r.LockAccentT = -1.0;
                }
            }

            if (!r.RemoveWhenMorphed && r.State != SlotMotionState.Locked)
            {
                allDone = false;
            }
        }

        if (_isRevealing && allDone && _reels.All(r => !r.IsMorphing || r.RemoveWhenMorphed))
        {
            _isRevealing = false;
            if (_developerPhase == DeveloperPhase.RevealingDeveloper)
            {
                List<SlotUnit> revealed = GetActiveReels();
                if (revealed.Count == 3)
                {
                    _developerLeftCols = [revealed[0], revealed[1], revealed[2]];
                    _developerPhase = DeveloperPhase.PauseBeforeShift;
                    _developerPhaseElapsed = 0.0;
                }
                else
                {
                    ClearDeveloperState();
                    _celebrationT = 0.0;
                    DeveloperChoreographyCompleted?.Invoke(this, EventArgs.Empty);
                }
            }
            else
            {
                _celebrationT = 0.0;
                RevealCompleted?.Invoke(this, EventArgs.Empty);
            }
        }

        if (_developerPhase != DeveloperPhase.None)
        {
            StepDeveloperChoreography(dt);
        }

        double bounceScale = 1.0;
        if (_celebrationT >= 0.0)
        {
            _celebrationT += dt;
            if (_celebrationT >= SlotReelPhysics.GroupBounceDuration)
            {
                _celebrationT = -1.0;
            }
            else
            {
                bounceScale = SlotReelPhysics.EvaluateGroupBounceScale(_celebrationT);
            }
        }

        RenderAllReels(bounceScale);

        bool developerActive = _developerPhase != DeveloperPhase.None && _developerPhase != DeveloperPhase.Showing;
        bool anyActiveVisual = _isRolling || _isRevealing || developerActive || _celebrationT >= 0.0 || _fitScaleT < 1.0
            || _reels.Any(r => r.IsMorphing || r.LockAccentT >= 0.0 || r.DrumPresence > 0.01);
        if (!anyActiveVisual)
        {
            StopRenderingLoop();
        }
    }


    // =========================================================================
    // Name Draw Helpers
    // =========================================================================

    private void BeginInhaleForReels(List<SlotUnit> visible)
    {
        for (int i = 0; i < visible.Count; i++)
        {
            SlotUnit r = visible[i];
            r.State = SlotMotionState.Starting;
            r.StartDelay = Math.Min(0.18, i * SlotReelPhysics.StartStagger);
            r.StartElapsed = 0.0;
            r.StartOriginPos = r.Pos;
            r.Vel = 0.0;
            r.DrumTarget = 1.0;
            r.LockAccentT = -1.0;
            r.StopDelay = -1.0;
        }
    }

    private List<SlotUnit> Execute3To4Split(string[] targetChars, double[] widths, double[] xs)
    {
        List<SlotUnit> active = GetActiveReels();
        if (active.Count != 3)
        {
            return active;
        }

        SlotUnit centerParent = active[1];
        SlotPoolKind twinPoolKind = ClassifyPoolKind(targetChars[2]);
        SlotUnit twin = CreateColumn(
            SlotKind.NameChar,
            PickPoolChar(2, twinPoolKind, ""),
            centerParent.X,
            widths[2],
            2,
            SlotReelPhysics.ComputeCruiseSpeed(2),
            twinPoolKind);
        twin.Opacity = 0.0;
        twin.Pos = centerParent.Pos + 0.35;
        twin.Vel = SlotReelPhysics.ComputeCruiseSpeed(2);
        twin.State = SlotMotionState.Cruising;
        twin.DrumPresence = 1.0;
        twin.DrumTarget = 1.0;

        int parentIdx = _reels.IndexOf(centerParent);
        _reels.Insert(parentIdx + 1, twin);

        List<SlotUnit> nextActive = [active[0], centerParent, twin, active[2]];
        nextActive[0].BeginMorph(xs[0], 1.0, SlotReelPhysics.FissionDuration, false, SlotMorphRole.Normal, toWidth: widths[0]);
        nextActive[1].BeginMorph(xs[1], 1.0, SlotReelPhysics.FissionDuration, false, SlotMorphRole.FissionParent, toWidth: widths[1]);
        nextActive[2].BeginMorph(xs[2], 1.0, SlotReelPhysics.FissionDuration, false, SlotMorphRole.FissionChild, toWidth: widths[2]);
        nextActive[3].BeginMorph(xs[3], 1.0, SlotReelPhysics.FissionDuration, false, SlotMorphRole.Normal, toWidth: widths[3]);

        for (int i = 0; i < 4; i++)
        {
            nextActive[i].PoolIndex = i;
            nextActive[i].PoolKind = ClassifyPoolKind(targetChars[i]);
            nextActive[i].CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(i);
        }

        return nextActive;
    }

    private void BeginNameReelDeceleration(SlotUnit r)
    {
        double v0 = r.Vel > 1.5
            ? Math.Max(4.5, r.Vel)
            : Math.Max(4.5, r.CruiseSpeed * 0.65);
        int targetIdx = SlotReelPhysics.ChooseNameStopTargetCell(r.Pos, v0);
        r.Strip[targetIdx] = r.TargetChar;
        r.Strip[targetIdx - 1] = PickCharForColumn(r, r.TargetChar);
        r.Strip[targetIdx + 1] = PickCharForColumn(r, r.TargetChar);

        (double a, double b, _) = SlotReelPhysics.ComputeSpringCoefficients(r.Pos, v0, targetIdx);
        r.State = SlotMotionState.Decelerating;
        r.SpringT = 0.0;
        r.SpringTarget = targetIdx;
        r.SpringA = a;
        r.SpringB = b;
        r.HasFlashed = false;
    }

}
