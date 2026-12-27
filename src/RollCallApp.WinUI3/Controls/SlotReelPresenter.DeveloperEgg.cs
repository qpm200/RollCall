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


    // Developer easter egg ("开发者：陈消元") choreography state
    private DeveloperPhase _developerPhase = DeveloperPhase.None;
    private double _developerPhaseElapsed;
    private SlotUnit[]? _developerLeftCols;
    private SlotUnit[]? _developerRightCols;
    private SlotUnit? _developerColonCol;
    private bool _developerColonSpawned;
    private bool _developerColonStopTriggered;
    private bool _developerRollBackEmpty;
    private string _developerRollBackTarget = "准备点名";
    private double _developerRollBackElapsed;
    private bool _developerRollBackStopTriggered;


    public void CancelDeveloperEasterEgg()
    {
        ClearDeveloperState();
    }

    private void ClearDeveloperState()
    {
        _developerPhase = DeveloperPhase.None;
        _developerPhaseElapsed = 0.0;
        _developerLeftCols = null;
        _developerRightCols = null;
        _developerColonCol = null;
        _developerColonSpawned = false;
        _developerColonStopTriggered = false;
        _developerRollBackEmpty = false;
        _developerRollBackElapsed = 0.0;
        _developerRollBackStopTriggered = false;
    }

    public void StartDeveloperEasterEgg()
    {
        if (_mode != PresenterMode.NameDraw)
        {
            ConfigureNameDrawMode();
        }

        ClearDeveloperState();
        _isRolling = false;
        _isRevealing = false;
        _celebrationT = -1.0;
        _pending2CharFusion = null;

        List<SlotUnit> active = GetActiveReels();
        if (active.Count == 0 || active.Count > 4)
        {
            ClearAllReels();
            SnapFitScale(1.0);
            string[] seed = ["准", "备", "点"];
            for (int i = 0; i < 3; i++)
            {
                double x = SlotReelPhysics.EqualSlotX(i, 3);
                SlotUnit col = CreateColumn(SlotKind.NameChar, seed[i], x, SlotReelPhysics.NameSlotWidth, i, SlotReelPhysics.ComputeCruiseSpeed(i));
                col.DrumPresence = 0.0;
                col.DrumTarget = 0.0;
                _reels.Add(col);
            }

            RenderAllReels(1.0);
        }

        StartRolling();
        _developerPhase = DeveloperPhase.SpinningToDeveloper;
        _developerPhaseElapsed = 0.0;
        EnsureRenderingLoop();
    }

    public void StartDeveloperRollBack(string targetText, bool returnToEmptyState)
    {
        if (_developerPhase == DeveloperPhase.None)
        {
            return;
        }

        _developerRollBackTarget = string.IsNullOrWhiteSpace(targetText) ? "准备点名" : targetText.Trim();
        _developerRollBackEmpty = returnToEmptyState;
        _developerRollBackElapsed = 0.0;
        _developerRollBackStopTriggered = false;
        _celebrationT = -1.0;

        if (returnToEmptyState)
        {
            foreach (SlotUnit r in _reels)
            {
                r.ResetImpact();
                r.BeginMorph(r.X, 0.0, 0.32, true, SlotMorphRole.MergeDissolve);
            }

            _developerPhase = DeveloperPhase.RollBackEmptyFading;
            _developerPhaseElapsed = 0.0;
            EnsureRenderingLoop();
            return;
        }

        string[] targetChars = SplitTextElements(_developerRollBackTarget);
        int targetCount = Math.Clamp(targetChars.Length, 1, SlotReelPhysics.MaxRollingSlotCount);
        double[] widths = SlotReelPhysics.ComputeSlotWidths(targetChars.AsSpan(0, targetCount));
        double[] xs = SlotReelPhysics.ComputeCenteredSlotPositions(widths);
        _currentLogicalNaturalWidth = SlotReelPhysics.ComputeTotalWidth(widths);
        AnimateFitScaleTo(ComputeFitScaleForNaturalWidth(_currentLogicalNaturalWidth), 0.42);

        if (_developerLeftCols is { Length: 3 } && _developerRightCols is { Length: 3 })
        {
            SlotUnit[] available =
            [
                _developerLeftCols[0], _developerLeftCols[1], _developerLeftCols[2],
                _developerRightCols[0], _developerRightCols[1], _developerRightCols[2]
            ];

            int reuseCount = Math.Min(targetCount, available.Length);
            var survivors = new List<SlotUnit>(targetCount);
            for (int i = 0; i < reuseCount; i++)
            {
                survivors.Add(available[i]);
            }

            foreach (SlotUnit r in _reels)
            {
                r.ResetImpact();
                if (!survivors.Contains(r))
                {
                    double dissolveTargetX = r == _developerColonCol ? 0.0 : xs[Math.Min(reuseCount - 1, xs.Length - 1)];
                    r.BeginMorph(dissolveTargetX, 0.0, 0.34, true, SlotMorphRole.MergeDissolve);
                }
            }

            for (int i = 0; i < reuseCount; i++)
            {
                SlotUnit col = survivors[i];
                col.CustomStripChars = null;
                col.PoolIndex = i;
                col.PoolKind = ClassifyPoolKind(targetChars[i]);
                col.CruiseSpeed = SlotReelPhysics.ComputeCruiseSpeed(i);
                col.TargetChar = targetChars[i];
                col.BeginMorph(xs[i], 1.0, 0.42, false, SlotMorphRole.Normal, toWidth: widths[i], toBaseScale: 1.0);
            }

            for (int i = reuseCount; i < targetCount; i++)
            {
                SlotPoolKind pk = ClassifyPoolKind(targetChars[i]);
                SlotUnit extra = CreateColumn(
                    SlotKind.NameChar,
                    PickPoolChar(i, pk, ""),
                    xs[reuseCount - 1],
                    widths[i],
                    i,
                    SlotReelPhysics.ComputeCruiseSpeed(i),
                    pk);
                extra.Opacity = 0.0;
                extra.TargetChar = targetChars[i];
                _reels.Add(extra);
                extra.BeginMorph(xs[i], 1.0, 0.42, false, SlotMorphRole.FissionChild, toWidth: widths[i], toBaseScale: 1.0, delay: (i - reuseCount) * SlotReelPhysics.FanOutStaggerStep);
                survivors.Add(extra);
            }

            BeginInhaleForReels(survivors);
            _developerPhase = DeveloperPhase.RollBackSpinning;
            _developerPhaseElapsed = 0.0;
            EnsureRenderingLoop();
            return;
        }

        SetStaticText(_developerRollBackTarget);
        DeveloperRollBackCompleted?.Invoke(this, false);
    }

    private void StepDeveloperChoreography(double dt)
    {
        _developerPhaseElapsed += dt;

        switch (_developerPhase)
        {
            case DeveloperPhase.SpinningToDeveloper:
            {
                if (_developerPhaseElapsed >= SlotReelPhysics.DeveloperDrawSpinDuration)
                {
                    _developerPhase = DeveloperPhase.RevealingDeveloper;
                    _developerPhaseElapsed = 0.0;
                    StopWithTarget("开发者");
                }

                break;
            }

            case DeveloperPhase.PauseBeforeShift:
            {
                if (_developerPhaseElapsed >= SlotReelPhysics.DeveloperPauseBeforeShiftDuration)
                {
                    if (_developerLeftCols is not { Length: 3 })
                    {
                        ClearDeveloperState();
                        DeveloperChoreographyCompleted?.Invoke(this, EventArgs.Empty);
                        return;
                    }

                    double[] preXs = SlotReelPhysics.ComputeDeveloperPreImpactXs();
                    double compact = SlotReelPhysics.DeveloperCompactScale;

                    for (int i = 0; i < 3; i++)
                    {
                        SlotUnit col = _developerLeftCols[i];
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
                    _developerRightCols = new SlotUnit[3];
                    for (int i = 0; i < 3; i++)
                    {
                        double startX = preXs[3 + i] + SlotReelPhysics.DeveloperSlideStartOffset;
                        SlotUnit rCol = CreateColumn(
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
                        _reels.Add(rCol);
                        _developerRightCols[i] = rCol;
                    }

                    _developerPhase = DeveloperPhase.ShiftAndSlideIn;
                    _developerPhaseElapsed = 0.0;
                }

                break;
            }

            case DeveloperPhase.ShiftAndSlideIn:
            {
                if (_developerLeftCols is not { Length: 3 } || _developerRightCols is not { Length: 3 })
                {
                    ClearDeveloperState();
                    DeveloperChoreographyCompleted?.Invoke(this, EventArgs.Empty);
                    return;
                }

                double slideT = (_developerPhaseElapsed - SlotReelPhysics.DeveloperSlideInDelay)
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
                        SlotUnit rCol = _developerRightCols[i];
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
                        SlotUnit rCol = _developerRightCols[i];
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

                    _developerLeftCols[2].LockAccentT = 0.0;
                    _developerRightCols[0].LockAccentT = 0.0;

                    _developerPhase = DeveloperPhase.ImpactRebound;
                    _developerPhaseElapsed = 0.0;
                }

                break;
            }

            case DeveloperPhase.ImpactRebound:
            {
                if (_developerLeftCols is not { Length: 3 } || _developerRightCols is not { Length: 3 })
                {
                    ClearDeveloperState();
                    DeveloperChoreographyCompleted?.Invoke(this, EventArgs.Empty);
                    return;
                }

                double[] leftDelays = [0.036, 0.018, 0.0];
                double[] leftPushes = [-8.0, -11.5, -15.0];
                double[] leftSquashes = [0.09, 0.15, 0.23];
                double[] leftSkews = [-4.0, -7.0, -10.0];

                for (int i = 0; i < 3; i++)
                {
                    double localT = _developerPhaseElapsed - leftDelays[i];
                    var (ox, sx, sy, skew) = SlotReelPhysics.EvaluateImpactDeformation(
                        localT,
                        leftPushes[i],
                        leftSquashes[i],
                        leftSkews[i],
                        reboundBoost: 0.75);
                    _developerLeftCols[i].ImpactOffsetX = ox;
                    _developerLeftCols[i].ImpactScaleX = sx;
                    _developerLeftCols[i].ImpactScaleY = sy;
                    _developerLeftCols[i].ImpactSkewDeg = skew;
                }

                double pen = SlotReelPhysics.DeveloperContactPenetrationX;
                double[] rightSinAmps = [-29.0, -34.0, -38.0];
                double[] rightSquashes = [0.22, 0.15, 0.10];
                double[] rightSkews = [-9.5, -6.5, -4.0];

                for (int i = 0; i < 3; i++)
                {
                    var (ox, sx, sy, skew) = SlotReelPhysics.EvaluateIncomingCrashDeformation(
                        _developerPhaseElapsed,
                        pen,
                        rightSinAmps[i],
                        rightSquashes[i],
                        rightSkews[i]);
                    _developerRightCols[i].ImpactOffsetX = ox;
                    _developerRightCols[i].ImpactScaleX = sx;
                    _developerRightCols[i].ImpactScaleY = sy;
                    _developerRightCols[i].ImpactSkewDeg = skew;
                }

                if (_developerPhaseElapsed >= SlotReelPhysics.DeveloperImpactSettleDuration)
                {
                    double[] finalXs = SlotReelPhysics.ComputeDeveloperFinalXs();
                    double compact = SlotReelPhysics.DeveloperCompactScale;

                    for (int i = 0; i < 3; i++)
                    {
                        SlotUnit lCol = _developerLeftCols[i];
                        lCol.ResetImpact();
                        lCol.BeginMorph(finalXs[i], 1.0, SlotReelPhysics.DeveloperSeparateDuration, false, SlotMorphRole.Normal, toBaseScale: compact);

                        SlotUnit rCol = _developerRightCols[i];
                        rCol.ResetImpact();
                        rCol.BeginMorph(finalXs[4 + i], 1.0, SlotReelPhysics.DeveloperSeparateDuration, false, SlotMorphRole.Normal, toBaseScale: compact);
                    }

                    _developerColonSpawned = false;
                    _developerColonStopTriggered = false;
                    _developerPhase = DeveloperPhase.SeparateAndColonRoll;
                    _developerPhaseElapsed = 0.0;
                }

                break;
            }

            case DeveloperPhase.SeparateAndColonRoll:
            {
                if (!_developerColonSpawned && _developerPhaseElapsed >= SlotReelPhysics.DeveloperColonAppearDelay)
                {
                    _developerColonSpawned = true;
                    double[] finalXs = SlotReelPhysics.ComputeDeveloperFinalXs();
                    double compact = SlotReelPhysics.DeveloperCompactScale;

                    SlotUnit colon = CreateColumn(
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
                    _reels.Add(colon);
                    _developerColonCol = colon;
                }

                if (_developerColonSpawned
                    && !_developerColonStopTriggered
                    && _developerColonCol is not null
                    && _developerPhaseElapsed >= SlotReelPhysics.DeveloperColonAppearDelay + SlotReelPhysics.DeveloperColonRollDuration)
                {
                    _developerColonStopTriggered = true;
                    _developerColonCol.TargetChar = "：";
                    BeginNameReelDeceleration(_developerColonCol);
                }

                if (_developerColonStopTriggered
                    && _developerColonCol is not null
                    && _developerColonCol.State == SlotMotionState.Locked
                    && _reels.All(r => !r.IsMorphing || r.RemoveWhenMorphed))
                {
                    _developerPhase = DeveloperPhase.Showing;
                    _developerPhaseElapsed = 0.0;
                    DeveloperChoreographyCompleted?.Invoke(this, EventArgs.Empty);
                }

                break;
            }

            case DeveloperPhase.RollBackSpinning:
            {
                _developerRollBackElapsed += dt;
                List<SlotUnit> active = GetActiveReels();

                if (!_developerRollBackStopTriggered && _developerRollBackElapsed >= SlotReelPhysics.DeveloperRollBackSpinDuration)
                {
                    _developerRollBackStopTriggered = true;
                    double stagger = Math.Min(0.14, SlotReelPhysics.ComputeRevealStaggerStep(active.Count));
                    for (int i = 0; i < active.Count; i++)
                    {
                        active[i].StopDelay = i * stagger;
                    }
                }

                if (_developerRollBackStopTriggered
                    && active.All(r => r.State == SlotMotionState.Locked && !r.IsMorphing)
                    && _reels.All(r => !r.RemoveWhenMorphed))
                {
                    bool wasEmpty = _developerRollBackEmpty;
                    ClearDeveloperState();
                    _celebrationT = 0.0;
                    DeveloperRollBackCompleted?.Invoke(this, wasEmpty);
                }

                break;
            }

            case DeveloperPhase.RollBackEmptyFading:
            {
                if (_reels.Count == 0)
                {
                    ClearDeveloperState();
                    DeveloperRollBackCompleted?.Invoke(this, true);
                }

                break;
            }
        }
    }

}
