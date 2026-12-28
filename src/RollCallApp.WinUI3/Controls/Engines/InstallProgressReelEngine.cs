using Microsoft.UI.Text;
using RollCallApp.WinUI3.Motion;

namespace RollCallApp.WinUI3.Controls.Engines;

internal sealed class InstallProgressReelEngine
{
    private enum ProgressPhase
    {
        Idle,
        Warmup,
        Fission2To5,
        Cruise5,
        Fuse5To4,
        Done
    }

    private readonly ISlotReelStage _stage;
    private ProgressPhase _progressPhase = ProgressPhase.Idle;
    private double _progressElapsed;
    private double _realInstallProgress;
    private bool _realInstallFinished;
    private double _displayedProgressPct;

    public InstallProgressReelEngine(ISlotReelStage stage)
    {
        _stage = stage ?? throw new ArgumentNullException(nameof(stage));
    }

    public bool IsBusy => _progressPhase != ProgressPhase.Idle && _progressPhase != ProgressPhase.Done;

    public void ConfigureMode(bool darkDesktopSurface)
    {
        _stage.StopRenderingLoop();
        _progressPhase = ProgressPhase.Idle;
        _stage.ConfigureSurface(
            installProgressMode: true,
            glyphFontSize: 104.0,
            glyphFontWeight: FontWeights.Bold,
            cellHeight: SlotReelPhysics.ProgressCellHeight,
            enableEdgeFade: true,
            enableDropShadow: true,
            useSurfaceOverride: true,
            darkSurfaceOverride: darkDesktopSurface);
        _stage.SnapFitScale(1.0);
        _stage.ClearAllReels();
    }

    public void SetDesktopSurfaceTheme(bool darkDesktopSurface)
    {
        _stage.UpdateDesktopSurfaceTheme(darkDesktopSurface);
    }

    public void Start()
    {
        _stage.StopRenderingLoop();
        _stage.SetMode(installProgressMode: true);
        _progressPhase = ProgressPhase.Warmup;
        _progressElapsed = 0.0;
        _realInstallProgress = 0.0;
        _realInstallFinished = false;
        _displayedProgressPct = 0.0;
        _stage.ResetCelebration();
        _stage.SnapFitScale(1.0);
        _stage.ResetStageTransformScale();

        _stage.ClearAllReels();

        double[] xs2 = SlotReelPhysics.ComputeCenteredSlotPositions([SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
        SlotUnit d0 = _stage.CreateColumn(SlotKind.Digit, "0", xs2[0], SlotReelPhysics.ProgressDigitWidth, 0, 11.2);
        SlotUnit pct = _stage.CreateColumn(SlotKind.Percent, "%", xs2[1], SlotReelPhysics.ProgressPercentWidth, 0, 0);
        d0.Pos = 0.0;
        d0.DrumPresence = 0.0;
        d0.DrumTarget = 0.0;
        _stage.AddReel(d0);
        _stage.AddReel(pct);

        _stage.RenderAllReels(1.0);
        _stage.EnsureRenderingLoop();
    }

    public void SetRealProgress(double fraction01)
    {
        _realInstallProgress = SlotReelPhysics.Clamp01(fraction01);
    }

    public void NotifyRealCompleted()
    {
        _realInstallProgress = 1.0;
        _realInstallFinished = true;
    }

    public void StopLoop()
    {
        _stage.StopRenderingLoop();
        _progressPhase = ProgressPhase.Idle;
    }

#if INCLUDE_CI_TOOLS
    public void SetPreviewFrame(double percentage, bool spinning)
    {
        _stage.StopRenderingLoop();
        _stage.SetMode(installProgressMode: true);
        _progressPhase = spinning ? ProgressPhase.Cruise5 : ProgressPhase.Done;
        _stage.ResetCelebration();
        _stage.SnapFitScale(1.0);
        _stage.ResetStageTransformScale();
        _stage.ClearAllReels();

        if (percentage < 10.0)
        {
            double[] xs2 = SlotReelPhysics.ComputeCenteredSlotPositions([SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
            SlotUnit d0 = _stage.CreateColumn(SlotKind.Digit, "0", xs2[0], SlotReelPhysics.ProgressDigitWidth, 0, 10.0);
            d0.Pos = Math.Max(0.0, percentage);
            d0.DrumPresence = spinning ? 1.0 : 0.0;
            SlotUnit pct = _stage.CreateColumn(SlotKind.Percent, "%", xs2[1], SlotReelPhysics.ProgressPercentWidth, 0, 0);
            _stage.AddReel(d0);
            _stage.AddReel(pct);
        }
        else if (percentage >= 99.95)
        {
            double[] xs4 = SlotReelPhysics.ComputeCenteredSlotPositions(
                [SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
            SlotUnit d1 = _stage.CreateColumn(SlotKind.Digit, "1", xs4[0], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            SlotUnit d2 = _stage.CreateColumn(SlotKind.Digit, "0", xs4[1], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            SlotUnit d3 = _stage.CreateColumn(SlotKind.Digit, "0", xs4[2], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            SlotUnit pct = _stage.CreateColumn(SlotKind.Percent, "%", xs4[3], SlotReelPhysics.ProgressPercentWidth, 0, 0);
            d1.Pos = 1.0;
            d2.Pos = 0.0;
            d3.Pos = 0.0;
            _stage.AddReel(d1);
            _stage.AddReel(d2);
            _stage.AddReel(d3);
            _stage.AddReel(pct);
        }
        else
        {
            double[] xs5 = SlotReelPhysics.ComputeCenteredSlotPositions(
                [SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDotWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
            int tens = (int)Math.Floor(percentage / 10.0);
            double ones = percentage % 10.0;
            double tenths = (percentage * 10.0) % 10.0;

            SlotUnit rTens = _stage.CreateColumn(SlotKind.Digit, tens.ToString(), xs5[0], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            rTens.Pos = tens + (spinning ? -0.04 : 0.0);
            rTens.DrumPresence = spinning ? 0.45 : 0.0;

            SlotUnit rOnes = _stage.CreateColumn(SlotKind.Digit, ((int)ones).ToString(), xs5[1], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            rOnes.Pos = Math.Floor(ones) + (spinning ? 0.16 : 0.0);
            rOnes.DrumPresence = spinning ? 1.0 : 0.0;

            SlotUnit rDot = _stage.CreateColumn(SlotKind.Dot, ".", xs5[2], SlotReelPhysics.ProgressDotWidth, 0, 0);

            SlotUnit rTenths = _stage.CreateColumn(SlotKind.Digit, ((int)tenths).ToString(), xs5[3], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            rTenths.Pos = Math.Floor(tenths) + (spinning ? -0.24 : 0.0);
            rTenths.DrumPresence = spinning ? 1.0 : 0.0;

            SlotUnit rPct = _stage.CreateColumn(SlotKind.Percent, "%", xs5[4], SlotReelPhysics.ProgressPercentWidth, 0, 0);

            _stage.AddReel(rTens);
            _stage.AddReel(rOnes);
            _stage.AddReel(rDot);
            _stage.AddReel(rTenths);
            _stage.AddReel(rPct);
        }

        _stage.RenderAllReels(1.0);
    }
#endif

    public void Step(double dt)
    {
        _progressElapsed += dt;
        IReadOnlyList<SlotUnit> reels = _stage.Reels;

        if (_progressPhase == ProgressPhase.Warmup)
        {
            SlotUnit r0 = reels[0];
            if (_progressElapsed >= 0.20 && r0.State == SlotMotionState.Idle)
            {
                r0.State = SlotMotionState.Starting;
                r0.StartElapsed = 0.0;
                r0.StartOriginPos = 0.0;
                r0.DrumTarget = 1.0;
            }

            if (r0.State == SlotMotionState.Starting)
            {
                r0.StartElapsed += dt;
                double u = Math.Min(1.0, r0.StartElapsed / SlotReelPhysics.StartDuration);
                (double delta, double vel) = SlotReelPhysics.EvaluateInhale(u, 11.2);
                r0.Pos = r0.StartOriginPos + delta;
                r0.Vel = Math.Max(0.0, vel);
                if (u >= 1.0)
                {
                    r0.State = SlotMotionState.Drive;
                    r0.Vel = 10.6;
                }
            }
            else if (r0.State == SlotMotionState.Drive)
            {
                r0.Vel = 10.6;
                r0.Pos += r0.Vel * dt;
            }

            _displayedProgressPct = Math.Clamp(r0.Pos, 0.0, 9.6);
            _stage.RaiseProgressChanged(_displayedProgressPct);

            if (_progressElapsed >= 1.12 && r0.Pos >= 8.6)
            {
                Execute2To5ProgressFission();
            }
        }
        else if (_progressPhase is ProgressPhase.Fission2To5 or ProgressPhase.Cruise5)
        {
            double timeU = SlotReelPhysics.Clamp01((_progressElapsed - 1.12) / 2.80);
            double easedTimePct = 10.0 + SlotReelPhysics.CubicBezier(timeU, 0.25, 0.1, 0.25, 1.0) * 88.6;
            double realCapPct = _realInstallFinished ? 98.6 : Math.Max(14.0, Math.Min(96.0, 10.0 + _realInstallProgress * 88.0));
            double pct = Math.Min(easedTimePct, realCapPct);
            _displayedProgressPct = Math.Max(_displayedProgressPct, pct);
            _stage.RaiseProgressChanged(_displayedProgressPct);

            SlotUnit tens = reels[0];
            SlotUnit ones = reels[1];
            SlotUnit tenths = reels[3];

            double targetTenths = _displayedProgressPct * 10.0;
            tenths.Vel = (targetTenths - tenths.Pos) / Math.Max(dt, 0.016);
            tenths.Pos += (targetTenths - tenths.Pos) * Math.Min(1.0, dt * 16.0);
            tenths.DrumTarget = 1.0;

            double targetOnes = _displayedProgressPct;
            ones.Vel = (targetOnes - ones.Pos) / Math.Max(dt, 0.016);
            ones.Pos += (targetOnes - ones.Pos) * Math.Min(1.0, dt * 12.0);
            ones.DrumTarget = 1.0;

            int decade = (int)Math.Floor(_displayedProgressPct / 10.0);
            double decFrac = (_displayedProgressPct % 10.0) / 10.0;
            double carry = decFrac > 0.84 ? SlotReelPhysics.Smoothstep(0.84, 1.0, decFrac) : 0.0;
            double targetTens = decade + carry;
            tens.Vel = Math.Max(1.5, (targetTens - tens.Pos) / Math.Max(dt, 0.016));
            tens.Pos += (targetTens - tens.Pos) * Math.Min(1.0, dt * 12.0);
            tens.DrumTarget = carry > 0.01 || _progressPhase == ProgressPhase.Fission2To5 ? 1.0 : 0.35;

            if (_progressPhase == ProgressPhase.Fission2To5 && _progressElapsed >= 1.12 + SlotReelPhysics.InstallerFissionDuration)
            {
                _progressPhase = ProgressPhase.Cruise5;
            }

            if (timeU >= 1.0 && _realInstallFinished)
            {
                Execute5To4ProgressFusion();
            }
        }
        else if (_progressPhase == ProgressPhase.Fuse5To4)
        {
            bool allSettled = true;
            foreach (SlotUnit r in reels)
            {
                if (r.Kind != SlotKind.Digit)
                {
                    continue;
                }

                if (r.State == SlotMotionState.Cruising)
                {
                    r.Pos += r.Vel * dt;
                    r.StopDelay -= dt;
                    if (r.StopDelay <= 0.0)
                    {
                        BeginDigitReelDeceleration(r, r.TargetDigit);
                    }

                    allSettled = false;
                }
                else if (r.State == SlotMotionState.Decelerating)
                {
                    r.SpringT += dt;
                    double disp = SlotReelPhysics.EvaluateSpringDisplacement(r.SpringT, r.SpringA, r.SpringB);
                    r.Pos = r.SpringTarget + disp;

                    if (r.LockAccentT < 0.0 && Math.Abs(disp) < 0.08 && r.SpringT > 0.16)
                    {
                        r.LockAccentT = 0.0;
                    }

                    if (r.SpringT > 0.32 && Math.Abs(disp) < 0.004)
                    {
                        r.Pos = r.SpringTarget;
                        r.State = SlotMotionState.Locked;
                        r.DrumTarget = 0.0;
                    }
                    else
                    {
                        allSettled = false;
                    }
                }

                if (r.LockAccentT >= 0.0 && r.LockAccentT < SlotReelPhysics.AccentFlashDuration)
                {
                    r.LockAccentT += dt;
                    allSettled = false;
                }
            }

            _displayedProgressPct = 100.0;
            _stage.RaiseProgressChanged(100.0);

            if (allSettled)
            {
                _progressPhase = ProgressPhase.Done;
                _stage.StartCelebration();
                _stage.RaiseInstallProgressCompleted();
            }
        }

        reels = _stage.Reels;
        for (int i = reels.Count - 1; i >= 0; i--)
        {
            SlotUnit r = reels[i];
            r.DrumPresence += (r.DrumTarget - r.DrumPresence) * Math.Min(1.0, dt * 11.0);
            if (!r.StepMorph(dt))
            {
                _stage.RemoveReelAt(i);
            }
        }

        double groupScale = _stage.StepCelebration(dt);
        _stage.RenderAllReels(groupScale);

        if (_progressPhase == ProgressPhase.Done && !_stage.IsCelebrating && _stage.Reels.All(r => !r.IsMorphing && r.DrumPresence <= 0.01))
        {
            _stage.StopRenderingLoop();
        }
    }

    private void Execute2To5ProgressFission()
    {
        IReadOnlyList<SlotUnit> reels = _stage.Reels;
        _progressPhase = ProgressPhase.Fission2To5;
        double[] xs5 = SlotReelPhysics.ComputeCenteredSlotPositions(
            [SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDotWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);

        SlotUnit parent = reels[0];
        SlotUnit pctReel = reels[1];
        double originX = parent.X;

        parent.Pos = 0.65;
        parent.Vel = 2.2;
        parent.State = SlotMotionState.Drive;
        parent.DrumTarget = 1.0;
        parent.BeginMorph(xs5[0], 1.0, SlotReelPhysics.InstallerFissionDuration, false, SlotMorphRole.FissionParent);

        SlotUnit ones = _stage.CreateColumn(SlotKind.Digit, "0", originX, SlotReelPhysics.ProgressDigitWidth, 0, 5.4);
        ones.Pos = 9.2;
        ones.Vel = 5.4;
        ones.State = SlotMotionState.Drive;
        ones.DrumTarget = 1.0;
        ones.DrumPresence = 0.8;
        ones.BeginMorph(xs5[1], 1.0, SlotReelPhysics.InstallerFissionDuration, false, SlotMorphRole.FissionChild);

        SlotUnit dot = _stage.CreateColumn(SlotKind.Dot, ".", originX + 10.0, SlotReelPhysics.ProgressDotWidth, 0, 0);
        dot.BeginMorph(xs5[2], 1.0, SlotReelPhysics.InstallerFissionDuration, false, SlotMorphRole.FissionChild);

        SlotUnit tenths = _stage.CreateColumn(SlotKind.Digit, "0", originX + 16.0, SlotReelPhysics.ProgressDigitWidth, 0, 16.5);
        tenths.Pos = 0.0;
        tenths.Vel = 16.5;
        tenths.State = SlotMotionState.Drive;
        tenths.DrumTarget = 1.0;
        tenths.DrumPresence = 0.9;
        tenths.BeginMorph(xs5[3], 1.0, SlotReelPhysics.InstallerFissionDuration, false, SlotMorphRole.FissionChild);

        pctReel.BeginMorph(xs5[4], 1.0, SlotReelPhysics.InstallerFissionDuration, false, SlotMorphRole.Normal);

        _stage.ReplaceReelList(new[] { parent, ones, dot, tenths, pctReel });
    }

    private void Execute5To4ProgressFusion()
    {
        IReadOnlyList<SlotUnit> reels = _stage.Reels;
        _progressPhase = ProgressPhase.Fuse5To4;
        double[] xs4 = SlotReelPhysics.ComputeCenteredSlotPositions(
            [SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);

        SlotUnit rTens = reels[0];
        SlotUnit rOnes = reels[1];
        SlotUnit rDot = reels[2];
        SlotUnit rTenths = reels[3];
        SlotUnit rPct = reels[4];

        rTens.Vel = 11.5;
        rTens.State = SlotMotionState.Cruising;
        rTens.DrumTarget = 1.0;
        rTens.StopDelay = 0.22;
        rTens.TargetDigit = 1;
        rTens.BeginMorph(xs4[0], 1.0, SlotReelPhysics.InstallerFusionDuration, false, SlotMorphRole.Normal);

        rOnes.Vel = 12.8;
        rOnes.State = SlotMotionState.Cruising;
        rOnes.DrumTarget = 1.0;
        rOnes.StopDelay = 0.22 + SlotReelPhysics.InstallerStopStagger;
        rOnes.TargetDigit = 0;
        rOnes.BeginMorph(xs4[1], 1.0, SlotReelPhysics.InstallerFusionDuration, false, SlotMorphRole.Normal);

        rDot.BeginMorph(xs4[2], 0.0, SlotReelPhysics.InstallerFusionDuration, true, SlotMorphRole.MergeDissolve);

        rTenths.Vel = 14.0;
        rTenths.State = SlotMotionState.Cruising;
        rTenths.DrumTarget = 1.0;
        rTenths.StopDelay = 0.22 + SlotReelPhysics.InstallerStopStagger * 2.0;
        rTenths.TargetDigit = 0;
        rTenths.BeginMorph(xs4[2], 1.0, SlotReelPhysics.InstallerFusionDuration, false, SlotMorphRole.MergeAbsorb);

        rPct.BeginMorph(xs4[3], 1.0, SlotReelPhysics.InstallerFusionDuration, false, SlotMorphRole.Normal);
    }

    private static void BeginDigitReelDeceleration(SlotUnit r, int finalDigit)
    {
        double v0 = Math.Max(5.0, r.Vel);
        int targetCell = SlotReelPhysics.ChooseDigitStopTargetCell(r.Pos, v0, finalDigit);
        (double a, double b, _) = SlotReelPhysics.ComputeSpringCoefficients(r.Pos, v0, targetCell);
        r.State = SlotMotionState.Decelerating;
        r.SpringT = 0.0;
        r.SpringTarget = targetCell;
        r.SpringA = a;
        r.SpringB = b;
        r.HasFlashed = false;
    }
}
