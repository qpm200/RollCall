#if NET6_0_OR_GREATER
#nullable enable
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace RollCallCore
{
    public sealed class ParallelDownloadOptions
    {
        public int MaxConcurrency { get; set; } = 6;
        public long MinParallelBytes { get; set; } = 2L * 1024 * 1024;
        public long ProbeChunkBytes { get; set; } = 2L * 1024 * 1024;
        public long MinChunkBytes { get; set; } = 1024L * 1024;
        public long MaxChunkBytes { get; set; } = 4L * 1024 * 1024;
        public long MaxDownloadBytes { get; set; } = 260L * 1024 * 1024;
        public int MaxRedirects { get; set; } = 6;
        public int MaxChunkRetries { get; set; } = 3;
        public TimeSpan ReadIdleTimeout { get; set; } = TimeSpan.FromSeconds(25);
        public double ProgressStart { get; set; } = 0.05;
        public double ProgressSpan { get; set; } = 0.85;
    }

    public sealed class ParallelDownloadResult
    {
        public ParallelDownloadResult(
            bool ok,
            string? error,
            bool usedParallelRange,
            int threadsUsed,
            long bytesDownloaded)
        {
            Ok = ok;
            Error = error;
            UsedParallelRange = usedParallelRange;
            ThreadsUsed = threadsUsed;
            BytesDownloaded = bytesDownloaded;
        }

        public bool Ok { get; }
        public string? Error { get; }
        public bool UsedParallelRange { get; }
        public int ThreadsUsed { get; }
        public long BytesDownloaded { get; }
    }

    /// <summary>
    /// High-speed HTTP Range multi-threaded file downloader with manual trusted redirect walking,
    /// automatic single-stream fallback when servers ignore Range/206, strong ETag consistency checks,
    /// lock-free <see cref="RandomAccess"/> overlapped writes, and per-chunk retry recovery.
    /// </summary>
    public static class ParallelRangeDownloader
    {
        private const int StreamBufferBytes = 65536;

        public static async Task<ParallelDownloadResult> DownloadAsync(
            HttpClient client,
            string initialUrl,
            string destinationPath,
            Func<string, bool> urlValidator,
            IProgress<(double Fraction, string Status)>? progress = null,
            ParallelDownloadOptions? options = null,
            CancellationToken ct = default)
        {
            if (client is null) throw new ArgumentNullException(nameof(client));
            if (urlValidator is null) throw new ArgumentNullException(nameof(urlValidator));
            if (string.IsNullOrWhiteSpace(initialUrl) || !Uri.TryCreate(initialUrl, UriKind.Absolute, out Uri? initialUri))
            {
                return new ParallelDownloadResult(false, "更新包链接格式无效", false, 0, 0);
            }

            if (string.IsNullOrWhiteSpace(destinationPath))
            {
                return new ParallelDownloadResult(false, "下载目标路径无效", false, 0, 0);
            }

            options ??= new ParallelDownloadOptions();
            if (!urlValidator(initialUri.AbsoluteUri))
            {
                return new ParallelDownloadResult(false, "更新包链接不在受信任域名范围内", false, 0, 0);
            }

            string? dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            long probeEnd = Math.Max(0L, options.ProbeChunkBytes - 1L);
            ProbeFetchResult probe = await SendTrustedGetAsync(
                    client,
                    initialUri,
                    urlValidator,
                    options.MaxRedirects,
                    rangeStart: 0L,
                    rangeEnd: probeEnd,
                    ct)
                .ConfigureAwait(false);

            if (probe.BlockedByPolicy)
            {
                probe.Response?.Dispose();
                return new ParallelDownloadResult(false, "重定向被安全策略拦截或次数过多", false, 0, 0);
            }

            HttpResponseMessage? probeResponse = probe.Response;
            if (probeResponse is null)
            {
                return new ParallelDownloadResult(false, "无法建立下载连接", false, 0, 0);
            }

            if (probeResponse.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                probeResponse.Dispose();
                return await DownloadWholeStreamFallbackAsync(
                        client,
                        initialUri,
                        destinationPath,
                        urlValidator,
                        options,
                        progress,
                        ct)
                    .ConfigureAwait(false);
            }

            if (!probeResponse.IsSuccessStatusCode)
            {
                int statusCode = (int)probeResponse.StatusCode;
                probeResponse.Dispose();
                return new ParallelDownloadResult(false, $"下载失败 (HTTP {statusCode})", false, 0, 0);
            }

            if (probeResponse.StatusCode != HttpStatusCode.PartialContent)
            {
                using (probeResponse)
                {
                    return await DrainSequentialResponseAsync(
                            probeResponse,
                            destinationPath,
                            options,
                            progress,
                            ct)
                        .ConfigureAwait(false);
                }
            }

            string? contentRangeHeader = probeResponse.Content.Headers.ContentRange?.ToString();
            if (!UpdateVersionHelper.TryParseContentRange(
                    contentRangeHeader,
                    out long pStart,
                    out long pEnd,
                    out long totalLength) ||
                pStart != 0L)
            {
                probeResponse.Dispose();
                return await DownloadWholeStreamFallbackAsync(
                        client,
                        initialUri,
                        destinationPath,
                        urlValidator,
                        options,
                        progress,
                        ct)
                    .ConfigureAwait(false);
            }

            if (totalLength > options.MaxDownloadBytes)
            {
                probeResponse.Dispose();
                return new ParallelDownloadResult(false, "更新包体积超出安全限制", false, 0, 0);
            }

            string? expectedETag = probeResponse.Headers.ETag is { IsWeak: false } tag
                ? tag.Tag
                : null;

            Uri resolvedUri = probe.FinalUri;
            int plannedConcurrency = UpdateVersionHelper.SelectHttpChunkConcurrency(
                totalLength,
                options.MaxConcurrency,
                options.MinParallelBytes);

            List<DownloadChunkPlan> remainingPlans = pEnd < totalLength - 1L
                ? UpdateVersionHelper.BuildDownloadChunkPlans(
                    pEnd + 1L,
                    totalLength - 1L,
                    maxWorkers: plannedConcurrency,
                    minChunkBytes: options.MinChunkBytes,
                    maxChunkBytes: options.MaxChunkBytes)
                : new List<DownloadChunkPlan>();

            int workerCount = Math.Min(Math.Max(1, plannedConcurrency), 1 + remainingPlans.Count);
            var workQueue = new ConcurrentQueue<DownloadChunkPlan>(remainingPlans);
            var tracker = new ProgressTracker(progress, workerCount, totalLength, options.ProgressStart, options.ProgressSpan);
            tracker.ReportForce();

            using var abortCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Exception? firstError = null;

            void RecordError(Exception ex)
            {
                Interlocked.CompareExchange(ref firstError, ex, null);
                try
                {
                    abortCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            try
            {
                using (SafeFileHandle handle = File.OpenHandle(
                    destinationPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    FileOptions.Asynchronous,
                    preallocationSize: totalLength))
                {
                    var workers = new Task[workerCount];
                    workers[0] = Task.Run(async () =>
                    {
                        try
                        {
                            using (probeResponse)
                            {
                                await DrainProbeAndStealWorkAsync(
                                        client,
                                        initialUri,
                                        resolvedUri,
                                        handle,
                                        probeResponse,
                                        pEnd,
                                        totalLength,
                                        expectedETag,
                                        workQueue,
                                        urlValidator,
                                        options,
                                        tracker,
                                        abortCts.Token)
                                    .ConfigureAwait(false);
                            }
                        }
                        catch (Exception ex)
                        {
                            RecordError(ex);
                        }
                    }, CancellationToken.None);

                    for (int i = 1; i < workerCount; i++)
                    {
                        workers[i] = Task.Run(async () =>
                        {
                            try
                            {
                                await DrainWorkQueueAsync(
                                        client,
                                        initialUri,
                                        resolvedUri,
                                        handle,
                                        totalLength,
                                        expectedETag,
                                        workQueue,
                                        urlValidator,
                                        options,
                                        tracker,
                                        abortCts.Token)
                                    .ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                RecordError(ex);
                            }
                        }, CancellationToken.None);
                    }

                    await Task.WhenAll(workers).ConfigureAwait(false);
                }

                if (ct.IsCancellationRequested)
                {
                    TryDeletePartialFile(destinationPath);
                    ct.ThrowIfCancellationRequested();
                }

                if (firstError is not null)
                {
                    TryDeletePartialFile(destinationPath);
                    return new ParallelDownloadResult(false, FormatErrorMessage(firstError), workerCount > 1, workerCount, tracker.DownloadedBytes);
                }

                if (tracker.DownloadedBytes != totalLength ||
                    !File.Exists(destinationPath) ||
                    new FileInfo(destinationPath).Length != totalLength)
                {
                    TryDeletePartialFile(destinationPath);
                    return new ParallelDownloadResult(false, "下载文件长度校验失败，已清理重试", workerCount > 1, workerCount, tracker.DownloadedBytes);
                }

                progress?.Report((options.ProgressStart + options.ProgressSpan, "下载完成"));
                return new ParallelDownloadResult(true, null, workerCount > 1, workerCount, totalLength);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                TryDeletePartialFile(destinationPath);
                throw;
            }
            catch (Exception ex)
            {
                TryDeletePartialFile(destinationPath);
                return new ParallelDownloadResult(false, FormatErrorMessage(ex), workerCount > 1, workerCount, tracker.DownloadedBytes);
            }
        }

        private static async Task DrainProbeAndStealWorkAsync(
            HttpClient client,
            Uri initialUri,
            Uri resolvedUri,
            SafeFileHandle handle,
            HttpResponseMessage probeResponse,
            long probeEnd,
            long totalLength,
            string? expectedETag,
            ConcurrentQueue<DownloadChunkPlan> workQueue,
            Func<string, bool> urlValidator,
            ParallelDownloadOptions options,
            ProgressTracker tracker,
            CancellationToken ct)
        {
            (long probeWritten, Exception? probeError) = await WriteStreamSegmentAsync(
                    probeResponse,
                    handle,
                    writeOffset: 0L,
                    expectedBytes: probeEnd + 1L,
                    options.ReadIdleTimeout,
                    tracker,
                    ct)
                .ConfigureAwait(false);

            if (probeWritten <= probeEnd)
            {
                if (probeError is not null && options.MaxChunkRetries <= 0)
                {
                    throw probeError;
                }

                var remainingProbePlan = new DownloadChunkPlan(0, probeWritten, probeEnd);
                resolvedUri = await DownloadChunkWithRetryAsync(
                        client,
                        initialUri,
                        resolvedUri,
                        handle,
                        remainingProbePlan,
                        totalLength,
                        expectedETag,
                        urlValidator,
                        options,
                        tracker,
                        ct)
                    .ConfigureAwait(false);
            }

            await DrainWorkQueueAsync(
                    client,
                    initialUri,
                    resolvedUri,
                    handle,
                    totalLength,
                    expectedETag,
                    workQueue,
                    urlValidator,
                    options,
                    tracker,
                    ct)
                .ConfigureAwait(false);
        }

        private static async Task DrainWorkQueueAsync(
            HttpClient client,
            Uri initialUri,
            Uri resolvedUri,
            SafeFileHandle handle,
            long totalLength,
            string? expectedETag,
            ConcurrentQueue<DownloadChunkPlan> workQueue,
            Func<string, bool> urlValidator,
            ParallelDownloadOptions options,
            ProgressTracker tracker,
            CancellationToken ct)
        {
            Uri activeUri = resolvedUri;
            while (!ct.IsCancellationRequested && workQueue.TryDequeue(out DownloadChunkPlan plan))
            {
                activeUri = await DownloadChunkWithRetryAsync(
                        client,
                        initialUri,
                        activeUri,
                        handle,
                        plan,
                        totalLength,
                        expectedETag,
                        urlValidator,
                        options,
                        tracker,
                        ct)
                    .ConfigureAwait(false);
            }
        }

        private static async Task<Uri> DownloadChunkWithRetryAsync(
            HttpClient client,
            Uri initialUri,
            Uri preferredUri,
            SafeFileHandle handle,
            DownloadChunkPlan plan,
            long totalLength,
            string? expectedETag,
            Func<string, bool> urlValidator,
            ParallelDownloadOptions options,
            ProgressTracker tracker,
            CancellationToken ct)
        {
            long cursor = plan.Start;
            long targetEnd = plan.End;
            Uri activeUri = preferredUri;
            int failures = 0;
            int subSegments = 0;

            while (cursor <= targetEnd)
            {
                ct.ThrowIfCancellationRequested();

                ProbeFetchResult fetch;
                try
                {
                    fetch = await SendTrustedGetAsync(
                            client,
                            activeUri,
                            urlValidator,
                            options.MaxRedirects,
                            cursor,
                            targetEnd,
                            ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (IsRetryableChunkException(ex, ct) && failures < options.MaxChunkRetries)
                {
                    failures++;
                    activeUri = initialUri;
                    await DelayBackoffAsync(failures, ct).ConfigureAwait(false);
                    continue;
                }

                if (fetch.BlockedByPolicy)
                {
                    fetch.Response?.Dispose();
                    throw new InvalidOperationException("重定向被安全策略拦截或次数过多");
                }

                using HttpResponseMessage? response = fetch.Response;
                if (response is null)
                {
                    throw new InvalidOperationException("无法建立分片下载连接");
                }

                activeUri = fetch.FinalUri;

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Gone
                    && activeUri != initialUri
                    && failures < options.MaxChunkRetries)
                {
                    failures++;
                    activeUri = initialUri;
                    await DelayBackoffAsync(failures, ct).ConfigureAwait(false);
                    continue;
                }

                if (response.StatusCode != HttpStatusCode.PartialContent)
                {
                    int code = (int)response.StatusCode;
                    if (IsRetryableStatusCode(response.StatusCode) && failures < options.MaxChunkRetries)
                    {
                        failures++;
                        activeUri = initialUri;
                        await DelayBackoffAsync(failures, ct).ConfigureAwait(false);
                        continue;
                    }

                    throw new InvalidDataException($"分片请求未返回 206 Partial Content (HTTP {code})");
                }

                string? contentRangeHeader = response.Content.Headers.ContentRange?.ToString();
                if (!UpdateVersionHelper.TryParseContentRange(
                        contentRangeHeader,
                        out long respStart,
                        out long respEnd,
                        out long respTotal) ||
                    respStart != cursor ||
                    respEnd > targetEnd ||
                    respTotal != totalLength)
                {
                    throw new InvalidDataException($"分片 Content-Range 校验异常 ({contentRangeHeader ?? "<null>"})");
                }

                if (expectedETag is not null &&
                    response.Headers.ETag is { IsWeak: false } respTag &&
                    !string.Equals(expectedETag, respTag.Tag, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("更新包在下载过程中内容发生变化，已中止更新");
                }

                long segmentExpected = respEnd - respStart + 1L;
                (long segmentWritten, Exception? segmentError) = await WriteStreamSegmentAsync(
                        response,
                        handle,
                        writeOffset: cursor,
                        expectedBytes: segmentExpected,
                        options.ReadIdleTimeout,
                        tracker,
                        ct)
                    .ConfigureAwait(false);

                cursor += segmentWritten;
                if (segmentError is not null || segmentWritten < segmentExpected)
                {
                    if (failures >= options.MaxChunkRetries)
                    {
                        throw segmentError ?? new IOException($"分片读取提前中断 ({segmentWritten}/{segmentExpected})");
                    }

                    failures++;
                    if (failures >= 2)
                    {
                        activeUri = initialUri;
                    }

                    await DelayBackoffAsync(failures, ct).ConfigureAwait(false);
                    continue;
                }

                if (cursor <= targetEnd)
                {
                    subSegments++;
                    if (subSegments > 64)
                    {
                        throw new InvalidDataException("分片分段过多，无法完成传输");
                    }
                }
            }

            return activeUri;
        }

        private static async Task<(long Written, Exception? RetryableError)> WriteStreamSegmentAsync(
            HttpResponseMessage response,
            SafeFileHandle handle,
            long writeOffset,
            long expectedBytes,
            TimeSpan idleTimeout,
            ProgressTracker tracker,
            CancellationToken ct)
        {
            long writtenTotal = 0;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(StreamBufferBytes);
            using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

            try
            {
                await using Stream netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                while (writtenTotal < expectedBytes)
                {
                    int remainingCapacity = (int)Math.Min(buffer.Length, expectedBytes - writtenTotal);
                    idleCts.CancelAfter(idleTimeout);

                    int read;
                    try
                    {
                        read = await netStream.ReadAsync(buffer.AsMemory(0, remainingCapacity), idleCts.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested && idleCts.IsCancellationRequested)
                    {
                        return (writtenTotal, new TimeoutException("下载连接读取超时"));
                    }
                    catch (Exception ex) when (IsRetryableChunkException(ex, ct))
                    {
                        return (writtenTotal, ex);
                    }

                    if (read <= 0)
                    {
                        break;
                    }

                    await RandomAccess.WriteAsync(
                            handle,
                            buffer.AsMemory(0, read),
                            writeOffset + writtenTotal,
                            ct)
                        .ConfigureAwait(false);

                    writtenTotal += read;
                    tracker.AddBytes(read);
                }

                if (writtenTotal == expectedBytes)
                {
                    // Ensure server did not stream extra unrequested bytes beyond Content-Range.
                    idleCts.CancelAfter(idleTimeout);
                    try
                    {
                        int extra = await netStream.ReadAsync(buffer.AsMemory(0, 1), idleCts.Token)
                            .ConfigureAwait(false);
                        if (extra > 0)
                        {
                            throw new InvalidDataException("服务器返回分片数据超出预期长度");
                        }
                    }
                    catch (Exception ex) when (ex is not InvalidDataException && !ct.IsCancellationRequested)
                    {
                        // Timeout or stream close glitch after exact expectedBytes does not invalidate already-verified chunk.
                    }
                }
            }
            catch (Exception ex) when (IsRetryableChunkException(ex, ct))
            {
                return (writtenTotal, ex);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            return (writtenTotal, null);
        }

        private static async Task<ParallelDownloadResult> DownloadWholeStreamFallbackAsync(
            HttpClient client,
            Uri initialUri,
            string destinationPath,
            Func<string, bool> urlValidator,
            ParallelDownloadOptions options,
            IProgress<(double Fraction, string Status)>? progress,
            CancellationToken ct)
        {
            ProbeFetchResult fetch = await SendTrustedGetAsync(
                    client,
                    initialUri,
                    urlValidator,
                    options.MaxRedirects,
                    rangeStart: null,
                    rangeEnd: null,
                    ct)
                .ConfigureAwait(false);

            if (fetch.BlockedByPolicy)
            {
                fetch.Response?.Dispose();
                return new ParallelDownloadResult(false, "重定向被安全策略拦截或次数过多", false, 0, 0);
            }

            using HttpResponseMessage? response = fetch.Response;
            if (response is null)
            {
                return new ParallelDownloadResult(false, "无法建立下载连接", false, 0, 0);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ParallelDownloadResult(false, $"下载失败 (HTTP {(int)response.StatusCode})", false, 0, 0);
            }

            return await DrainSequentialResponseAsync(response, destinationPath, options, progress, ct)
                .ConfigureAwait(false);
        }

        private static async Task<ParallelDownloadResult> DrainSequentialResponseAsync(
            HttpResponseMessage response,
            string destinationPath,
            ParallelDownloadOptions options,
            IProgress<(double Fraction, string Status)>? progress,
            CancellationToken ct)
        {
            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value > options.MaxDownloadBytes)
            {
                return new ParallelDownloadResult(false, "更新包体积超出安全限制", false, 1, 0);
            }

            var tracker = new ProgressTracker(progress, threadCount: 1, contentLength, options.ProgressStart, options.ProgressSpan);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(StreamBufferBytes);
            using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            long totalRead = 0;

            try
            {
                await using Stream netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using (var fileStream = new FileStream(
                    destinationPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    StreamBufferBytes,
                    useAsync: true))
                {
                    while (true)
                    {
                        idleCts.CancelAfter(options.ReadIdleTimeout);
                        int read;
                        try
                        {
                            read = await netStream.ReadAsync(buffer.AsMemory(0, buffer.Length), idleCts.Token)
                                .ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested && idleCts.IsCancellationRequested)
                        {
                            TryDeletePartialFile(destinationPath);
                            return new ParallelDownloadResult(false, "下载连接读取超时", false, 1, totalRead);
                        }

                        if (read <= 0)
                        {
                            break;
                        }

                        totalRead += read;
                        if (totalRead > options.MaxDownloadBytes)
                        {
                            await fileStream.DisposeAsync().ConfigureAwait(false);
                            TryDeletePartialFile(destinationPath);
                            return new ParallelDownloadResult(false, "更新包体积超出安全限制", false, 1, totalRead);
                        }

                        await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        tracker.AddBytes(read);
                    }

                    await fileStream.FlushAsync(ct).ConfigureAwait(false);
                }

                if (contentLength.HasValue && totalRead != contentLength.Value)
                {
                    TryDeletePartialFile(destinationPath);
                    return new ParallelDownloadResult(false, "下载未完成：连接提前中断", false, 1, totalRead);
                }

                progress?.Report((options.ProgressStart + options.ProgressSpan, "下载完成"));
                return new ParallelDownloadResult(true, null, false, 1, totalRead);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                TryDeletePartialFile(destinationPath);
                throw;
            }
            catch (Exception ex)
            {
                TryDeletePartialFile(destinationPath);
                return new ParallelDownloadResult(false, FormatErrorMessage(ex), false, 1, totalRead);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private readonly struct ProbeFetchResult
        {
            public ProbeFetchResult(HttpResponseMessage? response, Uri finalUri, bool blockedByPolicy)
            {
                Response = response;
                FinalUri = finalUri;
                BlockedByPolicy = blockedByPolicy;
            }

            public HttpResponseMessage? Response { get; }
            public Uri FinalUri { get; }
            public bool BlockedByPolicy { get; }
        }

        private static async Task<ProbeFetchResult> SendTrustedGetAsync(
            HttpClient client,
            Uri initialUri,
            Func<string, bool> urlValidator,
            int maxRedirects,
            long? rangeStart,
            long? rangeEnd,
            CancellationToken ct)
        {
            Uri current = initialUri;
            for (int hop = 0; hop <= maxRedirects; hop++)
            {
                if (!urlValidator(current.AbsoluteUri))
                {
                    return new ProbeFetchResult(null, current, blockedByPolicy: true);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                if (rangeStart.HasValue)
                {
                    request.Headers.Range = new RangeHeaderValue(rangeStart.Value, rangeEnd);
                }

                HttpResponseMessage response = await client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);

                if ((int)response.StatusCode is >= 300 and <= 399 && response.Headers.Location is Uri nextLoc)
                {
                    response.Dispose();
                    if (hop == maxRedirects)
                    {
                        return new ProbeFetchResult(null, current, blockedByPolicy: true);
                    }

                    current = nextLoc.IsAbsoluteUri ? nextLoc : new Uri(current, nextLoc);
                    continue;
                }

                return new ProbeFetchResult(response, current, blockedByPolicy: false);
            }

            return new ProbeFetchResult(null, current, blockedByPolicy: true);
        }

        private static bool IsRetryableChunkException(Exception ex, CancellationToken outerCt)
        {
            if (outerCt.IsCancellationRequested)
            {
                return false;
            }

            return ex is IOException
                or HttpRequestException
                or TimeoutException
                or TaskCanceledException;
        }

        private static bool IsRetryableStatusCode(HttpStatusCode code)
        {
            int status = (int)code;
            return status == 408 || status == 429 || (status >= 500 && status <= 599);
        }

        private static Task DelayBackoffAsync(int attempt, CancellationToken ct)
        {
            int ms = attempt switch
            {
                <= 1 => 200,
                2 => 500,
                _ => 1000
            };
            return Task.Delay(ms, ct);
        }

        private static string FormatErrorMessage(Exception ex) =>
            string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;

        private static void TryDeletePartialFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                // Best-effort temp cleanup after handle closure.
            }
        }

        private sealed class ProgressTracker
        {
            private readonly IProgress<(double Fraction, string Status)>? _progress;
            private readonly int _threadCount;
            private readonly long? _totalBytes;
            private readonly double _progressStart;
            private readonly double _progressSpan;
            private readonly object _lock = new();
            private readonly Stopwatch _sampleWatch = Stopwatch.StartNew();
            private long _downloadedBytes;
            private long _lastSampleBytes;
            private long _lastSampleMs;
            private long _lastReportMs = -80;
            private double _smoothedBytesPerSec;

            public ProgressTracker(
                IProgress<(double Fraction, string Status)>? progress,
                int threadCount,
                long? totalBytes,
                double progressStart,
                double progressSpan)
            {
                _progress = progress;
                _threadCount = Math.Max(1, threadCount);
                _totalBytes = totalBytes;
                _progressStart = progressStart;
                _progressSpan = progressSpan;
            }

            public long DownloadedBytes => Interlocked.Read(ref _downloadedBytes);

            public void AddBytes(int delta)
            {
                long current = Interlocked.Add(ref _downloadedBytes, delta);
                if (_progress is null)
                {
                    return;
                }

                long nowMs = _sampleWatch.ElapsedMilliseconds;
                if (nowMs - Volatile.Read(ref _lastReportMs) < 80)
                {
                    return;
                }

                EmitLocked(current, nowMs);
            }

            public void ReportForce()
            {
                if (_progress is null)
                {
                    return;
                }

                EmitLocked(Interlocked.Read(ref _downloadedBytes), _sampleWatch.ElapsedMilliseconds);
            }

            private void EmitLocked(long current, long nowMs)
            {
                double frac;
                string status;
                lock (_lock)
                {
                    if (nowMs - _lastReportMs < 80 && current > 0)
                    {
                        return;
                    }

                    long dtMs = nowMs - _lastSampleMs;
                    if (dtMs >= 200)
                    {
                        long dBytes = Math.Max(0L, current - _lastSampleBytes);
                        double instantRate = dBytes * 1000.0 / dtMs;
                        _smoothedBytesPerSec = _smoothedBytesPerSec <= 0.0
                            ? instantRate
                            : (_smoothedBytesPerSec * 0.65) + (instantRate * 0.35);
                        _lastSampleBytes = current;
                        _lastSampleMs = nowMs;
                    }

                    _lastReportMs = nowMs;
                    if (_totalBytes.HasValue && _totalBytes.Value > 0)
                    {
                        double rawFrac = Math.Clamp((double)current / _totalBytes.Value, 0.0, 1.0);
                        frac = _progressStart + (rawFrac * _progressSpan);
                    }
                    else
                    {
                        frac = 0.45;
                    }

                    status = UpdateVersionHelper.FormatDownloadProgressStatus(
                        _threadCount,
                        current,
                        _totalBytes,
                        _smoothedBytesPerSec);
                }

                _progress!.Report((frac, status));
            }
        }
    }
}
#endif
