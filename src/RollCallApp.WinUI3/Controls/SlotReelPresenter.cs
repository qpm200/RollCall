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
/// Borderless 777 slot-reel presenter orchestrating reusable <see cref="SlotUnit"/> components.
/// Shared by MainWindow (arbitrary 1..20 char name draws + developer easter egg) and
/// InstallerWindow (0% -&gt; 10.0% -&gt; 100% progress animation).
/// </summary>
public sealed class SlotReelPresenter : Grid
{
    private static readonly string[] FallbackCjkChars =
    [
        "张", "李", "王", "赵", "陈", "林", "周", "吴", "刘", "黄",
        "苏", "徐", "郑", "何", "梁", "郭", "思", "轩", "涵", "宇"
    ];

    private static readonly string[] FallbackAsciiChars =
    [
        "A", "B", "C", "D", "E", "F", "G", "H", "J", "K",
        "L", "M", "N", "P", "R", "S", "T", "W", "X", "Y",
        "a", "e", "i", "n", "o", "r", "s", "t"
    ];

    private static readonly string[] MiddotChars = ["·", "•", "-", " "];
    private static readonly string[] ColonStripChars = ["·", "—", "｜", "：", "～", "•"];

    private enum PresenterMode
    {
        NameDraw,
        InstallProgress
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

    private readonly Canvas _stageCanvas;
    private readonly CompositeTransform _stageTransform;
    private readonly RectangleGeometry _clipGeometry;
    private readonly Random _random = new();
    private readonly Stopwatch _clock = new();
    private readonly List<SlotUnit> _reels = [];
    private readonly List<List<string>> _positionPools = [];
    private readonly List<string> _cjkPool = [];
    private readonly List<string> _asciiPool = [];

    private PresenterMode _mode = PresenterMode.NameDraw;
    private bool _isRenderingSubscribed;
    private double _lastTimestampSeconds;

    // Name draw state
    private bool _isRolling;
    private bool _isRevealing;
    private PendingTwoCharFusion? _pending2CharFusion;
    private double _celebrationT = -1.0;
    private string _currentLogicalText = string.Empty;

    // Whole-group fit scaling for arbitrary-length names (1..20 chars)
    private double _groupFitScale = 1.0;
    private double _fromFitScale = 1.0;
    private double _targetFitScale = 1.0;
    private double _fitScaleT = 1.0;
    private double _fitScaleDuration = 0.36;
    private double _currentLogicalNaturalWidth = SlotReelPhysics.NameSlotWidth * 4.0;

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

    public bool IsDeveloperChoreographyActive => _developerPhase != DeveloperPhase.None;
    public bool IsDeveloperShowing => _developerPhase == DeveloperPhase.Showing;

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
        SnapFitScale(1.0);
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
        SnapFitScale(1.0);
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
        _positionPools.Clear();
        _cjkPool.Clear();
        _asciiPool.Clear();

        var cjkSet = new HashSet<string>(StringComparer.Ordinal);
        var asciiSet = new HashSet<string>(StringComparer.Ordinal);
        var posSets = new List<HashSet<string>>();

        foreach (string rawName in activeNames)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                continue;
            }

            string[] chars = SplitTextElements(rawName.Trim());
            int cap = Math.Min(chars.Length, SlotReelPhysics.MaxRollingSlotCount);
            for (int i = 0; i < cap; i++)
            {
                string ch = chars[i];
                SlotPoolKind pk = ClassifyPoolKind(ch);
                if (pk == SlotPoolKind.Ascii)
                {
                    if (asciiSet.Add(ch))
                    {
                        _asciiPool.Add(ch);
                    }
                }
                else if (pk == SlotPoolKind.Cjk)
                {
                    if (cjkSet.Add(ch))
                    {
                        _cjkPool.Add(ch);
                    }
                }

                while (_positionPools.Count <= i)
                {
                    _positionPools.Add([]);
                    posSets.Add(new HashSet<string>(StringComparer.Ordinal));
                }

                if (pk == SlotPoolKind.Cjk && posSets[i].Add(ch))
                {
                    _positionPools[i].Add(ch);
                }
            }
        }

        foreach (string fb in FallbackCjkChars)
        {
            if (cjkSet.Add(fb))
            {
                _cjkPool.Add(fb);
            }
        }

        foreach (string fb in FallbackAsciiChars)
        {
            if (asciiSet.Add(fb))
            {
                _asciiPool.Add(fb);
            }
        }

        while (_positionPools.Count < 4)
        {
            _positionPools.Add([]);
            posSets.Add(new HashSet<string>(StringComparer.Ordinal));
        }

        for (int i = 0; i < _positionPools.Count; i++)
        {
            foreach (string ch in _cjkPool)
            {
                if (_positionPools[i].Count >= 12)
                {
                    break;
                }

                if (posSets[i].Add(ch))
                {
                    _positionPools[i].Add(ch);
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
        _celebrationT = -1.0;
        SnapFitScale(1.0);
        _stageTransform.ScaleX = 1.0;
        _stageTransform.ScaleY = 1.0;

        ClearAllReels();

        double[] xs2 = SlotReelPhysics.ComputeCenteredSlotPositions([SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
        SlotUnit d0 = CreateColumn(SlotKind.Digit, "0", xs2[0], SlotReelPhysics.ProgressDigitWidth, 0, 11.2);
        SlotUnit pct = CreateColumn(SlotKind.Percent, "%", xs2[1], SlotReelPhysics.ProgressPercentWidth, 0, 0);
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

    public void SetPreviewProgressFrame(double percentage, bool spinning)
    {
        StopRenderingLoop();
        _mode = PresenterMode.InstallProgress;
        _progressPhase = spinning ? ProgressPhase.Cruise5 : ProgressPhase.Done;
        _celebrationT = -1.0;
        SnapFitScale(1.0);
        _stageTransform.ScaleX = 1.0;
        _stageTransform.ScaleY = 1.0;
        ClearAllReels();

        if (percentage < 10.0)
        {
            double[] xs2 = SlotReelPhysics.ComputeCenteredSlotPositions([SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
            SlotUnit d0 = CreateColumn(SlotKind.Digit, "0", xs2[0], SlotReelPhysics.ProgressDigitWidth, 0, 10.0);
            d0.Pos = Math.Max(0.0, percentage);
            d0.DrumPresence = spinning ? 1.0 : 0.0;
            SlotUnit pct = CreateColumn(SlotKind.Percent, "%", xs2[1], SlotReelPhysics.ProgressPercentWidth, 0, 0);
            _reels.Add(d0);
            _reels.Add(pct);
        }
        else if (percentage >= 99.95)
        {
            double[] xs4 = SlotReelPhysics.ComputeCenteredSlotPositions(
                [SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);
            SlotUnit d1 = CreateColumn(SlotKind.Digit, "1", xs4[0], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            SlotUnit d2 = CreateColumn(SlotKind.Digit, "0", xs4[1], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            SlotUnit d3 = CreateColumn(SlotKind.Digit, "0", xs4[2], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            SlotUnit pct = CreateColumn(SlotKind.Percent, "%", xs4[3], SlotReelPhysics.ProgressPercentWidth, 0, 0);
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

            SlotUnit rTens = CreateColumn(SlotKind.Digit, tens.ToString(), xs5[0], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            rTens.Pos = tens + (spinning ? -0.04 : 0.0);
            rTens.DrumPresence = spinning ? 0.45 : 0.0;

            SlotUnit rOnes = CreateColumn(SlotKind.Digit, ((int)ones).ToString(), xs5[1], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            rOnes.Pos = Math.Floor(ones) + (spinning ? 0.16 : 0.0);
            rOnes.DrumPresence = spinning ? 1.0 : 0.0;

            SlotUnit rDot = CreateColumn(SlotKind.Dot, ".", xs5[2], SlotReelPhysics.ProgressDotWidth, 0, 0);

            SlotUnit rTenths = CreateColumn(SlotKind.Digit, ((int)tenths).ToString(), xs5[3], SlotReelPhysics.ProgressDigitWidth, 0, 0);
            rTenths.Pos = Math.Floor(tenths) + (spinning ? -0.24 : 0.0);
            rTenths.DrumPresence = spinning ? 1.0 : 0.0;

            SlotUnit rPct = CreateColumn(SlotKind.Percent, "%", xs5[4], SlotReelPhysics.ProgressPercentWidth, 0, 0);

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

    private void StepInstallProgress(double dt)
    {
        _progressElapsed += dt;

        if (_progressPhase == ProgressPhase.Warmup)
        {
            SlotUnit r0 = _reels[0];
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
            ProgressChanged?.Invoke(this, _displayedProgressPct);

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
            ProgressChanged?.Invoke(this, _displayedProgressPct);

            SlotUnit tens = _reels[0];
            SlotUnit ones = _reels[1];
            SlotUnit tenths = _reels[3];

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
            foreach (SlotUnit r in _reels)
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
            SlotUnit r = _reels[i];
            r.DrumPresence += (r.DrumTarget - r.DrumPresence) * Math.Min(1.0, dt * 11.0);
            if (!r.StepMorph(dt))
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

        if (_progressPhase == ProgressPhase.Done && _celebrationT < 0.0 && _reels.All(r => !r.IsMorphing && r.DrumPresence <= 0.01))
        {
            StopRenderingLoop();
        }
    }

    private void Execute2To5ProgressFission()
    {
        _progressPhase = ProgressPhase.Fission2To5;
        double[] xs5 = SlotReelPhysics.ComputeCenteredSlotPositions(
            [SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressDotWidth, SlotReelPhysics.ProgressDigitWidth, SlotReelPhysics.ProgressPercentWidth]);

        SlotUnit parent = _reels[0];
        SlotUnit pctReel = _reels[1];
        double originX = parent.X;

        parent.Pos = 0.65;
        parent.Vel = 2.2;
        parent.State = SlotMotionState.Drive;
        parent.DrumTarget = 1.0;
        parent.BeginMorph(xs5[0], 1.0, SlotReelPhysics.InstallerFissionDuration, false, SlotMorphRole.FissionParent);

        SlotUnit ones = CreateColumn(SlotKind.Digit, "0", originX, SlotReelPhysics.ProgressDigitWidth, 0, 5.4);
        ones.Pos = 9.2;
        ones.Vel = 5.4;
        ones.State = SlotMotionState.Drive;
        ones.DrumTarget = 1.0;
        ones.DrumPresence = 0.8;
        ones.BeginMorph(xs5[1], 1.0, SlotReelPhysics.InstallerFissionDuration, false, SlotMorphRole.FissionChild);

        SlotUnit dot = CreateColumn(SlotKind.Dot, ".", originX + 10.0, SlotReelPhysics.ProgressDotWidth, 0, 0);
        dot.BeginMorph(xs5[2], 1.0, SlotReelPhysics.InstallerFissionDuration, false, SlotMorphRole.FissionChild);

        SlotUnit tenths = CreateColumn(SlotKind.Digit, "0", originX + 16.0, SlotReelPhysics.ProgressDigitWidth, 0, 16.5);
        tenths.Pos = 0.0;
        tenths.Vel = 16.5;
        tenths.State = SlotMotionState.Drive;
        tenths.DrumTarget = 1.0;
        tenths.DrumPresence = 0.9;
        tenths.BeginMorph(xs5[3], 1.0, SlotReelPhysics.InstallerFissionDuration, false, SlotMorphRole.FissionChild);

        pctReel.BeginMorph(xs5[4], 1.0, SlotReelPhysics.InstallerFissionDuration, false, SlotMorphRole.Normal);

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

        SlotUnit rTens = _reels[0];
        SlotUnit rOnes = _reels[1];
        SlotUnit rDot = _reels[2];
        SlotUnit rTenths = _reels[3];
        SlotUnit rPct = _reels[4];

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

    // =========================================================================
    // Fit Scaling & Visual Rendering
    // =========================================================================

    private double ComputeFitScaleForNaturalWidth(double totalNaturalWidth)
    {
        if (_mode == PresenterMode.InstallProgress)
        {
            return 1.0;
        }

        double available = Math.Max(140.0, (ActualWidth > 1.0 ? ActualWidth : 340.0) - 18.0);
        return SlotReelPhysics.ComputeFitScale(totalNaturalWidth, available);
    }

    private void SnapFitScale(double scale)
    {
        _groupFitScale = scale;
        _fromFitScale = scale;
        _targetFitScale = scale;
        _fitScaleT = 1.0;
    }

    private void AnimateFitScaleTo(double targetScale, double duration)
    {
        _fromFitScale = _groupFitScale;
        _targetFitScale = targetScale;
        if (Math.Abs(_targetFitScale - _fromFitScale) < 0.001)
        {
            _groupFitScale = targetScale;
            _fitScaleT = 1.0;
            return;
        }

        _fitScaleT = 0.0;
        _fitScaleDuration = Math.Max(0.10, duration);
    }

    private void StepFitScale(double dt)
    {
        if (_fitScaleT >= 1.0)
        {
            return;
        }

        _fitScaleT = Math.Min(1.0, _fitScaleT + dt / _fitScaleDuration);
        double k = SlotReelPhysics.FluentEase(_fitScaleT);
        _groupFitScale = _fromFitScale + (_targetFitScale - _fromFitScale) * k;
        if (_fitScaleT >= 1.0)
        {
            _groupFitScale = _targetFitScale;
        }
    }

    private void RenderAllReels(double bounceScale)
    {
        double w = ActualWidth > 1.0 ? ActualWidth : (_mode == PresenterMode.InstallProgress ? 620.0 : 340.0);
        double h = ActualHeight > 1.0 ? ActualHeight : (_mode == PresenterMode.InstallProgress ? 230.0 : 96.0);
        double centerX = w / 2.0;

        bool isDark = _useSurfaceOverride ? _darkSurfaceOverride : ActualTheme == ElementTheme.Dark;
        Color primaryColor = isDark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 18, 24, 34);
        Color mutedColor = isDark ? Color.FromArgb(180, 255, 255, 255) : Color.FromArgb(150, 18, 24, 34);
        Color accentColor = isDark ? Color.FromArgb(255, 96, 205, 255) : Color.FromArgb(255, 0, 103, 192);
        Color shadowColor = isDark ? Color.FromArgb(135, 0, 0, 0) : Color.FromArgb(46, 15, 35, 72);

        double effectiveGroupScale = (_mode == PresenterMode.InstallProgress ? 1.0 : _groupFitScale) * bounceScale;
        bool isProgress = _mode == PresenterMode.InstallProgress;

        for (int i = 0; i < _reels.Count; i++)
        {
            _reels[i].Render(
                centerX,
                h,
                _cellHeight,
                effectiveGroupScale,
                isProgress,
                _enableNakedEdgeFade,
                primaryColor,
                mutedColor,
                accentColor,
                shadowColor,
                GetStripChar);
        }
    }

    private SlotUnit CreateColumn(
        SlotKind kind,
        string initialGlyph,
        double x,
        double width,
        int poolIndex,
        double cruiseSpeed,
        SlotPoolKind poolKind = SlotPoolKind.Cjk)
    {
        double stageHeight = ActualHeight > 1.0 ? ActualHeight : (_mode == PresenterMode.InstallProgress ? 230.0 : 96.0);
        SlotUnit col = SlotUnit.Create(
            kind,
            initialGlyph,
            x,
            width,
            stageHeight,
            _cellHeight,
            _displayFont,
            _glyphFontSize,
            _glyphFontWeight,
            _enableGlyphDropShadow,
            poolIndex,
            cruiseSpeed,
            poolKind);

        _stageCanvas.Children.Add(col.Root);

        if (kind == SlotKind.NameChar)
        {
            col.Strip[-2] = PickPoolChar(poolIndex, poolKind, initialGlyph);
            col.Strip[-1] = PickPoolChar(poolIndex, poolKind, initialGlyph);
            col.Strip[0] = initialGlyph;
            col.Strip[1] = PickPoolChar(poolIndex, poolKind, initialGlyph);
            col.Strip[2] = PickPoolChar(poolIndex, poolKind, initialGlyph);
        }

        return col;
    }

    private string GetStripChar(SlotUnit reel, int idx)
    {
        if (!reel.Strip.TryGetValue(idx, out string? value))
        {
            reel.Strip.TryGetValue(idx - 1, out string? prev);
            value = PickCharForColumn(reel, prev ?? string.Empty);
            reel.Strip[idx] = value;
        }

        return value;
    }

    private string PickCharForColumn(SlotUnit reel, string avoid)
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

        return PickPoolChar(reel.PoolIndex, reel.PoolKind, avoid);
    }

    private string PickPoolChar(int poolIdx, SlotPoolKind kind, string avoid)
    {
        if (kind == SlotPoolKind.Middot)
        {
            int mIdx = _random.Next(MiddotChars.Length);
            string mCand = MiddotChars[mIdx];
            if (mCand == avoid && MiddotChars.Length > 1)
            {
                mCand = MiddotChars[(mIdx + 1) % MiddotChars.Length];
            }

            return mCand;
        }

        if (kind == SlotPoolKind.Ascii)
        {
            List<string> aPool = _asciiPool;
            if (aPool.Count == 0)
            {
                return "A";
            }

            int aIdx = _random.Next(aPool.Count);
            string aCand = aPool[aIdx];
            if (aCand == avoid && aPool.Count > 1)
            {
                aCand = aPool[(aIdx + 1 + _random.Next(aPool.Count - 1)) % aPool.Count];
            }

            return aCand;
        }

        List<string> pool = (_positionPools.Count > 0 && poolIdx >= 0 && poolIdx < _positionPools.Count && _positionPools[poolIdx].Count > 0)
            ? _positionPools[poolIdx]
            : _cjkPool;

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

    private static SlotPoolKind ClassifyPoolKind(string grapheme)
    {
        double w = SlotReelPhysics.ClassifySlotWidth(grapheme);
        if (w <= SlotReelPhysics.NameMiddotSlotWidth + 0.1)
        {
            return SlotPoolKind.Middot;
        }

        if (SlotReelPhysics.IsNarrowAsciiGrapheme(grapheme))
        {
            return SlotPoolKind.Ascii;
        }

        return SlotPoolKind.Cjk;
    }

    private List<SlotUnit> GetActiveReels() => _reels.Where(r => !r.RemoveWhenMorphed).ToList();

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
        if (_mode == PresenterMode.NameDraw && _developerPhase == DeveloperPhase.None)
        {
            double recomputed = ComputeFitScaleForNaturalWidth(_currentLogicalNaturalWidth);
            if (_fitScaleT >= 1.0)
            {
                SnapFitScale(recomputed);
            }
            else
            {
                _targetFitScale = recomputed;
            }
        }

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
}
