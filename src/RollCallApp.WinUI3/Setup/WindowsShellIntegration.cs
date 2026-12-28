using System.Diagnostics;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using RollCallApp.WinUI3.Helpers;

namespace RollCallApp.WinUI3.Setup;

/// <summary>
/// Windows OS implementation of <see cref="IInstallerSystemIntegration"/> handling UAC elevation,
/// admin-only rollback ACLs, desktop/Start Menu shortcuts, ARP registry entries, and post-exit PowerShell cleanup.
/// </summary>
internal sealed class WindowsShellIntegration : IInstallerSystemIntegration
{
    public static WindowsShellIntegration Instance { get; } = new();

    private WindowsShellIntegration()
    {
    }

    public bool IsRunningAsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowsShell.AdminCheck", "Failed to inspect WindowsIdentity role.", ex);
            return false;
        }
    }

    public bool TryRestartElevated(string arguments)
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
            AppLogger.Warn("WindowsShell.Elevate", "Failed to restart installer with elevation.", ex);
            return false;
        }
    }

    public string? ReadRegisteredInstallLocation()
    {
        try
        {
            using RegistryKey? userKey = Registry.CurrentUser.OpenSubKey(InstallConstants.UninstallRegistryKeyPath);
            if (userKey?.GetValue("InstallLocation") is string userLoc && !string.IsNullOrWhiteSpace(userLoc))
            {
                return userLoc;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowsShell.RegistryRead", "Failed to read HKCU uninstall key.", ex);
        }

        try
        {
            using RegistryKey? machineKey = Registry.LocalMachine.OpenSubKey(InstallConstants.UninstallRegistryKeyPath);
            return machineKey?.GetValue("InstallLocation") as string;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowsShell.RegistryRead", "Failed to read HKLM uninstall key.", ex);
            return null;
        }
    }

    public void TryGrantUsersModifyOnFile(string filePath)
    {
        try
        {
            string icaclsPath = Path.Combine(Environment.SystemDirectory, "icacls.exe");
            if (!File.Exists(icaclsPath))
            {
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = icaclsPath,
                CreateNoWindow = true,
                UseShellExecute = false
            };
            psi.ArgumentList.Add(filePath);
            psi.ArgumentList.Add("/grant");
            psi.ArgumentList.Add("*S-1-5-32-545:(M)");
            psi.ArgumentList.Add("/Q");

            using Process? proc = Process.Start(psi);
            proc?.WaitForExit(3000);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowsShell.Icacls", $"Failed to grant Users Modify permission on '{filePath}'.", ex);
        }
    }

    public string CreateRollbackBackupDirectory(bool isAdmin)
    {
        if (!isAdmin)
        {
            return Path.Combine(Path.GetTempPath(), $"rollcall-rollback-{Guid.NewGuid():N}");
        }

        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "RollCallSetup");
        if (InstallPathGuard.HasReparsePointInPath(baseDir, AppLogger.Warn))
        {
            throw new IOException("安装备份根目录包含符号链接，已中止操作");
        }

        DirectorySecurity security = BuildAdminOnlyDirectorySecurity();
        if (Directory.Exists(baseDir))
        {
            FileSystemAclExtensions.SetAccessControl(new DirectoryInfo(baseDir), security);
        }
        else
        {
            FileSystemAclExtensions.CreateDirectory(security, baseDir);
        }

        return Path.Combine(baseDir, "rollback-" + Guid.NewGuid().ToString("N"));
    }

    public void EnsureRollbackDirectoryExists(string rollbackBackupDir, bool isAdmin)
    {
        if (isAdmin)
        {
            FileSystemAclExtensions.CreateDirectory(BuildAdminOnlyDirectorySecurity(), rollbackBackupDir);
        }
        else
        {
            Directory.CreateDirectory(rollbackBackupDir);
        }
    }

    public void TryStopRunningAppInDirectory(string targetDir, bool excludeCurrentProcess = false)
    {
        int currentPid = Environment.ProcessId;
        string normDir = targetDir.TrimEnd('\\') + "\\";

        foreach (Process proc in Process.GetProcessesByName(InstallConstants.AppShortName))
        {
            try
            {
                if (excludeCurrentProcess && proc.Id == currentPid)
                {
                    continue;
                }

                string? path = proc.MainModule?.FileName;
                if (!string.IsNullOrEmpty(path) &&
                    path.StartsWith(normDir, StringComparison.OrdinalIgnoreCase))
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("WindowsShell.StopApp", $"Unable to stop running process PID {proc.Id}.", ex);
            }
            finally
            {
                proc.Dispose();
            }
        }
    }

    public void ApplyInstallIntegration(
        InstallOptions options,
        string targetDir,
        string targetExe,
        string targetRoster,
        string appVersion,
        long sizeBytes,
        bool isAdmin)
    {
        string iconPath = Path.Combine(targetDir, "Assets", "app.ico");
        if (!File.Exists(iconPath))
        {
            iconPath = targetExe;
        }

        if (options.CreateDesktopShortcut)
        {
            string desktopDir = isAdmin
                ? Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrWhiteSpace(desktopDir) || !Directory.Exists(desktopDir))
            {
                desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            }

            CreateShortcut(
                Path.Combine(desktopDir, $"{InstallConstants.AppShortName}.lnk"),
                targetExe,
                targetDir,
                iconPath,
                InstallConstants.AppDisplayName);
        }

        if (options.CreateStartMenuShortcut)
        {
            string programsDir = isAdmin
                ? Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
                : Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            if (string.IsNullOrWhiteSpace(programsDir) || !Directory.Exists(programsDir))
            {
                programsDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            }

            string appGroupDir = Path.Combine(programsDir, InstallConstants.AppShortName);
            Directory.CreateDirectory(appGroupDir);
            CreateShortcut(
                Path.Combine(appGroupDir, $"{InstallConstants.AppShortName}.lnk"),
                targetExe,
                targetDir,
                iconPath,
                InstallConstants.AppDisplayName);
            CreateShortcut(
                Path.Combine(appGroupDir, "编辑学生名单.lnk"),
                targetRoster,
                targetDir,
                string.Empty,
                "编辑随机点名助手学生名单");
        }

        RegisterUninstallEntry(targetDir, targetExe, iconPath, appVersion, sizeBytes, isAdmin);
    }

    public void RemoveSystemRegistrationAndShortcuts(string fullDir)
    {
        RemoveShortcuts();
        TryDeleteUninstallRegistryIfMatches(fullDir);
    }

    public void CleanupLocalAppDataUserFiles()
    {
        try
        {
            string localDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RollCall");
            if (!Directory.Exists(localDir) || InstallPathGuard.HasReparsePointInPath(localDir, AppLogger.Warn))
            {
                return;
            }

            string[] userFiles =
            [
                InstallConstants.RosterFileName,
                InstallConstants.RosterBackupFileName,
                InstallConstants.WeightStateFileName,
                InstallConstants.SettingsFileName,
                InstallConstants.FontMetricsFileName
            ];

            foreach (string fileName in userFiles)
            {
                string path = Path.Combine(localDir, fileName);
                if (File.Exists(path) && !InstallPathGuard.HasReparsePointInPath(path, AppLogger.Warn))
                {
                    try
                    {
                        File.SetAttributes(path, FileAttributes.Normal);
                        File.Delete(path);
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn("WindowsShell.AppDataCleanup", $"Failed to delete '{path}'.", ex);
                    }
                }
            }

            if (!Directory.EnumerateFileSystemEntries(localDir).Any())
            {
                Directory.Delete(localDir, false);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowsShell.AppDataCleanup", "Failed to clean up %LocalAppData%\\RollCall.", ex);
        }
    }

    public bool SchedulePostExitPowerShellCleanup(string installDir, string manifestPath, bool keepRoster)
    {
        try
        {
            string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(psExe))
            {
                return false;
            }

            const string script =
                "$waitPid = 0; [int]::TryParse($env:ROLLCALL_WAIT_PID, [ref]$waitPid) | Out-Null; " +
                "if ($waitPid -gt 0) { " +
                "  $deadline = [DateTime]::UtcNow.AddMinutes(10); " +
                "  while ([DateTime]::UtcNow -lt $deadline -and (Get-Process -Id $waitPid -ErrorAction SilentlyContinue)) { " +
                "    Start-Sleep -Milliseconds 300 " +
                "  } " +
                "}; " +
                "$root = $env:ROLLCALL_CLEANUP_DIR; " +
                "$mf = $env:ROLLCALL_CLEANUP_MANIFEST; " +
                "$keep = ($env:ROLLCALL_KEEP_ROSTER -eq '1'); " +
                "if (-not (Test-Path -LiteralPath $mf -PathType Leaf)) { exit 0 }; " +
                "if (([System.IO.File]::GetAttributes($root) -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) { exit 0 }; " +
                "$lines = Get-Content -LiteralPath $mf -Encoding UTF8 | Select-Object -Skip 1; " +
                "$allRemoved = $false; " +
                "for ($attempt = 0; $attempt -lt 12; $attempt++) { " +
                "  $anyRemaining = $false; " +
                "  foreach ($rel in $lines) { " +
                "    if ([string]::IsNullOrWhiteSpace($rel)) { continue }; " +
                "    $p = [System.IO.Path]::GetFullPath((Join-Path $root $rel)); " +
                "    if ($p.StartsWith($root + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $p -PathType Leaf)) { " +
                "      if (([System.IO.File]::GetAttributes($p) -band [System.IO.FileAttributes]::ReparsePoint) -eq 0) { " +
                "        Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue; " +
                "        if (Test-Path -LiteralPath $p -PathType Leaf) { $anyRemaining = $true } " +
                "      } " +
                "    } " +
                "  }; " +
                "  if (-not $keep) { " +
                "    foreach ($extra in @($env:ROLLCALL_ROSTER_FILE, $env:ROLLCALL_ROSTER_BAK, $env:ROLLCALL_WEIGHT_FILE, $env:ROLLCALL_SETTINGS_FILE, $env:ROLLCALL_FONT_METRICS_FILE)) { " +
                "      if ([string]::IsNullOrWhiteSpace($extra)) { continue }; " +
                "      $ep = Join-Path $root $extra; " +
                "      if (Test-Path -LiteralPath $ep -PathType Leaf) { " +
                "        Remove-Item -LiteralPath $ep -Force -ErrorAction SilentlyContinue; " +
                "        if (Test-Path -LiteralPath $ep -PathType Leaf) { $anyRemaining = $true } " +
                "      } " +
                "    } " +
                "  }; " +
                "  if (-not $anyRemaining) { $allRemoved = $true; break }; " +
                "  Start-Sleep -Milliseconds 300 " +
                "}; " +
                "if ($allRemoved) { Remove-Item -LiteralPath $mf -Force -ErrorAction SilentlyContinue }; " +
                "if (Test-Path -LiteralPath $root -PathType Container) { " +
                "  Get-ChildItem -LiteralPath $root -Directory -Recurse -ErrorAction SilentlyContinue | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object { " +
                "    if ((($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -eq 0) -and -not (Get-ChildItem -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue)) { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue } " +
                "  }; " +
                "  if (-not $keep -and -not (Get-ChildItem -LiteralPath $root -Force -ErrorAction SilentlyContinue)) { Remove-Item -LiteralPath $root -Force -ErrorAction SilentlyContinue } " +
                "}";

            var psi = new ProcessStartInfo
            {
                FileName = psExe,
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-WindowStyle");
            psi.ArgumentList.Add("Hidden");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(script);
            psi.Environment["ROLLCALL_WAIT_PID"] = Environment.ProcessId.ToString();
            psi.Environment["ROLLCALL_CLEANUP_DIR"] = installDir;
            psi.Environment["ROLLCALL_CLEANUP_MANIFEST"] = manifestPath;
            psi.Environment["ROLLCALL_KEEP_ROSTER"] = keepRoster ? "1" : "0";
            psi.Environment["ROLLCALL_ROSTER_FILE"] = InstallConstants.RosterFileName;
            psi.Environment["ROLLCALL_ROSTER_BAK"] = InstallConstants.RosterBackupFileName;
            psi.Environment["ROLLCALL_WEIGHT_FILE"] = InstallConstants.WeightStateFileName;
            psi.Environment["ROLLCALL_SETTINGS_FILE"] = InstallConstants.SettingsFileName;
            psi.Environment["ROLLCALL_FONT_METRICS_FILE"] = InstallConstants.FontMetricsFileName;

            using Process? proc = Process.Start(psi);
            return proc is not null;
        }
        catch (Exception ex)
        {
            AppLogger.Error("WindowsShell.PostExitCleanup", "Failed to launch post-exit PowerShell cleanup.", ex);
            return false;
        }
    }

    private static DirectorySecurity BuildAdminOnlyDirectorySecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        security.AddAccessRule(new FileSystemAccessRule(
            admins,
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            system,
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        return security;
    }

    private static void CreateShortcut(
        string shortcutPath,
        string targetPath,
        string workingDirectory,
        string iconPath,
        string description)
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
        {
            return;
        }

        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return;
            }

            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                [shortcutPath]);
            if (shortcut is null)
            {
                return;
            }

            Type scType = shortcut.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, [targetPath]);
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, [workingDirectory]);
            scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, [description]);
            if (!string.IsNullOrWhiteSpace(iconPath))
            {
                scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, [iconPath]);
            }

            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowsShell.Shortcut", $"Failed to create shortcut '{shortcutPath}'.", ex);
        }
        finally
        {
            if (shortcut is not null && System.Runtime.InteropServices.Marshal.IsComObject(shortcut))
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
            }

            if (shell is not null && System.Runtime.InteropServices.Marshal.IsComObject(shell))
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }
    }

    private static void RegisterUninstallEntry(
        string targetDir,
        string targetExe,
        string iconPath,
        string appVersion,
        long sizeBytes,
        bool isAdmin)
    {
        RegistryKey rootHive = isAdmin ? Registry.LocalMachine : Registry.CurrentUser;
        using RegistryKey? key = rootHive.CreateSubKey(InstallConstants.UninstallRegistryKeyPath);
        if (key is null)
        {
            return;
        }

        key.SetValue("DisplayName", InstallConstants.AppDisplayName, RegistryValueKind.String);
        key.SetValue("DisplayVersion", appVersion, RegistryValueKind.String);
        key.SetValue("Publisher", InstallConstants.AppPublisher, RegistryValueKind.String);
        key.SetValue("DisplayIcon", iconPath, RegistryValueKind.String);
        key.SetValue("InstallLocation", targetDir, RegistryValueKind.String);
        key.SetValue("UninstallString", $"\"{targetExe}\" --uninstall", RegistryValueKind.String);
        key.SetValue("QuietUninstallString", $"\"{targetExe}\" --uninstall --quiet", RegistryValueKind.String);
        key.SetValue("EstimatedSize", (int)Math.Max(1, sizeBytes / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private static void TryDeleteUninstallRegistryIfMatches(string installDir)
    {
        TryDeleteHiveUninstallEntry(Registry.CurrentUser, installDir);
        TryDeleteHiveUninstallEntry(Registry.LocalMachine, installDir);
    }

    private static void TryDeleteHiveUninstallEntry(RegistryKey hive, string installDir)
    {
        try
        {
            using RegistryKey? key = hive.OpenSubKey(InstallConstants.UninstallRegistryKeyPath);
            if (key is null)
            {
                return;
            }

            if (key.GetValue("InstallLocation") is string registered && !string.IsNullOrWhiteSpace(registered))
            {
                string normReg = Path.GetFullPath(registered.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(normReg, installDir, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            hive.DeleteSubKeyTree(InstallConstants.UninstallRegistryKeyPath, throwOnMissingSubKey: false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WindowsShell.UninstallRegistry", "Failed to remove uninstall registry entry.", ex);
        }
    }

    private static void RemoveShortcuts()
    {
        string[] desktopDirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        ];

        foreach (string dir in desktopDirs.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            string lnk = Path.Combine(dir, $"{InstallConstants.AppShortName}.lnk");
            try
            {
                if (File.Exists(lnk))
                {
                    File.Delete(lnk);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("WindowsShell.Shortcut", $"Failed to delete shortcut '{lnk}'.", ex);
            }
        }

        string[] programDirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        ];

        foreach (string dir in programDirs.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            string groupDir = Path.Combine(dir, InstallConstants.AppShortName);
            try
            {
                if (Directory.Exists(groupDir))
                {
                    Directory.Delete(groupDir, recursive: true);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("WindowsShell.Shortcut", $"Failed to delete Start Menu group '{groupDir}'.", ex);
            }
        }
    }
}
