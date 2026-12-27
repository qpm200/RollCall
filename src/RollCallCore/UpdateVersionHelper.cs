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
    }
}
