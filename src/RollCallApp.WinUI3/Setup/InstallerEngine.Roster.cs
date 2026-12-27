using System.Net;
using System.Net.Http;
using System.Text;
using RollCallApp.WinUI3.Helpers;
using RollCallCore;

namespace RollCallApp.WinUI3.Setup;

internal static partial class InstallerEngine
{
    private const int MaxRosterBytes = 2 * 1024 * 1024;
    private const int MaxRedirects = 5;

    private static readonly HttpClient SharedHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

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
}
