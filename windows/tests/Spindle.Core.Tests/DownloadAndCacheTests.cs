using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Spindle.Core.Cache;
using Spindle.Core.Models;
using Spindle.Core.Network;
using Spindle.Core.Settings;
using Xunit;

namespace Spindle.Core.Tests;

public sealed class DownloadAndCacheTests
{
    private static string MakeTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"spindle-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 6000, int pollMs = 15)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(pollMs);
        }
        return condition();
    }

    // MARK: - Mock HTTP Handlers

    private sealed class RangePayloadHandler : HttpMessageHandler
    {
        private readonly byte[] _payload;
        private readonly bool _abortMidStream;
        private int _requestCount;

        public int RequestCount => Volatile.Read(ref _requestCount);

        public RangePayloadHandler(byte[] payload, bool abortMidStream = false)
        {
            _payload = payload;
            _abortMidStream = abortMidStream;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);

            if (_abortMidStream)
            {
                var failingStream = new FailingAfterHalfStream(_payload);
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(failingStream)
                };
                resp.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/flac");
                resp.Content.Headers.ContentLength = _payload.Length;
                resp.Headers.AcceptRanges.Add("bytes");
                return Task.FromResult(resp);
            }

            string? rangeRaw = null;
            if (request.Headers.TryGetValues("Range", out var values))
            {
                rangeRaw = values.FirstOrDefault();
            }

            if (!string.IsNullOrWhiteSpace(rangeRaw))
            {
                var parsed = StreamCacheProxy.ParseByteRange(rangeRaw, _payload.Length);
                if (parsed is { } r)
                {
                    var sliceLen = (int)(r.End - r.Start + 1);
                    var slice = new byte[sliceLen];
                    Buffer.BlockCopy(_payload, (int)r.Start, slice, 0, sliceLen);

                    var resp206 = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        Content = new ByteArrayContent(slice)
                    };
                    resp206.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/flac");
                    resp206.Content.Headers.ContentRange = new ContentRangeHeaderValue(r.Start, r.End, _payload.Length);
                    resp206.Content.Headers.ContentLength = sliceLen;
                    resp206.Headers.AcceptRanges.Add("bytes");
                    return Task.FromResult(resp206);
                }
            }

            var resp200 = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_payload)
            };
            resp200.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/flac");
            resp200.Content.Headers.ContentLength = _payload.Length;
            resp200.Headers.AcceptRanges.Add("bytes");
            return Task.FromResult(resp200);
        }
    }

    private sealed class FailingAfterHalfStream(byte[] payload) : Stream
    {
        private int _pos;
        private readonly int _failAt = Math.Max(1, payload.Length / 2);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => payload.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= _failAt)
                throw new IOException("Simulated upstream disconnect");
            var toCopy = Math.Min(count, _failAt - _pos);
            Buffer.BlockCopy(payload, _pos, buffer, offset, toCopy);
            _pos += toCopy;
            return toCopy;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos >= _failAt)
                throw new IOException("Simulated upstream disconnect");
            var toCopy = Math.Min(buffer.Length, _failAt - _pos);
            payload.AsSpan(_pos, toCopy).CopyTo(buffer.Span);
            _pos += toCopy;
            return ValueTask.FromResult(toCopy);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class MockBehavior
    {
        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;
        public IReadOnlyList<byte[]> Chunks { get; init; } = [Enumerable.Repeat((byte)0xAB, 4096).ToArray()];
        public int ChunkDelayMs { get; init; }
        public bool HoldBeforeFinish { get; init; }
    }

    private sealed class MockDownloadHandler : HttpMessageHandler
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<string, MockBehavior> _behaviors = new(StringComparer.Ordinal);
        private MockBehavior _default = new();
        private readonly Dictionary<string, TaskCompletionSource<bool>> _holds = new(StringComparer.Ordinal);
        private int _active;
        private int _peak;
        private int _totalRequests;

        public int PeakConcurrency { get { lock (_lock) return _peak; } }
        public int TotalRequests { get { lock (_lock) return _totalRequests; } }

        public void SetDefault(MockBehavior b) { lock (_lock) _default = b; }
        public void SetBehavior(string pathContains, MockBehavior b) { lock (_lock) _behaviors[pathContains] = b; }

        public void ReleaseHolds(string? pathContains = null)
        {
            List<TaskCompletionSource<bool>> toRelease = [];
            lock (_lock)
            {
                foreach (var key in _holds.Keys.ToList())
                {
                    if (pathContains is null || key.Contains(pathContains, StringComparison.Ordinal))
                    {
                        toRelease.Add(_holds[key]);
                        _holds.Remove(key);
                    }
                }
            }
            foreach (var tcs in toRelease) tcs.TrySetResult(true);
        }

        private MockBehavior Match(Uri uri)
        {
            var s = uri.AbsoluteUri;
            lock (_lock)
            {
                foreach (var (needle, b) in _behaviors)
                {
                    if (s.Contains(needle, StringComparison.Ordinal)) return b;
                }
                return _default;
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!;
            var behavior = Match(url);

            lock (_lock)
            {
                _totalRequests++;
                _active++;
                if (_active > _peak) _peak = _active;
            }

            TaskCompletionSource<bool>? holdTcs = null;
            if (behavior.HoldBeforeFinish)
            {
                holdTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_lock)
                {
                    _holds[url.AbsoluteUri] = holdTcs;
                }
            }

            var totalLen = behavior.Chunks.Sum(c => (long)c.Length);
            var stream = new ControlledChunkStream(
                behavior.Chunks,
                behavior.ChunkDelayMs,
                holdTcs,
                onDisposed: () =>
                {
                    lock (_lock)
                    {
                        _active = Math.Max(0, _active - 1);
                    }
                });

            var resp = new HttpResponseMessage(behavior.StatusCode)
            {
                Content = new StreamContent(stream)
            };
            resp.Content.Headers.ContentLength = totalLen;
            return Task.FromResult(resp);
        }
    }

    private sealed class ControlledChunkStream(
        IReadOnlyList<byte[]> chunks,
        int chunkDelayMs,
        TaskCompletionSource<bool>? holdTcs,
        Action onDisposed) : Stream
    {
        private int _chunkIdx;
        private int _chunkOffset;
        private bool _disposed;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => chunks.Sum(c => (long)c.Length);
        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_chunkIdx < chunks.Count)
            {
                var cur = chunks[_chunkIdx];
                if (_chunkOffset == 0 && chunkDelayMs > 0)
                {
                    await Task.Delay(chunkDelayMs, cancellationToken).ConfigureAwait(false);
                }

                var remaining = cur.Length - _chunkOffset;
                var toCopy = Math.Min(buffer.Length, remaining);
                cur.AsSpan(_chunkOffset, toCopy).CopyTo(buffer.Span);
                _chunkOffset += toCopy;
                if (_chunkOffset >= cur.Length)
                {
                    _chunkIdx++;
                    _chunkOffset = 0;
                }
                return toCopy;
            }

            if (holdTcs is not null)
            {
                await holdTcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                onDisposed();
            }
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // MARK: - StreamCacheProxy Tests

    [Fact]
    public async Task StreamCacheProxy_SingleStreamFullFetchCachesAtomicallyAndServesRangeFromCache()
    {
        // Range & Content-Range parsers
        Assert.Equal((0L, 9L), StreamCacheProxy.ParseByteRange("bytes=0-9", 100));
        Assert.Equal((50L, 99L), StreamCacheProxy.ParseByteRange("bytes=50-", 100));
        Assert.Equal((90L, 99L), StreamCacheProxy.ParseByteRange("bytes=-10", 100));
        Assert.Null(StreamCacheProxy.ParseByteRange("bytes=200-300", 100));

        var cr = StreamCacheProxy.ParseContentRange("bytes 0-99/100");
        Assert.Equal((0L, 99L, 100L), cr);
        Assert.Null(StreamCacheProxy.ParseContentRange("bytes */100"));

        var payload = Enumerable.Range(0, 8192).Select(i => (byte)(i % 251)).ToArray();
        using var upstreamHandler = new RangePayloadHandler(payload);
        using var proxy = new StreamCacheProxy(upstreamHandler);
        Assert.True(proxy.IsRunning);

        var cacheDir = MakeTempDir("proxy-cache");
        try
        {
            var cachedFlag = 0;
            var proxyUrl = proxy.ProxyUrl(
                trackId: "track_proxy_1",
                fileExtension: "flac",
                upstreamUrl: new Uri("http://upstream.test/audio.flac"),
                cacheDir: cacheDir,
                maxCacheBytes: 1024 * 1024,
                onCached: () => Interlocked.Exchange(ref cachedFlag, 1));
            Assert.NotNull(proxyUrl);

            using var client = new HttpClient();

            // 1) Initial full-file Range: bytes=0- fetch -> 206 Partial Content, caches atomically to disk
            using (var req = new HttpRequestMessage(HttpMethod.Get, proxyUrl))
            {
                req.Headers.Range = new RangeHeaderValue(0, null);
                using var resp = await client.SendAsync(req);
                Assert.Equal(HttpStatusCode.PartialContent, resp.StatusCode);
                var data = await resp.Content.ReadAsByteArrayAsync();
                Assert.Equal(payload, data);
            }

            Assert.True(await WaitUntilAsync(() => Volatile.Read(ref cachedFlag) == 1));
            var cachedFile = Path.Combine(cacheDir, "track_proxy_1.flac");
            Assert.True(File.Exists(cachedFile));
            Assert.Equal(payload, await File.ReadAllBytesAsync(cachedFile));
            Assert.Equal(1, upstreamHandler.RequestCount);

            // Ensure no stray .part files remain
            Assert.DoesNotContain(Directory.EnumerateFiles(cacheDir), f => AudioCacheManager.IsPartFileName(Path.GetFileName(f)));

            // 2) Second sub-range request hits local cache without calling upstream
            using (var rangeReq = new HttpRequestMessage(HttpMethod.Get, proxyUrl))
            {
                rangeReq.Headers.Range = new RangeHeaderValue(100, 199);
                using var rangeResp = await client.SendAsync(rangeReq);
                Assert.Equal(HttpStatusCode.PartialContent, rangeResp.StatusCode);
                var slice = await rangeResp.Content.ReadAsByteArrayAsync();
                Assert.Equal(payload[100..200], slice);
            }
            Assert.Equal(1, upstreamHandler.RequestCount);
        }
        finally
        {
            try { Directory.Delete(cacheDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task StreamCacheProxy_PartialOrAbortedFetchDiscardsPartFile()
    {
        var payload = Enumerable.Range(0, 16384).Select(i => (byte)(i % 199)).ToArray();
        var cacheDir = MakeTempDir("proxy-abort");
        try
        {
            // Case 1: Sub-range fetch (bytes=100-499) should NOT cache partial data
            using (var handler1 = new RangePayloadHandler(payload))
            using (var proxy1 = new StreamCacheProxy(handler1))
            using (var client = new HttpClient())
            {
                var url1 = proxy1.ProxyUrl("partial_1", "flac", new Uri("http://upstream.test/p1.flac"), cacheDir, 1024 * 1024)!;
                using var req = new HttpRequestMessage(HttpMethod.Get, url1);
                req.Headers.Range = new RangeHeaderValue(100, 499);
                using var resp = await client.SendAsync(req);
                Assert.Equal(HttpStatusCode.PartialContent, resp.StatusCode);
                var slice = await resp.Content.ReadAsByteArrayAsync();
                Assert.Equal(400, slice.Length);
            }
            Assert.Empty(Directory.EnumerateFiles(cacheDir));

            // Case 2: Aborted upstream stream mid-transfer discards .part and writes no final file
            using (var handler2 = new RangePayloadHandler(payload, abortMidStream: true))
            using (var proxy2 = new StreamCacheProxy(handler2))
            using (var client = new HttpClient())
            {
                var url2 = proxy2.ProxyUrl("aborted_1", "flac", new Uri("http://upstream.test/a1.flac"), cacheDir, 1024 * 1024)!;
                try
                {
                    _ = await client.GetByteArrayAsync(url2);
                }
                catch
                {
                    // Expected: truncated/aborted HTTP response
                }
            }

            Assert.True(await WaitUntilAsync(() => !Directory.EnumerateFiles(cacheDir).Any()));
            Assert.False(File.Exists(Path.Combine(cacheDir, "aborted_1.flac")));
        }
        finally
        {
            try { Directory.Delete(cacheDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void StreamCacheProxy_TrimCache_EvictsLruAndSkipsPartFiles()
    {
        var dir = MakeTempDir("proxy-lru");
        try
        {
            var data = Enumerable.Repeat((byte)0x22, 600 * 1024).ToArray();
            var fOld = Path.Combine(dir, "old.flac");
            var fMid = Path.Combine(dir, "mid.flac");
            var fNew = Path.Combine(dir, "new.flac");
            var fPart = Path.Combine(dir, "active.flac.part.12345678");

            File.WriteAllBytes(fOld, data);
            File.WriteAllBytes(fMid, data);
            File.WriteAllBytes(fNew, data);
            File.WriteAllBytes(fPart, data);

            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(fOld, now.AddSeconds(-300));
            File.SetLastWriteTimeUtc(fMid, now.AddSeconds(-200));
            File.SetLastWriteTimeUtc(fNew, now.AddSeconds(-100));
            File.SetLastWriteTimeUtc(fPart, now.AddSeconds(-999)); // oldest, but .part must be skipped

            // Cap at 1 MiB -> only fNew fits; fOld and fMid evicted; fPart untouched
            StreamCacheProxy.TrimCache(dir, 1024 * 1024);
            Assert.False(File.Exists(fOld));
            Assert.False(File.Exists(fMid));
            Assert.True(File.Exists(fNew));
            Assert.True(File.Exists(fPart));

            // Cap at 0 -> evicts fNew, still leaves .part alone
            StreamCacheProxy.TrimCache(dir, 0);
            Assert.False(File.Exists(fNew));
            Assert.True(File.Exists(fPart));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // MARK: - AudioCacheManager Tests

    [Fact]
    public async Task AudioCacheManager_RestartPersistenceResumeAndLegacyJsonCompat()
    {
        var dir = MakeTempDir("dl-persist");
        try
        {
            var chunk = Enumerable.Repeat((byte)0x33, 8192).ToArray();
            using var handler = new MockDownloadHandler();
            handler.SetDefault(new MockBehavior { StatusCode = HttpStatusCode.OK, Chunks = [chunk, chunk], ChunkDelayMs = 10 });

            var settings = new SettingsStore(dir);
            using var client = new EmbyClient("test-device");
            // Initially logged out: queued tracks stay Queued and persist to downloads.json
            using var manager1 = new AudioCacheManager(
                dir,
                (id, br) => client.StreamUrl(id, br),
                () => client.Session is not null,
                settings,
                httpHandler: handler);

            var preDownloaded = Path.Combine(manager1.DownloadsDirectory, "t0.flac");
            await File.WriteAllBytesAsync(preDownloaded, Enumerable.Repeat((byte)0x11, 1024).ToArray());
            manager1.RefreshIndex();
            Assert.True(manager1.IsDownloaded("t0"));
            Assert.Equal(DownloadStatus.Done, manager1.DownloadStates["t0"]);

            var t1 = new Track { Id = "t1", Name = "Track 1", Container = "flac" };
            var t2 = new Track { Id = "t2", Name = "Track 2", Container = "mp3" };
            manager1.Download([t1, t2]);

            Assert.Equal(DownloadStatus.Queued, manager1.DownloadStates["t1"]);
            Assert.Equal(DownloadStatus.Queued, manager1.DownloadStates["t2"]);
            Assert.Equal(0.0, manager1.ActiveDownloads["t1"]);
            Assert.Equal(0.0, manager1.ActiveDownloads["t2"]);

            var indexPath = Path.Combine(dir, "downloads.json");
            Assert.True(File.Exists(indexPath));

            // Simulate restart: new AudioCacheManager recovers done + queued
            using var manager2 = new AudioCacheManager(
                dir,
                (id, br) => client.StreamUrl(id, br),
                () => client.Session is not null,
                settings,
                httpHandler: handler);

            Assert.Equal(DownloadStatus.Done, manager2.DownloadStates["t0"]);
            Assert.True(manager2.IsDownloaded("t0"));
            Assert.Equal(DownloadStatus.Queued, manager2.DownloadStates["t1"]);
            Assert.Equal(DownloadStatus.Queued, manager2.DownloadStates["t2"]);

            // Sign in and call ResumeDownloads()
            client.Session = new ServerSession("https://dl.test/emby", "u1", "u", "tok");
            manager2.ResumeDownloads();

            Assert.True(await WaitUntilAsync(() =>
                manager2.DownloadStates.GetValueOrDefault("t1") == DownloadStatus.Done &&
                manager2.DownloadStates.GetValueOrDefault("t2") == DownloadStatus.Done));

            Assert.True(manager2.IsDownloaded("t1"));
            Assert.True(manager2.IsDownloaded("t2"));
            Assert.Empty(manager2.ActiveDownloads);
            Assert.Equal("t1.flac", Path.GetFileName(manager2.LocalFilePath(t1)));
            Assert.Equal("t2.mp3", Path.GetFileName(manager2.LocalFilePath(t2)));
            Assert.Equal(1024L + chunk.Length * 4L, manager2.DownloadBytes);

            // Verify downloads.json has all 3 done and empty queued
            using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(indexPath)))
            {
                var done = doc.RootElement.GetProperty("done").EnumerateArray().Select(e => e.GetString()!).ToHashSet();
                var queued = doc.RootElement.GetProperty("queued").GetArrayLength();
                Assert.Equal(new HashSet<string>(["t0", "t1", "t2"]), done);
                Assert.Equal(0, queued);
            }

            // Legacy string-array queued format compatibility
            await File.WriteAllTextAsync(indexPath, """{"done":["t0"],"queued":["t_plain"]}""");
            client.Session = null;
            using var manager3 = new AudioCacheManager(
                dir,
                (id, br) => client.StreamUrl(id, br),
                () => client.Session is not null,
                settings,
                httpHandler: handler);
            Assert.Equal(DownloadStatus.Queued, manager3.DownloadStates["t_plain"]);
            Assert.Equal(0.0, manager3.ActiveDownloads["t_plain"]);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task AudioCacheManager_ControlledConcurrencyMax2AndProgressReporting()
    {
        var dir = MakeTempDir("dl-conc");
        try
        {
            var chunk = Enumerable.Repeat((byte)0x55, 4096).ToArray();
            using var handler = new MockDownloadHandler();
            handler.SetDefault(new MockBehavior
            {
                StatusCode = HttpStatusCode.OK,
                Chunks = Enumerable.Repeat(chunk, 6).ToArray(),
                ChunkDelayMs = 25
            });

            var settings = new SettingsStore(dir);
            using var client = new EmbyClient("test-device")
            {
                Session = new ServerSession("https://conc.test/emby", "u1", "u", "tok")
            };
            using var manager = new AudioCacheManager(
                dir,
                (id, br) => client.StreamUrl(id, br),
                () => client.Session is not null,
                settings,
                maxConcurrentDownloads: 2,
                httpHandler: handler);

            var tracks = Enumerable.Range(1, 5)
                .Select(i => new Track { Id = $"c{i}", Name = $"Track {i}", Container = "flac" })
                .ToList();
            manager.Download(tracks);

            // Immediately: 2 running, 3 queued
            var runningNow = tracks.Count(t => manager.DownloadStates.GetValueOrDefault(t.Id)?.Kind == DownloadStatusKind.Running);
            var queuedNow = tracks.Count(t => manager.DownloadStates.GetValueOrDefault(t.Id)?.Kind == DownloadStatusKind.Queued);
            Assert.Equal(2, runningNow);
            Assert.Equal(3, queuedNow);

            var sawIntermediateProgress = false;
            var allDone = await WaitUntilAsync(() =>
            {
                foreach (var t in tracks)
                {
                    if (manager.DownloadStates.TryGetValue(t.Id, out var st)
                        && st.Kind == DownloadStatusKind.Running
                        && st.Progress > 0.0
                        && st.Progress < 1.0)
                    {
                        sawIntermediateProgress = true;
                    }
                }
                return tracks.All(t => manager.DownloadStates.GetValueOrDefault(t.Id) == DownloadStatus.Done);
            }, timeoutMs: 10000, pollMs: 10);

            Assert.True(allDone);
            Assert.InRange(handler.PeakConcurrency, 1, 2);
            Assert.True(sawIntermediateProgress);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task AudioCacheManager_CancelCleansPartRetryAfterFailureAndBatchRemove()
    {
        var dir = MakeTempDir("dl-cancel");
        try
        {
            var chunk = Enumerable.Repeat((byte)0x77, 4096).ToArray();
            using var handler = new MockDownloadHandler();
            handler.SetBehavior("/Audio/run1/", new MockBehavior { StatusCode = HttpStatusCode.OK, Chunks = [chunk], ChunkDelayMs = 5, HoldBeforeFinish = true });
            handler.SetBehavior("/Audio/run2/", new MockBehavior { StatusCode = HttpStatusCode.OK, Chunks = [chunk], ChunkDelayMs = 5, HoldBeforeFinish = true });
            handler.SetBehavior("/Audio/fail1/", new MockBehavior { StatusCode = HttpStatusCode.InternalServerError, Chunks = [Encoding.UTF8.GetBytes("err")] });
            handler.SetBehavior("/Audio/ok1/", new MockBehavior { StatusCode = HttpStatusCode.OK, Chunks = [chunk] });

            var settings = new SettingsStore(dir);
            using var client = new EmbyClient("test-device")
            {
                Session = new ServerSession("https://cancel.test/emby", "u1", "u", "tok")
            };
            using var manager = new AudioCacheManager(
                dir,
                (id, br) => client.StreamUrl(id, br),
                () => client.Session is not null,
                settings,
                maxConcurrentDownloads: 2,
                httpHandler: handler);

            var run1 = new Track { Id = "run1", Name = "Run 1", Container = "flac" };
            var run2 = new Track { Id = "run2", Name = "Run 2", Container = "flac" };
            var queued1 = new Track { Id = "queued1", Name = "Queued 1", Container = "mp3" };
            var ok1 = new Track { Id = "ok1", Name = "OK 1", Container = "flac" };
            var fail1 = new Track { Id = "fail1", Name = "Fail 1", Container = "flac" };

            // Residual .part file should be cleaned on cancel
            var residualPart = Path.Combine(manager.DownloadsDirectory, "run1.flac.part");
            await File.WriteAllBytesAsync(residualPart, [1, 2, 3]);

            manager.Download([run1, run2, queued1, ok1, fail1]);

            // Cancel queued item
            Assert.Equal(DownloadStatus.Queued, manager.DownloadStates["queued1"]);
            manager.CancelDownload("queued1");
            Assert.False(manager.DownloadStates.ContainsKey("queued1"));
            Assert.False(manager.ActiveDownloads.ContainsKey("queued1"));

            // Cancel running run1 -> cleans .part and frees concurrency slot for ok1 and fail1
            manager.CancelDownload("run1");
            Assert.False(manager.DownloadStates.ContainsKey("run1"));
            Assert.False(manager.ActiveDownloads.ContainsKey("run1"));
            Assert.False(File.Exists(residualPart));

            Assert.True(await WaitUntilAsync(() =>
                manager.DownloadStates.GetValueOrDefault("ok1") == DownloadStatus.Done &&
                manager.DownloadStates.GetValueOrDefault("fail1")?.Kind == DownloadStatusKind.Failed));

            Assert.True(manager.IsDownloaded("ok1"));
            Assert.False(manager.IsDownloaded("fail1"));
            Assert.False(manager.ActiveDownloads.ContainsKey("fail1"));

            // Retry fail1 after server recovers to 200
            handler.SetBehavior("/Audio/fail1/", new MockBehavior { StatusCode = HttpStatusCode.OK, Chunks = [chunk] });
            manager.RetryDownload(fail1);

            Assert.True(await WaitUntilAsync(() =>
                manager.DownloadStates.GetValueOrDefault("fail1") == DownloadStatus.Done));
            Assert.True(manager.IsDownloaded("fail1"));

            // Batch remove running run2 + completed ok1 & fail1
            manager.RemoveDownloads(["run2", "ok1", "fail1"]);
            Assert.Empty(manager.DownloadStates);
            Assert.Empty(manager.DownloadedIds);
            Assert.Empty(manager.ActiveDownloads);
            Assert.Equal(0L, manager.DownloadBytes);
            Assert.Null(manager.LocalFilePath(ok1));
            Assert.Null(manager.LocalFilePath(fail1));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AudioCacheManager_LocalFilePathPrefersDownloadsOverStreamCacheAndTrimStreamCacheNow()
    {
        var dir = MakeTempDir("local-pref");
        try
        {
            var settings = new SettingsStore(dir);
            using var client = new EmbyClient("test-device");
            using var manager = new AudioCacheManager(
                dir,
                (id, br) => client.StreamUrl(id, br),
                () => client.Session is not null,
                settings);

            var track = new Track { Id = "pref1", Name = "Pref Track", Container = "flac" };
            var cachePath = Path.Combine(manager.StreamCacheDirectory, "pref1.flac");
            var downloadPath = Path.Combine(manager.DownloadsDirectory, "pref1.flac");

            // Neither exists -> null
            Assert.Null(manager.LocalFilePath(track));

            // Only stream-cache exists -> returns stream-cache path and refreshes mtime
            File.WriteAllBytes(cachePath, [1, 2, 3]);
            var oldTime = DateTime.UtcNow.AddMinutes(-10);
            File.SetLastWriteTimeUtc(cachePath, oldTime);

            var hitCache = manager.LocalFilePath(track);
            Assert.Equal(cachePath, hitCache);
            Assert.True(File.GetLastWriteTimeUtc(cachePath) > oldTime);

            // Both exist -> prefers downloads over stream-cache
            File.WriteAllBytes(downloadPath, [4, 5, 6, 7]);
            Assert.Equal(downloadPath, manager.LocalFilePath(track));

            // TrimStreamCacheNow LRU + CacheSizeMb == 0
            File.Delete(cachePath);
            var payload = Enumerable.Repeat((byte)0x22, 600 * 1024).ToArray();
            var fOld = Path.Combine(manager.StreamCacheDirectory, "old.flac");
            var fMid = Path.Combine(manager.StreamCacheDirectory, "mid.flac");
            var fNew = Path.Combine(manager.StreamCacheDirectory, "new.flac");
            File.WriteAllBytes(fOld, payload);
            File.WriteAllBytes(fMid, payload);
            File.WriteAllBytes(fNew, payload);

            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(fOld, now.AddSeconds(-300));
            File.SetLastWriteTimeUtc(fMid, now.AddSeconds(-200));
            File.SetLastWriteTimeUtc(fNew, now.AddSeconds(-100));

            manager.RefreshIndex();
            Assert.Equal(3L * 600 * 1024, manager.StreamCacheBytes);

            settings.CacheSizeMb = 1;
            manager.TrimStreamCacheNow();
            Assert.False(File.Exists(fOld));
            Assert.False(File.Exists(fMid));
            Assert.True(File.Exists(fNew));
            Assert.Equal(600L * 1024, manager.StreamCacheBytes);

            settings.CacheSizeMb = 0;
            manager.TrimStreamCacheNow();
            Assert.False(File.Exists(fNew));
            Assert.Equal(0L, manager.StreamCacheBytes);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // MARK: - ArtworkCache Tests

    [Fact]
    public async Task ArtworkCache_Sha256DiskCacheInFlightDedupAndLruTrim()
    {
        var dir = MakeTempDir("art-cache");
        try
        {
            Assert.Equal(300L * 1024 * 1024, ArtworkCache.DefaultMaxDiskCacheBytes);

            var imgBytes = Enumerable.Range(0, 512).Select(i => (byte)(i % 256)).ToArray();
            using var handler = new MockDownloadHandler();
            handler.SetDefault(new MockBehavior { StatusCode = HttpStatusCode.OK, Chunks = [imgBytes], ChunkDelayMs = 40 });

            using var cache = new ArtworkCache(dir, httpHandler: handler);
            Assert.Equal(ArtworkCache.DefaultMaxDiskCacheBytes, cache.MaxDiskCacheBytes);

            var url = new Uri("https://art.test/cover-dedup.png");
            var expectedHex = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri)));
            var expectedPath = Path.Combine(cache.DiskCacheDirectory, $"{expectedHex}.img");

            // In-flight dedup: 6 concurrent requests trigger only 1 upstream HTTP call
            var tasks = Enumerable.Range(0, 6).Select(_ => cache.GetBytesAsync(url)).ToArray();
            var results = await Task.WhenAll(tasks);
            Assert.All(results, r => Assert.Equal(imgBytes, r));
            Assert.Equal(1, handler.TotalRequests);

            Assert.True(cache.TryGetCachedPath(url, out var cachedPath));
            Assert.Equal(expectedPath, cachedPath);
            Assert.True(File.Exists(expectedPath));

            // Subsequent fetch hits disk cache without any upstream request
            var second = await cache.GetBytesAsync(url);
            Assert.Equal(imgBytes, second);
            Assert.Equal(1, handler.TotalRequests);

            // LRU TrimDiskCache: populate A (oldest), B (middle), C (newest)
            cache.ClearCache();
            var urlA = new Uri("https://art.test/a.png");
            var urlB = new Uri("https://art.test/b.png");
            var urlC = new Uri("https://art.test/c.png");

            string DiskPathFor(Uri u) => Path.Combine(
                cache.DiskCacheDirectory,
                $"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(u.AbsoluteUri)))}.img");

            var bytesA = Enumerable.Repeat((byte)0x10, 300).ToArray();
            var bytesB = Enumerable.Repeat((byte)0x20, 300).ToArray();
            var bytesC = Enumerable.Repeat((byte)0x30, 300).ToArray();

            var fileA = DiskPathFor(urlA);
            var fileB = DiskPathFor(urlB);
            var fileC = DiskPathFor(urlC);
            await File.WriteAllBytesAsync(fileA, bytesA);
            await File.WriteAllBytesAsync(fileB, bytesB);
            await File.WriteAllBytesAsync(fileC, bytesC);

            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(fileA, now.AddSeconds(-600));
            File.SetLastWriteTimeUtc(fileB, now.AddSeconds(-300));
            File.SetLastWriteTimeUtc(fileC, now.AddSeconds(-60));

            // Disk hit on A refreshes its mtime so B becomes the oldest LRU item
            var hitA = await cache.GetBytesAsync(urlA);
            Assert.Equal(bytesA, hitA);
            Assert.True(File.GetLastWriteTimeUtc(fileA) > File.GetLastWriteTimeUtc(fileB));

            // Trim to fit only A + C (600 bytes): B is evicted, A and C remain
            cache.TrimDiskCache(maxBytes: bytesA.Length + bytesC.Length);
            Assert.True(File.Exists(fileA));
            Assert.False(File.Exists(fileB));
            Assert.True(File.Exists(fileC));

            // Trim to 0 clears disk cache
            cache.TrimDiskCache(maxBytes: 0);
            Assert.False(File.Exists(fileA));
            Assert.False(File.Exists(fileC));

            // Automatic background trim when exceeding small MaxDiskCacheBytes
            var smallDir = MakeTempDir("art-autotrim");
            try
            {
                var smallLimit = imgBytes.Length * 2L;
                using var smallHandler = new MockDownloadHandler();
                smallHandler.SetDefault(new MockBehavior { StatusCode = HttpStatusCode.OK, Chunks = [imgBytes] });
                using var smallCache = new ArtworkCache(smallDir, maxDiskCacheBytes: smallLimit, httpHandler: smallHandler);

                for (var i = 1; i <= 4; i++)
                {
                    var loaded = await smallCache.GetBytesAsync(new Uri($"https://art.test/auto-{i}.png"));
                    Assert.Equal(imgBytes, loaded);
                    await Task.Delay(20);
                }

                var trimmed = await WaitUntilAsync(() =>
                {
                    var files = Directory.EnumerateFiles(smallCache.DiskCacheDirectory).ToList();
                    var total = files.Sum(f => new FileInfo(f).Length);
                    return files.Count > 0 && total <= smallLimit;
                }, timeoutMs: 4000);
                Assert.True(trimmed);
            }
            finally
            {
                try { Directory.Delete(smallDir, recursive: true); } catch { }
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ArtworkCache_ExtractPaletteFromBgra32_ReturnsFourVibrantQuadrantColors()
    {
        const int width = 8;
        const int height = 8;
        var bgra = new byte[width * height * 4];

        // Fill each quadrant with a distinct vibrant color (in BGRA order):
        // Q0 (top-left): vibrant red (R=220, G=30, B=30)
        // Q1 (top-right): vibrant green (R=30, G=200, B=40)
        // Q2 (bottom-left): vibrant blue (R=40, G=60, B=230)
        // Q3 (bottom-right): vibrant amber/orange (R=235, G=150, B=20)
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width + x) * 4;
                (byte r, byte g, byte b) = (x < width / 2, y < height / 2) switch
                {
                    (true, true) => ((byte)220, (byte)30, (byte)30),
                    (false, true) => ((byte)30, (byte)200, (byte)40),
                    (true, false) => ((byte)40, (byte)60, (byte)230),
                    (false, false) => ((byte)235, (byte)150, (byte)20)
                };
                bgra[idx] = b;
                bgra[idx + 1] = g;
                bgra[idx + 2] = r;
                bgra[idx + 3] = 255;
            }
        }

        var palette = ArtworkCache.ExtractPaletteFromBgra32(bgra, width, height);
        Assert.Equal(4, palette.Length);
        Assert.Equal(new RgbColor(220, 30, 30), palette[0]);
        Assert.Equal(new RgbColor(30, 200, 40), palette[1]);
        Assert.Equal(new RgbColor(40, 60, 230), palette[2]);
        Assert.Equal(new RgbColor(235, 150, 20), palette[3]);

        // Invalid / empty buffer returns 4 fallback colors
        var fallback = ArtworkCache.ExtractPaletteFromBgra32([], 0, 0);
        Assert.Equal(4, fallback.Length);
        Assert.Contains(fallback, c => c.R > 0 || c.G > 0 || c.B > 0);
    }
}
