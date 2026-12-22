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
