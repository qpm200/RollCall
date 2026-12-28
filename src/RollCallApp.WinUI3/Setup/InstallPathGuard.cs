#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace RollCallApp.WinUI3.Setup;

/// <summary>
/// Pure path safety, forbidden-directory guardrails, reparse-point checks, and uninstall manifest validation.
/// Kept compatible with net6.0 linked compilation in RollCallCore.Tests.
/// </summary>
internal static class InstallPathGuard
{
    public static bool CanWriteToDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        return HasWriteAccessToDirectory(directory);
    }

    public static bool HasWriteAccessToDirectory(string dir, Action<string, string, Exception?>? log = null)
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
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
        catch (Exception ex)
        {
            log?.Invoke("InstallPathGuard.WriteProbe", $"Unexpected error probing directory '{dir}'.", ex);
            return false;
        }
    }

    public static bool ValidateInstallDirectory(
        string? rawPath,
        out string normalizedPath,
        out string? error,
        Action<string, string, Exception?>? log = null)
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
        catch (Exception ex)
        {
            log?.Invoke("InstallPathGuard.ValidateInstall", $"Invalid install path '{rawPath}'.", ex);
            error = "安装路径格式无效";
            return false;
        }

        if (IsForbiddenDirectory(normalizedPath))
        {
            error = "不能直接安装到系统目录或根目录，请指定子文件夹";
            return false;
        }

        if (HasReparsePointInPath(normalizedPath, log))
        {
            error = "安装路径不能包含符号链接或联接点";
            return false;
        }

        return true;
    }

    public static bool ValidateUninstallDirectory(
        string? rawDir,
        bool skipSystemIntegration,
        Func<string?>? readRegisteredInstallLocation,
        out string normalizedDir,
        out string? error,
        Action<string, string, Exception?>? log = null)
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
        catch (Exception ex)
        {
            log?.Invoke("InstallPathGuard.ValidateUninstall", $"Invalid uninstall directory '{rawDir}'.", ex);
            error = "卸载目录格式无效";
            return false;
        }

        if (IsForbiddenDirectory(normalizedDir) || HasReparsePointInPath(normalizedDir, log))
        {
            error = "安全保护：拒绝清空受保护目录或符号链接路径";
            return false;
        }

        string manifestPath = Path.Combine(normalizedDir, InstallConstants.InstallManifestFileName);
        string exePath = Path.Combine(normalizedDir, InstallConstants.AppExeName);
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
        catch (Exception ex)
        {
            log?.Invoke("InstallPathGuard.Manifest", $"Failed to read install manifest header from '{manifestPath}'.", ex);
        }

        if (!string.Equals(firstLine, InstallConstants.InstallManifestHeader, StringComparison.Ordinal))
        {
            error = "安装清单校验失败，已拒绝卸载";
            return false;
        }

        if (!skipSystemIntegration && readRegisteredInstallLocation is not null)
        {
            string? registered = readRegisteredInstallLocation();
            if (!string.IsNullOrWhiteSpace(registered))
            {
                string normReg;
                try
                {
                    normReg = Path.GetFullPath(registered.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
                catch (Exception ex)
                {
                    log?.Invoke("InstallPathGuard.RegisteredPath", $"Malformed registered install path '{registered}'.", ex);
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

    public static bool IsForbiddenDirectory(string normalizedPath)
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

        Environment.SpecialFolder[] protectedFolders = new[]
        {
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
        };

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

    public static bool HasReparsePointInPath(string path, Action<string, string, Exception?>? log = null)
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
        catch (Exception ex)
        {
            // Fail closed on unexpected attribute/path inspection errors
            log?.Invoke("InstallPathGuard.ReparseCheck", $"Failed to inspect attributes along '{path}'; failing closed.", ex);
            return true;
        }

        return false;
    }
}
