using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RollCallApp.WinUI3.Motion;
using RollCallCore;
using Windows.Foundation;

namespace RollCallApp.WinUI3.Controls;

/// <summary>
/// Minimalist silky-smooth directional rolling numeric display for KPI counters.
/// Increases roll upward, decreases roll downward, large jumps cap to at most 4
/// steps, and digit-count expansions/contractions smoothly animate slot width
/// with zero overshoot.
/// </summary>
public sealed class RollingNumberText : UserControl
{
    public static readonly DependencyProperty SuffixProperty = DependencyProperty.Register(
        nameof(Suffix),
        typeof(string),
        typeof(RollingNumberText),
        new PropertyMetadata(string.Empty, OnAppearanceChanged));

    private sealed class AnimatedSlot
    {
        public required Grid Container { get; init; }
        public required RectangleGeometry ClipGeometry { get; init; }
        public required TranslateTransform StripTransform { get; init; }
        public required double StartWidth { get; init; }
        public required double EndWidth { get; init; }
        public required double StartOpacity { get; init; }
        public required double EndOpacity { get; init; }
        public required double StartY { get; init; }
        public required double EndY { get; init; }
    }

    private readonly StackPanel _rootPanel;
    private readonly StackPanel _digitsPanel;
    private readonly TextBlock _suffixText;
    private readonly List<AnimatedSlot> _activeSlots = [];
    private readonly Stopwatch _clock = new();
    private int _currentValue;
    private bool _isAnimating;
    private bool _initialized;

    public string Suffix
    {
        get => (string)GetValue(SuffixProperty);
        set => SetValue(SuffixProperty, value ?? string.Empty);
    }

    public int Value => _currentValue;

    public RollingNumberText()
    {
        FontSize = 22;
        FontWeight = FontWeights.SemiBold;
        IsTabStop = false;

        _digitsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        _suffixText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        _rootPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        _rootPanel.Children.Add(_digitsPanel);
        _rootPanel.Children.Add(_suffixText);

        Content = _rootPanel;

        RegisterPropertyChangedCallback(FontFamilyProperty, (_, _) => RefreshVisualStyle());
        RegisterPropertyChangedCallback(FontSizeProperty, (_, _) => RefreshVisualStyle());
        RegisterPropertyChangedCallback(FontWeightProperty, (_, _) => RefreshVisualStyle());
        RegisterPropertyChangedCallback(ForegroundProperty, (_, _) => RefreshVisualStyle());
        ActualThemeChanged += (_, _) => RefreshVisualStyle();
        Unloaded += (_, _) => StopAnimationAndSettle();

        RenderStatic(0);
    }

    private static void OnAppearanceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RollingNumberText control)
        {
            control.SyncSuffixText();
        }
    }

    /// <summary>
    /// Immediately sets the displayed value without animation (e.g. initial load or starting baseline).
    /// </summary>
    public void SnapToValue(int value, string? suffix = null)
    {
        if (suffix is not null)
        {
            Suffix = suffix;
        }

        int clamped = Math.Max(0, value);
        StopRenderingLoop();
        _currentValue = clamped;
        _initialized = true;
        RenderStatic(clamped);
    }

    /// <summary>
    /// Transitions smoothly to the target integer value using directional monotonic vertical rolling.
    /// Interruptible: calling again mid-animation seamlessly starts from the latest value.
    /// </summary>
    public void SetValue(int nextValue, string? suffix = null, bool animate = true)
    {
        if (suffix is not null)
        {
            Suffix = suffix;
        }

        int clamped = Math.Max(0, nextValue);
        if (!_initialized)
        {
            SnapToValue(clamped);
            return;
        }

        int previousValue = _currentValue;
        _currentValue = clamped;

        if (!animate || !UiMotion.IsEnabled || previousValue == clamped)
        {
            StopRenderingLoop();
            RenderStatic(clamped);
            return;
        }

        RollingNumberTransitionPlan plan = RollingNumberPlanner.BuildPlan(previousValue, clamped);
        if (!plan.HasChange)
        {
            StopRenderingLoop();
            RenderStatic(clamped);
            return;
        }

        StartTransition(plan);
    }

    private void SyncSuffixText()
    {
        string suffix = Suffix;
        if (string.IsNullOrEmpty(suffix))
        {
            _suffixText.Text = string.Empty;
            _suffixText.Visibility = Visibility.Collapsed;
        }
        else
        {
            ApplyTypography(_suffixText);
            _suffixText.Text = suffix;
            _suffixText.Visibility = Visibility.Visible;
        }
    }

    private void RefreshVisualStyle()
    {
        SyncSuffixText();
        if (_isAnimating)
        {
            // Keep animation crisp without flickering; settle to updated typography if needed.
            foreach (AnimatedSlot slot in _activeSlots)
            {
                if (slot.Container.Children.Count > 0 && slot.Container.Children[0] is StackPanel strip)
                {
                    foreach (UIElement child in strip.Children)
                    {
                        if (child is TextBlock tb)
                        {
                            ApplyTypography(tb);
                        }
                    }
                }
            }
        }
        else
        {
            RenderStatic(_currentValue);
        }
    }

    private double GetCellHeight() => Math.Ceiling(FontSize * 1.24);

    private double GetDigitWidth() => Math.Ceiling(FontSize * 0.60);

    private void ApplyTypography(TextBlock tb)
    {
        if (FontFamily is not null)
        {
            tb.FontFamily = FontFamily;
        }

        tb.FontSize = FontSize;
        tb.FontWeight = FontWeight;
        if (Foreground is not null)
        {
            tb.Foreground = Foreground;
        }
    }

    private TextBlock CreateGlyphText(string text, double cellWidth, double cellHeight)
    {
        var tb = new TextBlock
        {
            Text = text,
            Width = cellWidth,
            Height = cellHeight,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            LineHeight = cellHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        ApplyTypography(tb);
        return tb;
    }

    private void RenderStatic(int value)
    {
        SyncSuffixText();
        _digitsPanel.Children.Clear();
        _activeSlots.Clear();

        double cellHeight = GetCellHeight();
        double digitWidth = GetDigitWidth();
        string text = value.ToString(CultureInfo.InvariantCulture);

        for (int i = 0; i < text.Length; i++)
        {
            var tb = CreateGlyphText(text[i].ToString(), digitWidth, cellHeight);
            _digitsPanel.Children.Add(tb);
        }
    }

    private void StartTransition(RollingNumberTransitionPlan plan)
    {
        StopRenderingLoop();
        SyncSuffixText();
        _digitsPanel.Children.Clear();
        _activeSlots.Clear();

        double cellHeight = GetCellHeight();
        double digitWidth = GetDigitWidth();

        for (int i = 0; i < plan.Slots.Length; i++)
        {
            RollingDigitSlotPlan slotPlan = plan.Slots[i];
            if (slotPlan.Kind == RollingDigitSlotKind.Unchanged)
            {
                var staticGlyph = CreateGlyphText(
                    slotPlan.NewDigit.ToString(CultureInfo.InvariantCulture),
                    digitWidth,
                    cellHeight);
                _digitsPanel.Children.Add(staticGlyph);
                continue;
            }

            var strip = new StackPanel { Orientation = Orientation.Vertical };
            double startWidth = digitWidth;
            double endWidth = digitWidth;
            double startOpacity = 1.0;
            double endOpacity = 1.0;
            double startY;
            double endY;

            if (slotPlan.Kind == RollingDigitSlotKind.Appearing)
            {
                startWidth = 0.0;
                endWidth = digitWidth;
                startOpacity = 0.0;
                endOpacity = 1.0;
                string newStr = slotPlan.NewDigit.ToString(CultureInfo.InvariantCulture);
                if (plan.IsIncreasing)
                {
                    strip.Children.Add(CreateGlyphText(string.Empty, digitWidth, cellHeight));
                    strip.Children.Add(CreateGlyphText(newStr, digitWidth, cellHeight));
                    startY = 0.0;
                    endY = -cellHeight;
                }
                else
                {
                    strip.Children.Add(CreateGlyphText(newStr, digitWidth, cellHeight));
                    strip.Children.Add(CreateGlyphText(string.Empty, digitWidth, cellHeight));
                    startY = -cellHeight;
                    endY = 0.0;
                }
            }
            else if (slotPlan.Kind == RollingDigitSlotKind.Disappearing)
            {
                startWidth = digitWidth;
                endWidth = 0.0;
                startOpacity = 1.0;
                endOpacity = 0.0;
                string oldStr = slotPlan.OldDigit.ToString(CultureInfo.InvariantCulture);
                if (plan.IsIncreasing)
                {
                    strip.Children.Add(CreateGlyphText(oldStr, digitWidth, cellHeight));
                    strip.Children.Add(CreateGlyphText(string.Empty, digitWidth, cellHeight));
                    startY = 0.0;
                    endY = -cellHeight;
                }
                else
                {
                    strip.Children.Add(CreateGlyphText(string.Empty, digitWidth, cellHeight));
                    strip.Children.Add(CreateGlyphText(oldStr, digitWidth, cellHeight));
                    startY = -cellHeight;
                    endY = 0.0;
                }
            }
            else
            {
                // Rolling digit: increasing rolls upward (new enters from bottom),
                // decreasing rolls downward (new enters from top).
                int[] seq = slotPlan.Digits;
                if (plan.IsIncreasing)
                {
                    for (int k = 0; k < seq.Length; k++)
                    {
                        strip.Children.Add(CreateGlyphText(seq[k].ToString(CultureInfo.InvariantCulture), digitWidth, cellHeight));
                    }

                    startY = 0.0;
                    endY = -(seq.Length - 1) * cellHeight;
                }
                else
                {
                    for (int k = seq.Length - 1; k >= 0; k--)
                    {
                        strip.Children.Add(CreateGlyphText(seq[k].ToString(CultureInfo.InvariantCulture), digitWidth, cellHeight));
                    }

                    startY = -(seq.Length - 1) * cellHeight;
                    endY = 0.0;
                }
            }

            var stripTransform = new TranslateTransform { Y = startY };
            strip.RenderTransform = stripTransform;

            var clip = new RectangleGeometry { Rect = new Rect(0, 0, startWidth, cellHeight) };
            var container = new Grid
            {
                Width = startWidth,
                Height = cellHeight,
                Opacity = startOpacity,
                Clip = clip,
                VerticalAlignment = VerticalAlignment.Center
            };
            container.Children.Add(strip);
            _digitsPanel.Children.Add(container);

            _activeSlots.Add(new AnimatedSlot
            {
                Container = container,
                ClipGeometry = clip,
                StripTransform = stripTransform,
                StartWidth = startWidth,
                EndWidth = endWidth,
                StartOpacity = startOpacity,
                EndOpacity = endOpacity,
                StartY = startY,
                EndY = endY
            });
        }

        if (_activeSlots.Count == 0)
        {
            RenderStatic(_currentValue);
            return;
        }

        _clock.Restart();
        _isAnimating = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        if (!_isAnimating)
        {
            return;
        }

        double t = _clock.Elapsed.TotalMilliseconds / UiMotion.RollingNumberDurationMs;
        if (t >= 1.0)
        {
            StopAnimationAndSettle();
            return;
        }

        double ease = RollingNumberPlanner.QuintOut(t);
        double cellHeight = GetCellHeight();

        for (int i = 0; i < _activeSlots.Count; i++)
        {
            AnimatedSlot slot = _activeSlots[i];
            if (Math.Abs(slot.EndWidth - slot.StartWidth) > 0.01)
            {
                double width = Math.Max(0.0, slot.StartWidth + ((slot.EndWidth - slot.StartWidth) * ease));
                slot.Container.Width = width;
                slot.ClipGeometry.Rect = new Rect(0, 0, width, cellHeight);
            }

            if (Math.Abs(slot.EndOpacity - slot.StartOpacity) > 0.001)
            {
                double opacity = slot.StartOpacity + ((slot.EndOpacity - slot.StartOpacity) * ease);
                slot.Container.Opacity = Math.Clamp(opacity, 0.0, 1.0);
            }

            slot.StripTransform.Y = slot.StartY + ((slot.EndY - slot.StartY) * ease);
        }
    }

    private void StopRenderingLoop()
    {
        if (_isAnimating)
        {
            CompositionTarget.Rendering -= OnRendering;
            _isAnimating = false;
        }

        _clock.Reset();
    }

    private void StopAnimationAndSettle()
    {
        StopRenderingLoop();
        RenderStatic(_currentValue);
    }
}
