using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Spindle.Core.Models;
using Spindle.Core.Settings;

namespace Spindle.Core.Cache;

public enum DownloadStatusKind
{
    Queued,
    Running,
    Done,
    Failed
}

public sealed record DownloadStatus(DownloadStatusKind Kind, double Progress = 0.0, string? ErrorMessage = null)
{
    public static DownloadStatus Queued { get; } = new(DownloadStatusKind.Queued);
    public static DownloadStatus Running(double progress) => new(DownloadStatusKind.Running, progress);
    public static DownloadStatus Done { get; } = new(DownloadStatusKind.Done);
    public static DownloadStatus Failed(string message) => new(DownloadStatusKind.Failed, 0.0, message);
}

public sealed class AudioCacheManager : ObservableObject, IDisposable
{
    private const int DownloadBufferSize = 65_536;
    private const double ProgressDeltaThreshold = 0.01;
    private const long ProgressIntervalMs = 100;

    private static readonly JsonSerializerOptions IndexJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new QueuedDownloadJsonConverter() }
    };

    private sealed record QueuedDownload(string TrackId, string Ext);

    private sealed class PersistedDownloadIndex
    {
        public List<string> Done { get; set; } = [];
        public List<QueuedDownload> Queued { get; set; } = [];
    }

    private sealed class QueuedDownloadJsonConverter : JsonConverter<QueuedDownload>
    {
        public override QueuedDownload Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var id = reader.GetString() ?? "";
                return new QueuedDownload(id, "audio");
            }

            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Expected object or string for QueuedDownload.");

            string? trackId = null;
            string? ext = null;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                    break;
                if (reader.TokenType != JsonTokenType.PropertyName)
                    continue;

                var prop = reader.GetString();
                reader.Read();
                if (string.Equals(prop, "trackId", StringComparison.OrdinalIgnoreCase))
                {
                    trackId = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                }
                else if (string.Equals(prop, "ext", StringComparison.OrdinalIgnoreCase))
                {
                    ext = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                }
                else
                {
                    reader.Skip();
                }
            }

            if (string.IsNullOrEmpty(trackId))
                throw new JsonException("Missing trackId in QueuedDownload.");

            return new QueuedDownload(trackId, string.IsNullOrEmpty(ext) ? "audio" : ext);
        }

        public override void Write(Utf8JsonWriter writer, QueuedDownload value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("trackId", value.TrackId);
            writer.WriteString("ext", string.IsNullOrEmpty(value.Ext) ? "audio" : value.Ext);
            writer.WriteEndObject();
        }
    }

    private sealed class RunningDownload
    {
        public required Guid Token { get; init; }
        public required string TrackId { get; init; }
        public required string Ext { get; init; }
        public required string DestPath { get; init; }
        public required string PartPath { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        public volatile bool Cancelled;
    }

    private readonly record struct DownloadCompletion(bool IsSuccess, bool IsCancelled, string? DestPath, string? ErrorMessage)
    {
        public static DownloadCompletion Success(string destPath) => new(true, false, destPath, null);
        public static DownloadCompletion Cancelled() => new(false, true, null, null);
        public static DownloadCompletion Failed(string message) => new(false, false, null, message);
    }

    private readonly object _stateLock = new();
    private readonly object _persistLock = new();
    private readonly string _baseDir;
    private readonly string _downloadsDir;
    private readonly string _cacheDir;
    private readonly string _indexFile;
    private readonly Func<string, int?, Uri?> _streamUrlProvider;
    private readonly Func<bool> _hasSessionProvider;
    private readonly SettingsStore _settings;
    private readonly int _maxConcurrentDownloads;
    private readonly Action<Action>? _dispatchToUi;
    private readonly HttpClient _httpClient;
    private readonly CancellationTokenSource _disposeCts = new();

    private readonly Dictionary<string, DownloadStatus> _downloadStates = new(StringComparer.Ordinal);
    private readonly List<QueuedDownload> _pendingQueue = [];
    private readonly Dictionary<string, RunningDownload> _runningTasks = new(StringComparer.Ordinal);
    private readonly List<string> _runningOrder = [];
    private readonly HashSet<string> _cachingIds = new(StringComparer.Ordinal);

    private IReadOnlyDictionary<string, DownloadStatus> _downloadStatesSnapshot =
        new Dictionary<string, DownloadStatus>(StringComparer.Ordinal);
    private IReadOnlySet<string> _downloadedIdsSnapshot =
        new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, double> _activeDownloadsSnapshot =
        new Dictionary<string, double>(StringComparer.Ordinal);
    private long _streamCacheBytes;
    private long _downloadBytes;
    private bool _disposed;

    public IReadOnlyDictionary<string, DownloadStatus> DownloadStates => _downloadStatesSnapshot;
    public IReadOnlySet<string> DownloadedIds => _downloadedIdsSnapshot;
    public IReadOnlyDictionary<string, double> ActiveDownloads => _activeDownloadsSnapshot;
    public long StreamCacheBytes => Volatile.Read(ref _streamCacheBytes);
    public long DownloadBytes => Volatile.Read(ref _downloadBytes);

    public string StreamCacheDirectory => _cacheDir;
    public string DownloadsDirectory => _downloadsDir;

    public event Action? StateChanged;

    public AudioCacheManager(
        string directory,
        Func<string, int?, Uri?> streamUrlProvider,
        Func<bool> hasSessionProvider,
        SettingsStore settings,
        int maxConcurrentDownloads = 2,
        HttpMessageHandler? httpHandler = null,
        Action<Action>? dispatchToUi = null)
    {
        _baseDir = directory;
        _downloadsDir = Path.Combine(directory, "downloads");
        _cacheDir = Path.Combine(directory, "stream-cache");
        _indexFile = Path.Combine(directory, "downloads.json");
        _streamUrlProvider = streamUrlProvider;
        _hasSessionProvider = hasSessionProvider;
        _settings = settings;
        _maxConcurrentDownloads = Math.Max(1, maxConcurrentDownloads);
        _dispatchToUi = dispatchToUi;

        if (httpHandler is not null)
        {
            _httpClient = new HttpClient(httpHandler, disposeHandler: false)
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
                ConnectTimeout = TimeSpan.FromSeconds(60)
            };
            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromHours(1)
            };
        }

        try { Directory.CreateDirectory(_downloadsDir); } catch { }
        try { Directory.CreateDirectory(_cacheDir); } catch { }

        CleanupPartFiles(_downloadsDir);
        CleanupPartFiles(_cacheDir);
        RestorePersistedIndex();
    }

    public void Dispose()
    {
        List<RunningDownload> toCancel;
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            toCancel = [.. _runningTasks.Values];
            _runningTasks.Clear();
            _runningOrder.Clear();
        }

        foreach (var running in toCancel)
        {
            running.Cancelled = true;
            try { running.Cts.Cancel(); } catch { }
        }

        try { _disposeCts.Cancel(); } catch { }
        _httpClient.Dispose();
        _disposeCts.Dispose();
    }

    public void RefreshIndex()
    {
        var diskIds = new HashSet<string>(StringComparer.Ordinal);
        long dlSize = 0;

        if (Directory.Exists(_downloadsDir))
        {
            try
            {
                foreach (var filePath in Directory.EnumerateFiles(_downloadsDir))
                {
                    var name = Path.GetFileName(filePath);
                    if (IsPartFileName(name)) continue;
                    diskIds.Add(Path.GetFileNameWithoutExtension(name));
                    try { dlSize += new FileInfo(filePath).Length; } catch { }
                }
            }
            catch
            {
                // Ignore transient directory enumeration failures
            }
        }

        long cSize = 0;
        if (Directory.Exists(_cacheDir))
        {
            try
            {
                foreach (var filePath in Directory.EnumerateFiles(_cacheDir))
                {
                    var name = Path.GetFileName(filePath);
                    if (IsPartFileName(name)) continue;
                    try { cSize += new FileInfo(filePath).Length; } catch { }
                }
            }
            catch
            {
                // Ignore transient directory enumeration failures
            }
        }

        lock (_stateLock)
        {
            foreach (var id in diskIds)
            {
                if (_runningTasks.ContainsKey(id)) continue;
                _downloadStates[id] = DownloadStatus.Done;
                _pendingQueue.RemoveAll(q => q.TrackId == id);
            }

            List<string>? staleDone = null;
            foreach (var (id, status) in _downloadStates)
            {
                if (status.Kind == DownloadStatusKind.Done && !diskIds.Contains(id))
                {
                    staleDone ??= [];
                    staleDone.Add(id);
                }
            }
            if (staleDone is not null)
            {
                foreach (var id in staleDone)
                {
                    _downloadStates.Remove(id);
                }
            }

            Volatile.Write(ref _downloadBytes, dlSize);
            Volatile.Write(ref _streamCacheBytes, cSize);
            SyncDerivedStatesLocked();
        }

        NotifyAllStateChanged();
    }

    public bool IsDownloaded(string trackId) => _downloadedIdsSnapshot.Contains(trackId);

    /// <summary>
    /// Returns the local offline download path if present, otherwise the stream-cache path
    /// (updating its last-write timestamp for LRU).
    /// </summary>
    public string? LocalFilePath(Track track)
    {
        var downloaded = ExistingFile(_downloadsDir, track.Id);
        if (downloaded is not null)
            return downloaded;

        var cached = ExistingFile(_cacheDir, track.Id);
        if (cached is not null)
        {
            try { File.SetLastWriteTimeUtc(cached, DateTime.UtcNow); } catch { }
            return cached;
        }

        return null;
    }

    /// <summary>
    /// Background play-and-cache fallback for caching an original track without blocking playback.
    /// </summary>
    public void CacheInBackgroundIfNeeded(Track track)
    {
        if (_settings.CacheSizeMb <= 0 || LocalFilePath(track) is not null)
            return;

        Uri? url;
        lock (_stateLock)
        {
            if (_disposed || !_cachingIds.Add(track.Id))
                return;
        }

        url = _streamUrlProvider(track.Id, null);
        if (url is null)
        {
            lock (_stateLock) { _cachingIds.Remove(track.Id); }
            return;
        }

        var ext = StreamCacheProxy.FileExtension(track);
        var destPath = Path.Combine(_cacheDir, $"{track.Id}.{ext}");
        var partPath = Path.Combine(_cacheDir, $"{track.Id}.{ext}.part.{Guid.NewGuid().ToString("N")[..8]}");
        var maxBytes = (long)_settings.CacheSizeMb * 1024L * 1024L;

        _ = Task.Run(async () =>
        {
            try
            {
                using var resp = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, _disposeCts.Token)
                    .ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return;

                Directory.CreateDirectory(_cacheDir);
                await using (var src = await resp.Content.ReadAsStreamAsync(_disposeCts.Token).ConfigureAwait(false))
                await using (var dst = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, DownloadBufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous))
                {
                    await src.CopyToAsync(dst, DownloadBufferSize, _disposeCts.Token).ConfigureAwait(false);
                    await dst.FlushAsync(_disposeCts.Token).ConfigureAwait(false);
                }

                File.Move(partPath, destPath, overwrite: true);
                StreamCacheProxy.TrimCache(_cacheDir, maxBytes);
            }
            catch
            {
                try { File.Delete(partPath); } catch { }
            }
            finally
            {
                lock (_stateLock) { _cachingIds.Remove(track.Id); }
                Dispatch(RefreshIndex);
            }
        });
    }

    /// <summary>
    /// Resumes any persisted queued downloads once an active session is available.
    /// </summary>
    public void ResumeDownloads()
    {
        if (!_hasSessionProvider()) return;
        PumpQueue();
    }

    public void Download(IEnumerable<Track> tracks)
    {
        bool changed = false;
        lock (_stateLock)
        {
            if (_disposed) return;
            foreach (var track in tracks)
            {
                if (_downloadStates.TryGetValue(track.Id, out var existing) && existing.Kind == DownloadStatusKind.Done)
                    continue;
                if (_runningTasks.ContainsKey(track.Id))
                    continue;
                if (_pendingQueue.Any(q => q.TrackId == track.Id))
                    continue;

                var ext = StreamCacheProxy.FileExtension(track);
                _pendingQueue.Add(new QueuedDownload(track.Id, ext));
                _downloadStates[track.Id] = DownloadStatus.Queued;
                changed = true;
            }

            if (!changed) return;
            SyncDerivedStatesLocked();
        }

        PersistIndex();
        NotifyDownloadStateChanged();
        PumpQueue();
    }

    public void Download(Track track) => Download([track]);

    public void RetryDownload(Track track)
    {
        lock (_stateLock)
        {
            if (_downloadStates.TryGetValue(track.Id, out var status) && status.Kind == DownloadStatusKind.Failed)
            {
                _downloadStates.Remove(track.Id);
            }
        }
        Download(track);
    }

    public void CancelDownload(string trackId)
    {
        RunningDownload? running = null;
        lock (_stateLock)
        {
            _pendingQueue.RemoveAll(q => q.TrackId == trackId);
            if (_runningTasks.Remove(trackId, out running))
            {
                _runningOrder.RemoveAll(id => id == trackId);
                running.Cancelled = true;
            }

            if (_downloadStates.TryGetValue(trackId, out var status) && status.Kind != DownloadStatusKind.Done)
            {
                _downloadStates.Remove(trackId);
            }

            SyncDerivedStatesLocked();
        }

        if (running is not null)
        {
            try { running.Cts.Cancel(); } catch { }
            try { File.Delete(running.DestPath); } catch { }
            try { File.Delete(running.PartPath); } catch { }
        }

        RemoveMatchingFiles(_downloadsDir, trackId, includeCompleted: false);
        PersistIndex();
        NotifyDownloadStateChanged();
        PumpQueue();
    }

    public void RemoveDownload(string trackId) => RemoveDownloads([trackId]);

    public void RemoveDownloads(IEnumerable<string> trackIds)
    {
        var idSet = new HashSet<string>(trackIds, StringComparer.Ordinal);
        if (idSet.Count == 0) return;

        List<RunningDownload> cancelled = [];
        lock (_stateLock)
        {
            _pendingQueue.RemoveAll(q => idSet.Contains(q.TrackId));
            foreach (var id in idSet)
            {
                if (_runningTasks.Remove(id, out var running))
                {
                    _runningOrder.RemoveAll(x => x == id);
                    running.Cancelled = true;
                    cancelled.Add(running);
                }
                _downloadStates.Remove(id);
            }
        }

        foreach (var running in cancelled)
        {
            try { running.Cts.Cancel(); } catch { }
        }

        foreach (var id in idSet)
        {
            RemoveMatchingFiles(_downloadsDir, id, includeCompleted: true);
        }

        RefreshIndex();
        PersistIndex();
        PumpQueue();
    }

    public void ClearStreamCache()
    {
        if (Directory.Exists(_cacheDir))
        {
            try
            {
                foreach (var filePath in Directory.EnumerateFiles(_cacheDir))
                {
                    try { File.Delete(filePath); } catch { }
                }
            }
            catch
            {
                // Ignore directory errors
            }
        }
        RefreshIndex();
    }

    public void TrimStreamCacheNow()
    {
        int mb = _settings.CacheSizeMb;
        if (mb <= 0)
        {
            ClearStreamCache();
            return;
        }
        long maxBytes = (long)mb * 1024L * 1024L;
        StreamCacheProxy.TrimCache(_cacheDir, maxBytes);
        RefreshIndex();
    }

    public void ClearAllDownloads()
    {
        List<RunningDownload> cancelled;
        lock (_stateLock)
        {
            _pendingQueue.Clear();
            cancelled = [.. _runningTasks.Values];
            foreach (var running in cancelled)
            {
                running.Cancelled = true;
            }
            _runningTasks.Clear();
            _runningOrder.Clear();
            _downloadStates.Clear();
        }

        foreach (var running in cancelled)
        {
            try { running.Cts.Cancel(); } catch { }
        }

        if (Directory.Exists(_downloadsDir))
        {
            try
            {
                foreach (var filePath in Directory.EnumerateFiles(_downloadsDir))
                {
                    try { File.Delete(filePath); } catch { }
                }
            }
            catch
            {
                // Ignore directory errors
            }
        }

        RefreshIndex();
        PersistIndex();
    }

    public static bool IsPartFileName(string name) =>
        name.EndsWith(".part", StringComparison.Ordinal) || name.Contains(".part.", StringComparison.Ordinal);

    // MARK: - Queue & Execution

    private void PumpQueue()
    {
        if (!_hasSessionProvider()) return;

        List<(RunningDownload Running, Uri Url)> started = [];
        bool stateChanged = false;

        lock (_stateLock)
        {
            if (_disposed) return;

            while (_runningTasks.Count < _maxConcurrentDownloads && _pendingQueue.Count > 0)
            {
                var item = _pendingQueue[0];
                _pendingQueue.RemoveAt(0);

                if ((_downloadStates.TryGetValue(item.TrackId, out var existing) && existing.Kind == DownloadStatusKind.Done)
                    || _runningTasks.ContainsKey(item.TrackId))
                {
                    continue;
                }

                var url = _streamUrlProvider(item.TrackId, null);
                if (url is null)
                {
                    _downloadStates[item.TrackId] = DownloadStatus.Failed("无法生成下载地址");
                    stateChanged = true;
                    continue;
                }

                var ext = string.IsNullOrEmpty(item.Ext) ? "audio" : item.Ext;
                var destPath = Path.Combine(_downloadsDir, $"{item.TrackId}.{ext}");
                var partPath = Path.Combine(_downloadsDir, $"{item.TrackId}.{ext}.part.{Guid.NewGuid().ToString("N")[..8]}");

                RemoveMatchingFiles(_downloadsDir, item.TrackId, includeCompleted: false);

                var running = new RunningDownload
                {
                    Token = Guid.NewGuid(),
                    TrackId = item.TrackId,
                    Ext = ext,
                    DestPath = destPath,
                    PartPath = partPath,
                    Cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token)
                };

                _runningTasks[item.TrackId] = running;
                _runningOrder.Add(item.TrackId);
                _downloadStates[item.TrackId] = DownloadStatus.Running(0.0);
                started.Add((running, url));
                stateChanged = true;
            }

            if (stateChanged)
            {
                SyncDerivedStatesLocked();
            }
        }

        if (stateChanged)
        {
            PersistIndex();
            NotifyDownloadStateChanged();
        }

        foreach (var (running, url) in started)
        {
            _ = Task.Run(() => ExecuteDownloadAsync(running, url), CancellationToken.None);
        }
    }

    private async Task ExecuteDownloadAsync(RunningDownload running, Uri url)
    {
        DownloadCompletion completion;
        FileStream? partStream = null;

        try
        {
            var ct = running.Cts.Token;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (running.Cancelled || ct.IsCancellationRequested)
            {
                completion = DownloadCompletion.Cancelled();
            }
            else if ((int)resp.StatusCode is < 200 or >= 300)
            {
                completion = DownloadCompletion.Failed($"服务器返回 {(int)resp.StatusCode}");
            }
            else
            {
                Directory.CreateDirectory(_downloadsDir);
                partStream = new FileStream(
                    running.PartPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    DownloadBufferSize,
                    FileOptions.SequentialScan | FileOptions.Asynchronous);

                long totalExpected = resp.Content.Headers.ContentLength ?? -1L;
                long totalWritten = 0;
                double lastReportedProgress = -1.0;
                long lastReportTimestamp = 0;

                await using var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var buf = new byte[DownloadBufferSize];

                while (true)
                {
                    int n = await netStream.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false);
                    if (n <= 0) break;

                    await partStream.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    totalWritten += n;

                    if (totalExpected > 0 && !running.Cancelled)
                    {
                        double progress = Math.Clamp((double)totalWritten / totalExpected, 0.0, 1.0);
                        long now = Stopwatch.GetTimestamp();
                        double elapsedMs = lastReportTimestamp == 0
                            ? double.MaxValue
                            : Stopwatch.GetElapsedTime(lastReportTimestamp, now).TotalMilliseconds;

                        bool shouldEmit = lastReportedProgress < 0
                            || Math.Abs(progress - lastReportedProgress) >= ProgressDeltaThreshold
                            || elapsedMs >= ProgressIntervalMs
                            || progress >= 1.0;

                        if (shouldEmit)
                        {
                            lastReportedProgress = progress;
                            lastReportTimestamp = now;
                            var capturedProgress = progress;
                            Dispatch(() => HandleDownloadProgress(running.Token, running.TrackId, capturedProgress));
                        }
                    }
                }

                await partStream.FlushAsync(ct).ConfigureAwait(false);
                partStream.Dispose();
                partStream = null;

                if (running.Cancelled || ct.IsCancellationRequested)
                {
                    TryDeleteFile(running.PartPath);
                    completion = DownloadCompletion.Cancelled();
                }
                else
                {
                    File.Move(running.PartPath, running.DestPath, overwrite: true);
                    if (running.Cancelled)
                    {
                        TryDeleteFile(running.DestPath);
                        completion = DownloadCompletion.Cancelled();
                    }
                    else
                    {
                        completion = DownloadCompletion.Success(running.DestPath);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            completion = DownloadCompletion.Cancelled();
        }
        catch (Exception ex)
        {
            completion = running.Cancelled
                ? DownloadCompletion.Cancelled()
                : DownloadCompletion.Failed(ex.Message);
        }
        finally
        {
            if (partStream is not null)
            {
                try { partStream.Dispose(); } catch { }
            }
            TryDeleteFile(running.PartPath);
            try { running.Cts.Dispose(); } catch { }
        }

        if (!_disposed)
        {
            var finalResult = completion;
            Dispatch(() => HandleDownloadCompletion(running.Token, running.TrackId, finalResult));
        }
    }

    private void HandleDownloadProgress(Guid token, string trackId, double progress)
    {
        bool updated = false;
        lock (_stateLock)
        {
            if (!_runningTasks.TryGetValue(trackId, out var running) || running.Token != token)
                return;

            _downloadStates[trackId] = DownloadStatus.Running(progress);
            SyncDerivedStatesLocked();
            updated = true;
        }

        if (updated)
        {
            NotifyDownloadStateChanged();
        }
    }

    private void HandleDownloadCompletion(Guid token, string trackId, DownloadCompletion result)
    {
        bool matched;
        bool isAlreadyDone = false;
        lock (_stateLock)
        {
            if (_runningTasks.TryGetValue(trackId, out var running) && running.Token == token)
            {
                _runningTasks.Remove(trackId);
                _runningOrder.RemoveAll(id => id == trackId);
                matched = true;
            }
            else
            {
                matched = false;
                isAlreadyDone = _downloadStates.TryGetValue(trackId, out var st) && st.Kind == DownloadStatusKind.Done;
            }
        }

        if (!matched)
        {
            if (result.IsSuccess && !isAlreadyDone && result.DestPath is not null)
            {
                TryDeleteFile(result.DestPath);
            }
            return;
        }

        if (result.IsSuccess)
        {
            lock (_stateLock)
            {
                _downloadStates[trackId] = DownloadStatus.Done;
            }
            RefreshIndex();
            PersistIndex();
        }
        else if (result.IsCancelled)
        {
            RemoveMatchingFiles(_downloadsDir, trackId, includeCompleted: false);
            lock (_stateLock)
            {
                if (_downloadStates.TryGetValue(trackId, out var st) && st.Kind != DownloadStatusKind.Done)
                {
                    _downloadStates.Remove(trackId);
                }
                SyncDerivedStatesLocked();
            }
            PersistIndex();
            NotifyDownloadStateChanged();
        }
        else
        {
            RemoveMatchingFiles(_downloadsDir, trackId, includeCompleted: false);
            lock (_stateLock)
            {
                _downloadStates[trackId] = DownloadStatus.Failed(result.ErrorMessage ?? "下载失败");
                SyncDerivedStatesLocked();
            }
            PersistIndex();
            NotifyDownloadStateChanged();
        }

        PumpQueue();
    }

    private void SyncDerivedStatesLocked()
    {
        var statesCopy = new Dictionary<string, DownloadStatus>(_downloadStates, StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var active = new Dictionary<string, double>(StringComparer.Ordinal);

        foreach (var (id, status) in statesCopy)
        {
            switch (status.Kind)
            {
                case DownloadStatusKind.Done:
                    done.Add(id);
                    break;
                case DownloadStatusKind.Queued:
                    active[id] = 0.0;
                    break;
                case DownloadStatusKind.Running:
                    active[id] = status.Progress;
                    break;
                case DownloadStatusKind.Failed:
                    break;
            }
        }

        _downloadStatesSnapshot = statesCopy;
        _downloadedIdsSnapshot = done;
        _activeDownloadsSnapshot = active;
    }

    // MARK: - Persistence

    private void RestorePersistedIndex()
    {
        RefreshIndex();

        PersistedDownloadIndex? persisted = null;
        try
        {
            if (File.Exists(_indexFile))
            {
                var bytes = File.ReadAllBytes(_indexFile);
                persisted = JsonSerializer.Deserialize<PersistedDownloadIndex>(bytes, IndexJsonOptions);
            }
        }
        catch
        {
            return;
        }

        if (persisted?.Queued is null || persisted.Queued.Count == 0)
            return;

        bool changed = false;
        lock (_stateLock)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in persisted.Queued)
            {
                if (string.IsNullOrEmpty(item.TrackId) || !seen.Add(item.TrackId))
                    continue;
                if (_downloadStates.TryGetValue(item.TrackId, out var st) && st.Kind == DownloadStatusKind.Done)
                    continue;

                var ext = string.IsNullOrEmpty(item.Ext) ? "audio" : item.Ext;
                _pendingQueue.Add(new QueuedDownload(item.TrackId, ext));
                _downloadStates[item.TrackId] = DownloadStatus.Queued;
                changed = true;
            }

            if (changed)
            {
                SyncDerivedStatesLocked();
            }
        }

        if (changed)
        {
            NotifyDownloadStateChanged();
        }
    }

    private void PersistIndex()
    {
        PersistedDownloadIndex index;
        lock (_stateLock)
        {
            var queuedEntries = new List<QueuedDownload>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var id in _runningOrder)
            {
                if (_runningTasks.TryGetValue(id, out var running) && seen.Add(id))
                {
                    queuedEntries.Add(new QueuedDownload(id, running.Ext));
                }
            }

            foreach (var item in _pendingQueue)
            {
                if (seen.Add(item.TrackId))
                {
                    queuedEntries.Add(item);
                }
            }

            var doneIds = _downloadStates
                .Where(kv => kv.Value.Kind == DownloadStatusKind.Done)
                .Select(kv => kv.Key)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();

            index = new PersistedDownloadIndex
            {
                Done = doneIds,
                Queued = queuedEntries
            };
        }

        lock (_persistLock)
        {
            try
            {
                Directory.CreateDirectory(_baseDir);
                var tmpPath = _indexFile + ".tmp." + Guid.NewGuid().ToString("N")[..8];
                var bytes = JsonSerializer.SerializeToUtf8Bytes(index, IndexJsonOptions);
                File.WriteAllBytes(tmpPath, bytes);
                File.Move(tmpPath, _indexFile, overwrite: true);
            }
            catch
            {
                // Ignore transient write failures
            }
        }
    }

    // MARK: - Notifications & Helpers

    private void Dispatch(Action action)
    {
        if (_dispatchToUi is not null)
        {
            _dispatchToUi(action);
        }
        else
        {
            action();
        }
    }

    private void NotifyDownloadStateChanged()
    {
        OnPropertyChanged(nameof(DownloadStates));
        OnPropertyChanged(nameof(DownloadedIds));
        OnPropertyChanged(nameof(ActiveDownloads));
        StateChanged?.Invoke();
    }

    private void NotifyAllStateChanged()
    {
        OnPropertyChanged(nameof(DownloadStates));
        OnPropertyChanged(nameof(DownloadedIds));
        OnPropertyChanged(nameof(ActiveDownloads));
        OnPropertyChanged(nameof(DownloadBytes));
        OnPropertyChanged(nameof(StreamCacheBytes));
        StateChanged?.Invoke();
    }

    private static string? ExistingFile(string dir, string trackId)
    {
        if (!Directory.Exists(dir)) return null;
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(filePath);
                if (!IsPartFileName(name) && string.Equals(Path.GetFileNameWithoutExtension(name), trackId, StringComparison.Ordinal))
                {
                    return filePath;
                }
            }
        }
        catch
        {
            // Ignore directory errors
        }
        return null;
    }

    private static void RemoveMatchingFiles(string dir, string trackId, bool includeCompleted)
    {
        if (!Directory.Exists(dir)) return;
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(filePath);
                bool isPart = IsPartFileName(name);
                if (!includeCompleted && !isPart) continue;

                string stem;
                int partDotIdx = name.IndexOf(".part.", StringComparison.Ordinal);
                if (partDotIdx >= 0)
                {
                    stem = name[..partDotIdx];
                }
                else if (name.EndsWith(".part", StringComparison.Ordinal))
                {
                    stem = name[..^5];
                }
                else
                {
                    stem = name;
                }

                var baseId = Path.GetFileNameWithoutExtension(stem);
                if (string.Equals(baseId, trackId, StringComparison.Ordinal))
                {
                    TryDeleteFile(filePath);
                }
            }
        }
        catch
        {
            // Ignore directory errors
        }
    }

    private static void CleanupPartFiles(string dir)
    {
        if (!Directory.Exists(dir)) return;
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(dir))
            {
                if (IsPartFileName(Path.GetFileName(filePath)))
                {
                    TryDeleteFile(filePath);
                }
            }
        }
        catch
        {
            // Ignore directory errors
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore transient IO/locking failures
        }
    }
}
