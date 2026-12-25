using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Spindle.Core.Models;

namespace Spindle.Core.Cache;

/// <summary>
/// Local single-stream play-and-cache HTTP proxy bound to 127.0.0.1 on an ephemeral port.
/// When libmpv fetches a direct stream, the proxy performs a single upstream HTTP request,
/// relays bytes to the player (supporting Range / 206), and simultaneously writes full
/// responses (starting at byte 0 through EOF) into a temporary <c>.part</c> file in
/// <c>stream-cache</c>. Upon clean completion it atomically moves the file into
/// <c>&lt;cacheDir&gt;/&lt;trackId&gt;.&lt;ext&gt;</c> and applies LRU cache trimming.
/// </summary>
public sealed class StreamCacheProxy : IDisposable
{
    public sealed record RegisteredStream(
        string Token,
        string TrackId,
        string FileExtension,
        Uri UpstreamUrl,
        string CacheDir,
        long MaxCacheBytes
    );

    private sealed record StreamRecord(RegisteredStream Info, Action? OnCached);

    private sealed record HttpRequestHeader(string Method, string Target, Dictionary<string, string> Headers);

    private const int MaxRegisteredStreams = 64;
    private const int MaxHeaderBytes = 65_536;
    private const int BufferSize = 65_536;
    private static readonly byte[] HeaderDelimiter = "\r\n\r\n"u8.ToArray();

    private readonly object _stateLock = new();
    private readonly Dictionary<string, StreamRecord> _records = new(StringComparer.Ordinal);
    private readonly Queue<string> _tokenOrder = new();
    private readonly HttpClient _httpClient;
    private readonly CancellationTokenSource _cts = new();

    private TcpListener? _listener;
    private bool _stopped;
    private bool _disposed;

    public int Port { get; private set; }

    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
            {
                return _listener is not null && !_stopped && Port > 0;
            }
        }
    }

    public StreamCacheProxy(HttpMessageHandler? upstreamHandler = null)
    {
        if (upstreamHandler is not null)
        {
            _httpClient = new HttpClient(upstreamHandler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromHours(1)
            };
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.None,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(30)
            };
            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromHours(1)
            };
        }

        StartListener();
    }

    public void Stop()
    {
        TcpListener? listenerToStop;
        lock (_stateLock)
        {
            if (_stopped) return;
            _stopped = true;
            listenerToStop = _listener;
            _listener = null;
        }

        try { _cts.Cancel(); } catch { }
        try { listenerToStop?.Stop(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _httpClient.Dispose();
        _cts.Dispose();
    }

    /// <summary>
    /// Allocates a local proxy URL for a direct-stream track. Retains the most recent 64 tokens.
    /// </summary>
    public Uri? ProxyUrl(
        string trackId,
        string fileExtension,
        Uri upstreamUrl,
        string cacheDir,
        long maxCacheBytes,
        Action? onCached = null)
    {
        int currentPort;
        lock (_stateLock)
        {
            if (_stopped || _listener is null || Port <= 0)
                return null;
            currentPort = Port;
        }

        var sanitizedExt = SanitizeExtension(fileExtension);
        var token = Guid.NewGuid().ToString("D").ToLowerInvariant();
        var info = new RegisteredStream(
            Token: token,
            TrackId: trackId,
            FileExtension: sanitizedExt,
            UpstreamUrl: upstreamUrl,
            CacheDir: cacheDir,
            MaxCacheBytes: maxCacheBytes);

        lock (_stateLock)
        {
            if (_stopped || _listener is null)
                return null;

            _records[token] = new StreamRecord(info, onCached);
            _tokenOrder.Enqueue(token);
            while (_tokenOrder.Count > MaxRegisteredStreams)
            {
                var oldest = _tokenOrder.Dequeue();
                _records.Remove(oldest);
            }
        }

        return new Uri($"http://127.0.0.1:{currentPort}/stream/{token}");
    }

    public static string FileExtension(Track track)
    {
        var ext = TrimNonAlphanumeric(track.Container.ToLowerInvariant());
        if (!string.IsNullOrEmpty(ext)) return ext;
        var codec = TrimNonAlphanumeric(track.Codec.ToLowerInvariant());
        return string.IsNullOrEmpty(codec) ? "audio" : codec;
    }

    public static (long Start, long End)? ParseByteRange(string header, long totalLength)
    {
        if (totalLength <= 0 || string.IsNullOrWhiteSpace(header)) return null;
        var trimmed = header.Trim();
        if (!trimmed.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;

        var afterPrefix = trimmed["bytes=".Length..];
        var commaIdx = afterPrefix.IndexOf(',');
        var spec = commaIdx >= 0 ? afterPrefix[..commaIdx] : afterPrefix;
        var parts = spec.Split('-');
        if (parts.Length != 2) return null;

        var startStr = parts[0].Trim();
        var endStr = parts[1].Trim();

        if (startStr.Length == 0)
        {
            // Suffix range: bytes=-500
            if (!long.TryParse(endStr, NumberStyles.None, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0)
                return null;
            var suffixStart = Math.Max(0, totalLength - suffix);
            return (suffixStart, totalLength - 1);
        }

        if (!long.TryParse(startStr, NumberStyles.None, CultureInfo.InvariantCulture, out var start)
            || start < 0
            || start >= totalLength)
        {
            return null;
        }

        if (endStr.Length == 0)
        {
            return (start, totalLength - 1);
        }

        if (!long.TryParse(endStr, NumberStyles.None, CultureInfo.InvariantCulture, out var rawEnd)
            || rawEnd < start)
        {
            return null;
        }

        return (start, Math.Min(rawEnd, totalLength - 1));
    }

    public static (long Start, long End, long Total)? ParseContentRange(string header)
    {
        // Format: "bytes 0-12345/12346"
        if (string.IsNullOrWhiteSpace(header)) return null;
        var trimmed = header.Trim();
        if (!trimmed.StartsWith("bytes ", StringComparison.OrdinalIgnoreCase)) return null;

        var rest = trimmed["bytes ".Length..];
        var slashParts = rest.Split('/');
        if (slashParts.Length != 2) return null;
        if (!long.TryParse(slashParts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var total) || total <= 0)
            return null;

        var rangeParts = slashParts[0].Split('-');
        if (rangeParts.Length != 2) return null;
        if (!long.TryParse(rangeParts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var start)
            || !long.TryParse(rangeParts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var end)
            || start < 0
            || end < start)
        {
            return null;
        }

        return (start, end, total);
    }

    /// <summary>
    /// Trims files in <paramref name="dir"/> by last-write-time (LRU) until total size &lt;= <paramref name="maxBytes"/>.
    /// Skips temporary <c>.part</c> / <c>.part.*</c> files.
    /// </summary>
    public static void TrimCache(string dir, long maxBytes)
    {
        if (maxBytes < 0 || string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

        List<(string FullPath, string Name, long Size, DateTime LastWriteUtc)> entries = [];
        long total = 0;

        try
        {
            foreach (var filePath in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(filePath);
                if (IsPartFileName(name)) continue;

                try
                {
                    var fi = new FileInfo(filePath);
                    if (!fi.Exists) continue;
                    entries.Add((filePath, name, fi.Length, fi.LastWriteTimeUtc));
                    total += fi.Length;
                }
                catch
                {
                    // Skip files that disappeared or cannot be inspected
                }
            }
        }
        catch
        {
            return;
        }

        if (total <= maxBytes) return;

        entries.Sort((a, b) =>
        {
            var cmp = a.LastWriteUtc.CompareTo(b.LastWriteUtc);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Name, b.Name);
        });

        foreach (var entry in entries)
        {
            if (total <= maxBytes) break;
            try
            {
                File.Delete(entry.FullPath);
                total -= entry.Size;
            }
            catch
            {
                // Ignore files currently locked by another reader
            }
        }
    }

    private static string SanitizeExtension(string ext)
    {
        var clean = TrimNonAlphanumeric(ext.ToLowerInvariant());
        return string.IsNullOrEmpty(clean) ? "audio" : clean;
    }

    private static string TrimNonAlphanumeric(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        int start = 0;
        int end = value.Length - 1;
        while (start <= end && !char.IsLetterOrDigit(value[start])) start++;
        while (end >= start && !char.IsLetterOrDigit(value[end])) end--;
        return start > end ? string.Empty : value[start..(end + 1)];
    }

    private static bool IsPartFileName(string name) =>
        name.EndsWith(".part", StringComparison.Ordinal) || name.Contains(".part.", StringComparison.Ordinal);

    private void StartListener()
    {
        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(32);
            var assignedPort = ((IPEndPoint)listener.LocalEndpoint).Port;

            lock (_stateLock)
            {
                _listener = listener;
                Port = assignedPort;
            }

            _ = Task.Run(() => AcceptLoopAsync(listener), CancellationToken.None);
        }
        catch
        {
            try { listener?.Stop(); } catch { }
            lock (_stateLock)
            {
                _listener = null;
                Port = 0;
            }
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener)
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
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
                if (_cts.IsCancellationRequested || !IsRunning) break;
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client), CancellationToken.None);
        }
    }

    private StreamRecord? LookupRecord(string token)
    {
        lock (_stateLock)
        {
            return _records.TryGetValue(token, out var record) ? record : null;
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                using var clientStream = client.GetStream();

                var req = await ReadHttpRequestAsync(clientStream, _cts.Token).ConfigureAwait(false);
                if (req is null) return;

                if (req.Method is not ("GET" or "HEAD"))
                {
                    await SendSimpleResponseAsync(clientStream, 405, "Method Not Allowed", _cts.Token).ConfigureAwait(false);
                    return;
                }

                var qIdx = req.Target.IndexOf('?');
                var pathOnly = qIdx >= 0 ? req.Target[..qIdx] : req.Target;
                if (!pathOnly.StartsWith("/stream/", StringComparison.Ordinal))
                {
                    await SendSimpleResponseAsync(clientStream, 404, "Not Found", _cts.Token).ConfigureAwait(false);
                    return;
                }

                var token = pathOnly["/stream/".Length..];
                var record = LookupRecord(token);
                if (record is null)
                {
                    await SendSimpleResponseAsync(clientStream, 404, "Not Found", _cts.Token).ConfigureAwait(false);
                    return;
                }

                req.Headers.TryGetValue("range", out var rangeHeader);

                var destPath = Path.Combine(record.Info.CacheDir, $"{record.Info.TrackId}.{record.Info.FileExtension}");
                if (File.Exists(destPath))
                {
                    try { File.SetLastWriteTimeUtc(destPath, DateTime.UtcNow); } catch { }
                    await ServeLocalFileAsync(clientStream, destPath, req.Method, rangeHeader, _cts.Token).ConfigureAwait(false);
                    return;
                }

                await RelayUpstreamAsync(clientStream, req.Method, rangeHeader, record, _cts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Client disconnected or proxy stopped
            }
            finally
            {
                try { client.Client.Shutdown(SocketShutdown.Both); } catch { }
            }
        }
    }

    private static async Task<HttpRequestHeader?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken proxyCt)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(proxyCt);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        var buffer = new byte[MaxHeaderBytes];
        int totalRead = 0;
        int headerEnd = -1;

        while (totalRead < MaxHeaderBytes)
        {
            int n;
            try
            {
                n = await stream.ReadAsync(buffer.AsMemory(totalRead, Math.Min(4096, MaxHeaderBytes - totalRead)), timeoutCts.Token)
                    .ConfigureAwait(false);
            }
            catch
            {
                return null;
            }

            if (n <= 0) break;
            totalRead += n;

            headerEnd = buffer.AsSpan(0, totalRead).IndexOf(HeaderDelimiter);
            if (headerEnd >= 0) break;
        }

        if (headerEnd < 0) return null;

        var headerText = Encoding.UTF8.GetString(buffer, 0, headerEnd);
        var lines = headerText.Split("\r\n");
        if (lines.Length == 0) return null;

        var requestParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestParts.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var val = line[(colon + 1)..].Trim();
            headers[key] = val;
        }

        return new HttpRequestHeader(requestParts[0].ToUpperInvariant(), requestParts[1], headers);
    }

    private static async Task ServeLocalFileAsync(
        NetworkStream clientStream,
        string filePath,
        string method,
        string? rangeHeader,
        CancellationToken ct)
    {
        FileStream fs;
        long totalSize;
        try
        {
            fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize, useAsync: true);
            totalSize = fs.Length;
        }
        catch
        {
            await SendSimpleResponseAsync(clientStream, 404, "Not Found", ct).ConfigureAwait(false);
            return;
        }

        await using (fs)
        {
            long start = 0;
            long end = Math.Max(0, totalSize - 1);
            bool isPartial = false;

            if (rangeHeader is not null)
            {
                var parsed = ParseByteRange(rangeHeader, totalSize);
                if (parsed is not null)
                {
                    start = parsed.Value.Start;
                    end = parsed.Value.End;
                    isPartial = true;
                }
                else if (totalSize > 0)
                {
                    var resp416 = $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{totalSize}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                    await WriteAllAsync(clientStream, Encoding.ASCII.GetBytes(resp416), ct).ConfigureAwait(false);
                    return;
                }
            }

            long length = totalSize == 0 ? 0 : (end - start + 1);
            var sb = new StringBuilder(256);
            sb.Append(isPartial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
            sb.Append("Accept-Ranges: bytes\r\n");
            sb.Append("Content-Type: application/octet-stream\r\n");
            sb.Append("Content-Length: ").Append(length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("Connection: close\r\n");
            if (isPartial)
            {
                sb.Append("Content-Range: bytes ")
                    .Append(start.ToString(CultureInfo.InvariantCulture))
                    .Append('-')
                    .Append(end.ToString(CultureInfo.InvariantCulture))
                    .Append('/')
                    .Append(totalSize.ToString(CultureInfo.InvariantCulture))
                    .Append("\r\n");
            }
            sb.Append("\r\n");

            if (!await WriteAllAsync(clientStream, Encoding.UTF8.GetBytes(sb.ToString()), ct).ConfigureAwait(false))
                return;

            if (method == "HEAD" || length == 0)
                return;

            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[BufferSize];
            long remaining = length;
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(remaining, buf.Length);
                int n = await fs.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                if (n <= 0) break;
                if (!await WriteAllAsync(clientStream, buf.AsMemory(0, n), ct).ConfigureAwait(false))
                    break;
                remaining -= n;
            }
        }
    }

    private async Task RelayUpstreamAsync(
        NetworkStream clientStream,
        string method,
        string? rangeHeader,
        StreamRecord record,
        CancellationToken ct)
    {
        using var reqMsg = new HttpRequestMessage(
            method == "HEAD" ? HttpMethod.Head : HttpMethod.Get,
            record.Info.UpstreamUrl);

        if (!string.IsNullOrWhiteSpace(rangeHeader))
        {
            reqMsg.Headers.TryAddWithoutValidation("Range", rangeHeader);
        }

        HttpResponseMessage? upstreamResp = null;
        try
        {
            upstreamResp = await _httpClient.SendAsync(reqMsg, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
        }
        catch
        {
            await SendSimpleResponseAsync(clientStream, 502, "Bad Gateway", ct).ConfigureAwait(false);
            return;
        }

        using (upstreamResp)
        {
            int status = (int)upstreamResp.StatusCode;
            string reason = !string.IsNullOrWhiteSpace(upstreamResp.ReasonPhrase)
                ? upstreamResp.ReasonPhrase
                : GetDefaultReasonPhrase(status);

            string contentType = upstreamResp.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";

            string? contentLengthHeader = null;
            if (upstreamResp.Content.Headers.TryGetValues("Content-Length", out var clVals))
            {
                contentLengthHeader = clVals.FirstOrDefault();
            }
            contentLengthHeader ??= upstreamResp.Content.Headers.ContentLength?.ToString(CultureInfo.InvariantCulture);

            string? contentRangeHeader = null;
            if (upstreamResp.Content.Headers.TryGetValues("Content-Range", out var crVals))
            {
                contentRangeHeader = crVals.FirstOrDefault();
            }
            contentRangeHeader ??= upstreamResp.Content.Headers.ContentRange?.ToString();

            string acceptRanges = "bytes";
            if (upstreamResp.Headers.TryGetValues("Accept-Ranges", out var arVals))
            {
                var joined = string.Join(", ", arVals);
                if (!string.IsNullOrWhiteSpace(joined))
                    acceptRanges = joined;
            }

            var sb = new StringBuilder(256);
            sb.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(reason).Append("\r\n");
            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            sb.Append("Accept-Ranges: ").Append(acceptRanges).Append("\r\n");
            sb.Append("Connection: close\r\n");
            if (!string.IsNullOrWhiteSpace(contentLengthHeader))
            {
                sb.Append("Content-Length: ").Append(contentLengthHeader).Append("\r\n");
            }
            if (!string.IsNullOrWhiteSpace(contentRangeHeader))
            {
                sb.Append("Content-Range: ").Append(contentRangeHeader).Append("\r\n");
            }
            sb.Append("\r\n");

            bool shouldCache = false;
            long? expectedTotalBytes = null;
            if (method == "GET" && record.Info.MaxCacheBytes > 0)
            {
                if (status == 200)
                {
                    shouldCache = true;
                    if (long.TryParse(contentLengthHeader, NumberStyles.None, CultureInfo.InvariantCulture, out var cl) && cl > 0)
                    {
                        expectedTotalBytes = cl;
                    }
                }
                else if (status == 206 && contentRangeHeader is not null)
                {
                    var parsed = ParseContentRange(contentRangeHeader);
                    if (parsed is not null && parsed.Value.Start == 0 && parsed.Value.End + 1 == parsed.Value.Total)
                    {
                        shouldCache = true;
                        expectedTotalBytes = parsed.Value.Total;
                    }
                }
            }

            string? partPath = null;
            FileStream? partStream = null;
            bool cachingEnabled = false;
            long bytesWrittenToPart = 0;

            if (shouldCache)
            {
                try
                {
                    Directory.CreateDirectory(record.Info.CacheDir);
                    var tmpName = $"{record.Info.TrackId}.{record.Info.FileExtension}.part.{Guid.NewGuid().ToString("N")[..8]}";
                    partPath = Path.Combine(record.Info.CacheDir, tmpName);
                    partStream = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous);
                    cachingEnabled = true;
                }
                catch
                {
                    CleanupPart(ref partStream, ref partPath, ref cachingEnabled);
                }
            }

            bool completedCleanly = false;
            bool aborted = false;

            try
            {
                if (!await WriteAllAsync(clientStream, Encoding.UTF8.GetBytes(sb.ToString()), ct).ConfigureAwait(false))
                {
                    aborted = true;
                    return;
                }

                if (method == "HEAD")
                {
                    completedCleanly = true;
                    return;
                }

                await using var upstreamStream = await upstreamResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var buf = new byte[BufferSize];

                while (true)
                {
                    int n;
                    try
                    {
                        n = await upstreamStream.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        aborted = true;
                        break;
                    }

                    if (n <= 0)
                    {
                        completedCleanly = true;
                        break;
                    }

                    if (!await WriteAllAsync(clientStream, buf.AsMemory(0, n), ct).ConfigureAwait(false))
                    {
                        aborted = true;
                        break;
                    }

                    if (cachingEnabled && partStream is not null)
                    {
                        try
                        {
                            await partStream.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                            bytesWrittenToPart += n;
                        }
                        catch
                        {
                            // Disk write failure must not interrupt live streaming playback
                            CleanupPart(ref partStream, ref partPath, ref cachingEnabled);
                        }
                    }
                }
            }
            finally
            {
                if (completedCleanly && !aborted && cachingEnabled && partStream is not null && partPath is not null)
                {
                    bool complete = expectedTotalBytes is long expected
                        ? (bytesWrittenToPart == expected && expected > 0)
                        : bytesWrittenToPart > 0;

                    try
                    {
                        await partStream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        complete = false;
                    }

                    try { partStream.Dispose(); } catch { }
                    partStream = null;
                    cachingEnabled = false;

                    if (complete)
                    {
                        var destPath = Path.Combine(record.Info.CacheDir, $"{record.Info.TrackId}.{record.Info.FileExtension}");
                        bool moved = false;
                        try
                        {
                            File.Move(partPath, destPath, overwrite: true);
                            moved = true;
                        }
                        catch
                        {
                            try { File.Delete(partPath); } catch { }
                        }

                        if (moved)
                        {
                            TrimCache(record.Info.CacheDir, record.Info.MaxCacheBytes);
                            try { record.OnCached?.Invoke(); } catch { }
                        }
                    }
                    else
                    {
                        try { File.Delete(partPath); } catch { }
                    }
                    partPath = null;
                }
                else
                {
                    CleanupPart(ref partStream, ref partPath, ref cachingEnabled);
                }
            }
        }
    }

    private static void CleanupPart(ref FileStream? partStream, ref string? partPath, ref bool cachingEnabled)
    {
        cachingEnabled = false;
        if (partStream is not null)
        {
            try { partStream.Dispose(); } catch { }
            partStream = null;
        }
        if (partPath is not null)
        {
            try { File.Delete(partPath); } catch { }
            partPath = null;
        }
    }

    private static Task SendSimpleResponseAsync(NetworkStream stream, int status, string reason, CancellationToken ct)
    {
        var text = $"HTTP/1.1 {status} {reason}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        return WriteAllAsync(stream, Encoding.ASCII.GetBytes(text), ct);
    }

    private static async Task<bool> WriteAllAsync(NetworkStream stream, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        try
        {
            await stream.WriteAsync(data, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string GetDefaultReasonPhrase(int statusCode) => statusCode switch
    {
        200 => "OK",
        206 => "Partial Content",
        301 => "Moved Permanently",
        302 => "Found",
        304 => "Not Modified",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        416 => "Range Not Satisfiable",
        500 => "Internal Server Error",
        502 => "Bad Gateway",
        503 => "Service Unavailable",
        _ => ((HttpStatusCode)statusCode).ToString()
    };
}
