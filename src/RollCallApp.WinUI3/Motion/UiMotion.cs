using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace RollCallApp.WinUI3.Motion;

/// <summary>
/// Centralized minimalist silky-smooth (monotonic Cubic-Out, zero overshoot)
/// UI interaction motion timings and interruptible GPU-accelerated helpers.
/// Respects the shared App animation toggle and Windows system animation settings.
/// </summary>
internal static class UiMotion
{
    public const int EdgeSlideDurationMs = 180;
    public const int PinCrossFadeDurationMs = 170;
    public const int RollingNumberDurationMs = 240;
    public const int RowTransitionDurationMs = 180;
    public const int LeaderboardBarDurationMs = 260;
    public const int LeaderboardBarRetractDurationMs = 220;
    public const int LeaderboardBarStaggerStepMs = 22;
    public const int LeaderboardBarMaxStaggerMs = 160;
    public const int EmptyStateFadeDurationMs = 180;
    public const int ResetDefaultFadeDurationMs = 160;

    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<string, Storyboard>> ActiveStoryboards = new();

    public static bool IsEnabled
    {
        get
        {
            try
            {
                if (Application.Current is App app)
                {
                    return app.IsAnimationsEnabled;
                }
            }
            catch (Exception ex)
            {
                Helpers.AppLogger.Warn("UiMotion", "Application.Current unavailable; falling back to system animation setting.", ex);
            }

            return Controls.SlotReelPresenter.IsSystemAnimationsEnabled();
        }
    }

    public static CompositeTransform EnsureCompositeTransform(UIElement element)
    {
        if (element.RenderTransform is CompositeTransform existing)
        {
            return existing;
        }

        var transform = new CompositeTransform();
        element.RenderTransform = transform;
        return transform;
    }

    public static void StopAnimation(DependencyObject target, string key)
    {
        if (ActiveStoryboards.TryGetValue(target, out Dictionary<string, Storyboard>? map) &&
            map.TryGetValue(key, out Storyboard? existing))
        {
            existing.Stop();
            map.Remove(key);
        }
    }

    public static void AnimateOpacity(
        UIElement element,
        double to,
        int durationMs,
        double? from = null,
        Action? onCompleted = null)
    {
        StopAnimation(element, "Opacity");

        if (!IsEnabled || durationMs <= 0)
        {
            element.Opacity = to;
            onCompleted?.Invoke();
            return;
        }

        double startValue = from ?? element.Opacity;
        if (Math.Abs(startValue - to) < 0.001)
        {
            element.Opacity = to;
            onCompleted?.Invoke();
            return;
        }

        element.Opacity = startValue;
        RunDoubleAnimation(element, "Opacity", "Opacity", startValue, to, durationMs, delayMs: 0, onCompleted);
    }

    public static void AnimateTransformProperty(
        UIElement owner,
        CompositeTransform transform,
        string propertyName,
        double to,
        int durationMs,
        double? from = null,
        int delayMs = 0,
        Action? onCompleted = null)
    {
        string key = "Transform." + propertyName;
        StopAnimation(owner, key);

        if (!IsEnabled || durationMs <= 0)
        {
            SetCompositeProperty(transform, propertyName, to);
            onCompleted?.Invoke();
            return;
        }

        double startValue = from ?? GetCompositeProperty(transform, propertyName);
        if (Math.Abs(startValue - to) < 0.001 && delayMs <= 0)
        {
            SetCompositeProperty(transform, propertyName, to);
            onCompleted?.Invoke();
            return;
        }

        SetCompositeProperty(transform, propertyName, startValue);
        RunDoubleAnimation(owner, key, propertyName, startValue, to, durationMs, delayMs, onCompleted, transform);
    }

    public static void AnimateScale(
        UIElement element,
        double from,
        double to,
        int durationMs,
        int delayMs = 0,
        Action? onCompleted = null)
    {
        CompositeTransform transform = EnsureCompositeTransform(element);
        AnimateTransformProperty(element, transform, "ScaleX", to, durationMs, from: from, delayMs: delayMs);
        AnimateTransformProperty(element, transform, "ScaleY", to, durationMs, from: from, delayMs: delayMs, onCompleted: onCompleted);
    }

    public static void AnimateScaleFadeIn(
        UIElement element,
        double fromScale = 0.96,
        int durationMs = 200)
    {
        element.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        AnimateOpacity(element, 1.0, durationMs, from: 0.0);
        AnimateScale(element, from: fromScale, to: 1.0, durationMs: durationMs);
    }

    private static void RunDoubleAnimation(
        DependencyObject owner,
        string key,
        string propertyName,
        double from,
        double to,
        int durationMs,
        int delayMs,
        Action? onCompleted,
        DependencyObject? animationTarget = null)
    {
        DependencyObject target = animationTarget ?? owner;
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
            BeginTime = delayMs > 0 ? TimeSpan.FromMilliseconds(delayMs) : TimeSpan.Zero,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, propertyName);

        Dictionary<string, Storyboard> map = ActiveStoryboards.GetOrCreateValue(owner);
        map[key] = storyboard;

        storyboard.Completed += (_, _) =>
        {
            if (ActiveStoryboards.TryGetValue(owner, out Dictionary<string, Storyboard>? currentMap) &&
                currentMap.TryGetValue(key, out Storyboard? currentSb) &&
                ReferenceEquals(currentSb, storyboard))
            {
                currentMap.Remove(key);
            }

            if (target is UIElement ui && propertyName == "Opacity")
            {
                ui.Opacity = to;
            }
            else if (target is CompositeTransform ct)
            {
                SetCompositeProperty(ct, propertyName, to);
            }

            onCompleted?.Invoke();
        };

        storyboard.Begin();
    }

    private static double GetCompositeProperty(CompositeTransform transform, string propertyName) => propertyName switch
    {
        "TranslateX" => transform.TranslateX,
        "TranslateY" => transform.TranslateY,
        "ScaleX" => transform.ScaleX,
        "ScaleY" => transform.ScaleY,
        "Rotation" => transform.Rotation,
        _ => 0.0
    };

    private static void SetCompositeProperty(CompositeTransform transform, string propertyName, double value)
    {
        switch (propertyName)
        {
            case "TranslateX":
                transform.TranslateX = value;
                break;
            case "TranslateY":
                transform.TranslateY = value;
                break;
            case "ScaleX":
                transform.ScaleX = value;
                break;
            case "ScaleY":
                transform.ScaleY = value;
                break;
            case "Rotation":
                transform.Rotation = value;
                break;
        }
    }
}
