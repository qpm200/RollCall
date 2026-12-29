using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using RollCallApp.WinUI3.Styling;

namespace RollCallApp.WinUI3.Helpers;

internal sealed class AppSettings
{
    public const string DefaultWindowTitle = "随机点名助手";

    public int Version { get; set; } = 1;
    public string Theme { get; set; } = "Default";
    public string BackdropMaterial { get; set; } = "Mica";
    public string UiStyle { get; set; } = "WinUI";
    public string MonetSeed { get; set; } = "System";
    public bool LiquidGlassDesktopRefraction { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = true;
    public bool EdgeAutoHideEnabled { get; set; } = true;
    public bool AnimationsEnabled { get; set; } = true;
    public string CustomTitle { get; set; } = DefaultWindowTitle;
    public int? WindowLeftPx { get; set; }
    public int? WindowTopPx { get; set; }
    public string IgnoredUpdateVersion { get; set; } = string.Empty;
    public DateTime? LastUpdateCheckUtc { get; set; }

    public AppBackdropMaterial ResolveBackdropMaterial() => BackdropManager.Parse(BackdropMaterial);

    public void SetBackdropMaterial(AppBackdropMaterial material) =>
        BackdropMaterial = BackdropManager.ToSettingValue(material);

    public AppUiStyle ResolveUiStyle() => UiStyleHelper.ParseStyle(UiStyle);

    public void SetUiStyle(AppUiStyle style) =>
        UiStyle = UiStyleHelper.ToSettingValue(style);

    public MonetSeedPreset ResolveMonetSeed() => UiStyleHelper.ParseMonetSeed(MonetSeed);

    public void SetMonetSeed(MonetSeedPreset preset) =>
        MonetSeed = UiStyleHelper.ToSettingValue(preset);

    public ElementTheme ResolveElementTheme()
    {
        return Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    public void SetElementTheme(ElementTheme theme)
    {
        Theme = theme switch
        {
            ElementTheme.Light => "Light",
            ElementTheme.Dark => "Dark",
            _ => "Default"
        };
    }

    public string ResolveWindowTitle()
    {
        return string.IsNullOrWhiteSpace(CustomTitle) ? DefaultWindowTitle : CustomTitle.Trim();
    }
}

/// <summary>
/// Portable-first JSON settings store (app directory with %LocalAppData%\RollCall\settings.json fallback).
/// Persists theme, always-on-top, edge auto-hide, animation toggle, custom title, and expanded window position.
/// Intentionally does NOT persist session-only DrawAndExcludeMode or temporary exclusion state.
/// </summary>
internal static class AppSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static (AppSettings Settings, string ActivePath) Load()
    {
        string path = RosterPathResolver.ResolveInitialSettingsPath();
        if (!File.Exists(path))
        {
            return (new AppSettings(), path);
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return (new AppSettings(), path);
            }

            AppSettings? parsed = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
            if (parsed is null)
            {
                return (new AppSettings(), path);
            }

            if (string.IsNullOrWhiteSpace(parsed.CustomTitle))
            {
                parsed.CustomTitle = AppSettings.DefaultWindowTitle;
            }

            return (parsed, path);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AppSettingsStore.Load", $"Failed to load settings from '{path}'.", ex);
            return (new AppSettings(), path);
        }
    }

    public static string Save(AppSettings settings, string preferredPath)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string json = JsonSerializer.Serialize(settings, SerializerOptions);
        if (TryWriteAtomic(preferredPath, json))
        {
            return preferredPath;
        }

        string fallback = RosterPathResolver.GetLocalAppDataSettingsPath();
        if (!string.Equals(preferredPath, fallback, StringComparison.OrdinalIgnoreCase) &&
            TryWriteAtomic(fallback, json))
        {
            return fallback;
        }

        return preferredPath;
    }

    private static bool TryWriteAtomic(string targetPath, string content)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return false;
        }

        string? tmpPath = null;
        try
        {
            string fullPath = Path.GetFullPath(targetPath);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            tmpPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmpPath, content, new UTF8Encoding(false));
            File.Move(tmpPath, fullPath, overwrite: true);
            tmpPath = null;
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AppSettingsStore.Save", $"Failed to write settings to '{targetPath}'.", ex);
            return false;
        }
        finally
        {
            if (tmpPath is not null)
            {
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("AppSettingsStore", $"Failed to clean up temp settings file '{tmpPath}'.", ex);
                }
            }
        }
    }
}
