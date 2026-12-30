#nullable enable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using RollCallApp.WinUI3.Styling;
using Windows.Foundation;

namespace RollCallApp.WinUI3.Motion;

/// <summary>
/// Shared native window entrance/exit spring choreography, anti-flicker two-stage style switch,
/// and smooth 180ms theme/Monet cross-dissolve helpers across MainWindow, child windows, and dialogs.
/// </summary>
internal static class WindowMotionHelper
{
    public static void PrepareWindowEntrance(UIElement target, AppUiStyle style)
    {
        if (!UiMotion.IsEnabled)
        {
            target.Opacity = 1.0;
            return;
        }

        double initialScale = style switch
        {
            AppUiStyle.LiquidGlass => 0.92,
            AppUiStyle.Material3 => 0.94,
            _ => 0.97
        };

        CompositeTransform ct = EnsureTransform(target);
        ct.ScaleX = initialScale;
        ct.ScaleY = initialScale;
        ct.TranslateY = style == AppUiStyle.Material3 ? 8.0 : 4.0;
        target.Opacity = 0.0;
    }

    public static void PlayWindowEntrance(UIElement target, AppUiStyle style)
    {
        CompositeTransform ct = EnsureTransform(target);
        if (!UiMotion.IsEnabled)
        {
            ct.ScaleX = 1.0;
            ct.ScaleY = 1.0;
            ct.TranslateY = 0.0;
            target.Opacity = 1.0;
            return;
        }

        double fromScale = style switch
        {
            AppUiStyle.LiquidGlass => 0.92,
            AppUiStyle.Material3 => 0.94,
            _ => 0.97
        };
        double fromY = style == AppUiStyle.Material3 ? 8.0 : 4.0;
        int durationMs = style switch
        {
            AppUiStyle.LiquidGlass => 250,
            AppUiStyle.Material3 => 230,
            _ => 190
        };

        ct.ScaleX = fromScale;
        ct.ScaleY = fromScale;
        ct.TranslateY = fromY;
        target.Opacity = 0.0;

        var sb = new Storyboard();
        var dur = TimeSpan.FromMilliseconds(durationMs);
        EasingFunctionBase scaleEase = style == AppUiStyle.WinUI
            ? new CubicEase { EasingMode = EasingMode.EaseOut }
            : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = style == AppUiStyle.LiquidGlass ? 0.24 : 0.20 };
        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };

        AddAnim(sb, ct, "ScaleX", fromScale, 1.0, dur, scaleEase);
        AddAnim(sb, ct, "ScaleY", fromScale, 1.0, dur, scaleEase);
        AddAnim(sb, ct, "TranslateY", fromY, 0.0, dur, fadeEase);
        AddAnim(sb, target, "Opacity", 0.0, 1.0, TimeSpan.FromMilliseconds(Math.Max(110, durationMs - 60)), fadeEase);
        sb.Begin();
    }

    public static async Task PlayWindowExitAsync(UIElement target, AppUiStyle style, CancellationToken ct = default)
    {
        if (!UiMotion.IsEnabled)
        {
            return;
        }

        CompositeTransform transform = EnsureTransform(target);
        double toScale = style switch
        {
            AppUiStyle.LiquidGlass => 0.93,
            AppUiStyle.Material3 => 0.95,
            _ => 0.97
        };
        int durationMs = 130;

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sb = new Storyboard();
        var dur = TimeSpan.FromMilliseconds(durationMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

        AddAnim(sb, transform, "ScaleX", transform.ScaleX, toScale, dur, ease);
        AddAnim(sb, transform, "ScaleY", transform.ScaleY, toScale, dur, ease);
        AddAnim(sb, transform, "TranslateY", transform.TranslateY, 5.0, dur, ease);
        AddAnim(sb, target, "Opacity", target.Opacity, 0.0, dur, ease);
        sb.Completed += (_, _) => tcs.TrySetResult(true);
        sb.Begin();

        try
        {
            await Task.WhenAny(tcs.Task, Task.Delay(durationMs + 40, ct));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Stage 1 of anti-flicker two-stage style switching (~95ms scale-down + fade-out)
    /// hiding Win32 DWM frame transitions so zero white/black 1-frame flash appears.
    /// </summary>
    public static async Task PlayStyleSwitchOutAsync(UIElement target, CancellationToken ct = default)
    {
        if (!UiMotion.IsEnabled)
        {
            return;
        }

        CompositeTransform transform = EnsureTransform(target);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sb = new Storyboard();
        var dur = TimeSpan.FromMilliseconds(95);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

        AddAnim(sb, transform, "ScaleX", 1.0, 0.96, dur, ease);
        AddAnim(sb, transform, "ScaleY", 1.0, 0.96, dur, ease);
        AddAnim(sb, target, "Opacity", target.Opacity, 0.0, dur, ease);
        sb.Completed += (_, _) => tcs.TrySetResult(true);
        sb.Begin();

        try
        {
            await Task.WhenAny(tcs.Task, Task.Delay(120, ct));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Stage 2 of anti-flicker two-stage style switching (~165ms style-native spring entrance).
    /// </summary>
    public static void PlayStyleSwitchIn(UIElement target, AppUiStyle newStyle)
    {
        CompositeTransform transform = EnsureTransform(target);
        if (!UiMotion.IsEnabled)
        {
            transform.ScaleX = 1.0;
            transform.ScaleY = 1.0;
            transform.TranslateY = 0.0;
            target.Opacity = 1.0;
            return;
        }

        double fromScale = newStyle switch
        {
            AppUiStyle.LiquidGlass => 0.94,
            AppUiStyle.Material3 => 0.95,
            _ => 0.97
        };
        int durationMs = newStyle == AppUiStyle.WinUI ? 160 : 185;

        transform.ScaleX = fromScale;
        transform.ScaleY = fromScale;
        transform.TranslateY = 0.0;
        target.Opacity = 0.0;

        var sb = new Storyboard();
        var dur = TimeSpan.FromMilliseconds(durationMs);
        EasingFunctionBase scaleEase = newStyle == AppUiStyle.WinUI
            ? new CubicEase { EasingMode = EasingMode.EaseOut }
            : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.20 };
        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };

        AddAnim(sb, transform, "ScaleX", fromScale, 1.0, dur, scaleEase);
        AddAnim(sb, transform, "ScaleY", fromScale, 1.0, dur, scaleEase);
        AddAnim(sb, target, "Opacity", 0.0, 1.0, TimeSpan.FromMilliseconds(140), fadeEase);
        sb.Begin();
    }

    /// <summary>
    /// Smooth 180ms opacity cross-dissolve on Light/Dark or Monet palette switch (no chrome flash).
    /// </summary>
    public static void PlayThemeCrossDissolve(UIElement target)
    {
        if (!UiMotion.IsEnabled)
        {
            target.Opacity = 1.0;
            return;
        }

        var sb = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        AddAnim(sb, target, "Opacity", 0.72, 1.0, TimeSpan.FromMilliseconds(180), ease);
        sb.Begin();
    }

    private static CompositeTransform EnsureTransform(UIElement element)
    {
        if (element.RenderTransform is CompositeTransform existing)
        {
            return existing;
        }

        element.RenderTransformOrigin = new Point(0.5, 0.5);
        var ct = new CompositeTransform();
        element.RenderTransform = ct;
        return ct;
    }

    private static void AddAnim(
        Storyboard sb,
        DependencyObject target,
        string property,
        double from,
        double to,
        Duration duration,
        EasingFunctionBase ease)
    {
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = duration,
            EasingFunction = ease
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }
}
