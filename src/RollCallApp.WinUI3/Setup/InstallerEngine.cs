using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using RollCallApp.WinUI3.Helpers;
using RollCallCore;

namespace RollCallApp.WinUI3.Setup;

internal sealed record RosterPreviewResult(
    bool Success,
    string StatusText,
    byte[]? RawBytes,
    RosterEntry[] Entries,
    string SourceKind);

internal sealed record InstallOptions(
    string PayloadDirectory,
    string TargetDirectory,
    bool CreateDesktopShortcut,
    bool CreateStartMenuShortcut,
    byte[]? CustomRosterBytes,
    bool SkipSystemIntegration = false);

internal sealed record InstallResult(
    bool Success,
    string? ErrorMessage,
    string InstalledExePath,
    string InstalledRosterPath,
    bool BackedUpOldRoster);

/// <summary>
/// Hardened deployment, roster import, shortcut creation, Add/Remove Programs registration,
/// and manifest-scoped uninstall engine for the custom WinUI 3 installer.
/// </summary>
internal static class InstallerEngine
internal static partial class InstallerEngine
{
    public const string AppDisplayName = "随机点名助手 (WinUI 3)";
    public const string AppShortName = "随机点名助手";
    public const string AppPublisher = "陈消元";
    public static string AppVersion { get; } = ResolveAppVersion();
    public const string AppExeName = "随机点名助手.exe";
    public const string RosterFileName = "随机点名助手.txt";
    public const string RosterBackupFileName = "随机点名助手.txt.bak";
    public const string WeightStateFileName = "随机点名助手.weights.json";
    public const string SettingsFileName = "settings.json";
    public const string FontMetricsFileName = "font-metrics.dat";
    public const string InstallManifestFileName = ".rollcall-installed-manifest.txt";
    public const string InstallManifestHeader = "ROLLCALL_WINUI3_INSTALL_MANIFEST_V1";
    public const string UninstallRegistryKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RollCallWinUI3";


    private static string ResolveAppVersion()
    {
        Assembly assembly = typeof(InstallerEngine).Assembly;
        string? infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        return UpdateVersionHelper.ResolveDisplayVersion(infoVersion, assembly.GetName().Version, fallback: "3.6.1");
    }

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppShortName);

    public static string UserDefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppShortName);

    public static string PreferredDefaultInstallDirectory =>
        IsRunningAsAdministrator() ? DefaultInstallDirectory : UserDefaultInstallDirectory;

    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRestartElevated(string arguments)
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return false;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("InstallerEngine.Elevate", "Failed to restart installer with elevation.", ex);
            return false;
        }
    }

    public static bool CanWriteToDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        return HasWriteAccessToDirectory(directory);
    }

    public static bool ValidateInstallDirectory(string? rawPath, out string normalizedPath, out string? error)
    {
        normalizedPath = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "安装路径不能为空";
            return false;
        }

        string trimmed = rawPath.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(trimmed))
        {
            error = "请使用本地绝对路径";
            return false;
        }

        try
        {
            normalizedPath = Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            error = "安装路径格式无效";
            return false;
        }

        if (IsForbiddenDirectory(normalizedPath))
        {
            error = "不能直接安装到系统目录或根目录，请指定子文件夹";
            return false;
        }

        if (HasReparsePointInPath(normalizedPath))
        {
            error = "安装路径不能包含符号链接或联接点";
            return false;
        }

        return true;
    }

    public static bool ValidateUninstallDirectory(
        string? rawDir,
        bool skipSystemIntegration,
        out string normalizedDir,
        out string? error)
    {
        normalizedDir = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(rawDir))
        {
            error = "无效的卸载目录";
            return false;
        }

        try
        {
            normalizedDir = Path.GetFullPath(rawDir.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            error = "卸载目录格式无效";
            return false;
        }

        if (IsForbiddenDirectory(normalizedDir) || HasReparsePointInPath(normalizedDir))
        {
            error = "安全保护：拒绝清空受保护目录或符号链接路径";
            return false;
        }

        string manifestPath = Path.Combine(normalizedDir, InstallManifestFileName);
        string exePath = Path.Combine(normalizedDir, AppExeName);
        if (!File.Exists(manifestPath) || !File.Exists(exePath))
        {
            error = "当前目录不是已安装的应用目录（缺少安装清单），已拒绝卸载以防误删";
            return false;
        }

        string? firstLine = null;
        try
        {
            firstLine = File.ReadLines(manifestPath, Encoding.UTF8).FirstOrDefault();
        }
        catch
        {
        }

        if (!string.Equals(firstLine, InstallManifestHeader, StringComparison.Ordinal))
        {
            error = "安装清单校验失败，已拒绝卸载";
            return false;
        }

        if (!skipSystemIntegration)
        {
            string? registered = ReadRegisteredInstallLocation();
            if (!string.IsNullOrWhiteSpace(registered))
            {
                string normReg;
                try
                {
                    normReg = Path.GetFullPath(registered.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
                catch
                {
                    error = "注册表中的安装位置格式异常，已拒绝卸载";
                    return false;
                }

                if (!string.Equals(normReg, normalizedDir, StringComparison.OrdinalIgnoreCase))
                {
                    error = "卸载目录与系统注册位置不一致，已拒绝操作";
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsForbiddenDirectory(string normalizedPath)
    {
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            return true;
        }

        string root = (Path.GetPathRoot(normalizedPath) ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(normalizedPath, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        Environment.SpecialFolder[] protectedFolders =
        [
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.CommonDesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData
        ];

        foreach (Environment.SpecialFolder sf in protectedFolders)
        {
            string folder = Environment.GetFolderPath(sf);
            if (string.IsNullOrWhiteSpace(folder))
            {
                continue;
            }

            string normFolder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(normalizedPath, normFolder, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Never allow installing/uninstalling inside Windows directory tree
            if (sf == Environment.SpecialFolder.Windows &&
                normalizedPath.StartsWith(normFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(normalizedPath, tempRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (!string.IsNullOrWhiteSpace(downloads) &&
            string.Equals(normalizedPath, downloads.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool HasReparsePointInPath(string path)
    {
        try
        {
            string? current = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string root = (Path.GetPathRoot(current) ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            while (!string.IsNullOrEmpty(current) && !string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    FileAttributes attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }
                }

                current = Path.GetDirectoryName(current);
            }
        }
        catch
        {
            // Fail closed on unexpected attribute/path inspection errors
            return true;
        }

        return false;
    }

    private static bool HasWriteAccessToDirectory(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, ".rollcall-write-probe-" + Guid.NewGuid().ToString("N"));
            using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }

            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
