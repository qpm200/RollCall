#nullable enable
using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using Windows.Foundation;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace RollCallApp.WinUI3.Controls.Material3;

/// <summary>
/// Android 16 Material 3 Expressive 24-character AOSP dual-ring clock dial presenter:
/// - Top native TimePicker tonal character tiles (never leaks character count while scanning)
/// - 252dp flat SurfaceHighest clock face (zero borders, zero concentric lines)
/// - Monochrome 2dp hands + per-character MaterialShapes morphing pucks (SoftBurst/Cookie7/Clover4) + 12deg tilt
/// - Rotating morphing center hub (Clover4 -> Cookie7 -> SoftBurst) converging to dot on lock
/// </summary>
public sealed class Md3ClockDialPresenter : UserControl
{
    private const double DialSize = DualRingDialLayout.DialSizeDip;
    private const double Center = DualRingDialLayout.CenterDip;
    private const double FaceDiameter = DualRingDialLayout.FaceRadiusDip * 2.0;
    private const int MaxHandVisuals = 8;

    private sealed class HandVisual
    {
        public Line Shaft { get; } = new()
        {
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };

        public CompositeTransform PuckTransform { get; } = new();
        public XamlPath Puck { get; }
        public PathGeometry PuckGeometry { get; }
        public PathFigure PuckFigure { get; }
        public PolyLineSegment PuckSegment { get; }

        public MaterialShapeKind CachedShape { get; set; } = (MaterialShapeKind)(-1);
        public double CachedMorph { get; set; } = -1.0;
        public double CachedRadius { get; set; } = -1.0;

        public HandVisual()
        {
            (PuckGeometry, PuckFigure, PuckSegment) = CreateReusablePolygonGeometry(64);
            Puck = new XamlPath
            {
                Data = PuckGeometry,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                RenderTransform = PuckTransform
            };
        }
    }

    private sealed class TileVisual
    {
        public CompositeTransform Transform { get; } = new();
        public TextBlock Label { get; }
        public Border Root { get; }

        public TileVisual()
        {
            Label = new TextBlock
            {
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Root = new Border
            {
                Width = 44,
                Height = 44,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = Transform,
                Visibility = Visibility.Collapsed,
                Child = Label
            };
        }
    }

    private readonly StackPanel _rootStack = new()
    {
        Orientation = Orientation.Vertical,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Spacing = 10
    };

    private readonly StackPanel _tilesPanel = new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Center,
        Height = 46,
        Spacing = 8
    };

    private readonly Canvas _dialCanvas = new()
    {
        Width = DialSize,
        Height = DialSize,
        HorizontalAlignment = HorizontalAlignment.Center
    };

    private readonly Ellipse _faceCircle = new()
    {
        Width = FaceDiameter,
        Height = FaceDiameter,
        IsHitTestVisible = false
    };

    private readonly TileVisual[] _tilePool = new TileVisual[MaxHandVisuals];
    private readonly HandVisual[] _handVisuals = new HandVisual[MaxHandVisuals];
    private readonly List<Ellipse> _duplicateRings = new();
    private readonly CompositeTransform _hubTransform = new() { TranslateX = Center, TranslateY = Center };
    private readonly XamlPath _hubPath = new() { IsHitTestVisible = false };
    private readonly PathGeometry _hubGeometry;
    private readonly PathFigure _hubFigure;
    private readonly PolyLineSegment _hubSegment;
    private readonly List<Grid> _charCells = new(DualRingDialLayout.MaxDialCharacters);
    private readonly List<TextBlock> _charLabels = new(DualRingDialLayout.MaxDialCharacters);
    private readonly byte[] _charLabelStates = new byte[DualRingDialLayout.MaxDialCharacters];
    private readonly ShapePoint[] _puckPointsScratch = new ShapePoint[64];
    private readonly ShapePoint[] _hubPointsScratch = new ShapePoint[56];

    // Reusable per-frame lookup maps (zero GC allocations during 60-120fps render loop)
    private readonly Dictionary<char, double> _lockedMinSoften = new(16);
    private readonly Dictionary<char, (DialCharNode Node, int Count)> _lockedNodes = new(16);

    private MaterialShapeKind _cachedHubFrom = (MaterialShapeKind)(-1);
    private MaterialShapeKind _cachedHubTo = (MaterialShapeKind)(-1);
    private double _cachedHubMorph = -1.0;
    private double _cachedHubRadius = -1.0;
    private int _lastPoppedLockedIdx = -1;

    private readonly DualRingDialPhysics _physics = new();
    private readonly Stopwatch _clock = new();
    private double _lastTickSec;
    private bool _isRendering;
    private Md3ThemeBrushes? _brushes;

    public DualRingDialPhase Phase => _physics.Phase;
    public string TargetWinner => _physics.TargetWinner;

    public event Action<DualRingDialPhase>? PhaseChanged;
    public event Action? ReadyToCollapse;

    public Md3ClockDialPresenter()
    {
        (_hubGeometry, _hubFigure, _hubSegment) = CreateReusablePolygonGeometry(56);
        _hubPath.Data = _hubGeometry;
        Array.Fill(_charLabelStates, (byte)0xFF);

        for (int i = 0; i < MaxHandVisuals; i++)
        {
            var tile = new TileVisual();
            _tilePool[i] = tile;
            _tilesPanel.Children.Add(tile.Root);
        }

        Canvas.SetLeft(_faceCircle, Center - DualRingDialLayout.FaceRadiusDip);
        Canvas.SetTop(_faceCircle, Center - DualRingDialLayout.FaceRadiusDip);
        _dialCanvas.Children.Add(_faceCircle);

        for (int i = 0; i < MaxHandVisuals; i++)
        {
            var hv = new HandVisual();
            _handVisuals[i] = hv;
            _dialCanvas.Children.Add(hv.Shaft);
            _dialCanvas.Children.Add(hv.Puck);
        }

        for (int i = 0; i < 4; i++)
        {
            var ring = new Ellipse
            {
                StrokeThickness = 1.6,
                Opacity = 0.55,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            _duplicateRings.Add(ring);
            _dialCanvas.Children.Add(ring);
        }

        _hubPath.RenderTransform = _hubTransform;
        _dialCanvas.Children.Add(_hubPath);

        for (int i = 0; i < DualRingDialLayout.MaxDialCharacters; i++)
        {
            var tb = new TextBlock
            {
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            var cell = new Grid
            {
                Width = 34,
                Height = 34,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            cell.Children.Add(tb);
            _charCells.Add(cell);
            _charLabels.Add(tb);
            _dialCanvas.Children.Add(cell);
        }

        _rootStack.Children.Add(_tilesPanel);
        _rootStack.Children.Add(_dialCanvas);
        Content = _rootStack;

        _physics.TilesChanged += RebuildTiles;
        _physics.ReadyToCollapse += OnPhysicsReadyToCollapse;
        Unloaded += (_, _) => StopLoop();
    }

    public void ApplyTheme(Md3ThemeBrushes brushes)
    {
        _brushes = brushes;
        _faceCircle.Fill = brushes.SurfaceHighest;
        _hubPath.Fill = brushes.Primary;
        foreach (Ellipse ring in _duplicateRings)
        {
            ring.Stroke = brushes.Primary;
        }

        Array.Fill(_charLabelStates, (byte)0xFF);
        RebuildTiles();
        RenderFrameVisuals();
    }

    public void ResetToCompact()
    {
        StopLoop();
        _physics.ResetToCompact();
        _lastPoppedLockedIdx = -1;
        HideAllTiles();
        HideDynamicVisuals();
        PhaseChanged?.Invoke(DualRingDialPhase.Compact);
    }

    public void StartSpinning(IReadOnlyList<string> activePool, string? stagedWinner)
    {
        DualRingDialLayout layout = DualRingDialLayout.Build(activePool, stagedWinner);
        PopulateStaticCharacterNodes(layout);
        double startAngle = -Math.PI * 0.5 + Random.Shared.NextDouble() * 0.8;
        _physics.StartSpinning(layout, startAngle);
        PhaseChanged?.Invoke(DualRingDialPhase.Spinning);
        RebuildTiles();
        RenderFrameVisuals();
        StartLoop();
    }

    public void BeginLocking(string winnerName)
    {
        if (_physics.Layout is null)
        {
            DualRingDialLayout fallback = DualRingDialLayout.Build(new[] { winnerName }, winnerName);
            PopulateStaticCharacterNodes(fallback);
            _physics.StartSpinning(fallback);
        }

        _physics.BeginLocking(winnerName);
        PhaseChanged?.Invoke(DualRingDialPhase.Locking);
        RebuildTiles();
        RenderFrameVisuals();
        StartLoop();
    }

    public void FastForwardLockAll()
    {
        if (_physics.Phase == DualRingDialPhase.Locking)
        {
            _physics.FastForwardLockAll(holdSeconds: 0.30);
            PhaseChanged?.Invoke(DualRingDialPhase.Celebrating);
            RebuildTiles();
            RenderFrameVisuals();
        }
    }

    public void SnapPreviewSpinning(IReadOnlyList<string> roster, string? sampleWinner)
    {
        StopLoop();
        DualRingDialLayout layout = DualRingDialLayout.Build(roster, sampleWinner, deterministicSeed: 42);
        PopulateStaticCharacterNodes(layout);
        _physics.StartSpinning(layout, initialAngleRad: -Math.PI * 0.18);
        for (int i = 0; i < 24; i++)
        {
            _physics.Step(1.0 / 60.0);
        }

        RebuildTiles();
        RenderFrameVisuals();
    }

    public void SnapPreviewLocked(IReadOnlyList<string> roster, string sampleWinner)
    {
        StopLoop();
        DualRingDialLayout layout = DualRingDialLayout.Build(roster, sampleWinner, deterministicSeed: 42);
        PopulateStaticCharacterNodes(layout);
        _physics.SnapToLockedPreview(layout, sampleWinner);
        RebuildTiles();
        RenderFrameVisuals();
    }

    private void OnPhysicsReadyToCollapse()
    {
        StopLoop();
        PhaseChanged?.Invoke(DualRingDialPhase.Collapsing);
        ReadyToCollapse?.Invoke();
    }

    private void StartLoop()
    {
        if (_isRendering)
        {
            return;
        }

        _clock.Restart();
        _lastTickSec = 0.0;
        _isRendering = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopLoop()
    {
        if (!_isRendering)
        {
            return;
        }

        CompositionTarget.Rendering -= OnRendering;
        _isRendering = false;
    }

    private void OnRendering(object? sender, object e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTickSec, 0.001, 0.025);
        _lastTickSec = now;

        DualRingDialPhase prevPhase = _physics.Phase;
        _physics.Step(dt);
        if (_physics.Phase != prevPhase)
        {
            PhaseChanged?.Invoke(_physics.Phase);
            RebuildTiles();
        }

        RenderFrameVisuals();
    }

    private void PopulateStaticCharacterNodes(DualRingDialLayout layout)
    {
        Array.Fill(_charLabelStates, (byte)0xFF);
        for (int i = 0; i < _charLabels.Count; i++)
        {
            Grid cell = _charCells[i];
            TextBlock tb = _charLabels[i];
            if (i < layout.Nodes.Count)
            {
                DialCharNode node = layout.Nodes[i];
                tb.Text = node.Character.ToString();
                tb.FontSize = node.FontSizeDip;
                Canvas.SetLeft(cell, node.X - cell.Width * 0.5);
                Canvas.SetTop(cell, node.Y - cell.Height * 0.5);
                cell.Visibility = Visibility.Visible;
            }
            else
            {
                cell.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void HideAllTiles()
    {
        for (int i = 0; i < _tilePool.Length; i++)
        {
            _tilePool[i].Root.Visibility = Visibility.Collapsed;
        }
    }

    private void HideDynamicVisuals()
    {
        foreach (HandVisual hv in _handVisuals)
        {
            hv.Shaft.Visibility = Visibility.Collapsed;
            hv.Puck.Visibility = Visibility.Collapsed;
        }

        foreach (Ellipse ring in _duplicateRings)
        {
            ring.Visibility = Visibility.Collapsed;
        }
    }

    private void RebuildTiles()
    {
        if (_brushes is null || _physics.Phase == DualRingDialPhase.Compact)
        {
            HideAllTiles();
            return;
        }

        if (_physics.Phase == DualRingDialPhase.Spinning)
        {
            _lastPoppedLockedIdx = -1;
            char? hover = _physics.Hands.Count > 0 ? _physics.Hands[0].HoverChar : null;
            ApplyTile(
                _tilePool[0],
                hover.HasValue ? hover.Value.ToString() : "…",
                _brushes.SurfaceHigh,
                _brushes.OnSurface,
                new CornerRadius(14),
                tiltDeg: 0.0,
                opacity: 1.0,
                popIn: false);
            for (int i = 1; i < _tilePool.Length; i++)
            {
                _tilePool[i].Root.Visibility = Visibility.Collapsed;
            }

            return;
        }

        int latestLockedIdx = -1;
        for (int k = _physics.Hands.Count - 1; k >= 0; k--)
        {
            if (_physics.Hands[k].IsLocked)
            {
                latestLockedIdx = k;
                break;
            }
        }

        IReadOnlyList<char> targetChars = _physics.TargetChars;
        int visibleCount = Math.Min(targetChars.Count, _tilePool.Length);
        bool triggerPop = latestLockedIdx >= 0 && latestLockedIdx != _lastPoppedLockedIdx;
        if (latestLockedIdx >= 0)
        {
            _lastPoppedLockedIdx = latestLockedIdx;
        }

        for (int i = 0; i < visibleCount; i++)
        {
            TileVisual tile = _tilePool[i];
            DialHandState? hand = i < _physics.Hands.Count ? _physics.Hands[i] : null;
            if (_physics.Phase is DualRingDialPhase.Celebrating or DualRingDialPhase.Collapsing)
            {
                ApplyTile(
                    tile,
                    targetChars[i].ToString(),
                    _brushes.PrimaryContainer,
                    _brushes.OnPrimaryContainer,
                    new CornerRadius(17),
                    tiltDeg: 0.0,
                    opacity: 1.0,
                    popIn: false);
            }
            else if (hand is not null && hand.IsLocked)
            {
                bool isNewest = i == latestLockedIdx;
                ApplyTile(
                    tile,
                    targetChars[i].ToString(),
                    isNewest ? _brushes.Primary : _brushes.PrimaryContainer,
                    isNewest ? _brushes.OnPrimary : _brushes.OnPrimaryContainer,
                    isNewest ? new CornerRadius(18, 10, 18, 10) : new CornerRadius(16),
                    tiltDeg: isNewest ? -4.0 : 0.0,
                    opacity: 1.0,
                    popIn: isNewest && triggerPop);
            }
            else if (i == _physics.ActiveHandIndex && hand is not null)
            {
                ApplyTile(
                    tile,
                    hand.HoverChar.HasValue ? hand.HoverChar.Value.ToString() : "·",
                    _brushes.SurfaceHigh,
                    _brushes.OnSurface,
                    new CornerRadius(12),
                    tiltDeg: 0.0,
                    opacity: 1.0,
                    popIn: false);
            }
            else
            {
                ApplyTile(
                    tile,
                    string.Empty,
                    _brushes.SurfaceHighest,
                    _brushes.OnSurfaceVariant,
                    new CornerRadius(12),
                    tiltDeg: 0.0,
                    opacity: 0.34,
                    popIn: false);
            }
        }

        for (int i = visibleCount; i < _tilePool.Length; i++)
        {
            _tilePool[i].Root.Visibility = Visibility.Collapsed;
        }
    }

    private static void ApplyTile(
        TileVisual tile,
        string text,
        Brush background,
        Brush foreground,
        CornerRadius radius,
        double tiltDeg,
        double opacity,
        bool popIn)
    {
        double targetScale = Math.Abs(tiltDeg) > 0.01 ? 1.05 : 1.0;
        tile.Root.CornerRadius = radius;
        tile.Root.Background = background;
        tile.Root.Opacity = opacity;
        tile.Root.Visibility = Visibility.Visible;

        if (tile.Label.Text != text)
        {
            tile.Label.Text = text;
        }

        tile.Label.Foreground = foreground;
        tile.Transform.Rotation = tiltDeg;
        tile.Transform.ScaleX = targetScale;
        tile.Transform.ScaleY = targetScale;

        if (popIn && UiMotion.IsEnabled)
        {
            UiMotion.AnimateScale(tile.Root, from: 0.86, to: targetScale, durationMs: 180);
        }
    }

    private void RenderFrameVisuals()
    {
        if (_brushes is null || _physics.Layout is null)
        {
            return;
        }

        DualRingDialLayout layout = _physics.Layout;
        IReadOnlyList<DialHandState> hands = _physics.Hands;

        _lockedMinSoften.Clear();
        _lockedNodes.Clear();
        DialHandState? scanningHand = null;

        for (int i = 0; i < hands.Count; i++)
        {
            DialHandState h = hands[i];
            if (!h.IsLocked)
            {
                scanningHand = h;
            }
            else if (h.TargetNode is not null)
            {
                char ch = h.TargetNode.Character;
                _lockedMinSoften[ch] = _lockedMinSoften.TryGetValue(ch, out double existing)
                    ? Math.Min(existing, h.SoftenFactor)
                    : h.SoftenFactor;

                if (_lockedNodes.TryGetValue(ch, out var tuple))
                {
                    _lockedNodes[ch] = (tuple.Node, tuple.Count + 1);
                }
                else
                {
                    _lockedNodes[ch] = (h.TargetNode, 1);
                }
            }
        }

        DialCharNode? hoverNode = scanningHand is not null
            ? layout.FindNearestNode(scanningHand.AngleRad, scanningHand.RadiusDip)
            : null;

        // 1. Update monochrome hands and GPU-transformed morphing selector pucks
        for (int i = 0; i < _handVisuals.Length; i++)
        {
            HandVisual hv = _handVisuals[i];
            if (i >= hands.Count)
            {
                hv.Shaft.Visibility = Visibility.Collapsed;
                hv.Puck.Visibility = Visibility.Collapsed;
                continue;
            }

            DialHandState h = hands[i];
            double effR = h.EffectiveRadiusDip;
            double cosA = Math.Cos(h.AngleRad);
            double sinA = Math.Sin(h.AngleRad);
            double tipX = Center + cosA * effR;
            double tipY = Center + sinA * effR;
            double basePuckR = h.TargetNode?.PuckRadiusDip ?? (h.RadiusDip > 80.0 ? DualRingDialLayout.OuterPuckRadiusDip : DualRingDialLayout.InnerPuckRadiusDip);
            double shaftLen = Math.Max(0.0, effR - basePuckR + 1.0);
            bool isSoft = h.SoftenFactor > 0.35;

            hv.Shaft.X1 = Center;
            hv.Shaft.Y1 = Center;
            hv.Shaft.X2 = Center + cosA * shaftLen;
            hv.Shaft.Y2 = Center + sinA * shaftLen;
            hv.Shaft.Stroke = _brushes.Primary;
            hv.Shaft.StrokeThickness = isSoft ? 1.5 : 2.0;
            hv.Shaft.Opacity = h.IsLocked ? (1.0 - h.SoftenFactor * 0.66) : 0.78;
            hv.Shaft.Visibility = Visibility.Visible;

            double morph = h.IsLocked ? Math.Clamp(h.ShapeMorphSpring.Value, 0.0, 1.15) : 0.0;
            double puckScale = h.IsLocked ? (morph > 1.0 ? 1.06 : 1.0) : 1.04;

            // Update pooled origin-centered PathFigure/PolyLineSegment IN-PLACE only when morph actually changes
            if (hv.CachedShape != h.LockShape ||
                Math.Abs(hv.CachedMorph - morph) > 0.004 ||
                Math.Abs(hv.CachedRadius - basePuckR) > 0.25)
            {
                hv.CachedShape = h.LockShape;
                hv.CachedMorph = morph;
                hv.CachedRadius = basePuckR;
                MaterialShapes.FillInterpolatedPolygon(
                    _puckPointsScratch,
                    MaterialShapeKind.Circle,
                    h.LockShape,
                    morph,
                    0.0,
                    0.0,
                    0.0,
                    basePuckR);
                UpdatePolygonGeometryInPlace(hv.PuckFigure, hv.PuckSegment, _puckPointsScratch);
            }

            hv.PuckTransform.TranslateX = tipX;
            hv.PuckTransform.TranslateY = tipY;
            hv.PuckTransform.ScaleX = puckScale;
            hv.PuckTransform.ScaleY = puckScale;
            hv.PuckTransform.Rotation = h.IsLocked ? h.TiltRad * (180.0 / Math.PI) : 0.0;

            if (h.IsLocked)
            {
                hv.Puck.Fill = isSoft ? _brushes.PrimaryContainer : _brushes.Primary;
                hv.Puck.Opacity = 1.0;
            }
            else
            {
                hv.Puck.Fill = _brushes.PrimaryContainer;
                hv.Puck.Opacity = 0.86;
            }

            hv.Puck.Visibility = Visibility.Visible;
        }

        // 2. Duplicate-character outer rings (e.g. 张明明)
        int ringIdx = 0;
        foreach (var pair in _lockedNodes)
        {
            if (pair.Value.Count >= 2 && ringIdx < _duplicateRings.Count)
            {
                DialCharNode node = pair.Value.Node;
                double d = (node.PuckRadiusDip + 5.0) * 2.0;
                Ellipse ring = _duplicateRings[ringIdx++];
                ring.Width = d;
                ring.Height = d;
                Canvas.SetLeft(ring, node.X - d * 0.5);
                Canvas.SetTop(ring, node.Y - d * 0.5);
                ring.Visibility = Visibility.Visible;
            }
        }

        for (int i = ringIdx; i < _duplicateRings.Count; i++)
        {
            _duplicateRings[i].Visibility = Visibility.Collapsed;
        }

        // 3. Center rotating morph hub (GPU CompositeTransform rotation + zero-alloc in-place morph geometry)
        DialHubVisualState hub = _physics.GetHubVisualState();
        if (_cachedHubFrom != hub.FromShape ||
            _cachedHubTo != hub.ToShape ||
            Math.Abs(_cachedHubMorph - hub.MorphT) > 0.006 ||
            Math.Abs(_cachedHubRadius - hub.RadiusDip) > 0.15)
        {
            _cachedHubFrom = hub.FromShape;
            _cachedHubTo = hub.ToShape;
            _cachedHubMorph = hub.MorphT;
            _cachedHubRadius = hub.RadiusDip;
            MaterialShapes.FillInterpolatedPolygon(
                _hubPointsScratch,
                hub.FromShape,
                hub.ToShape,
                hub.MorphT,
                0.0,
                0.0,
                0.0,
                hub.RadiusDip);
            UpdatePolygonGeometryInPlace(_hubFigure, _hubSegment, _hubPointsScratch);
        }

        _hubTransform.TranslateX = Center;
        _hubTransform.TranslateY = Center;
        _hubTransform.Rotation = hub.RotationRad * (180.0 / Math.PI);
        _hubPath.Fill = _brushes.Primary;

        // 4. Crisp character contrast updates (dirty-state gated to skip unchanged labels)
        bool isCelebrating = _physics.Phase == DualRingDialPhase.Celebrating;
        for (int i = 0; i < layout.Nodes.Count && i < _charLabels.Count; i++)
        {
            DialCharNode node = layout.Nodes[i];
            byte state;
            if (_lockedMinSoften.TryGetValue(node.Character, out double minSoft))
            {
                state = minSoft > 0.35 ? (byte)1 : (byte)2;
            }
            else if (hoverNode is not null && hoverNode.Character == node.Character)
            {
                state = 3;
            }
            else
            {
                state = (byte)(isCelebrating ? (node.RingIndex == 0 ? 4 : 5) : (node.RingIndex == 0 ? 6 : 7));
            }

            if (_charLabelStates[i] == state)
            {
                continue;
            }

            _charLabelStates[i] = state;
            TextBlock tb = _charLabels[i];
            switch (state)
            {
                case 1:
                    tb.FontWeight = FontWeights.SemiBold;
                    tb.Foreground = _brushes.OnPrimaryContainer;
                    tb.Opacity = 1.0;
                    break;
                case 2:
                    tb.FontWeight = FontWeights.SemiBold;
                    tb.Foreground = _brushes.OnPrimary;
                    tb.Opacity = 1.0;
                    break;
                case 3:
                    tb.FontWeight = FontWeights.SemiBold;
                    tb.Foreground = _brushes.OnPrimaryContainer;
                    tb.Opacity = 1.0;
                    break;
                case 4:
                case 5:
                    tb.FontWeight = FontWeights.Normal;
                    tb.Foreground = node.RingIndex == 0 ? _brushes.OnSurface : _brushes.OnSurfaceVariant;
                    tb.Opacity = 0.45;
                    break;
                default:
                    tb.FontWeight = FontWeights.Normal;
                    tb.Foreground = node.RingIndex == 0 ? _brushes.OnSurface : _brushes.OnSurfaceVariant;
                    tb.Opacity = node.RingIndex == 0 ? 0.92 : 0.80;
                    break;
            }
        }
    }

    private static (PathGeometry Geometry, PathFigure Figure, PolyLineSegment Segment) CreateReusablePolygonGeometry(int pointCount)
    {
        var segment = new PolyLineSegment();
        for (int i = 1; i < pointCount; i++)
        {
            segment.Points.Add(new Point(0, 0));
        }

        var figure = new PathFigure
        {
            StartPoint = new Point(0, 0),
            IsClosed = true,
            IsFilled = true
        };
        figure.Segments.Add(segment);

        var geom = new PathGeometry();
        geom.Figures.Add(figure);
        return (geom, figure, segment);
    }

    private static void UpdatePolygonGeometryInPlace(PathFigure figure, PolyLineSegment segment, ShapePoint[] pts)
    {
        figure.StartPoint = new Point(pts[0].X, pts[0].Y);
        PointCollection points = segment.Points;
        int expected = pts.Length - 1;
        if (points.Count == expected)
        {
            for (int i = 0; i < expected; i++)
            {
                points[i] = new Point(pts[i + 1].X, pts[i + 1].Y);
            }
        }
        else
        {
            points.Clear();
            for (int i = 1; i < pts.Length; i++)
            {
                points.Add(new Point(pts[i].X, pts[i].Y));
            }
        }
    }
}
