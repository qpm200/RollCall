using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RollCallCore
{
    /// <summary>
    /// Parsed runtime entries from the discreet sidecar file (font-metrics.dat):
    /// - '?' starts a comment (line-leading or inline) and does not affect loading or drawing.
    /// - '/Name' logically excludes Name from visible roster, reel pool, and drawing without altering the roster TXT file.
    /// - 'Name' (no prefix) gently reduces draw probability (~47% of peers, skipping under-drawn boost) while
    ///   disguising Leaderboard display counts near the class median.
    /// </summary>
    public sealed class FontMetricsFilterData
    {
        public static readonly FontMetricsFilterData Empty = new FontMetricsFilterData(
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            DateTime.MinValue);

        public HashSet<string> ReducedWeightNames { get; }
        public HashSet<string> ExcludedNames { get; }
        public DateTime LastWriteUtc { get; }

        public bool IsEmpty => ReducedWeightNames.Count == 0 && ExcludedNames.Count == 0;

        public FontMetricsFilterData(
            HashSet<string> reducedWeightNames,
            HashSet<string> excludedNames,
            DateTime lastWriteUtc)
        {
            ReducedWeightNames = reducedWeightNames ?? new HashSet<string>(StringComparer.Ordinal);
            ExcludedNames = excludedNames ?? new HashSet<string>(StringComparer.Ordinal);
            LastWriteUtc = lastWriteUtc;
        }

        public bool IsExcluded(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && ExcludedNames.Contains(name.Trim());
        }

        public bool IsReducedWeight(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string trimmed = name.Trim();
            return !ExcludedNames.Contains(trimmed) && ReducedWeightNames.Contains(trimmed);
        }
    }

    public static class FontMetricsFilterLoader
    {
        public const string DefaultFileName = "font-metrics.dat";

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        static FontMetricsFilterLoader()
        {
#if !NET40
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif
        }

        public static FontMetricsFilterData ParseText(string content, DateTime lastWriteUtc = default(DateTime))
        {
            var reduced = new HashSet<string>(StringComparer.Ordinal);
            var excluded = new HashSet<string>(StringComparer.Ordinal);

            if (string.IsNullOrEmpty(content))
            {
                return new FontMetricsFilterData(reduced, excluded, lastWriteUtc);
            }

            string trimmedBom = content.TrimStart('\uFEFF');
            string[] lines = trimmedBom.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                // '?' acts as comment delimiter (both line-leading and inline); ignored completely.
                int commentIdx = line.IndexOf('?');
                if (commentIdx >= 0)
                {
                    line = line.Substring(0, commentIdx);
                }

                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                if (trimmed[0] == '/')
                {
                    string excludedName = trimmed.Substring(1).Trim();
                    if (excludedName.Length > 0)
                    {
                        excluded.Add(excludedName);
                        reduced.Remove(excludedName);
                    }
                }
                else
                {
                    if (!excluded.Contains(trimmed))
                    {
                        reduced.Add(trimmed);
                    }
                }
            }

            return new FontMetricsFilterData(reduced, excluded, lastWriteUtc);
        }

        public static FontMetricsFilterData ParseBytes(byte[] bytes, DateTime lastWriteUtc = default(DateTime))
        {
            if (bytes == null || bytes.Length == 0)
            {
                return new FontMetricsFilterData(
                    new HashSet<string>(StringComparer.Ordinal),
                    new HashSet<string>(StringComparer.Ordinal),
                    lastWriteUtc);
            }

            string text = DecodeBytes(bytes);
            return ParseText(text, lastWriteUtc);
        }

        public static FontMetricsFilterData Load(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return FontMetricsFilterData.Empty;
            }

            const int maxAttempts = 3;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    DateTime lastWriteUtc = File.GetLastWriteTimeUtc(filePath);
                    byte[] bytes;
                    using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var ms = new MemoryStream())
                    {
                        byte[] buf = new byte[4096];
                        int read;
                        while ((read = fs.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, read);
                        }

                        bytes = ms.ToArray();
                    }

                    return ParseBytes(bytes, lastWriteUtc);
                }
                catch (FileNotFoundException)
                {
                    return FontMetricsFilterData.Empty;
                }
                catch (DirectoryNotFoundException)
                {
                    return FontMetricsFilterData.Empty;
                }
                catch (IOException)
                {
                    if (attempt + 1 < maxAttempts)
                    {
                        System.Threading.Thread.Sleep(20 * (attempt + 1));
                        continue;
                    }

                    return FontMetricsFilterData.Empty;
                }
                catch
                {
                    return FontMetricsFilterData.Empty;
                }
            }

            return FontMetricsFilterData.Empty;
        }

        public static DateTime GetLastWriteUtcOrMin(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return DateTime.MinValue;
            }

            try
            {
                return File.GetLastWriteTimeUtc(filePath);
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        /// <summary>
        /// Silently creates an empty hidden sidecar file if missing so users can edit it directly
        /// without exposing any explanatory comments inside the file.
        /// </summary>
        public static bool TryEnsureHiddenEmptyFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            try
            {
                if (File.Exists(filePath))
                {
                    return true;
                }

                string fullPath = Path.GetFullPath(filePath);
                string dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                using (var fs = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
                {
                }

                try
                {
                    FileAttributes attrs = File.GetAttributes(fullPath);
                    File.SetAttributes(fullPath, attrs | FileAttributes.Hidden);
                }
                catch
                {
                }

                return true;
            }
            catch
            {
                return File.Exists(filePath);
            }
        }

        private static string DecodeBytes(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            }

            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
            }

#if NET40
            return Encoding.Default.GetString(bytes);
#else
            try
            {
                Encoding gb18030 = Encoding.GetEncoding("GB18030");
                return gb18030.GetString(bytes);
            }
            catch
            {
                return Encoding.Default.GetString(bytes);
            }
#endif
        }
    }
}
