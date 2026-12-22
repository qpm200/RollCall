using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RollCallCore
{
    public class TextFileNameLoader : IRosterStore
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        static TextFileNameLoader()
        {
#if !NET40
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif
        }

        public string[] LoadNames(string filePath)
        {
            RosterFileData data = LoadRoster(filePath);
            return data.Entries
                .Where(e => !e.IsExcluded && !string.IsNullOrEmpty(e.Name))
                .Select(e => e.Name)
                .ToArray();
        }

        public RosterFileData LoadRoster(string filePath)
        {
            RosterFileData data;
            string ignored;
            TryLoadRoster(filePath, out data, out ignored);
            return data;
        }

        public bool TryLoadRoster(string filePath, out RosterFileData data, out string errorMessage)
        {
            Encoding defaultUtf8 = new UTF8Encoding(false);
            errorMessage = null;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                data = new RosterFileData(new RosterEntry[0], false, defaultUtf8, "\r\n");
                return true;
            }

            const int maxAttempts = 3;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    byte[] bytes;
                    using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var ms = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int read;
                        while ((read = fs.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, read);
                        }

                        bytes = ms.ToArray();
                    }

                    data = ParseRosterBytes(bytes, fileExists: true);
                    return true;
                }
                catch (FileNotFoundException)
                {
                    data = new RosterFileData(new RosterEntry[0], false, defaultUtf8, "\r\n");
                    return true;
                }
                catch (DirectoryNotFoundException)
                {
                    data = new RosterFileData(new RosterEntry[0], false, defaultUtf8, "\r\n");
                    return true;
                }
                catch (IOException ex)
                {
                    if (attempt + 1 < maxAttempts)
                    {
                        System.Threading.Thread.Sleep(25 * (attempt + 1));
                        continue;
                    }

                    errorMessage = ex.Message;
                    data = new RosterFileData(new RosterEntry[0], File.Exists(filePath), defaultUtf8, "\r\n");
                    return false;
                }
                catch (Exception ex)
                {
                    errorMessage = ex.Message;
                    data = new RosterFileData(new RosterEntry[0], File.Exists(filePath), defaultUtf8, "\r\n");
                    return false;
                }
            }

            errorMessage = "读取名单失败";
            data = new RosterFileData(new RosterEntry[0], File.Exists(filePath), defaultUtf8, "\r\n");
            return false;
        }

        public RosterFileData ParseRosterBytes(byte[] bytes, bool fileExists = true)
        {
            Encoding defaultUtf8 = new UTF8Encoding(false);
            if (bytes == null || bytes.Length == 0)
            {
                return new RosterFileData(new RosterEntry[0], fileExists, defaultUtf8, "\r\n");
            }

            Encoding detectedEncoding;
            string content = DecodeBytes(bytes, out detectedEncoding);
            if (string.IsNullOrEmpty(content))
            {
                return new RosterFileData(new RosterEntry[0], fileExists, detectedEncoding, "\r\n");
            }

            string newLine = DetectNewLine(content);
            content = content.TrimStart('\uFEFF');
            RosterEntry[] entries = ParseRosterLines(content);
            return new RosterFileData(entries, fileExists, detectedEncoding, newLine);
        }

        public void SaveRoster(string filePath, IEnumerable<RosterEntry> entries, Encoding encoding = null, string newLine = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("File path cannot be null or empty.", "filePath");
            }

            Encoding targetEncoding = encoding ?? new UTF8Encoding(false);
            string targetNewLine = string.IsNullOrEmpty(newLine) ? "\r\n" : newLine;

            // Materialize complete output bytes in memory before touching disk
            byte[] payloadBytes;
            using (var ms = new MemoryStream())
            {
                using (var writer = new StreamWriter(ms, targetEncoding))
                {
                    writer.NewLine = targetNewLine;
                    if (entries != null)
                    {
                        foreach (RosterEntry entry in entries)
                        {
                            if (entry == null || string.IsNullOrWhiteSpace(entry.Name))
                            {
                                continue;
                            }

                            string name = entry.Name.Trim();
                            writer.WriteLine(entry.IsExcluded ? "# " + name : name);
                        }
                    }

                    writer.Flush();
                    payloadBytes = ms.ToArray();
                }
            }

            string fullPath = Path.GetFullPath(filePath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = fullPath + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(payloadBytes, 0, payloadBytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(fullPath))
                {
                    File.Replace(tempPath, fullPath, null, true);
                }
                else
                {
                    File.Move(tempPath, fullPath);
                }
            }
            catch (UnauthorizedAccessException) when (File.Exists(fullPath))
            {
                // Installed directory denies CreateFiles (temp files), while per-file ACL grants Modify on fullPath.
                using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Write, FileShare.None))
                {
                    fs.Write(payloadBytes, 0, payloadBytes.Length);
                    fs.SetLength(payloadBytes.Length);
                    fs.Flush(true);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }

        private static string DetectNewLine(string content)
        {
            if (content.IndexOf("\r\n", StringComparison.Ordinal) >= 0) return "\r\n";
            if (content.IndexOf('\n') >= 0) return "\n";
            if (content.IndexOf('\r') >= 0) return "\r";
            return "\r\n";
        }

        private static string DecodeBytes(byte[] bytes, out Encoding detectedEncoding)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                detectedEncoding = new UTF8Encoding(true);
#if NET10_0_OR_GREATER
                return Encoding.UTF8.GetString(bytes.AsSpan(3));
#else
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
#endif
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                detectedEncoding = new UnicodeEncoding(false, true);
#if NET10_0_OR_GREATER
                return Encoding.Unicode.GetString(bytes.AsSpan(2));
#else
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
#endif
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                detectedEncoding = new UnicodeEncoding(true, true);
#if NET10_0_OR_GREATER
                return Encoding.BigEndianUnicode.GetString(bytes.AsSpan(2));
#else
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
#endif
            }

            try
            {
                string decoded = StrictUtf8.GetString(bytes);
                detectedEncoding = new UTF8Encoding(false);
                return decoded;
            }
            catch (DecoderFallbackException)
            {
            }

#if NET40
            detectedEncoding = Encoding.Default;
            return Encoding.Default.GetString(bytes);
#else
            try
            {
                Encoding gb18030 = Encoding.GetEncoding("GB18030");
                detectedEncoding = gb18030;
                return gb18030.GetString(bytes);
            }
            catch
            {
                detectedEncoding = Encoding.Default;
                return Encoding.Default.GetString(bytes);
            }
#endif
        }

        private static RosterEntry[] ParseRosterLines(string content)
        {
            if (string.IsNullOrEmpty(content)) return new RosterEntry[0];
#if NET10_0_OR_GREATER
            var result = new List<RosterEntry>();
            foreach (ReadOnlySpan<char> line in content.AsSpan().EnumerateLines())
            {
                ReadOnlySpan<char> trimmed = line.Trim();
                if (trimmed.IsEmpty)
                {
                    continue;
                }

                if (trimmed[0] == '#')
                {
                    ReadOnlySpan<char> excludedName = trimmed.Slice(1).Trim();
                    if (!excludedName.IsEmpty)
                    {
                        result.Add(new RosterEntry(excludedName.ToString(), true));
                    }
                }
                else
                {
                    result.Add(new RosterEntry(trimmed.ToString(), false));
                }
            }
            return result.ToArray();
#else
            string[] lines = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var result = new List<RosterEntry>();
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    continue;
                }

                if (trimmed[0] == '#')
                {
                    string excludedName = trimmed.Substring(1).Trim();
                    if (!string.IsNullOrWhiteSpace(excludedName))
                    {
                        result.Add(new RosterEntry(excludedName, true));
                    }
                }
                else
                {
                    result.Add(new RosterEntry(trimmed, false));
                }
            }
            return result.ToArray();
#endif
        }
    }
}
