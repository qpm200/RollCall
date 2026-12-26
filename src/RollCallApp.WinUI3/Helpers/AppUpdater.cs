using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RollCallApp.WinUI3.Setup;
using RollCallCore;

namespace RollCallApp.WinUI3.Helpers;

internal sealed record UpdateReleaseInfo(
    string TagName,
    string Title,
    string ReleaseNotes,
    string HtmlUrl,
    string? InstallerDownloadUrl,
    string? PortableZipDownloadUrl,
    string? Sha256SumsUrl,
    bool IsNewer);

internal sealed record UpdateCheckResult(
    bool Success,
    UpdateReleaseInfo? Release,
    string? ErrorMessage);

internal sealed record UpdateApplyResult(
    bool Success,
    bool ShouldExitApp,
    string? ErrorMessage);

/// <summary>
/// Non-intrusive GitHub Releases update checker and one-click updater supporting both
/// Installed (SFX --update floating progress) and Portable ZIP (post-exit in-place swap) modes.
/// </summary>
internal static class AppUpdater
{
    public const string RepoOwner = "qpm200";
    public const string RepoName = "RollCall";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string LatestReleaseWebUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/latest";
    public const string InstallerAssetName = "RollCall-WinUI3-Setup-x64.exe";
    public const string PortableZipAssetName = "RollCall-winui3-win-x64-self-contained.zip";
    public const string Sha256SumsAssetName = "SHA256SUMS.txt";

    private const int MaxRedirects = 6;
    private const long MaxDownloadBytes = 260L * 1024 * 1024;

    private static readonly HttpClient ApiHttp = CreateClient(TimeSpan.FromSeconds(10));
    private static readonly HttpClient DownloadHttp = CreateClient(TimeSpan.FromMinutes(10));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            $"RollCall-WinUI3/{InstallerEngine.AppVersion}");
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept",
            "application/vnd.github+json");
        return client;
    }

    public static bool IsInstalledDeployment()
    {
        try
        {
            string manifestPath = Path.Combine(AppContext.BaseDirectory, InstallerEngine.InstallManifestFileName);
            return File.Exists(manifestPath);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage response = await ApiHttp.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                UpdateReleaseInfo? parsed = ParseReleaseApiJson(json);
                if (parsed is not null)
                {
                    return new UpdateCheckResult(true, parsed, null);
                }
            }

            // Campus shared IP rate limit (403/429) or API glitch -> fallback to web redirect Location header
            if (response.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)429)
            {
                UpdateReleaseInfo? redirectInfo = await TryCheckViaWebRedirectAsync(ct).ConfigureAwait(false);
                if (redirectInfo is not null)
                {
                    return new UpdateCheckResult(true, redirectInfo, null);
                }
            }

            return new UpdateCheckResult(false, null, $"检查更新失败 (HTTP {(int)response.StatusCode})");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new UpdateCheckResult(false, null, "已取消");
        }
        catch (TaskCanceledException)
        {
            return new UpdateCheckResult(false, null, "连接 GitHub 超时，请稍后重试或前往浏览器查看");
        }
        catch
        {
            return new UpdateCheckResult(false, null, "无法连接到 GitHub，请检查网络或前往浏览器查看");
        }
    }

    private static UpdateReleaseInfo? ParseReleaseApiJson(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.TryGetProperty("draft", out JsonElement draftEl) && draftEl.GetBoolean())
        {
            return null;
        }

        if (root.TryGetProperty("prerelease", out JsonElement preEl) && preEl.GetBoolean())
        {
            return null;
        }

        string tagName = root.TryGetProperty("tag_name", out JsonElement tagEl)
            ? (tagEl.GetString() ?? string.Empty).Trim()
            : string.Empty;
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return null;
        }

        string title = root.TryGetProperty("name", out JsonElement nameEl)
            ? (nameEl.GetString() ?? string.Empty).Trim()
            : tagName;
        if (string.IsNullOrWhiteSpace(title))
        {
            title = tagName;
        }

        string body = root.TryGetProperty("body", out JsonElement bodyEl)
            ? (bodyEl.GetString() ?? string.Empty).Trim()
            : string.Empty;
        string htmlUrl = root.TryGetProperty("html_url", out JsonElement htmlEl)
            ? (htmlEl.GetString() ?? LatestReleaseWebUrl).Trim()
            : LatestReleaseWebUrl;

        string? installerUrl = null;
        string? portableUrl = null;
        string? shaUrl = null;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? assetName = asset.TryGetProperty("name", out JsonElement an) ? an.GetString() : null;
                string? dlUrl = asset.TryGetProperty("browser_download_url", out JsonElement du) ? du.GetString() : null;
                if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(dlUrl))
                {
                    continue;
                }

                if (string.Equals(assetName, InstallerAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    installerUrl = dlUrl;
                }
                else if (string.Equals(assetName, PortableZipAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    portableUrl = dlUrl;
                }
                else if (string.Equals(assetName, Sha256SumsAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    shaUrl = dlUrl;
                }
            }
        }

        bool isNewer = UpdateVersionHelper.IsNewerVersion(InstallerEngine.AppVersion, tagName);
        return new UpdateReleaseInfo(
            UpdateVersionHelper.NormalizeTag(tagName),
            title,
            body,
            htmlUrl,
            installerUrl,
            portableUrl,
            shaUrl,
            isNewer);
    }

    private static async Task<UpdateReleaseInfo?> TryCheckViaWebRedirectAsync(CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage response = await ApiHttp.GetAsync(LatestReleaseWebUrl, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and <= 399 && response.Headers.Location is Uri loc)
            {
                string raw = loc.IsAbsoluteUri ? loc.AbsoluteUri : new Uri(new Uri(LatestReleaseWebUrl), loc).AbsoluteUri;
                const string marker = "/releases/tag/";
                int idx = raw.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    string tag = raw[(idx + marker.Length)..].Trim('/').Trim();
                    if (!string.IsNullOrWhiteSpace(tag))
                    {
                        string norm = UpdateVersionHelper.NormalizeTag(tag);
                        string dlBase = $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{tag}";
                        bool isNewer = UpdateVersionHelper.IsNewerVersion(InstallerEngine.AppVersion, norm);
                        return new UpdateReleaseInfo(
                            norm,
                            $"随机点名助手 {norm}",
                            string.Empty,
                            raw,
                            $"{dlBase}/{InstallerAssetName}",
                            $"{dlBase}/{PortableZipAssetName}",
                            $"{dlBase}/{Sha256SumsAssetName}",
                            isNewer);
                    }
                }
            }
        }
        catch
        {
        }

        return null;
    }

    public static async Task<UpdateApplyResult> DownloadAndApplyUpdateAsync(
        UpdateReleaseInfo release,
        IProgress<(double Fraction, string Status)>? progress,
        CancellationToken ct)
    {
        bool installedMode = IsInstalledDeployment();
        bool portableWritable = !installedMode && InstallerEngine.CanWriteToDirectory(AppContext.BaseDirectory);
        bool useInstaller = installedMode || !portableWritable;

        string? downloadUrl = useInstaller ? release.InstallerDownloadUrl : release.PortableZipDownloadUrl;
        string assetName = useInstaller ? InstallerAssetName : PortableZipAssetName;

        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            return new UpdateApplyResult(false, false, $"该版本未找到对应更新包 ({assetName})，请前往浏览器下载。");
        }

        if (!UpdateVersionHelper.IsTrustedUpdateDownloadUrl(downloadUrl))
        {
            return new UpdateApplyResult(false, false, "更新包链接不在受信任的 GitHub 域名范围内，已中止。");
        }

        string workDir = Path.Combine(Path.GetTempPath(), "RollCallUpdate", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        string localAssetPath = Path.Combine(workDir, assetName);

        try
        {
            // Optional SHA256SUMS.txt lookup (strictly verified whenever published in the release)
            Dictionary<string, string>? expectedHashes = null;
            if (!string.IsNullOrWhiteSpace(release.Sha256SumsUrl) &&
                UpdateVersionHelper.IsTrustedUpdateDownloadUrl(release.Sha256SumsUrl))
            {
                progress?.Report((0.02, "正在获取校验信息…"));
                expectedHashes = await TryFetchSha256SumsAsync(release.Sha256SumsUrl, ct).ConfigureAwait(false);
            }

            progress?.Report((0.05, "正在连接下载服务器…"));
            (bool dlOk, string? dlErr) = await DownloadTrustedFileAsync(downloadUrl, localAssetPath, progress, ct).ConfigureAwait(false);
            if (!dlOk)
            {
                TryDeleteDirectory(workDir);
                return new UpdateApplyResult(false, false, dlErr ?? "下载失败");
            }

            if (expectedHashes is not null && expectedHashes.TryGetValue(assetName, out string? expectedSha256))
            {
                progress?.Report((0.92, "正在校验文件完整性 (SHA-256)…"));
                string actualSha256 = await ComputeFileSha256HexAsync(localAssetPath, ct).ConfigureAwait(false);
                if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteDirectory(workDir);
                    return new UpdateApplyResult(false, false, "更新包 SHA-256 校验未通过，文件可能已损坏，已中止更新。");
                }
            }

            if (useInstaller)
            {
                progress?.Report((0.98, "正在启动更新安装向导…"));
                string currentDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
                string args = installedMode
                    ? $"--update \"{currentDir}\""
                    : string.Empty;

                var psi = new ProcessStartInfo
                {
                    FileName = localAssetPath,
                    Arguments = args,
                    UseShellExecute = true
                };
                using Process? proc = Process.Start(psi);
                if (proc is null)
                {
                    TryDeleteDirectory(workDir);
                    return new UpdateApplyResult(false, false, "无法启动安装更新程序。");
                }

                return new UpdateApplyResult(true, ShouldExitApp: true, null);
            }
            else
            {
                progress?.Report((0.94, "正在解压绿色版更新包…"));
                string extractDir = Path.Combine(workDir, "extracted");
                Directory.CreateDirectory(extractDir);
                ExtractZipSafely(localAssetPath, extractDir);

                string? payloadRoot = LocatePortablePayloadRoot(extractDir);
                if (string.IsNullOrWhiteSpace(payloadRoot))
                {
                    TryDeleteDirectory(workDir);
                    return new UpdateApplyResult(false, false, "更新包内未找到主程序文件，已中止。");
                }

                progress?.Report((0.98, "正在应用更新并重启…"));
                bool scheduled = SchedulePortablePostExitUpdate(
                    payloadRoot,
                    AppContext.BaseDirectory.TrimEnd('\\', '/'),
                    workDir);
                if (!scheduled)
                {
                    TryDeleteDirectory(workDir);
                    return new UpdateApplyResult(false, false, "无法启动更新替换脚本，请改用浏览器下载手动覆盖。");
                }

                return new UpdateApplyResult(true, ShouldExitApp: true, null);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDeleteDirectory(workDir);
            return new UpdateApplyResult(false, false, "已取消下载");
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(workDir);
            return new UpdateApplyResult(false, false, $"更新失败：{ex.Message}");
        }
    }

    private static async Task<Dictionary<string, string>?> TryFetchSha256SumsAsync(string url, CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage? response = await SendTrustedGetAsync(ApiHttp, url, ct).ConfigureAwait(false);
            if (response is null || !response.IsSuccessStatusCode)
            {
                return null;
            }

            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Dictionary<string, string> parsed = UpdateVersionHelper.ParseSha256Sums(text);
            return parsed.Count > 0 ? parsed : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(bool Ok, string? Error)> DownloadTrustedFileAsync(
        string url,
        string destinationPath,
        IProgress<(double Fraction, string Status)>? progress,
        CancellationToken ct)
    {
        using HttpResponseMessage? response = await SendTrustedGetAsync(DownloadHttp, url, ct).ConfigureAwait(false);
        if (response is null)
        {
            return (false, "重定向被安全策略拦截或次数过多");
        }

        if (!response.IsSuccessStatusCode)
        {
            return (false, $"下载失败 (HTTP {(int)response.StatusCode})");
        }

        long? contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > MaxDownloadBytes)
        {
            return (false, "更新包体积超出安全限制");
        }

        await using Stream netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 32768, useAsync: true);

        byte[] buffer = new byte[32768];
        long totalRead = 0;
        int read;
        var reportWatch = Stopwatch.StartNew();

        while ((read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            totalRead += read;
            if (totalRead > MaxDownloadBytes)
            {
                return (false, "更新包体积超出安全限制");
            }

            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

            if (reportWatch.ElapsedMilliseconds >= 80)
            {
                reportWatch.Restart();
                double mbRead = totalRead / (1024.0 * 1024.0);
                if (contentLength.HasValue && contentLength.Value > 0)
                {
                    double rawFrac = Math.Clamp((double)totalRead / contentLength.Value, 0.0, 1.0);
                    double mbTotal = contentLength.Value / (1024.0 * 1024.0);
                    progress?.Report((
                        0.05 + rawFrac * 0.85,
                        $"正在下载更新 {rawFrac * 100:0}% ({mbRead:0.1} / {mbTotal:0.1} MB)"));
                }
                else
                {
                    progress?.Report((0.45, $"正在下载更新 ({mbRead:0.1} MB)…"));
                }
            }
        }

        await fileStream.FlushAsync(ct).ConfigureAwait(false);
        progress?.Report((0.90, "下载完成"));
        return (true, null);
    }

    private static async Task<HttpResponseMessage?> SendTrustedGetAsync(
        HttpClient client,
        string initialUrl,
        CancellationToken ct)
    {
        Uri current = new(initialUrl);
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!UpdateVersionHelper.IsTrustedUpdateDownloadUrl(current.AbsoluteUri))
            {
                return null;
            }

            HttpResponseMessage response = await client.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and <= 399 && response.Headers.Location is Uri nextLoc)
            {
                response.Dispose();
                if (hop == MaxRedirects)
                {
                    return null;
                }

                current = nextLoc.IsAbsoluteUri ? nextLoc : new Uri(current, nextLoc);
                continue;
            }

            return response;
        }

        return null;
    }

    private static async Task<string> ComputeFileSha256HexAsync(string filePath, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void ExtractZipSafely(string zipPath, string destinationDir)
    {
        string fullDest = Path.GetFullPath(destinationDir);
        string destPrefix = fullDest.EndsWith(Path.DirectorySeparatorChar)
            ? fullDest
            : fullDest + Path.DirectorySeparatorChar;

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string targetPath = Path.GetFullPath(Path.Combine(fullDest, entry.FullName));
            if (!targetPath.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("更新压缩包包含非法路径条目。");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(targetPath);
            }
            else
            {
                string? dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                entry.ExtractToFile(targetPath, overwrite: true);
            }
        }
    }

    private static string? LocatePortablePayloadRoot(string extractDir)
    {
        if (File.Exists(Path.Combine(extractDir, InstallerEngine.AppExeName)))
        {
            return extractDir;
        }

        string[] subDirs = Directory.GetDirectories(extractDir);
        if (subDirs.Length == 1 && File.Exists(Path.Combine(subDirs[0], InstallerEngine.AppExeName)))
        {
            return subDirs[0];
        }

        return null;
    }

    private static bool SchedulePortablePostExitUpdate(string sourceDir, string targetDir, string workDir)
    {
        try
        {
            string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(psExe))
            {
                return false;
            }

            const string script =
                "$waitPid = 0; [int]::TryParse($env:ROLLCALL_UPD_PID, [ref]$waitPid) | Out-Null; " +
                "if ($waitPid -gt 0) { " +
                "  $deadline = [DateTime]::UtcNow.AddSeconds(30); " +
                "  while ([DateTime]::UtcNow -lt $deadline -and (Get-Process -Id $waitPid -ErrorAction SilentlyContinue)) { " +
                "    Start-Sleep -Milliseconds 200 " +
                "  } " +
                "}; " +
                "$src = $env:ROLLCALL_UPD_SRC; " +
                "$dst = $env:ROLLCALL_UPD_DST; " +
                "$tmp = $env:ROLLCALL_UPD_TMP; " +
                "$exeName = $env:ROLLCALL_UPD_EXE; " +
                "$preserve = @($env:ROLLCALL_UPD_ROSTER, $env:ROLLCALL_UPD_BAK, $env:ROLLCALL_UPD_WEIGHTS, $env:ROLLCALL_UPD_SETTINGS, $env:ROLLCALL_UPD_FILTER); " +
                "if (-not (Test-Path -LiteralPath $src -PathType Container) -or -not (Test-Path -LiteralPath $dst -PathType Container)) { exit 1 }; " +
                "$files = Get-ChildItem -LiteralPath $src -File -Recurse; " +
                "foreach ($f in $files) { " +
                "  $rel = $f.FullName.Substring($src.Length).TrimStart('\\', '/'); " +
                "  $skip = $false; " +
                "  foreach ($p in $preserve) { if ($p -and $rel.Equals($p, [System.StringComparison]::OrdinalIgnoreCase)) { $skip = $true; break } }; " +
                "  if ($skip) { continue }; " +
                "  $targetFile = Join-Path $dst $rel; " +
                "  $targetParent = [System.IO.Path]::GetDirectoryName($targetFile); " +
                "  if ($targetParent -and -not (Test-Path -LiteralPath $targetParent)) { New-Item -ItemType Directory -Path $targetParent -Force | Out-Null }; " +
                "  for ($try = 0; $try -lt 8; $try++) { " +
                "    try { Copy-Item -LiteralPath $f.FullName -Destination $targetFile -Force -ErrorAction Stop; break } catch { Start-Sleep -Milliseconds 250 } " +
                "  } " +
                "}; " +
                "$launchExe = Join-Path $dst $exeName; " +
                "if (Test-Path -LiteralPath $launchExe -PathType Leaf) { Start-Process -FilePath $launchExe -WorkingDirectory $dst }; " +
                "if ($tmp -and (Test-Path -LiteralPath $tmp -PathType Container)) { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }";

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
            psi.Environment["ROLLCALL_UPD_PID"] = Environment.ProcessId.ToString();
            psi.Environment["ROLLCALL_UPD_SRC"] = sourceDir;
            psi.Environment["ROLLCALL_UPD_DST"] = targetDir;
            psi.Environment["ROLLCALL_UPD_TMP"] = workDir;
            psi.Environment["ROLLCALL_UPD_EXE"] = InstallerEngine.AppExeName;
            psi.Environment["ROLLCALL_UPD_ROSTER"] = InstallerEngine.RosterFileName;
            psi.Environment["ROLLCALL_UPD_BAK"] = InstallerEngine.RosterBackupFileName;
            psi.Environment["ROLLCALL_UPD_WEIGHTS"] = InstallerEngine.WeightStateFileName;
            psi.Environment["ROLLCALL_UPD_SETTINGS"] = InstallerEngine.SettingsFileName;
            psi.Environment["ROLLCALL_UPD_FILTER"] = InstallerEngine.FontMetricsFileName;

            using Process? proc = Process.Start(psi);
            return proc is not null;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
