#nullable enable
using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using RollCallApp.WinUI3.ViewModels;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace RollCallApp.WinUI3.Controls.LiquidGlass;

/// <summary>
/// Full Apple iOS 26/27 Liquid Glass v5 Separated Floating-Capsule Main Presenter:
/// - 8 separated floating capsules (420x188 idle &lt;-&gt; 468x218 Dynamic Island expand + 24dp shadow margin)
/// - Top-edge Dynamic Island docked mode (156x34dp crystal pill, 8dp below top edge, full gap click-through)
/// - Full 58dp circular-bevel wall refraction + 2.12x/2.65x saturation + orthogonal normal.yx dispersion
///   + 4.6dp 2-stage specular + iOS 27 0.67dp dark lateral hairline + pointer uGlow via Win2D HLSL PixelShaderEffect
/// - Cached cutout shadows, single-pass HeroPill + droplet composite, cached menu backdrop blur
/// - Wide 156dp 3-card spotlight flow with strict inverse-clipped neighbor layer (zero double-text)
/// - Integrated cascading melt-drop [⋮] menu with full keyboard navigation and hover glass tooltips
/// - 60-120fps CompositionTarget.Rendering strikeout, vertical strike-pill rolling label, and 360-deg reset spin
/// </summary>
public sealed class LiquidGlassFloatingMainPresenter : Grid
{
    private readonly record struct MenuSceneCacheKey(
        long BackdropGen,
        int ExpandBucket,
        bool IsDark,
        bool Ultra,
        bool ShowWallpaper,
        string DisplayName,
        string WindowTitle,
        string StrikeLabel,
        SessionActionButtonState ActionState,
        bool AutoExclude,
        bool AlwaysOnTop,
        bool HasUpdate,
        bool CanStrike,
        bool CanReset,
        int WidthPx,
        int HeightPx,
        int DpiBucket,
        int SwellBucket,
        int StrikeAnimBucket);

    private readonly CanvasControl _canvas;
    private readonly Win2dLiquidGlassRenderer _renderer = new();
    private readonly LiquidGlassSpotlightPhysics _spotlight = new();
    private readonly LiquidGlassMenuPhysics _menu = new();
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _tooltipTimer;

    // Independent per-capsule PressSwell springs + Top Dynamic Island dock spring
    private readonly LiquidGlassSpring _toggleSwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _moreSwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _winCtrlSwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _primarySwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _strikeSwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _resetSwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _islandDockSpring = new(LiquidGlassSpringSpec.IslandExpand, 0.0);

    // Zero-alloc per-frame scratch buffers
    private readonly SpotlightCardSample[] _spotlightCardsScratch = new SpotlightCardSample[5];
    private readonly List<ComputedMenuCardLayout> _menuLayoutsScratch = new(4);
    private GlassRoundedRect[] _menuRectsScratch = new GlassRoundedRect[4];

    // Reusable text formats
    private readonly CanvasTextFormat _titleFormat;
    private readonly CanvasTextFormat _heroNameFormat;
    private readonly CanvasTextFormat _neighborNameFormat;
    private readonly CanvasTextFormat _dropletNameFormat;
    private readonly CanvasTextFormat _actionFormat;
    private readonly CanvasTextFormat _menuLabelFormat;
    private readonly CanvasTextFormat _menuDetailFormat;
    private readonly CanvasTextFormat _islandFormat;
    private readonly CanvasTextFormat _tooltipFormat;

    private Window? _hostWindow;
    private DesktopBackdropSampler? _sampler;
    private MainWindowMenuBindings? _menuBindings;

    // On-demand GPU offscreen targets & caches
    private CanvasRenderTarget? _lensCompositeTarget;
    private int _lensW;
    private int _lensH;
    private float _lensDpi;

    private CanvasRenderTarget? _islandsOnlyTarget;
    private CanvasRenderTarget? _menuBackdropTarget;
    private CanvasRenderTarget? _menuBlurredTarget;
    private int _menuOffscreenW;
    private int _menuOffscreenH;
    private float _menuOffscreenDpi;
    private bool _hasMenuSceneCache;
    private MenuSceneCacheKey _cachedMenuSceneKey;

    // Pre-built reusable vector geometries (zero CanvasPathBuilder per frame)
    private CanvasGeometry? _playTriangleGeom;
    private CanvasGeometry? _resetArcGeom;
    private CanvasGeometry? _cachedHeroGeom;
    private CanvasGeometry? _cachedDropletGeom;
    private CanvasGeometry? _cachedOutsideDropletClip;
    private GlassRoundedRect _cachedHeroClipRect;
    private GlassRoundedRect _cachedDropletClipRect;

    private bool _isActive;
    private bool _isDark;
    private bool _liveRefraction = true;
    private bool _showPreviewWallpaper;
    private bool _isRendering;
    private double _lastTickSec;
    private bool _disposed;
    private bool _isDynamicIslandDocked;
    private bool _isModalBlocked;

    // Displayed session state
    private string _windowTitle = AppSettings.DefaultWindowTitle;
    private string _displayName = RollCallSessionController.InitialDisplayText;
    private bool _isEmptyPool;
    private SessionActionButtonState _actionState = SessionActionButtonState.Ready;
    private string _strikeLabel = "划掉";
    private string _prevStrikeLabel = "划掉";
    private double _strikeLabelAnimT = 1.0;
    private bool _canStrike;
    private bool _canReset;
    private bool _autoExcludeEnabled;
    private bool _alwaysOnTop = true;
    private bool _hasAvailableUpdate;
    private string? _statusHint;

    // 60-120fps strikeout animation state
    private bool _strikeAnimActive;
    private double _strikeAnimElapsed;
    private bool _strikeAnimCommitted;
    private string _strikeAnimNextDisplay = string.Empty;
    private bool _strikeAnimNextIsEmpty;
    private Action? _strikeAnimCommitCallback;
    private double _strikeLineProgress;
    private double _strikeTextOpacity = 1.0;

    // 360-deg reset arc spin & keyboard press pulse
    private double _resetSpinT = 1.0;
    private double _primaryPulseRemainingSec;

    // Hover glass tooltip state
    private LiquidGlassHitPart _tooltipPendingPart = LiquidGlassHitPart.Gap;
    private LiquidGlassHitPart _tooltipVisiblePart = LiquidGlassHitPart.Gap;
    private string? _tooltipVisibleText;

    // Pointer / drag state
    private double _pointerX = -1000.0;
    private double _pointerY = -1000.0;
    private bool _pointerInside;
    private LiquidGlassHitPart _hoveredPart = LiquidGlassHitPart.Gap;
    private LiquidGlassHitPart _pressedPart = LiquidGlassHitPart.Gap;
    private Point _pressOrigin;
    private bool _isDraggingWindow;
    private bool _heroDragMoved;

    private LiquidGlassIslandFrame _lastFrame;

    // Events consumed by MainWindow.LiquidGlass.cs
    public event Action? PrimaryClicked;
    public event Action? StrikeClicked;
    public event Action? ResetClicked;
    public event Action? AutoExcludeClicked;
    public event Action? PinClicked;
    public event Action? MinimizeClicked;
    public event Action? CloseClicked;
    public event Action? HeroTapped;
    public event Action? RevealSettled;
    public event Action<bool>? MenuOpenChanged;
    public event Action? DynamicIslandInteractionRequested;

    public bool IsMenuOpen => _menu.HasVisibleCards;
    public bool IsExpanded => _spotlight.Phase != LiquidGlassSpotlightPhase.Idle || _spotlight.ExpandProgress > 0.05;
    public bool IsDynamicIslandDocked => _isDynamicIslandDocked;
    public LiquidGlassSpotlightPhase SpotlightPhase => _spotlight.Phase;
    public bool IsGpuShaderActive => _renderer.IsGpuShaderActive;

    public LiquidGlassFloatingMainPresenter()
    {
        Background = new SolidColorBrush(Colors.Transparent);

        _titleFormat = CreateTextFormat(13.0f, FontWeights.SemiBold, CanvasHorizontalAlignment.Center);
        _heroNameFormat = CreateTextFormat(30.0f, FontWeights.SemiBold, CanvasHorizontalAlignment.Center);
        _neighborNameFormat = CreateTextFormat(21.0f, FontWeights.Medium, CanvasHorizontalAlignment.Center);
        _dropletNameFormat = CreateTextFormat(28.0f, FontWeights.Bold, CanvasHorizontalAlignment.Center);
        _actionFormat = CreateTextFormat(15.0f, FontWeights.SemiBold, CanvasHorizontalAlignment.Center);
        _menuLabelFormat = CreateTextFormat(13.0f, FontWeights.Normal, CanvasHorizontalAlignment.Left);
        _menuDetailFormat = CreateTextFormat(11.5f, FontWeights.Normal, CanvasHorizontalAlignment.Right);
        _islandFormat = CreateTextFormat(12.5f, FontWeights.SemiBold, CanvasHorizontalAlignment.Left);
        _tooltipFormat = CreateTextFormat(11.5f, FontWeights.Medium, CanvasHorizontalAlignment.Center);

        _tooltipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
        _tooltipTimer.Tick += OnTooltipTimerTick;

        _canvas = new CanvasControl
        {
            ClearColor = Colors.Transparent,
            IsHitTestVisible = false
        };
        _canvas.CreateResources += (_, _) => ResetOffscreenResources();
        _canvas.Draw += OnCanvasDraw;
        Children.Add(_canvas);

        _spotlight.RevealSettled += () =>
        {
            if (!_disposed)
            {
                RevealSettled?.Invoke();
            }
        };

        PointerMoved += OnPresenterPointerMoved;
        PointerEntered += (_, e) =>
        {
            _pointerInside = true;
            Point pt = e.GetCurrentPoint(this).Position;
            _pointerX = pt.X;
            _pointerY = pt.Y;
            UpdateHover(pt);
        };
        PointerExited += (_, _) =>
        {
            _pointerInside = false;
            _hoveredPart = LiquidGlassHitPart.Gap;
            HideTooltip();
            if (!_isDraggingWindow)
            {
                ReleaseAllSwells();
            }

            InvalidateCanvas();
        };
        PointerPressed += OnPresenterPointerPressed;
        PointerReleased += OnPresenterPointerReleased;
        PointerCanceled += (_, _) =>
        {
            _pressedPart = LiquidGlassHitPart.Gap;
            _isDraggingWindow = false;
            HideTooltip();
            ReleaseAllSwells();
            InvalidateCanvas();
        };
        RightTapped += (_, e) =>
        {
            if (_isDynamicIslandDocked)
            {
                DynamicIslandInteractionRequested?.Invoke();
                e.Handled = true;
                return;
            }

            Point pt = e.GetPosition(this);
            if (HitTestInteractive(pt))
            {
                HideTooltip();
                ToggleCascadingMenu();
                e.Handled = true;
            }
        };
    }

    internal void AttachHost(Window window, MainWindowMenuBindings menuBindings)
    {
        _hostWindow = window;
        _menuBindings = menuBindings;
        if (_sampler is not null)
        {
            _sampler.BackdropUpdated -= OnSamplerBackdropUpdated;
            _sampler.Dispose();
        }

        _sampler = new DesktopBackdropSampler(window);
        _sampler.BackdropUpdated += OnSamplerBackdropUpdated;
        UpdateSamplerMode();
        InvalidateCanvas();
    }

    public void ApplyTheme(bool isDark, bool liveRefraction)
    {
        _isDark = isDark;
        _liveRefraction = liveRefraction;
        _hasMenuSceneCache = false;
        UpdateSamplerMode();
        InvalidateCanvas();
    }

    public void SetActive(bool active)
    {
        _isActive = active;
        if (!active)
        {
            CloseMenu(animate: false);
            HideTooltip();
            CancelStrikeoutTransition();
            StopLoop();
            _sampler?.SetStationaryPollingActive(false);
            _sampler?.SetCaptureExclusionEnabled(false);
        }
        else
        {
            UpdateSamplerMode();
            _sampler?.TryRefresh(highFrequency: true, force: true);
            InvalidateCanvas();
        }
    }

    public void SetModalBlocked(bool blocked)
    {
        _isModalBlocked = blocked;
        if (blocked)
        {
            HideTooltip();
        }
    }

    public void SetStatusTooltip(string? statusHint)
    {
        _statusHint = string.IsNullOrWhiteSpace(statusHint) ? null : statusHint.Trim();
    }

    public void SetTitle(string title)
    {
        _windowTitle = string.IsNullOrWhiteSpace(title) ? AppSettings.DefaultWindowTitle : title.Trim();
        _hasMenuSceneCache = false;
        InvalidateCanvas();
    }

    public void SetTopBarState(bool autoExclude, bool alwaysOnTop, bool hasUpdate)
    {
        _autoExcludeEnabled = autoExclude;
        _alwaysOnTop = alwaysOnTop;
        _hasAvailableUpdate = hasUpdate;
        _hasMenuSceneCache = false;
        InvalidateCanvas();
    }

    internal void SyncUiState(RollCallUiState state, bool syncDisplay)
    {
        if (syncDisplay)
        {
            _displayName = state.DisplayName;
            _isEmptyPool = state.IsEmptyPool;
        }

        _actionState = state.ActionButtonState;

        string newStrikeLabel = state.TempExcludeButtonText;
        if (!string.Equals(_strikeLabel, newStrikeLabel, StringComparison.Ordinal))
        {
            _prevStrikeLabel = _strikeLabel;
            _strikeLabel = newStrikeLabel;
            if (UiMotion.IsEnabled && _isActive && !_isDynamicIslandDocked)
            {
                _strikeLabelAnimT = 0.0;
                StartLoop();
            }
            else
            {
                _strikeLabelAnimT = 1.0;
            }
        }

        _canStrike = state.CanTempExclude && _spotlight.Phase == LiquidGlassSpotlightPhase.Idle;
        _canReset = state.CanTempReset && _spotlight.Phase == LiquidGlassSpotlightPhase.Idle;
        _hasMenuSceneCache = false;
        InvalidateCanvas();
    }

    public void SetStaticDisplay(string text, bool isEmptyPool)
    {
        _displayName = text;
        _isEmptyPool = isEmptyPool;
        _hasMenuSceneCache = false;
        InvalidateCanvas();
    }

    public void SetStrikeoutVisual(double textOpacity, double lineProgress)
    {
        _strikeTextOpacity = Math.Clamp(textOpacity, 0.0, 1.0);
        _strikeLineProgress = Math.Clamp(lineProgress, 0.0, 1.0);
        InvalidateCanvas();
    }

    /// <summary>
    /// Plays a smooth 60-120fps CompositionTarget.Rendering strikeout choreography
    /// (measured exact text width red strike line -> brief pause -> fade out -> commit -> crisp fade in).
    /// </summary>
    public void PlayStrikeoutTransition(string nextDisplay, bool nextIsEmpty, Action onCommitNextDisplay)
    {
        if (!UiMotion.IsEnabled)
        {
            CancelStrikeoutTransition();
            _displayName = nextDisplay;
            _isEmptyPool = nextIsEmpty;
            onCommitNextDisplay();
            InvalidateCanvas();
            return;
        }

        _strikeAnimActive = true;
        _strikeAnimElapsed = 0.0;
        _strikeAnimCommitted = false;
        _strikeAnimNextDisplay = nextDisplay;
        _strikeAnimNextIsEmpty = nextIsEmpty;
        _strikeAnimCommitCallback = onCommitNextDisplay;
        _strikeLineProgress = 0.0;
        _strikeTextOpacity = 1.0;
        StartLoop();
    }

    public void CancelStrikeoutTransition()
    {
        _strikeAnimActive = false;
        _strikeAnimCommitted = false;
        _strikeAnimCommitCallback = null;
        _strikeLineProgress = 0.0;
        _strikeTextOpacity = 1.0;
        InvalidateCanvas();
    }

    public void PlayResetSpin()
    {
        if (!UiMotion.IsEnabled)
        {
            _resetSpinT = 1.0;
            return;
        }

        _resetSpinT = 0.0;
        StartLoop();
    }

    public void TriggerPrimaryPressPulse()
    {
        if (!UiMotion.IsEnabled || _isDynamicIslandDocked)
        {
            return;
        }

        _primarySwell.Target = 1.0;
        _primaryPulseRemainingSec = 0.115;
        StartLoop();
    }

    public void SetDynamicIslandDocked(bool docked, bool animate = true)
    {
        if (_isDynamicIslandDocked == docked &&
            Math.Abs(_islandDockSpring.Target - (docked ? 1.0 : 0.0)) < 0.001)
        {
            return;
        }

        _isDynamicIslandDocked = docked;
        if (docked)
        {
            CloseMenu(animate: false);
            HideTooltip();
            ReleaseAllSwells();
        }

        double target = docked ? 1.0 : 0.0;
        _islandDockSpring.Target = target;
        if (!animate || !UiMotion.IsEnabled)
        {
            _islandDockSpring.Snap(target);
        }
        else
        {
            StartLoop();
        }

        InvalidateCanvas();
    }

    public void StartSpotlightRolling(IReadOnlyList<string> activePool)
    {
        CloseMenu(animate: false);
        HideTooltip();
        CancelStrikeoutTransition();
        if (_isDynamicIslandDocked)
        {
            SetDynamicIslandDocked(false, animate: false);
        }

        _spotlight.StartRolling(activePool);
        StartLoop();
        InvalidateCanvas();
    }

    public void BeginSpotlightBraking(string winnerName)
    {
        _displayName = winnerName;
        _isEmptyPool = false;
        _spotlight.BeginBraking(winnerName);
        StartLoop();
        InvalidateCanvas();
    }

    public void FastForwardSpotlight()
    {
        if (_spotlight.Phase is LiquidGlassSpotlightPhase.Braking or LiquidGlassSpotlightPhase.Holding)
        {
            _spotlight.FastForwardReveal(holdSeconds: 0.14);
            StartLoop();
            InvalidateCanvas();
        }
    }

    public void ResetSpotlightToIdle(string displayName, bool isEmptyPool)
    {
        _displayName = displayName;
        _isEmptyPool = isEmptyPool;
        CancelStrikeoutTransition();
        _spotlight.ResetToIdle(displayName);
        _hasMenuSceneCache = false;
        InvalidateCanvas();
    }

    public void ToggleCascadingMenu()
    {
        if (_menu.IsOpen)
        {
            CloseMenu(animate: true);
        }
        else
        {
            OpenRootMenu(animate: UiMotion.IsEnabled);
        }
    }

    public void CloseMenu(bool animate)
    {
        if (!_menu.HasVisibleCards)
        {
            return;
        }

        _menu.Close(animate);
        if (animate && UiMotion.IsEnabled)
        {
            StartLoop();
        }
        else
        {
            _menuLayoutsScratch.Clear();
            ReleaseMenuOffscreenTargets();
            MenuOpenChanged?.Invoke(false);
        }

        InvalidateCanvas();
    }

    /// <summary>
    /// Full keyboard navigation for the cascading Liquid Glass menu (Up/Down/Left/Right/Enter/Space/Esc).
    /// Returns true if the menu consumed the key event.
    /// </summary>
    public bool HandleKeyDown(VirtualKey key)
    {
        if (!_menu.IsOpen)
        {
            return false;
        }

        switch (key)
        {
            case VirtualKey.Down:
                if (_menu.MoveSelection(1))
                {
                    InvalidateCanvas();
                }

                return true;

            case VirtualKey.Up:
                if (_menu.MoveSelection(-1))
                {
                    InvalidateCanvas();
                }

                return true;

            case VirtualKey.Right:
                if (_menu.TryOpenSelectedSubmenu(BuildSubmenuItems, widthDip: 178.0, animate: UiMotion.IsEnabled))
                {
                    StartLoop();
                    InvalidateCanvas();
                }

                return true;

            case VirtualKey.Left:
                if (_menu.Depth > 1)
                {
                    _menu.PopSubmenu(animate: UiMotion.IsEnabled);
                    StartLoop();
                    InvalidateCanvas();
                }

                return true;

            case VirtualKey.Escape:
                if (_menu.Depth > 1)
                {
                    _menu.PopSubmenu(animate: UiMotion.IsEnabled);
                    StartLoop();
                    InvalidateCanvas();
                }
                else
                {
                    CloseMenu(animate: true);
                }

                return true;

            case VirtualKey.Enter:
            case VirtualKey.Space:
            {
                LiquidGlassMenuEntry? entry = _menu.GetSelectedEntry(out int cardIdx, out int rowIdx);
                if (entry is not null)
                {
                    ExecuteMenuEntry(entry, cardIdx, rowIdx);
                }

                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>
    /// Exact SDF hit test used by TransparentWindowHelper event-driven dynamic gap click-through:
    /// short-circuits on drag/menu/modal, delegates to Top Dynamic Island when docked,
    /// otherwise returns true only over floating capsules (false in transparent air between capsules).
    /// </summary>
    public bool HitTestInteractive(Point dipPoint)
    {
        if (_isDraggingWindow || _isModalBlocked || _menu.HasVisibleCards)
        {
            return true;
        }

        double w = ActualWidth > 10.0 ? ActualWidth : UiStyleWindowMetrics.MainLiquidGlassCompact.Width;
        double h = ActualHeight > 10.0 ? ActualHeight : UiStyleWindowMetrics.MainLiquidGlassCompact.Height;

        if (_isDynamicIslandDocked || _islandDockSpring.Value > 0.55)
        {
            return LiquidGlassIslandLayout.HitTestDockedDynamicIsland(
                w,
                dipPoint.X,
                dipPoint.Y,
                topOriginOffsetY: UiStyleWindowMetrics.LiquidGlassShadowMarginDip);
        }

        LiquidGlassIslandFrame frame = LiquidGlassIslandLayout.Compute(
            w,
            h,
            _spotlight.ExpandProgress,
            topOriginOffsetY: UiStyleWindowMetrics.LiquidGlassShadowMarginDip);

        int menuCount = _menuLayoutsScratch.Count;
        GlassRoundedRect[]? menuRects = null;
        if (menuCount > 0)
        {
            if (_menuRectsScratch.Length < menuCount)
            {
                _menuRectsScratch = new GlassRoundedRect[menuCount];
            }

            for (int i = 0; i < menuCount; i++)
            {
                _menuRectsScratch[i] = _menuLayoutsScratch[i].Rect;
            }

            menuRects = _menuRectsScratch;
        }

        return LiquidGlassIslandLayout.HitTestFloatingIslands(
            frame,
            dipPoint.X,
            dipPoint.Y,
            menuOpen: _menu.HasVisibleCards,
            isDragging: _isDraggingWindow,
            activeMenuRects: menuRects);
    }

    public void RefreshBackdrop()
    {
        if (!_disposed)
        {
            _hasMenuSceneCache = false;
            _sampler?.TryRefresh(highFrequency: true, force: true);
            InvalidateCanvas();
        }
    }

    public void Cleanup()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _tooltipTimer.Stop();
        _tooltipTimer.Tick -= OnTooltipTimerTick;
        StopLoop();
        if (_sampler is not null)
        {
            _sampler.BackdropUpdated -= OnSamplerBackdropUpdated;
            _sampler.Dispose();
            _sampler = null;
        }

        ResetOffscreenResources();
        _renderer.Dispose();

        _titleFormat.Dispose();
        _heroNameFormat.Dispose();
        _neighborNameFormat.Dispose();
        _dropletNameFormat.Dispose();
        _actionFormat.Dispose();
        _menuLabelFormat.Dispose();
        _menuDetailFormat.Dispose();
        _islandFormat.Dispose();
        _tooltipFormat.Dispose();
        _strokeStyle.Dispose();

        _canvas.Draw -= OnCanvasDraw;
        _canvas.RemoveFromVisualTree();
    }

    public void SetPreviewWallpaper(bool enabled)
    {
        _showPreviewWallpaper = enabled;
        _hasMenuSceneCache = false;
        UpdateSamplerMode();
        InvalidateCanvas();
    }

#if INCLUDE_CI_TOOLS
    public void SnapPreviewIdle(string displayName, bool isDark, bool autoExclude = false, bool pinned = true)
    {
        _isDark = isDark;
        _autoExcludeEnabled = autoExclude;
        _alwaysOnTop = pinned;
        _displayName = displayName;
        _isEmptyPool = false;
        _actionState = SessionActionButtonState.Ready;
        _strikeLabel = "划掉";
        _strikeLabelAnimT = 1.0;
        _canStrike = displayName != RollCallSessionController.InitialDisplayText;
        _canReset = false;
        _strikeLineProgress = 0.0;
        _strikeTextOpacity = 1.0;
        _isDynamicIslandDocked = false;
        _islandDockSpring.Snap(0.0);
        _menu.Close(animate: false);
        _menuLayoutsScratch.Clear();
        _spotlight.ResetToIdle(displayName);
        HideTooltip();
        StopLoop();
        _hasMenuSceneCache = false;
        InvalidateCanvas();
    }

    public void SnapPreviewSpotlightRolling(IReadOnlyList<string> roster, string centerName, bool isDark)
    {
        _isDark = isDark;
        _displayName = centerName;
        _isEmptyPool = false;
        _actionState = SessionActionButtonState.Rolling;
        _strikeLabel = "划掉";
        _strikeLabelAnimT = 1.0;
        _canStrike = false;
        _canReset = false;
        _isDynamicIslandDocked = false;
        _islandDockSpring.Snap(0.0);
        _menu.Close(animate: false);
        _menuLayoutsScratch.Clear();
        _spotlight.SnapPreviewRolling(roster, centerName);
        HideTooltip();
        StopLoop();
        _hasMenuSceneCache = false;
        InvalidateCanvas();
    }

    public void SnapPreviewCascadingMenu(string openSubmenuKey = "style")
    {
        _isDark = false;
        _isDynamicIslandDocked = false;
        _islandDockSpring.Snap(0.0);
        _spotlight.ResetToIdle("苏玉婷");
        _displayName = "苏玉婷";
        _actionState = SessionActionButtonState.Ready;
        _canStrike = true;
        OpenRootMenu(animate: false);
        if (_menu.Stack.Count > 0)
        {
            int rowIdx = FindSubmenuRowIndex(_menu.Stack[0], openSubmenuKey);
            if (rowIdx >= 0)
            {
                _menu.PushSubmenu(openSubmenuKey, BuildSubmenuItems(openSubmenuKey), rowIdx, widthDip: 178.0, animate: false);
            }
        }

        HideTooltip();
        StopLoop();
        _hasMenuSceneCache = false;
        InvalidateCanvas();
    }

    public void SnapPreviewDynamicIsland(string displayName, bool isDark)
    {
        _isDark = isDark;
        _displayName = displayName;
        _isEmptyPool = false;
        _isDynamicIslandDocked = true;
        _islandDockSpring.Snap(1.0);
        _menu.Close(animate: false);
        _menuLayoutsScratch.Clear();
        _spotlight.ResetToIdle(displayName);
        HideTooltip();
        StopLoop();
        _hasMenuSceneCache = false;
        InvalidateCanvas();
    }
#endif

    // =========================================================================
    // Cascading Menu Construction & Execution
    // =========================================================================

    private void OpenRootMenu(bool animate)
    {
        HideTooltip();
        LiquidGlassMenuEntry[] rootItems = BuildRootMenuItems();
        _menu.OpenRoot(rootItems, widthDip: 216.0, animate: animate);
        _hasMenuSceneCache = false;
        MenuOpenChanged?.Invoke(true);
        if (animate && UiMotion.IsEnabled)
        {
            StartLoop();
        }

        InvalidateCanvas();
    }

    private LiquidGlassMenuEntry[] BuildRootMenuItems()
    {
        var list = new List<LiquidGlassMenuEntry>(18);
        UpdateReleaseInfo? update = _menuBindings?.GetAvailableUpdate();
        if (update is not null)
        {
            list.Add(new LiquidGlassMenuEntry("update_banner", $"发现新版本 {update.TagName}", IsAccent: true));
            list.Add(new LiquidGlassMenuEntry("sep_upd", string.Empty, IsSeparator: true));
        }

        bool liveRefract = _menuBindings?.IsLiquidGlassDesktopRefractionEnabled() ?? _liveRefraction;
        bool autoExclude = _menuBindings?.IsDrawAndExcludeEnabled() ?? _autoExcludeEnabled;
        bool alwaysOnTop = _menuBindings?.IsAlwaysOnTop() ?? _alwaysOnTop;
        AppUiStyle curStyle = _menuBindings?.GetCurrentUiStyle() ?? AppUiStyle.LiquidGlass;
        ElementTheme curTheme = _menuBindings?.GetCurrentTheme() ?? ElementTheme.Default;

        list.Add(new LiquidGlassMenuEntry("refract", "桌面 58dp 实时折射", IsChecked: liveRefract));
        list.Add(new LiquidGlassMenuEntry("sep1", string.Empty, IsSeparator: true));
        list.Add(new LiquidGlassMenuEntry("style", "界面风格", Detail: UiStyleHelper.GetStyleShortName(curStyle), HasSubmenu: true, SubmenuKey: "style"));
        list.Add(new LiquidGlassMenuEntry("theme", "外观主题", Detail: GetThemeLabel(curTheme), HasSubmenu: true, SubmenuKey: "theme"));
        list.Add(new LiquidGlassMenuEntry("sep2", string.Empty, IsSeparator: true));
        list.Add(new LiquidGlassMenuEntry("roster", "名册管理...", Detail: "Ctrl+M"));
        list.Add(new LiquidGlassMenuEntry("leaderboard", "点名排行榜...", Detail: "Ctrl+R"));
        list.Add(new LiquidGlassMenuEntry("title", "修改标题...", Detail: "Ctrl+T"));
        list.Add(new LiquidGlassMenuEntry("sep3", string.Empty, IsSeparator: true));
        list.Add(new LiquidGlassMenuEntry("auto_exclude", "抽一个划掉一个", IsChecked: autoExclude));
        list.Add(new LiquidGlassMenuEntry("pin", "窗口始终置顶", Detail: "Alt+P", IsChecked: alwaysOnTop));
        list.Add(new LiquidGlassMenuEntry("autohide", "贴边自动隐藏", IsChecked: _menuBindings?.IsEdgeAutoHideEnabled() ?? true));
        list.Add(new LiquidGlassMenuEntry("anim", "抽取动效", IsChecked: _menuBindings?.IsReelAnimationEnabled() ?? true));
        list.Add(new LiquidGlassMenuEntry("sep4", string.Empty, IsSeparator: true));
        list.Add(new LiquidGlassMenuEntry("check_update", $"检查更新... (v{_menuBindings?.AppVersion ?? "4.0.0"})"));
        list.Add(new LiquidGlassMenuEntry("homepage", "作者 GitHub"));
        return list.ToArray();
    }

    private LiquidGlassMenuEntry[] BuildSubmenuItems(string key)
    {
        if (key == "style")
        {
            AppUiStyle cur = _menuBindings?.GetCurrentUiStyle() ?? AppUiStyle.LiquidGlass;
            return new[]
            {
                new LiquidGlassMenuEntry("style_winui", "Windows 11 (Fluent)", IsChecked: cur == AppUiStyle.WinUI),
                new LiquidGlassMenuEntry("style_md3", "Android Material 3", IsChecked: cur == AppUiStyle.Material3),
                new LiquidGlassMenuEntry("style_lg", "Apple 液态玻璃", IsChecked: cur == AppUiStyle.LiquidGlass)
            };
        }

        if (key == "theme")
        {
            ElementTheme cur = _menuBindings?.GetCurrentTheme() ?? ElementTheme.Default;
            return new[]
            {
                new LiquidGlassMenuEntry("theme_default", "跟随系统", IsChecked: cur == ElementTheme.Default),
                new LiquidGlassMenuEntry("theme_light", "浅色", IsChecked: cur == ElementTheme.Light),
                new LiquidGlassMenuEntry("theme_dark", "深色", IsChecked: cur == ElementTheme.Dark)
            };
        }

        return Array.Empty<LiquidGlassMenuEntry>();
    }

    private void ExecuteMenuEntry(LiquidGlassMenuEntry entry, int cardIndex, int rowIndex)
    {
        if (entry.HasSubmenu && !string.IsNullOrEmpty(entry.SubmenuKey))
        {
            _menu.PushSubmenu(entry.SubmenuKey, BuildSubmenuItems(entry.SubmenuKey), rowIndex, widthDip: 178.0, animate: UiMotion.IsEnabled);
            StartLoop();
            InvalidateCanvas();
            return;
        }

        CloseMenu(animate: false);
        if (_menuBindings is null)
        {
            return;
        }

        switch (entry.Id)
        {
            case "update_banner":
                _menuBindings.OnNewUpdateBanner(this, new RoutedEventArgs());
                break;
            case "refract":
                _menuBindings.OnSetLiquidGlassDesktopRefraction(!_menuBindings.IsLiquidGlassDesktopRefractionEnabled());
                break;
            case "roster":
                _menuBindings.OnManageRoster(this, new RoutedEventArgs());
                break;
            case "leaderboard":
                _menuBindings.OnLeaderboard(this, new RoutedEventArgs());
                break;
            case "title":
                _menuBindings.OnChangeTitle(this, new RoutedEventArgs());
                break;
            case "auto_exclude":
                _menuBindings.OnSetAutoExcludeMode(!_menuBindings.IsDrawAndExcludeEnabled());
                break;
            case "pin":
                _menuBindings.OnTogglePin(this, new RoutedEventArgs());
                break;
            case "autohide":
                _menuBindings.OnSetAutoHideEnabled(!_menuBindings.IsEdgeAutoHideEnabled());
                break;
            case "anim":
                _menuBindings.OnSetReelAnimationEnabled(!_menuBindings.IsReelAnimationEnabled());
                break;
            case "check_update":
                _menuBindings.OnCheckUpdate(this, new RoutedEventArgs());
                break;
            case "homepage":
                _menuBindings.OnHomepage(this, new RoutedEventArgs());
                break;
            case "style_winui":
                _menuBindings.OnSelectUiStyle(AppUiStyle.WinUI);
                break;
            case "style_md3":
                _menuBindings.OnSelectUiStyle(AppUiStyle.Material3);
                break;
            case "style_lg":
                _menuBindings.OnSelectUiStyle(AppUiStyle.LiquidGlass);
                break;
            case "theme_default":
                InvokeThemeSelect(ElementTheme.Default);
                break;
            case "theme_light":
                InvokeThemeSelect(ElementTheme.Light);
                break;
            case "theme_dark":
                InvokeThemeSelect(ElementTheme.Dark);
                break;
        }
    }

    private void InvokeThemeSelect(ElementTheme theme)
    {
        if (_menuBindings is null) return;
        var dummy = new RadioMenuFlyoutItem { Tag = theme };
        _menuBindings.OnSelectTheme(dummy, new RoutedEventArgs());
    }

    private static int FindSubmenuRowIndex(LiquidGlassMenuCardState card, string subKey)
    {
        for (int i = 0; i < card.Items.Count; i++)
        {
            if (string.Equals(card.Items[i].SubmenuKey, subKey, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static string GetThemeLabel(ElementTheme theme) => theme switch
    {
        ElementTheme.Light => "浅色",
        ElementTheme.Dark => "深色",
        _ => "跟随系统"
    };

    // =========================================================================
    // Hover Glass Pill Tooltip (0Hz idle; 380ms one-shot timer on hover)
    // =========================================================================

    private void OnTooltipTimerTick(object? sender, object e)
    {
        _tooltipTimer.Stop();
        if (_disposed || !_pointerInside || _menu.HasVisibleCards || _isDynamicIslandDocked || _isDraggingWindow || _pressedPart != LiquidGlassHitPart.Gap)
        {
            return;
        }

        if (_tooltipPendingPart == _hoveredPart && _hoveredPart != LiquidGlassHitPart.Gap)
        {
            string? text = GetTooltipTextForPart(_hoveredPart);
            if (!string.IsNullOrEmpty(text))
            {
                _tooltipVisiblePart = _hoveredPart;
                _tooltipVisibleText = text;
                InvalidateCanvas();
            }
        }
    }

    private void UpdateTooltipHover(LiquidGlassHitPart part)
    {
        if (part == LiquidGlassHitPart.Gap || _menu.HasVisibleCards || _isDynamicIslandDocked || _isDraggingWindow)
        {
            HideTooltip();
            return;
        }

        if (part == _tooltipVisiblePart && !string.IsNullOrEmpty(_tooltipVisibleText))
        {
            return;
        }

        if (part != _tooltipPendingPart)
        {
            bool hadVisible = _tooltipVisibleText is not null;
            _tooltipVisiblePart = LiquidGlassHitPart.Gap;
            _tooltipVisibleText = null;
            _tooltipPendingPart = part;
            _tooltipTimer.Stop();
            _tooltipTimer.Start();
            if (hadVisible)
            {
                InvalidateCanvas();
            }
        }
    }

    private void HideTooltip()
    {
        _tooltipTimer.Stop();
        _tooltipPendingPart = LiquidGlassHitPart.Gap;
        if (_tooltipVisibleText is not null)
        {
            _tooltipVisiblePart = LiquidGlassHitPart.Gap;
            _tooltipVisibleText = null;
            InvalidateCanvas();
        }
    }

    private string? GetTooltipTextForPart(LiquidGlassHitPart part) => part switch
    {
        LiquidGlassHitPart.TitlePill => !string.IsNullOrEmpty(_statusHint) ? _statusHint : "拖动窗口位置",
        LiquidGlassHitPart.AutoExcludeButton => _autoExcludeEnabled ? "抽一个划掉一个：已开启" : "抽一个划掉一个：已关闭",
        LiquidGlassHitPart.PinButton => _alwaysOnTop ? "窗口始终置顶：已开启 (Alt+P)" : "窗口始终置顶：已关闭 (Alt+P)",
        LiquidGlassHitPart.MoreCircle => _hasAvailableUpdate
            ? "更多选项 · 发现新版本"
            : (!string.IsNullOrEmpty(_statusHint) ? $"更多 · {_statusHint}" : "更多选项与风格切换"),
        LiquidGlassHitPart.MinimizeButton => "最小化",
        LiquidGlassHitPart.CloseButton => "关闭",
        LiquidGlassHitPart.HeroPill => "拖动窗口 · 点击主按钮或按 Space 抽人",
        LiquidGlassHitPart.PrimaryPill => _actionState == SessionActionButtonState.Rolling ? "停止抽取 (Space)" : "开始点名 (Space)",
        LiquidGlassHitPart.StrikePill => _canStrike ? "本轮暂时划掉该名字" : "暂无可划掉对象",
        LiquidGlassHitPart.ResetCircle => _canReset ? "重置本轮已划掉名单" : "暂无已划掉记录",
        _ => null
    };

    // =========================================================================
    // Pointer Interaction, Drag Handles & Independent PressSwell
    // =========================================================================

    private void OnPresenterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        Point pt = e.GetCurrentPoint(this).Position;
        _pointerX = pt.X;
        _pointerY = pt.Y;
        _pointerInside = true;

        if (_isDynamicIslandDocked)
        {
            double w = ActualWidth > 10.0 ? ActualWidth : UiStyleWindowMetrics.MainLiquidGlassCompact.Width;
            if (LiquidGlassIslandLayout.HitTestDockedDynamicIsland(w, pt.X, pt.Y, UiStyleWindowMetrics.LiquidGlassShadowMarginDip))
            {
                DynamicIslandInteractionRequested?.Invoke();
            }

            return;
        }

        // Dragging on TitlePill or HeroPill triggers native Win32 caption drag seamlessly
        if ((_pressedPart == LiquidGlassHitPart.TitlePill || _pressedPart == LiquidGlassHitPart.HeroPill) &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            _hostWindow is not null)
        {
            double dx = pt.X - _pressOrigin.X;
            double dy = pt.Y - _pressOrigin.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist >= 4.0)
            {
                HideTooltip();
                _heroDragMoved = true;
                _isDraggingWindow = true;
                _pressedPart = LiquidGlassHitPart.Gap;
                ReleasePointerCaptures();
                TransparentWindowHelper.BeginDragWindow(_hostWindow);
                _isDraggingWindow = false;
                RefreshBackdrop();
                return;
            }
        }

        UpdateHover(pt);
    }

    private void UpdateHover(Point pt)
    {
        if (_isDynamicIslandDocked)
        {
            return;
        }

        if (_menu.HasVisibleCards && _menuLayoutsScratch.Count > 0)
        {
            bool changed = false;
            bool hitSub = false;
            for (int c = _menuLayoutsScratch.Count - 1; c >= 0; c--)
            {
                int row = LiquidGlassMenuPhysics.HitTestRowIndex(_menuLayoutsScratch[c], pt.X, pt.Y);
                if (_menuLayoutsScratch[c].Card.HoveredItemIndex != row)
                {
                    _menuLayoutsScratch[c].Card.HoveredItemIndex = row;
                    changed = true;
                }

                if (c > 0 && _menuLayoutsScratch[c].Rect.ContainsPoint(pt.X, pt.Y))
                {
                    hitSub = true;
                }

                if (c == 0 && !hitSub && row >= 0 && row < _menuLayoutsScratch[0].Card.Items.Count)
                {
                    LiquidGlassMenuEntry entry = _menuLayoutsScratch[0].Card.Items[row];
                    if (entry.HasSubmenu && !string.IsNullOrEmpty(entry.SubmenuKey))
                    {
                        if (_menu.Stack.Count < 2 || _menu.Stack[1].Key != entry.SubmenuKey)
                        {
                            _menu.PushSubmenu(entry.SubmenuKey, BuildSubmenuItems(entry.SubmenuKey), row, widthDip: 178.0, animate: UiMotion.IsEnabled);
                            StartLoop();
                            changed = true;
                        }
                    }
                    else if (_menu.Depth > 1)
                    {
                        _menu.PopSubmenu(animate: UiMotion.IsEnabled);
                        StartLoop();
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                InvalidateCanvas();
            }

            return;
        }

        LiquidGlassHitPart hit = LiquidGlassIslandLayout.HitTestPart(_lastFrame, pt.X, pt.Y);
        UpdateTooltipHover(hit);
        if (hit != _hoveredPart || hit != LiquidGlassHitPart.Gap)
        {
            _hoveredPart = hit;
            InvalidateCanvas();
        }
    }

    private void OnPresenterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        HideTooltip();
        Point pt = e.GetCurrentPoint(this).Position;
        _pointerX = pt.X;
        _pointerY = pt.Y;
        _pressOrigin = pt;
        _heroDragMoved = false;

        if (_isDynamicIslandDocked)
        {
            DynamicIslandInteractionRequested?.Invoke();
            e.Handled = true;
            return;
        }

        // Handle clicks while cascading menu is open
        if (_menu.HasVisibleCards && _menuLayoutsScratch.Count > 0)
        {
            for (int c = _menuLayoutsScratch.Count - 1; c >= 0; c--)
            {
                int row = LiquidGlassMenuPhysics.HitTestRowIndex(_menuLayoutsScratch[c], pt.X, pt.Y);
                if (row >= 0)
                {
                    ExecuteMenuEntry(_menuLayoutsScratch[c].Card.Items[row], c, row);
                    e.Handled = true;
                    return;
                }

                if (_menuLayoutsScratch[c].Rect.ContainsPoint(pt.X, pt.Y))
                {
                    e.Handled = true;
                    return;
                }
            }

            CloseMenu(animate: true);
            e.Handled = true;
            return;
        }

        LiquidGlassHitPart part = LiquidGlassIslandLayout.HitTestPart(_lastFrame, pt.X, pt.Y);
        _pressedPart = part;

        if (part == LiquidGlassHitPart.TitlePill && _hostWindow is not null)
        {
            _isDraggingWindow = true;
            _pressedPart = LiquidGlassHitPart.Gap;
            TransparentWindowHelper.BeginDragWindow(_hostWindow);
            _isDraggingWindow = false;
            RefreshBackdrop();
            e.Handled = true;
            return;
        }

        if (part == LiquidGlassHitPart.Gap)
        {
            return;
        }

        CapturePointer(e.Pointer);
        SetSwellForPart(part, 1.0);
        e.Handled = true;
    }

    private void OnPresenterPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedPart == LiquidGlassHitPart.Gap)
        {
            return;
        }

        LiquidGlassHitPart released = _pressedPart;
        _pressedPart = LiquidGlassHitPart.Gap;
        ReleasePointerCapture(e.Pointer);
        ReleaseAllSwells();

        Point pt = e.GetCurrentPoint(this).Position;
        LiquidGlassHitPart hitNow = LiquidGlassIslandLayout.HitTestPart(_lastFrame, pt.X, pt.Y);

        if (released == LiquidGlassHitPart.HeroPill)
        {
            if (!_heroDragMoved && hitNow == LiquidGlassHitPart.HeroPill)
            {
                HeroTapped?.Invoke();
            }

            e.Handled = true;
            return;
        }

        if (hitNow == released)
        {
            switch (released)
            {
                case LiquidGlassHitPart.AutoExcludeButton:
                    AutoExcludeClicked?.Invoke();
                    break;
                case LiquidGlassHitPart.PinButton:
                    PinClicked?.Invoke();
                    break;
                case LiquidGlassHitPart.MoreCircle:
                    ToggleCascadingMenu();
                    break;
                case LiquidGlassHitPart.MinimizeButton:
                    MinimizeClicked?.Invoke();
                    break;
                case LiquidGlassHitPart.CloseButton:
                    CloseClicked?.Invoke();
                    break;
                case LiquidGlassHitPart.PrimaryPill:
                    PrimaryClicked?.Invoke();
                    break;
                case LiquidGlassHitPart.StrikePill:
                    if (_canStrike) StrikeClicked?.Invoke();
                    break;
                case LiquidGlassHitPart.ResetCircle:
                    if (_canReset)
                    {
                        PlayResetSpin();
                        ResetClicked?.Invoke();
                    }

                    break;
            }
        }

        e.Handled = true;
    }

    private void SetSwellForPart(LiquidGlassHitPart part, double target)
    {
        LiquidGlassSpring? spring = part switch
        {
            LiquidGlassHitPart.AutoExcludeButton or LiquidGlassHitPart.PinButton => _toggleSwell,
            LiquidGlassHitPart.MoreCircle => _moreSwell,
            LiquidGlassHitPart.MinimizeButton or LiquidGlassHitPart.CloseButton => _winCtrlSwell,
            LiquidGlassHitPart.PrimaryPill => _primarySwell,
            LiquidGlassHitPart.StrikePill => _canStrike ? _strikeSwell : null,
            LiquidGlassHitPart.ResetCircle => _canReset ? _resetSwell : null,
            _ => null
        };

        if (spring is null)
        {
            return;
        }

        spring.Target = target;
        if (UiMotion.IsEnabled)
        {
            StartLoop();
        }
        else
        {
            spring.Snap(target);
            InvalidateCanvas();
        }
    }

    private void ReleaseAllSwells()
    {
        _toggleSwell.Target = 0.0;
        _moreSwell.Target = 0.0;
        _winCtrlSwell.Target = 0.0;
        _primarySwell.Target = 0.0;
        _strikeSwell.Target = 0.0;
        _resetSwell.Target = 0.0;
        if (UiMotion.IsEnabled && HasActiveSprings())
        {
            StartLoop();
        }
    }

    private bool HasActiveSprings() =>
        !_toggleSwell.IsSettled() ||
        !_moreSwell.IsSettled() ||
        !_winCtrlSwell.IsSettled() ||
        !_primarySwell.IsSettled() ||
        !_strikeSwell.IsSettled() ||
        !_resetSwell.IsSettled() ||
        !_islandDockSpring.IsSettled() ||
        _primaryPulseRemainingSec > 0.0 ||
        _strikeAnimActive ||
        _strikeLabelAnimT < 1.0 ||
        _resetSpinT < 1.0;

    private void UpdateSamplerMode()
    {
        if (_sampler is null)
        {
            return;
        }

        bool live = _isActive && _liveRefraction && !_showPreviewWallpaper;
        _sampler.SetCaptureExclusionEnabled(live);
        _sampler.SetStationaryPollingActive(live);
    }

    private void OnSamplerBackdropUpdated()
    {
        if (_disposed || !_isActive)
        {
            return;
        }

        DispatcherQueue?.TryEnqueue(() =>
        {
            if (!_disposed && _isActive)
            {
                _hasMenuSceneCache = false;
                InvalidateCanvas();
            }
        });
    }

    // =========================================================================
    // 60-120fps Render Loop (Zero Idle Cost)
    // =========================================================================

    private void StartLoop()
    {
        if (_isRendering || _disposed)
        {
            return;
        }

        _clock.Restart();
        _lastTickSec = 0.0;
        _isRendering = true;
        CompositionTarget.Rendering += OnRenderTick;
    }

    private void StopLoop()
    {
        if (!_isRendering)
        {
            return;
        }

        CompositionTarget.Rendering -= OnRenderTick;
        _isRendering = false;
    }

    private void OnRenderTick(object? sender, object e)
    {
        if (_disposed)
        {
            StopLoop();
            return;
        }

        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTickSec, 0.001, 0.025);
        _lastTickSec = now;

        if (_primaryPulseRemainingSec > 0.0)
        {
            _primaryPulseRemainingSec -= dt;
            if (_primaryPulseRemainingSec <= 0.0)
            {
                _primaryPulseRemainingSec = 0.0;
                if (_pressedPart != LiquidGlassHitPart.PrimaryPill)
                {
                    _primarySwell.Target = 0.0;
                }
            }
        }

        if (_strikeAnimActive)
        {
            StepStrikeoutAnimation(dt);
        }

        if (_strikeLabelAnimT < 1.0)
        {
            _strikeLabelAnimT = Math.Min(1.0, _strikeLabelAnimT + dt / 0.22);
        }

        if (_resetSpinT < 1.0)
        {
            _resetSpinT = Math.Min(1.0, _resetSpinT + dt / 0.44);
        }

        bool menuWasVisible = _menu.HasVisibleCards;
        _spotlight.Step(dt);
        _menu.Step(dt);
        _toggleSwell.Step(dt);
        _moreSwell.Step(dt);
        _winCtrlSwell.Step(dt);
        _primarySwell.Step(dt);
        _strikeSwell.Step(dt);
        _resetSwell.Step(dt);
        _islandDockSpring.Step(dt);

        if (menuWasVisible && !_menu.HasVisibleCards)
        {
            _menuLayoutsScratch.Clear();
            ReleaseMenuOffscreenTargets();
            MenuOpenChanged?.Invoke(false);
        }

        InvalidateCanvas();

        if (!_spotlight.IsAnimating && !_menu.IsAnimating && !HasActiveSprings())
        {
            StopLoop();
        }
    }

    private void StepStrikeoutAnimation(double dt)
    {
        _strikeAnimElapsed += dt;
        const double stage1End = 0.22; // Draw red strike line + dim text
        const double holdEnd = 0.38;   // Brief readable hold
        const double stage2End = 0.52; // Fade out struck name
        const double stage3End = 0.68; // Crisp fade in next display

        if (_strikeAnimElapsed <= stage1End)
        {
            double t = LiquidGlassSpring.Clamp01(_strikeAnimElapsed / stage1End);
            double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
            _strikeLineProgress = ease;
            _strikeTextOpacity = 1.0 - 0.52 * ease;
        }
        else if (_strikeAnimElapsed <= holdEnd)
        {
            _strikeLineProgress = 1.0;
            _strikeTextOpacity = 0.48;
        }
        else if (_strikeAnimElapsed <= stage2End)
        {
            double t = LiquidGlassSpring.Clamp01((_strikeAnimElapsed - holdEnd) / (stage2End - holdEnd));
            _strikeTextOpacity = 0.48 * (1.0 - t);
            _strikeLineProgress = 1.0 - t;
        }
        else
        {
            if (!_strikeAnimCommitted)
            {
                _strikeAnimCommitted = true;
                _displayName = _strikeAnimNextDisplay;
                _isEmptyPool = _strikeAnimNextIsEmpty;
                Action? cb = _strikeAnimCommitCallback;
                _strikeAnimCommitCallback = null;
                cb?.Invoke();
            }

            if (_strikeAnimElapsed <= stage3End)
            {
                double t = LiquidGlassSpring.Clamp01((_strikeAnimElapsed - stage2End) / (stage3End - stage2End));
                _strikeLineProgress = 0.0;
                _strikeTextOpacity = 1.0 - Math.Pow(1.0 - t, 2.5);
            }
            else
            {
                _strikeLineProgress = 0.0;
                _strikeTextOpacity = 1.0;
                _strikeAnimActive = false;
            }
        }
    }

    private void InvalidateCanvas()
    {
        if (!_disposed)
        {
            _canvas.Invalidate();
        }
    }

    private void ResetOffscreenResources()
    {
        _renderer.ResetDeviceResources();
        _lensCompositeTarget?.Dispose();
        _lensCompositeTarget = null;
        _lensW = 0;
        _lensH = 0;

        ReleaseMenuOffscreenTargets();

        _playTriangleGeom?.Dispose();
        _playTriangleGeom = null;
        _resetArcGeom?.Dispose();
        _resetArcGeom = null;
        DisposeDropletClipCache();
    }

    private void ReleaseMenuOffscreenTargets()
    {
        _islandsOnlyTarget?.Dispose();
        _islandsOnlyTarget = null;
        _menuBackdropTarget?.Dispose();
        _menuBackdropTarget = null;
        _menuBlurredTarget?.Dispose();
        _menuBlurredTarget = null;
        _menuOffscreenW = 0;
        _menuOffscreenH = 0;
        _hasMenuSceneCache = false;
    }

    private void DisposeDropletClipCache()
    {
        _cachedHeroGeom?.Dispose();
        _cachedHeroGeom = null;
        _cachedDropletGeom?.Dispose();
        _cachedDropletGeom = null;
        _cachedOutsideDropletClip?.Dispose();
        _cachedOutsideDropletClip = null;
    }

    private void EnsureLensCompositeTarget(ICanvasResourceCreator creator, float w, float h, float dpi)
    {
        int iw = Math.Max(16, (int)Math.Ceiling(w));
        int ih = Math.Max(16, (int)Math.Ceiling(h));
        if (_lensCompositeTarget is not null &&
            _lensW == iw &&
            _lensH == ih &&
            Math.Abs(_lensDpi - dpi) < 0.5f)
        {
            return;
        }

        _lensCompositeTarget?.Dispose();
        _lensCompositeTarget = new CanvasRenderTarget(creator, iw, ih, dpi);
        _lensW = iw;
        _lensH = ih;
        _lensDpi = dpi;
    }

    private void EnsureMenuOffscreenTargets(ICanvasResourceCreator creator, float w, float h, float dpi)
    {
        int iw = Math.Max(16, (int)Math.Ceiling(w));
        int ih = Math.Max(16, (int)Math.Ceiling(h));
        if (_islandsOnlyTarget is not null &&
            _menuBackdropTarget is not null &&
            _menuBlurredTarget is not null &&
            _menuOffscreenW == iw &&
            _menuOffscreenH == ih &&
            Math.Abs(_menuOffscreenDpi - dpi) < 0.5f)
        {
            return;
        }

        ReleaseMenuOffscreenTargets();
        _islandsOnlyTarget = new CanvasRenderTarget(creator, iw, ih, dpi);
        _menuBackdropTarget = new CanvasRenderTarget(creator, iw, ih, dpi);
        _menuBlurredTarget = new CanvasRenderTarget(creator, iw, ih, dpi);
        _menuOffscreenW = iw;
        _menuOffscreenH = ih;
        _menuOffscreenDpi = dpi;
        _hasMenuSceneCache = false;
    }

    private void EnsureStaticIconGeometries(ICanvasResourceCreator creator)
    {
        if (_playTriangleGeom is null)
        {
            using var pb = new CanvasPathBuilder(creator);
            pb.BeginFigure(-4.0f, -5.5f);
            pb.AddLine(5.8f, 0f);
            pb.AddLine(-4.0f, 5.5f);
            pb.EndFigure(CanvasFigureLoop.Closed);
            _playTriangleGeom = CanvasGeometry.CreatePath(pb);
        }

        if (_resetArcGeom is null)
        {
            const float r = 6.5f;
            const int segs = 22;
            float startRad = -MathF.PI * 0.65f;
            float sweepRad = MathF.PI * 1.55f;
            using var pb = new CanvasPathBuilder(creator);
            for (int i = 0; i <= segs; i++)
            {
                float a = startRad + sweepRad * (i / (float)segs);
                float x = MathF.Cos(a) * r;
                float y = MathF.Sin(a) * r;
                if (i == 0) pb.BeginFigure(x, y);
                else pb.AddLine(x, y);
            }

            pb.EndFigure(CanvasFigureLoop.Open);
            _resetArcGeom = CanvasGeometry.CreatePath(pb);
        }
    }

    // =========================================================================
    // Core Win2D Rendering Pass (Dynamic Island + 8 Islands + Droplet + Menu)
    // =========================================================================

    private void OnCanvasDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        float w = (float)sender.ActualWidth;
        float h = (float)sender.ActualHeight;
        if (w < 40f || h < 40f)
        {
            return;
        }

        CanvasDrawingSession ds = args.DrawingSession;
        float dpi = sender.Dpi;
        bool ultra = _liveRefraction || _showPreviewWallpaper;

        ICanvasImage? backdrop = null;
        if (_showPreviewWallpaper)
        {
            CanvasRenderTarget scenic = _renderer.GetOrCreateScenicBackdrop(sender, w, h, dpi, _isDark);
            ds.DrawImage(scenic);
            backdrop = scenic;
        }
        else if (_liveRefraction && _sampler is not null)
        {
            // During active motion/drag use 32ms sync refresh; when stationary rely on cached async frame (0 blocking BitBlt on UI thread!)
            bool hasFrame = (_isRendering || _isDraggingWindow || !_sampler.HasValidCapture)
                ? _sampler.TryRefresh(highFrequency: _isRendering || _isDraggingWindow)
                : true;
            if (hasFrame)
            {
                backdrop = _renderer.GetOrUpdateDesktopBitmap(sender, _sampler, dpi);
            }
        }

        double dockT = LiquidGlassSpring.Clamp01(_islandDockSpring.Value);
        if (dockT >= 0.995)
        {
            DrawTopDynamicIsland(ds, sender, backdrop, w, dpi, ultra, dockT);
            return;
        }

        LiquidGlassIslandFrame frame = LiquidGlassIslandLayout.Compute(
            w,
            h,
            _spotlight.ExpandProgress,
            topOriginOffsetY: UiStyleWindowMetrics.LiquidGlassShadowMarginDip);
        _lastFrame = frame;

        if (_spotlight.DropletPresence > 0.01)
        {
            EnsureLensCompositeTarget(sender, w, h, dpi);
        }

        bool drawMenu = _menu.HasVisibleCards;
        if (drawMenu)
        {
            EnsureMenuOffscreenTargets(sender, w, h, dpi);
            if (_islandsOnlyTarget is not null && _menuBackdropTarget is not null && _menuBlurredTarget is not null)
            {
                int swellBucket = (int)Math.Round(
                    (_toggleSwell.Value + _moreSwell.Value + _winCtrlSwell.Value + _primarySwell.Value + _strikeSwell.Value + _resetSwell.Value) * 40.0);
                var cacheKey = new MenuSceneCacheKey(
                    BackdropGen: _sampler?.CaptureGeneration ?? 0,
                    ExpandBucket: (int)Math.Round(_spotlight.ExpandProgress * 100.0),
                    IsDark: _isDark,
                    Ultra: ultra,
                    ShowWallpaper: _showPreviewWallpaper,
                    DisplayName: _displayName,
                    WindowTitle: _windowTitle,
                    StrikeLabel: _strikeLabel,
                    ActionState: _actionState,
                    AutoExclude: _autoExcludeEnabled,
                    AlwaysOnTop: _alwaysOnTop,
                    HasUpdate: _hasAvailableUpdate,
                    CanStrike: _canStrike,
                    CanReset: _canReset,
                    WidthPx: _menuOffscreenW,
                    HeightPx: _menuOffscreenH,
                    DpiBucket: (int)Math.Round(dpi),
                    SwellBucket: swellBucket,
                    StrikeAnimBucket: (int)Math.Round(_strikeLineProgress * 50.0 + _strikeLabelAnimT * 50.0));

                if (!_hasMenuSceneCache || cacheKey != _cachedMenuSceneKey)
                {
                    // Single pass: render the 8 islands ONCE into _islandsOnlyTarget (preserving transparent gaps)
                    using (CanvasDrawingSession ids = _islandsOnlyTarget.CreateDrawingSession())
                    {
                        ids.Clear(Colors.Transparent);
                        DrawFloatingIslandsScene(ids, sender, backdrop, frame, dpi, ultra);
                    }

                    // Composite backdrop + _islandsOnlyTarget for menu glass refraction, then frost softly
                    using (CanvasDrawingSession mds = _menuBackdropTarget.CreateDrawingSession())
                    {
                        mds.Clear(Colors.Transparent);
                        if (backdrop is not null)
                        {
                            mds.DrawImage(backdrop);
                        }

                        mds.DrawImage(_islandsOnlyTarget);
                    }

                    using (CanvasDrawingSession bds = _menuBlurredTarget.CreateDrawingSession())
                    {
                        bds.Clear(Colors.Transparent);
                        using var softBlur = new GaussianBlurEffect
                        {
                            Source = _menuBackdropTarget,
                            BlurAmount = 5.5f,
                            BorderMode = EffectBorderMode.Hard,
                            Optimization = EffectOptimization.Speed
                        };
                        bds.DrawImage(softBlur);
                    }

                    _cachedMenuSceneKey = cacheKey;
                    _hasMenuSceneCache = true;
                }

                // Blit cached islands + draw cascading menu over cached frosted backdrop (eliminates 2x scene render!)
                ds.DrawImage(_islandsOnlyTarget);
                DrawCascadingMenu(ds, sender, _menuBlurredTarget, frame, w, h, dpi, ultra);
            }
            else
            {
                DrawFloatingIslandsScene(ds, sender, backdrop, frame, dpi, ultra);
                DrawCascadingMenu(ds, sender, backdrop, frame, w, h, dpi, ultra);
            }
        }
        else if (dockT > 0.005)
        {
            float islandsAlpha = (float)LiquidGlassSpring.Clamp01(1.0 - dockT * 1.9);
            if (islandsAlpha > 0.01f)
            {
                using (ds.CreateLayer(islandsAlpha))
                {
                    DrawFloatingIslandsScene(ds, sender, backdrop, frame, dpi, ultra);
                }
            }

            DrawTopDynamicIsland(ds, sender, backdrop, w, dpi, ultra, dockT);
        }
        else
        {
            DrawFloatingIslandsScene(ds, sender, backdrop, frame, dpi, ultra);
            if (!string.IsNullOrEmpty(_tooltipVisibleText) && _tooltipVisiblePart != LiquidGlassHitPart.Gap)
            {
                DrawHoverTooltip(ds, sender, frame, w, h);
            }
        }
    }

    private void DrawTopDynamicIsland(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        ICanvasImage? backdrop,
        float w,
        float dpi,
        bool ultra,
        double dockT)
    {
        GlassRoundedRect targetRect = LiquidGlassIslandLayout.ComputeDockedDynamicIslandRect(
            w,
            topOriginOffsetY: UiStyleWindowMetrics.LiquidGlassShadowMarginDip);

        double scale = 0.86 + 0.14 * dockT;
        double sw = targetRect.Width * scale;
        double sh = targetRect.Height * scale;
        var islandRect = new GlassRoundedRect(
            targetRect.CenterX - sw * 0.5,
            targetRect.CenterY - sh * 0.5,
            sw,
            sh,
            Math.Min(targetRect.EffectiveRadius, sh * 0.5));

        float alpha = (float)LiquidGlassSpring.Clamp01(dockT * 1.45);
        bool allowShadowCache = dockT >= 0.995;
        _renderer.DrawCachedCutoutShadow(ds, creator, islandRect, blurDip: 18f, offsetYDip: 6f, dpi, _isDark, opacityScale: alpha, allowCache: allowShadowCache);

        LiquidGlassMaterialSpec spec = LiquidGlassMaterialSpec.CreateFloatingPill(_isDark, ultra, bevelDip: 14, refractionDip: 44, dispersionDip: 3.8);
        if (_pointerInside && islandRect.ContainsPoint(_pointerX, _pointerY))
        {
            spec = spec with { GlowIntensity = 0.28 };
        }

        _renderer.DrawGlassElement(
            ds,
            creator,
            backdrop,
            islandRect,
            spec,
            dpi,
            _isDark,
            (float)_pointerX,
            (float)_pointerY,
            opacity: alpha);

        // Apple Blue luminous status indicator dot + current name/title + subtle expand chevron
        Color appleBlue = _isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255);
        Color haloBlue = _isDark ? Color.FromArgb((byte)(76 * alpha), 64, 156, 255) : Color.FromArgb((byte)(52 * alpha), 0, 122, 255);
        Color primaryInk = WithOpacity(_isDark ? Color.FromArgb(248, 250, 252, 255) : Color.FromArgb(240, 18, 24, 38), alpha);
        Color subtleInk = WithOpacity(_isDark ? Color.FromArgb(180, 215, 224, 242) : Color.FromArgb(165, 52, 62, 84), alpha);

        float dotX = (float)islandRect.X + 16f;
        float cy = (float)islandRect.CenterY;
        ds.FillCircle(dotX, cy, 6.2f, haloBlue);
        ds.FillCircle(dotX, cy, 3.6f, WithOpacity(appleBlue, alpha));

        string islandLabel = (!_isEmptyPool &&
                              !string.IsNullOrWhiteSpace(_displayName) &&
                              !string.Equals(_displayName, RollCallSessionController.InitialDisplayText, StringComparison.Ordinal))
            ? _displayName
            : _windowTitle;

        var textRect = new Rect(islandRect.X + 28.0, islandRect.Y, Math.Max(20.0, islandRect.Width - 52.0), islandRect.Height);
        ds.DrawText(islandLabel, textRect, primaryInk, _islandFormat);

        // Subtle downward expand chevron on right
        float chevX = (float)islandRect.Right - 15f;
        ds.DrawLine(chevX - 3.6f, cy - 1.6f, chevX, cy + 2.0f, subtleInk, 1.5f, _strokeStyle);
        ds.DrawLine(chevX, cy + 2.0f, chevX + 3.6f, cy - 1.6f, subtleInk, 1.5f, _strokeStyle);
    }

    private void DrawFloatingIslandsScene(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        ICanvasImage? backdrop,
        LiquidGlassIslandFrame frame,
        float dpi,
        bool ultra)
    {
        EnsureStaticIconGeometries(creator);

        // Row 1: Separated Top Capsules
        DrawCapsule(ds, creator, backdrop, frame.TitlePill, 0.0, bevel: 14, refraction: 42, dispersion: 3.6, dpi, ultra, shadowBlur: 18f, shadowY: 6f);
        DrawCapsule(ds, creator, backdrop, frame.TogglePill, _toggleSwell.Value, bevel: 14, refraction: 42, dispersion: 3.6, dpi, ultra, shadowBlur: 18f, shadowY: 6f);
        DrawCapsule(ds, creator, backdrop, frame.MoreCircle, _moreSwell.Value, bevel: 13, refraction: 40, dispersion: 3.4, dpi, ultra, shadowBlur: 18f, shadowY: 6f, swellX: 0.14, swellY: 0.14);
        DrawCapsule(ds, creator, backdrop, frame.WinCtrlPill, _winCtrlSwell.Value, bevel: 14, refraction: 42, dispersion: 3.6, dpi, ultra, shadowBlur: 18f, shadowY: 6f);

        DrawTopRowGlyphs(ds, frame);

        // Row 2: Full-Stadium Dynamic Island Hero Capsule (bold 58dp circular-bevel wall refraction)
        bool heroStatic = _spotlight.ExpandProgress <= 0.005 || _spotlight.ExpandProgress >= 0.995;
        _renderer.DrawCachedCutoutShadow(ds, creator, frame.HeroPill, blurDip: 24f, offsetYDip: 10f, dpi, _isDark, allowCache: heroStatic);
        LiquidGlassMaterialSpec heroSpec = LiquidGlassMaterialSpec.CreateHeroPane(_isDark, ultra);
        if (_pointerInside && frame.HeroPill.ContainsPoint(_pointerX, _pointerY))
        {
            heroSpec = heroSpec with { GlowIntensity = 0.24 };
        }

        double dropletPresence = _spotlight.DropletPresence;
        if (dropletPresence > 0.02 && _lensCompositeTarget is not null)
        {
            // Single-pass HeroPill optimization: render HeroPill glass shader ONCE into _lensCompositeTarget,
            // blit it cleanly onto main ds, then overlay droplet text and run the RaisedTransparentLens shader!
            using (CanvasDrawingSession lds = _lensCompositeTarget.CreateDrawingSession())
            {
                lds.Clear(Colors.Transparent);
                _renderer.DrawGlassElement(
                    lds,
                    creator,
                    backdrop,
                    frame.HeroPill,
                    heroSpec,
                    dpi,
                    _isDark,
                    (float)_pointerX,
                    (float)_pointerY);
            }

            var heroBounds = new Rect(
                Math.Floor(frame.HeroPill.X),
                Math.Floor(frame.HeroPill.Y),
                Math.Ceiling(frame.HeroPill.Width) + 1.0,
                Math.Ceiling(frame.HeroPill.Height) + 1.0);
            ds.DrawImage(_lensCompositeTarget, new Vector2((float)heroBounds.X, (float)heroBounds.Y), heroBounds);
            DrawHeroContent(ds, creator, frame, dpi, heroAlreadyInLensTarget: true);
        }
        else
        {
            _renderer.DrawGlassElement(
                ds,
                creator,
                backdrop,
                frame.HeroPill,
                heroSpec,
                dpi,
                _isDark,
                (float)_pointerX,
                (float)_pointerY);

            DrawHeroContent(ds, creator, frame, dpi, heroAlreadyInLensTarget: false);
        }

        // Row 3: 3 Separated Colorless Crystal Action Capsules
        bool isRolling = _actionState == SessionActionButtonState.Rolling;
        double tintR = isRolling ? 1.0 : -1.0;
        double tintG = isRolling ? 0.23 : -1.0;
        double tintB = isRolling ? 0.19 : -1.0;
        double tintA = isRolling ? (_isDark ? 0.22 : 0.14) : -1.0;

        DrawCapsule(ds, creator, backdrop, frame.PrimaryPill, _primarySwell.Value, bevel: 17, refraction: 50, dispersion: 4.0, dpi, ultra, shadowBlur: 20f, shadowY: 8f, tintR: tintR, tintG: tintG, tintB: tintB, tintA: tintA);
        DrawCapsule(ds, creator, backdrop, frame.StrikePill, _strikeSwell.Value, bevel: 17, refraction: 50, dispersion: 4.0, dpi, ultra, shadowBlur: 20f, shadowY: 8f);
        DrawCapsule(ds, creator, backdrop, frame.ResetCircle, _resetSwell.Value, bevel: 16, refraction: 48, dispersion: 3.8, dpi, ultra, shadowBlur: 20f, shadowY: 8f, swellX: 0.14, swellY: 0.14);

        DrawBottomRowGlyphs(ds, frame);
    }

    private void DrawCapsule(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        ICanvasImage? backdrop,
        GlassRoundedRect rect,
        double swell,
        double bevel,
        double refraction,
        double dispersion,
        float dpi,
        bool ultra,
        float shadowBlur,
        float shadowY,
        double swellX = 0.08,
        double swellY = 0.11,
        double tintR = -1.0,
        double tintG = -1.0,
        double tintB = -1.0,
        double tintA = -1.0)
    {
        double sw = Math.Clamp(swell, 0.0, 1.3);
        bool isSwelling = sw > 0.005;
        GlassRoundedRect drawRect = isSwelling
            ? rect.Inflate(rect.Width * swellX * 0.5 * sw, rect.Height * swellY * 0.5 * sw)
            : rect;

        _renderer.DrawCachedCutoutShadow(ds, creator, drawRect, shadowBlur, shadowY, dpi, _isDark, allowCache: !isSwelling);

        bool over = _pointerInside && drawRect.ContainsPoint(_pointerX, _pointerY);
        LiquidGlassMaterialSpec spec;
        if (sw > 0.18)
        {
            spec = LiquidGlassMaterialSpec.CreatePressedLens(_isDark, Math.Min(1.0, sw));
        }
        else
        {
            spec = LiquidGlassMaterialSpec.CreateFloatingPill(_isDark, ultra, bevel, refraction, dispersion, tintR, tintG, tintB, tintA);
            if (over)
            {
                spec = spec with { GlowIntensity = 0.28 };
            }
        }

        _renderer.DrawGlassElement(
            ds,
            creator,
            backdrop,
            drawRect,
            spec,
            dpi,
            _isDark,
            (float)_pointerX,
            (float)_pointerY);
    }

    private void DrawTopRowGlyphs(CanvasDrawingSession ds, LiquidGlassIslandFrame frame)
    {
        Color primaryInk = _isDark ? Color.FromArgb(245, 250, 252, 255) : Color.FromArgb(236, 18, 24, 38);
        Color subtleInk = _isDark ? Color.FromArgb(215, 232, 238, 250) : Color.FromArgb(215, 32, 40, 56);
        Color accentBlue = _isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255);
        Color dividerCol = _isDark ? Color.FromArgb(55, 255, 255, 255) : Color.FromArgb(40, 18, 28, 46);

        // [随机点名] Title pill text — natural Win2D Ellipsis trimming (no crude [..6] cut!)
        var titleRect = new Rect(
            frame.TitlePill.X + 8.0,
            frame.TitlePill.Y,
            Math.Max(10.0, frame.TitlePill.Width - 16.0),
            frame.TitlePill.Height);
        ds.DrawText(_windowTitle, titleRect, primaryInk, _titleFormat);

        // [✓ | 📌] Toggle pill
        if (_autoExcludeEnabled)
        {
            ds.FillRoundedRectangle(
                (float)frame.TogglePill.X + 4f,
                (float)frame.TogglePill.Y + 4f,
                (float)(frame.TogglePill.Width * 0.5 - 6.0),
                (float)(frame.TogglePill.Height - 8.0),
                14f,
                14f,
                _isDark ? Color.FromArgb(62, 10, 132, 255) : Color.FromArgb(42, 0, 122, 255));
        }

        if (_alwaysOnTop)
        {
            ds.FillRoundedRectangle(
                (float)frame.TogglePill.CenterX + 2f,
                (float)frame.TogglePill.Y + 4f,
                (float)(frame.TogglePill.Width * 0.5 - 6.0),
                (float)(frame.TogglePill.Height - 8.0),
                14f,
                14f,
                _isDark ? Color.FromArgb(62, 10, 132, 255) : Color.FromArgb(42, 0, 122, 255));
        }

        ds.DrawLine(
            (float)frame.TogglePill.CenterX,
            (float)frame.TogglePill.Y + 9f,
            (float)frame.TogglePill.CenterX,
            (float)frame.TogglePill.Bottom - 9f,
            dividerCol,
            1.0f);

        DrawCheckmarkIcon(ds, (float)frame.AutoExcludeZone.CenterX, (float)frame.AutoExcludeZone.CenterY, _autoExcludeEnabled ? accentBlue : subtleInk);
        DrawPinIcon(ds, (float)frame.PinZone.CenterX, (float)frame.PinZone.CenterY, _alwaysOnTop ? accentBlue : subtleInk, pinned: _alwaysOnTop);

        // [⋮] More glass marble
        float mcx = (float)frame.MoreCircle.CenterX;
        float mcy = (float)frame.MoreCircle.CenterY;
        Color dotCol = _menu.IsOpen ? accentBlue : primaryInk;
        ds.FillCircle(mcx, mcy - 5.0f, 1.75f, dotCol);
        ds.FillCircle(mcx, mcy, 1.75f, dotCol);
        ds.FillCircle(mcx, mcy + 5.0f, 1.75f, dotCol);

        if (_hasAvailableUpdate)
        {
            ds.FillCircle((float)frame.MoreCircle.Right - 8.5f, (float)frame.MoreCircle.Y + 8.5f, 3.2f, Color.FromArgb(255, 255, 59, 48));
        }

        // [— | ✕] Window controls pill
        ds.DrawLine(
            (float)frame.WinCtrlPill.CenterX,
            (float)frame.WinCtrlPill.Y + 9f,
            (float)frame.WinCtrlPill.CenterX,
            (float)frame.WinCtrlPill.Bottom - 9f,
            dividerCol,
            1.0f);

        float minCx = (float)frame.MinimizeZone.CenterX;
        float minCy = (float)frame.MinimizeZone.CenterY;
        ds.DrawLine(minCx - 5.0f, minCy, minCx + 5.0f, minCy, subtleInk, 1.7f, _strokeStyle);

        float clsCx = (float)frame.CloseZone.CenterX;
        float clsCy = (float)frame.CloseZone.CenterY;
        Color clsCol = _hoveredPart == LiquidGlassHitPart.CloseButton
            ? Color.FromArgb(255, 255, 59, 48)
            : subtleInk;
        ds.DrawLine(clsCx - 4.5f, clsCy - 4.5f, clsCx + 4.5f, clsCy + 4.5f, clsCol, 1.7f, _strokeStyle);
        ds.DrawLine(clsCx + 4.5f, clsCy - 4.5f, clsCx - 4.5f, clsCy + 4.5f, clsCol, 1.7f, _strokeStyle);
    }

    private void DrawHeroContent(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        LiquidGlassIslandFrame frame,
        float dpi,
        bool heroAlreadyInLensTarget)
    {
        Color primaryInk = _isDark ? Color.FromArgb(250, 252, 254, 255) : Color.FromArgb(245, 16, 22, 34);
        Color mutedInk = _isDark ? Color.FromArgb(165, 220, 228, 244) : Color.FromArgb(152, 46, 54, 72);

        double dropletPresence = _spotlight.DropletPresence;
        if (dropletPresence <= 0.02)
        {
            string text = _isEmptyPool ? RollCallSessionController.EmptyPoolDisplayText : _displayName;
            _heroNameFormat.FontSize = text.Length >= 7 ? 20.0f : (text.Length >= 5 ? 24.0f : 31.0f);
            Color ink = _isEmptyPool ? mutedInk : WithOpacity(primaryInk, _strikeTextOpacity);
            ds.DrawText(text, ToRect(frame.HeroPill), ink, _heroNameFormat);

            if (_strikeLineProgress > 0.01)
            {
                // Measure exact pixel span of the rendered name so the red strike line matches real glyph width
                float measuredHalfSpan;
                using (var textLayout = new CanvasTextLayout(creator, text, _heroNameFormat, (float)frame.HeroPill.Width, (float)frame.HeroPill.Height))
                {
                    measuredHalfSpan = Math.Clamp((float)textLayout.LayoutBounds.Width * 0.5f + 10f, 34f, (float)frame.HeroPill.Width * 0.44f);
                }

                float x0 = (float)frame.HeroPill.CenterX - measuredHalfSpan;
                float x1 = x0 + measuredHalfSpan * 2f * (float)_strikeLineProgress;
                float cy = (float)frame.HeroPill.CenterY;
                ds.DrawLine(x0, cy, x1, cy, Color.FromArgb(238, 255, 59, 48), 2.8f, _strokeStyle);
            }

            return;
        }

        // Wide 156dp 3-card spotlight stream + pure-transparent LensContent convex water droplet!
        int cardCount = _spotlight.FillVisibleCards(_spotlightCardsScratch);
        GlassRoundedRect dropletRect = LiquidGlassIslandLayout.ComputeSpotlightDropletRect(
            frame.HeroPill,
            dropletScale: 0.72 + 0.28 * dropletPresence,
            tapticScale: _spotlight.TapticScale);

        EnsureDropletClipCache(creator, frame.HeroPill, dropletRect);

        // Pass 1: Muted neighbor names STRICTLY OUTSIDE the water droplet (zero double-text ghosting!)
        if (_cachedOutsideDropletClip is not null)
        {
            using (ds.CreateLayer(1.0f, _cachedOutsideDropletClip))
            {
                for (int i = 0; i < cardCount; i++)
                {
                    SpotlightCardSample card = _spotlightCardsScratch[i];
                    double cx = frame.HeroPill.CenterX + card.OffsetXDip;
                    double fade = Math.Clamp(1.0 - card.NormalizedDistance * 0.48, 0.0, 1.0) * dropletPresence;
                    if (fade <= 0.04)
                    {
                        continue;
                    }

                    Color sideInk = _isDark
                        ? Color.FromArgb((byte)(fade * 135), 226, 234, 250)
                        : Color.FromArgb((byte)(fade * 128), 28, 36, 54);
                    var slotRect = new Rect(cx - 88.0, frame.HeroPill.Y, 176.0, frame.HeroPill.Height);
                    ds.DrawText(card.Name, slotRect, sideInk, _neighborNameFormat);
                }
            }
        }

        // Pass 2: Overlay live student names onto the already-rendered HeroPill glass in _lensCompositeTarget,
        // then run the HLSL RaisedTransparentLens shader (+16% magnification + 8.2dp prism lip!)
        if (_lensCompositeTarget is not null && heroAlreadyInLensTarget)
        {
            using (CanvasDrawingSession lds = _lensCompositeTarget.CreateDrawingSession())
            {
                for (int i = 0; i < cardCount; i++)
                {
                    SpotlightCardSample card = _spotlightCardsScratch[i];
                    if (Math.Abs(card.OffsetXDip) > dropletRect.Width * 0.95)
                    {
                        continue;
                    }

                    double cx = frame.HeroPill.CenterX + card.OffsetXDip;
                    _dropletNameFormat.FontSize = card.Name.Length >= 5 ? 23.0f : 28.0f;
                    var slotRect = new Rect(cx - 96.0, frame.HeroPill.Y, 192.0, frame.HeroPill.Height);
                    lds.DrawText(card.Name, slotRect, primaryInk, _dropletNameFormat);
                }
            }

            bool dropletStatic = dropletPresence >= 0.99 && Math.Abs(_spotlight.TapticScale - 1.0) < 0.002;
            _renderer.DrawCachedCutoutShadow(ds, creator, dropletRect, blurDip: 14f, offsetYDip: 5f, dpi, _isDark, opacityScale: (float)(0.75 * dropletPresence), allowCache: dropletStatic);

            LiquidGlassMaterialSpec dropletSpec = LiquidGlassMaterialSpec.CreateSpotlightDroplet(_isDark);
            _renderer.DrawGlassElement(
                ds,
                creator,
                _lensCompositeTarget,
                dropletRect,
                dropletSpec,
                dpi,
                _isDark,
                opacity: (float)dropletPresence,
                lensMagnify: (float)LiquidGlassOptics.DropletTextMagnification);

            // Software fallback when GPU PixelShaderEffect is unavailable
            if (!_renderer.IsGpuShaderActive && _cachedDropletGeom is not null)
            {
                using (ds.CreateLayer((float)dropletPresence, _cachedDropletGeom))
                {
                    Matrix3x2 savedMat = ds.Transform;
                    float mag = (float)LiquidGlassOptics.DropletTextMagnification;
                    ds.Transform = Matrix3x2.CreateScale(mag, mag, new Vector2((float)dropletRect.CenterX, (float)dropletRect.CenterY)) * savedMat;
                    for (int i = 0; i < cardCount; i++)
                    {
                        SpotlightCardSample card = _spotlightCardsScratch[i];
                        if (Math.Abs(card.OffsetXDip) > dropletRect.Width * 0.95)
                        {
                            continue;
                        }

                        double cx = frame.HeroPill.CenterX + card.OffsetXDip;
                        _dropletNameFormat.FontSize = card.Name.Length >= 5 ? 23.0f : 28.0f;
                        var slotRect = new Rect(cx - 96.0, frame.HeroPill.Y, 192.0, frame.HeroPill.Height);
                        ds.DrawText(card.Name, slotRect, primaryInk, _dropletNameFormat);
                    }

                    ds.Transform = savedMat;
                }
            }

            // Traveling diagonal gleam sweep on each Taptic crossing tick
            if (_spotlight.GleamProgress < 1.0 && _cachedDropletGeom is not null)
            {
                using (ds.CreateLayer((float)(dropletPresence * (1.0 - _spotlight.GleamProgress) * 0.55), _cachedDropletGeom))
                {
                    float gx = (float)(dropletRect.X - 30.0 + (dropletRect.Width + 60.0) * _spotlight.GleamProgress);
                    var stops = new CanvasGradientStop[]
                    {
                        new() { Position = 0.0f, Color = Color.FromArgb(0, 255, 255, 255) },
                        new() { Position = 0.5f, Color = Color.FromArgb(200, 255, 255, 255) },
                        new() { Position = 1.0f, Color = Color.FromArgb(0, 255, 255, 255) }
                    };
                    using var gleamBrush = new CanvasLinearGradientBrush(creator, stops)
                    {
                        StartPoint = new Vector2(gx - 28f, (float)dropletRect.Y),
                        EndPoint = new Vector2(gx + 28f, (float)dropletRect.Bottom)
                    };
                    ds.FillRoundedRectangle(
                        (float)dropletRect.X,
                        (float)dropletRect.Y,
                        (float)dropletRect.Width,
                        (float)dropletRect.Height,
                        (float)dropletRect.EffectiveRadius,
                        (float)dropletRect.EffectiveRadius,
                        gleamBrush);
                }
            }
        }
    }

    private void EnsureDropletClipCache(ICanvasResourceCreator creator, GlassRoundedRect heroRect, GlassRoundedRect dropletRect)
    {
        if (_cachedOutsideDropletClip is not null &&
            RectsNearlyEqual(_cachedHeroClipRect, heroRect) &&
            RectsNearlyEqual(_cachedDropletClipRect, dropletRect))
        {
            return;
        }

        DisposeDropletClipCache();
        _cachedHeroClipRect = heroRect;
        _cachedDropletClipRect = dropletRect;

        _cachedHeroGeom = CanvasGeometry.CreateRoundedRectangle(
            creator,
            (float)heroRect.X + 4f,
            (float)heroRect.Y + 4f,
            (float)heroRect.Width - 8f,
            (float)heroRect.Height - 8f,
            (float)Math.Max(0.0, heroRect.EffectiveRadius - 4.0),
            (float)Math.Max(0.0, heroRect.EffectiveRadius - 4.0));
        _cachedDropletGeom = CanvasGeometry.CreateRoundedRectangle(
            creator,
            (float)dropletRect.X,
            (float)dropletRect.Y,
            (float)dropletRect.Width,
            (float)dropletRect.Height,
            (float)dropletRect.EffectiveRadius,
            (float)dropletRect.EffectiveRadius);
        _cachedOutsideDropletClip = _cachedHeroGeom.CombineWith(_cachedDropletGeom, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
    }

    private static bool RectsNearlyEqual(GlassRoundedRect a, GlassRoundedRect b) =>
        Math.Abs(a.X - b.X) < 0.05 &&
        Math.Abs(a.Y - b.Y) < 0.05 &&
        Math.Abs(a.Width - b.Width) < 0.05 &&
        Math.Abs(a.Height - b.Height) < 0.05 &&
        Math.Abs(a.Radius - b.Radius) < 0.05;

    private void DrawBottomRowGlyphs(CanvasDrawingSession ds, LiquidGlassIslandFrame frame)
    {
        Color appleBlue = _isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255);
        Color appleRed = _isDark ? Color.FromArgb(255, 255, 86, 78) : Color.FromArgb(255, 232, 46, 38);
        Color ink = _isDark ? Color.FromArgb(242, 248, 252, 255) : Color.FromArgb(236, 18, 24, 38);
        Color disabledInk = _isDark ? Color.FromArgb(100, 210, 218, 236) : Color.FromArgb(92, 34, 42, 60);

        // Primary Pill: [▶ 点名] / [■ 停止] / [揭晓中…] (zero redundant CreateLayer!)
        string primaryText;
        Color primaryInk;
        if (_actionState == SessionActionButtonState.Rolling)
        {
            primaryText = "停止";
            primaryInk = appleRed;
        }
        else if (_actionState == SessionActionButtonState.Revealing)
        {
            primaryText = "揭晓中…";
            primaryInk = disabledInk;
        }
        else
        {
            primaryText = "点名";
            primaryInk = appleBlue;
        }

        double pSw = Math.Clamp(_primarySwell.Value, 0.0, 1.3);
        Matrix3x2 saved = ds.Transform;
        if (pSw > 0.005)
        {
            float pScale = (float)(1.0 + 0.05 * pSw);
            ds.Transform = Matrix3x2.CreateScale(pScale, pScale, new Vector2((float)frame.PrimaryPill.CenterX, (float)frame.PrimaryPill.CenterY)) * saved;
        }

        if (_actionState == SessionActionButtonState.Rolling)
        {
            float ix = (float)frame.PrimaryPill.CenterX - 24f;
            float iy = (float)frame.PrimaryPill.CenterY;
            ds.FillRoundedRectangle(ix - 5f, iy - 5f, 10f, 10f, 2.2f, 2.2f, primaryInk);
            ds.DrawText(primaryText, new Rect(frame.PrimaryPill.X + 14, frame.PrimaryPill.Y, frame.PrimaryPill.Width - 14, frame.PrimaryPill.Height), primaryInk, _actionFormat);
        }
        else if (_actionState == SessionActionButtonState.Ready)
        {
            float ix = (float)frame.PrimaryPill.CenterX - 23f;
            float iy = (float)frame.PrimaryPill.CenterY;
            DrawPlayTriangle(ds, ix, iy, primaryInk);
            ds.DrawText(primaryText, new Rect(frame.PrimaryPill.X + 14, frame.PrimaryPill.Y, frame.PrimaryPill.Width - 14, frame.PrimaryPill.Height), primaryInk, _actionFormat);
        }
        else
        {
            ds.DrawText(primaryText, ToRect(frame.PrimaryPill), primaryInk, _actionFormat);
        }

        ds.Transform = saved;

        // Strike Pill: [划掉 / 剩余 X 人] with vertical rolling transition
        Color strikeInk = _canStrike ? ink : disabledInk;
        if (_strikeLabelAnimT < 0.995)
        {
            double ease = 1.0 - Math.Pow(1.0 - _strikeLabelAnimT, 3.0);
            Rect clipRect = ToRect(frame.StrikePill);
            using (ds.CreateLayer(1.0f, clipRect))
            {
                double outY = -12.0 * ease;
                double inY = 12.0 * (1.0 - ease);
                _actionFormat.FontSize = _prevStrikeLabel.Length >= 5 ? 13.5f : 15.0f;
                ds.DrawText(_prevStrikeLabel, new Rect(clipRect.X, clipRect.Y + outY, clipRect.Width, clipRect.Height), WithOpacity(strikeInk, 1.0 - ease), _actionFormat);

                _actionFormat.FontSize = _strikeLabel.Length >= 5 ? 13.5f : 15.0f;
                ds.DrawText(_strikeLabel, new Rect(clipRect.X, clipRect.Y + inY, clipRect.Width, clipRect.Height), WithOpacity(strikeInk, ease), _actionFormat);
            }
        }
        else
        {
            _actionFormat.FontSize = _strikeLabel.Length >= 5 ? 13.5f : 15.0f;
            ds.DrawText(_strikeLabel, ToRect(frame.StrikePill), strikeInk, _actionFormat);
        }

        _actionFormat.FontSize = 15.0f;

        // Reset Circle: [↺] with 360-degree spring spin on click
        Color resetInk = _canReset ? ink : disabledInk;
        float resetSpinRad = 0f;
        if (_resetSpinT < 1.0)
        {
            double ease = 1.0 - Math.Pow(1.0 - _resetSpinT, 3.0);
            resetSpinRad = (float)(-Math.PI * 2.0 * ease);
        }

        DrawResetArcIcon(ds, (float)frame.ResetCircle.CenterX, (float)frame.ResetCircle.CenterY, resetInk, resetSpinRad);
    }

    private void DrawHoverTooltip(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        LiquidGlassIslandFrame frame,
        float w,
        float h)
    {
        if (string.IsNullOrEmpty(_tooltipVisibleText))
        {
            return;
        }

        GlassRoundedRect anchor = _tooltipVisiblePart switch
        {
            LiquidGlassHitPart.TitlePill => frame.TitlePill,
            LiquidGlassHitPart.AutoExcludeButton => frame.AutoExcludeZone,
            LiquidGlassHitPart.PinButton => frame.PinZone,
            LiquidGlassHitPart.MoreCircle => frame.MoreCircle,
            LiquidGlassHitPart.MinimizeButton => frame.MinimizeZone,
            LiquidGlassHitPart.CloseButton => frame.CloseZone,
            LiquidGlassHitPart.HeroPill => frame.HeroPill,
            LiquidGlassHitPart.PrimaryPill => frame.PrimaryPill,
            LiquidGlassHitPart.StrikePill => frame.StrikePill,
            LiquidGlassHitPart.ResetCircle => frame.ResetCircle,
            _ => frame.HeroPill
        };

        float textW;
        using (var layout = new CanvasTextLayout(creator, _tooltipVisibleText, _tooltipFormat, 280f, 26f))
        {
            textW = (float)Math.Ceiling(layout.LayoutBounds.Width);
        }

        float tipW = Math.Clamp(textW + 20f, 52f, w - 16f);
        float tipH = 24f;
        float tipX = Math.Clamp((float)anchor.CenterX - tipW * 0.5f, 8f, w - tipW - 8f);

        // Place below top-row capsules and above bottom-row capsules so tooltip never obscures the hovered capsule
        bool placeBelow = anchor.CenterY < h * 0.45;
        float tipY = placeBelow
            ? (float)anchor.Bottom + 6f
            : (float)anchor.Y - tipH - 6f;
        tipY = Math.Clamp(tipY, 6f, h - tipH - 6f);

        Color bg = _isDark ? Color.FromArgb(228, 28, 32, 42) : Color.FromArgb(236, 250, 252, 255);
        Color border = _isDark ? Color.FromArgb(95, 255, 255, 255) : Color.FromArgb(55, 18, 28, 46);
        Color fg = _isDark ? Color.FromArgb(248, 248, 250, 255) : Color.FromArgb(238, 18, 24, 38);

        ds.FillRoundedRectangle(tipX, tipY, tipW, tipH, 10f, 10f, bg);
        ds.DrawRoundedRectangle(tipX + 0.5f, tipY + 0.5f, tipW - 1f, tipH - 1f, 10f, 10f, border, 1.0f);
        ds.DrawText(_tooltipVisibleText, new Rect(tipX, tipY, tipW, tipH), fg, _tooltipFormat);
    }

    private void DrawCascadingMenu(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        ICanvasImage? menuBackdrop,
        LiquidGlassIslandFrame frame,
        float w,
        float h,
        float dpi,
        bool ultra)
    {
        _menu.ComputeCardLayouts(frame.MoreCircle, w, h, _menuLayoutsScratch, margin: 12.0);

        Color primaryInk = _isDark ? Color.FromArgb(248, 250, 252, 255) : Color.FromArgb(242, 18, 24, 38);
        Color subtleInk = _isDark ? Color.FromArgb(175, 210, 220, 238) : Color.FromArgb(158, 56, 66, 86);
        Color accentBlue = _isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255);
        Color sepCol = _isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(34, 18, 28, 46);
        Color hoverFill = _isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(38, 0, 122, 255);

        for (int c = 0; c < _menuLayoutsScratch.Count; c++)
        {
            ComputedMenuCardLayout layout = _menuLayoutsScratch[c];
            if (layout.Alpha <= 0.02)
            {
                continue;
            }

            bool cardSettled = layout.Alpha >= 0.99 && Math.Abs(layout.Scale - 1.0) < 0.002;
            _renderer.DrawCachedCutoutShadow(ds, creator, layout.Rect, blurDip: 22f, offsetYDip: 10f, dpi, _isDark, (float)layout.Alpha, allowCache: cardSettled);

            LiquidGlassMaterialSpec cardSpec = LiquidGlassMaterialSpec.CreateMenuCard(_isDark, ultra, layout.Alpha);
            _renderer.DrawGlassElement(ds, creator, menuBackdrop, layout.Rect, cardSpec, dpi, _isDark, opacity: (float)layout.Alpha);

            float scale = (float)layout.Scale;
            using (layout.Alpha < 0.995 ? ds.CreateLayer((float)layout.Alpha) : null)
            {
                Matrix3x2 saved = ds.Transform;
                ds.Transform = Matrix3x2.CreateScale(scale, scale) *
                               Matrix3x2.CreateTranslation((float)layout.Rect.X, (float)layout.Rect.Y) *
                               saved;

                float cardW = (float)(layout.Rect.Width / Math.Max(0.1, layout.Scale));
                float cursorY = (float)LiquidGlassMenuPhysics.CardPaddingY;
                IReadOnlyList<LiquidGlassMenuEntry> items = layout.Card.Items;

                for (int r = 0; r < items.Count; r++)
                {
                    LiquidGlassMenuEntry item = items[r];
                    if (item.IsSeparator)
                    {
                        float sy = cursorY + (float)(LiquidGlassMenuPhysics.SeparatorHeightDip * 0.5);
                        ds.DrawLine(12f, sy, cardW - 12f, sy, sepCol, 1.0f);
                        cursorY += (float)LiquidGlassMenuPhysics.SeparatorHeightDip;
                        continue;
                    }

                    float rh = (float)LiquidGlassMenuPhysics.RowHeightDip;
                    bool isHovered = layout.Card.HoveredItemIndex == r || layout.Card.ActiveSubmenuRowIndex == r;
                    if (isHovered)
                    {
                        ds.FillRoundedRectangle(6f, cursorY + 1f, cardW - 12f, rh - 2f, 11f, 11f, hoverFill);
                    }

                    Color labelCol = item.IsAccent ? accentBlue : primaryInk;
                    float textLeft = 14f;
                    float textRight = cardW - 14f;

                    if (item.IsChecked)
                    {
                        DrawCheckmarkIcon(ds, textRight - 6f, cursorY + rh * 0.5f, accentBlue);
                        textRight -= 18f;
                    }
                    else if (item.HasSubmenu)
                    {
                        bool isOpenSub = layout.Card.ActiveSubmenuRowIndex == r;
                        float turn = isOpenSub ? (float)layout.ChevronTurnRad : 0f;
                        DrawChevronIcon(ds, textRight - 5f, cursorY + rh * 0.5f, isOpenSub ? accentBlue : subtleInk, turn);
                        textRight -= 14f;
                    }

                    if (!string.IsNullOrEmpty(item.Detail))
                    {
                        ds.DrawText(item.Detail, new Rect(textLeft, cursorY, Math.Max(10f, textRight - textLeft), rh), subtleInk, _menuDetailFormat);
                    }

                    float labelReserve = string.IsNullOrEmpty(item.Detail) ? 4f : 48f;
                    ds.DrawText(item.Label, new Rect(textLeft, cursorY, Math.Max(10f, textRight - textLeft - labelReserve), rh), labelCol, _menuLabelFormat);
                    cursorY += rh;
                }

                ds.Transform = saved;
            }

            if (layout.DimOverlayAlpha > 0.005)
            {
                Color dimCol = _isDark
                    ? Color.FromArgb((byte)(layout.DimOverlayAlpha * 255), 0, 0, 0)
                    : Color.FromArgb((byte)(layout.DimOverlayAlpha * 165), 14, 22, 40);
                ds.FillRoundedRectangle(
                    (float)layout.Rect.X,
                    (float)layout.Rect.Y,
                    (float)layout.Rect.Width,
                    (float)layout.Rect.Height,
                    (float)layout.Rect.EffectiveRadius,
                    (float)layout.Rect.EffectiveRadius,
                    dimCol);
            }
        }
    }

    // =========================================================================
    // Crisp Apple-Weight Vector Icons (Pre-built Geometries, Zero Path Alloc)
    // =========================================================================

    private readonly CanvasStrokeStyle _strokeStyle = new()
    {
        StartCap = CanvasCapStyle.Round,
        EndCap = CanvasCapStyle.Round,
        LineJoin = CanvasLineJoin.Round
    };

    private void DrawCheckmarkIcon(CanvasDrawingSession ds, float cx, float cy, Color color)
    {
        ds.DrawLine(cx - 4.8f, cy + 0.3f, cx - 1.2f, cy + 4.0f, color, 1.85f, _strokeStyle);
        ds.DrawLine(cx - 1.2f, cy + 4.0f, cx + 5.2f, cy - 3.6f, color, 1.85f, _strokeStyle);
    }

    private void DrawPinIcon(CanvasDrawingSession ds, float cx, float cy, Color color, bool pinned)
    {
        Matrix3x2 saved = ds.Transform;
        if (!pinned)
        {
            ds.Transform = Matrix3x2.CreateRotation(-0.42f, new Vector2(cx, cy)) * saved;
        }

        ds.DrawLine(cx - 3.5f, cy - 5.0f, cx + 3.5f, cy - 5.0f, color, 1.75f, _strokeStyle);
        ds.DrawLine(cx - 2.4f, cy - 4.6f, cx - 3.2f, cy + 0.8f, color, 1.55f, _strokeStyle);
        ds.DrawLine(cx + 2.4f, cy - 4.6f, cx + 3.2f, cy + 0.8f, color, 1.55f, _strokeStyle);
        ds.DrawLine(cx - 4.6f, cy + 1.0f, cx + 4.6f, cy + 1.0f, color, 1.75f, _strokeStyle);
        ds.DrawLine(cx, cy + 1.4f, cx, cy + 6.0f, color, 1.75f, _strokeStyle);
        ds.Transform = saved;
    }

    private void DrawPlayTriangle(CanvasDrawingSession ds, float cx, float cy, Color color)
    {
        if (_playTriangleGeom is null)
        {
            return;
        }

        Matrix3x2 saved = ds.Transform;
        ds.Transform = Matrix3x2.CreateTranslation(cx, cy) * saved;
        ds.FillGeometry(_playTriangleGeom, color);
        ds.Transform = saved;
    }

    private void DrawResetArcIcon(CanvasDrawingSession ds, float cx, float cy, Color color, float spinRad)
    {
        if (_resetArcGeom is null)
        {
            return;
        }

        Matrix3x2 saved = ds.Transform;
        Matrix3x2 local = MathF.Abs(spinRad) > 0.001f
            ? Matrix3x2.CreateRotation(spinRad) * Matrix3x2.CreateTranslation(cx, cy)
            : Matrix3x2.CreateTranslation(cx, cy);
        ds.Transform = local * saved;

        ds.DrawGeometry(_resetArcGeom, color, 1.85f, _strokeStyle);

        const float r = 6.5f;
        float startRad = -MathF.PI * 0.65f;
        float ax = MathF.Cos(startRad) * r;
        float ay = MathF.Sin(startRad) * r;
        ds.DrawLine(ax, ay, ax - 3.6f, ay + 1.4f, color, 1.8f, _strokeStyle);
        ds.DrawLine(ax, ay, ax + 1.6f, ay + 3.4f, color, 1.8f, _strokeStyle);
        ds.Transform = saved;
    }

    private void DrawChevronIcon(CanvasDrawingSession ds, float cx, float cy, Color color, float rotationRad)
    {
        Matrix3x2 saved = ds.Transform;
        if (MathF.Abs(rotationRad) > 0.001f)
        {
            ds.Transform = Matrix3x2.CreateRotation(rotationRad, new Vector2(cx, cy)) * saved;
        }

        ds.DrawLine(cx - 2.2f, cy - 4.0f, cx + 2.2f, cy, color, 1.6f, _strokeStyle);
        ds.DrawLine(cx + 2.2f, cy, cx - 2.2f, cy + 4.0f, color, 1.6f, _strokeStyle);
        ds.Transform = saved;
    }

    private static CanvasTextFormat CreateTextFormat(float size, Windows.UI.Text.FontWeight weight, CanvasHorizontalAlignment align) => new()
    {
        FontFamily = "Microsoft YaHei UI",
        FontSize = size,
        FontWeight = weight,
        HorizontalAlignment = align,
        VerticalAlignment = CanvasVerticalAlignment.Center,
        WordWrapping = CanvasWordWrapping.NoWrap,
        TrimmingGranularity = CanvasTextTrimmingGranularity.Character,
        TrimmingSign = CanvasTrimmingSign.Ellipsis
    };

    private static Rect ToRect(GlassRoundedRect r) => new(r.X, r.Y, r.Width, r.Height);

    private static Color WithOpacity(Color c, double opacity) =>
        Color.FromArgb((byte)Math.Clamp(Math.Round(c.A * opacity), 0, 255), c.R, c.G, c.B);
}
