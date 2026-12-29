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
using Windows.UI;

namespace RollCallApp.WinUI3.Controls.LiquidGlass;

/// <summary>
/// Full Apple iOS 26/27 Liquid Glass v5 Separated Floating-Capsule Main Presenter:
/// - 8 separated floating capsules (420x188 idle &lt;-&gt; 468x218 Dynamic Island expand + 24dp shadow margin)
/// - Full 58dp circular-bevel wall refraction + 2.12x/2.65x saturation + orthogonal normal.yx dispersion
///   + 4.6dp 2-stage specular + iOS 27 0.67dp dark lateral hairline + pointer uGlow via Win2D HLSL PixelShaderEffect
/// - Wide 156dp 3-card spotlight flow with strict inverse-clipped neighbor layer (zero double-text)
///   and pure-transparent LensContent convex water droplet refracting &amp; magnifying live student names (+16%)
/// - Integrated cascading melt-drop [⋮] menu (0.95^d parent recede, 1.12x child unfold, 90deg chevron turn)
/// - Exact SDF gap hit-testing exposed for Win32 WS_EX_TRANSPARENT click-through to PowerPoint/Desktop
/// </summary>
public sealed class LiquidGlassFloatingMainPresenter : Grid
{
    private readonly CanvasControl _canvas;
    private readonly Win2dLiquidGlassRenderer _renderer = new();
    private readonly LiquidGlassSpotlightPhysics _spotlight = new();
    private readonly LiquidGlassMenuPhysics _menu = new();
    private readonly Stopwatch _clock = new();

    // Independent per-capsule PressSwell springs
    private readonly LiquidGlassSpring _toggleSwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _moreSwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _winCtrlSwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _primarySwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _strikeSwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);
    private readonly LiquidGlassSpring _resetSwell = new(LiquidGlassSpringSpec.PressSwell, 0.0);

    // Reusable text formats
    private readonly CanvasTextFormat _titleFormat;
    private readonly CanvasTextFormat _heroNameFormat;
    private readonly CanvasTextFormat _neighborNameFormat;
    private readonly CanvasTextFormat _dropletNameFormat;
    private readonly CanvasTextFormat _actionFormat;
    private readonly CanvasTextFormat _menuLabelFormat;
    private readonly CanvasTextFormat _menuDetailFormat;

    private Window? _hostWindow;
    private DesktopBackdropSampler? _sampler;
    private MainWindowMenuBindings? _menuBindings;

    private CanvasRenderTarget? _lensCompositeTarget;
    private CanvasRenderTarget? _menuBackdropTarget;
    private int _offscreenW;
    private int _offscreenH;
    private float _offscreenDpi;

    private bool _isDark;
    private bool _liveRefraction = true;
    private bool _showPreviewWallpaper;
    private bool _isRendering;
    private double _lastTickSec;
    private bool _disposed;

    // Displayed session state
    private string _windowTitle = AppSettings.DefaultWindowTitle;
    private string _displayName = RollCallSessionController.InitialDisplayText;
    private bool _isEmptyPool;
    private SessionActionButtonState _actionState = SessionActionButtonState.Ready;
    private string _strikeLabel = "划掉";
    private bool _canStrike;
    private bool _canReset;
    private bool _autoExcludeEnabled;
    private bool _alwaysOnTop = true;
    private bool _hasAvailableUpdate;

    // Strikeout animation overlay state (0 = idle, >0 = active)
    private double _strikeLineProgress;
    private double _strikeTextOpacity = 1.0;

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
    private ComputedMenuCardLayout[] _lastMenuLayouts = Array.Empty<ComputedMenuCardLayout>();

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

    public bool IsMenuOpen => _menu.HasVisibleCards;
    public bool IsExpanded => _spotlight.Phase != LiquidGlassSpotlightPhase.Idle || _spotlight.ExpandProgress > 0.05;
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
            ReleaseAllSwells();
            InvalidateCanvas();
        };
        RightTapped += (_, e) =>
        {
            Point pt = e.GetPosition(this);
            if (HitTestInteractive(pt))
            {
                ToggleCascadingMenu();
                e.Handled = true;
            }
        };
    }

    internal void AttachHost(Window window, MainWindowMenuBindings menuBindings)
    {
        _hostWindow = window;
        _menuBindings = menuBindings;
        _sampler?.Dispose();
        _sampler = new DesktopBackdropSampler(window);
        InvalidateCanvas();
    }

    public void ApplyTheme(bool isDark, bool liveRefraction)
    {
        _isDark = isDark;
        _liveRefraction = liveRefraction;
        if (_sampler is not null)
        {
            _sampler.SetCaptureExclusionEnabled(liveRefraction && !_showPreviewWallpaper);
        }

        InvalidateCanvas();
    }

    public void SetActive(bool active)
    {
        if (!active)
        {
            CloseMenu(animate: false);
            StopLoop();
            _sampler?.SetCaptureExclusionEnabled(false);
        }
        else
        {
            if (_sampler is not null)
            {
                _sampler.SetCaptureExclusionEnabled(_liveRefraction && !_showPreviewWallpaper);
            }

            InvalidateCanvas();
        }
    }

    public void SetTitle(string title)
    {
        _windowTitle = string.IsNullOrWhiteSpace(title) ? AppSettings.DefaultWindowTitle : title.Trim();
        InvalidateCanvas();
    }

    public void SetTopBarState(bool autoExclude, bool alwaysOnTop, bool hasUpdate)
    {
        _autoExcludeEnabled = autoExclude;
        _alwaysOnTop = alwaysOnTop;
        _hasAvailableUpdate = hasUpdate;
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
        _strikeLabel = state.TempExcludeButtonText;
        _canStrike = state.CanTempExclude && _spotlight.Phase == LiquidGlassSpotlightPhase.Idle;
        _canReset = state.CanTempReset && _spotlight.Phase == LiquidGlassSpotlightPhase.Idle;
        InvalidateCanvas();
    }

    public void SetStaticDisplay(string text, bool isEmptyPool)
    {
        _displayName = text;
        _isEmptyPool = isEmptyPool;
        InvalidateCanvas();
    }

    public void SetStrikeoutVisual(double textOpacity, double lineProgress)
    {
        _strikeTextOpacity = Math.Clamp(textOpacity, 0.0, 1.0);
        _strikeLineProgress = Math.Clamp(lineProgress, 0.0, 1.0);
        InvalidateCanvas();
    }

    public void StartSpotlightRolling(IReadOnlyList<string> activePool)
    {
        CloseMenu(animate: false);
        _strikeLineProgress = 0.0;
        _strikeTextOpacity = 1.0;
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

    public void ResetSpotlightToIdle(string displayName, bool isEmptyPool)
    {
        _displayName = displayName;
        _isEmptyPool = isEmptyPool;
        _strikeLineProgress = 0.0;
        _strikeTextOpacity = 1.0;
        _spotlight.ResetToIdle(displayName);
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
            _lastMenuLayouts = Array.Empty<ComputedMenuCardLayout>();
            MenuOpenChanged?.Invoke(false);
        }

        InvalidateCanvas();
    }

    /// <summary>
    /// Exact SDF hit test used by TransparentWindowHelper dynamic gap click-through:
    /// returns true when pointer is over any floating capsule or open menu card,
    /// returns false when pointer is in transparent air between capsules.
    /// </summary>
    public bool HitTestInteractive(Point dipPoint)
    {
        double w = ActualWidth > 10.0 ? ActualWidth : UiStyleWindowMetrics.MainLiquidGlassCompact.Width;
        double h = ActualHeight > 10.0 ? ActualHeight : UiStyleWindowMetrics.MainLiquidGlassCompact.Height;
        LiquidGlassIslandFrame frame = LiquidGlassIslandLayout.Compute(w, h, _spotlight.ExpandProgress);

        GlassRoundedRect[]? menuRects = null;
        if (_lastMenuLayouts.Length > 0)
        {
            menuRects = new GlassRoundedRect[_lastMenuLayouts.Length];
            for (int i = 0; i < _lastMenuLayouts.Length; i++)
            {
                menuRects[i] = _lastMenuLayouts[i].Rect;
            }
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
        StopLoop();
        _sampler?.Dispose();
        _sampler = null;
        ResetOffscreenResources();
        _renderer.Dispose();

        _titleFormat.Dispose();
        _heroNameFormat.Dispose();
        _neighborNameFormat.Dispose();
        _dropletNameFormat.Dispose();
        _actionFormat.Dispose();
        _menuLabelFormat.Dispose();
        _menuDetailFormat.Dispose();
        _strokeStyle.Dispose();

        _canvas.Draw -= OnCanvasDraw;
        _canvas.RemoveFromVisualTree();
    }

    public void SetPreviewWallpaper(bool enabled)
    {
        _showPreviewWallpaper = enabled;
        if (_sampler is not null)
        {
            _sampler.SetCaptureExclusionEnabled(_liveRefraction && !enabled);
        }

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
        _canStrike = displayName != RollCallSessionController.InitialDisplayText;
        _canReset = false;
        _strikeLineProgress = 0.0;
        _strikeTextOpacity = 1.0;
        _menu.Close(animate: false);
        _lastMenuLayouts = Array.Empty<ComputedMenuCardLayout>();
        _spotlight.ResetToIdle(displayName);
        StopLoop();
        InvalidateCanvas();
    }

    public void SnapPreviewSpotlightRolling(IReadOnlyList<string> roster, string centerName, bool isDark)
    {
        _isDark = isDark;
        _displayName = centerName;
        _isEmptyPool = false;
        _actionState = SessionActionButtonState.Rolling;
        _strikeLabel = "划掉";
        _canStrike = false;
        _canReset = false;
        _menu.Close(animate: false);
        _lastMenuLayouts = Array.Empty<ComputedMenuCardLayout>();
        _spotlight.SnapPreviewRolling(roster, centerName);
        StopLoop();
        InvalidateCanvas();
    }

    public void SnapPreviewCascadingMenu(string openSubmenuKey = "style")
    {
        _isDark = false;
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

        StopLoop();
        InvalidateCanvas();
    }
#endif

    // =========================================================================
    // Cascading Menu Construction & Execution
    // =========================================================================

    private void OpenRootMenu(bool animate)
    {
        LiquidGlassMenuEntry[] rootItems = BuildRootMenuItems();
        _menu.OpenRoot(rootItems, widthDip: 212.0, animate: animate);
        MenuOpenChanged?.Invoke(true);
        if (animate && UiMotion.IsEnabled)
        {
            StartLoop();
        }

        InvalidateCanvas();
    }

    private LiquidGlassMenuEntry[] BuildRootMenuItems()
    {
        var list = new List<LiquidGlassMenuEntry>();
        UpdateReleaseInfo? update = _menuBindings?.GetAvailableUpdate();
        if (update is not null)
        {
            list.Add(new LiquidGlassMenuEntry("update_banner", $"发现新版本 {update.TagName}", IsAccent: true));
            list.Add(new LiquidGlassMenuEntry("sep_upd", string.Empty, IsSeparator: true));
        }

        bool liveRefract = _menuBindings?.IsLiquidGlassDesktopRefractionEnabled() ?? _liveRefraction;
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
        list.Add(new LiquidGlassMenuEntry("autohide", "贴边自动隐藏", IsChecked: _menuBindings?.IsEdgeAutoHideEnabled() ?? true));
        list.Add(new LiquidGlassMenuEntry("anim", "抽取动效", IsChecked: _menuBindings?.IsReelAnimationEnabled() ?? true));
        list.Add(new LiquidGlassMenuEntry("sep4", string.Empty, IsSeparator: true));
        list.Add(new LiquidGlassMenuEntry("check_update", $"检查更新... (v{_menuBindings?.AppVersion ?? "3.9.0"})"));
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
    // Pointer Interaction, Drag Handles & Independent PressSwell
    // =========================================================================

    private void OnPresenterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        Point pt = e.GetCurrentPoint(this).Position;
        _pointerX = pt.X;
        _pointerY = pt.Y;
        _pointerInside = true;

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
        if (_menu.HasVisibleCards && _lastMenuLayouts.Length > 0)
        {
            bool changed = false;
            bool hitSub = false;
            for (int c = _lastMenuLayouts.Length - 1; c >= 0; c--)
            {
                int row = LiquidGlassMenuPhysics.HitTestRowIndex(_lastMenuLayouts[c], pt.X, pt.Y);
                if (_lastMenuLayouts[c].Card.HoveredItemIndex != row)
                {
                    _lastMenuLayouts[c].Card.HoveredItemIndex = row;
                    changed = true;
                }

                if (c > 0 && _lastMenuLayouts[c].Rect.ContainsPoint(pt.X, pt.Y))
                {
                    hitSub = true;
                }

                // Hovering over a submenu trigger on root card opens its cascading submenu smoothly
                if (c == 0 && !hitSub && row >= 0 && row < _lastMenuLayouts[0].Card.Items.Count)
                {
                    LiquidGlassMenuEntry entry = _lastMenuLayouts[0].Card.Items[row];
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

        Point pt = e.GetCurrentPoint(this).Position;
        _pointerX = pt.X;
        _pointerY = pt.Y;
        _pressOrigin = pt;
        _heroDragMoved = false;

        // Handle clicks while cascading menu is open
        if (_menu.HasVisibleCards && _lastMenuLayouts.Length > 0)
        {
            for (int c = _lastMenuLayouts.Length - 1; c >= 0; c--)
            {
                int row = LiquidGlassMenuPhysics.HitTestRowIndex(_lastMenuLayouts[c], pt.X, pt.Y);
                if (row >= 0)
                {
                    ExecuteMenuEntry(_lastMenuLayouts[c].Card.Items[row], c, row);
                    e.Handled = true;
                    return;
                }

                if (_lastMenuLayouts[c].Rect.ContainsPoint(pt.X, pt.Y))
                {
                    e.Handled = true;
                    return;
                }
            }

            // Clicked outside menu cards -> light-dismiss (unless clicking [⋮] again, which also closes)
            CloseMenu(animate: true);
            e.Handled = true;
            return;
        }

        LiquidGlassHitPart part = LiquidGlassIslandLayout.HitTestPart(_lastFrame, pt.X, pt.Y);
        _pressedPart = part;

        if (part == LiquidGlassHitPart.TitlePill && _hostWindow is not null)
        {
            // Immediate drag on [随机点名] title pill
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
                    if (_canReset) ResetClicked?.Invoke();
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
        !_resetSwell.IsSettled();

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

        bool menuWasVisible = _menu.HasVisibleCards;
        _spotlight.Step(dt);
        _menu.Step(dt);
        _toggleSwell.Step(dt);
        _moreSwell.Step(dt);
        _winCtrlSwell.Step(dt);
        _primarySwell.Step(dt);
        _strikeSwell.Step(dt);
        _resetSwell.Step(dt);

        if (menuWasVisible && !_menu.HasVisibleCards)
        {
            _lastMenuLayouts = Array.Empty<ComputedMenuCardLayout>();
            MenuOpenChanged?.Invoke(false);
        }

        InvalidateCanvas();

        if (!_spotlight.IsAnimating && !_menu.IsAnimating && !HasActiveSprings())
        {
            StopLoop();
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
        _menuBackdropTarget?.Dispose();
        _menuBackdropTarget = null;
        _offscreenW = 0;
        _offscreenH = 0;
    }

    private void EnsureOffscreenTargets(ICanvasResourceCreator creator, float w, float h, float dpi)
    {
        int iw = Math.Max(16, (int)Math.Ceiling(w));
        int ih = Math.Max(16, (int)Math.Ceiling(h));
        if (_lensCompositeTarget is not null &&
            _menuBackdropTarget is not null &&
            _offscreenW == iw &&
            _offscreenH == ih &&
            Math.Abs(_offscreenDpi - dpi) < 0.5f)
        {
            return;
        }

        _lensCompositeTarget?.Dispose();
        _menuBackdropTarget?.Dispose();
        _lensCompositeTarget = new CanvasRenderTarget(creator, iw, ih, dpi);
        _menuBackdropTarget = new CanvasRenderTarget(creator, iw, ih, dpi);
        _offscreenW = iw;
        _offscreenH = ih;
        _offscreenDpi = dpi;
    }

    // =========================================================================
    // Core Win2D Rendering Pass (8 Floating Islands + Droplet + Cascading Menu)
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
            if (_sampler.TryRefresh(highFrequency: _isRendering || _isDraggingWindow))
            {
                backdrop = _renderer.GetOrUpdateDesktopBitmap(sender, _sampler, dpi);
            }
        }

        LiquidGlassIslandFrame frame = LiquidGlassIslandLayout.Compute(
            w,
            h,
            _spotlight.ExpandProgress,
            topOriginOffsetY: UiStyleWindowMetrics.LiquidGlassShadowMarginDip);
        _lastFrame = frame;

        bool drawToMenuBuffer = _menu.HasVisibleCards;
        if (drawToMenuBuffer || _spotlight.DropletPresence > 0.01)
        {
            EnsureOffscreenTargets(sender, w, h, dpi);
        }

        if (drawToMenuBuffer && _menuBackdropTarget is not null)
        {
            // Render main floating islands + backdrop into _menuBackdropTarget so cascading menu cards
            // refract BOTH the desktop AND the main pills underneath!
            using (CanvasDrawingSession mds = _menuBackdropTarget.CreateDrawingSession())
            {
                mds.Clear(Colors.Transparent);
                if (backdrop is not null)
                {
                    mds.DrawImage(backdrop);
                }

                DrawFloatingIslandsScene(mds, sender, backdrop, frame, dpi, ultra);
            }

            // Gently frost the elevated menu backdrop into the idle _lensCompositeTarget so cascading
            // menu rows stay effortlessly crisp while curved 18dp glass bevels refract underlying hues.
            ICanvasImage menuSource = _menuBackdropTarget;
            if (_lensCompositeTarget is not null)
            {
                using (CanvasDrawingSession bds = _lensCompositeTarget.CreateDrawingSession())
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

                menuSource = _lensCompositeTarget;
            }

            // Copy rendered islands directly to screen (or keep gaps transparent on live desktop)
            DrawFloatingIslandsScene(ds, sender, backdrop, frame, dpi, ultra);
            DrawCascadingMenu(ds, sender, menuSource, frame, w, h, dpi, ultra);
        }
        else
        {
            DrawFloatingIslandsScene(ds, sender, backdrop, frame, dpi, ultra);
        }
    }

    private void DrawFloatingIslandsScene(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        ICanvasImage? backdrop,
        LiquidGlassIslandFrame frame,
        float dpi,
        bool ultra)
    {
        // Row 1: Separated Top Capsules
        DrawCapsule(ds, creator, backdrop, frame.TitlePill, 0.0, bevel: 14, refraction: 42, dispersion: 3.6, dpi, ultra, LiquidGlassHitPart.TitlePill, shadowBlur: 18f, shadowY: 6f);
        DrawCapsule(ds, creator, backdrop, frame.TogglePill, _toggleSwell.Value, bevel: 14, refraction: 42, dispersion: 3.6, dpi, ultra, LiquidGlassHitPart.AutoExcludeButton, shadowBlur: 18f, shadowY: 6f);
        DrawCapsule(ds, creator, backdrop, frame.MoreCircle, _moreSwell.Value, bevel: 13, refraction: 40, dispersion: 3.4, dpi, ultra, LiquidGlassHitPart.MoreCircle, shadowBlur: 18f, shadowY: 6f, swellX: 0.14, swellY: 0.14);
        DrawCapsule(ds, creator, backdrop, frame.WinCtrlPill, _winCtrlSwell.Value, bevel: 14, refraction: 42, dispersion: 3.6, dpi, ultra, LiquidGlassHitPart.CloseButton, shadowBlur: 18f, shadowY: 6f);

        DrawTopRowGlyphs(ds, creator, frame);

        // Row 2: Full-Stadium Dynamic Island Hero Capsule (bold 58dp circular-bevel wall refraction)
        Win2dLiquidGlassRenderer.DrawCutoutShadow(ds, creator, frame.HeroPill, blurDip: 24f, offsetYDip: 10f, _isDark);
        LiquidGlassMaterialSpec heroSpec = LiquidGlassMaterialSpec.CreateHeroPane(_isDark, ultra);
        if (_pointerInside && frame.HeroPill.ContainsPoint(_pointerX, _pointerY))
        {
            heroSpec = heroSpec with { GlowIntensity = 0.24 };
        }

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

        DrawHeroContent(ds, creator, backdrop, frame, heroSpec, dpi);

        // Row 3: 3 Separated Colorless Crystal Action Capsules
        bool isRolling = _actionState == SessionActionButtonState.Rolling;
        double tintR = isRolling ? 1.0 : -1.0;
        double tintG = isRolling ? 0.23 : -1.0;
        double tintB = isRolling ? 0.19 : -1.0;
        double tintA = isRolling ? (_isDark ? 0.22 : 0.14) : -1.0;

        DrawCapsule(ds, creator, backdrop, frame.PrimaryPill, _primarySwell.Value, bevel: 17, refraction: 50, dispersion: 4.0, dpi, ultra, LiquidGlassHitPart.PrimaryPill, shadowBlur: 20f, shadowY: 8f, tintR: tintR, tintG: tintG, tintB: tintB, tintA: tintA);
        DrawCapsule(ds, creator, backdrop, frame.StrikePill, _strikeSwell.Value, bevel: 17, refraction: 50, dispersion: 4.0, dpi, ultra, LiquidGlassHitPart.StrikePill, shadowBlur: 20f, shadowY: 8f);
        DrawCapsule(ds, creator, backdrop, frame.ResetCircle, _resetSwell.Value, bevel: 16, refraction: 48, dispersion: 3.8, dpi, ultra, LiquidGlassHitPart.ResetCircle, shadowBlur: 20f, shadowY: 8f, swellX: 0.14, swellY: 0.14);

        DrawBottomRowGlyphs(ds, creator, frame);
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
        LiquidGlassHitPart partHint,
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
        GlassRoundedRect drawRect = sw > 0.005
            ? rect.Inflate(rect.Width * swellX * 0.5 * sw, rect.Height * swellY * 0.5 * sw)
            : rect;

        Win2dLiquidGlassRenderer.DrawCutoutShadow(ds, creator, drawRect, shadowBlur, shadowY, _isDark);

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

    private void DrawTopRowGlyphs(CanvasDrawingSession ds, ICanvasResourceCreator creator, LiquidGlassIslandFrame frame)
    {
        Color primaryInk = _isDark ? Color.FromArgb(245, 250, 252, 255) : Color.FromArgb(236, 18, 24, 38);
        Color subtleInk = _isDark ? Color.FromArgb(215, 232, 238, 250) : Color.FromArgb(215, 32, 40, 56);
        Color accentBlue = _isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255);
        Color dividerCol = _isDark ? Color.FromArgb(55, 255, 255, 255) : Color.FromArgb(40, 18, 28, 46);

        // [随机点名] Title pill text
        string shortTitle = _windowTitle.Length > 6 ? _windowTitle[..6] : _windowTitle;
        ds.DrawText(shortTitle, ToRect(frame.TitlePill), primaryInk, _titleFormat);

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

        // Crisp hairline divider inside TogglePill
        ds.DrawLine(
            (float)frame.TogglePill.CenterX,
            (float)frame.TogglePill.Y + 9f,
            (float)frame.TogglePill.CenterX,
            (float)frame.TogglePill.Bottom - 9f,
            dividerCol,
            1.0f);

        // Left icon: Checkmark (draw-and-exclude)
        DrawCheckmarkIcon(ds, (float)frame.AutoExcludeZone.CenterX, (float)frame.AutoExcludeZone.CenterY, _autoExcludeEnabled ? accentBlue : subtleInk);

        // Right icon: Pin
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
        ICanvasImage? backdrop,
        LiquidGlassIslandFrame frame,
        in LiquidGlassMaterialSpec heroSpec,
        float dpi)
    {
        Color primaryInk = _isDark ? Color.FromArgb(250, 252, 254, 255) : Color.FromArgb(245, 16, 22, 34);
        Color mutedInk = _isDark ? Color.FromArgb(165, 220, 228, 244) : Color.FromArgb(152, 46, 54, 72);

        double dropletPresence = _spotlight.DropletPresence;
        if (dropletPresence <= 0.02)
        {
            // Idle / Result centered readout inside the full-stadium hero capsule
            string text = _isEmptyPool ? RollCallSessionController.EmptyPoolDisplayText : _displayName;
            _heroNameFormat.FontSize = text.Length >= 7 ? 20.0f : (text.Length >= 5 ? 24.0f : 31.0f);
            Color ink = _isEmptyPool ? mutedInk : WithOpacity(primaryInk, _strikeTextOpacity);
            ds.DrawText(text, ToRect(frame.HeroPill), ink, _heroNameFormat);

            if (_strikeLineProgress > 0.01)
            {
                float halfSpan = Math.Clamp(text.Length * 17f + 12f, 44f, (float)frame.HeroPill.Width * 0.42f);
                float x0 = (float)frame.HeroPill.CenterX - halfSpan;
                float x1 = x0 + halfSpan * 2f * (float)_strikeLineProgress;
                float cy = (float)frame.HeroPill.CenterY;
                ds.DrawLine(x0, cy, x1, cy, Color.FromArgb(235, 255, 59, 48), 2.8f, _strokeStyle);
            }

            return;
        }

        // Wide 156dp 3-card spotlight stream + pure-transparent LensContent convex water droplet!
        SpotlightCardSample[] cards = _spotlight.GetVisibleCards();
        GlassRoundedRect dropletRect = LiquidGlassIslandLayout.ComputeSpotlightDropletRect(
            frame.HeroPill,
            dropletScale: 0.72 + 0.28 * dropletPresence,
            tapticScale: _spotlight.TapticScale);

        using CanvasGeometry heroGeom = CanvasGeometry.CreateRoundedRectangle(
            creator,
            (float)frame.HeroPill.X + 4f,
            (float)frame.HeroPill.Y + 4f,
            (float)frame.HeroPill.Width - 8f,
            (float)frame.HeroPill.Height - 8f,
            (float)Math.Max(0.0, frame.HeroPill.EffectiveRadius - 4.0),
            (float)Math.Max(0.0, frame.HeroPill.EffectiveRadius - 4.0));
        using CanvasGeometry dropletGeom = CanvasGeometry.CreateRoundedRectangle(
            creator,
            (float)dropletRect.X,
            (float)dropletRect.Y,
            (float)dropletRect.Width,
            (float)dropletRect.Height,
            (float)dropletRect.EffectiveRadius,
            (float)dropletRect.EffectiveRadius);

        // Pass 1: Muted neighbor names STRICTLY OUTSIDE the water droplet (zero double-text ghosting!)
        using CanvasGeometry outsideDropletClip = heroGeom.CombineWith(dropletGeom, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
        using (ds.CreateLayer(1.0f, outsideDropletClip))
        {
            for (int i = 0; i < cards.Length; i++)
            {
                SpotlightCardSample card = cards[i];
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

        // Pass 2: LensContent Composite — render hero glass + crisp student names into _lensCompositeTarget,
        // then run the ACTUAL HLSL PixelShaderEffect (mode=1, tint=0, -6.2dp outward bevel, 8.2dp dispersion,
        // lensMagnify=1.16) directly over the text so the droplet optically magnifies & refracts the name!
        if (_lensCompositeTarget is not null)
        {
            using (CanvasDrawingSession lds = _lensCompositeTarget.CreateDrawingSession())
            {
                lds.Clear(Colors.Transparent);
                if (backdrop is not null)
                {
                    lds.DrawImage(backdrop);
                }

                // Seed the droplet's optical source with the refracted hero glass surface
                _renderer.DrawGlassElement(lds, creator, backdrop, frame.HeroPill, heroSpec, dpi, _isDark);

                // Draw crisp live student card(s) sliding through the droplet lens
                for (int i = 0; i < cards.Length; i++)
                {
                    SpotlightCardSample card = cards[i];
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

            // Cutout outer lift shadow around the transparent water droplet
            Win2dLiquidGlassRenderer.DrawCutoutShadow(ds, creator, dropletRect, blurDip: 14f, offsetYDip: 5f, _isDark, opacityScale: (float)(0.75 * dropletPresence));

            // Run GPU RaisedTransparentLens shader over _lensCompositeTarget (+16% magnification + 8.2dp prism lip!)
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

            // If GPU PixelShaderEffect is unavailable (software fallback), draw magnified student text inside the droplet
            if (!_renderer.IsGpuShaderActive)
            {
                using (ds.CreateLayer((float)dropletPresence, dropletGeom))
                {
                    Matrix3x2 savedMat = ds.Transform;
                    float mag = (float)LiquidGlassOptics.DropletTextMagnification;
                    ds.Transform = Matrix3x2.CreateScale(mag, mag, new Vector2((float)dropletRect.CenterX, (float)dropletRect.CenterY)) * savedMat;
                    for (int i = 0; i < cards.Length; i++)
                    {
                        SpotlightCardSample card = cards[i];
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

            // Crisp traveling diagonal gleam sweep on each Taptic crossing tick
            if (_spotlight.GleamProgress < 1.0)
            {
                using (ds.CreateLayer((float)(dropletPresence * (1.0 - _spotlight.GleamProgress) * 0.55), dropletGeom))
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

    private void DrawBottomRowGlyphs(CanvasDrawingSession ds, ICanvasResourceCreator creator, LiquidGlassIslandFrame frame)
    {
        Color appleBlue = _isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255);
        Color appleRed = _isDark ? Color.FromArgb(255, 255, 86, 78) : Color.FromArgb(255, 232, 46, 38);
        Color ink = _isDark ? Color.FromArgb(242, 248, 252, 255) : Color.FromArgb(236, 18, 24, 38);
        Color disabledInk = _isDark ? Color.FromArgb(100, 210, 218, 236) : Color.FromArgb(92, 34, 42, 60);

        // Primary Pill: [▶ 点名] / [■ 停止] / [揭晓中…]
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
        double pScale = 1.0 + 0.05 * pSw;
        using (ds.CreateLayer(1.0f))
        {
            Matrix3x2 saved = ds.Transform;
            if (pSw > 0.005)
            {
                ds.Transform = Matrix3x2.CreateScale((float)pScale, (float)pScale, new Vector2((float)frame.PrimaryPill.CenterX, (float)frame.PrimaryPill.CenterY)) * saved;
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
                DrawPlayTriangle(ds, creator, ix, iy, primaryInk);
                ds.DrawText(primaryText, new Rect(frame.PrimaryPill.X + 14, frame.PrimaryPill.Y, frame.PrimaryPill.Width - 14, frame.PrimaryPill.Height), primaryInk, _actionFormat);
            }
            else
            {
                ds.DrawText(primaryText, ToRect(frame.PrimaryPill), primaryInk, _actionFormat);
            }

            ds.Transform = saved;
        }

        // Strike Pill: [划掉 / 剩余 X 人]
        Color strikeInk = _canStrike ? ink : disabledInk;
        _actionFormat.FontSize = _strikeLabel.Length >= 5 ? 13.5f : 15.0f;
        ds.DrawText(_strikeLabel, ToRect(frame.StrikePill), strikeInk, _actionFormat);
        _actionFormat.FontSize = 15.0f;

        // Reset Circle: [↺]
        Color resetInk = _canReset ? ink : disabledInk;
        DrawResetArcIcon(ds, creator, (float)frame.ResetCircle.CenterX, (float)frame.ResetCircle.CenterY, resetInk);
    }

    private void DrawCascadingMenu(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        ICanvasImage menuBackdrop,
        LiquidGlassIslandFrame frame,
        float w,
        float h,
        float dpi,
        bool ultra)
    {
        ComputedMenuCardLayout[] layouts = _menu.ComputeCardLayouts(frame.MoreCircle, w, h, margin: 12.0);
        _lastMenuLayouts = layouts;

        Color primaryInk = _isDark ? Color.FromArgb(248, 250, 252, 255) : Color.FromArgb(242, 18, 24, 38);
        Color subtleInk = _isDark ? Color.FromArgb(175, 210, 220, 238) : Color.FromArgb(158, 56, 66, 86);
        Color accentBlue = _isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 118, 255);
        Color sepCol = _isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(34, 18, 28, 46);
        Color hoverFill = _isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(38, 0, 122, 255);

        for (int c = 0; c < layouts.Length; c++)
        {
            ComputedMenuCardLayout layout = layouts[c];
            if (layout.Alpha <= 0.02)
            {
                continue;
            }

            // Cutout outer drop shadow
            Win2dLiquidGlassRenderer.DrawCutoutShadow(ds, creator, layout.Rect, blurDip: 22f, offsetYDip: 10f, _isDark, (float)layout.Alpha);

            // Refracting Liquid Glass card over desktop + underlying main pills
            LiquidGlassMaterialSpec cardSpec = LiquidGlassMaterialSpec.CreateMenuCard(_isDark, ultra, layout.Alpha);
            _renderer.DrawGlassElement(ds, creator, menuBackdrop, layout.Rect, cardSpec, dpi, _isDark, opacity: (float)layout.Alpha);

            // Draw menu rows scaled cleanly with card recession (0.95^d) and card alpha
            float scale = (float)layout.Scale;
            using (ds.CreateLayer((float)layout.Alpha))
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

            // Subtle recede dim scrim on parent card when child submenu is open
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
    // Crisp Apple-Weight Vector Icons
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

        // Clean Apple thumbtack silhouette
        ds.DrawLine(cx - 3.5f, cy - 5.0f, cx + 3.5f, cy - 5.0f, color, 1.75f, _strokeStyle);
        ds.DrawLine(cx - 2.4f, cy - 4.6f, cx - 3.2f, cy + 0.8f, color, 1.55f, _strokeStyle);
        ds.DrawLine(cx + 2.4f, cy - 4.6f, cx + 3.2f, cy + 0.8f, color, 1.55f, _strokeStyle);
        ds.DrawLine(cx - 4.6f, cy + 1.0f, cx + 4.6f, cy + 1.0f, color, 1.75f, _strokeStyle);
        ds.DrawLine(cx, cy + 1.4f, cx, cy + 6.0f, color, 1.75f, _strokeStyle);
        ds.Transform = saved;
    }

    private static void DrawPlayTriangle(CanvasDrawingSession ds, ICanvasResourceCreator creator, float cx, float cy, Color color)
    {
        using var pb = new CanvasPathBuilder(creator);
        pb.BeginFigure(cx - 4.0f, cy - 5.5f);
        pb.AddLine(cx + 5.8f, cy);
        pb.AddLine(cx - 4.0f, cy + 5.5f);
        pb.EndFigure(CanvasFigureLoop.Closed);
        using CanvasGeometry geom = CanvasGeometry.CreatePath(pb);
        ds.FillGeometry(geom, color);
    }

    private void DrawResetArcIcon(CanvasDrawingSession ds, ICanvasResourceCreator creator, float cx, float cy, Color color)
    {
        const float r = 6.5f;
        using var pb = new CanvasPathBuilder(creator);
        const int segs = 22;
        float startRad = -MathF.PI * 0.65f;
        float sweepRad = MathF.PI * 1.55f;
        for (int i = 0; i <= segs; i++)
        {
            float a = startRad + sweepRad * (i / (float)segs);
            float x = cx + MathF.Cos(a) * r;
            float y = cy + MathF.Sin(a) * r;
            if (i == 0) pb.BeginFigure(x, y);
            else pb.AddLine(x, y);
        }

        pb.EndFigure(CanvasFigureLoop.Open);
        using CanvasGeometry arc = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(arc, color, 1.85f, _strokeStyle);

        // Counter-clockwise arrow head at start
        float ax = cx + MathF.Cos(startRad) * r;
        float ay = cy + MathF.Sin(startRad) * r;
        ds.DrawLine(ax, ay, ax - 3.6f, ay + 1.4f, color, 1.8f, _strokeStyle);
        ds.DrawLine(ax, ay, ax + 1.6f, ay + 3.4f, color, 1.8f, _strokeStyle);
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
