using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Motion;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.ViewManagement;

namespace RollCallApp.WinUI3.Controls;

/// <summary>
/// Borderless 777 slot-reel presenter shared by MainWindow (name draw) and
/// InstallerWindow (0% -&gt; 10.0% -&gt; 100% progress animation).
/// </summary>
public sealed class SlotReelPresenter : Grid
{
    private static readonly string[] FallbackChars =
    [
        "张", "李", "王", "赵", "陈", "林", "周", "吴", "刘", "黄",
        "苏", "徐", "郑", "何", "梁", "郭", "思", "轩", "涵", "宇"
    ];

    private enum PresenterMode
    {
        NameDraw,
        InstallProgress
    }

    private enum MorphRole
    {
        Normal,
        MergeDissolve,
        MergeAbsorb,
        FissionParent,
        FissionChild
    }

    private enum ReelMotionState
    {
        Idle,
        Starting,
        Cruising,
        Decelerating,
        Locked,
        Drive
    }

    private enum ColumnKind
    {
        NameChar,
        Digit,
        Dot,
        Percent
    }

    private enum ProgressPhase
    {
        Idle,
        Warmup,
        Fission2To5,
        Cruise5,
        Fuse5To4,
        Done
    }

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

    private sealed class GlyphVisual
    {
        public required Grid Container { get; init; }
        public required TextBlock MainText { get; init; }
        public required TextBlock ShadowText { get; init; }
        public required CompositeTransform Transform { get; init; }
        public required SolidColorBrush MainBrush { get; init; }
        public required SolidColorBrush ShadowBrush { get; init; }
    }

    private sealed class ReelColumn
    {
        public required ColumnKind Kind { get; init; }
        public required Grid Root { get; init; }
        public required CompositeTransform Transform { get; init; }
        public required GlyphVisual[] Glyphs { get; init; }
        public required double Width { get; init; }
        public Dictionary<int, string> Strip { get; } = [];
        public List<string>? CustomStripChars { get; set; }
        public string FixedGlyph { get; set; } = string.Empty;
        public int PoolIndex { get; set; }
        public double CruiseSpeed { get; set; } = 13.5;

        public double Pos { get; set; }
        public double Vel { get; set; }
        public ReelMotionState State { get; set; } = ReelMotionState.Idle;
        public double StartDelay { get; set; }
        public double StartElapsed { get; set; }
        public double StartOriginPos { get; set; }

        public double StopDelay { get; set; } = -1;
        public string TargetChar { get; set; } = string.Empty;
        public int TargetDigit { get; set; }
        public double SpringT { get; set; }
        public int SpringTarget { get; set; }
        public double SpringA { get; set; }
        public double SpringB { get; set; }
        public bool HasFlashed { get; set; }
        public double LockAccentT { get; set; } = -1;

        public double X { get; set; }
        public double FromX { get; set; }
        public double ToX { get; set; }
        public double Opacity { get; set; } = 1.0;
        public double FromOpacity { get; set; } = 1.0;
        public double ToOpacity { get; set; } = 1.0;
        public double ScaleX { get; set; } = 1.0;
        public double ScaleY { get; set; } = 1.0;
        public double BaseScale { get; set; } = 1.0;
        public double FromBaseScale { get; set; } = 1.0;
        public double ToBaseScale { get; set; } = 1.0;
        public double ImpactOffsetX { get; set; }
        public double ImpactScaleX { get; set; } = 1.0;
        public double ImpactScaleY { get; set; } = 1.0;
        public double ImpactSkewDeg { get; set; }
        public double MorphT { get; set; } = 1.0;
        public double MorphDuration { get; set; } = SlotReelPhysics.FusionDuration;
        public MorphRole MorphRole { get; set; } = MorphRole.Normal;
        public bool RemoveWhenMorphed { get; set; }

        public double DrumPresence { get; set; }
        public double DrumTarget { get; set; }
    }

    private sealed class PendingTwoCharFusion
    {
        public double Delay { get; set; }
        public required ReelColumn LockedFirst { get; init; }
        public required ReelColumn MergeLeft { get; init; }
        public required ReelColumn MergeRight { get; init; }
        public required string TargetSecondChar { get; init; }
    }

    private readonly Canvas _stageCanvas;
    private readonly CompositeTransform _stageTransform;
    private readonly RectangleGeometry _clipGeometry;
    private readonly Random _random = new();
    private readonly Stopwatch _clock = new();
    private readonly List<ReelColumn> _reels = [];
    private readonly List<string>[] _pools = [[], [], [], []];

    private PresenterMode _mode = PresenterMode.NameDraw;
    private bool _isRenderingSubscribed;
    private double _lastTimestampSeconds;

    // Name draw state
    private bool _isRolling;
    private bool _isRevealing;
    private double _rollingElapsed;
    private bool _pending4To3Merge;
    private bool _pending2To3Split;
    private PendingTwoCharFusion? _pending2CharFusion;
    private double _celebrationT = -1;
    private string _currentLogicalText = string.Empty;

    // Developer easter egg ("开发者：陈消元") choreography state
    private static readonly string[] ColonStripChars = ["·", "—", "｜", "：", "～", "•"];
    private DeveloperPhase _developerPhase = DeveloperPhase.None;
    private double _developerPhaseElapsed;
    private ReelColumn[]? _developerLeftCols;
    private ReelColumn[]? _developerRightCols;
    private ReelColumn? _developerColonCol;
    private bool _developerColonSpawned;
    private bool _developerColonStopTriggered;
    private bool _developerRollBackEmpty;
    private string _developerRollBackTarget = "准备点名";
    private double _developerRollBackElapsed;
    private bool _developerRollBackStopTriggered;

    // Installer progress state
    private ProgressPhase _progressPhase = ProgressPhase.Idle;
    private double _progressElapsed;
    private double _realInstallProgress;
    private bool _realInstallFinished;
    private double _displayedProgressPct;
    private bool _darkSurfaceOverride;
    private bool _useSurfaceOverride;
    private bool _enableNakedEdgeFade;
    private bool _enableGlyphDropShadow;

    private FontFamily _displayFont = new("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI");
    private double _glyphFontSize = 35.0;
    private FontWeight _glyphFontWeight = FontWeights.SemiBold;
    private double _cellHeight = SlotReelPhysics.NameCellHeight;

    public event EventHandler? RevealCompleted;
    public event EventHandler? DeveloperChoreographyCompleted;
    public event EventHandler<bool>? DeveloperRollBackCompleted;
    public event EventHandler<double>? ProgressChanged;
    public event EventHandler? InstallProgressCompleted;

    public bool IsRolling => _isRolling;
    public bool IsRevealing => _isRevealing;
    public bool IsBusy => _isRolling || _isRevealing
        || (_developerPhase != DeveloperPhase.None && _developerPhase != DeveloperPhase.Showing)
        || (_mode == PresenterMode.InstallProgress && _progressPhase != ProgressPhase.Idle && _progressPhase != ProgressPhase.Done);

    public SlotReelPresenter()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Background = null;
        IsHitTestVisible = false;

        _clipGeometry = new RectangleGeometry();
        Clip = _clipGeometry;

        _stageTransform = new CompositeTransform();
        _stageCanvas = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _stageTransform
        };
        Children.Add(_stageCanvas);

        UpdatePools(Array.Empty<string>());

        SizeChanged += OnPresenterSizeChanged;
        ActualThemeChanged += (_, _) => RenderAllReels(1.0);
        Unloaded += (_, _) => StopRenderingLoop();
    }

    private static UISettings? s_uiSettings;
    private static volatile bool s_animationsEnabled = true;
    private static int s_uiSettingsInitialized;

    public static bool IsSystemAnimationsEnabled()
    {
        if (Interlocked.CompareExchange(ref s_uiSettingsInitialized, 1, 0) == 0)
        {
            try
            {
                s_uiSettings = new UISettings();
                s_animationsEnabled = s_uiSettings.AnimationsEnabled;
                s_uiSettings.AnimationsEnabledChanged += (sender, _) =>
                {
                    try { s_animationsEnabled = sender.AnimationsEnabled; } catch { }
                };
            }
            catch
            {
                s_animationsEnabled = true;
            }
        }

        return s_animationsEnabled;
    }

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
        ClearAllReels();
    }

    public void ConfigureInstallProgressMode(bool darkDesktopSurface)
    {
        StopRenderingLoop();
        _mode = PresenterMode.InstallProgress;
        _glyphFontSize = 104.0;
        _glyphFontWeight = FontWeights.Bold;
        _cellHeight = SlotReelPhysics.ProgressCellHeight;
        _enableNakedEdgeFade = true;
        _enableGlyphDropShadow = true;
        _useSurfaceOverride = true;
        _darkSurfaceOverride = darkDesktopSurface;
        ClearAllReels();
    }

    public void SetDesktopSurfaceTheme(bool darkDesktopSurface)
    {
        _useSurfaceOverride = true;
        _darkSurfaceOverride = darkDesktopSurface;
        RenderAllReels(1.0);
    }

    public void UpdatePools(IEnumerable<string> activeNames)
    {
        var allChars = new List<string>();
        var allSet = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < 4; i++)
        {
            _pools[i].Clear();
        }

        var posSets = new[]
        {
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal)
        };

        foreach (string rawName in activeNames)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                continue;
            }

            string[] chars = SplitTextElements(rawName.Trim());
            for (int i = 0; i < chars.Length; i++)
            {
                string ch = chars[i];
                if (allSet.Add(ch))
                {
                    allChars.Add(ch);
                }

                if (i < 4 && posSets[i].Add(ch))
                {
                    _pools[i].Add(ch);
                }
            }
        }

        foreach (string fb in FallbackChars)
        {
            if (allSet.Add(fb))
            {
                allChars.Add(fb);
            }
        }

        for (int i = 0; i < 4; i++)
        {
            foreach (string ch in allChars)
            {
                if (_pools[i].Count >= 10)
                {
                    break;
                }

                if (posSets[i].Add(ch))
                {
                    _pools[i].Add(ch);
                }
            }
        }
    }

    public bool CanDisplayAsReels(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        int len = SplitTextElements(text.Trim()).Length;
        return len is >= 1 and <= 4;
    }

    public bool IsDeveloperChoreographyActive => _developerPhase != DeveloperPhase.None;
    public bool IsDeveloperShowing => _developerPhase == DeveloperPhase.Showing;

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

    public void SetStaticText(string text)
    {
        StopRenderingLoop();
        ClearDeveloperState();
        _mode = PresenterMode.NameDraw;
        _isRolling = false;
        _isRevealing = false;
        _pending4To3Merge = false;
        _pending2To3Split = false;
        _pending2CharFusion = null;
        _celebrationT = -1;
        _currentLogicalText = text;
        _stageTransform.ScaleX = 1.0;
        _stageTransform.ScaleY = 1.0;

        ClearAllReels();

        string[] chars = SplitTextElements(text.Trim());
        int count = Math.Min(4, chars.Length);
        for (int i = 0; i < count; i++)
        {
            double x = SlotReelPhysics.EqualSlotX(i, count);
            ReelColumn reel = CreateColumn(ColumnKind.NameChar, chars[i], x, SlotReelPhysics.NameSlotWidth, i, SlotReelPhysics.CruiseSpeeds[i]);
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
        ReelColumn[]? devLeft = exitingDeveloperShow ? _developerLeftCols : null;
        ReelColumn[]? devRight = exitingDeveloperShow ? _developerRightCols : null;
        ReelColumn? devColon = exitingDeveloperShow ? _developerColonCol : null;
        ClearDeveloperState();

        _isRolling = true;
        _isRevealing = false;
        _rollingElapsed = 0.0;
        _celebrationT = -1;
        _pending2CharFusion = null;
        _pending4To3Merge = false;
        _pending2To3Split = false;

        if (exitingDeveloperShow && devLeft is not null)
        {
            if (devColon is not null)
            {
                MorphReel(devColon, 0.0, 0.0, 0.30, true, MorphRole.MergeDissolve);
            }

            if (devRight is not null)
            {
                for (int i = 0; i < devRight.Length; i++)
                {
                    devRight[i].ImpactOffsetX = 0.0;
                    devRight[i].ImpactScaleX = 1.0;
                    devRight[i].ImpactScaleY = 1.0;
                    devRight[i].ImpactSkewDeg = 0.0;
                    MorphReel(devRight[i], SlotReelPhysics.EqualSlotX(2, 3), 0.0, 0.34, true, MorphRole.MergeDissolve);
                }
            }

            var keep = new List<ReelColumn>(3);
            for (int i = 0; i < devLeft.Length; i++)
            {
                ReelColumn col = devLeft[i];
                col.ImpactOffsetX = 0.0;
                col.ImpactScaleX = 1.0;
                col.ImpactScaleY = 1.0;
                col.ImpactSkewDeg = 0.0;
                col.PoolIndex = i;
                col.CruiseSpeed = SlotReelPhysics.CruiseSpeeds[i];
                MorphReel(col, SlotReelPhysics.EqualSlotX(i, 3), 1.0, 0.36, false, MorphRole.Normal, toBaseScale: 1.0);
                keep.Add(col);
            }

            BeginInhaleForReels(keep);
            EnsureRenderingLoop();
            return;
        }

        List<ReelColumn> visible = GetActiveReels();
        if (visible.Count == 0 || visible.Count > 4)
        {
            SetStaticText("准备点名");
            _isRolling = true;
            visible = GetActiveReels();
        }

        if (visible.Count == 4)
        {
            _pending4To3Merge = true;
            BeginInhaleForReels(visible);
        }
        else if (visible.Count == 2)
        {
            _pending2To3Split = true;
            for (int i = 0; i < visible.Count; i++)
            {
                visible[i].PoolIndex = i;
                visible[i].CruiseSpeed = SlotReelPhysics.CruiseSpeeds[i];
            }

            BeginInhaleForReels(visible);
        }
        else if (visible.Count == 1)
        {
            // Expand single-char previous name cleanly into 3 rolling reels
            ReelColumn first = visible[0];
            first.PoolIndex = 0;
            first.CruiseSpeed = SlotReelPhysics.CruiseSpeeds[0];
            MorphReel(first, SlotReelPhysics.EqualSlotX(0, 3), 1.0, 0.35, false, MorphRole.Normal);
            for (int i = 1; i < 3; i++)
            {
                ReelColumn extra = CreateColumn(ColumnKind.NameChar, PickPoolChar(i, ""), first.X, SlotReelPhysics.NameSlotWidth, i, SlotReelPhysics.CruiseSpeeds[i]);
                extra.Opacity = 0.0;
                _reels.Add(extra);
                MorphReel(extra, SlotReelPhysics.EqualSlotX(i, 3), 1.0, 0.45, false, MorphRole.FissionChild);
            }

            BeginInhaleForReels(GetActiveReels());
        }
        else
        {
            for (int i = 0; i < visible.Count; i++)
            {
                visible[i].PoolIndex = i;
                visible[i].CruiseSpeed = SlotReelPhysics.CruiseSpeeds[Math.Min(i, 3)];
                MorphReel(visible[i], SlotReelPhysics.EqualSlotX(i, 3), 1.0, 0.32, false, MorphRole.Normal);
            }

            BeginInhaleForReels(visible);
        }

        EnsureRenderingLoop();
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
        _celebrationT = -1;
        _pending2CharFusion = null;
        _pending4To3Merge = false;
        _pending2To3Split = false;

        List<ReelColumn> active = GetActiveReels();
        if (active.Count == 0 || active.Count > 4)
        {
            ClearAllReels();
            string[] seed = ["准", "备", "点"];
            for (int i = 0; i < 3; i++)
            {
                double x = SlotReelPhysics.EqualSlotX(i, 3);
                ReelColumn col = CreateColumn(ColumnKind.NameChar, seed[i], x, SlotReelPhysics.NameSlotWidth, i, SlotReelPhysics.CruiseSpeeds[i]);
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
        _celebrationT = -1;

        if (returnToEmptyState)
        {
            foreach (ReelColumn r in _reels)
            {
                r.ImpactOffsetX = 0.0;
                r.ImpactScaleX = 1.0;
                r.ImpactScaleY = 1.0;
                r.ImpactSkewDeg = 0.0;
                MorphReel(r, r.X, 0.0, 0.32, true, MorphRole.MergeDissolve);
            }

            _developerPhase = DeveloperPhase.RollBackEmptyFading;
            _developerPhaseElapsed = 0.0;
            EnsureRenderingLoop();
            return;
        }

        string[] targetChars = SplitTextElements(_developerRollBackTarget);
        int targetCount = Math.Clamp(targetChars.Length, 1, 4);
        var survivors = new List<ReelColumn>(targetCount);

        if (_developerLeftCols is { Length: 3 } && _developerRightCols is { Length: 3 })
        {
            // Keep [开, 发, 者, 陈] (up to targetCount) and dissolve the colon + trailing reels cleanly
            ReelColumn[] candidates = [_developerLeftCols[0], _developerLeftCols[1], _developerLeftCols[2], _developerRightCols[0]];
            for (int i = 0; i < targetCount; i++)
            {
                survivors.Add(candidates[i]);
            }

            foreach (ReelColumn r in _reels)
            {
                r.ImpactOffsetX = 0.0;
                r.ImpactScaleX = 1.0;
                r.ImpactScaleY = 1.0;
                r.ImpactSkewDeg = 0.0;
                if (!survivors.Contains(r))
                {
                    double dissolveTargetX = r == _developerColonCol
                        ? 0.0
                        : SlotReelPhysics.EqualSlotX(targetCount - 1, targetCount);
                    MorphReel(r, dissolveTargetX, 0.0, 0.34, true, MorphRole.MergeDissolve);
                }
            }

            for (int i = 0; i < survivors.Count; i++)
            {
                ReelColumn col = survivors[i];
                col.CustomStripChars = null;
                col.PoolIndex = i;
                col.CruiseSpeed = SlotReelPhysics.CruiseSpeeds[Math.Min(i, 3)];
                col.TargetChar = targetChars[i];
                MorphReel(col, SlotReelPhysics.EqualSlotX(i, targetCount), 1.0, 0.42, false, MorphRole.Normal, toBaseScale: 1.0);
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
        if (targetChars.Length == 0 || targetChars.Length > 4)
        {
            ForceCompleteTo(targetName);
            RevealCompleted?.Invoke(this, EventArgs.Empty);
            return;
        }

        double extraWait = 0.0;
        if (_pending4To3Merge)
        {
            _pending4To3Merge = false;
            if (targetChars.Length != 4)
            {
                Execute4To3Merge();
                extraWait = 0.45;
            }
        }

        if (_pending2To3Split)
        {
            _pending2To3Split = false;
            if (targetChars.Length != 2)
            {
                Execute2To3Split();
                extraWait = 0.45;
            }
        }

        List<ReelColumn> active = GetActiveReels();

        if (targetChars.Length == 4 && active.Count == 3)
        {
            active = Execute3To4Split();
            active[0].StopDelay = 0.0;
            active[0].TargetChar = targetChars[0];
            double postSplitBase = SlotReelPhysics.FissionDuration * 0.78;
            for (int i = 1; i < 4; i++)
            {
                active[i].StopDelay = postSplitBase + (i - 1) * SlotReelPhysics.StopStagger;
                active[i].TargetChar = targetChars[i];
            }
        }
        else if (targetChars.Length == 2 && active.Count >= 3)
        {
            active[0].StopDelay = extraWait;
            active[0].TargetChar = targetChars[0];
            _pending2CharFusion = new PendingTwoCharFusion
            {
                Delay = extraWait + SlotReelPhysics.TwoCharFusionDelay,
                LockedFirst = active[0],
                MergeLeft = active[1],
                MergeRight = active[2],
                TargetSecondChar = targetChars[1]
            };
        }
        else if (targetChars.Length == 1 && active.Count > 1)
        {
            for (int i = 1; i < active.Count; i++)
            {
                MorphReel(active[i], SlotReelPhysics.EqualSlotX(0, 1), 0.0, SlotReelPhysics.FusionDuration * 0.7, true, MorphRole.MergeDissolve);
            }

            MorphReel(active[0], SlotReelPhysics.EqualSlotX(0, 1), 1.0, SlotReelPhysics.FusionDuration * 0.7, false, MorphRole.MergeAbsorb);
            active[0].StopDelay = 0.35;
            active[0].TargetChar = targetChars[0];
        }
        else
        {
            double activeMorphLeft = 0.0;
            foreach (ReelColumn r in active)
            {
                if (r.MorphT < 1.0)
                {
                    activeMorphLeft = Math.Max(activeMorphLeft, (1.0 - r.MorphT) * r.MorphDuration);
                }
            }

            double baseDelay = Math.Max(extraWait, activeMorphLeft * 0.65);
            int count = Math.Min(active.Count, targetChars.Length);
            for (int i = 0; i < count; i++)
            {
                active[i].StopDelay = baseDelay + i * SlotReelPhysics.StopStagger;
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
            _pending4To3Merge = false;
            _pending2To3Split = false;
            _pending2CharFusion = null;
            _celebrationT = -1;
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
        int count = Math.Clamp(chars.Length, 1, 4);
        double[] offsets = [0.22, -0.31, 0.36, -0.18];

        for (int i = 0; i < count; i++)
        {
            double x = SlotReelPhysics.EqualSlotX(i, count);
            ReelColumn r = CreateColumn(ColumnKind.NameChar, chars[i], x, SlotReelPhysics.NameSlotWidth, i, SlotReelPhysics.CruiseSpeeds[i]);
            r.Pos = offsets[i % offsets.Length];
            r.DrumPresence = 1.0;
            r.DrumTarget = 1.0;
            _reels.Add(r);
        }

        RenderAllReels(1.0);
    }

    // =========================================================================
    // Installer Progress Mode: 0% (2 slots) -> 10.0%..99.9% (5 slots) -> 100% (4 slots)
    // =========================================================================

    public void StartInstallProgress()
    {
        StopRenderingLoop();
        _mode = PresenterMode.InstallProgress;
        _progressPhase = ProgressPhase.Warmup;
        _progressElapsed = 0.0;
        _realInstallProgress = 0.0;
        _realInstallFinished = false;
        _displayedProgressPct = 0.0;
        _celebrationT = -1;
        _stageTransform.ScaleX = 1.0;
        _stageTransform.ScaleY = 1.0;

        ClearAllReels();

        double[] xs2 = SlotReelPhysics.ComputeCenteredSlotPositions([SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
        ReelColumn d0 = CreateColumn(ColumnKind.Digit, "0", xs2[0], SlotReelPhysics.ProgressDigitWidth, 0, 11.2);
        ReelColumn pct = CreateColumn(ColumnKind.Percent, "%", xs2[1], SlotReelPhysics.ProgressPercentWidth, 0, 0);
        d0.Pos = 0.0;
        d0.DrumPresence = 0.0;
        d0.DrumTarget = 0.0;
        _reels.Add(d0);
        _reels.Add(pct);

        RenderAllReels(1.0);
        EnsureRenderingLoop();
    }

    public void SetRealInstallProgress(double fraction01)
    {
        _realInstallProgress = SlotReelPhysics.Clamp01(fraction01);
    }

    public void NotifyRealInstallCompleted()
    {
        _realInstallProgress = 1.0;
        _realInstallFinished = true;
    }

    public void StopProgressLoop()
    {
        StopRenderingLoop();
        _progressPhase = ProgressPhase.Idle;
    }

    /// <summary>
    /// Deterministic snapshot for installer --capture-ui screenshots.
    /// </summary>
    public void SetPreviewProgressFrame(double percentage, bool spinning)
    {
        StopRenderingLoop();
        _mode = PresenterMode.InstallProgress;
        _progressPhase = spinning ? ProgressPhase.Cruise5 : ProgressPhase.Done;
        _celebrationT = -1;
        _stageTransform.ScaleX = 1.0;
        _stageTransform.ScaleY = 1.0;
        ClearAllReels();

        if (percentage < 10.0)
        {
            double[] xs2 = SlotReelPhysics.ComputeCenteredSlotPositions([SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
            ReelColumn d0 = CreateColumn(ColumnKind.Digit, "0", xs2[0], SlotReelPhysics.ProgressDigitWidth, 0, 10.0);
            d0.Pos = Math.Max(0.0, percentage);
            d0.DrumPresence = spinning ? 1.0 : 0.0;
            ReelColumn pct = CreateColumn(ColumnKind.Percent, "%", xs2[1], SlotReelPhysics.ProgressPercentWidth, 0, 0);
            _reels.Add(d0);
            _reels.Add(pct);
        }
        else if (percentage >= 99.95)
        {
            double[] xs4 = SlotReelPhysics.ComputeCenteredSlotPositions(
                [SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
            ReelColumn d1 = CreateColumn(ColumnKind.Digit, "1", xs4[0], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            ReelColumn d2 = CreateColumn(ColumnKind.Digit, "0", xs4[1], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            ReelColumn d3 = CreateColumn(ColumnKind.Digit, "0", xs4[2], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            ReelColumn pct = CreateColumn(ColumnKind.Percent, "%", xs4[3], SlotReelPhysics.ProgressPercentWidth, 0, 0);
            d1.Pos = 1.0;
            d2.Pos = 0.0;
            d3.Pos = 0.0;
            _reels.Add(d1);
            _reels.Add(d2);
            _reels.Add(d3);
            _reels.Add(pct);
        }
        else
        {
            double[] xs5 = SlotReelPhysics.ComputeCenteredSlotPositions(
                [SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDotWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
            int tens = (int)Math.Floor(percentage / 10.0);
            double ones = percentage % 10.0;
            double tenths = (percentage * 10.0) % 10.0;

            ReelColumn rTens = CreateColumn(ColumnKind.Digit, tens.ToString(), xs5[0], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            rTens.Pos = tens + (spinning ? -0.04 : 0.0);
            rTens.DrumPresence = spinning ? 0.45 : 0.0;

            ReelColumn rOnes = CreateColumn(ColumnKind.Digit, ((int)ones).ToString(), xs5[1], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            rOnes.Pos = Math.Floor(ones) + (spinning ? 0.16 : 0.0);
            rOnes.DrumPresence = spinning ? 1.0 : 0.0;

            ReelColumn rDot = CreateColumn(ColumnKind.Dot, ".", xs5[2], SlotReelPhysics.ProgressDotWidth, 0, 0);

            ReelColumn rTenths = CreateColumn(ColumnKind.Digit, ((int)tenths).ToString(), xs5[3], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            rTenths.Pos = Math.Floor(tenths) + (spinning ? -0.24 : 0.0);
            rTenths.DrumPresence = spinning ? 1.0 : 0.0;

            ReelColumn rPct = CreateColumn(ColumnKind.Percent, "%", xs5[4], SlotReelPhysics.ProgressPercentWidth, 0, 0);

            _reels.Add(rTens);
            _reels.Add(rOnes);
            _reels.Add(rDot);
            _reels.Add(rTenths);
            _reels.Add(rPct);
        }

        RenderAllReels(1.0);
    }

    // =========================================================================
    // Frame Loop
    // =========================================================================

    private void EnsureRenderingLoop()
    {
        if (_isRenderingSubscribed)
        {
            return;
        }

        _clock.Restart();
        _lastTimestampSeconds = 0.0;
        CompositionTarget.Rendering += OnCompositionTargetRendering;
        _isRenderingSubscribed = true;
    }

    private void StopRenderingLoop()
    {
        if (!_isRenderingSubscribed)
        {
            return;
        }

        CompositionTarget.Rendering -= OnCompositionTargetRendering;
        _isRenderingSubscribed = false;
        _clock.Stop();
    }

    private void OnCompositionTargetRendering(object? sender, object e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Min(0.05, Math.Max(0.0001, now - _lastTimestampSeconds));
        _lastTimestampSeconds = now;

        if (_mode == PresenterMode.NameDraw)
        {
            StepNameDraw(dt);
        }
        else
        {
            StepInstallProgress(dt);
        }
    }

    private void StepNameDraw(double dt)
    {
        if (_isRolling)
        {
            _rollingElapsed += dt;
            if (_pending4To3Merge && _rollingElapsed >= SlotReelPhysics.MergeDelay4To3)
            {
                _pending4To3Merge = false;
                Execute4To3Merge();
            }

            if (_pending2To3Split && _rollingElapsed >= SlotReelPhysics.SplitDelay2To3)
            {
                _pending2To3Split = false;
                Execute2To3Split();
            }
        }

        if (_pending2CharFusion is not null)
        {
            _pending2CharFusion.Delay -= dt;
            if (_pending2CharFusion.Delay <= 0.0)
            {
                PendingTwoCharFusion fusion = _pending2CharFusion;
                _pending2CharFusion = null;
                double dur = SlotReelPhysics.TwoCharFusionDuration;
                MorphReel(fusion.LockedFirst, SlotReelPhysics.EqualSlotX(0, 2), 1.0, dur, false, MorphRole.Normal);
                MorphReel(fusion.MergeLeft, SlotReelPhysics.EqualSlotX(1, 2), 1.0, dur, false, MorphRole.MergeAbsorb);
                MorphReel(fusion.MergeRight, SlotReelPhysics.EqualSlotX(1, 2), 0.0, dur, true, MorphRole.MergeDissolve);
                fusion.MergeRight.CruiseSpeed = fusion.MergeLeft.CruiseSpeed * 0.94;
                fusion.MergeLeft.TargetChar = fusion.TargetSecondChar;
                fusion.MergeLeft.StopDelay = dur * 0.78;
            }
        }

        bool allDone = _isRevealing && _pending2CharFusion is null;

        for (int i = _reels.Count - 1; i >= 0; i--)
        {
            ReelColumn r = _reels[i];
            if (!StepMorph(r, dt))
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

            if (r.State == ReelMotionState.Starting)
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
                        r.State = ReelMotionState.Cruising;
                        r.Vel = r.CruiseSpeed;
                    }
                }
            }
            else if (r.State == ReelMotionState.Cruising)
            {
                r.Pos += r.CruiseSpeed * dt;
                r.Vel = r.CruiseSpeed;
                PruneStrip(r);
            }
            else if (r.State == ReelMotionState.Decelerating)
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
                    r.State = ReelMotionState.Locked;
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

            if (!r.RemoveWhenMorphed && r.State != ReelMotionState.Locked)
            {
                allDone = false;
            }
        }

        if (_isRevealing && allDone && _reels.All(r => r.MorphT >= 1.0 || r.RemoveWhenMorphed))
        {
            _isRevealing = false;
            if (_developerPhase == DeveloperPhase.RevealingDeveloper)
            {
                List<ReelColumn> revealed = GetActiveReels();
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

        double groupScale = 1.0;
        if (_celebrationT >= 0.0)
        {
            _celebrationT += dt;
            if (_celebrationT >= SlotReelPhysics.GroupBounceDuration)
            {
                _celebrationT = -1.0;
            }
            else
            {
                groupScale = SlotReelPhysics.EvaluateGroupBounceScale(_celebrationT);
            }
        }

        RenderAllReels(groupScale);

        // Stop 60fps loop when completely settled
        bool developerActive = _developerPhase != DeveloperPhase.None && _developerPhase != DeveloperPhase.Showing;
        bool anyActiveVisual = _isRolling || _isRevealing || developerActive || _celebrationT >= 0.0
            || _reels.Any(r => r.MorphT < 1.0 || r.LockAccentT >= 0.0 || r.DrumPresence > 0.01);
        if (!anyActiveVisual)
        {
            StopRenderingLoop();
        }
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
                        ReelColumn col = _developerLeftCols[i];
                        col.ImpactOffsetX = 0.0;
                        col.ImpactScaleX = 1.0;
                        col.ImpactScaleY = 1.0;
                        MorphReel(
                            col,
                            preXs[i],
                            1.0,
                            SlotReelPhysics.DeveloperShiftLeftDuration,
                            false,
                            MorphRole.Normal,
                            toBaseScale: compact);
                    }

                    string[] rightChars = ["陈", "消", "元"];
                    _developerRightCols = new ReelColumn[3];
                    for (int i = 0; i < 3; i++)
                    {
                        double startX = preXs[3 + i] + SlotReelPhysics.DeveloperSlideStartOffset;
                        ReelColumn rCol = CreateColumn(
                            ColumnKind.NameChar,
                            rightChars[i],
                            startX,
                            SlotReelPhysics.DeveloperCharSlotWidth,
                            i,
                            SlotReelPhysics.CruiseSpeeds[i]);
                        rCol.BaseScale = compact;
                        rCol.FromBaseScale = compact;
                        rCol.ToBaseScale = compact;
                        rCol.Opacity = 0.0;
                        rCol.FromOpacity = 0.0;
                        rCol.ToOpacity = 0.0;
                        rCol.DrumPresence = 0.0;
                        rCol.DrumTarget = 0.0;
                        rCol.State = ReelMotionState.Locked;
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
                        ReelColumn rCol = _developerRightCols[i];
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
                        ReelColumn rCol = _developerRightCols[i];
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

                    // Impact highlight pop on the colliding pair ("者" and "陈")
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

                // Struck group ("开发者"): knocked hard left from contact point "者" outward to "开"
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

                // Incoming group ("陈消元"): C1-continuous leftward momentum slam & rear-end pileup, then elastic bounce-off right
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
                        ReelColumn lCol = _developerLeftCols[i];
                        lCol.ImpactOffsetX = 0.0;
                        lCol.ImpactScaleX = 1.0;
                        lCol.ImpactScaleY = 1.0;
                        lCol.ImpactSkewDeg = 0.0;
                        MorphReel(lCol, finalXs[i], 1.0, SlotReelPhysics.DeveloperSeparateDuration, false, MorphRole.Normal, toBaseScale: compact);

                        ReelColumn rCol = _developerRightCols[i];
                        rCol.ImpactOffsetX = 0.0;
                        rCol.ImpactScaleX = 1.0;
                        rCol.ImpactScaleY = 1.0;
                        rCol.ImpactSkewDeg = 0.0;
                        MorphReel(rCol, finalXs[4 + i], 1.0, SlotReelPhysics.DeveloperSeparateDuration, false, MorphRole.Normal, toBaseScale: compact);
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

                    ReelColumn colon = CreateColumn(
                        ColumnKind.NameChar,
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
                    colon.State = ReelMotionState.Cruising;
                    colon.DrumPresence = 1.0;
                    colon.DrumTarget = 1.0;
                    MorphReel(colon, finalXs[3], 1.0, 0.16, false, MorphRole.FissionChild, toBaseScale: compact);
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
                    && _developerColonCol.State == ReelMotionState.Locked
                    && _reels.All(r => r.MorphT >= 1.0 || r.RemoveWhenMorphed))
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
                List<ReelColumn> active = GetActiveReels();

                if (!_developerRollBackStopTriggered && _developerRollBackElapsed >= SlotReelPhysics.DeveloperRollBackSpinDuration)
                {
                    _developerRollBackStopTriggered = true;
                    for (int i = 0; i < active.Count; i++)
                    {
                        active[i].StopDelay = i * 0.14;
                    }
                }

                if (_developerRollBackStopTriggered
                    && active.All(r => r.State == ReelMotionState.Locked && r.MorphT >= 1.0)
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

    private void StepInstallProgress(double dt)
    {
        _progressElapsed += dt;

        if (_progressPhase == ProgressPhase.Warmup)
        {
            ReelColumn r0 = _reels[0];
            if (_progressElapsed >= 0.20 && r0.State == ReelMotionState.Idle)
            {
                r0.State = ReelMotionState.Starting;
                r0.StartElapsed = 0.0;
                r0.StartOriginPos = 0.0;
                r0.DrumTarget = 1.0;
            }

            if (r0.State == ReelMotionState.Starting)
            {
                r0.StartElapsed += dt;
                double u = Math.Min(1.0, r0.StartElapsed / SlotReelPhysics.StartDuration);
                (double delta, double vel) = SlotReelPhysics.EvaluateInhale(u, 11.2);
                r0.Pos = r0.StartOriginPos + delta;
                r0.Vel = Math.Max(0.0, vel);
                if (u >= 1.0)
                {
                    r0.State = ReelMotionState.Drive;
                    r0.Vel = 10.6;
                }
            }
            else if (r0.State == ReelMotionState.Drive)
            {
                r0.Vel = 10.6;
                r0.Pos += r0.Vel * dt;
            }

            _displayedProgressPct = Math.Clamp(r0.Pos, 0.0, 9.6);
            ProgressChanged?.Invoke(this, _displayedProgressPct);

            if (_progressElapsed >= 1.12 && r0.Pos >= 8.6)
            {
                Execute2To5ProgressFission();
            }
        }
        else if (_progressPhase is ProgressPhase.Fission2To5 or ProgressPhase.Cruise5)
        {
            // Choreographed ~2.8s smooth glide capped by real install completion before 100%
            double timeU = SlotReelPhysics.Clamp01((_progressElapsed - 1.12) / 2.80);
            double easedTimePct = 10.0 + SlotReelPhysics.CubicBezier(timeU, 0.25, 0.1, 0.25, 1.0) * 88.6;
            double realCapPct = _realInstallFinished ? 98.6 : Math.Max(14.0, Math.Min(96.0, 10.0 + _realInstallProgress * 88.0));
            double pct = Math.Min(easedTimePct, realCapPct);
            _displayedProgressPct = Math.Max(_displayedProgressPct, pct);
            ProgressChanged?.Invoke(this, _displayedProgressPct);

            ReelColumn tens = _reels[0];
            ReelColumn ones = _reels[1];
            ReelColumn tenths = _reels[3];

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
            foreach (ReelColumn r in _reels)
            {
                if (r.Kind != ColumnKind.Digit)
                {
                    continue;
                }

                if (r.State == ReelMotionState.Cruising)
                {
                    r.Pos += r.Vel * dt;
                    r.StopDelay -= dt;
                    if (r.StopDelay <= 0.0)
                    {
                        BeginDigitReelDeceleration(r, r.TargetDigit);
                    }

                    allSettled = false;
                }
                else if (r.State == ReelMotionState.Decelerating)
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
                        r.State = ReelMotionState.Locked;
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
            ProgressChanged?.Invoke(this, 100.0);

            if (allSettled)
            {
                _progressPhase = ProgressPhase.Done;
                _celebrationT = 0.0;
                InstallProgressCompleted?.Invoke(this, EventArgs.Empty);
            }
        }

        for (int i = _reels.Count - 1; i >= 0; i--)
        {
            ReelColumn r = _reels[i];
            r.DrumPresence += (r.DrumTarget - r.DrumPresence) * Math.Min(1.0, dt * 11.0);
            if (!StepMorph(r, dt))
            {
                RemoveReelAt(i);
            }
        }

        double groupScale = 1.0;
        if (_celebrationT >= 0.0)
        {
            _celebrationT += dt;
            if (_celebrationT >= SlotReelPhysics.GroupBounceDuration)
            {
                _celebrationT = -1.0;
            }
            else
            {
                groupScale = SlotReelPhysics.EvaluateGroupBounceScale(_celebrationT);
            }
        }

        RenderAllReels(groupScale);

        if (_progressPhase == ProgressPhase.Done && _celebrationT < 0.0 && _reels.All(r => r.MorphT >= 1.0 && r.DrumPresence <= 0.01))
        {
            StopRenderingLoop();
        }
    }

    private void Execute2To5ProgressFission()
    {
        _progressPhase = ProgressPhase.Fission2To5;
        double[] xs5 = SlotReelPhysics.ComputeCenteredSlotPositions(
            [SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDotWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);

        ReelColumn parent = _reels[0];
        ReelColumn pctReel = _reels[1];
        double originX = parent.X;

        parent.Pos = 0.65;
        parent.Vel = 2.2;
        parent.State = ReelMotionState.Drive;
        parent.DrumTarget = 1.0;
        MorphReel(parent, xs5[0], 1.0, SlotReelPhysics.InstallerFissionDuration, false, MorphRole.FissionParent);

        ReelColumn ones = CreateColumn(ColumnKind.Digit, "0", originX, SlotReelPhysics.ProgressDigitWidth, 0, 5.4);
        ones.Pos = 9.2;
        ones.Vel = 5.4;
        ones.State = ReelMotionState.Drive;
        ones.DrumTarget = 1.0;
        ones.DrumPresence = 0.8;
        MorphReel(ones, xs5[1], 1.0, SlotReelPhysics.InstallerFissionDuration, false, MorphRole.FissionChild);

        ReelColumn dot = CreateColumn(ColumnKind.Dot, ".", originX + 10.0, SlotReelPhysics.ProgressDotWidth, 0, 0);
        MorphReel(dot, xs5[2], 1.0, SlotReelPhysics.InstallerFissionDuration, false, MorphRole.FissionChild);

        ReelColumn tenths = CreateColumn(ColumnKind.Digit, "0", originX + 16.0, SlotReelPhysics.ProgressDigitWidth, 0, 16.5);
        tenths.Pos = 0.0;
        tenths.Vel = 16.5;
        tenths.State = ReelMotionState.Drive;
        tenths.DrumTarget = 1.0;
        tenths.DrumPresence = 0.9;
        MorphReel(tenths, xs5[3], 1.0, SlotReelPhysics.InstallerFissionDuration, false, MorphRole.FissionChild);

        MorphReel(pctReel, xs5[4], 1.0, SlotReelPhysics.InstallerFissionDuration, false, MorphRole.Normal);

        _reels.Clear();
        _reels.Add(parent);
        _reels.Add(ones);
        _reels.Add(dot);
        _reels.Add(tenths);
        _reels.Add(pctReel);
    }

    private void Execute5To4ProgressFusion()
    {
        _progressPhase = ProgressPhase.Fuse5To4;
        double[] xs4 = SlotReelPhysics.ComputeCenteredSlotPositions(
            [SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);

        ReelColumn rTens = _reels[0];
        ReelColumn rOnes = _reels[1];
        ReelColumn rDot = _reels[2];
        ReelColumn rTenths = _reels[3];
        ReelColumn rPct = _reels[4];

        rTens.Vel = 11.5;
        rTens.State = ReelMotionState.Cruising;
        rTens.DrumTarget = 1.0;
        rTens.StopDelay = 0.22;
        rTens.TargetDigit = 1;
        MorphReel(rTens, xs4[0], 1.0, SlotReelPhysics.InstallerFusionDuration, false, MorphRole.Normal);

        rOnes.Vel = 12.8;
        rOnes.State = ReelMotionState.Cruising;
        rOnes.DrumTarget = 1.0;
        rOnes.StopDelay = 0.22 + SlotReelPhysics.InstallerStopStagger;
        rOnes.TargetDigit = 0;
        MorphReel(rOnes, xs4[1], 1.0, SlotReelPhysics.InstallerFusionDuration, false, MorphRole.Normal);

        MorphReel(rDot, xs4[2], 0.0, SlotReelPhysics.InstallerFusionDuration, true, MorphRole.MergeDissolve);

        rTenths.Vel = 14.0;
        rTenths.State = ReelMotionState.Cruising;
        rTenths.DrumTarget = 1.0;
        rTenths.StopDelay = 0.22 + SlotReelPhysics.InstallerStopStagger * 2.0;
        rTenths.TargetDigit = 0;
        MorphReel(rTenths, xs4[2], 1.0, SlotReelPhysics.InstallerFusionDuration, false, MorphRole.MergeAbsorb);

        MorphReel(rPct, xs4[3], 1.0, SlotReelPhysics.InstallerFusionDuration, false, MorphRole.Normal);
    }

    // =========================================================================
    // Name Draw Transitions
    // =========================================================================

    private void BeginInhaleForReels(List<ReelColumn> visible)
    {
        for (int i = 0; i < visible.Count; i++)
        {
            ReelColumn r = visible[i];
            r.State = ReelMotionState.Starting;
            r.StartDelay = i * SlotReelPhysics.StartStagger;
            r.StartElapsed = 0.0;
            r.StartOriginPos = r.Pos;
            r.Vel = 0.0;
            r.DrumTarget = 1.0;
            r.LockAccentT = -1.0;
            r.StopDelay = -1.0;
        }
    }

    private void Execute4To3Merge()
    {
        List<ReelColumn> active = GetActiveReels();
        if (active.Count != 4)
        {
            return;
        }

        MorphReel(active[0], SlotReelPhysics.EqualSlotX(0, 3), 1.0, SlotReelPhysics.FusionDuration, false, MorphRole.Normal);
        MorphReel(active[1], SlotReelPhysics.EqualSlotX(1, 3), 1.0, SlotReelPhysics.FusionDuration, false, MorphRole.MergeAbsorb);
        MorphReel(active[2], SlotReelPhysics.EqualSlotX(1, 3), 0.0, SlotReelPhysics.FusionDuration, true, MorphRole.MergeDissolve);
        MorphReel(active[3], SlotReelPhysics.EqualSlotX(2, 3), 1.0, SlotReelPhysics.FusionDuration, false, MorphRole.Normal);

        active[0].PoolIndex = 0;
        active[0].CruiseSpeed = SlotReelPhysics.CruiseSpeeds[0];
        active[1].PoolIndex = 1;
        active[1].CruiseSpeed = SlotReelPhysics.CruiseSpeeds[1];
        active[2].CruiseSpeed = SlotReelPhysics.CruiseSpeeds[1] * 0.94;
        active[3].PoolIndex = 2;
        active[3].CruiseSpeed = SlotReelPhysics.CruiseSpeeds[2];
    }

    private void Execute2To3Split()
    {
        List<ReelColumn> active = GetActiveReels();
        if (active.Count != 2)
        {
            return;
        }

        ReelColumn parent = active[1];
        ReelColumn twin = CreateColumn(ColumnKind.NameChar, PickPoolChar(2, ""), parent.X, SlotReelPhysics.NameSlotWidth, 2, SlotReelPhysics.CruiseSpeeds[2]);
        twin.Opacity = 0.0;
        twin.Pos = parent.Pos + 0.35;
        twin.Vel = SlotReelPhysics.CruiseSpeeds[2];
        twin.State = ReelMotionState.Cruising;
        twin.DrumPresence = 1.0;
        twin.DrumTarget = 1.0;
        _reels.Add(twin);

        MorphReel(active[0], SlotReelPhysics.EqualSlotX(0, 3), 1.0, SlotReelPhysics.FissionDuration, false, MorphRole.Normal);
        MorphReel(parent, SlotReelPhysics.EqualSlotX(1, 3), 1.0, SlotReelPhysics.FissionDuration, false, MorphRole.FissionParent);
        MorphReel(twin, SlotReelPhysics.EqualSlotX(2, 3), 1.0, SlotReelPhysics.FissionDuration, false, MorphRole.FissionChild);

        active[0].PoolIndex = 0;
        active[0].CruiseSpeed = SlotReelPhysics.CruiseSpeeds[0];
        parent.PoolIndex = 1;
        parent.CruiseSpeed = SlotReelPhysics.CruiseSpeeds[1];
    }

    private List<ReelColumn> Execute3To4Split()
    {
        List<ReelColumn> active = GetActiveReels();
        if (active.Count != 3)
        {
            return active;
        }

        ReelColumn centerParent = active[1];
        ReelColumn twin = CreateColumn(ColumnKind.NameChar, PickPoolChar(2, ""), centerParent.X, SlotReelPhysics.NameSlotWidth, 2, SlotReelPhysics.CruiseSpeeds[2]);
        twin.Opacity = 0.0;
        twin.Pos = centerParent.Pos + 0.35;
        twin.Vel = SlotReelPhysics.CruiseSpeeds[2];
        twin.State = ReelMotionState.Cruising;
        twin.DrumPresence = 1.0;
        twin.DrumTarget = 1.0;

        int parentIdx = _reels.IndexOf(centerParent);
        _reels.Insert(parentIdx + 1, twin);

        List<ReelColumn> nextActive = [active[0], centerParent, twin, active[2]];
        MorphReel(nextActive[0], SlotReelPhysics.EqualSlotX(0, 4), 1.0, SlotReelPhysics.FissionDuration, false, MorphRole.Normal);
        MorphReel(nextActive[1], SlotReelPhysics.EqualSlotX(1, 4), 1.0, SlotReelPhysics.FissionDuration, false, MorphRole.FissionParent);
        MorphReel(nextActive[2], SlotReelPhysics.EqualSlotX(2, 4), 1.0, SlotReelPhysics.FissionDuration, false, MorphRole.FissionChild);
        MorphReel(nextActive[3], SlotReelPhysics.EqualSlotX(3, 4), 1.0, SlotReelPhysics.FissionDuration, false, MorphRole.Normal);

        for (int i = 0; i < 4; i++)
        {
            nextActive[i].PoolIndex = i;
            nextActive[i].CruiseSpeed = SlotReelPhysics.CruiseSpeeds[i];
        }

        return nextActive;
    }

    private void BeginNameReelDeceleration(ReelColumn r)
    {
        double v0 = r.Vel > 1.5
            ? Math.Max(4.5, r.Vel)
            : Math.Max(4.5, r.CruiseSpeed * 0.65);
        int targetIdx = SlotReelPhysics.ChooseNameStopTargetCell(r.Pos, v0);
        r.Strip[targetIdx] = r.TargetChar;
        r.Strip[targetIdx - 1] = PickCharForColumn(r, r.TargetChar);
        r.Strip[targetIdx + 1] = PickCharForColumn(r, r.TargetChar);

        (double a, double b, _) = SlotReelPhysics.ComputeSpringCoefficients(r.Pos, v0, targetIdx);
        r.State = ReelMotionState.Decelerating;
        r.SpringT = 0.0;
        r.SpringTarget = targetIdx;
        r.SpringA = a;
        r.SpringB = b;
        r.HasFlashed = false;
    }

    private static void BeginDigitReelDeceleration(ReelColumn r, int finalDigit)
    {
        double v0 = Math.Max(5.0, r.Vel);
        int targetCell = SlotReelPhysics.ChooseDigitStopTargetCell(r.Pos, v0, finalDigit);
        (double a, double b, _) = SlotReelPhysics.ComputeSpringCoefficients(r.Pos, v0, targetCell);
        r.State = ReelMotionState.Decelerating;
        r.SpringT = 0.0;
        r.SpringTarget = targetCell;
        r.SpringA = a;
        r.SpringB = b;
        r.HasFlashed = false;
    }

    // =========================================================================
    // Morph & Visual Rendering
    // =========================================================================

    private static void MorphReel(
        ReelColumn r,
        double toX,
        double toOpacity,
        double duration,
        bool removeWhenDone,
        MorphRole role,
        double? toBaseScale = null)
    {
        r.FromX = r.X;
        r.ToX = toX;
        r.FromOpacity = r.Opacity;
        r.ToOpacity = toOpacity;
        r.FromBaseScale = r.BaseScale;
        r.ToBaseScale = toBaseScale ?? r.BaseScale;
        r.MorphT = 0.0;
        r.MorphDuration = Math.Max(0.05, duration);
        r.RemoveWhenMorphed = removeWhenDone;
        r.MorphRole = role;
    }

    private static bool StepMorph(ReelColumn r, double dt)
    {
        if (r.MorphT >= 1.0)
        {
            return true;
        }

        r.MorphT = Math.Min(1.0, r.MorphT + dt / r.MorphDuration);
        double p = r.MorphT;

        switch (r.MorphRole)
        {
            case MorphRole.MergeDissolve:
            {
                double k = SlotReelPhysics.MagneticMergeEase(p);
                r.X = r.FromX + (r.ToX - r.FromX) * k;
                r.BaseScale = r.FromBaseScale + (r.ToBaseScale - r.FromBaseScale) * k;
                double blend = SlotReelPhysics.Smoothstep(0.38, 0.92, p);
                r.Opacity = r.FromOpacity * (1.0 - blend);
                r.ScaleX = 1.0 - 0.18 * blend;
                r.ScaleY = 1.0 - 0.04 * blend;
                break;
            }
            case MorphRole.MergeAbsorb:
            {
                double k = SlotReelPhysics.MagneticMergeEase(p);
                r.X = r.FromX + (r.ToX - r.FromX) * k;
                r.BaseScale = r.FromBaseScale + (r.ToBaseScale - r.FromBaseScale) * k;
                double blend = SlotReelPhysics.Smoothstep(0.38, 0.92, p);
                r.Opacity = 1.0 - 0.22 * Math.Sin(Math.PI * blend);
                double swellP = SlotReelPhysics.Clamp01((p - 0.68) / 0.32);
                double swell = Math.Sin(Math.PI * swellP) * Math.Exp(-1.5 * swellP) * 0.095;
                r.ScaleX = 1.0 + swell;
                r.ScaleY = 1.0 + swell;
                break;
            }
            case MorphRole.FissionParent:
            {
                double k = SlotReelPhysics.FissionEase(p);
                r.X = r.FromX + (r.ToX - r.FromX) * k;
                r.BaseScale = r.FromBaseScale + (r.ToBaseScale - r.FromBaseScale) * k;
                double swellP = SlotReelPhysics.Clamp01(p / 0.28);
                double swell = Math.Sin(Math.PI * swellP) * 0.075;
                double blend = SlotReelPhysics.Smoothstep(0.06, 0.56, p);
                r.Opacity = 1.0 - 0.20 * Math.Sin(Math.PI * blend);
                r.ScaleX = 1.0 + swell;
                r.ScaleY = 1.0 + swell;
                break;
            }
            case MorphRole.FissionChild:
            {
                double k = SlotReelPhysics.FissionEase(p);
                r.X = r.FromX + (r.ToX - r.FromX) * k;
                r.BaseScale = r.FromBaseScale + (r.ToBaseScale - r.FromBaseScale) * k;
                double blend = SlotReelPhysics.Smoothstep(0.06, 0.58, p);
                r.Opacity = blend;
                r.ScaleX = 0.82 + 0.18 * blend;
                r.ScaleY = 0.96 + 0.04 * blend;
                break;
            }
            default:
            {
                double k = SlotReelPhysics.MagneticMergeEase(p);
                r.X = r.FromX + (r.ToX - r.FromX) * k;
                r.BaseScale = r.FromBaseScale + (r.ToBaseScale - r.FromBaseScale) * k;
                r.Opacity = r.FromOpacity + (r.ToOpacity - r.FromOpacity) * k;
                r.ScaleX = 1.0;
                r.ScaleY = 1.0;
                break;
            }
        }

        if (r.MorphT >= 1.0)
        {
            r.X = r.ToX;
            r.BaseScale = r.ToBaseScale;
            r.ScaleX = 1.0;
            r.ScaleY = 1.0;
            r.Opacity = r.ToOpacity;
            r.MorphRole = MorphRole.Normal;
            if (r.RemoveWhenMorphed)
            {
                return false;
            }
        }

        return true;
    }

    private void RenderAllReels(double groupScale)
    {
        double w = ActualWidth > 1.0 ? ActualWidth : (_mode == PresenterMode.InstallProgress ? 620.0 : 340.0);
        double h = ActualHeight > 1.0 ? ActualHeight : (_mode == PresenterMode.InstallProgress ? 230.0 : 96.0);
        double centerX = w / 2.0;
        double halfH = h / 2.0;

        bool isDark = _useSurfaceOverride ? _darkSurfaceOverride : ActualTheme == ElementTheme.Dark;
        Color primaryColor = isDark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 18, 24, 34);
        Color mutedColor = isDark ? Color.FromArgb(180, 255, 255, 255) : Color.FromArgb(150, 18, 24, 34);
        Color accentColor = isDark ? Color.FromArgb(255, 96, 205, 255) : Color.FromArgb(255, 0, 103, 192);
        Color shadowColor = isDark ? Color.FromArgb(135, 0, 0, 0) : Color.FromArgb(46, 15, 35, 72);

        foreach (ReelColumn r in _reels)
        {
            if (Math.Abs(r.Root.Height - h) > 0.1)
            {
                r.Root.Height = h;
            }

            double targetLeft = centerX - r.Width / 2.0;
            if (Math.Abs(Canvas.GetLeft(r.Root) - targetLeft) > 0.1)
            {
                Canvas.SetLeft(r.Root, targetLeft);
            }

            r.Transform.TranslateX = (r.X + r.ImpactOffsetX) * groupScale;
            r.Transform.ScaleX = r.BaseScale * r.ScaleX * r.ImpactScaleX * groupScale;
            r.Transform.ScaleY = r.BaseScale * r.ScaleY * r.ImpactScaleY * groupScale;
            r.Transform.SkewX = r.ImpactSkewDeg;
            double rootOpacity = SlotReelPhysics.Clamp01(r.Opacity);
            if (Math.Abs(r.Root.Opacity - rootOpacity) > 0.001)
            {
                r.Root.Opacity = rootOpacity;
            }

            if (r.Kind is ColumnKind.Dot or ColumnKind.Percent)
            {
                Color staticColor = r.Kind == ColumnKind.Dot ? accentColor : mutedColor;
                for (int j = 0; j < r.Glyphs.Length; j++)
                {
                    GlyphVisual gv = r.Glyphs[j];
                    if (j == 2)
                    {
                        if (gv.MainText.Text != r.FixedGlyph)
                        {
                            gv.MainText.Text = r.FixedGlyph;
                            gv.ShadowText.Text = r.FixedGlyph;
                        }

                        if (gv.MainBrush.Color != staticColor)
                        {
                            gv.MainBrush.Color = staticColor;
                        }

                        if (gv.ShadowBrush.Color != shadowColor)
                        {
                            gv.ShadowBrush.Color = shadowColor;
                        }

                        gv.Container.Opacity = 1.0;
                        gv.Transform.TranslateY = r.Kind == ColumnKind.Percent ? 18.0 : 8.0;
                        gv.Transform.ScaleY = 1.0;
                    }
                    else if (gv.Container.Opacity != 0.0)
                    {
                        gv.Container.Opacity = 0.0;
                    }
                }

                continue;
            }

            int baseIdx = (int)Math.Round(r.Pos);
            double accentMix = SlotReelPhysics.EvaluateAccentFlash(r.LockAccentT);

            for (int j = 0; j < r.Glyphs.Length; j++)
            {
                int idx = baseIdx + (j - 2);
                GlyphVisual gv = r.Glyphs[j];

                // Both modes scroll downward as Pos increases (new glyphs enter from top)
                double offsetY = (r.Pos - idx) * _cellHeight;
                string glyphText = r.Kind == ColumnKind.Digit
                    ? (((idx % 10) + 10) % 10).ToString()
                    : GetStripChar(r, idx);

                if (gv.MainText.Text != glyphText)
                {
                    gv.MainText.Text = glyphText;
                    gv.ShadowText.Text = glyphText;
                }

                double normDist = Math.Abs(offsetY) / _cellHeight;
                double gOpacity = 1.0;
                if (idx != baseIdx)
                {
                    double falloff = _mode == PresenterMode.InstallProgress ? 0.56 : 0.42;
                    gOpacity = Math.Max(0.0, 1.0 - normDist * falloff) * r.DrumPresence;
                }

                if (_enableNakedEdgeFade)
                {
                    gOpacity *= SlotReelPhysics.ComputeVerticalEdgeFade(offsetY, halfH);
                }

                double scaleY = Math.Max(
                    _mode == PresenterMode.InstallProgress ? 0.68 : 0.84,
                    1.0 - normDist * (_mode == PresenterMode.InstallProgress ? 0.14 : 0.08) * r.DrumPresence);

                gv.Transform.TranslateY = offsetY;
                gv.Transform.ScaleY = scaleY;
                gv.Container.Opacity = SlotReelPhysics.Clamp01(gOpacity);

                Color targetMain = (idx == baseIdx && accentMix > 0.01)
                    ? LerpColor(primaryColor, accentColor, accentMix)
                    : primaryColor;
                if (gv.MainBrush.Color != targetMain)
                {
                    gv.MainBrush.Color = targetMain;
                }

                if (gv.ShadowBrush.Color != shadowColor)
                {
                    gv.ShadowBrush.Color = shadowColor;
                }
            }
        }
    }

    private ReelColumn CreateColumn(
        ColumnKind kind,
        string initialGlyph,
        double x,
        double width,
        int poolIndex,
        double cruiseSpeed)
    {
        var transform = new CompositeTransform();
        var root = new Grid
        {
            Width = width,
            Height = ActualHeight > 1.0 ? ActualHeight : (_mode == PresenterMode.InstallProgress ? 230.0 : 96.0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = transform,
            IsHitTestVisible = false
        };

        double fontSize = kind switch
        {
            ColumnKind.Percent => _glyphFontSize * 0.48,
            ColumnKind.Dot => _glyphFontSize * 0.82,
            _ => _glyphFontSize
        };
        FontWeight weight = kind == ColumnKind.Percent ? FontWeights.SemiBold : _glyphFontWeight;

        var glyphs = new GlyphVisual[5];
        for (int i = 0; i < 5; i++)
        {
            var gTransform = new CompositeTransform();
            var mainBrush = new SolidColorBrush(Color.FromArgb(255, 24, 24, 24));
            var shadowBrush = new SolidColorBrush(Color.FromArgb(48, 0, 0, 0));

            var shadowText = new TextBlock
            {
                FontFamily = _displayFont,
                FontSize = fontSize,
                FontWeight = weight,
                Foreground = shadowBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsTextScaleFactorEnabled = false,
                Visibility = _enableGlyphDropShadow ? Visibility.Visible : Visibility.Collapsed,
                RenderTransform = new TranslateTransform { X = 0, Y = 4 }
            };

            var mainText = new TextBlock
            {
                FontFamily = _displayFont,
                FontSize = fontSize,
                FontWeight = weight,
                Foreground = mainBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsTextScaleFactorEnabled = false
            };

            var container = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Height = _cellHeight,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = gTransform,
                IsHitTestVisible = false
            };
            container.Children.Add(shadowText);
            container.Children.Add(mainText);
            root.Children.Add(container);

            glyphs[i] = new GlyphVisual
            {
                Container = container,
                MainText = mainText,
                ShadowText = shadowText,
                Transform = gTransform,
                MainBrush = mainBrush,
                ShadowBrush = shadowBrush
            };
        }

        _stageCanvas.Children.Add(root);

        var col = new ReelColumn
        {
            Kind = kind,
            Root = root,
            Transform = transform,
            Glyphs = glyphs,
            Width = width,
            FixedGlyph = initialGlyph,
            PoolIndex = poolIndex,
            CruiseSpeed = cruiseSpeed,
            X = x,
            FromX = x,
            ToX = x
        };

        if (kind == ColumnKind.NameChar)
        {
            col.Strip[-2] = PickPoolChar(poolIndex, initialGlyph);
            col.Strip[-1] = PickPoolChar(poolIndex, initialGlyph);
            col.Strip[0] = initialGlyph;
            col.Strip[1] = PickPoolChar(poolIndex, initialGlyph);
            col.Strip[2] = PickPoolChar(poolIndex, initialGlyph);
        }

        return col;
    }

    private string GetStripChar(ReelColumn reel, int idx)
    {
        if (!reel.Strip.TryGetValue(idx, out string? value))
        {
            reel.Strip.TryGetValue(idx - 1, out string? prev);
            value = PickCharForColumn(reel, prev ?? string.Empty);
            reel.Strip[idx] = value;
        }

        return value;
    }

    private string PickCharForColumn(ReelColumn reel, string avoid)
    {
        if (reel.CustomStripChars is { Count: > 0 } custom)
        {
            int index = _random.Next(custom.Count);
            string candidate = custom[index];
            if (candidate == avoid && custom.Count > 1)
            {
                candidate = custom[(index + 1 + _random.Next(custom.Count - 1)) % custom.Count];
            }

            return candidate;
        }

        return PickPoolChar(reel.PoolIndex, avoid);
    }

    private static void PruneStrip(ReelColumn reel)
    {
        if (reel.Strip.Count <= 28)
        {
            return;
        }

        int center = (int)Math.Round(reel.Pos);
        List<int>? stale = null;
        foreach (int k in reel.Strip.Keys)
        {
            if (Math.Abs(k - center) > 12)
            {
                stale ??= [];
                stale.Add(k);
            }
        }

        if (stale is not null)
        {
            foreach (int k in stale)
            {
                reel.Strip.Remove(k);
            }
        }
    }

    private string PickPoolChar(int poolIdx, string avoid)
    {
        List<string> pool = _pools[Math.Clamp(poolIdx, 0, _pools.Length - 1)];
        if (pool.Count == 0)
        {
            return "点";
        }

        int index = _random.Next(pool.Count);
        string candidate = pool[index];
        if (candidate == avoid && pool.Count > 1)
        {
            candidate = pool[(index + 1 + _random.Next(pool.Count - 1)) % pool.Count];
        }

        return candidate;
    }

    private List<ReelColumn> GetActiveReels() => _reels.Where(r => !r.RemoveWhenMorphed).ToList();

    private void RemoveReelAt(int index)
    {
        _stageCanvas.Children.Remove(_reels[index].Root);
        _reels.RemoveAt(index);
    }

    private void ClearAllReels()
    {
        _stageCanvas.Children.Clear();
        _reels.Clear();
    }

    private void OnPresenterSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _clipGeometry.Rect = new Rect(0, 0, Math.Max(0, e.NewSize.Width), Math.Max(0, e.NewSize.Height));
        RenderAllReels(1.0);
    }

    private static string[] SplitTextElements(string text)
    {
        var result = new List<string>(text.Length);
        var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            result.Add(enumerator.GetTextElement());
        }

        return result.ToArray();
    }

    private static Color LerpColor(Color from, Color to, double t)
    {
        double k = SlotReelPhysics.Clamp01(t);
        return Color.FromArgb(
            (byte)Math.Round(from.A + (to.A - from.A) * k),
            (byte)Math.Round(from.R + (to.R - from.R) * k),
            (byte)Math.Round(from.G + (to.G - from.G) * k),
            (byte)Math.Round(from.B + (to.B - from.B) * k));
    }
}
