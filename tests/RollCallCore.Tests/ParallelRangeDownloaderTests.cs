using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace RollCallCore.Tests
{
    public sealed class ParallelRangeDownloaderTests
    {
        [Fact]
        public void TryParseContentRange_ParsesValidAndRejectsInvalidHeaders()
        {
            Assert.True(UpdateVersionHelper.TryParseContentRange("bytes 0-1023/4096", out long s1, out long e1, out long t1));
            Assert.Equal(0L, s1);
            Assert.Equal(1023L, e1);
            Assert.Equal(4096L, t1);

            Assert.True(UpdateVersionHelper.TryParseContentRange("  BYTES  500-999/1000 ", out long s2, out long e2, out long t2));
            Assert.Equal(500L, s2);
            Assert.Equal(999L, e2);
            Assert.Equal(1000L, t2);

            Assert.False(UpdateVersionHelper.TryParseContentRange("bytes */4096", out _, out _, out _));
            Assert.False(UpdateVersionHelper.TryParseContentRange("bytes 0-10/*", out _, out _, out _));
            Assert.False(UpdateVersionHelper.TryParseContentRange("bytes 10-5/100", out _, out _, out _));
            Assert.False(UpdateVersionHelper.TryParseContentRange("bytes 0-100/100", out _, out _, out _));
            Assert.False(UpdateVersionHelper.TryParseContentRange("items 0-10/100", out _, out _, out _));
            Assert.False(UpdateVersionHelper.TryParseContentRange(null, out _, out _, out _));
        }

        [Fact]
        public void BuildDownloadChunkPlans_ProducesContiguousGaplessCoverage()
        {
            const long start = 2L * 1024 * 1024;
            const long total = 70L * 1024 * 1024;
            const long end = total - 1;

            List<DownloadChunkPlan> plans = UpdateVersionHelper.BuildDownloadChunkPlans(start, end, maxWorkers: 6);
            Assert.True(plans.Count >= 6);
            Assert.Equal(start, plans[0].Start);
            Assert.Equal(end, plans[plans.Count - 1].End);

            long sum = 0;
            for (int i = 0; i < plans.Count; i++)
            {
                Assert.True(plans[i].Length > 0);
                sum += plans[i].Length;
                if (i > 0)
                {
                    Assert.Equal(plans[i - 1].End + 1L, plans[i].Start);
                }
            }

            Assert.Equal(end - start + 1L, sum);
            Assert.Single(UpdateVersionHelper.BuildDownloadChunkPlans(0, 0, maxWorkers: 6));
            Assert.Empty(UpdateVersionHelper.BuildDownloadChunkPlans(10, 5, maxWorkers: 6));
        }

        [Fact]
        public void SelectHttpChunkConcurrency_RespectsSmallThreshold()
        {
            Assert.Equal(1, UpdateVersionHelper.SelectHttpChunkConcurrency(512 * 1024, maxConcurrency: 6));
            Assert.Equal(1, UpdateVersionHelper.SelectHttpChunkConcurrency(0, maxConcurrency: 6));
            Assert.Equal(6, UpdateVersionHelper.SelectHttpChunkConcurrency(50L * 1024 * 1024, maxConcurrency: 6));
        }

        [Fact]
        public async Task DownloadAsync_UsesMultipleConcurrentWorkersAndMatchesExactBytes()
        {
            byte[] payload = CreateDeterministicBytes(512 * 1024);
            int currentInFlight = 0;
            int peakInFlight = 0;

            var handler = new DelegateHttpHandler(async (req, ct) =>
            {
                int active = Interlocked.Increment(ref currentInFlight);
                UpdateMax(ref peakInFlight, active);
                try
                {
                    await Task.Delay(30, ct);
                    RangeHeaderValue range = req.Headers.Range;
                    Assert.NotNull(range);
                    foreach (RangeItemHeaderValue item in range.Ranges)
                    {
                        long from = item.From ?? 0L;
                        long to = Math.Min(payload.Length - 1L, item.To ?? (payload.Length - 1L));
                        return BuildRangeResponse(payload, from, to, etag: "\"v1\"");
                    }

                    throw new InvalidOperationException("Missing range item.");
                }
                finally
                {
                    Interlocked.Decrement(ref currentInFlight);
                }
            });

            string tempFile = Path.Combine(Path.GetTempPath(), $"rollcall_dl_{Guid.NewGuid():N}.bin");
            var reportedStatuses = new ConcurrentQueue<string>();
            var progress = new Progress<(double Fraction, string Status)>(p => reportedStatuses.Enqueue(p.Status));

            try
            {
                using var client = new HttpClient(handler);
                var options = new ParallelDownloadOptions
                {
                    MaxConcurrency = 4,
                    MinParallelBytes = 128 * 1024,
                    ProbeChunkBytes = 64 * 1024,
                    MinChunkBytes = 64 * 1024,
                    MaxChunkBytes = 64 * 1024
                };

                ParallelDownloadResult result = await ParallelRangeDownloader.DownloadAsync(
                    client,
                    "https://trusted.example.test/update.exe",
                    tempFile,
                    u => u.StartsWith("https://trusted.example.test/", StringComparison.OrdinalIgnoreCase),
                    progress,
                    options,
                    CancellationToken.None);

                // Let Progress<T> callbacks flush cleanly.
                await Task.Delay(30);

                Assert.True(result.Ok, result.Error);
                Assert.True(result.UsedParallelRange);
                Assert.Equal(4, result.ThreadsUsed);
                Assert.Equal(payload.Length, result.BytesDownloaded);
                Assert.True(peakInFlight >= 2, $"Expected >= 2 concurrent Range requests, observed {peakInFlight}.");
                Assert.Equal(Sha256Hex(payload), Sha256Hex(await File.ReadAllBytesAsync(tempFile)));
                Assert.Contains(reportedStatuses, s => s.Contains("多线程下载", StringComparison.Ordinal));
            }
            finally
            {
                TryDeleteFile(tempFile);
            }
        }

        [Fact]
        public async Task DownloadAsync_FallsBackCleanlyWhenServerIgnoresRangeAndReturns200()
        {
            byte[] payload = CreateDeterministicBytes(256 * 1024);
            int requestCount = 0;

            var handler = new DelegateHttpHandler((req, ct) =>
            {
                Interlocked.Increment(ref requestCount);
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                };
                resp.Content.Headers.ContentLength = payload.Length;
                return Task.FromResult(resp);
            });

            string tempFile = Path.Combine(Path.GetTempPath(), $"rollcall_dl_{Guid.NewGuid():N}.bin");
            try
            {
                using var client = new HttpClient(handler);
                ParallelDownloadResult result = await ParallelRangeDownloader.DownloadAsync(
                    client,
                    "https://trusted.example.test/update.zip",
                    tempFile,
                    u => u.StartsWith("https://trusted.example.test/", StringComparison.OrdinalIgnoreCase),
                    progress: null,
                    new ParallelDownloadOptions { MaxConcurrency = 6 },
                    CancellationToken.None);

                Assert.True(result.Ok, result.Error);
                Assert.False(result.UsedParallelRange);
                Assert.Equal(1, result.ThreadsUsed);
                Assert.Equal(1, requestCount);
                Assert.Equal(Sha256Hex(payload), Sha256Hex(await File.ReadAllBytesAsync(tempFile)));
            }
            finally
            {
                TryDeleteFile(tempFile);
            }
        }

        [Fact]
        public async Task DownloadAsync_RecoversFromMidStreamDropAndResumesExactTail()
        {
            byte[] payload = CreateDeterministicBytes(300 * 1024);
            int droppedOffset = -1;
            var requestedRanges = new ConcurrentQueue<long>();

            var handler = new DelegateHttpHandler((req, ct) =>
            {
                RangeItemHeaderValue rangeItem = Assert.Single(req.Headers.Range.Ranges);
                long from = rangeItem.From ?? 0L;
                long to = Math.Min(payload.Length - 1L, rangeItem.To ?? (payload.Length - 1L));
                requestedRanges.Enqueue(from);

                // Force a premature mid-stream EOF on the very first non-probe chunk request.
                if (from > 0 && Interlocked.CompareExchange(ref droppedOffset, (int)from, -1) == -1)
                {
                    int fullLen = (int)(to - from + 1);
                    int partialLen = Math.Max(1, fullLen / 3);
                    var stream = new TruncatedErrorStream(payload, (int)from, partialLen, throwOnEof: true);
                    var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        Content = new StreamContent(stream)
                    };
                    resp.Content.Headers.ContentLength = fullLen;
                    resp.Content.Headers.TryAddWithoutValidation("Content-Range", $"bytes {from}-{to}/{payload.Length}");
                    return Task.FromResult(resp);
                }

                return Task.FromResult(BuildRangeResponse(payload, from, to, etag: "\"etag-retry\""));
            });

            string tempFile = Path.Combine(Path.GetTempPath(), $"rollcall_dl_{Guid.NewGuid():N}.bin");
            try
            {
                using var client = new HttpClient(handler);
                var options = new ParallelDownloadOptions
                {
                    MaxConcurrency = 3,
                    MinParallelBytes = 128 * 1024,
                    ProbeChunkBytes = 64 * 1024,
                    MinChunkBytes = 64 * 1024,
                    MaxChunkBytes = 64 * 1024,
                    MaxChunkRetries = 3
                };

                ParallelDownloadResult result = await ParallelRangeDownloader.DownloadAsync(
                    client,
                    "https://trusted.example.test/retry.exe",
                    tempFile,
                    u => u.StartsWith("https://trusted.example.test/", StringComparison.OrdinalIgnoreCase),
                    progress: null,
                    options,
                    CancellationToken.None);

                Assert.True(result.Ok, result.Error);
                Assert.True(droppedOffset > 0);
                Assert.Equal(Sha256Hex(payload), Sha256Hex(await File.ReadAllBytesAsync(tempFile)));
                // Confirm follow-up resumed past droppedOffset instead of restarting at byte 0 of that chunk.
                Assert.Contains(requestedRanges, start => start > droppedOffset && start < droppedOffset + (64 * 1024));
            }
            finally
            {
                TryDeleteFile(tempFile);
            }
        }

        [Fact]
        public async Task DownloadAsync_RejectsUntrustedRedirectAndMismatchedETagAndOversize()
        {
            byte[] payload = CreateDeterministicBytes(256 * 1024);

            // 1. Untrusted redirect hop blocked
            var untrustedRedirectHandler = new DelegateHttpHandler((req, ct) =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Redirect);
                resp.Headers.Location = new Uri("https://evil.untrusted.test/drop.exe");
                return Task.FromResult(resp);
            });

            string path1 = Path.Combine(Path.GetTempPath(), $"rollcall_dl_{Guid.NewGuid():N}.bin");
            try
            {
                using var client1 = new HttpClient(untrustedRedirectHandler);
                ParallelDownloadResult r1 = await ParallelRangeDownloader.DownloadAsync(
                    client1,
                    "https://trusted.example.test/start.exe",
                    path1,
                    u => u.StartsWith("https://trusted.example.test/", StringComparison.OrdinalIgnoreCase));
                Assert.False(r1.Ok);
                Assert.False(File.Exists(path1));
            }
            finally
            {
                TryDeleteFile(path1);
            }

            // 2. ETag mismatch between probe and subsequent chunk
            var etagMismatchHandler = new DelegateHttpHandler((req, ct) =>
            {
                RangeItemHeaderValue rangeItem = Assert.Single(req.Headers.Range.Ranges);
                long from = rangeItem.From ?? 0L;
                long to = Math.Min(payload.Length - 1L, rangeItem.To ?? (payload.Length - 1L));
                string tag = from == 0 ? "\"v1\"" : "\"v2-tampered\"";
                return Task.FromResult(BuildRangeResponse(payload, from, to, tag));
            });

            string path2 = Path.Combine(Path.GetTempPath(), $"rollcall_dl_{Guid.NewGuid():N}.bin");
            try
            {
                using var client2 = new HttpClient(etagMismatchHandler);
                ParallelDownloadResult r2 = await ParallelRangeDownloader.DownloadAsync(
                    client2,
                    "https://trusted.example.test/tampered.exe",
                    path2,
                    u => u.StartsWith("https://trusted.example.test/", StringComparison.OrdinalIgnoreCase),
                    progress: null,
                    new ParallelDownloadOptions
                    {
                        MaxConcurrency = 4,
                        MinParallelBytes = 128 * 1024,
                        ProbeChunkBytes = 64 * 1024,
                        MinChunkBytes = 64 * 1024,
                        MaxChunkBytes = 64 * 1024
                    });
                Assert.False(r2.Ok);
                Assert.False(File.Exists(path2));
            }
            finally
            {
                TryDeleteFile(path2);
            }

            // 3. Total size exceeds MaxDownloadBytes
            var oversizeHandler = new DelegateHttpHandler((req, ct) =>
                Task.FromResult(BuildRangeResponse(payload, 0, 64 * 1024 - 1, "\"big\"")));

            string path3 = Path.Combine(Path.GetTempPath(), $"rollcall_dl_{Guid.NewGuid():N}.bin");
            try
            {
                using var client3 = new HttpClient(oversizeHandler);
                ParallelDownloadResult r3 = await ParallelRangeDownloader.DownloadAsync(
                    client3,
                    "https://trusted.example.test/huge.exe",
                    path3,
                    u => u.StartsWith("https://trusted.example.test/", StringComparison.OrdinalIgnoreCase),
                    progress: null,
                    new ParallelDownloadOptions { MaxDownloadBytes = 100 * 1024 });
                Assert.False(r3.Ok);
                Assert.False(File.Exists(path3));
            }
            finally
            {
                TryDeleteFile(path3);
            }
        }

        [Fact]
        public async Task DownloadAsync_LoopbackTcpSocketsHttpHandlerEndToEnd()
        {
            byte[] payload = CreateDeterministicBytes(384 * 1024);
            int redirectHits = 0;
            int cdnRangeHits = 0;

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task acceptLoop = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    TcpClient tcp;
                    try
                    {
                        tcp = await listener.AcceptTcpClientAsync(serverCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch (SocketException)
                    {
                        break;
                    }

                    _ = Task.Run(async () =>
                    {
                        using (tcp)
                        using (NetworkStream stream = tcp.GetStream())
                        using (var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true))
                        {
                            string requestLine = await reader.ReadLineAsync();
                            if (string.IsNullOrEmpty(requestLine))
                            {
                                return;
                            }

                            string[] parts = requestLine.Split(' ');
                            string path = parts.Length >= 2 ? parts[1] : "/";
                            string rangeHeader = null;
                            while (true)
                            {
                                string line = await reader.ReadLineAsync();
                                if (string.IsNullOrEmpty(line))
                                {
                                    break;
                                }

                                if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                                {
                                    rangeHeader = line.Substring(6).Trim();
                                }
                            }

                            if (path == "/release/asset.exe")
                            {
                                Interlocked.Increment(ref redirectHits);
                                byte[] header = Encoding.ASCII.GetBytes(
                                    $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{port}/cdn/asset.exe\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                                await stream.WriteAsync(header, 0, header.Length);
                                return;
                            }

                            if (path == "/cdn/asset.exe" && rangeHeader is not null && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                            {
                                Interlocked.Increment(ref cdnRangeHits);
                                string spec = rangeHeader.Substring(6);
                                string[] bounds = spec.Split('-');
                                long from = long.Parse(bounds[0]);
                                long to = Math.Min(payload.Length - 1L, long.Parse(bounds[1]));
                                int len = (int)(to - from + 1);
                                byte[] header = Encoding.ASCII.GetBytes(
                                    $"HTTP/1.1 206 Partial Content\r\n" +
                                    $"Content-Length: {len}\r\n" +
                                    $"Content-Range: bytes {from}-{to}/{payload.Length}\r\n" +
                                    $"ETag: \"loopback-v1\"\r\n" +
                                    $"Connection: close\r\n\r\n");
                                await stream.WriteAsync(header, 0, header.Length);
                                await stream.WriteAsync(payload, (int)from, len);
                                return;
                            }

                            byte[] err = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(err, 0, err.Length);
                        }
                    }, CancellationToken.None);
                }
            }, CancellationToken.None);

            string tempFile = Path.Combine(Path.GetTempPath(), $"rollcall_tcp_{Guid.NewGuid():N}.bin");
            try
            {
                using var socketsHandler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    AutomaticDecompression = DecompressionMethods.None,
                    MaxConnectionsPerServer = 8
                };
                using var client = new HttpClient(socketsHandler);
                var options = new ParallelDownloadOptions
                {
                    MaxConcurrency = 4,
                    MinParallelBytes = 128 * 1024,
                    ProbeChunkBytes = 64 * 1024,
                    MinChunkBytes = 64 * 1024,
                    MaxChunkBytes = 64 * 1024
                };

                string initialUrl = $"http://127.0.0.1:{port}/release/asset.exe";
                ParallelDownloadResult result = await ParallelRangeDownloader.DownloadAsync(
                    client,
                    initialUrl,
                    tempFile,
                    u => u.StartsWith($"http://127.0.0.1:{port}/", StringComparison.Ordinal),
                    progress: null,
                    options,
                    serverCts.Token);

                Assert.True(result.Ok, result.Error);
                Assert.True(result.UsedParallelRange);
                Assert.Equal(1, redirectHits); // Resolved CDN URL cached after probe redirect!
                Assert.True(cdnRangeHits >= 4);
                Assert.Equal(Sha256Hex(payload), Sha256Hex(await File.ReadAllBytesAsync(tempFile)));
            }
            finally
            {
                serverCts.Cancel();
                listener.Stop();
                try { await acceptLoop; } catch { }
                TryDeleteFile(tempFile);
            }
        }

        private static HttpResponseMessage BuildRangeResponse(byte[] payload, long from, long to, string etag)
        {
            int len = (int)(to - from + 1);
            var slice = new byte[len];
            Buffer.BlockCopy(payload, (int)from, slice, 0, len);
            var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(slice)
            };
            resp.Content.Headers.ContentLength = len;
            resp.Content.Headers.TryAddWithoutValidation("Content-Range", $"bytes {from}-{to}/{payload.Length}");
            if (!string.IsNullOrEmpty(etag))
            {
                resp.Headers.ETag = EntityTagHeaderValue.Parse(etag);
            }

            return resp;
        }

        private static byte[] CreateDeterministicBytes(int length)
        {
            var data = new byte[length];
            var rng = new Random(20261230);
            rng.NextBytes(data);
            return data;
        }

        private static string Sha256Hex(byte[] data)
        {
            byte[] hash = SHA256.HashData(data);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }

            return sb.ToString();
        }

        private static void UpdateMax(ref int target, int candidate)
        {
            while (true)
            {
                int current = Volatile.Read(ref target);
                if (candidate <= current)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref target, candidate, current) == current)
                {
                    return;
                }
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }

        private sealed class DelegateHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

            public DelegateHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
            {
                _handler = handler;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                _handler(request, cancellationToken);
        }

        private sealed class TruncatedErrorStream : Stream
        {
            private readonly byte[] _source;
            private readonly int _start;
            private readonly int _yieldLimit;
            private readonly bool _throwOnEof;
            private int _offset;

            public TruncatedErrorStream(byte[] source, int start, int yieldLimit, bool throwOnEof)
            {
                _source = source;
                _start = start;
                _yieldLimit = yieldLimit;
                _throwOnEof = throwOnEof;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => _offset; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int remaining = _yieldLimit - _offset;
                if (remaining <= 0)
                {
                    if (_throwOnEof)
                    {
                        throw new IOException("Simulated abrupt mid-chunk socket reset.");
                    }

                    return ValueTask.FromResult(0);
                }

                int take = Math.Min(buffer.Length, remaining);
                _source.AsSpan(_start + _offset, take).CopyTo(buffer.Span);
                _offset += take;
                return ValueTask.FromResult(take);
            }

            public override int Read(byte[] buffer, int offset, int count) =>
                ReadAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
