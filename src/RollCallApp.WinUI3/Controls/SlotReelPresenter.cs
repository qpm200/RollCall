using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Controls.Engines;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.ViewManagement;

namespace RollCallApp.WinUI3.Controls;

/// <summary>
/// Borderless 777 slot-reel presenter hosting reusable <see cref="SlotUnit"/> columns
/// and delegating name draw, developer easter egg, and installer progress choreography
/// to decoupled engine classes.
/// </summary>
public sealed class SlotReelPresenter : Grid, ISlotReelStage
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

    private enum PresenterMode
    {
        NameDraw,
        InstallProgress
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

    private readonly NameDrawReelEngine _nameDrawEngine;
    private readonly DeveloperEggReelEngine _developerEggEngine;
    private readonly InstallProgressReelEngine _installProgressEngine;
    private readonly Func<SlotUnit, int, string> _getStripCharDelegate;

    private PresenterMode _mode = PresenterMode.NameDraw;
    private bool _isRenderingSubscribed;
    private double _lastTimestampSeconds;
    private double _celebrationT = -1.0;

    // Whole-group fit scaling for arbitrary-length names (1..20 chars)
    private double _groupFitScale = 1.0;
    private double _fromFitScale = 1.0;
    private double _targetFitScale = 1.0;
    private double _fitScaleT = 1.0;
    private double _fitScaleDuration = 0.36;
    private double _currentLogicalNaturalWidth = SlotReelPhysics.NameSlotWidth * 4.0;

    private FontFamily _displayFont = new("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI");
    private double _glyphFontSize = 35.0;
    private FontWeight _glyphFontWeight = FontWeights.SemiBold;
    private double _cellHeight = SlotReelPhysics.NameCellHeight;
    private bool _darkSurfaceOverride;
    private bool _useSurfaceOverride;
    private bool _enableNakedEdgeFade = true;
    private bool _enableGlyphDropShadow;

    public event EventHandler? RevealCompleted;
    public event EventHandler? DeveloperChoreographyCompleted;
    public event EventHandler<bool>? DeveloperRollBackCompleted;
    public event EventHandler<double>? ProgressChanged;
    public event EventHandler? InstallProgressCompleted;

    public bool IsRolling => _nameDrawEngine.IsRolling;
    public bool IsRevealing => _nameDrawEngine.IsRevealing;
    public bool IsBusy => _nameDrawEngine.IsRolling
        || _nameDrawEngine.IsRevealing
        || _developerEggEngine.IsBusy
        || (_mode == PresenterMode.InstallProgress && _installProgressEngine.IsBusy);

    public bool IsDeveloperChoreographyActive => _developerEggEngine.IsActive;
    public bool IsDeveloperShowing => _developerEggEngine.IsShowing;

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

        _getStripCharDelegate = GetStripChar;
        _nameDrawEngine = new NameDrawReelEngine(this);
        _developerEggEngine = new DeveloperEggReelEngine(this);
        _installProgressEngine = new InstallProgressReelEngine(this);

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
                    try
                    {
                        s_animationsEnabled = sender.AnimationsEnabled;
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn("SlotReelPresenter", "Failed to read UISettings.AnimationsEnabled on change.", ex);
                    }
                };
            }
            catch (Exception ex)
            {
                AppLogger.Warn("SlotReelPresenter", "Failed to initialize UISettings; defaulting animations to enabled.", ex);
                s_animationsEnabled = true;
            }
        }

        return s_animationsEnabled;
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

    // =========================================================================
    // Public Mode & Choreography Entry Points
    // =========================================================================

    public void ConfigureNameDrawMode() => _nameDrawEngine.ConfigureMode();
    public bool CanDisplayAsReels(string? text) => _nameDrawEngine.CanDisplayAsReels(text);
    public double GetCurrentVisualSpanWidth() => _nameDrawEngine.GetCurrentVisualSpanWidth();
    public void SetStaticText(string text) => _nameDrawEngine.SetStaticText(text, _developerEggEngine);
    public void StartRolling() => _nameDrawEngine.StartRolling(_developerEggEngine);
    public void StopWithTarget(string targetName) => _nameDrawEngine.StopWithTarget(targetName, _developerEggEngine);
    public void ForceCompleteTo(string text) => _nameDrawEngine.ForceCompleteTo(text, _developerEggEngine);
#if INCLUDE_CI_TOOLS
    public void SetPreviewRollingFrame(string centerName) => _nameDrawEngine.SetPreviewRollingFrame(centerName, _developerEggEngine);
#endif

    public void CancelDeveloperEasterEgg() => _developerEggEngine.Cancel();
    public void StartDeveloperEasterEgg() => _developerEggEngine.Start(_nameDrawEngine);
    public void StartDeveloperRollBack(string targetText, bool returnToEmptyState) =>
        _developerEggEngine.StartRollBack(_nameDrawEngine, targetText, returnToEmptyState);

    public void ConfigureInstallProgressMode(bool darkDesktopSurface) => _installProgressEngine.ConfigureMode(darkDesktopSurface);
    public void SetDesktopSurfaceTheme(bool darkDesktopSurface) => _installProgressEngine.SetDesktopSurfaceTheme(darkDesktopSurface);
    public void StartInstallProgress() => _installProgressEngine.Start();
    public void SetRealInstallProgress(double fraction01) => _installProgressEngine.SetRealProgress(fraction01);
    public void NotifyRealInstallCompleted() => _installProgressEngine.NotifyRealCompleted();
    public void StopProgressLoop() => _installProgressEngine.StopLoop();
#if INCLUDE_CI_TOOLS
    public void SetPreviewProgressFrame(double percentage, bool spinning) => _installProgressEngine.SetPreviewFrame(percentage, spinning);
#endif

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
        double dt = Math.Min(0.025, Math.Max(0.0005, now - _lastTimestampSeconds));
        _lastTimestampSeconds = now;

        if (_mode == PresenterMode.NameDraw)
        {
            _nameDrawEngine.Step(dt, _developerEggEngine);
        }
        else
        {
            _installProgressEngine.Step(dt);
        }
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
                _getStripCharDelegate);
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

    private List<SlotUnit> GetActiveReels()
    {
        var active = new List<SlotUnit>(_reels.Count);
        for (int i = 0; i < _reels.Count; i++)
        {
            SlotUnit r = _reels[i];
            if (!r.RemoveWhenMorphed)
            {
                active.Add(r);
            }
        }

        return active;
    }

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
        if (_mode == PresenterMode.NameDraw && !_developerEggEngine.IsActive)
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

    // =========================================================================
    // Explicit ISlotReelStage Implementation
    // =========================================================================

    bool ISlotReelStage.IsInstallProgressMode => _mode == PresenterMode.InstallProgress;
    double ISlotReelStage.CellHeight => _cellHeight;
    double ISlotReelStage.CurrentLogicalNaturalWidth
    {
        get => _currentLogicalNaturalWidth;
        set => _currentLogicalNaturalWidth = value;
    }

    double ISlotReelStage.TargetFitScale
    {
        get => _targetFitScale;
        set => _targetFitScale = value;
    }

    bool ISlotReelStage.IsFitScaleAnimating => _fitScaleT < 1.0;
    bool ISlotReelStage.IsCelebrating => _celebrationT >= 0.0;
    IReadOnlyList<SlotUnit> ISlotReelStage.Reels => _reels;
    List<SlotUnit> ISlotReelStage.GetActiveReels() => GetActiveReels();
    void ISlotReelStage.AddReel(SlotUnit reel) => _reels.Add(reel);

    void ISlotReelStage.InsertReelAfter(SlotUnit existing, SlotUnit reel)
    {
        int idx = _reels.IndexOf(existing);
        _reels.Insert(idx >= 0 ? idx + 1 : _reels.Count, reel);
    }

    void ISlotReelStage.ReplaceReelList(IReadOnlyList<SlotUnit> orderedReels)
    {
        _reels.Clear();
        _reels.AddRange(orderedReels);
    }

    void ISlotReelStage.RemoveReelAt(int index) => RemoveReelAt(index);
    void ISlotReelStage.ClearAllReels() => ClearAllReels();

    SlotUnit ISlotReelStage.CreateColumn(
        SlotKind kind,
        string initialGlyph,
        double x,
        double width,
        int poolIndex,
        double cruiseSpeed,
        SlotPoolKind poolKind) =>
        CreateColumn(kind, initialGlyph, x, width, poolIndex, cruiseSpeed, poolKind);

    string ISlotReelStage.PickPoolChar(int poolIndex, SlotPoolKind kind, string avoid) => PickPoolChar(poolIndex, kind, avoid);
    string ISlotReelStage.PickCharForColumn(SlotUnit reel, string avoid) => PickCharForColumn(reel, avoid);
    SlotPoolKind ISlotReelStage.ClassifyPoolKind(string grapheme) => ClassifyPoolKind(grapheme);
    string[] ISlotReelStage.SplitTextElements(string text) => SplitTextElements(text);
    double ISlotReelStage.ComputeFitScaleForNaturalWidth(double totalNaturalWidth) => ComputeFitScaleForNaturalWidth(totalNaturalWidth);
    void ISlotReelStage.SnapFitScale(double scale) => SnapFitScale(scale);
    void ISlotReelStage.AnimateFitScaleTo(double targetScale, double duration) => AnimateFitScaleTo(targetScale, duration);
    void ISlotReelStage.StepFitScale(double dt) => StepFitScale(dt);

    void ISlotReelStage.ResetStageTransformScale()
    {
        _stageTransform.ScaleX = 1.0;
        _stageTransform.ScaleY = 1.0;
    }

    void ISlotReelStage.StartCelebration() => _celebrationT = 0.0;
    void ISlotReelStage.ResetCelebration() => _celebrationT = -1.0;

    double ISlotReelStage.StepCelebration(double dt)
    {
        if (_celebrationT < 0.0)
        {
            return 1.0;
        }

        _celebrationT += dt;
        if (_celebrationT >= SlotReelPhysics.GroupBounceDuration)
        {
            _celebrationT = -1.0;
            return 1.0;
        }

        return SlotReelPhysics.EvaluateGroupBounceScale(_celebrationT);
    }

    void ISlotReelStage.RenderAllReels(double bounceScale) => RenderAllReels(bounceScale);
    void ISlotReelStage.EnsureRenderingLoop() => EnsureRenderingLoop();
    void ISlotReelStage.StopRenderingLoop() => StopRenderingLoop();
    void ISlotReelStage.SetMode(bool installProgressMode) =>
        _mode = installProgressMode ? PresenterMode.InstallProgress : PresenterMode.NameDraw;

    void ISlotReelStage.ConfigureSurface(
        bool installProgressMode,
        double glyphFontSize,
        FontWeight glyphFontWeight,
        double cellHeight,
        bool enableEdgeFade,
        bool enableDropShadow,
        bool useSurfaceOverride,
        bool darkSurfaceOverride)
    {
        _mode = installProgressMode ? PresenterMode.InstallProgress : PresenterMode.NameDraw;
        _glyphFontSize = glyphFontSize;
        _glyphFontWeight = glyphFontWeight;
        _cellHeight = cellHeight;
        _enableNakedEdgeFade = enableEdgeFade;
        _enableGlyphDropShadow = enableDropShadow;
        _useSurfaceOverride = useSurfaceOverride;
        _darkSurfaceOverride = darkSurfaceOverride;
    }

    void ISlotReelStage.UpdateDesktopSurfaceTheme(bool darkDesktopSurface)
    {
        _useSurfaceOverride = true;
        _darkSurfaceOverride = darkDesktopSurface;
        RenderAllReels(1.0);
    }

    void ISlotReelStage.RaiseRevealCompleted() => RevealCompleted?.Invoke(this, EventArgs.Empty);
    void ISlotReelStage.RaiseDeveloperChoreographyCompleted() => DeveloperChoreographyCompleted?.Invoke(this, EventArgs.Empty);
    void ISlotReelStage.RaiseDeveloperRollBackCompleted(bool returnedToEmptyState) =>
        DeveloperRollBackCompleted?.Invoke(this, returnedToEmptyState);
    void ISlotReelStage.RaiseProgressChanged(double percentage) => ProgressChanged?.Invoke(this, percentage);
    void ISlotReelStage.RaiseInstallProgressCompleted() => InstallProgressCompleted?.Invoke(this, EventArgs.Empty);
}
