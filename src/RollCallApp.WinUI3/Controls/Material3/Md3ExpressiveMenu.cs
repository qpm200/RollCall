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
using Windows.UI;

namespace RollCallApp.WinUI3.Controls.Material3;

/// <summary>
/// Native Android 16 Material 3 Expressive cascading popup menu replacing WinUI's Fluent MenuFlyout
/// when Material 3 mode is active. Features Monet SurfaceHigh rounded cards (20dp), Expressive pill
/// rows with Ink Ripple &amp; SpatialFast press morphing, Monet color swatches, and spring-animated
/// cascading submenus that extend freely outside compact windows via ShouldConstrainToRootBounds=false.
/// </summary>
internal sealed class Md3ExpressiveMenu : IDisposable
{
    private static readonly SolidColorBrush s_transparent = new(Colors.Transparent);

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

    private readonly Stopwatch _clock = new();
    private readonly Md3SpringState _openSpring = new(Md3SpringState.SpatialFast, 0.0);
    private readonly Md3SpringState _subSpring = new(Md3SpringState.SpatialFast, 0.0);

    private bool _isRendering;
    private double _lastTickSec;
    private string? _activeSubKey;
    private Md3RippleButton? _activeParentRow;
    private Md3ThemeBrushes? _brushes;
    private double _subOffsetY;
    private bool _subOpensLeft;
    private bool _disposed;

    public bool IsOpen => _popup.IsOpen;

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

        _popup = new Popup
        {
            IsLightDismissEnabled = true,
            ShouldConstrainToRootBounds = false,
            Child = _overlayCanvas
        };

        _popup.Closed += (_, _) =>
        {
            StopAnimation();
            _activeSubKey = null;
            _activeParentRow = null;
            _subCard.Visibility = Visibility.Collapsed;
            _bindings.OnMenuClosed();
        };
    }

    public void ShowAt(FrameworkElement anchor, Md3ThemeBrushes brushes)
    {
        if (_disposed || anchor.XamlRoot is null)
        {
            return;
        }

        if (_popup.IsOpen)
        {
            Close();
            return;
        }

        _brushes = brushes;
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

        // Open submenu to the left by default when anchor sits on the right side of the window
        _subOpensLeft = anchorTopLeft.X >= 180.0;
        if (_subOpensLeft)
        {
            Grid.SetColumn(_subCard, 0);
            Grid.SetColumn(_rootCard, 1);
            _subCard.RenderTransformOrigin = new Point(1.0, 0.0);
            _popup.HorizontalOffset = rootX - 204.0;
        }
        else
        {
            Grid.SetColumn(_rootCard, 0);
            Grid.SetColumn(_subCard, 1);
            _subCard.RenderTransformOrigin = new Point(0.0, 0.0);
            _popup.HorizontalOffset = Math.Max(4.0, anchorTopLeft.X);
        }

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
    }

    public void Close()
    {
        if (_popup.IsOpen)
        {
            _popup.IsOpen = false;
        }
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
            Child = BuildSubmenuStack(openSubmenuKey, brushes)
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

        UpdateReleaseInfo? available = _bindings.GetAvailableUpdate();
        if (available is not null)
        {
            _rootList.Children.Add(CreateActionRow(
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
        }

        _rootList.Children.Add(CreateActionRow(brushes, "\uE8FD", "名册管理...", "Ctrl+M", false, () =>
        {
            Close();
            _bindings.OnManageRoster(this, new RoutedEventArgs());
        }));
        _rootList.Children.Add(CreateActionRow(brushes, "\uE734", "点名排行榜...", "Ctrl+R", false, () =>
        {
            Close();
            _bindings.OnLeaderboard(this, new RoutedEventArgs());
        }));
        _rootList.Children.Add(CreateActionRow(brushes, "\uE70F", "修改标题...", "Ctrl+T", false, () =>
        {
            Close();
            _bindings.OnChangeTitle(this, new RoutedEventArgs());
        }));

        _rootList.Children.Add(CreateDivider(brushes));

        _rootList.Children.Add(CreateToggleRow(brushes, "\uE9D5", "抽一个划掉一个", _bindings.IsDrawAndExcludeEnabled(), next =>
        {
            _bindings.OnSetAutoExcludeMode(next);
            Close();
        }));
        _rootList.Children.Add(CreateToggleRow(brushes, "\uE718", "窗口始终置顶", _bindings.IsAlwaysOnTop(), _ =>
        {
            _bindings.OnTogglePin(this, new RoutedEventArgs());
            Close();
        }));
        _rootList.Children.Add(CreateToggleRow(brushes, "\uE89F", "贴边自动隐藏", _bindings.IsEdgeAutoHideEnabled(), next =>
        {
            _bindings.OnSetAutoHideEnabled(next);
            Close();
        }));
        _rootList.Children.Add(CreateToggleRow(brushes, "\uE895", "抽取动效", _bindings.IsReelAnimationEnabled(), next =>
        {
            _bindings.OnSetReelAnimationEnabled(next);
            Close();
        }));

        _rootList.Children.Add(CreateDivider(brushes));

        _rootList.Children.Add(CreateSubmenuTriggerRow(
            brushes,
            "style",
            "\uE771",
            "界面风格",
            UiStyleHelper.GetStyleShortName(_bindings.GetCurrentUiStyle()),
            offsetY: 210));
        _rootList.Children.Add(CreateSubmenuTriggerRow(
            brushes,
            "monet",
            "\uE790",
            "莫奈配色",
            UiStyleHelper.GetMonetDisplayName(_bindings.GetCurrentMonetSeed()),
            offsetY: 248));
        _rootList.Children.Add(CreateSubmenuTriggerRow(
            brushes,
            "theme",
            "\uE706",
            "外观主题",
            GetThemeLabel(_bindings.GetCurrentTheme()),
            offsetY: 286));

        _rootList.Children.Add(CreateDivider(brushes));

        _rootList.Children.Add(CreateActionRow(brushes, "\uE777", $"检查更新... (v{_bindings.AppVersion})", null, false, () =>
        {
            Close();
            _bindings.OnCheckUpdate(this, new RoutedEventArgs());
        }));
        _rootList.Children.Add(CreateActionRow(brushes, "\uE8A7", "作者 GitHub", null, false, () =>
        {
            Close();
            _bindings.OnHomepage(this, new RoutedEventArgs());
        }));
    }

    private StackPanel BuildCompactPreviewRootStack(Md3ThemeBrushes brushes, string highlightedSubKey)
    {
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(CreateActionRow(brushes, "\uE8FD", "名册管理...", "Ctrl+M", false, () => { }));
        stack.Children.Add(CreateActionRow(brushes, "\uE734", "点名排行榜...", "Ctrl+R", false, () => { }));
        stack.Children.Add(CreateDivider(brushes));
        stack.Children.Add(CreateToggleRow(brushes, "\uE9D5", "抽一个划掉一个", _bindings.IsDrawAndExcludeEnabled(), _ => { }));
        stack.Children.Add(CreateToggleRow(brushes, "\uE718", "窗口始终置顶", _bindings.IsAlwaysOnTop(), _ => { }));
        stack.Children.Add(CreateDivider(brushes));
        stack.Children.Add(CreateSubmenuTriggerRow(brushes, "style", "\uE771", "界面风格", "Material 3", 0, forceHighlighted: highlightedSubKey == "style"));
        stack.Children.Add(CreateSubmenuTriggerRow(brushes, "monet", "\uE790", "莫奈配色", UiStyleHelper.GetMonetDisplayName(_bindings.GetCurrentMonetSeed()), 0, forceHighlighted: highlightedSubKey == "monet"));
        stack.Children.Add(CreateSubmenuTriggerRow(brushes, "theme", "\uE706", "外观主题", GetThemeLabel(_bindings.GetCurrentTheme()), 0, forceHighlighted: highlightedSubKey == "theme"));
        return stack;
    }

    private StackPanel BuildSubmenuStack(string key, Md3ThemeBrushes brushes)
    {
        var panel = new StackPanel { Spacing = 2 };

        if (key == "style")
        {
            AppUiStyle cur = _bindings.GetCurrentUiStyle();
            AddRadioRow(panel, brushes, "Windows 11 (Fluent)", cur == AppUiStyle.WinUI, null, () =>
            {
                Close();
                _bindings.OnSelectUiStyle(AppUiStyle.WinUI);
            });
            AddRadioRow(panel, brushes, "Android 原生 (Material 3)", cur == AppUiStyle.Material3, null, () =>
            {
                Close();
                _bindings.OnSelectUiStyle(AppUiStyle.Material3);
            });
            AddRadioRow(panel, brushes, "Apple 液态玻璃", cur == AppUiStyle.LiquidGlass, null, () =>
            {
                Close();
                _bindings.OnSelectUiStyle(AppUiStyle.LiquidGlass);
            });
        }
        else if (key == "monet")
        {
            MonetSeedPreset cur = _bindings.GetCurrentMonetSeed();
            (MonetSeedPreset Preset, string Label, Color Swatch)[] presets =
            [
                (MonetSeedPreset.System,    "跟随系统", Color.FromArgb(255, 118, 128, 146)),
                (MonetSeedPreset.PixelBlue, "Pixel 蓝", Color.FromArgb(255, 44, 98, 184)),
                (MonetSeedPreset.Sage,      "鼠尾草",   Color.FromArgb(255, 58, 115, 76)),
                (MonetSeedPreset.Lavender,  "淡紫灰",   Color.FromArgb(255, 107, 84, 158)),
                (MonetSeedPreset.Sand,      "暖陶砂",   Color.FromArgb(255, 156, 94, 62)),
                (MonetSeedPreset.Slate,     "静谧青",   Color.FromArgb(255, 46, 112, 122))
            ];

            foreach (var p in presets)
            {
                MonetSeedPreset captured = p.Preset;
                AddRadioRow(panel, brushes, p.Label, cur == p.Preset, p.Swatch, () =>
                {
                    Close();
                    _bindings.OnSelectMonetSeed(captured);
                });
            }
        }
        else if (key == "theme")
        {
            ElementTheme cur = _bindings.GetCurrentTheme();
            AddRadioRow(panel, brushes, "跟随系统", cur == ElementTheme.Default, null, () => SelectTheme(ElementTheme.Default));
            AddRadioRow(panel, brushes, "浅色", cur == ElementTheme.Light, null, () => SelectTheme(ElementTheme.Light));
            AddRadioRow(panel, brushes, "深色", cur == ElementTheme.Dark, null, () => SelectTheme(ElementTheme.Dark));
        }

        return panel;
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

        _subList.Children.Clear();
        StackPanel built = BuildSubmenuStack(key, _brushes);
        while (built.Children.Count > 0)
        {
            UIElement child = built.Children[0];
            built.Children.RemoveAt(0);
            _subList.Children.Add(child);
        }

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
        bool isChecked,
        Action<bool> onToggle)
    {
        var grid = new Grid { ColumnSpacing = 10, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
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
            Grid.SetColumn(checkPill, 2);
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

    private static void AddRadioRow(
        StackPanel panel,
        Md3ThemeBrushes brushes,
        string label,
        bool isSelected,
        Color? swatchColor,
        Action onClick)
    {
        var grid = new Grid { ColumnSpacing = 9, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (swatchColor.HasValue)
        {
            var dot = new Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = new SolidColorBrush(swatchColor.Value),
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
        Close();
    }
}
