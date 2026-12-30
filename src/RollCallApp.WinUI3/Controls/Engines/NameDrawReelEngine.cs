using Microsoft.UI.Text;
using RollCallApp.WinUI3.Motion;

namespace RollCallApp.WinUI3.Controls.Engines;

internal sealed class NameDrawReelEngine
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

    private readonly ISlotReelStage _stage;
    private bool _isRolling;
    private bool _isRevealing;
    private PendingTwoCharFusion? _pending2CharFusion;
    private string _currentLogicalText = string.Empty;

    public NameDrawReelEngine(ISlotReelStage stage)
    {
        _stage = stage ?? throw new ArgumentNullException(nameof(stage));
    }

    public bool IsRolling => _isRolling;
    public bool IsRevealing => _isRevealing;
    public string CurrentLogicalText => _currentLogicalText;

    public void ConfigureMode()
    {
        _stage.StopRenderingLoop();
        _stage.ConfigureSurface(
            installProgressMode: false,
            glyphFontSize: 35.0,
            glyphFontWeight: FontWeights.SemiBold,
            cellHeight: SlotReelPhysics.NameCellHeight,
            enableEdgeFade: true,
            enableDropShadow: false,
            useSurfaceOverride: false,
            darkSurfaceOverride: false);
        _stage.SnapFitScale(1.0);
        _stage.ClearAllReels();
    }

    public bool CanDisplayAsReels(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        int len = _stage.SplitTextElements(text.Trim()).Length;
        return len is >= 1 and <= SlotReelPhysics.MaxRollingSlotCount;
    }

    public double GetCurrentVisualSpanWidth()
    {
        List<SlotUnit> active = _stage.GetActiveReels();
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

        double scale = _stage.IsInstallProgressMode ? 1.0 : _stage.TargetFitScale;
        return Math.Max(44.0, rawSpan * scale);
    }

    public void ResetForDeveloperEgg()
    {
        _isRolling = false;
        _isRevealing = false;
        _stage.ResetCelebration();
        _pending2CharFusion = null;
    }

    public void SetStaticText(string text, DeveloperEggReelEngine developerEgg)
    {
        _stage.StopRenderingLoop();
        developerEgg.Cancel();
        _stage.SetMode(installProgressMode: false);
        _isRolling = false;
        _isRevealing = false;
        _pending2CharFusion = null;
        _stage.ResetCelebration();
        _currentLogicalText = text;
        _stage.ResetStageTransformScale();

        _stage.ClearAllReels();

        string[] chars = _stage.SplitTextElements(text.Trim());
        int count = Math.Min(SlotReelPhysics.MaxRollingSlotCount, chars.Length);
        if (count == 0)
        {
            _stage.SnapFitScale(1.0);
            return;
        }

        double[] widths = SlotReelPhysics.ComputeSlotWidths(chars.AsSpan(0, count));
        double[] xs = SlotReelPhysics.ComputeCenteredSlotPositions(widths);
        _stage.CurrentLogicalNaturalWidth = SlotReelPhysics.ComputeTotalWidth(widths);
        _stage.SnapFitScale(_stage.ComputeFitScaleForNaturalWidth(_stage.CurrentLogicalNaturalWidth));

        for (int i = 0; i < count; i++)
        {
            SlotPoolKind pk = _stage.ClassifyPoolKind(chars[i]);
            SlotUnit reel = _stage.CreateColumn(
                SlotKind.NameChar,
                chars[i],
                xs[i],
                widths[i],
                i,
                SlotReelPhysics.ComputeCruiseSpeed(i),
                pk);
            reel.DrumPresence = 0.0;
            reel.DrumTarget = 0.0;
            _stage.AddReel(reel);
        }

        _stage.RenderAllReels(1.0);
    }

    public void StartRolling(DeveloperEggReelEngine developerEgg)
    {
        if (_stage.IsInstallProgressMode || _isRolling || _isRevealing)
        {
            return;
        }

        bool exitingDeveloperShow = developerEgg.TryTakeShowingColumns(
            out SlotUnit[]? devLeft,
            out SlotUnit[]? devRight,
            out SlotUnit? devColon);

        _isRolling = true;
        _isRevealing = false;
        _stage.ResetCelebration();
        _pending2CharFusion = null;

        _stage.CurrentLogicalNaturalWidth = SlotReelPhysics.NameSlotWidth * 3.0;
        _stage.AnimateFitScaleTo(_stage.ComputeFitScaleForNaturalWidth(_stage.CurrentLogicalNaturalWidth), 0.42);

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
            _stage.EnsureRenderingLoop();
            return;
        }

        List<SlotUnit> visible = _stage.GetActiveReels();
        if (visible.Count == 0 || visible.Count > SlotReelPhysics.MaxRollingSlotCount)
        {
            SetStaticText("准备点名", developerEgg);
            _isRolling = true;
            visible = _stage.GetActiveReels();
            _stage.CurrentLogicalNaturalWidth = SlotReelPhysics.NameSlotWidth * 3.0;
            _stage.AnimateFitScaleTo(_stage.ComputeFitScaleForNaturalWidth(_stage.CurrentLogicalNaturalWidth), 0.42);
        }

        if (visible.Count == 4)
        {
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
            SlotUnit left = visible[0];
            SlotUnit parent = visible[1];
            left.PoolIndex = 0;
            left.PoolKind = SlotPoolKind.Cjk;
            left.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(0);

            parent.PoolIndex = 1;
            parent.PoolKind = SlotPoolKind.Cjk;
            parent.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(1);

            SlotUnit twin = _stage.CreateColumn(
                SlotKind.NameChar,
                _stage.PickPoolChar(2, SlotPoolKind.Cjk, ""),
                parent.X,
                SlotReelPhysics.NameSlotWidth,
                2,
                SlotReelPhysics.ComputeCruiseSpeed(2),
                SlotPoolKind.Cjk);
            twin.Opacity = 0.0;
            twin.Pos = parent.Pos + 0.35;
            _stage.AddReel(twin);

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
                SlotUnit extra = _stage.CreateColumn(
                    SlotKind.NameChar,
                    _stage.PickPoolChar(i, SlotPoolKind.Cjk, ""),
                    first.X,
                    SlotReelPhysics.NameSlotWidth,
                    i,
                    SlotReelPhysics.ComputeCruiseSpeed(i),
                    SlotPoolKind.Cjk);
                extra.Opacity = 0.0;
                _stage.AddReel(extra);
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

        _stage.EnsureRenderingLoop();
    }

    public void StopWithTarget(string targetName, DeveloperEggReelEngine developerEgg)
    {
        if (_stage.IsInstallProgressMode || !_isRolling)
        {
            SetStaticText(targetName, developerEgg);
            return;
        }

        _isRolling = false;
        _isRevealing = true;
        _currentLogicalText = targetName;

        string[] targetChars = _stage.SplitTextElements(targetName.Trim());
        if (targetChars.Length == 0 || targetChars.Length > SlotReelPhysics.MaxRollingSlotCount)
        {
            ForceCompleteTo(targetName, developerEgg);
            _stage.RaiseRevealCompleted();
            return;
        }

        int n = targetChars.Length;
        double[] widths = SlotReelPhysics.ComputeSlotWidths(targetChars);
        double[] xs = SlotReelPhysics.ComputeCenteredSlotPositions(widths);
        _stage.CurrentLogicalNaturalWidth = SlotReelPhysics.ComputeTotalWidth(widths);
        double targetFit = _stage.ComputeFitScaleForNaturalWidth(_stage.CurrentLogicalNaturalWidth);

        List<SlotUnit> active = _stage.GetActiveReels();

        if (n == 4 && active.Count == 3)
        {
            _stage.AnimateFitScaleTo(targetFit, SlotReelPhysics.FissionDuration);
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
            _stage.AnimateFitScaleTo(targetFit, SlotReelPhysics.TwoCharFusionDuration);
            active[0].PoolKind = _stage.ClassifyPoolKind(targetChars[0]);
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
                SecondPoolKind = _stage.ClassifyPoolKind(targetChars[1])
            };
        }
        else if (n == 1 && active.Count >= 1)
        {
            _stage.AnimateFitScaleTo(targetFit, SlotReelPhysics.FusionDuration * 0.7);
            for (int i = 1; i < active.Count; i++)
            {
                active[i].BeginMorph(xs[0], 0.0, SlotReelPhysics.FusionDuration * 0.7, true, SlotMorphRole.MergeDissolve, toWidth: widths[0]);
            }

            active[0].PoolKind = _stage.ClassifyPoolKind(targetChars[0]);
            active[0].BeginMorph(xs[0], 1.0, SlotReelPhysics.FusionDuration * 0.7, false, SlotMorphRole.MergeAbsorb, toWidth: widths[0]);
            active[0].StopDelay = 0.35;
            active[0].TargetChar = targetChars[0];
        }
        else if (n >= 5)
        {
            int keepCount = Math.Min(active.Count, n);
            var ordered = new List<SlotUnit>(n);
            double morphDur = SlotReelPhysics.LongNameMorphDuration;
            double totalFitDur = morphDur + Math.Max(0, n - keepCount) * SlotReelPhysics.FanOutStaggerStep;
            _stage.AnimateFitScaleTo(targetFit, totalFitDur);

            for (int i = 0; i < keepCount; i++)
            {
                SlotUnit col = active[i];
                col.PoolIndex = i;
                col.PoolKind = _stage.ClassifyPoolKind(targetChars[i]);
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
                SlotPoolKind pk = _stage.ClassifyPoolKind(targetChars[i]);
                double speed = SlotReelPhysics.ComputeCruiseSpeed(i);
                SlotUnit child = _stage.CreateColumn(
                    SlotKind.NameChar,
                    _stage.PickPoolChar(i, pk, ""),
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
                _stage.AddReel(child);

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
            _stage.AnimateFitScaleTo(targetFit, 0.34);
            double activeMorphLeft = 0.0;
            int count = Math.Min(active.Count, n);
            for (int i = 0; i < count; i++)
            {
                SlotUnit r = active[i];
                r.PoolKind = _stage.ClassifyPoolKind(targetChars[i]);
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

        _stage.EnsureRenderingLoop();
    }

    public void ForceCompleteTo(string text, DeveloperEggReelEngine developerEgg)
    {
        if (CanDisplayAsReels(text))
        {
            SetStaticText(text, developerEgg);
        }
        else
        {
            _stage.StopRenderingLoop();
            developerEgg.Cancel();
            _isRolling = false;
            _isRevealing = false;
            _pending2CharFusion = null;
            _stage.ResetCelebration();
            _stage.SnapFitScale(1.0);
            _stage.ClearAllReels();
        }
    }

#if INCLUDE_CI_TOOLS
    public void SetPreviewRollingFrame(string centerName, DeveloperEggReelEngine developerEgg)
    {
        _stage.StopRenderingLoop();
        developerEgg.Cancel();
        _stage.SetMode(installProgressMode: false);
        _isRolling = false;
        _isRevealing = false;
        _pending2CharFusion = null;
        _stage.ResetCelebration();
        _stage.ResetStageTransformScale();
        _stage.ClearAllReels();

        string[] chars = _stage.SplitTextElements(centerName.Trim());
        int count = Math.Clamp(chars.Length, 1, SlotReelPhysics.MaxRollingSlotCount);
        double[] widths = SlotReelPhysics.ComputeSlotWidths(chars.AsSpan(0, count));
        double[] xs = SlotReelPhysics.ComputeCenteredSlotPositions(widths);
        _stage.CurrentLogicalNaturalWidth = SlotReelPhysics.ComputeTotalWidth(widths);
        _stage.SnapFitScale(_stage.ComputeFitScaleForNaturalWidth(_stage.CurrentLogicalNaturalWidth));

        double[] offsets = [0.22, -0.31, 0.36, -0.18];
        for (int i = 0; i < count; i++)
        {
            SlotPoolKind pk = _stage.ClassifyPoolKind(chars[i]);
            SlotUnit r = _stage.CreateColumn(SlotKind.NameChar, chars[i], xs[i], widths[i], i, SlotReelPhysics.ComputeCruiseSpeed(i), pk);
            r.Pos = offsets[i % offsets.Length];
            r.DrumPresence = 1.0;
            r.DrumTarget = 1.0;
            _stage.AddReel(r);
        }

        _stage.RenderAllReels(1.0);
    }
#endif

    public void Step(double dt, DeveloperEggReelEngine developerEgg)
    {
        _stage.StepFitScale(dt);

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
        IReadOnlyList<SlotUnit> reels = _stage.Reels;

        for (int i = reels.Count - 1; i >= 0; i--)
        {
            SlotUnit r = reels[i];
            if (!r.StepMorph(dt))
            {
                _stage.RemoveReelAt(i);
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

                if (r.SpringT > 0.56 && Math.Abs(err) * _stage.CellHeight < 0.35)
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

        if (_isRevealing && allDone)
        {
            bool anyActiveMorph = false;
            for (int i = 0; i < reels.Count; i++)
            {
                SlotUnit r = reels[i];
                if (r.IsMorphing && !r.RemoveWhenMorphed)
                {
                    anyActiveMorph = true;
                    break;
                }
            }

            if (!anyActiveMorph)
            {
                _isRevealing = false;
                if (developerEgg.IsRevealingDeveloper)
                {
                    developerEgg.OnDeveloperRevealed();
                }
                else
                {
                    _stage.StartCelebration();
                    _stage.RaiseRevealCompleted();
                }
            }
        }

        if (developerEgg.IsActive)
        {
            developerEgg.Step(dt, this);
        }

        double bounceScale = _stage.StepCelebration(dt);
        _stage.RenderAllReels(bounceScale);

        bool developerActive = developerEgg.IsBusy;
        bool anyActiveVisual = _isRolling || _isRevealing || developerActive || _stage.IsCelebrating || _stage.IsFitScaleAnimating;
        if (!anyActiveVisual)
        {
            for (int i = 0; i < reels.Count; i++)
            {
                SlotUnit r = reels[i];
                if (r.IsMorphing || r.LockAccentT >= 0.0 || r.DrumPresence > 0.01)
                {
                    anyActiveVisual = true;
                    break;
                }
            }
        }

        if (!anyActiveVisual)
        {
            _stage.StopRenderingLoop();
        }
    }

    internal void BeginInhaleForReels(List<SlotUnit> visible)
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
        List<SlotUnit> active = _stage.GetActiveReels();
        if (active.Count != 3)
        {
            return active;
        }

        SlotUnit centerParent = active[1];
        SlotPoolKind twinPoolKind = _stage.ClassifyPoolKind(targetChars[2]);
        SlotUnit twin = _stage.CreateColumn(
            SlotKind.NameChar,
            _stage.PickPoolChar(2, twinPoolKind, ""),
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

        _stage.InsertReelAfter(centerParent, twin);

        List<SlotUnit> nextActive = [active[0], centerParent, twin, active[2]];
        nextActive[0].BeginMorph(xs[0], 1.0, SlotReelPhysics.FissionDuration, false, SlotMorphRole.Normal, toWidth: widths[0]);
        nextActive[1].BeginMorph(xs[1], 1.0, SlotReelPhysics.FissionDuration, false, SlotMorphRole.FissionParent, toWidth: widths[1]);
        nextActive[2].BeginMorph(xs[2], 1.0, SlotReelPhysics.FissionDuration, false, SlotMorphRole.FissionChild, toWidth: widths[2]);
        nextActive[3].BeginMorph(xs[3], 1.0, SlotReelPhysics.FissionDuration, false, SlotMorphRole.Normal, toWidth: widths[3]);

        for (int i = 0; i < 4; i++)
        {
            nextActive[i].PoolIndex = i;
            nextActive[i].PoolKind = _stage.ClassifyPoolKind(targetChars[i]);
            nextActive[i].CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(i);
        }

        return nextActive;
    }

    internal void BeginNameReelDeceleration(SlotUnit r)
    {
        double v0 = r.Vel > 1.5
            ? Math.Max(4.5, r.Vel)
            : Math.Max(4.5, r.CruiseSpeed * 0.65);
        int targetIdx = SlotReelPhysics.ChooseNameStopTargetCell(r.Pos, v0);
        r.Strip[targetIdx] = r.TargetChar;
        r.Strip[targetIdx - 1] = _stage.PickCharForColumn(r, r.TargetChar);
        r.Strip[targetIdx + 1] = _stage.PickCharForColumn(r, r.TargetChar);

        (double a, double b, _) = SlotReelPhysics.ComputeSpringCoefficients(r.Pos, v0, targetIdx);
        r.State = SlotMotionState.Decelerating;
        r.SpringT = 0.0;
        r.SpringTarget = targetIdx;
        r.SpringA = a;
        r.SpringB = b;
        r.HasFlashed = false;
    }
}
