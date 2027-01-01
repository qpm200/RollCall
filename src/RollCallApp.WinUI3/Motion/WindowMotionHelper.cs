#nullable enable
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using RollCallApp.WinUI3.Styling;
using Windows.Foundation;

namespace RollCallApp.WinUI3.Motion;

/// <summary>
/// Managed window entrance/exit, style-switch, and theme cross-dissolve helpers.
/// Guarantees:
/// - Single active Storyboard per UIElement (stops previous animations cleanly before starting new ones)
/// - FillBehavior.Stop with explicit local target values (never locks Opacity=0 via HoldEnd)
/// - Smooth non-overshooting easing (no BackEase chrome clipping)
/// - Opacity-only transitions for Apple Liquid Glass so desktop refraction coordinates stay 1:1 aligned
/// </summary>
internal static class WindowMotionHelper
{
    private static readonly ConditionalWeakTable<UIElement, Storyboard> s_activeStoryboards = new();

    public static void PrepareWindowEntrance(UIElement target, AppUiStyle style)
    {
        StopActiveAnimation(target);
        CompositeTransform ct = EnsureTransform(target);

        if (!UiMotion.IsEnabled)
        {
            ResetTransform(ct);
            target.Opacity = 1.0;
            return;
        }

        if (style == AppUiStyle.LiquidGlass)
        {
            ResetTransform(ct);
            target.Opacity = 0.0;
            return;
        }

        double initialScale = style == AppUiStyle.Material3 ? 0.965 : 0.975;
        ct.ScaleX = initialScale;
        ct.ScaleY = initialScale;
        ct.TranslateY = style == AppUiStyle.Material3 ? 6.0 : 3.0;
        target.Opacity = 0.0;
    }

    public static void PlayWindowEntrance(UIElement target, AppUiStyle style)
    {
        StopActiveAnimation(target);
        CompositeTransform ct = EnsureTransform(target);

        if (!UiMotion.IsEnabled)
        {
            ResetTransform(ct);
            target.Opacity = 1.0;
            return;
        }

        var sb = new Storyboard();
        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (style == AppUiStyle.LiquidGlass)
        {
            ResetTransform(ct);
            target.Opacity = 1.0;
            AddAnim(sb, target, "Opacity", 0.0, 1.0, TimeSpan.FromMilliseconds(185), fadeEase);
            BeginManaged(target, sb);
            return;
        }

        double fromScale = style == AppUiStyle.Material3 ? 0.965 : 0.975;
        double fromY = style == AppUiStyle.Material3 ? 6.0 : 3.0;
        int durationMs = style == AppUiStyle.Material3 ? 200 : 175;
        var dur = TimeSpan.FromMilliseconds(durationMs);

        // Commit resting final local values up front; FillBehavior.Stop releases back to them seamlessly.
        ResetTransform(ct);
        target.Opacity = 1.0;

        AddAnim(sb, ct, "ScaleX", fromScale, 1.0, dur, fadeEase);
        AddAnim(sb, ct, "ScaleY", fromScale, 1.0, dur, fadeEase);
        AddAnim(sb, ct, "TranslateY", fromY, 0.0, dur, fadeEase);
        AddAnim(sb, target, "Opacity", 0.0, 1.0, TimeSpan.FromMilliseconds(Math.Max(110, durationMs - 35)), fadeEase);
        BeginManaged(target, sb);
    }

    public static async Task PlayWindowExitAsync(UIElement target, AppUiStyle style, CancellationToken ct = default)
    {
        CompositeTransform transform = EnsureTransform(target);
        double curOpacity = target.Opacity;
        double curScaleX = transform.ScaleX;
        double curScaleY = transform.ScaleY;
        double curTranslateY = transform.TranslateY;

        StopActiveAnimation(target);

        if (!UiMotion.IsEnabled)
        {
            target.Opacity = 0.0;
            return;
        }

        const int durationMs = 120;
        var dur = TimeSpan.FromMilliseconds(durationMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var sb = new Storyboard();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (style == AppUiStyle.LiquidGlass)
        {
            ResetTransform(transform);
            target.Opacity = 0.0;
            AddAnim(sb, target, "Opacity", curOpacity, 0.0, dur, ease);
        }
        else
        {
            double toScale = style == AppUiStyle.Material3 ? 0.965 : 0.975;
            transform.ScaleX = toScale;
            transform.ScaleY = toScale;
            transform.TranslateY = 4.0;
            target.Opacity = 0.0;

            AddAnim(sb, transform, "ScaleX", curScaleX, toScale, dur, ease);
            AddAnim(sb, transform, "ScaleY", curScaleY, toScale, dur, ease);
            AddAnim(sb, transform, "TranslateY", curTranslateY, 4.0, dur, ease);
            AddAnim(sb, target, "Opacity", curOpacity, 0.0, dur, ease);
        }

        sb.Completed += (_, _) =>
        {
            ClearManagedIfCurrent(target, sb);
            tcs.TrySetResult(true);
        };

        BeginManaged(target, sb, attachAutoClear: false);

        try
        {
            await Task.WhenAny(tcs.Task, Task.Delay(durationMs + 80, ct));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            StopIfCurrent(target, sb);
        }
    }

    /// <summary>
    /// Stage 1 of style switching (~90ms clean opacity fade-out without scaling RootGrid,
    /// avoiding Liquid Glass coordinate distortion while hiding Win32 DWM chrome swaps).
    /// </summary>
    public static async Task PlayStyleSwitchOutAsync(UIElement target, CancellationToken ct = default)
    {
        double curOpacity = target.Opacity;
        StopActiveAnimation(target);

        if (!UiMotion.IsEnabled)
        {
            target.Opacity = 0.0;
            return;
        }

        const int durationMs = 90;
        var dur = TimeSpan.FromMilliseconds(durationMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var sb = new Storyboard();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        target.Opacity = 0.0;
        AddAnim(sb, target, "Opacity", curOpacity, 0.0, dur, ease);

        sb.Completed += (_, _) =>
        {
            ClearManagedIfCurrent(target, sb);
            tcs.TrySetResult(true);
        };

        BeginManaged(target, sb, attachAutoClear: false);

        try
        {
            await Task.WhenAny(tcs.Task, Task.Delay(durationMs + 60, ct));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            StopIfCurrent(target, sb);
        }
    }

    /// <summary>
    /// Stage 2 of style switching (~165ms non-overshooting entrance; pure opacity for Liquid Glass).
    /// </summary>
    public static void PlayStyleSwitchIn(UIElement target, AppUiStyle newStyle)
    {
        StopActiveAnimation(target);
        CompositeTransform transform = EnsureTransform(target);

        if (!UiMotion.IsEnabled)
        {
            ResetTransform(transform);
            target.Opacity = 1.0;
            return;
        }

        var sb = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (newStyle == AppUiStyle.LiquidGlass)
        {
            ResetTransform(transform);
            target.Opacity = 1.0;
            AddAnim(sb, target, "Opacity", 0.0, 1.0, TimeSpan.FromMilliseconds(165), ease);
            BeginManaged(target, sb);
            return;
        }

        double fromScale = newStyle == AppUiStyle.Material3 ? 0.965 : 0.975;
        var dur = TimeSpan.FromMilliseconds(170);

        ResetTransform(transform);
        target.Opacity = 1.0;

        AddAnim(sb, transform, "ScaleX", fromScale, 1.0, dur, ease);
        AddAnim(sb, transform, "ScaleY", fromScale, 1.0, dur, ease);
        AddAnim(sb, target, "Opacity", 0.0, 1.0, TimeSpan.FromMilliseconds(145), ease);
        BeginManaged(target, sb);
    }

    /// <summary>
    /// Smooth 160ms opacity cross-dissolve on Light/Dark or Monet palette switch.
    /// </summary>
    public static void PlayThemeCrossDissolve(UIElement target)
    {
        StopActiveAnimation(target);

        if (!UiMotion.IsEnabled)
        {
            target.Opacity = 1.0;
            return;
        }

        var sb = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        target.Opacity = 1.0;
        AddAnim(sb, target, "Opacity", 0.78, 1.0, TimeSpan.FromMilliseconds(160), ease);
        BeginManaged(target, sb);
    }

    public static void StopActiveAnimation(UIElement target)
    {
        if (s_activeStoryboards.TryGetValue(target, out Storyboard? existing))
        {
            s_activeStoryboards.Remove(target);
            try
            {
                existing.Stop();
            }
            catch
            {
            }
        }
    }

    private static void BeginManaged(UIElement target, Storyboard sb, bool attachAutoClear = true)
    {
        if (attachAutoClear)
        {
            sb.Completed += (_, _) => ClearManagedIfCurrent(target, sb);
        }

        s_activeStoryboards.AddOrUpdate(target, sb);
        sb.Begin();
    }

    private static void ClearManagedIfCurrent(UIElement target, Storyboard sb)
    {
        if (s_activeStoryboards.TryGetValue(target, out Storyboard? current) && ReferenceEquals(current, sb))
        {
            s_activeStoryboards.Remove(target);
        }
    }

    private static void StopIfCurrent(UIElement target, Storyboard sb)
    {
        if (s_activeStoryboards.TryGetValue(target, out Storyboard? current) && ReferenceEquals(current, sb))
        {
            s_activeStoryboards.Remove(target);
            try
            {
                sb.Stop();
            }
            catch
            {
            }
        }
    }

    private static void ResetTransform(CompositeTransform ct)
    {
        ct.ScaleX = 1.0;
        ct.ScaleY = 1.0;
        ct.TranslateY = 0.0;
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
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }
}
