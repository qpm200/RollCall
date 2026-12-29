using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace RollCallApp.WinUI3.Helpers;

public enum AppBackdropMaterial
{
    Mica,
    Acrylic,
    AcrylicThin
}

/// <summary>
/// Manages WinUI 3 window backdrop materials (Mica, Acrylic, Thin Acrylic) with
/// automatic OS fallback, theme-aware tint tuning, and always-active Acrylic support
/// for pinned floating windows.
/// </summary>
internal static class BackdropManager
{
    public static AppBackdropMaterial Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return AppBackdropMaterial.Mica;
        }

        return raw.Trim() switch
        {
            "Acrylic" => AppBackdropMaterial.Acrylic,
            "AcrylicThin" => AppBackdropMaterial.AcrylicThin,
            _ => AppBackdropMaterial.Mica
        };
    }

    public static string ToSettingValue(AppBackdropMaterial material)
    {
        return material switch
        {
            AppBackdropMaterial.Acrylic => "Acrylic",
            AppBackdropMaterial.AcrylicThin => "AcrylicThin",
            _ => "Mica"
        };
    }

    public static bool IsAcrylicMaterial(AppBackdropMaterial material) =>
        material is AppBackdropMaterial.Acrylic or AppBackdropMaterial.AcrylicThin;

    public static void ApplyForStyle(
        Window window,
        Styling.AppUiStyle style,
        AppBackdropMaterial material,
        bool keepActiveWhenUnfocused)
    {
        if (style == Styling.AppUiStyle.LiquidGlass)
        {
            TransparentWindowHelper.EnsureTransparentBackdrop(window);
            return;
        }

        if (style == Styling.AppUiStyle.Material3)
        {
            try
            {
                window.SystemBackdrop = null;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("BackdropManager", "Failed clearing system backdrop for Material3 style.", ex);
            }

            return;
        }

        ApplyToWindow(window, material, keepActiveWhenUnfocused);
    }

    public static void ApplyToWindow(
        Window window,
        AppBackdropMaterial material,
        bool keepActiveWhenUnfocused)
    {
        try
        {
            switch (material)
            {
                case AppBackdropMaterial.Acrylic:
                    if (DesktopAcrylicController.IsSupported())
                    {
                        window.SystemBackdrop = new PersistentAcrylicBackdrop(
                            DesktopAcrylicKind.Base,
                            keepActiveWhenUnfocused);
                        return;
                    }
                    break;

                case AppBackdropMaterial.AcrylicThin:
                    if (DesktopAcrylicController.IsSupported())
                    {
                        window.SystemBackdrop = new PersistentAcrylicBackdrop(
                            DesktopAcrylicKind.Thin,
                            keepActiveWhenUnfocused);
                        return;
                    }
                    break;
            }

            if (MicaController.IsSupported())
            {
                window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
                return;
            }

            if (DesktopAcrylicController.IsSupported())
            {
                window.SystemBackdrop = new DesktopAcrylicBackdrop();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("BackdropManager", $"Failed to apply backdrop '{material}'.", ex);
            try
            {
                if (MicaController.IsSupported())
                {
                    window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
                }
                else if (DesktopAcrylicController.IsSupported())
                {
                    window.SystemBackdrop = new DesktopAcrylicBackdrop();
                }
            }
            catch (Exception fallbackEx)
            {
                AppLogger.Warn("BackdropManager", "Failed to apply fallback system backdrop.", fallbackEx);
            }
        }
    }

    /// <summary>
    /// Custom SystemBackdrop wrapping DesktopAcrylicController so pinned floating windows
    /// keep crisp translucent frosted glass even when another window (e.g. PowerPoint) takes focus.
    /// Automatically respects OS transparency setting and High Contrast mode.
    /// </summary>
    private sealed class PersistentAcrylicBackdrop : SystemBackdrop
    {
        private readonly DesktopAcrylicKind _kind;
        private readonly bool _keepActiveWhenUnfocused;
        private DesktopAcrylicController? _controller;

        public PersistentAcrylicBackdrop(DesktopAcrylicKind kind, bool keepActiveWhenUnfocused)
        {
            _kind = kind;
            _keepActiveWhenUnfocused = keepActiveWhenUnfocused;
        }

        protected override void OnTargetConnected(
            ICompositionSupportsSystemBackdrop connectedTarget,
            XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);

            if (!DesktopAcrylicController.IsSupported())
            {
                return;
            }

            _controller?.Dispose();
            _controller = new DesktopAcrylicController
            {
                Kind = _kind
            };

            SystemBackdropConfiguration config = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
            if (_keepActiveWhenUnfocused)
            {
                config.IsInputActive = true;
            }

            ApplyTunedPalette(_controller, _kind, ResolveIsDark(config, xamlRoot));
            _controller.SetSystemBackdropConfiguration(config);
            _controller.AddSystemBackdropTarget(connectedTarget);
        }

        protected override void OnDefaultSystemBackdropConfigurationChanged(
            ICompositionSupportsSystemBackdrop target,
            XamlRoot xamlRoot)
        {
            if (target is null)
            {
                return;
            }

            base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);

            if (_controller is null)
            {
                return;
            }

            SystemBackdropConfiguration config = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
            if (_keepActiveWhenUnfocused)
            {
                config.IsInputActive = true;
            }

            ApplyTunedPalette(_controller, _kind, ResolveIsDark(config, xamlRoot));
            _controller.SetSystemBackdropConfiguration(config);
        }

        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            if (_controller is not null)
            {
                try
                {
                    _controller.RemoveSystemBackdropTarget(disconnectedTarget);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("BackdropManager", "Failed removing backdrop target during cleanup.", ex);
                }

                _controller.Dispose();
                _controller = null;
            }

            base.OnTargetDisconnected(disconnectedTarget);
        }

        private static bool ResolveIsDark(SystemBackdropConfiguration config, XamlRoot xamlRoot)
        {
            if (config.Theme == SystemBackdropTheme.Dark)
            {
                return true;
            }

            if (config.Theme == SystemBackdropTheme.Light)
            {
                return false;
            }

            return xamlRoot.Content is FrameworkElement fe && fe.ActualTheme == ElementTheme.Dark;
        }

        private static void ApplyTunedPalette(
            DesktopAcrylicController controller,
            DesktopAcrylicKind kind,
            bool isDark)
        {
            if (kind == DesktopAcrylicKind.Thin)
            {
                if (isDark)
                {
                    controller.TintColor = Color.FromArgb(255, 22, 24, 28);
                    controller.TintOpacity = 0.22f;
                    controller.LuminosityOpacity = 0.52f;
                    controller.FallbackColor = Color.FromArgb(255, 32, 32, 32);
                }
                else
                {
                    controller.TintColor = Color.FromArgb(255, 250, 252, 255);
                    controller.TintOpacity = 0.12f;
                    controller.LuminosityOpacity = 0.56f;
                    controller.FallbackColor = Color.FromArgb(255, 243, 243, 243);
                }

                return;
            }

            if (isDark)
            {
                controller.TintColor = Color.FromArgb(255, 28, 30, 35);
                controller.TintOpacity = 0.36f;
                controller.LuminosityOpacity = 0.74f;
                controller.FallbackColor = Color.FromArgb(255, 32, 32, 32);
            }
            else
            {
                controller.TintColor = Color.FromArgb(255, 248, 250, 252);
                controller.TintOpacity = 0.22f;
                controller.LuminosityOpacity = 0.80f;
                controller.FallbackColor = Color.FromArgb(255, 243, 243, 243);
            }
        }
    }
}
