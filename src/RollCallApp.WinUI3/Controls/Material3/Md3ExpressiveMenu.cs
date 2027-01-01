#nullable enable
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace RollCallApp.WinUI3.Controls.Material3;

/// <summary>
/// Native Android 16 Material 3 Expressive cascading popup menu replacing WinUI's Fluent MenuFlyout
/// when Material 3 mode is active. Features Monet SurfaceHigh rounded cards (20dp), Expressive pill
/// rows with Ink Ripple &amp; SpatialFast press morphing, cached Monet color swatches, WorkArea clamping,
/// spring open/close animations, and full keyboard navigation (Up/Down/Left/Right/Enter/Space/Esc).
/// </summary>
internal sealed class Md3ExpressiveMenu : IDisposable
{
    private static readonly SolidColorBrush s_transparent = new(Colors.Transparent);

    private static readonly (MonetSeedPreset Preset, string Label, SolidColorBrush Swatch)[] s_monetPresets =
    [
        (MonetSeedPreset.System,    "跟随系统", new SolidColorBrush(Color.FromArgb(255, 118, 128, 146))),
        (MonetSeedPreset.PixelBlue, "Pixel 蓝", new SolidColorBrush(Color.FromArgb(255, 44, 98, 184))),
        (MonetSeedPreset.Sage,      "鼠尾草",   new SolidColorBrush(Color.FromArgb(255, 58, 115, 76))),
        (MonetSeedPreset.Lavender,  "淡紫灰",   new SolidColorBrush(Color.FromArgb(255, 107, 84, 158))),
        (MonetSeedPreset.Sand,      "暖陶砂",   new SolidColorBrush(Color.FromArgb(255, 156, 94, 62))),
        (MonetSeedPreset.Slate,     "静谧青",   new SolidColorBrush(Color.FromArgb(255, 46, 112, 122)))
    ];

    private sealed record SubmenuTriggerMeta(string Key, double OffsetY);

    private readonly MainWindowMenuBindings _bindings;
    private readonly Popup _popup;
    private readonly Canvas _overlayCanvas = new() { Background = s_transparent };
    private readonly Grid _cardsHost = new() { ColumnSpacing = 8 };
    private readonly Border _rootCard;
    private readonly StackPanel _rootList = new() { Spacing = 2 };
    private readonly CompositeTransform _rootTransform = new();

    private readonly Border _subCard;
    private readonly StackPanel _subList = new() { Spacing = 2 };
    private readonly CompositeTransform _subTransform = new();

    private readonly List<Md3RippleButton> _rootButtons = new(16);
    private readonly List<Md3RippleButton> _subButtons = new(8);
    private readonly Dictionary<Md3RippleButton, SubmenuTriggerMeta> _submenuMeta = new(4);

    private readonly Stopwatch _clock = new();
    private readonly Md3SpringState _openSpring = new(Md3SpringState.SpatialFast, 0.0);
    private readonly Md3SpringState _subSpring = new(Md3SpringState.SpatialFast, 0.0);

    private bool _isRendering;
    private bool _isClosing;
    private double _lastTickSec;
    private string? _activeSubKey;
    private Md3RippleButton? _activeParentRow;
    private Md3ThemeBrushes? _brushes;
    private double _subOffsetY;
    private bool _subOpensLeft;
    private bool _disposed;

    public bool IsOpen => _popup.IsOpen && !_isClosing;

    public Md3ExpressiveMenu(MainWindowMenuBindings bindings)
    {
        _bindings = bindings;

        _rootCard = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            MinWidth = 228,
            RenderTransformOrigin = new Point(1.0, 0.0),
            RenderTransform = _rootTransform,
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 28),
            Child = _rootList
        };

        _subCard = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            MinWidth = 196,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0.0, 0.0),
            RenderTransform = _subTransform,
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 32),
            Child = _subList
        };

        _cardsHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _cardsHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_rootCard, 0);
        Grid.SetColumn(_subCard, 1);
        _cardsHost.Children.Add(_rootCard);
        _cardsHost.Children.Add(_subCard);

        _overlayCanvas.Children.Add(_cardsHost);
        _overlayCanvas.KeyDown += OnMenuKeyDown;

        _popup = new Popup
        {
            IsLightDismissEnabled = true,
            ShouldConstrainToRootBounds = false,
            Child = _overlayCanvas
        };

        _popup.Closed += (_, _) =>
        {
            StopAnimation();
            _isClosing = false;
            _activeSubKey = null;
            _activeParentRow = null;
            _subCard.Visibility = Visibility.Collapsed;
            _bindings.OnMenuClosed();
        };
    }

    public void ShowAt(FrameworkElement anchor, Md3ThemeBrushes brushes, Window? hostWindow = null)
    {
        if (_disposed || anchor.XamlRoot is null)
        {
            return;
        }

        if (_popup.IsOpen && !_isClosing)
        {
            Close(animate: true);
            return;
        }

        if (_popup.IsOpen)
        {
            _isClosing = false;
            StopAnimation();
            _popup.IsOpen = false;
        }

        _brushes = brushes;
        _isClosing = false;
        _activeSubKey = null;
        _activeParentRow = null;
        _subCard.Visibility = Visibility.Collapsed;
        _subSpring.Snap(0.0);

        ApplyCardTheme(brushes);
        RebuildRootItems(brushes);

        _bindings.OnMenuOpening();

        _popup.XamlRoot = anchor.XamlRoot;
        _popup.RequestedTheme = anchor.ActualTheme;

        // Position root card anchored right-aligned below the [...] icon button
        GeneralTransform gt = anchor.TransformToVisual(null);
        Point anchorTopLeft = gt.TransformPoint(new Point(0, 0));
        double rootWidth = 236.0;
        double rootX = anchorTopLeft.X + anchor.ActualWidth - rootWidth;
        double rootY = anchorTopLeft.Y + anchor.ActualHeight + 6.0;

        // Estimate popup dimensions and clamp inside monitor WorkArea so cascading menu never clips off screen
        double estRootHeight = Math.Max(340.0, _rootButtons.Count * 38.0 + 42.0);
        double subWidth = 204.0;
        _subOpensLeft = anchorTopLeft.X >= 180.0;

        if (hostWindow is not null)
        {
            try
            {
                double scale = WindowHelper.GetScaleFactor(hostWindow);
                Microsoft.UI.Windowing.DisplayArea display = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                    hostWindow.AppWindow.Id,
                    Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
                Windows.Graphics.RectInt32 work = display.WorkArea;
                Windows.Graphics.PointInt32 winPos = hostWindow.AppWindow.Position;

                double workLeftDip = (work.X - winPos.X) / scale;
                double workTopDip = (work.Y - winPos.Y) / scale;
                double workRightDip = (work.X + work.Width - winPos.X) / scale;
                double workBottomDip = (work.Y + work.Height - winPos.Y) / scale;

                // Flip submenu side if preferred side overflows WorkArea
                if (_subOpensLeft && (rootX - subWidth) < workLeftDip + 6.0 && (rootX + rootWidth + subWidth) <= workRightDip - 6.0)
                {
                    _subOpensLeft = false;
                }
                else if (!_subOpensLeft && (anchorTopLeft.X + rootWidth + subWidth) > workRightDip - 6.0)
                {
                    _subOpensLeft = true;
                }

                // Shift upward if menu bottom overflows WorkArea bottom
                if (rootY + estRootHeight > workBottomDip - 8.0)
                {
                    rootY = Math.Max(workTopDip + 8.0, workBottomDip - estRootHeight - 8.0);
                }

                rootX = Math.Clamp(rootX, workLeftDip + 8.0, Math.Max(workLeftDip + 8.0, workRightDip - rootWidth - 8.0));
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Md3ExpressiveMenu", "Failed clamping MD3 menu to monitor WorkArea.", ex);
            }
        }

        double horizOffset;
        if (_subOpensLeft)
        {
            Grid.SetColumn(_subCard, 0);
            Grid.SetColumn(_rootCard, 1);
            _subCard.RenderTransformOrigin = new Point(1.0, 0.0);
            horizOffset = rootX - subWidth;
        }
        else
        {
            Grid.SetColumn(_rootCard, 0);
            Grid.SetColumn(_subCard, 1);
            _subCard.RenderTransformOrigin = new Point(0.0, 0.0);
            horizOffset = Math.Max(4.0, anchorTopLeft.X);
        }

        _popup.HorizontalOffset = horizOffset;
        _popup.VerticalOffset = rootY;

        if (UiMotion.IsEnabled)
        {
            _openSpring.Snap(0.0);
            _openSpring.Target = 1.0;
            ApplyOpenFrame(0.0);
            _popup.IsOpen = true;
            StartAnimation();
        }
        else
        {
            _openSpring.Snap(1.0);
            ApplyOpenFrame(1.0);
            _popup.IsOpen = true;
        }

        if (_rootButtons.Count > 0)
        {
            _rootButtons[0].Focus(FocusState.Programmatic);
        }
    }

    public void Close(bool animate = false)
    {
        if (!_popup.IsOpen)
        {
            return;
        }

        if (!animate || !UiMotion.IsEnabled)
        {
            _isClosing = false;
            StopAnimation();
            _popup.IsOpen = false;
            return;
        }

        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        _openSpring.Target = 0.0;
        if (_subCard.Visibility == Visibility.Visible)
        {
            _subSpring.Target = 0.0;
        }

        StartAnimation();
    }

    private void OnMenuKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_popup.IsOpen || _isClosing)
        {
            return;
        }

        bool inSub = _subCard.Visibility == Visibility.Visible && IsFocusInList(_subButtons);
        List<Md3RippleButton> activeList = inSub ? _subButtons : _rootButtons;

        switch (e.Key)
        {
            case VirtualKey.Down:
                MoveFocusInList(activeList, +1);
                e.Handled = true;
                break;

            case VirtualKey.Up:
                MoveFocusInList(activeList, -1);
                e.Handled = true;
                break;

            case VirtualKey.Right:
            case VirtualKey.Left:
            {
                bool towardSub = (_subOpensLeft && e.Key == VirtualKey.Left) || (!_subOpensLeft && e.Key == VirtualKey.Right);
                if (towardSub && !inSub)
                {
                    Md3RippleButton? focused = FindFocusedButton(_rootButtons);
                    if (focused is not null && _submenuMeta.TryGetValue(focused, out SubmenuTriggerMeta? meta))
                    {
                        OpenSubmenu(meta.Key, focused, meta.OffsetY, animate: true);
                        if (_subButtons.Count > 0)
                        {
                            _subButtons[0].Focus(FocusState.Keyboard);
                        }

                        e.Handled = true;
                    }
                }
                else if (!towardSub && inSub)
                {
                    Md3RippleButton? parent = _activeParentRow;
                    CollapseSubmenu();
                    parent?.Focus(FocusState.Keyboard);
                    e.Handled = true;
                }

                break;
            }

            case VirtualKey.Escape:
                if (inSub)
                {
                    Md3RippleButton? parent = _activeParentRow;
                    CollapseSubmenu();
                    parent?.Focus(FocusState.Keyboard);
                }
                else
                {
                    Close(animate: true);
                }

                e.Handled = true;
                break;
        }
    }

    private static bool IsFocusInList(List<Md3RippleButton> buttons) => FindFocusedButton(buttons) is not null;

    private static Md3RippleButton? FindFocusedButton(List<Md3RippleButton> buttons)
    {
        for (int i = 0; i < buttons.Count; i++)
        {
            if (buttons[i].FocusState != FocusState.Unfocused)
            {
                return buttons[i];
            }
        }

        return null;
    }

    private static void MoveFocusInList(List<Md3RippleButton> buttons, int delta)
    {
        if (buttons.Count == 0)
        {
            return;
        }

        int current = -1;
        for (int i = 0; i < buttons.Count; i++)
        {
            if (buttons[i].FocusState != FocusState.Unfocused)
            {
                current = i;
                break;
            }
        }

        int next = current < 0
            ? (delta > 0 ? 0 : buttons.Count - 1)
            : ((current + delta) % buttons.Count + buttons.Count) % buttons.Count;
        buttons[next].Focus(FocusState.Keyboard);
    }

    /// <summary>
    /// Builds a self-contained visual snapshot of the MD3 Expressive cascading menu (root + open submenu)
    /// for in-window CI screenshot verification.
    /// </summary>
    public FrameworkElement BuildVisualSnapshot(Md3ThemeBrushes brushes, string openSubmenuKey = "monet")
    {
        _brushes = brushes;
        ApplyCardTheme(brushes);

        var wrap = new Grid
        {
            ColumnSpacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 40, 0, 0)
        };
        wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var subPanel = new StackPanel { Spacing = 2 };
        PopulateSubmenuPanel(subPanel, openSubmenuKey, brushes, captureButtons: false);
        var subSnap = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            BorderBrush = brushes.OutlineVariant,
            Background = brushes.SurfaceHigh,
            Padding = new Thickness(5),
            Width = 136,
            Margin = new Thickness(0, 124, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = subPanel
        };
        var rootSnap = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            BorderBrush = brushes.OutlineVariant,
            Background = brushes.SurfaceHigh,
            Padding = new Thickness(6),
            Width = 202,
            VerticalAlignment = VerticalAlignment.Top,
            Child = BuildCompactPreviewRootStack(brushes, openSubmenuKey)
        };

        Grid.SetColumn(subSnap, 0);
        Grid.SetColumn(rootSnap, 1);
        wrap.Children.Add(subSnap);
        wrap.Children.Add(rootSnap);
        return wrap;
    }

    private void ApplyCardTheme(Md3ThemeBrushes brushes)
    {
        _rootCard.Background = brushes.SurfaceHigh;
        _rootCard.BorderBrush = brushes.OutlineVariant;
        _subCard.Background = brushes.SurfaceHigh;
        _subCard.BorderBrush = brushes.OutlineVariant;
    }

    private void RebuildRootItems(Md3ThemeBrushes brushes)
    {
        _rootList.Children.Clear();
        _rootButtons.Clear();
        _submenuMeta.Clear();

        double extraTopOffset = 0.0;
        UpdateReleaseInfo? available = _bindings.GetAvailableUpdate();
        if (available is not null)
        {
            AddRootButton(CreateActionRow(
                brushes,
                "\uE896",
                $"发现新版本 {available.TagName}",
                shortcut: null,
                accentPill: true,
                onClick: () =>
                {
                    Close();
                    _bindings.OnNewUpdateBanner(this, new RoutedEventArgs());
                }));
            _rootList.Children.Add(CreateDivider(brushes));
            extraTopOffset = 47.0; // 36dp row + 2dp spacing + 9dp divider
        }

        AddRootButton(CreateActionRow(brushes, "\uE8FD", "名册管理...", "Ctrl+M", false, () =>
        {
            Close();
            _bindings.OnManageRoster(this, new RoutedEventArgs());
        }));
        AddRootButton(CreateActionRow(brushes, "\uE734", "点名排行榜...", "Ctrl+R", false, () =>
        {
            Close();
            _bindings.OnLeaderboard(this, new RoutedEventArgs());
        }));
        AddRootButton(CreateActionRow(brushes, "\uE70F", "修改标题...", "Ctrl+T", false, () =>
        {
            Close();
            _bindings.OnChangeTitle(this, new RoutedEventArgs());
        }));

        _rootList.Children.Add(CreateDivider(brushes));

        AddRootButton(CreateToggleRow(brushes, "\uE9D5", "抽一个划掉一个", null, _bindings.IsDrawAndExcludeEnabled(), next =>
        {
            _bindings.OnSetAutoExcludeMode(next);
            Close();
        }));
        AddRootButton(CreateToggleRow(brushes, "\uE718", "窗口始终置顶", "Alt+P", _bindings.IsAlwaysOnTop(), _ =>
        {
            _bindings.OnTogglePin(this, new RoutedEventArgs());
            Close();
        }));
        AddRootButton(CreateToggleRow(brushes, "\uE89F", "贴边自动隐藏", null, _bindings.IsEdgeAutoHideEnabled(), next =>
        {
            _bindings.OnSetAutoHideEnabled(next);
            Close();
        }));
        AddRootButton(CreateToggleRow(brushes, "\uE895", "抽取动效", null, _bindings.IsReelAnimationEnabled(), next =>
        {
            _bindings.OnSetReelAnimationEnabled(next);
            Close();
        }));

        _rootList.Children.Add(CreateDivider(brushes));

        double styleOffset = 210.0 + extraTopOffset;
        double monetOffset = 248.0 + extraTopOffset;
        double themeOffset = 286.0 + extraTopOffset;

        Md3RippleButton styleBtn = CreateSubmenuTriggerRow(
            brushes,
            "style",
            "\uE771",
            "界面风格",
            UiStyleHelper.GetStyleShortName(_bindings.GetCurrentUiStyle()),
            offsetY: styleOffset);
        _submenuMeta[styleBtn] = new SubmenuTriggerMeta("style", styleOffset);
        AddRootButton(styleBtn);

        Md3RippleButton monetBtn = CreateSubmenuTriggerRow(
            brushes,
            "monet",
            "\uE790",
            "莫奈配色",
            UiStyleHelper.GetMonetDisplayName(_bindings.GetCurrentMonetSeed()),
            offsetY: monetOffset);
        _submenuMeta[monetBtn] = new SubmenuTriggerMeta("monet", monetOffset);
        AddRootButton(monetBtn);

        Md3RippleButton themeBtn = CreateSubmenuTriggerRow(
            brushes,
            "theme",
            "\uE706",
            "外观主题",
            GetThemeLabel(_bindings.GetCurrentTheme()),
            offsetY: themeOffset);
        _submenuMeta[themeBtn] = new SubmenuTriggerMeta("theme", themeOffset);
        AddRootButton(themeBtn);

        _rootList.Children.Add(CreateDivider(brushes));

        AddRootButton(CreateActionRow(brushes, "\uE777", $"检查更新... (v{_bindings.AppVersion})", null, false, () =>
        {
            Close();
            _bindings.OnCheckUpdate(this, new RoutedEventArgs());
        }));
        AddRootButton(CreateActionRow(brushes, "\uE8A7", "作者 GitHub", null, false, () =>
        {
            Close();
            _bindings.OnHomepage(this, new RoutedEventArgs());
        }));
    }

    private void AddRootButton(Md3RippleButton btn)
    {
        _rootButtons.Add(btn);
        _rootList.Children.Add(btn);
    }

    private StackPanel BuildCompactPreviewRootStack(Md3ThemeBrushes brushes, string highlightedSubKey)
    {
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(CreateActionRow(brushes, "\uE8FD", "名册管理...", "Ctrl+M", false, () => { }));
        stack.Children.Add(CreateActionRow(brushes, "\uE734", "点名排行榜...", "Ctrl+R", false, () => { }));
        stack.Children.Add(CreateDivider(brushes));
        stack.Children.Add(CreateToggleRow(brushes, "\uE9D5", "抽一个划掉一个", null, _bindings.IsDrawAndExcludeEnabled(), _ => { }));
        stack.Children.Add(CreateToggleRow(brushes, "\uE718", "窗口始终置顶", "Alt+P", _bindings.IsAlwaysOnTop(), _ => { }));
        stack.Children.Add(CreateDivider(brushes));
        stack.Children.Add(CreateSubmenuTriggerRow(brushes, "style", "\uE771", "界面风格", "Material 3", 0, forceHighlighted: highlightedSubKey == "style"));
        stack.Children.Add(CreateSubmenuTriggerRow(brushes, "monet", "\uE790", "莫奈配色", UiStyleHelper.GetMonetDisplayName(_bindings.GetCurrentMonetSeed()), 0, forceHighlighted: highlightedSubKey == "monet"));
        stack.Children.Add(CreateSubmenuTriggerRow(brushes, "theme", "\uE706", "外观主题", GetThemeLabel(_bindings.GetCurrentTheme()), 0, forceHighlighted: highlightedSubKey == "theme"));
        return stack;
    }

    private void PopulateSubmenuPanel(StackPanel target, string key, Md3ThemeBrushes brushes, bool captureButtons)
    {
        target.Children.Clear();
        if (captureButtons)
        {
            _subButtons.Clear();
        }

        if (key == "style")
        {
            AppUiStyle cur = _bindings.GetCurrentUiStyle();
            AddRadioRow(target, brushes, "Windows 11 (Fluent)", cur == AppUiStyle.WinUI, null, captureButtons, () =>
            {
                Close();
                _bindings.OnSelectUiStyle(AppUiStyle.WinUI);
            });
            AddRadioRow(target, brushes, "Android 原生 (Material 3)", cur == AppUiStyle.Material3, null, captureButtons, () =>
            {
                Close();
                _bindings.OnSelectUiStyle(AppUiStyle.Material3);
            });
            AddRadioRow(target, brushes, "Apple 液态玻璃", cur == AppUiStyle.LiquidGlass, null, captureButtons, () =>
            {
                Close();
                _bindings.OnSelectUiStyle(AppUiStyle.LiquidGlass);
            });
        }
        else if (key == "monet")
        {
            MonetSeedPreset cur = _bindings.GetCurrentMonetSeed();
            for (int i = 0; i < s_monetPresets.Length; i++)
            {
                var p = s_monetPresets[i];
                MonetSeedPreset captured = p.Preset;
                AddRadioRow(target, brushes, p.Label, cur == p.Preset, p.Swatch, captureButtons, () =>
                {
                    Close();
                    _bindings.OnSelectMonetSeed(captured);
                });
            }
        }
        else if (key == "theme")
        {
            ElementTheme cur = _bindings.GetCurrentTheme();
            AddRadioRow(target, brushes, "跟随系统", cur == ElementTheme.Default, null, captureButtons, () => SelectTheme(ElementTheme.Default));
            AddRadioRow(target, brushes, "浅色", cur == ElementTheme.Light, null, captureButtons, () => SelectTheme(ElementTheme.Light));
            AddRadioRow(target, brushes, "深色", cur == ElementTheme.Dark, null, captureButtons, () => SelectTheme(ElementTheme.Dark));
        }
    }

    private void SelectTheme(ElementTheme theme)
    {
        Close();
        var dummy = new RadioMenuFlyoutItem { Tag = theme };
        _bindings.OnSelectTheme(dummy, new RoutedEventArgs());
    }

    private void OpenSubmenu(string key, Md3RippleButton? parentRow, double offsetY, bool animate)
    {
        if (_brushes is null)
        {
            return;
        }

        if (_activeParentRow is not null && !ReferenceEquals(_activeParentRow, parentRow))
        {
            _activeParentRow.ApplyColors(s_transparent, _brushes.OnSurface, _brushes.SubtleHover);
        }

        _activeSubKey = key;
        _activeParentRow = parentRow;
        if (parentRow is not null)
        {
            parentRow.ApplyColors(_brushes.SecondaryContainer, _brushes.OnSecondaryContainer, _brushes.SubtleHover);
        }

        // Populate _subList directly (no throwaway StackPanel reparenting!)
        PopulateSubmenuPanel(_subList, key, _brushes, captureButtons: true);

        _subOffsetY = Math.Max(0.0, offsetY);
        _subCard.Margin = new Thickness(0, _subOffsetY, 0, 0);
        _subCard.Visibility = Visibility.Visible;

        if (animate && UiMotion.IsEnabled)
        {
            _subSpring.Snap(0.0);
            _subSpring.Target = 1.0;
            ApplySubFrame(0.0);
            StartAnimation();
        }
        else
        {
            _subSpring.Snap(1.0);
            ApplySubFrame(1.0);
        }
    }

    private void CollapseSubmenu()
    {
        if (_activeSubKey is null || _brushes is null)
        {
            return;
        }

        if (_activeParentRow is not null)
        {
            _activeParentRow.ApplyColors(s_transparent, _brushes.OnSurface, _brushes.SubtleHover);
            _activeParentRow = null;
        }

        _activeSubKey = null;
        _subButtons.Clear();
        _subCard.Visibility = Visibility.Collapsed;
    }

    private Md3RippleButton CreateActionRow(
        Md3ThemeBrushes brushes,
        string glyph,
        string label,
        string? shortcut,
        bool accentPill,
        Action onClick)
    {
        var grid = new Grid { ColumnSpacing = 10, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 14,
            Foreground = accentPill ? brushes.OnPrimaryContainer : brushes.OnSurfaceVariant,
            VerticalAlignment = VerticalAlignment.Center
        };
        var text = new TextBlock
        {
            Text = label,
            FontSize = 13.5,
            FontWeight = accentPill ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = accentPill ? brushes.OnPrimaryContainer : brushes.OnSurface,
            VerticalAlignment = VerticalAlignment.Center
        };

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(text, 1);
        grid.Children.Add(icon);
        grid.Children.Add(text);

        if (!string.IsNullOrEmpty(shortcut))
        {
            var sc = new TextBlock
            {
                Text = shortcut,
                FontSize = 11.5,
                Foreground = brushes.OnSurfaceVariant,
                Opacity = 0.72,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sc, 2);
            grid.Children.Add(sc);
        }

        var btn = new Md3RippleButton
        {
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ButtonHorizontalContentAlignment = HorizontalAlignment.Stretch,
            RestingCornerRadius = 14,
            PressedCornerRadius = 10,
            ButtonPadding = new Thickness(10, 0, 10, 0),
            ButtonContent = grid
        };
        btn.ApplyColors(
            accentPill ? brushes.PrimaryContainer : s_transparent,
            accentPill ? brushes.OnPrimaryContainer : brushes.OnSurface,
            brushes.SubtleHover);
        btn.PointerEntered += (_, _) => CollapseSubmenu();
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Md3RippleButton CreateToggleRow(
        Md3ThemeBrushes brushes,
        string glyph,
        string label,
        string? shortcut,
        bool isChecked,
        Action<bool> onToggle)
    {
        var grid = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 14,
            Foreground = isChecked ? brushes.Primary : brushes.OnSurfaceVariant,
            VerticalAlignment = VerticalAlignment.Center
        };
        var text = new TextBlock
        {
            Text = label,
            FontSize = 13.5,
            FontWeight = isChecked ? FontWeights.Medium : FontWeights.Normal,
            Foreground = brushes.OnSurface,
            VerticalAlignment = VerticalAlignment.Center
        };

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(text, 1);
        grid.Children.Add(icon);
        grid.Children.Add(text);

        if (!string.IsNullOrEmpty(shortcut))
        {
            var sc = new TextBlock
            {
                Text = shortcut,
                FontSize = 11.5,
                Foreground = brushes.OnSurfaceVariant,
                Opacity = 0.72,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sc, 2);
            grid.Children.Add(sc);
        }

        if (isChecked)
        {
            var checkPill = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = brushes.PrimaryContainer,
                Child = new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 11,
                    Foreground = brushes.OnPrimaryContainer,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(checkPill, 3);
            grid.Children.Add(checkPill);
        }

        var btn = new Md3RippleButton
        {
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ButtonHorizontalContentAlignment = HorizontalAlignment.Stretch,
            RestingCornerRadius = 14,
            PressedCornerRadius = 10,
            ButtonPadding = new Thickness(10, 0, 8, 0),
            ButtonContent = grid
        };
        btn.ApplyColors(s_transparent, brushes.OnSurface, brushes.SubtleHover);
        btn.PointerEntered += (_, _) => CollapseSubmenu();
        btn.Click += (_, _) => onToggle(!isChecked);
        return btn;
    }

    private Md3RippleButton CreateSubmenuTriggerRow(
        Md3ThemeBrushes brushes,
        string subKey,
        string glyph,
        string label,
        string detail,
        double offsetY,
        bool forceHighlighted = false)
    {
        var grid = new Grid { ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 14,
            Foreground = forceHighlighted ? brushes.OnSecondaryContainer : brushes.OnSurfaceVariant,
            VerticalAlignment = VerticalAlignment.Center
        };
        var text = new TextBlock
        {
            Text = label,
            FontSize = 13.5,
            FontWeight = forceHighlighted ? FontWeights.Medium : FontWeights.Normal,
            Foreground = forceHighlighted ? brushes.OnSecondaryContainer : brushes.OnSurface,
            VerticalAlignment = VerticalAlignment.Center
        };
        var detailTb = new TextBlock
        {
            Text = detail,
            FontSize = 11.5,
            Foreground = forceHighlighted ? brushes.OnSecondaryContainer : brushes.OnSurfaceVariant,
            Opacity = 0.78,
            VerticalAlignment = VerticalAlignment.Center
        };
        var chevron = new FontIcon
        {
            Glyph = "\uE76C",
            FontSize = 10.5,
            Foreground = forceHighlighted ? brushes.OnSecondaryContainer : brushes.OnSurfaceVariant,
            VerticalAlignment = VerticalAlignment.Center
        };

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(detailTb, 2);
        Grid.SetColumn(chevron, 3);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(detailTb);
        grid.Children.Add(chevron);

        var btn = new Md3RippleButton
        {
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ButtonHorizontalContentAlignment = HorizontalAlignment.Stretch,
            RestingCornerRadius = 14,
            PressedCornerRadius = 10,
            ButtonPadding = new Thickness(9, 0, 7, 0),
            ButtonContent = grid
        };
        btn.ApplyColors(
            forceHighlighted ? brushes.SecondaryContainer : s_transparent,
            forceHighlighted ? brushes.OnSecondaryContainer : brushes.OnSurface,
            brushes.SubtleHover);

        btn.PointerEntered += (_, _) =>
        {
            if (_activeSubKey != subKey)
            {
                OpenSubmenu(subKey, btn, offsetY, animate: true);
            }
        };
        btn.Click += (_, _) => OpenSubmenu(subKey, btn, offsetY, animate: true);
        return btn;
    }

    private void AddRadioRow(
        StackPanel panel,
        Md3ThemeBrushes brushes,
        string label,
        bool isSelected,
        SolidColorBrush? swatchBrush,
        bool captureButton,
        Action onClick)
    {
        var grid = new Grid { ColumnSpacing = 9, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (swatchBrush is not null)
        {
            var dot = new Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = swatchBrush,
                Stroke = brushes.OutlineVariant,
                StrokeThickness = 1,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dot, 0);
            grid.Children.Add(dot);
        }

        var text = new TextBlock
        {
            Text = label,
            FontSize = 13.2,
            FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = isSelected ? brushes.OnPrimaryContainer : brushes.OnSurface,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        if (isSelected)
        {
            var check = new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 12,
                Foreground = brushes.OnPrimaryContainer,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(check, 2);
            grid.Children.Add(check);
        }

        var btn = new Md3RippleButton
        {
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ButtonHorizontalContentAlignment = HorizontalAlignment.Stretch,
            RestingCornerRadius = 14,
            PressedCornerRadius = 10,
            ButtonPadding = new Thickness(10, 0, 10, 0),
            ButtonContent = grid
        };
        btn.ApplyColors(
            isSelected ? brushes.PrimaryContainer : s_transparent,
            isSelected ? brushes.OnPrimaryContainer : brushes.OnSurface,
            brushes.SubtleHover);
        btn.Click += (_, _) => onClick();
        if (captureButton)
        {
            _subButtons.Add(btn);
        }

        panel.Children.Add(btn);
    }

    private static Border CreateDivider(Md3ThemeBrushes brushes) => new()
    {
        Height = 1,
        Margin = new Thickness(10, 4, 10, 4),
        Background = brushes.OutlineVariant,
        Opacity = 0.65
    };

    private static string GetThemeLabel(ElementTheme theme) => theme switch
    {
        ElementTheme.Light => "浅色",
        ElementTheme.Dark => "深色",
        _ => "跟随系统"
    };

    private void StartAnimation()
    {
        if (_isRendering)
        {
            return;
        }

        _clock.Restart();
        _lastTickSec = 0.0;
        _isRendering = true;
        CompositionTarget.Rendering += OnAnimationTick;
    }

    private void StopAnimation()
    {
        if (!_isRendering)
        {
            return;
        }

        CompositionTarget.Rendering -= OnAnimationTick;
        _isRendering = false;
    }

    private void OnAnimationTick(object? sender, object e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTickSec, 0.001, 0.025);
        _lastTickSec = now;

        double openP = _openSpring.Step(dt);
        ApplyOpenFrame(openP);

        bool subActive = _subCard.Visibility == Visibility.Visible;
        if (subActive)
        {
            double subP = _subSpring.Step(dt);
            ApplySubFrame(subP);
        }

        if (_isClosing)
        {
            if (openP <= 0.03)
            {
                _isClosing = false;
                StopAnimation();
                _popup.IsOpen = false;
            }

            return;
        }

        if (_openSpring.IsSettled(0.003, 0.02) && (!subActive || _subSpring.IsSettled(0.003, 0.02)))
        {
            ApplyOpenFrame(1.0);
            if (subActive) ApplySubFrame(1.0);
            StopAnimation();
        }
    }

    private void ApplyOpenFrame(double p)
    {
        double clamped = Math.Clamp(p, 0.0, 1.06);
        _rootTransform.ScaleX = 0.92 + 0.08 * clamped;
        _rootTransform.ScaleY = 0.86 + 0.14 * clamped;
        _rootTransform.TranslateY = (1.0 - clamped) * -8.0;
        _rootCard.Opacity = Math.Clamp(p * 1.4, 0.0, 1.0);
    }

    private void ApplySubFrame(double p)
    {
        double clamped = Math.Clamp(p, 0.0, 1.06);
        double slideDir = _subOpensLeft ? 10.0 : -10.0;
        _subTransform.ScaleX = 0.92 + 0.08 * clamped;
        _subTransform.ScaleY = 0.90 + 0.10 * clamped;
        _subTransform.TranslateX = (1.0 - clamped) * slideDir;
        _subCard.Opacity = Math.Clamp(p * 1.45, 0.0, 1.0);
    }

    public void Dispose()
    {
        _disposed = true;
        StopAnimation();
        Close(animate: false);
    }
}
