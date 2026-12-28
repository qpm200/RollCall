using RollCallApp.WinUI3.Motion;

namespace RollCallApp.WinUI3.Controls.Engines;

internal sealed class DeveloperEggReelEngine
{
    private enum DeveloperPhase
    {
        None,
        SpinningToDeveloper,
        RevealingDeveloper,
        PauseBeforeShift,
        ShiftAndSlideIn,
        ImpactRebound,
        SeparateAndColonRoll,
        Showing,
        RollBackSpinning,
        RollBackEmptyFading
    }

    private static readonly string[] ColonStripChars = ["·", "—", "｜", "：", "～", "•"];

    private readonly ISlotReelStage _stage;
    private DeveloperPhase _phase = DeveloperPhase.None;
    private double _phaseElapsed;
    private SlotUnit[]? _leftCols;
    private SlotUnit[]? _rightCols;
    private SlotUnit? _colonCol;
    private bool _colonSpawned;
    private bool _colonStopTriggered;
    private bool _rollBackEmpty;
    private string _rollBackTarget = "准备点名";
    private double _rollBackElapsed;
    private bool _rollBackStopTriggered;

    public DeveloperEggReelEngine(ISlotReelStage stage)
    {
        _stage = stage ?? throw new ArgumentNullException(nameof(stage));
    }

    public bool IsActive => _phase != DeveloperPhase.None;
    public bool IsShowing => _phase == DeveloperPhase.Showing;
    public bool IsBusy => _phase != DeveloperPhase.None && _phase != DeveloperPhase.Showing;
    public bool IsRevealingDeveloper => _phase == DeveloperPhase.RevealingDeveloper;

    public void Cancel()
    {
        ClearState();
    }

    public bool TryTakeShowingColumns(out SlotUnit[]? left, out SlotUnit[]? right, out SlotUnit? colon)
    {
        if (_phase == DeveloperPhase.Showing && _leftCols is { Length: 3 })
        {
            left = _leftCols;
            right = _rightCols;
            colon = _colonCol;
            ClearState();
            return true;
        }

        left = null;
        right = null;
        colon = null;
        ClearState();
        return false;
    }

    public void Start(NameDrawReelEngine nameDrawEngine)
    {
        if (_stage.IsInstallProgressMode)
        {
            nameDrawEngine.ConfigureMode();
        }

        ClearState();
        nameDrawEngine.ResetForDeveloperEgg();

        List<SlotUnit> active = _stage.GetActiveReels();
        if (active.Count == 0 || active.Count > 4)
        {
            _stage.ClearAllReels();
            _stage.SnapFitScale(1.0);
            string[] seed = ["准", "备", "点"];
            for (int i = 0; i < 3; i++)
            {
                double x = SlotReelPhysics.EqualSlotX(i, 3);
                SlotUnit col = _stage.CreateColumn(SlotKind.NameChar, seed[i], x, SlotReelPhysics.NameSlotWidth, i, SlotReelPhysics.ComputeCruiseSpeed(i));
                col.DrumPresence = 0.0;
                col.DrumTarget = 0.0;
                _stage.AddReel(col);
            }

            _stage.RenderAllReels(1.0);
        }

        nameDrawEngine.StartRolling(this);
        _phase = DeveloperPhase.SpinningToDeveloper;
        _phaseElapsed = 0.0;
        _stage.EnsureRenderingLoop();
    }

    public void StartRollBack(NameDrawReelEngine nameDrawEngine, string targetText, bool returnToEmptyState)
    {
        if (_phase == DeveloperPhase.None)
        {
            return;
        }

        _rollBackTarget = string.IsNullOrWhiteSpace(targetText) ? "准备点名" : targetText.Trim();
        _rollBackEmpty = returnToEmptyState;
        _rollBackElapsed = 0.0;
        _rollBackStopTriggered = false;
        _stage.ResetCelebration();

        if (returnToEmptyState)
        {
            foreach (SlotUnit r in _stage.Reels)
            {
                r.ResetImpact();
                r.BeginMorph(r.X, 0.0, 0.32, true, SlotMorphRole.MergeDissolve);
            }

            _phase = DeveloperPhase.RollBackEmptyFading;
            _phaseElapsed = 0.0;
            _stage.EnsureRenderingLoop();
            return;
        }

        string[] targetChars = _stage.SplitTextElements(_rollBackTarget);
        int targetCount = Math.Clamp(targetChars.Length, 1, SlotReelPhysics.MaxRollingSlotCount);
        double[] widths = SlotReelPhysics.ComputeSlotWidths(targetChars.AsSpan(0, targetCount));
        double[] xs = SlotReelPhysics.ComputeCenteredSlotPositions(widths);
        _stage.CurrentLogicalNaturalWidth = SlotReelPhysics.ComputeTotalWidth(widths);
        _stage.AnimateFitScaleTo(_stage.ComputeFitScaleForNaturalWidth(_stage.CurrentLogicalNaturalWidth), 0.42);

        if (_leftCols is { Length: 3 } && _rightCols is { Length: 3 })
        {
            SlotUnit[] available =
            [
                _leftCols[0], _leftCols[1], _leftCols[2],
                _rightCols[0], _rightCols[1], _rightCols[2]
            ];

            int reuseCount = Math.Min(targetCount, available.Length);
            var survivors = new List<SlotUnit>(targetCount);
            for (int i = 0; i < reuseCount; i++)
            {
                survivors.Add(available[i]);
            }

            foreach (SlotUnit r in _stage.Reels)
            {
                r.ResetImpact();
                if (!survivors.Contains(r))
                {
                    double dissolveTargetX = r == _colonCol ? 0.0 : xs[Math.Min(reuseCount - 1, xs.Length - 1)];
                    r.BeginMorph(dissolveTargetX, 0.0, 0.34, true, SlotMorphRole.MergeDissolve);
                }
            }

            for (int i = 0; i < reuseCount; i++)
            {
                SlotUnit col = survivors[i];
                col.CustomStripChars = null;
                col.PoolIndex = i;
                col.PoolKind = _stage.ClassifyPoolKind(targetChars[i]);
                col.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(i);
                col.TargetChar = targetChars[i];
                col.BeginMorph(xs[i], 1.0, 0.42, false, SlotMorphRole.Normal, toWidth: widths[i], toBaseScale: 1.0);
            }

            for (int i = reuseCount; i < targetCount; i++)
            {
                SlotPoolKind pk = _stage.ClassifyPoolKind(targetChars[i]);
                SlotUnit extra = _stage.CreateColumn(
                    SlotKind.NameChar,
                    _stage.PickPoolChar(i, pk, ""),
                    xs[reuseCount - 1],
                    widths[i],
                    i,
                    SlotReelPhysics.ComputeCruiseSpeed(i),
                    pk);
                extra.Opacity = 0.0;
                extra.TargetChar = targetChars[i];
                _stage.AddReel(extra);
                extra.BeginMorph(xs[i], 1.0, 0.42, false, SlotMorphRole.FissionChild, toWidth: widths[i], toBaseScale: 1.0, delay: (i - reuseCount) * SlotReelPhysics.FanOutStaggerStep);
                survivors.Add(extra);
            }

            nameDrawEngine.BeginInhaleForReels(survivors);
            _phase = DeveloperPhase.RollBackSpinning;
            _phaseElapsed = 0.0;
            _stage.EnsureRenderingLoop();
            return;
        }

        string fallbackTarget = _rollBackTarget;
        ClearState();
        nameDrawEngine.SetStaticText(fallbackTarget, this);
        _stage.RaiseDeveloperRollBackCompleted(false);
    }

    public void OnDeveloperRevealed()
    {
        if (_phase != DeveloperPhase.RevealingDeveloper)
        {
            return;
        }

        List<SlotUnit> revealed = _stage.GetActiveReels();
        if (revealed.Count == 3)
        {
            _leftCols = [revealed[0], revealed[1], revealed[2]];
            _phase = DeveloperPhase.PauseBeforeShift;
            _phaseElapsed = 0.0;
        }
        else
        {
            ClearState();
            _stage.StartCelebration();
            _stage.RaiseDeveloperChoreographyCompleted();
        }
    }

    public void Step(double dt, NameDrawReelEngine nameDrawEngine)
    {
        _phaseElapsed += dt;

        switch (_phase)
        {
            case DeveloperPhase.SpinningToDeveloper:
            {
                if (_phaseElapsed >= SlotReelPhysics.DeveloperDrawSpinDuration)
                {
                    _phase = DeveloperPhase.RevealingDeveloper;
                    _phaseElapsed = 0.0;
                    nameDrawEngine.StopWithTarget("开发者", this);
                }

                break;
            }

            case DeveloperPhase.PauseBeforeShift:
            {
                if (_phaseElapsed >= SlotReelPhysics.DeveloperPauseBeforeShiftDuration)
                {
                    if (_leftCols is not { Length: 3 })
                    {
                        ClearState();
                        _stage.RaiseDeveloperChoreographyCompleted();
                        return;
                    }

                    double[] preXs = SlotReelPhysics.ComputeDeveloperPreImpactXs();
                    double compact = SlotReelPhysics.DeveloperCompactScale;

                    for (int i = 0; i < 3; i++)
                    {
                        SlotUnit col = _leftCols[i];
                        col.ResetImpact();
                        col.BeginMorph(
                            preXs[i],
                            1.0,
                            SlotReelPhysics.DeveloperShiftLeftDuration,
                            false,
                            SlotMorphRole.Normal,
                            toWidth: SlotReelPhysics.DeveloperCharSlotWidth,
                            toBaseScale: compact);
                    }

                    string[] rightChars = ["陈", "消", "元"];
                    _rightCols = new SlotUnit[3];
                    for (int i = 0; i < 3; i++)
                    {
                        double startX = preXs[3 + i] + SlotReelPhysics.DeveloperSlideStartOffset;
                        SlotUnit rCol = _stage.CreateColumn(
                            SlotKind.NameChar,
                            rightChars[i],
                            startX,
                            SlotReelPhysics.DeveloperCharSlotWidth,
                            i,
                            SlotReelPhysics.ComputeCruiseSpeed(i));
                        rCol.BaseScale = compact;
                        rCol.FromBaseScale = compact;
                        rCol.ToBaseScale = compact;
                        rCol.Opacity = 0.0;
                        rCol.FromOpacity = 0.0;
                        rCol.ToOpacity = 0.0;
                        rCol.DrumPresence = 0.0;
                        rCol.DrumTarget = 0.0;
                        rCol.State = SlotMotionState.Locked;
                        _stage.AddReel(rCol);
                        _rightCols[i] = rCol;
                    }

                    _phase = DeveloperPhase.ShiftAndSlideIn;
                    _phaseElapsed = 0.0;
                }

                break;
            }

            case DeveloperPhase.ShiftAndSlideIn:
            {
                if (_leftCols is not { Length: 3 } || _rightCols is not { Length: 3 })
                {
                    ClearState();
                    _stage.RaiseDeveloperChoreographyCompleted();
                    return;
                }

                double slideT = (_phaseElapsed - SlotReelPhysics.DeveloperSlideInDelay)
                    / SlotReelPhysics.DeveloperSlideInDuration;

                if (slideT > 0.0)
                {
                    double[] preXs = SlotReelPhysics.ComputeDeveloperPreImpactXs();
                    double clamped = SlotReelPhysics.Clamp01(slideT);
                    double ease = SlotReelPhysics.EvaluateSlideInEase(clamped);
                    double fadeIn = SlotReelPhysics.Smoothstep(0.0, 0.20, clamped);
                    double pen = SlotReelPhysics.DeveloperContactPenetrationX;
                    double brakeSkew = 7.0 * SlotReelPhysics.Smoothstep(0.12, 0.85, clamped);
                    double speedStretch = 0.06 * (1.0 - clamped);

                    for (int i = 0; i < 3; i++)
                    {
                        SlotUnit rCol = _rightCols[i];
                        double startX = preXs[3 + i] + SlotReelPhysics.DeveloperSlideStartOffset;
                        double targetContactX = preXs[3 + i] - pen;
                        rCol.X = startX + (targetContactX - startX) * ease;
                        rCol.FromX = rCol.X;
                        rCol.ToX = rCol.X;
                        rCol.Opacity = fadeIn;
                        rCol.FromOpacity = fadeIn;
                        rCol.ToOpacity = fadeIn;
                        rCol.ImpactScaleX = 1.0 + speedStretch;
                        rCol.ImpactScaleY = 1.0 - speedStretch * 0.40;
                        rCol.ImpactSkewDeg = brakeSkew;
                    }
                }

                if (slideT >= 1.0)
                {
                    double[] preXs = SlotReelPhysics.ComputeDeveloperPreImpactXs();
                    double pen = SlotReelPhysics.DeveloperContactPenetrationX;
                    for (int i = 0; i < 3; i++)
                    {
                        SlotUnit rCol = _rightCols[i];
                        rCol.X = preXs[3 + i];
                        rCol.FromX = rCol.X;
                        rCol.ToX = rCol.X;
                        rCol.ImpactOffsetX = -pen;
                        rCol.Opacity = 1.0;
                        rCol.FromOpacity = 1.0;
                        rCol.ToOpacity = 1.0;
                        rCol.ImpactScaleX = 1.0;
                        rCol.ImpactScaleY = 1.0;
                        rCol.ImpactSkewDeg = 0.0;
                    }

                    _leftCols[2].LockAccentT = 0.0;
                    _rightCols[0].LockAccentT = 0.0;

                    _phase = DeveloperPhase.ImpactRebound;
                    _phaseElapsed = 0.0;
                }

                break;
            }

            case DeveloperPhase.ImpactRebound:
            {
                if (_leftCols is not { Length: 3 } || _rightCols is not { Length: 3 })
                {
                    ClearState();
                    _stage.RaiseDeveloperChoreographyCompleted();
                    return;
                }

                double[] leftDelays = [0.036, 0.018, 0.0];
                double[] leftPushes = [-8.0, -11.5, -15.0];
                double[] leftSquashes = [0.09, 0.15, 0.23];
                double[] leftSkews = [-4.0, -7.0, -10.0];

                for (int i = 0; i < 3; i++)
                {
                    double localT = _phaseElapsed - leftDelays[i];
                    var (ox, sx, sy, skew) = SlotReelPhysics.EvaluateImpactDeformation(
                        localT,
                        leftPushes[i],
                        leftSquashes[i],
                        leftSkews[i],
                        reboundBoost: 0.75);
                    _leftCols[i].ImpactOffsetX = ox;
                    _leftCols[i].ImpactScaleX = sx;
                    _leftCols[i].ImpactScaleY = sy;
                    _leftCols[i].ImpactSkewDeg = skew;
                }

                double pen = SlotReelPhysics.DeveloperContactPenetrationX;
                double[] rightSinAmps = [-29.0, -34.0, -38.0];
                double[] rightSquashes = [0.22, 0.15, 0.10];
                double[] rightSkews = [-9.5, -6.5, -4.0];

                for (int i = 0; i < 3; i++)
                {
                    var (ox, sx, sy, skew) = SlotReelPhysics.EvaluateIncomingCrashDeformation(
                        _phaseElapsed,
                        pen,
                        rightSinAmps[i],
                        rightSquashes[i],
                        rightSkews[i]);
                    _rightCols[i].ImpactOffsetX = ox;
                    _rightCols[i].ImpactScaleX = sx;
                    _rightCols[i].ImpactScaleY = sy;
                    _rightCols[i].ImpactSkewDeg = skew;
                }

                if (_phaseElapsed >= SlotReelPhysics.DeveloperImpactSettleDuration)
                {
                    double[] finalXs = SlotReelPhysics.ComputeDeveloperFinalXs();
                    double compact = SlotReelPhysics.DeveloperCompactScale;

                    for (int i = 0; i < 3; i++)
                    {
                        SlotUnit lCol = _leftCols[i];
                        lCol.ResetImpact();
                        lCol.BeginMorph(finalXs[i], 1.0, SlotReelPhysics.DeveloperSeparateDuration, false, SlotMorphRole.Normal, toBaseScale: compact);

                        SlotUnit rCol = _rightCols[i];
                        rCol.ResetImpact();
                        rCol.BeginMorph(finalXs[4 + i], 1.0, SlotReelPhysics.DeveloperSeparateDuration, false, SlotMorphRole.Normal, toBaseScale: compact);
                    }

                    _colonSpawned = false;
                    _colonStopTriggered = false;
                    _phase = DeveloperPhase.SeparateAndColonRoll;
                    _phaseElapsed = 0.0;
                }

                break;
            }

            case DeveloperPhase.SeparateAndColonRoll:
            {
                if (!_colonSpawned && _phaseElapsed >= SlotReelPhysics.DeveloperColonAppearDelay)
                {
                    _colonSpawned = true;
                    double[] finalXs = SlotReelPhysics.ComputeDeveloperFinalXs();
                    double compact = SlotReelPhysics.DeveloperCompactScale;

                    SlotUnit colon = _stage.CreateColumn(
                        SlotKind.NameChar,
                        "·",
                        finalXs[3],
                        SlotReelPhysics.DeveloperColonSlotWidth,
                        0,
                        14.0);
                    colon.CustomStripChars = new List<string>(ColonStripChars);
                    colon.Strip.Clear();
                    colon.Strip[-2] = "～";
                    colon.Strip[-1] = "·";
                    colon.Strip[0] = "—";
                    colon.Strip[1] = "｜";
                    colon.Strip[2] = "：";
                    colon.BaseScale = compact;
                    colon.FromBaseScale = compact;
                    colon.ToBaseScale = compact;
                    colon.Opacity = 0.0;
                    colon.Pos = -0.35;
                    colon.Vel = 14.0;
                    colon.State = SlotMotionState.Cruising;
                    colon.DrumPresence = 1.0;
                    colon.DrumTarget = 1.0;
                    colon.BeginMorph(finalXs[3], 1.0, 0.16, false, SlotMorphRole.FissionChild, toBaseScale: compact);
                    _stage.AddReel(colon);
                    _colonCol = colon;
                }

                if (_colonSpawned
                    && !_colonStopTriggered
                    && _colonCol is not null
                    && _phaseElapsed >= SlotReelPhysics.DeveloperColonAppearDelay + SlotReelPhysics.DeveloperColonRollDuration)
                {
                    _colonStopTriggered = true;
                    _colonCol.TargetChar = "：";
                    nameDrawEngine.BeginNameReelDeceleration(_colonCol);
                }

                if (_colonStopTriggered
                    && _colonCol is not null
                    && _colonCol.State == SlotMotionState.Locked
                    && _stage.Reels.All(r => !r.IsMorphing || r.RemoveWhenMorphed))
                {
                    _phase = DeveloperPhase.Showing;
                    _phaseElapsed = 0.0;
                    _stage.RaiseDeveloperChoreographyCompleted();
                }

                break;
            }

            case DeveloperPhase.RollBackSpinning:
            {
                _rollBackElapsed += dt;
                List<SlotUnit> active = _stage.GetActiveReels();

                if (!_rollBackStopTriggered && _rollBackElapsed >= SlotReelPhysics.DeveloperRollBackSpinDuration)
                {
                    _rollBackStopTriggered = true;
                    double stagger = Math.Min(0.14, SlotReelPhysics.ComputeRevealStaggerStep(active.Count));
                    for (int i = 0; i < active.Count; i++)
                    {
                        active[i].StopDelay = i * stagger;
                    }
                }

                if (_rollBackStopTriggered
                    && active.All(r => r.State == SlotMotionState.Locked && !r.IsMorphing)
                    && _stage.Reels.All(r => !r.RemoveWhenMorphed))
                {
                    bool wasEmpty = _rollBackEmpty;
                    ClearState();
                    _stage.StartCelebration();
                    _stage.RaiseDeveloperRollBackCompleted(wasEmpty);
                }

                break;
            }

            case DeveloperPhase.RollBackEmptyFading:
            {
                if (_stage.Reels.Count == 0)
                {
                    ClearState();
                    _stage.RaiseDeveloperRollBackCompleted(true);
                }

                break;
            }
        }
    }

    private void ClearState()
    {
        _phase = DeveloperPhase.None;
        _phaseElapsed = 0.0;
        _leftCols = null;
        _rightCols = null;
        _colonCol = null;
        _colonSpawned = false;
        _colonStopTriggered = false;
        _rollBackEmpty = false;
        _rollBackElapsed = 0.0;
        _rollBackStopTriggered = false;
    }
}
