using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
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
{
    public const string AppDisplayName = "随机点名助手 (WinUI 3)";
    public const string AppShortName = "随机点名助手";
    public const string AppPublisher = "陈消元";
    public const string AppVersion = "3.6.1";
    public const string AppExeName = "随机点名助手.exe";
    public const string RosterFileName = "随机点名助手.txt";
    public const string RosterBackupFileName = "随机点名助手.txt.bak";
    public const string WeightStateFileName = "随机点名助手.weights.json";
    public const string SettingsFileName = "settings.json";
    public const string FontMetricsFileName = "font-metrics.dat";
    public const string InstallManifestFileName = ".rollcall-installed-manifest.txt";
    public const string InstallManifestHeader = "ROLLCALL_WINUI3_INSTALL_MANIFEST_V1";
    public const string UninstallRegistryKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RollCallWinUI3";

    private const int MaxRosterBytes = 2 * 1024 * 1024;
    private const int MaxRedirects = 5;
    private const long DiskSpaceSafetyMarginBytes = 32L * 1024 * 1024;

    private static readonly HttpClient SharedHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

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
        catch
        {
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

    private static bool IsAllowedRosterUri(Uri uri)
    {
        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
    }

    private static bool IsSupportedRosterContentType(string? mediaType)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            return true;
        }

        return string.Equals(mediaType, "text/plain", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "text/csv", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "text/tab-separated-values", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "application/txt", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeMarkupDocument(byte[] rawBytes)
    {
        int len = Math.Min(rawBytes.Length, 512);
        string head = Encoding.UTF8.GetString(rawBytes, 0, len).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return head.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
               head.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
               head.StartsWith("<head", StringComparison.OrdinalIgnoreCase) ||
               head.StartsWith("<body", StringComparison.OrdinalIgnoreCase) ||
               head.StartsWith("<script", StringComparison.OrdinalIgnoreCase) ||
               head.StartsWith("<div", StringComparison.OrdinalIgnoreCase) ||
               head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<RosterPreviewResult> FetchRosterFromUrlAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new RosterPreviewResult(false, "链接格式无效", null, [], "url");
        }

        if (!IsAllowedRosterUri(uri))
        {
            return new RosterPreviewResult(false, "请使用 HTTPS 链接", null, [], "url");
        }

        try
        {
            Uri currentUri = uri;
            HttpResponseMessage? response = null;
            try
            {
                bool exceededRedirects = false;
                for (int hop = 0; hop <= MaxRedirects; hop++)
                {
                    response?.Dispose();
                    response = await SharedHttp.GetAsync(currentUri, HttpCompletionOption.ResponseHeadersRead, ct);

                    if ((int)response.StatusCode is >= 300 and <= 399 && response.Headers.Location is Uri location)
                    {
                        if (hop == MaxRedirects)
                        {
                            exceededRedirects = true;
                            break;
                        }

                        Uri nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                        if (!IsAllowedRosterUri(nextUri))
                        {
                            return new RosterPreviewResult(false, "拒绝重定向到非 HTTPS 地址", null, [], "url");
                        }

                        currentUri = nextUri;
                        continue;
                    }

                    break;
                }

                if (exceededRedirects)
                {
                    return new RosterPreviewResult(false, "重定向次数过多", null, [], "url");
                }

                if (response is null || !response.IsSuccessStatusCode)
                {
                    int code = response is null ? 0 : (int)response.StatusCode;
                    return new RosterPreviewResult(false, code > 0 ? $"连接失败 ({code})" : "连接失败", null, [], "url");
                }

                string? mediaType = response.Content.Headers.ContentType?.MediaType;
                if (!IsSupportedRosterContentType(mediaType))
                {
                    return new RosterPreviewResult(false, $"不支持的内容类型 ({mediaType})", null, [], "url");
                }

                if (response.Content.Headers.ContentLength is long len && len > MaxRosterBytes)
                {
                    return new RosterPreviewResult(false, "文件超过 2 MB", null, [], "url");
                }

                await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
                using var ms = new MemoryStream();
                byte[] buffer = new byte[16384];
                int total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > MaxRosterBytes)
                    {
                        return new RosterPreviewResult(false, "文件超过 2 MB", null, [], "url");
                    }

                    ms.Write(buffer, 0, read);
                }

                byte[] downloaded = ms.ToArray();
                if (LooksLikeMarkupDocument(downloaded))
                {
                    return new RosterPreviewResult(false, "链接返回的是网页而非纯文本名单", null, [], "url");
                }

                return ParseRosterBytes(downloaded, "url");
            }
            finally
            {
                response?.Dispose();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new RosterPreviewResult(false, "已取消", null, [], "url");
        }
        catch (TaskCanceledException)
        {
            return new RosterPreviewResult(false, "连接超时", null, [], "url");
        }
        catch
        {
            return new RosterPreviewResult(false, "连接失败", null, [], "url");
        }
    }

    public static RosterPreviewResult LoadRosterFromLocalFile(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                return new RosterPreviewResult(false, "文件不存在", null, [], "local");
            }

            if (info.Length > MaxRosterBytes)
            {
                return new RosterPreviewResult(false, "文件超过 2 MB", null, [], "local");
            }

            byte[] raw = File.ReadAllBytes(filePath);
            return ParseRosterBytes(raw, "local");
        }
        catch
        {
            return new RosterPreviewResult(false, "读取失败", null, [], "local");
        }
    }

    internal static RosterPreviewResult ParseRosterBytes(byte[] rawBytes, string sourceKind)
    {
        try
        {
            RosterFileData data = new TextFileNameLoader().ParseRosterBytes(rawBytes, fileExists: true);
            if (data.Entries.Length == 0)
            {
                return new RosterPreviewResult(false, "未识别到姓名", null, [], sourceKind);
            }

            int active = data.Entries.Count(e => !e.IsExcluded);
            string label = sourceKind == "local"
                ? $"✓ 本地 {data.Entries.Length} 人"
                : $"✓ 已识别 {data.Entries.Length} 人";
            if (active != data.Entries.Length)
            {
                label = $"{label}（可抽 {active}）";
            }

            return new RosterPreviewResult(true, label, rawBytes, data.Entries, sourceKind);
        }
        catch
        {
            return new RosterPreviewResult(false, "解析失败", null, [], sourceKind);
        }
    }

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
        catch
        {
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
