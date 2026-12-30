#nullable enable
using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;

namespace RollCallApp.WinUI3.Controls.Material3;

public enum Md3PrimaryActionVisual
{
    Ready,
    Stop,
    Skip,
    Done
}

/// <summary>
/// Connected Expressive bottom action row for MD3 MainWindow:
/// Primary Pill (点名 / 停止 / 直出) + Secondary Tonal Strike (划掉 / 剩余 X) + Cookie8 Reset.
/// Pressing Primary or Strike drives a SpatialFast spring that expands the pressed pill and
/// gently nudges neighboring buttons before springing back.
/// </summary>
public sealed class Md3ConnectedButtonRow : UserControl
{
    private readonly Grid _grid = new() { Height = 44, ColumnSpacing = 6 };
    private readonly ColumnDefinition _primaryCol = new() { Width = new GridLength(1.0, GridUnitType.Star) };
    private readonly ColumnDefinition _strikeCol = new() { Width = new GridLength(0.46, GridUnitType.Star), MinWidth = 78 };
    private readonly ColumnDefinition _resetCol = new() { Width = GridLength.Auto };

    private readonly Md3RippleButton _primaryBtn = new()
    {
        Height = 44,
        RestingCornerRadius = 22.0,
        PressedCornerRadius = 13.0,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private readonly StackPanel _primaryContent = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 7,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly FontIcon _primaryIcon = new() { Glyph = "\uE768", FontSize = 14 };
    private readonly TextBlock _primaryText = new()
    {
        Text = "点名",
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly Md3RippleButton _strikeBtn = new()
    {
        Height = 44,
        RestingCornerRadius = 22.0,
        PressedCornerRadius = 12.0,
        ButtonPadding = new Thickness(12, 0, 12, 0),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        IsEnabled = false
    };

    private readonly Grid _strikeContentHost = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly TextBlock _strikeText = new()
    {
        Text = "划掉",
        FontSize = 13,
        FontWeight = FontWeights.Medium,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly StackPanel _strikeCountPanel = new()
    {
        Orientation = Orientation.Horizontal,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        Visibility = Visibility.Collapsed
    };

    private readonly TextBlock _strikePrefixText = new()
    {
        Text = "剩余",
        FontSize = 12.5,
        FontWeight = FontWeights.Medium,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly RollingNumberText _strikeRollingNumber = new()
    {
        FontSize = 12.5,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(1, 0, 1, 0),
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly TextBlock _strikeSuffixText = new()
    {
        Text = "人",
        FontSize = 12.5,
        FontWeight = FontWeights.Medium,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly Md3CookieResetButton _resetBtn = new() { IsEnabled = false };

    private readonly Stopwatch _clock = new();
    private readonly Md3SpringState _primaryFlexSpring = new(Md3SpringState.SpatialFast, 1.0);
    private readonly Md3SpringState _strikeFlexSpring = new(Md3SpringState.SpatialFast, 0.46);
    private double _lastTickSec;
    private bool _isRendering;
    private Md3PrimaryActionVisual _visualState = Md3PrimaryActionVisual.Ready;
    private Md3ThemeBrushes? _brushes;
    private string _strikeLabel = "划掉";
    private bool _showingStrikeCount;

    public event EventHandler? PrimaryClick;
    public event EventHandler? StrikeClick;
    public event EventHandler? ResetClick;

    public bool IsPrimaryEnabled
    {
        get => _primaryBtn.IsEnabled;
        set => _primaryBtn.IsEnabled = value;
    }

    public bool IsStrikeEnabled
    {
        get => _strikeBtn.IsEnabled;
        set => _strikeBtn.IsEnabled = value;
    }

    public bool IsResetEnabled
    {
        get => _resetBtn.IsEnabled;
        set => _resetBtn.IsEnabled = value;
    }

    public string StrikeLabel
    {
        get => _strikeLabel;
        set => SetStrikeButtonState(value, animate: true);
    }

    public Md3ConnectedButtonRow()
    {
        _grid.ColumnDefinitions.Add(_primaryCol);
        _grid.ColumnDefinitions.Add(_strikeCol);
        _grid.ColumnDefinitions.Add(_resetCol);

        _primaryContent.Children.Add(_primaryIcon);
        _primaryContent.Children.Add(_primaryText);
        _primaryBtn.ButtonContent = _primaryContent;
        ToolTipService.SetToolTip(_primaryBtn, "开始或停止随机点名 (空格键)");

        _strikeCountPanel.Children.Add(_strikePrefixText);
        _strikeCountPanel.Children.Add(_strikeRollingNumber);
        _strikeCountPanel.Children.Add(_strikeSuffixText);
        _strikeContentHost.Children.Add(_strikeText);
        _strikeContentHost.Children.Add(_strikeCountPanel);
        _strikeBtn.ButtonContent = _strikeContentHost;
        ToolTipService.SetToolTip(_strikeBtn, "暂时划掉当前姓名（仅本次会话生效）");
        ToolTipService.SetToolTip(_resetBtn, "恢复本轮已暂时划掉的姓名");

        Grid.SetColumn(_primaryBtn, 0);
        Grid.SetColumn(_strikeBtn, 1);
        Grid.SetColumn(_resetBtn, 2);

        _grid.Children.Add(_primaryBtn);
        _grid.Children.Add(_strikeBtn);
        _grid.Children.Add(_resetBtn);
        Content = _grid;

        _primaryBtn.Click += (_, _) => PrimaryClick?.Invoke(this, EventArgs.Empty);
        _strikeBtn.Click += (_, _) => StrikeClick?.Invoke(this, EventArgs.Empty);
        _resetBtn.Click += (_, _) => ResetClick?.Invoke(this, EventArgs.Empty);

        _primaryBtn.PressedStateChanged += pressed =>
        {
            _primaryFlexSpring.Target = pressed ? 1.24 : 1.0;
            _strikeFlexSpring.Target = pressed ? 0.42 : 0.46;
            StartSpringLoop();
        };

        _strikeBtn.PressedStateChanged += pressed =>
        {
            _strikeFlexSpring.Target = pressed ? 0.58 : 0.46;
            _primaryFlexSpring.Target = pressed ? 0.92 : 1.0;
            StartSpringLoop();
        };

        Unloaded += (_, _) => StopSpringLoop();
    }

    public void SetStrikeButtonState(string label, bool animate = true)
    {
        string resolved = string.IsNullOrEmpty(label) ? "划掉" : label;
        _strikeLabel = resolved;

        if (TryParseRemainingCount(resolved, out int remaining))
        {
            bool wasShowingCount = _showingStrikeCount;
            _showingStrikeCount = true;
            _strikeText.Visibility = Visibility.Collapsed;
            _strikeCountPanel.Visibility = Visibility.Visible;

            if (!animate || !UiMotion.IsEnabled)
            {
                _strikeRollingNumber.SnapToValue(remaining);
            }
            else if (!wasShowingCount)
            {
                _strikeRollingNumber.SnapToValue(remaining + 1);
                _strikeRollingNumber.SetValue(remaining, animate: true);
                UiMotion.AnimateOpacity(_strikeCountPanel, 1.0, 150, from: 0.35);
            }
            else
            {
                _strikeRollingNumber.SetValue(remaining, animate: true);
            }
        }
        else
        {
            _showingStrikeCount = false;
            _strikeText.Text = resolved;
            _strikeCountPanel.Visibility = Visibility.Collapsed;
            _strikeText.Visibility = Visibility.Visible;
        }
    }

    public void PlayPrimaryPressPulse() => _primaryBtn.PlayPressPulse();

    public void PlayResetSpin() => _resetBtn.PlaySpinCelebration();

    private static bool TryParseRemainingCount(string text, out int count)
    {
        if (text.Length >= 4 &&
            text.StartsWith("剩余", StringComparison.Ordinal) &&
            text.EndsWith("人", StringComparison.Ordinal) &&
            int.TryParse(text.AsSpan(2, text.Length - 3), out count) &&
            count >= 0)
        {
            return true;
        }

        count = 0;
        return false;
    }

    public void ApplyTheme(Md3ThemeBrushes brushes)
    {
        _brushes = brushes;
        UpdatePrimaryAppearance();
        _strikeBtn.ApplyColors(brushes.SecondaryContainer, brushes.OnSecondaryContainer, brushes.SubtleHover, brushes.SurfaceContainer);
        _strikeText.Foreground = brushes.OnSecondaryContainer;
        _strikePrefixText.Foreground = brushes.OnSecondaryContainer;
        _strikeRollingNumber.Foreground = brushes.OnSecondaryContainer;
        _strikeSuffixText.Foreground = brushes.OnSecondaryContainer;
        _resetBtn.ApplyTheme(brushes);
    }

    public void SetPrimaryState(Md3PrimaryActionVisual state)
    {
        _visualState = state;
        switch (state)
        {
            case Md3PrimaryActionVisual.Stop:
                _primaryIcon.Glyph = "\uE71A"; // Stop square
                _primaryText.Text = "停止";
                _primaryBtn.RestingCornerRadius = 14.0;
                _primaryBtn.PressedCornerRadius = 10.0;
                break;

            case Md3PrimaryActionVisual.Skip:
                _primaryIcon.Glyph = "\uE893"; // Fast-forward / Skip
                _primaryText.Text = "直出";
                _primaryBtn.RestingCornerRadius = 14.0;
                _primaryBtn.PressedCornerRadius = 10.0;
                break;

            case Md3PrimaryActionVisual.Done:
                _primaryIcon.Glyph = "\uE73E"; // Check
                _primaryText.Text = "完成";
                _primaryBtn.RestingCornerRadius = 16.0;
                _primaryBtn.PressedCornerRadius = 12.0;
                break;

            default:
                _primaryIcon.Glyph = "\uE768"; // Play
                _primaryText.Text = "点名";
                _primaryBtn.RestingCornerRadius = 22.0;
                _primaryBtn.PressedCornerRadius = 13.0;
                break;
        }

        UpdatePrimaryAppearance();
    }

    private void UpdatePrimaryAppearance()
    {
        if (_brushes is null) return;
        switch (_visualState)
        {
            case Md3PrimaryActionVisual.Stop:
                _primaryBtn.ApplyColors(_brushes.PrimaryContainer, _brushes.OnPrimaryContainer, _brushes.SubtleHover, _brushes.SurfaceContainer);
                _primaryIcon.Foreground = _brushes.OnPrimaryContainer;
                _primaryText.Foreground = _brushes.OnPrimaryContainer;
                break;

            case Md3PrimaryActionVisual.Skip:
            case Md3PrimaryActionVisual.Done:
                _primaryBtn.ApplyColors(_brushes.SurfaceHighest, _brushes.OnSurface, _brushes.SubtleHover, _brushes.SurfaceContainer);
                _primaryIcon.Foreground = _brushes.OnSurface;
                _primaryText.Foreground = _brushes.OnSurface;
                break;

            default:
                _primaryBtn.ApplyColors(_brushes.Primary, _brushes.OnPrimary, _brushes.SubtleHover, _brushes.SurfaceContainer);
                _primaryIcon.Foreground = _brushes.OnPrimary;
                _primaryText.Foreground = _brushes.OnPrimary;
                break;
        }
    }

    private void StartSpringLoop()
    {
        if (!UiMotion.IsEnabled || !IsLoaded)
        {
            _primaryFlexSpring.Snap(_primaryFlexSpring.Target);
            _strikeFlexSpring.Snap(_strikeFlexSpring.Target);
            ApplyColumnWeights();
            return;
        }

        if (_isRendering) return;
        _clock.Restart();
        _lastTickSec = 0.0;
        _isRendering = true;
        CompositionTarget.Rendering += OnSpringTick;
    }

    private void StopSpringLoop()
    {
        if (!_isRendering) return;
        CompositionTarget.Rendering -= OnSpringTick;
        _isRendering = false;
    }

    private double _lastPrimaryWeight = -1;
    private double _lastStrikeWeight = -1;

    private void OnSpringTick(object? sender, object e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTickSec, 0.001, 0.025);
        _lastTickSec = now;
        _primaryFlexSpring.Step(dt);
        _strikeFlexSpring.Step(dt);
        ApplyColumnWeights();

        if (_primaryFlexSpring.IsSettled(0.002, 0.01) && _strikeFlexSpring.IsSettled(0.002, 0.01))
        {
            _primaryFlexSpring.Snap(_primaryFlexSpring.Target);
            _strikeFlexSpring.Snap(_strikeFlexSpring.Target);
            ApplyColumnWeights(force: true);
            StopSpringLoop();
        }
    }

    private void ApplyColumnWeights(bool force = false)
    {
        double pw = Math.Max(0.5, _primaryFlexSpring.Value);
        double sw = Math.Max(0.25, _strikeFlexSpring.Value);
        if (!force && Math.Abs(pw - _lastPrimaryWeight) < 0.0015 && Math.Abs(sw - _lastStrikeWeight) < 0.0015)
        {
            return;
        }

        _lastPrimaryWeight = pw;
        _lastStrikeWeight = sw;
        _primaryCol.Width = new GridLength(pw, GridUnitType.Star);
        _strikeCol.Width = new GridLength(sw, GridUnitType.Star);
    }
}
