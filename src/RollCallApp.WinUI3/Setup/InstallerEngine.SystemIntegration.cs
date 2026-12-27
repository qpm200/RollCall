using System.Diagnostics;
using System.Reflection;
using System.Text;
using Microsoft.Win32;
using RollCallApp.WinUI3.Helpers;

namespace RollCallApp.WinUI3.Setup;

internal static partial class InstallerEngine
{
    private static void TryGrantUsersModifyOnFile(string filePath)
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
        catch
        {
        }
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
            if (shell is null) return;

            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                [shortcutPath]);
            if (shortcut is null) return;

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
            AppLogger.Warn("InstallerEngine.Shortcut", $"Failed to create shortcut '{shortcutPath}'.", ex);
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

    private static string? ReadRegisteredInstallLocation()
    {
        try
        {
            using RegistryKey? userKey = Registry.CurrentUser.OpenSubKey(UninstallRegistryKeyPath);
            if (userKey?.GetValue("InstallLocation") is string userLoc && !string.IsNullOrWhiteSpace(userLoc))
            {
                return userLoc;
            }
        }
        catch
        {
        }

        try
        {
            using RegistryKey? machineKey = Registry.LocalMachine.OpenSubKey(UninstallRegistryKeyPath);
            return machineKey?.GetValue("InstallLocation") as string;
        }
        catch
        {
            return null;
        }
    }

    private static void RegisterUninstallEntry(
        string targetDir,
        string targetExe,
        string iconPath,
        long sizeBytes,
        bool isAdmin)
    {
        RegistryKey rootHive = isAdmin ? Registry.LocalMachine : Registry.CurrentUser;
        using RegistryKey? key = rootHive.CreateSubKey(UninstallRegistryKeyPath);
        if (key is null)
        {
            return;
        }

        key.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
        key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
        key.SetValue("Publisher", AppPublisher, RegistryValueKind.String);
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
            using RegistryKey? key = hive.OpenSubKey(UninstallRegistryKeyPath);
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

            hive.DeleteSubKeyTree(UninstallRegistryKeyPath, throwOnMissingSubKey: false);
        }
        catch
        {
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
            string lnk = Path.Combine(dir, $"{AppShortName}.lnk");
            try { if (File.Exists(lnk)) File.Delete(lnk); } catch { }
        }

        string[] programDirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        ];

        foreach (string dir in programDirs.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            string groupDir = Path.Combine(dir, AppShortName);
            try { if (Directory.Exists(groupDir)) Directory.Delete(groupDir, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Injection-free, Unicode-safe post-exit cleanup using full-path PowerShell.
    /// Waits for the uninstaller process PID to exit (no hardcoded sleep race), retries locked deletions,
    /// and removes the install manifest ONLY after all listed files have actually been deleted.
    /// </summary>
    private static bool SchedulePostExitPowerShellCleanup(string installDir, string manifestPath, bool keepRoster)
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
            psi.Environment["ROLLCALL_ROSTER_FILE"] = RosterFileName;
            psi.Environment["ROLLCALL_ROSTER_BAK"] = RosterBackupFileName;
            psi.Environment["ROLLCALL_WEIGHT_FILE"] = WeightStateFileName;
            psi.Environment["ROLLCALL_SETTINGS_FILE"] = SettingsFileName;
            psi.Environment["ROLLCALL_FONT_METRICS_FILE"] = FontMetricsFileName;

            using Process? proc = Process.Start(psi);
            return proc is not null;
        }
        catch
        {
            return false;
        }
    }
}
