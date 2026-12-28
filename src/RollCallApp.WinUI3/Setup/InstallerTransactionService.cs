#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RollCallCore;

namespace RollCallApp.WinUI3.Setup;

/// <summary>
/// Pure transactional deployment &amp; manifest-scoped uninstall orchestrator.
/// Delegates OS-specific shell/registry/ACL work to <see cref="IInstallerSystemIntegration"/>
/// so full install/upgrade(.bak)/rollback/guardrail/uninstall flows can be unit-tested directly.
/// Kept compatible with net6.0 linked compilation in RollCallCore.Tests.
/// </summary>
internal sealed class InstallerTransactionService
{
    private const long DiskSpaceSafetyMarginBytes = 32L * 1024 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly IInstallerSystemIntegration _systemIntegration;
    private readonly string _appVersion;
    private readonly Action<string, string, Exception?>? _log;

    public InstallerTransactionService(
        IInstallerSystemIntegration systemIntegration,
        string appVersion,
        Action<string, string, Exception?>? log = null)
    {
        _systemIntegration = systemIntegration ?? throw new ArgumentNullException(nameof(systemIntegration));
        _appVersion = string.IsNullOrWhiteSpace(appVersion) ? "0.0.0" : appVersion;
        _log = log;
    }

    public Task<InstallResult> InstallAsync(
        InstallOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        return Task.Run(() => InstallCore(options, progress, ct), ct);
    }

    public InstallResult InstallCore(
        InstallOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!InstallPathGuard.ValidateInstallDirectory(options.TargetDirectory, out string targetDir, out string? pathErr, _log))
        {
            return new InstallResult(false, pathErr ?? "无效的安装目录", string.Empty, string.Empty, false);
        }

        string payloadDir = Path.GetFullPath(options.PayloadDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string targetExe = Path.Combine(targetDir, InstallConstants.AppExeName);
        string targetRoster = Path.Combine(targetDir, InstallConstants.RosterFileName);
        string targetRosterBak = Path.Combine(targetDir, InstallConstants.RosterBackupFileName);
        string manifestPath = Path.Combine(targetDir, InstallConstants.InstallManifestFileName);
        var createdNewFiles = new List<string>();
        var overwrittenBackups = new List<(string OriginalPath, string BackupPath)>();
        bool isAdmin = !options.SkipSystemIntegration && _systemIntegration.IsRunningAsAdministrator();
        string? rollbackBackupDir = null;
        bool targetDirPreExisted = Directory.Exists(targetDir);

        try
        {
            progress?.Report(0.03);

            string[] sourceFiles = Directory.GetFiles(payloadDir, "*", SearchOption.AllDirectories)
                .Where(f => !ShouldSkipPayloadFile(payloadDir, f))
                .ToArray();

            long totalBytes = sourceFiles.Sum(f => new FileInfo(f).Length);
            if (totalBytes <= 0)
            {
                totalBytes = 1;
            }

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
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    _log?.Invoke("InstallerTransaction.DiskCheck", $"Unable to query free disk space for '{driveRoot}'.", ex);
                }
            }

            if (InstallPathGuard.HasReparsePointInPath(targetDir, _log))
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

            if (!InstallPathGuard.HasWriteAccessToDirectory(targetDir, _log))
            {
                return new InstallResult(
                    false,
                    isAdmin ? "没有写入目标安装目录的权限" : "当前未以管理员权限运行，无法写入该目录，请更换为用户可写路径",
                    targetExe,
                    targetRoster,
                    false);
            }

            rollbackBackupDir = _systemIntegration.CreateRollbackBackupDirectory(isAdmin);
            if (!options.SkipSystemIntegration)
            {
                _systemIntegration.TryStopRunningAppInDirectory(targetDir);
            }

            long copiedBytes = 0;
            bool sameDirectory = string.Equals(payloadDir, targetDir, StringComparison.OrdinalIgnoreCase);
            var installedRelatives = new List<string>(sourceFiles.Length + 2);

            void RecordBeforeWrite(string destPath)
            {
                if (InstallPathGuard.HasReparsePointInPath(destPath, _log))
                {
                    throw new IOException("目标子路径包含符号链接或联接点，已中止写入");
                }

                if (File.Exists(destPath))
                {
                    _systemIntegration.EnsureRollbackDirectoryExists(rollbackBackupDir, isAdmin);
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
                    if (InstallPathGuard.HasReparsePointInPath(dstParent, _log))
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
                    if (InstallPathGuard.HasReparsePointInPath(targetRoster, _log))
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
                string bundledRoster = Path.Combine(payloadDir, InstallConstants.RosterFileName);
                if (File.Exists(bundledRoster))
                {
                    RecordBeforeWrite(targetRoster);
                    File.Copy(bundledRoster, targetRoster, overwrite: false);
                }
            }

            void EnsureDefaultDataFile(string filePath, Action createAction)
            {
                if (!File.Exists(filePath) && !InstallPathGuard.HasReparsePointInPath(filePath, _log))
                {
                    RecordBeforeWrite(filePath);
                    createAction();
                }

                if (!options.SkipSystemIntegration &&
                    File.Exists(filePath) &&
                    !InstallPathGuard.HasReparsePointInPath(filePath, _log))
                {
                    _systemIntegration.TryGrantUsersModifyOnFile(filePath);
                }
            }

            if (!options.SkipSystemIntegration &&
                File.Exists(targetRoster) &&
                !InstallPathGuard.HasReparsePointInPath(targetRoster, _log))
            {
                _systemIntegration.TryGrantUsersModifyOnFile(targetRoster);
            }

            EnsureDefaultDataFile(
                Path.Combine(targetDir, InstallConstants.WeightStateFileName),
                () => File.WriteAllText(Path.Combine(targetDir, InstallConstants.WeightStateFileName), "{}", Utf8NoBom));

            EnsureDefaultDataFile(
                Path.Combine(targetDir, InstallConstants.SettingsFileName),
                () => File.WriteAllText(Path.Combine(targetDir, InstallConstants.SettingsFileName), "{}", Utf8NoBom));

            EnsureDefaultDataFile(
                Path.Combine(targetDir, InstallConstants.FontMetricsFileName),
                () => FontMetricsFilterLoader.TryEnsureHiddenEmptyFile(Path.Combine(targetDir, InstallConstants.FontMetricsFileName)));

            // Write install manifest so uninstall only removes installed app files and never wipes arbitrary folders.
            RecordBeforeWrite(manifestPath);
            var manifestLines = new List<string>(installedRelatives.Count + 2)
            {
                InstallConstants.InstallManifestHeader
            };
            manifestLines.AddRange(installedRelatives);
            File.WriteAllLines(manifestPath, manifestLines, Utf8NoBom);

            progress?.Report(0.90);

            if (!options.SkipSystemIntegration)
            {
                _systemIntegration.ApplyInstallIntegration(
                    options,
                    targetDir,
                    targetExe,
                    targetRoster,
                    _appVersion,
                    totalBytes,
                    isAdmin);
            }

            progress?.Report(1.0);
            return new InstallResult(true, null, targetExe, targetRoster, backedUp);
        }
        catch (Exception ex)
        {
            _log?.Invoke("InstallerTransaction.Install", $"Install failed for '{targetDir}', attempting rollback.", ex);

            // Restore overwritten files in reverse order, then remove newly created files.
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
                catch (Exception restoreEx)
                {
                    _log?.Invoke("InstallerTransaction.Rollback", $"Failed to restore '{orig}' from '{bak}'.", restoreEx);
                }
            }

            foreach (string created in createdNewFiles)
            {
                try
                {
                    if (File.Exists(created))
                    {
                        File.Delete(created);
                    }
                }
                catch (Exception delEx)
                {
                    _log?.Invoke("InstallerTransaction.Rollback", $"Failed to delete created file '{created}'.", delEx);
                }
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
                try
                {
                    Directory.Delete(rollbackBackupDir, recursive: true);
                }
                catch (Exception cleanupEx)
                {
                    _log?.Invoke("InstallerTransaction.Cleanup", $"Failed to delete rollback staging dir '{rollbackBackupDir}'.", cleanupEx);
                }
            }
        }
    }

    public async Task<(bool Success, string? ErrorMessage)> UninstallAsync(
        string installDir,
        bool keepRoster,
        bool skipSystemIntegration = false,
        bool scheduleSelfCleanup = true)
    {
        return await Task.Run(() =>
        {
            Func<string?>? regLookup = skipSystemIntegration ? null : _systemIntegration.ReadRegisteredInstallLocation;
            if (!InstallPathGuard.ValidateUninstallDirectory(
                installDir,
                skipSystemIntegration,
                regLookup,
                out string fullDir,
                out string? validationErr,
                _log))
            {
                return (false, validationErr);
            }

            try
            {
                if (!skipSystemIntegration)
                {
                    _systemIntegration.TryStopRunningAppInDirectory(fullDir, excludeCurrentProcess: true);
                    _systemIntegration.RemoveSystemRegistrationAndShortcuts(fullDir);
                }

                string manifestPath = Path.Combine(fullDir, InstallConstants.InstallManifestFileName);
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

                    if (!File.Exists(candidate) || InstallPathGuard.HasReparsePointInPath(candidate, _log))
                    {
                        continue;
                    }

                    try
                    {
                        File.SetAttributes(candidate, FileAttributes.Normal);
                        File.Delete(candidate);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        lockedFiles.Add(candidate);
                    }
                }

                if (!keepRoster)
                {
                    string[] userFiles = new[]
                    {
                        InstallConstants.RosterFileName,
                        InstallConstants.RosterBackupFileName,
                        InstallConstants.WeightStateFileName,
                        InstallConstants.SettingsFileName,
                        InstallConstants.FontMetricsFileName
                    };

                    foreach (string rosterName in userFiles)
                    {
                        string p = Path.Combine(fullDir, rosterName);
                        if (File.Exists(p) && !InstallPathGuard.HasReparsePointInPath(p, _log))
                        {
                            try
                            {
                                File.SetAttributes(p, FileAttributes.Normal);
                                File.Delete(p);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                lockedFiles.Add(p);
                            }
                        }
                    }

                    if (!skipSystemIntegration)
                    {
                        _systemIntegration.CleanupLocalAppDataUserFiles();
                    }
                }

                // Remove manifest last (or defer if locked files still need post-exit cleanup)
                if (lockedFiles.Count == 0)
                {
                    try
                    {
                        File.Delete(manifestPath);
                    }
                    catch (Exception ex)
                    {
                        _log?.Invoke("InstallerTransaction.Uninstall", $"Failed to remove manifest '{manifestPath}'.", ex);
                    }

                    PruneEmptySubdirectories(fullDir, removeRootIfEmpty: !keepRoster);
                    return (true, (string?)null);
                }

                if (scheduleSelfCleanup)
                {
                    bool scheduled = _systemIntegration.SchedulePostExitPowerShellCleanup(fullDir, manifestPath, keepRoster);
                    return scheduled
                        ? (true, (string?)null)
                        : (false, "部分正在运行的文件未能安排退出后清理");
                }

                return (false, "部分程序文件仍被占用，未能完全移除");
            }
            catch (Exception ex)
            {
                _log?.Invoke("InstallerTransaction.Uninstall", $"Uninstall failed for '{fullDir}'.", ex);
                return (false, ex.Message);
            }
        }).ConfigureAwait(false);
    }

    private void PruneEmptySubdirectories(string rootDir, bool removeRootIfEmpty)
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Subdir may still contain locked/system files; safe to leave untouched.
                _ = ex;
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _ = ex;
            }
        }
    }

    private static bool ShouldSkipPayloadFile(string rootDir, string filePath)
    {
        string relative = Path.GetRelativePath(rootDir, filePath);
        if (string.Equals(relative, InstallConstants.RosterFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relative, InstallConstants.WeightStateFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relative, InstallConstants.SettingsFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relative, InstallConstants.FontMetricsFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relative, InstallConstants.InstallManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string fileName = Path.GetFileName(filePath);
        return fileName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "capture-error.txt", StringComparison.OrdinalIgnoreCase);
    }
}
