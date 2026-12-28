#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RollCallCore;

namespace RollCallApp.WinUI3.Setup;

/// <summary>
/// Hardened initial-roster loader for HTTPS URLs and local TXT files with redirect validation,
/// content-type checks, markup detection, and 2 MB cap.
/// Kept compatible with net6.0 linked compilation in RollCallCore.Tests.
/// </summary>
internal static class RosterSourceLoader
{
    public const int MaxRosterBytes = 2 * 1024 * 1024;
    private const int MaxRedirects = 5;

    private static readonly HttpClient SharedHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    public static bool IsAllowedRosterUri(Uri uri)
    {
        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
    }

    public static bool IsSupportedRosterContentType(string? mediaType)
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

    public static bool LooksLikeMarkupDocument(byte[] rawBytes)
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

    public static Task<RosterPreviewResult> FetchFromUrlAsync(
        string url,
        CancellationToken ct,
        Action<string, string, Exception?>? log = null)
    {
        return FetchFromUrlAsync(url, SharedHttp, ct, log);
    }

    public static async Task<RosterPreviewResult> FetchFromUrlAsync(
        string url,
        HttpClient httpClient,
        CancellationToken ct,
        Action<string, string, Exception?>? log = null)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new RosterPreviewResult(false, "链接格式无效", null, Array.Empty<RosterEntry>(), "url");
        }

        if (!IsAllowedRosterUri(uri))
        {
            return new RosterPreviewResult(false, "请使用 HTTPS 链接", null, Array.Empty<RosterEntry>(), "url");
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
                    response = await httpClient.GetAsync(currentUri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

                    if ((int)response.StatusCode >= 300 && (int)response.StatusCode <= 399 && response.Headers.Location is Uri location)
                    {
                        if (hop == MaxRedirects)
                        {
                            exceededRedirects = true;
                            break;
                        }

                        Uri nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                        if (!IsAllowedRosterUri(nextUri))
                        {
                            return new RosterPreviewResult(false, "拒绝重定向到非 HTTPS 地址", null, Array.Empty<RosterEntry>(), "url");
                        }

                        currentUri = nextUri;
                        continue;
                    }

                    break;
                }

                if (exceededRedirects)
                {
                    return new RosterPreviewResult(false, "重定向次数过多", null, Array.Empty<RosterEntry>(), "url");
                }

                if (response is null || !response.IsSuccessStatusCode)
                {
                    int code = response is null ? 0 : (int)response.StatusCode;
                    return new RosterPreviewResult(false, code > 0 ? $"连接失败 ({code})" : "连接失败", null, Array.Empty<RosterEntry>(), "url");
                }

                string? mediaType = response.Content.Headers.ContentType?.MediaType;
                if (!IsSupportedRosterContentType(mediaType))
                {
                    return new RosterPreviewResult(false, $"不支持的内容类型 ({mediaType})", null, Array.Empty<RosterEntry>(), "url");
                }

                if (response.Content.Headers.ContentLength is long len && len > MaxRosterBytes)
                {
                    return new RosterPreviewResult(false, "文件超过 2 MB", null, Array.Empty<RosterEntry>(), "url");
                }

                await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var ms = new MemoryStream();
                byte[] buffer = new byte[16384];
                int total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxRosterBytes)
                    {
                        return new RosterPreviewResult(false, "文件超过 2 MB", null, Array.Empty<RosterEntry>(), "url");
                    }

                    ms.Write(buffer, 0, read);
                }

                byte[] downloaded = ms.ToArray();
                if (LooksLikeMarkupDocument(downloaded))
                {
                    return new RosterPreviewResult(false, "链接返回的是网页而非纯文本名单", null, Array.Empty<RosterEntry>(), "url");
                }

                return ParseRosterBytes(downloaded, "url", log);
            }
            finally
            {
                response?.Dispose();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new RosterPreviewResult(false, "已取消", null, Array.Empty<RosterEntry>(), "url");
        }
        catch (TaskCanceledException)
        {
            return new RosterPreviewResult(false, "连接超时", null, Array.Empty<RosterEntry>(), "url");
        }
        catch (Exception ex)
        {
            log?.Invoke("RosterSourceLoader.Fetch", $"Failed to fetch roster from '{url}'.", ex);
            return new RosterPreviewResult(false, "连接失败", null, Array.Empty<RosterEntry>(), "url");
        }
    }

    public static RosterPreviewResult LoadFromLocalFile(
        string filePath,
        Action<string, string, Exception?>? log = null)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                return new RosterPreviewResult(false, "文件不存在", null, Array.Empty<RosterEntry>(), "local");
            }

            if (info.Length > MaxRosterBytes)
            {
                return new RosterPreviewResult(false, "文件超过 2 MB", null, Array.Empty<RosterEntry>(), "local");
            }

            byte[] raw = File.ReadAllBytes(filePath);
            return ParseRosterBytes(raw, "local", log);
        }
        catch (Exception ex)
        {
            log?.Invoke("RosterSourceLoader.Local", $"Failed to read local roster '{filePath}'.", ex);
            return new RosterPreviewResult(false, "读取失败", null, Array.Empty<RosterEntry>(), "local");
        }
    }

    public static RosterPreviewResult ParseRosterBytes(
        byte[] rawBytes,
        string sourceKind,
        Action<string, string, Exception?>? log = null)
    {
        try
        {
            RosterFileData data = new TextFileNameLoader().ParseRosterBytes(rawBytes, fileExists: true);
            if (data.Entries.Length == 0)
            {
                return new RosterPreviewResult(false, "未识别到姓名", null, Array.Empty<RosterEntry>(), sourceKind);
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
        catch (Exception ex)
        {
            log?.Invoke("RosterSourceLoader.Parse", $"Failed to parse roster bytes ({sourceKind}).", ex);
            return new RosterPreviewResult(false, "解析失败", null, Array.Empty<RosterEntry>(), sourceKind);
        }
    }
}
