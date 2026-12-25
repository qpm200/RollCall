using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace RollCallSetupBootstrapper
{
    /// <summary>
    /// Authenticated streaming ZIP overlay format packed onto the tail of the single-file bootstrapper:
    /// [Bootstrapper PE][payload.zip][int64 payloadOffset LE][32-byte SHA-256 of payload.zip][8-byte ASCII "RCW3SFX2"]
    /// </summary>
    public static class SfxOverlay
    {
        public const string Magic = "RCW3SFX2";
        public const int Sha256Size = 32;
        public const int FooterSize = 8 + Sha256Size + 8; // 48 bytes

        // Defensive limits against malformed / zip-bomb archives
        public const int MaxEntryCount = 4096;
        public const long MaxTotalUncompressedBytes = 1024L * 1024 * 1024; // 1 GiB

        public static void AppendPayload(string stubExePath, string zipPayloadPath, string outputExePath)
        {
            if (string.IsNullOrWhiteSpace(stubExePath)) throw new ArgumentNullException("stubExePath");
            if (string.IsNullOrWhiteSpace(zipPayloadPath)) throw new ArgumentNullException("zipPayloadPath");
            if (string.IsNullOrWhiteSpace(outputExePath)) throw new ArgumentNullException("outputExePath");

            string fullStub = Path.GetFullPath(stubExePath);
            string fullZip = Path.GetFullPath(zipPayloadPath);
            string fullOut = Path.GetFullPath(outputExePath);

            if (string.Equals(fullOut, fullStub, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fullOut, fullZip, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Output path must differ from stub and payload paths.");
            }

            string outDir = Path.GetDirectoryName(fullOut);
            if (!string.IsNullOrEmpty(outDir))
            {
                Directory.CreateDirectory(outDir);
            }

            byte[] sha256Hash;
            using (var sha = SHA256.Create())
            using (var zipHashStream = new FileStream(fullZip, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                sha256Hash = sha.ComputeHash(zipHashStream);
            }

            using (var output = new FileStream(fullOut, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var stub = new FileStream(fullStub, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    stub.CopyTo(output);
                }

                long payloadOffset = output.Position;
                using (var zip = new FileStream(fullZip, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    zip.CopyTo(output);
                }

                byte[] offsetBytes = BitConverter.GetBytes(payloadOffset);
                if (!BitConverter.IsLittleEndian)
                {
                    Array.Reverse(offsetBytes);
                }

                byte[] magicBytes = Encoding.ASCII.GetBytes(Magic);
                output.Write(offsetBytes, 0, 8);
                output.Write(sha256Hash, 0, Sha256Size);
                output.Write(magicBytes, 0, 8);
            }
        }

        public static bool TryReadPayloadMetadata(
            string exePath,
            out long payloadOffset,
            out long payloadLength,
            out byte[] expectedSha256)
        {
            payloadOffset = 0;
            payloadLength = 0;
            expectedSha256 = null;

            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                return false;
            }

            using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (fs.Length <= FooterSize)
                {
                    return false;
                }

                fs.Seek(-FooterSize, SeekOrigin.End);
                byte[] footer = new byte[FooterSize];
                int read = ReadExact(fs, footer, 0, FooterSize);
                if (read != FooterSize)
                {
                    return false;
                }

                string magic = Encoding.ASCII.GetString(footer, 8 + Sha256Size, 8);
                if (!string.Equals(magic, Magic, StringComparison.Ordinal))
                {
                    return false;
                }

                byte[] offsetBytes = new byte[8];
                Array.Copy(footer, 0, offsetBytes, 0, 8);
                if (!BitConverter.IsLittleEndian)
                {
                    Array.Reverse(offsetBytes);
                }

                long offset = BitConverter.ToInt64(offsetBytes, 0);
                if (offset <= 0 || offset >= fs.Length - FooterSize)
                {
                    return false;
                }

                long length = (fs.Length - FooterSize) - offset;
                if (length <= 0)
                {
                    return false;
                }

                byte[] hash = new byte[Sha256Size];
                Array.Copy(footer, 8, hash, 0, Sha256Size);

                payloadOffset = offset;
                payloadLength = length;
                expectedSha256 = hash;
                return true;
            }
        }

        public static bool TryReadPayloadBounds(string exePath, out long payloadOffset, out long payloadLength)
        {
            byte[] _;
            return TryReadPayloadMetadata(exePath, out payloadOffset, out payloadLength, out _);
        }

        public static bool TryExtractPayload(string exePath, string destinationDirectory)
        {
            long offset;
            long length;
            byte[] expectedSha256;
            if (!TryReadPayloadMetadata(exePath, out offset, out length, out expectedSha256))
            {
                return false;
            }

            string fullDestRoot = Path.GetFullPath(destinationDirectory);
            if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                fullDestRoot += Path.DirectorySeparatorChar;
            }

            using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var slice = new SubReadOnlyStream(fs, offset, length))
            {
                // Verify SHA-256 integrity of payload.zip BEFORE creating or touching destinationDirectory
                byte[] actualSha256;
                using (var sha = SHA256.Create())
                {
                    actualSha256 = sha.ComputeHash(slice);
                }

                if (!FixedTimeEquals(expectedSha256, actualSha256))
                {
                    throw new InvalidDataException("Installer payload SHA-256 integrity verification failed.");
                }

                Directory.CreateDirectory(destinationDirectory);
                slice.Seek(0, SeekOrigin.Begin);

                using (var archive = new ZipArchive(slice, ZipArchiveMode.Read, leaveOpen: false))
                {
                    if (archive.Entries.Count > MaxEntryCount)
                    {
                        throw new InvalidDataException("Archive exceeds maximum entry count.");
                    }

                    long totalExtracted = 0;
                    byte[] copyBuffer = new byte[65536];

                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (Path.IsPathRooted(entry.FullName))
                        {
                            throw new InvalidDataException("ZIP entry uses rooted path: " + entry.FullName);
                        }

                        string targetPath = Path.GetFullPath(Path.Combine(fullDestRoot, entry.FullName));
                        if (!targetPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException("ZIP entry escapes extraction root: " + entry.FullName);
                        }

                        if (string.IsNullOrEmpty(entry.Name))
                        {
                            Directory.CreateDirectory(targetPath);
                            continue;
                        }

                        string parent = Path.GetDirectoryName(targetPath);
                        if (!string.IsNullOrEmpty(parent))
                        {
                            Directory.CreateDirectory(parent);
                        }

                        using (Stream src = entry.Open())
                        using (var dst = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            int n;
                            while ((n = src.Read(copyBuffer, 0, copyBuffer.Length)) > 0)
                            {
                                totalExtracted += n;
                                if (totalExtracted > MaxTotalUncompressedBytes)
                                {
                                    throw new InvalidDataException("Archive exceeds maximum uncompressed size limit.");
                                }

                                dst.Write(copyBuffer, 0, n);
                            }
                        }
                    }
                }
            }

            return true;
        }

        private static int ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, offset + total, count - total);
                if (n <= 0)
                {
                    break;
                }

                total += n;
            }

            return total;
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }

            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }

            return diff == 0;
        }

        private sealed class SubReadOnlyStream : Stream
        {
            private readonly Stream _inner;
            private readonly long _offset;
            private readonly long _length;
            private long _position;

            public SubReadOnlyStream(Stream inner, long offset, long length)
            {
                _inner = inner;
                _offset = offset;
                _length = length;
                _inner.Seek(_offset, SeekOrigin.Begin);
            }

            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Length => _length;

            public override long Position
            {
                get => _position;
                set => Seek(value, SeekOrigin.Begin);
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (buffer == null) throw new ArgumentNullException("buffer");
                if (offset < 0 || count < 0 || offset + count > buffer.Length)
                {
                    throw new ArgumentOutOfRangeException("count");
                }

                long remaining = _length - _position;
                if (remaining <= 0)
                {
                    return 0;
                }

                int toRead = (int)Math.Min(count, remaining);
                _inner.Seek(_offset + _position, SeekOrigin.Begin);
                int read = _inner.Read(buffer, offset, toRead);
                _position += read;
                return read;
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                long next;
                switch (origin)
                {
                    case SeekOrigin.Begin: next = offset; break;
                    case SeekOrigin.Current: next = _position + offset; break;
                    case SeekOrigin.End: next = _length + offset; break;
                    default: throw new ArgumentOutOfRangeException("origin");
                }

                if (next < 0 || next > _length)
                {
                    throw new IOException("Seek out of overlay bounds.");
                }

                _position = next;
                _inner.Seek(_offset + _position, SeekOrigin.Begin);
                return _position;
            }

            public override void Flush() { }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
