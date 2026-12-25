using System;
using System.IO;
using System.Text;
using Xunit;

namespace RollCallCore.Tests
{
    public class TextFileNameLoaderTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly TextFileNameLoader _loader;

        static TextFileNameLoaderTests()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        public TextFileNameLoaderTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RollCallCoreTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _loader = new TextFileNameLoader();
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, true);
                }
            }
            catch
            {
            }
        }

        [Fact]
        public void LoadNames_MissingFile_ReturnsEmptyArray()
        {
            string missingPath = Path.Combine(_tempDir, "does_not_exist.txt");

            string[] result = _loader.LoadNames(missingPath);

            Assert.Empty(result);
        }

        [Fact]
        public void LoadNames_Utf8WithBom_TrimsBomAndWhitespaceAndSkipsBlankLines()
        {
            byte[] content = Combine(
                Encoding.UTF8.GetPreamble(),
                new UTF8Encoding(false).GetBytes("  张三 \r\n\r\n  \t李四\n   \n王五  "));
            string path = WriteFile("utf8_bom.txt", content);

            string[] result = _loader.LoadNames(path);

            Assert.Equal(new[] { "张三", "李四", "王五" }, result);
        }

        [Fact]
        public void LoadNames_Utf8WithoutBom_ReadsChineseNamesCorrectly()
        {
            byte[] content = new UTF8Encoding(false).GetBytes("陈消元\n曾沛洋\r\n罗宇豪");
            string path = WriteFile("utf8_nobom.txt", content);

            string[] result = _loader.LoadNames(path);

            Assert.Equal(new[] { "陈消元", "曾沛洋", "罗宇豪" }, result);
        }

        [Fact]
        public void LoadNames_Utf16LeWithBom_ReadsChineseNamesCorrectly()
        {
            byte[] content = Combine(
                Encoding.Unicode.GetPreamble(),
                Encoding.Unicode.GetBytes("赵六\r\n钱七\n孙八"));
            string path = WriteFile("utf16le.txt", content);

            string[] result = _loader.LoadNames(path);

            Assert.Equal(new[] { "赵六", "钱七", "孙八" }, result);
        }

        [Fact]
        public void LoadNames_Utf16BeWithBom_ReadsChineseNamesCorrectly()
        {
            byte[] content = Combine(
                Encoding.BigEndianUnicode.GetPreamble(),
                Encoding.BigEndianUnicode.GetBytes("周九\r\n吴十\n郑十一"));
            string path = WriteFile("utf16be.txt", content);

            string[] result = _loader.LoadNames(path);

            Assert.Equal(new[] { "周九", "吴十", "郑十一" }, result);
        }

        [Fact]
        public void LoadNames_Gb18030_ReadsChineseNamesCorrectly()
        {
            Encoding gb18030 = Encoding.GetEncoding("GB18030");
            byte[] content = gb18030.GetBytes("张三\r\n李四\r\n陈文俊");
            string path = WriteFile("gb18030.txt", content);

            string[] result = _loader.LoadNames(path);

            Assert.Equal(new[] { "张三", "李四", "陈文俊" }, result);
        }

        [Fact]
        public void LoadNames_EmptyFile_ReturnsEmptyArray()
        {
            string path = WriteFile("empty.txt", Array.Empty<byte>());

            string[] result = _loader.LoadNames(path);

            Assert.Empty(result);
        }

        [Fact]
        public void LoadNames_OnlyWhitespaceAndLineBreaks_ReturnsEmptyArray()
        {
            byte[] content = new UTF8Encoding(false).GetBytes("  \t \r\n\n\r   \t  ");
            string path = WriteFile("whitespace_only.txt", content);

            string[] result = _loader.LoadNames(path);

            Assert.Empty(result);
        }

        [Fact]
        public void LoadNames_MixedLineEndingsWithBomSingleAndMultiLine_ParsesCorrectly()
        {
            byte[] singleLineContent = Combine(
                Encoding.UTF8.GetPreamble(),
                new UTF8Encoding(false).GetBytes("  张三  "));
            string singleLinePath = WriteFile("utf8_bom_single_line.txt", singleLineContent);

            string[] singleLineResult = _loader.LoadNames(singleLinePath);
            Assert.Equal(new[] { "张三" }, singleLineResult);

            byte[] multiLineContent = Combine(
                Encoding.UTF8.GetPreamble(),
                new UTF8Encoding(false).GetBytes("  张三 \r\n李四\n  王五\r\t赵六  \r\n"));
            string multiLinePath = WriteFile("utf8_bom_mixed_eol.txt", multiLineContent);

            string[] multiLineResult = _loader.LoadNames(multiLinePath);
            Assert.Equal(new[] { "张三", "李四", "王五", "赵六" }, multiLineResult);
        }

        [Fact]
        public void LoadRoster_ParsesCommentedLinesAsExcluded_AndLoadNamesOmitsThem()
        {
            byte[] content = Combine(
                Encoding.UTF8.GetPreamble(),
                new UTF8Encoding(false).GetBytes("苏玉婷\r\n# 陈文俊\r\n#王云龙\r\n#\r\n  #  \r\n黄馨莹\r\n"));
            string path = WriteFile("roster_comments.txt", content);

            RosterFileData data = _loader.LoadRoster(path);

            Assert.True(data.FileExists);
            Assert.Equal(4, data.Entries.Length);
            Assert.Equal("苏玉婷", data.Entries[0].Name);
            Assert.False(data.Entries[0].IsExcluded);
            Assert.Equal("陈文俊", data.Entries[1].Name);
            Assert.True(data.Entries[1].IsExcluded);
            Assert.Equal("王云龙", data.Entries[2].Name);
            Assert.True(data.Entries[2].IsExcluded);
            Assert.Equal("黄馨莹", data.Entries[3].Name);
            Assert.False(data.Entries[3].IsExcluded);

            string[] activeOnly = _loader.LoadNames(path);
            Assert.Equal(new[] { "苏玉婷", "黄馨莹" }, activeOnly);
        }

        [Fact]
        public void SaveRoster_RoundTrip_PreservesUtf8NoBomAndCrlf()
        {
            string path = WriteFile("roundtrip_utf8.txt", new UTF8Encoding(false).GetBytes("苏玉婷\r\n陈文俊\r\n王云龙\r\n"));
            RosterFileData loaded = _loader.LoadRoster(path);
            RosterEntry[] updated =
            {
                loaded.Entries[0],
                loaded.Entries[1].WithExcluded(true),
                loaded.Entries[2]
            };

            _loader.SaveRoster(path, updated, loaded.DetectedEncoding, loaded.NewLine);

            byte[] savedBytes = File.ReadAllBytes(path);
            Assert.False(savedBytes.Length >= 3 && savedBytes[0] == 0xEF && savedBytes[1] == 0xBB && savedBytes[2] == 0xBF);
            string rawText = new UTF8Encoding(false).GetString(savedBytes);
            Assert.Equal("苏玉婷\r\n# 陈文俊\r\n王云龙\r\n", rawText);

            RosterFileData reloaded = _loader.LoadRoster(path);
            Assert.Equal(3, reloaded.Entries.Length);
            Assert.False(reloaded.Entries[0].IsExcluded);
            Assert.True(reloaded.Entries[1].IsExcluded);
            Assert.False(reloaded.Entries[2].IsExcluded);
            Assert.Equal("\r\n", reloaded.NewLine);
        }

        [Fact]
        public void SaveRoster_RoundTrip_PreservesUtf8BomUtf16AndGb18030()
        {
            var cases = new[]
            {
                new { Name = "utf8_bom_lf.txt", Encoding = (Encoding)new UTF8Encoding(true), Preamble = Encoding.UTF8.GetPreamble(), NewLine = "\n" },
                new { Name = "utf16le_crlf.txt", Encoding = (Encoding)new UnicodeEncoding(false, true), Preamble = Encoding.Unicode.GetPreamble(), NewLine = "\r\n" },
                new { Name = "utf16be_lf.txt", Encoding = (Encoding)new UnicodeEncoding(true, true), Preamble = Encoding.BigEndianUnicode.GetPreamble(), NewLine = "\n" },
                new { Name = "gb18030_crlf.txt", Encoding = Encoding.GetEncoding("GB18030"), Preamble = new byte[0], NewLine = "\r\n" }
            };

            foreach (var testCase in cases)
            {
                string initialText = string.Join(testCase.NewLine, new[] { "张三", "# 李四", "陈文俊" }) + testCase.NewLine;
                byte[] initialBytes = Combine(testCase.Preamble, testCase.Encoding.GetBytes(initialText));
                string path = WriteFile(testCase.Name, initialBytes);

                RosterFileData loaded = _loader.LoadRoster(path);
                Assert.Equal(testCase.NewLine, loaded.NewLine);
                Assert.Equal(3, loaded.Entries.Length);
                Assert.True(loaded.Entries[1].IsExcluded);

                RosterEntry[] updated =
                {
                    loaded.Entries[0].WithExcluded(true),
                    loaded.Entries[1].WithExcluded(false),
                    loaded.Entries[2]
                };

                _loader.SaveRoster(path, updated, loaded.DetectedEncoding, loaded.NewLine);

                byte[] savedBytes = File.ReadAllBytes(path);
                if (testCase.Preamble.Length > 0)
                {
                    Assert.True(savedBytes.Length >= testCase.Preamble.Length);
                    for (int i = 0; i < testCase.Preamble.Length; i++)
                    {
                        Assert.Equal(testCase.Preamble[i], savedBytes[i]);
                    }
                }

                RosterFileData reloaded = _loader.LoadRoster(path);
                Assert.Equal(testCase.NewLine, reloaded.NewLine);
                Assert.Equal(3, reloaded.Entries.Length);
                Assert.Equal("张三", reloaded.Entries[0].Name);
                Assert.True(reloaded.Entries[0].IsExcluded);
                Assert.Equal("李四", reloaded.Entries[1].Name);
                Assert.False(reloaded.Entries[1].IsExcluded);
                Assert.Equal("陈文俊", reloaded.Entries[2].Name);
                Assert.False(reloaded.Entries[2].IsExcluded);
            }
        }

        [Fact]
        public void SaveRoster_CreatesNewFileWhenMissing_AndCanBeReloaded()
        {
            string nestedPath = Path.Combine(_tempDir, "subdir", "new_roster.txt");
            RosterEntry[] entries =
            {
                new RosterEntry("苏玉婷", false),
                new RosterEntry("陈思枚", true)
            };

            _loader.SaveRoster(nestedPath, entries);

            Assert.True(File.Exists(nestedPath));
            RosterFileData reloaded = _loader.LoadRoster(nestedPath);
            Assert.True(reloaded.FileExists);
            Assert.Equal(2, reloaded.Entries.Length);
            Assert.False(reloaded.Entries[0].IsExcluded);
            Assert.True(reloaded.Entries[1].IsExcluded);
        }

        private string WriteFile(string fileName, byte[] bytes)
        {
            string path = Path.Combine(_tempDir, fileName);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        private static byte[] Combine(byte[] first, byte[] second)
        {
            byte[] result = new byte[first.Length + second.Length];
            Buffer.BlockCopy(first, 0, result, 0, first.Length);
            Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
            return result;
        }
    }
}
