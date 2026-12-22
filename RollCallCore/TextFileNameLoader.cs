using System;
#if NET10_0_OR_GREATER
using System.Collections.Generic;
#else
using System.Linq;
#endif
using System.IO;
using System.Text;

namespace RollCallCore
{
    public class TextFileNameLoader : INameLoader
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
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return new string[0];
            try
            {
                byte[] bytes = File.ReadAllBytes(filePath);
                if (bytes.Length == 0) return new string[0];

                string content = DecodeBytes(bytes);
                if (string.IsNullOrEmpty(content)) return new string[0];

                content = content.TrimStart('\uFEFF');
                return ParseLines(content);
            }
            catch
            {
                return new string[0];
            }
        }

        private static string DecodeBytes(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
#if NET10_0_OR_GREATER
                return Encoding.UTF8.GetString(bytes.AsSpan(3));
#else
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
#endif
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
#if NET10_0_OR_GREATER
                return Encoding.Unicode.GetString(bytes.AsSpan(2));
#else
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
#endif
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
#if NET10_0_OR_GREATER
                return Encoding.BigEndianUnicode.GetString(bytes.AsSpan(2));
#else
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
#endif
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
                return Encoding.GetEncoding("GB18030").GetString(bytes);
            }
            catch
            {
                return Encoding.Default.GetString(bytes);
            }
#endif
        }

        private static string[] ParseLines(string content)
        {
            if (string.IsNullOrEmpty(content)) return new string[0];
#if NET10_0_OR_GREATER
            var result = new List<string>();
            foreach (ReadOnlySpan<char> line in content.AsSpan().EnumerateLines())
            {
                ReadOnlySpan<char> trimmed = line.Trim();
                if (!trimmed.IsEmpty)
                {
                    result.Add(trimmed.ToString());
                }
            }
            return result.ToArray();
#else
            string[] lines = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return lines
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToArray();
#endif
        }
    }
}
