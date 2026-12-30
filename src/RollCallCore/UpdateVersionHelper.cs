using System;
using System.Collections.Generic;
using System.Globalization;

namespace RollCallCore
{
    /// <summary>
    /// Pure helper for release version comparison, SHA256SUMS parsing, and trusted update URL validation.
    /// Shared and unit-tested across net40/net6.0/net10.0.
    /// </summary>
    public static class UpdateVersionHelper
    {
        public static bool IsPrereleaseTag(string tagOrVersion)
        {
            if (string.IsNullOrWhiteSpace(tagOrVersion))
            {
                return false;
            }

            string s = tagOrVersion.Trim();
            int dashIdx = s.IndexOf('-');
            return dashIdx > 0;
        }

        public static string NormalizeTag(string tagOrVersion)
        {
            if (string.IsNullOrWhiteSpace(tagOrVersion))
            {
                return string.Empty;
            }

            string trimmed = tagOrVersion.Trim();
            if (trimmed[0] == 'v' || trimmed[0] == 'V')
            {
                return "v" + trimmed.Substring(1);
            }

            return "v" + trimmed;
        }

        public static bool TryParseVersion(string tagOrVersion, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(tagOrVersion))
            {
                return false;
            }

            string s = tagOrVersion.Trim();
            if (s[0] == 'v' || s[0] == 'V')
            {
                s = s.Substring(1);
            }

            int dashIdx = s.IndexOf('-');
            if (dashIdx >= 0)
            {
                s = s.Substring(0, dashIdx);
            }

            int plusIdx = s.IndexOf('+');
            if (plusIdx >= 0)
            {
                s = s.Substring(0, plusIdx);
            }

            s = s.Trim();
            if (s.Length == 0)
            {
                return false;
            }

            string[] parts = s.Split('.');
            if (parts.Length < 2 || parts.Length > 4)
            {
                return false;
            }

            int[] nums = new int[4];
            for (int i = 0; i < parts.Length; i++)
            {
                int val;
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out val) || val < 0)
                {
                    return false;
                }

                nums[i] = val;
            }

            version = new Version(nums[0], nums[1], nums[2], nums[3]);
            return true;
        }

        public static bool IsNewerVersion(string currentVersion, string candidateTag, bool allowPrerelease = false)
        {
            if (!allowPrerelease && IsPrereleaseTag(candidateTag))
            {
                return false;
            }

            Version current;
            Version candidate;
            if (!TryParseVersion(currentVersion, out current) ||
                !TryParseVersion(candidateTag, out candidate))
            {
                return false;
            }

            return candidate > current;
        }

        public static Dictionary<string, string> ParseSha256Sums(string content)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(content))
            {
                return result;
            }

            string trimmedBom = content.TrimStart('\uFEFF');
            string[] lines = trimmedBom.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length < 66)
                {
                    continue;
                }

                int splitIdx = -1;
                for (int j = 0; j < line.Length; j++)
                {
                    if (line[j] == ' ' || line[j] == '\t')
                    {
                        splitIdx = j;
                        break;
                    }
                }

                if (splitIdx != 64)
                {
                    continue;
                }

                string hash = line.Substring(0, 64);
                if (!IsHex64(hash))
                {
                    continue;
                }

                string fileName = line.Substring(splitIdx).Trim();
                if (fileName.StartsWith("*", StringComparison.Ordinal))
                {
                    fileName = fileName.Substring(1).Trim();
                }

                if (fileName.Length > 0)
                {
                    result[fileName] = hash.ToLowerInvariant();
                }
            }

            return result;
        }

        public const string OfficialMirrorHost = "rollcall-updater.qqmammampp.workers.dev";

        public static string BuildWorkerDownloadUrl(string workerBaseUrl, string tag, string fileName)
        {
            if (string.IsNullOrWhiteSpace(workerBaseUrl) ||
                string.IsNullOrWhiteSpace(tag) ||
                string.IsNullOrWhiteSpace(fileName))
            {
                return string.Empty;
            }

            return workerBaseUrl.Trim().TrimEnd('/') + "/download/" + tag.Trim() + "/" + fileName.Trim();
        }

        public static bool IsTrustedUpdateDownloadUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return false;
            }

            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
            {
                return false;
            }

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string host = uri.Host ?? string.Empty;
            if (string.Equals(host, OfficialMirrorHost, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "api.github.com", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        public static string ResolveDisplayVersion(string informationalVersion, Version assemblyVersion, string fallback = "0.0.0")
        {
            if (!string.IsNullOrWhiteSpace(informationalVersion))
            {
                string trimmed = informationalVersion.Trim();
                int plusIdx = trimmed.IndexOf('+');
                if (plusIdx >= 0)
                {
                    trimmed = trimmed.Substring(0, plusIdx).Trim();
                }

                if (trimmed.Length > 0 && (trimmed[0] == 'v' || trimmed[0] == 'V'))
                {
                    trimmed = trimmed.Substring(1).Trim();
                }

                if (trimmed.Length > 0)
                {
                    return trimmed;
                }
            }

            if (assemblyVersion != null)
            {
                return assemblyVersion.Build >= 0
                    ? assemblyVersion.Major + "." + assemblyVersion.Minor + "." + assemblyVersion.Build
                    : assemblyVersion.Major + "." + assemblyVersion.Minor;
            }

            return string.IsNullOrWhiteSpace(fallback) ? "0.0.0" : fallback.Trim();
        }

        public static bool TryGetExpectedSha256(IDictionary<string, string> expectedHashes, string assetName, out string expectedSha256)
        {
            expectedSha256 = string.Empty;
            if (expectedHashes == null || string.IsNullOrWhiteSpace(assetName))
            {
                return false;
            }

            string rawHash;
            if (!expectedHashes.TryGetValue(assetName.Trim(), out rawHash) || string.IsNullOrWhiteSpace(rawHash))
            {
                return false;
            }

            string trimmed = rawHash.Trim();
            if (!IsHex64(trimmed))
            {
                return false;
            }

            expectedSha256 = trimmed.ToLowerInvariant();
            return true;
        }

        private static bool IsHex64(string value)
        {
            if (value == null || value.Length != 64)
            {
                return false;
            }

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool ok = (c >= '0' && c <= '9') ||
                          (c >= 'a' && c <= 'f') ||
                          (c >= 'A' && c <= 'F');
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Parses an HTTP 206 <c>Content-Range</c> header in the form <c>bytes start-end/total</c>.
        /// Rejects unknown totals (<c>*</c>) and out-of-bounds intervals.
        /// </summary>
        public static bool TryParseContentRange(
            string headerValue,
            out long start,
            out long end,
            out long totalLength)
        {
            start = 0;
            end = 0;
            totalLength = 0;

            if (string.IsNullOrWhiteSpace(headerValue))
            {
                return false;
            }

            string trimmed = headerValue.Trim();
            if (!trimmed.StartsWith("bytes", StringComparison.OrdinalIgnoreCase) || trimmed.Length <= 6)
            {
                return false;
            }

            if (!char.IsWhiteSpace(trimmed[5]))
            {
                return false;
            }

            string spec = trimmed.Substring(6).Trim();
            int slashIdx = spec.IndexOf('/');
            if (slashIdx <= 0 || slashIdx >= spec.Length - 1)
            {
                return false;
            }

            string rangePart = spec.Substring(0, slashIdx).Trim();
            string totalPart = spec.Substring(slashIdx + 1).Trim();
            if (totalPart == "*")
            {
                return false;
            }

            int dashIdx = rangePart.IndexOf('-');
            if (dashIdx <= 0 || dashIdx >= rangePart.Length - 1)
            {
                return false;
            }

            string startPart = rangePart.Substring(0, dashIdx).Trim();
            string endPart = rangePart.Substring(dashIdx + 1).Trim();

            if (!long.TryParse(startPart, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedStart) ||
                !long.TryParse(endPart, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedEnd) ||
                !long.TryParse(totalPart, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedTotal))
            {
                return false;
            }

            if (parsedStart < 0 || parsedEnd < parsedStart || parsedTotal <= parsedEnd)
            {
                return false;
            }

            start = parsedStart;
            end = parsedEnd;
            totalLength = parsedTotal;
            return true;
        }

        /// <summary>
        /// Selects how many HTTP Range worker connections to use for a file of <paramref name="totalBytes"/>.
        /// Small files stay single-stream to avoid extra TCP/TLS handshakes.
        /// </summary>
        public static int SelectHttpChunkConcurrency(
            long totalBytes,
            int maxConcurrency = 6,
            long minParallelBytes = 2L * 1024L * 1024L)
        {
            if (totalBytes <= 0 || maxConcurrency <= 1 || totalBytes < minParallelBytes)
            {
                return 1;
            }

            long perWorkerFloor = Math.Max(32L * 1024L, minParallelBytes / 4L);
            long needed = Math.Max(1L, (totalBytes + perWorkerFloor - 1L) / perWorkerFloor);
            return (int)Math.Min((long)maxConcurrency, needed);
        }

        /// <summary>
        /// Partitions the inclusive byte interval [<paramref name="rangeStart"/> .. <paramref name="rangeEnd"/>]
        /// into contiguous work-stealing chunks with zero gaps or overlaps.
        /// </summary>
        public static List<DownloadChunkPlan> BuildDownloadChunkPlans(
            long rangeStart,
            long rangeEnd,
            int maxWorkers = 6,
            long minChunkBytes = 1024L * 1024L,
            long maxChunkBytes = 4L * 1024L * 1024L)
        {
            var chunks = new List<DownloadChunkPlan>();
            if (rangeStart < 0 || rangeEnd < rangeStart)
            {
                return chunks;
            }

            long effectiveMin = Math.Max(1L, minChunkBytes);
            long effectiveMax = Math.Max(effectiveMin, maxChunkBytes);
            int targetSlices = Math.Max(1, Math.Max(1, maxWorkers) * 3);

            long span = rangeEnd - rangeStart + 1L;
            long rawSlice = (span + targetSlices - 1L) / targetSlices;
            long chunkBytes = Math.Max(effectiveMin, Math.Min(effectiveMax, rawSlice));

            long cursor = rangeStart;
            int index = 0;
            while (cursor <= rangeEnd)
            {
                long end = Math.Min(rangeEnd, cursor + chunkBytes - 1L);
                chunks.Add(new DownloadChunkPlan(index++, cursor, end));
                if (end >= rangeEnd)
                {
                    break;
                }

                cursor = end + 1L;
            }

            return chunks;
        }

        public static string FormatDownloadProgressStatus(
            int threadCount,
            long downloadedBytes,
            long? totalBytes,
            double bytesPerSecond)
        {
            long safeBytes = Math.Max(0L, downloadedBytes);
            double mbRead = safeBytes / (1024.0 * 1024.0);
            string speedSuffix = string.Empty;
            if (bytesPerSecond >= 1024.0 * 1024.0)
            {
                speedSuffix = string.Format(
                    CultureInfo.InvariantCulture,
                    " · {0:0.1} MB/s",
                    bytesPerSecond / (1024.0 * 1024.0));
            }
            else if (bytesPerSecond >= 1024.0)
            {
                speedSuffix = string.Format(
                    CultureInfo.InvariantCulture,
                    " · {0:0} KB/s",
                    bytesPerSecond / 1024.0);
            }

            if (totalBytes.HasValue && totalBytes.Value > 0)
            {
                double fraction = (double)safeBytes / totalBytes.Value;
                if (fraction < 0.0) fraction = 0.0;
                if (fraction > 1.0) fraction = 1.0;

                double mbTotal = totalBytes.Value / (1024.0 * 1024.0);
                string prefix = threadCount > 1
                    ? string.Format(CultureInfo.InvariantCulture, "正在多线程下载 ({0} 线程)", threadCount)
                    : "正在下载更新";

                return string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} {1:0}% · {2:0.1} / {3:0.1} MB{4}",
                    prefix,
                    fraction * 100.0,
                    mbRead,
                    mbTotal,
                    speedSuffix);
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "正在下载更新 ({0:0.1} MB{1})…",
                mbRead,
                speedSuffix);
        }
    }

    public struct DownloadChunkPlan
    {
        public DownloadChunkPlan(int index, long start, long end)
        {
            Index = index;
            Start = start;
            End = end;
        }

        public int Index { get; private set; }
        public long Start { get; private set; }
        public long End { get; private set; }
        public long Length { get { return End - Start + 1L; } }
    }
}
