using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using RollCallApp.WinUI3.Helpers;
using RollCallCore;

namespace RollCallApp.WinUI3.Setup;

internal static partial class InstallerEngine
{
    private const long DiskSpaceSafetyMarginBytes = 32L * 1024 * 1024;

    public static async Task<InstallResult> InstallAsync(
        InstallOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        return await Task.Run(() => InstallCore(options, progress, ct), ct);
    }

    private static InstallResult InstallCore(
        InstallOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!ValidateInstallDirectory(options.TargetDirectory, out string targetDir, out string? pathErr))
        {
            return new InstallResult(false, pathErr ?? "无效的安装目录", string.Empty, string.Empty, false);
        }

        string payloadDir = Path.GetFullPath(options.PayloadDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string targetExe = Path.Combine(targetDir, AppExeName);
        string targetRoster = Path.Combine(targetDir, RosterFileName);
        string targetRosterBak = Path.Combine(targetDir, RosterBackupFileName);
        string manifestPath = Path.Combine(targetDir, InstallManifestFileName);
        var createdNewFiles = new List<string>();
        var overwrittenBackups = new List<(string OriginalPath, string BackupPath)>();
        bool isAdmin = IsRunningAsAdministrator();
        string? rollbackBackupDir = null;
        bool targetDirPreExisted = Directory.Exists(targetDir);

        try
        {
            progress?.Report(0.03);

            string[] sourceFiles = Directory.GetFiles(payloadDir, "*", SearchOption.AllDirectories)
                .Where(f => !ShouldSkipPayloadFile(payloadDir, f))
                .ToArray();

            long totalBytes = sourceFiles.Sum(f => new FileInfo(f).Length);
            if (totalBytes <= 0) totalBytes = 1;

            // Check target drive free space
            string? driveRoot = Path.GetPathRoot(targetDir);
            if (!string.IsNullOrWhiteSpace(driveRoot))
            {
                try
                {
                    var drive = new DriveInfo(driveRoot);
                    if (drive.IsReady && drive.AvailableFreeSpace < totalBytes + DiskSpaceSafetyMarginBytes)
                    {
                        return new InstallResult(false, "目标磁盘剩余空间不足", targetExe, targetRoster, false);
                    }
                }
                catch
                {
                }
            }

            if (HasReparsePointInPath(targetDir))
            {
                return new InstallResult(false, "目标目录包含符号链接，已中止安装", targetExe, targetRoster, false);
            }

            try
            {
                Directory.CreateDirectory(targetDir);
            }
            catch (UnauthorizedAccessException) when (!isAdmin)
            {
                return new InstallResult(false, "当前未以管理员权限运行，无法写入该目录，请更换为用户可写路径", targetExe, targetRoster, false);
            }

            if (!HasWriteAccessToDirectory(targetDir))
            {
                return new InstallResult(
                    false,
                    isAdmin ? "没有写入目标安装目录的权限" : "当前未以管理员权限运行，无法写入该目录，请更换为用户可写路径",
                    targetExe,
                    targetRoster,
                    false);
            }

            rollbackBackupDir = CreateRollbackBackupDirectory(isAdmin);
            TryStopRunningAppInDirectory(targetDir);

            long copiedBytes = 0;
            bool sameDirectory = string.Equals(payloadDir, targetDir, StringComparison.OrdinalIgnoreCase);
            var installedRelatives = new List<string>(sourceFiles.Length + 2);

            void RecordBeforeWrite(string destPath)
            {
                if (HasReparsePointInPath(destPath))
                {
                    throw new IOException("目标子路径包含符号链接或联接点，已中止写入");
                }

                if (File.Exists(destPath))
                {
                    if (isAdmin)
                    {
                        FileSystemAclExtensions.CreateDirectory(BuildAdminOnlyDirectorySecurity(), rollbackBackupDir);
                    }
                    else
                    {
                        Directory.CreateDirectory(rollbackBackupDir);
                    }

                    string backupFile = Path.Combine(rollbackBackupDir, Guid.NewGuid().ToString("N") + ".bak");
                    File.Copy(destPath, backupFile, overwrite: true);
                    overwrittenBackups.Add((destPath, backupFile));
                }
                else
                {
                    createdNewFiles.Add(destPath);
                }
            }

            foreach (string srcFile in sourceFiles)
            {
                ct.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(payloadDir, srcFile);
                string dstFile = Path.Combine(targetDir, relative);
                string? dstParent = Path.GetDirectoryName(dstFile);
                if (!string.IsNullOrEmpty(dstParent))
                {
                    if (HasReparsePointInPath(dstParent))
                    {
                        throw new IOException("目标子目录包含符号链接或联接点，已中止写入");
                    }

                    Directory.CreateDirectory(dstParent);
                }

                if (!sameDirectory)
                {
                    RecordBeforeWrite(dstFile);
                    File.Copy(srcFile, dstFile, overwrite: true);
                }

                installedRelatives.Add(relative);
                copiedBytes += new FileInfo(srcFile).Length;
                progress?.Report(0.05 + 0.79 * Math.Min(1.0, (double)copiedBytes / totalBytes));
            }

            // Roster policy: both URL and local TXT are copied directly into the app's own directory.
            bool backedUp = false;
            bool rosterExists = File.Exists(targetRoster);
            if (options.CustomRosterBytes is { Length: > 0 })
            {
                if (rosterExists)
                {
                    if (HasReparsePointInPath(targetRoster))
                    {
                        throw new IOException("目标名单文件为符号链接，已中止写入");
                    }

                    RecordBeforeWrite(targetRosterBak);
                    File.Copy(targetRoster, targetRosterBak, overwrite: true);
                    backedUp = true;
                }

                RecordBeforeWrite(targetRoster);
                File.WriteAllBytes(targetRoster, options.CustomRosterBytes);
            }
            else if (!rosterExists)
            {
                string bundledRoster = Path.Combine(payloadDir, RosterFileName);
                if (File.Exists(bundledRoster))
                {
                    RecordBeforeWrite(targetRoster);
                    File.Copy(bundledRoster, targetRoster, overwrite: false);
                }
            }

            if (File.Exists(targetRoster) && !HasReparsePointInPath(targetRoster))
            {
                TryGrantUsersModifyOnFile(targetRoster);
            }

            string targetWeightState = Path.Combine(targetDir, WeightStateFileName);
            if (!File.Exists(targetWeightState) && !HasReparsePointInPath(targetWeightState))
            {
                RecordBeforeWrite(targetWeightState);
                File.WriteAllText(targetWeightState, "{}", new UTF8Encoding(false));
            }

            if (File.Exists(targetWeightState) && !HasReparsePointInPath(targetWeightState))
            {
                TryGrantUsersModifyOnFile(targetWeightState);
            }

            string targetSettings = Path.Combine(targetDir, SettingsFileName);
            if (!File.Exists(targetSettings) && !HasReparsePointInPath(targetSettings))
            {
                RecordBeforeWrite(targetSettings);
                File.WriteAllText(targetSettings, "{}", new UTF8Encoding(false));
            }

            if (File.Exists(targetSettings) && !HasReparsePointInPath(targetSettings))
            {
                TryGrantUsersModifyOnFile(targetSettings);
            }

            string targetFontMetrics = Path.Combine(targetDir, FontMetricsFileName);
            if (!File.Exists(targetFontMetrics) && !HasReparsePointInPath(targetFontMetrics))
            {
                RecordBeforeWrite(targetFontMetrics);
                FontMetricsFilterLoader.TryEnsureHiddenEmptyFile(targetFontMetrics);
            }

            if (File.Exists(targetFontMetrics) && !HasReparsePointInPath(targetFontMetrics))
            {
                TryGrantUsersModifyOnFile(targetFontMetrics);
            }

            // Write install manifest so uninstall only removes installed app files and never wipes arbitrary folders
            RecordBeforeWrite(manifestPath);
            var manifestLines = new List<string>(installedRelatives.Count + 2)
            {
                InstallManifestHeader
            };
            manifestLines.AddRange(installedRelatives);
            File.WriteAllLines(manifestPath, manifestLines, new UTF8Encoding(false));

            progress?.Report(0.90);

            if (!options.SkipSystemIntegration)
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
                        Path.Combine(desktopDir, $"{AppShortName}.lnk"),
                        targetExe,
                        targetDir,
                        iconPath,
                        AppDisplayName);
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

                    string appGroupDir = Path.Combine(programsDir, AppShortName);
                    Directory.CreateDirectory(appGroupDir);
                    CreateShortcut(
                        Path.Combine(appGroupDir, $"{AppShortName}.lnk"),
                        targetExe,
                        targetDir,
                        iconPath,
                        AppDisplayName);
                    CreateShortcut(
                        Path.Combine(appGroupDir, "编辑学生名单.lnk"),
                        targetRoster,
                        targetDir,
                        string.Empty,
                        "编辑随机点名助手学生名单");
                }

                RegisterUninstallEntry(targetDir, targetExe, iconPath, totalBytes, isAdmin);
            }

            progress?.Report(1.0);
            return new InstallResult(true, null, targetExe, targetRoster, backedUp);
        }
        catch (Exception ex)
        {
            AppLogger.Error("InstallerEngine.Install", $"Install failed for '{targetDir}', attempting rollback.", ex);
            // Restore overwritten files in reverse order, then remove newly created files
            for (int i = overwrittenBackups.Count - 1; i >= 0; i--)
            {
                (string orig, string bak) = overwrittenBackups[i];
                try
                {
                    if (File.Exists(bak))
                    {
                        File.Copy(bak, orig, overwrite: true);
                    }
                }
                catch
                {
                }
            }

            foreach (string created in createdNewFiles)
            {
                try { if (File.Exists(created)) File.Delete(created); } catch { }
            }

            if (!targetDirPreExisted && Directory.Exists(targetDir))
            {
                PruneEmptySubdirectories(targetDir, removeRootIfEmpty: true);
            }

            return new InstallResult(false, ex.Message, targetExe, targetRoster, false);
        }
        finally
        {
            if (!string.IsNullOrEmpty(rollbackBackupDir) && Directory.Exists(rollbackBackupDir))
            {
                try { Directory.Delete(rollbackBackupDir, recursive: true); } catch { }
            }
        }
    }

    public static async Task<(bool Success, string? ErrorMessage)> UninstallAsync(
        string installDir,
        bool keepRoster,
        bool skipSystemIntegration = false,
        bool scheduleSelfCleanup = true)
    {
        return await Task.Run(() =>
        {
            if (!ValidateUninstallDirectory(installDir, skipSystemIntegration, out string fullDir, out string? validationErr))
            {
                return (false, validationErr);
            }

            try
            {
                TryStopRunningAppInDirectory(fullDir, excludeCurrentProcess: true);

                if (!skipSystemIntegration)
                {
                    RemoveShortcuts();
                    TryDeleteUninstallRegistryIfMatches(fullDir);
                }

                string manifestPath = Path.Combine(fullDir, InstallManifestFileName);
                string[] manifestEntries = File.ReadAllLines(manifestPath, Encoding.UTF8)
                    .Skip(1)
                    .Where(line => !string.IsNullOrWhiteSpace(line))
                    .ToArray();

                string rootWithSep = fullDir + Path.DirectorySeparatorChar;
                var lockedFiles = new List<string>();

                foreach (string relative in manifestEntries)
                {
                    string candidate = Path.GetFullPath(Path.Combine(fullDir, relative));
                    if (!candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!File.Exists(candidate) || HasReparsePointInPath(candidate))
                    {
                        continue;
                    }

                    try
                    {
                        File.SetAttributes(candidate, FileAttributes.Normal);
                        File.Delete(candidate);
                    }
                    catch
                    {
                        lockedFiles.Add(candidate);
                    }
                }

                if (!keepRoster)
                {
                    foreach (string rosterName in new[] { RosterFileName, RosterBackupFileName, WeightStateFileName, SettingsFileName, FontMetricsFileName })
                    {
                        string p = Path.Combine(fullDir, rosterName);
                        if (File.Exists(p) && !HasReparsePointInPath(p))
                        {
                            try
                            {
                                File.SetAttributes(p, FileAttributes.Normal);
                                File.Delete(p);
                            }
                            catch
                            {
                                lockedFiles.Add(p);
                            }
                        }
                    }

                    if (!skipSystemIntegration)
                    {
                        CleanupLocalAppDataUserFiles();
                    }
                }

                // Remove manifest last (or defer if locked files still need post-exit cleanup)
                if (lockedFiles.Count == 0)
                {
                    try { File.Delete(manifestPath); } catch { }
                    PruneEmptySubdirectories(fullDir, removeRootIfEmpty: !keepRoster);
                    return (true, (string?)null);
                }

                if (scheduleSelfCleanup)
                {
                    bool scheduled = SchedulePostExitPowerShellCleanup(fullDir, manifestPath, keepRoster);
                    return scheduled
                        ? (true, (string?)null)
                        : (false, "部分正在运行的文件未能安排退出后清理");
                }

                return (false, "部分程序文件仍被占用，未能完全移除");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        });
    }

    private static void PruneEmptySubdirectories(string rootDir, bool removeRootIfEmpty)
    {
        if (!Directory.Exists(rootDir))
        {
            return;
        }

        foreach (string subDir in Directory.GetDirectories(rootDir, "*", SearchOption.AllDirectories)
            .OrderByDescending(d => d.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(subDir).Any())
                {
                    Directory.Delete(subDir, false);
                }
            }
            catch
            {
            }
        }

        if (removeRootIfEmpty)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(rootDir).Any())
                {
                    Directory.Delete(rootDir, false);
                }
            }
            catch
            {
            }
        }
    }

    private static bool ShouldSkipPayloadFile(string rootDir, string filePath)
    {
        string relative = Path.GetRelativePath(rootDir, filePath);
        if (string.Equals(relative, RosterFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relative, WeightStateFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relative, SettingsFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relative, FontMetricsFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relative, InstallManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string fileName = Path.GetFileName(filePath);
        return fileName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "capture-error.txt", StringComparison.OrdinalIgnoreCase);
    }

    private static void TryStopRunningAppInDirectory(string targetDir, bool excludeCurrentProcess = false)
    {
        int currentPid = Environment.ProcessId;
        string normDir = targetDir.TrimEnd('\\') + "\\";

        foreach (Process proc in Process.GetProcessesByName(AppShortName))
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
            catch
            {
            }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static string CreateRollbackBackupDirectory(bool isAdmin)
    {
        if (!isAdmin)
        {
            return Path.Combine(Path.GetTempPath(), $"rollcall-rollback-{Guid.NewGuid():N}");
        }

        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "RollCallSetup");
        if (HasReparsePointInPath(baseDir))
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

    private static void CleanupLocalAppDataUserFiles()
    {
        try
        {
            string localDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RollCall");
            if (!Directory.Exists(localDir) || HasReparsePointInPath(localDir))
            {
                return;
            }

            foreach (string fileName in new[] { RosterFileName, RosterBackupFileName, WeightStateFileName, SettingsFileName, FontMetricsFileName })
            {
                string path = Path.Combine(localDir, fileName);
                if (File.Exists(path) && !HasReparsePointInPath(path))
                {
                    try
                    {
                        File.SetAttributes(path, FileAttributes.Normal);
                        File.Delete(path);
                    }
                    catch
                    {
                    }
                }
            }

            if (!Directory.EnumerateFileSystemEntries(localDir).Any())
            {
                Directory.Delete(localDir, false);
            }
        }
        catch
        {
        }
    }
}
