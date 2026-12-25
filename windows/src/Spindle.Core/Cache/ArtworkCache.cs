using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Spindle.Core.Cache;

public readonly record struct RgbColor(byte R, byte G, byte B);

/// <summary>
/// Platform-independent SHA-256 disk LRU artwork cache with in-flight request deduplication,
/// periodic background disk trimming, and 4-quadrant ambient palette extraction matching macOS
/// <c>ArtworkLoader.swift</c>.
/// </summary>
public sealed class ArtworkCache : IDisposable
{
    public const long DefaultMaxDiskCacheBytes = 300L * 1024 * 1024;
    private const int TrimWriteCountThreshold = 16;
    private const long TrimWrittenBytesThreshold = 8L * 1024 * 1024;

    private readonly HttpClient _httpClient;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly ConcurrentDictionary<string, Task<byte[]?>> _inFlight = new(StringComparer.Ordinal);
    private readonly object _inFlightLock = new();
    private readonly object _trimLock = new();

    private int _writesSinceLastTrim;
    private long _writtenBytesSinceLastTrim;
    private bool _disposed;

    public long MaxDiskCacheBytes { get; }
    public string DiskCacheDirectory { get; }

    public ArtworkCache(
        string directory,
        long maxDiskCacheBytes = DefaultMaxDiskCacheBytes,
        HttpMessageHandler? httpHandler = null)
    {
        MaxDiskCacheBytes = Math.Max(0, maxDiskCacheBytes);
        DiskCacheDirectory = Path.Combine(directory, "artwork-cache");

        if (httpHandler is not null)
        {
            _httpClient = new HttpClient(httpHandler, disposeHandler: false);
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(30)
            };
            _httpClient = new HttpClient(handler, disposeHandler: true);
        }

        try { Directory.CreateDirectory(DiskCacheDirectory); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _disposeCts.Cancel(); } catch { }
        _httpClient.Dispose();
        _disposeCts.Dispose();
    }

    public bool TryGetCachedPath(Uri url, out string path)
    {
        var candidate = DiskFilePath(url.AbsoluteUri);
        if (File.Exists(candidate))
        {
            path = candidate;
            return true;
        }

        path = string.Empty;
        return false;
    }

    public async Task<byte[]?> GetBytesAsync(Uri url, CancellationToken ct = default)
    {
        if (_disposed) return null;
        ct.ThrowIfCancellationRequested();

        var key = url.AbsoluteUri;
        Task<byte[]?> task;

        lock (_inFlightLock)
        {
            if (!_inFlight.TryGetValue(key, out task!))
            {
                task = Task.Run(() => FetchAndCacheCoreAsync(url, key), CancellationToken.None);
                _inFlight[key] = task;
            }
        }

        return ct.CanBeCanceled
            ? await task.WaitAsync(ct).ConfigureAwait(false)
            : await task.ConfigureAwait(false);
    }

    /// <summary>
    /// Trims artwork files on disk by LRU (<see cref="FileInfo.LastWriteTimeUtc"/> ascending)
    /// until total size &lt;= <paramref name="maxBytes"/> (or <see cref="MaxDiskCacheBytes"/> if omitted).
    /// </summary>
    public void TrimDiskCache(long? maxBytes = null)
    {
        long limit = Math.Max(0, maxBytes ?? MaxDiskCacheBytes);
        lock (_trimLock)
        {
            _writesSinceLastTrim = 0;
            _writtenBytesSinceLastTrim = 0;
        }
        PerformTrimDiskCache(DiskCacheDirectory, limit);
    }

    public void ClearCache()
    {
        lock (_trimLock)
        {
            _writesSinceLastTrim = 0;
            _writtenBytesSinceLastTrim = 0;
        }

        if (!Directory.Exists(DiskCacheDirectory)) return;
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(DiskCacheDirectory))
            {
                try { File.Delete(filePath); } catch { }
            }
        }
        catch
        {
            // Ignore directory errors
        }
    }

    /// <summary>
    /// Extracts 4 representative quadrant colors from a BGRA32 pixel buffer using the exact
    /// saturation and luminance-weighted selection algorithm from macOS <c>ArtworkLoader.swift</c>.
    /// </summary>
    public static RgbColor[] ExtractPaletteFromBgra32(ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length < (long)width * height * 4)
        {
            return CreateFallbackPalette();
        }

        int halfW = width / 2;
        int halfH = height / 2;

        ReadOnlySpan<(int XStart, int XEnd, int YStart, int YEnd)> quadrants =
        [
            (0, halfW, 0, halfH),
            (halfW, width, 0, halfH),
            (0, halfW, halfH, height),
            (halfW, width, halfH, height)
        ];

        var result = new RgbColor[4];
        for (int q = 0; q < 4; q++)
        {
            var (xStart, xEnd, yStart, yEnd) = quadrants[q];

            double bestScore = -1.0;
            double bestR = 0.2;
            double bestG = 0.22;
            double bestB = 0.32;
            double sumR = 0.0;
            double sumG = 0.0;
            double sumB = 0.0;
            int count = 0;

            for (int y = yStart; y < yEnd; y++)
            {
                int rowOffset = y * width * 4;
                for (int x = xStart; x < xEnd; x++)
                {
                    int idx = rowOffset + x * 4;
                    double b = bgraPixels[idx] / 255.0;
                    double g = bgraPixels[idx + 1] / 255.0;
                    double r = bgraPixels[idx + 2] / 255.0;

                    sumR += r;
                    sumG += g;
                    sumB += b;
                    count++;

                    double maxC = Math.Max(r, Math.Max(g, b));
                    double minC = Math.Min(r, Math.Min(g, b));
                    double sat = maxC > 0.0 ? (maxC - minC) / maxC : 0.0;
                    double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                    double score = sat * 1.2 + (1.0 - Math.Abs(lum - 0.45) * 1.5) * 0.4;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestR = r;
                        bestG = g;
                        bestB = b;
                    }
                }
            }

            if (bestScore < 0.25 && count > 0)
            {
                result[q] = FromNormalized(sumR / count, sumG / count, sumB / count);
            }
            else
            {
                result[q] = FromNormalized(bestR, bestG, bestB);
            }
        }

        return result;
    }

    private async Task<byte[]?> FetchAndCacheCoreAsync(Uri url, string key)
    {
        try
        {
            var filePath = DiskFilePath(key);
            if (File.Exists(filePath))
            {
                try
                {
                    var cached = await File.ReadAllBytesAsync(filePath, _disposeCts.Token).ConfigureAwait(false);
                    if (cached.Length > 0)
                    {
                        try { File.SetLastWriteTimeUtc(filePath, DateTime.UtcNow); } catch { }
                        return cached;
                    }
                }
                catch
                {
                    // Fall through to network fetch if local file read fails
                }
            }

            using var resp = await _httpClient.GetAsync(url, _disposeCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            var data = await resp.Content.ReadAsByteArrayAsync(_disposeCts.Token).ConfigureAwait(false);
            if (data.Length == 0)
                return null;

            if (MaxDiskCacheBytes > 0)
            {
                string? tmpPath = null;
                try
                {
                    Directory.CreateDirectory(DiskCacheDirectory);
                    tmpPath = filePath + ".tmp." + Guid.NewGuid().ToString("N")[..8];
                    await File.WriteAllBytesAsync(tmpPath, data, CancellationToken.None).ConfigureAwait(false);
                    File.Move(tmpPath, filePath, overwrite: true);
                    tmpPath = null;
                    RecordDiskWrite(data.Length);
                }
                catch
                {
                    if (tmpPath is not null)
                    {
                        try { File.Delete(tmpPath); } catch { }
                    }
                }
            }
            else
            {
                RecordDiskWrite(data.Length);
            }

            return data;
        }
        catch
        {
            return null;
        }
        finally
        {
            lock (_inFlightLock)
            {
                _inFlight.TryRemove(key, out _);
            }
        }
    }

    private void RecordDiskWrite(long bytes)
    {
        bool shouldTrim;
        lock (_trimLock)
        {
            _writesSinceLastTrim++;
            _writtenBytesSinceLastTrim += bytes;
            shouldTrim = MaxDiskCacheBytes == 0
                || _writesSinceLastTrim >= TrimWriteCountThreshold
                || _writtenBytesSinceLastTrim >= TrimWrittenBytesThreshold
                || _writtenBytesSinceLastTrim >= MaxDiskCacheBytes;

            if (shouldTrim)
            {
                _writesSinceLastTrim = 0;
                _writtenBytesSinceLastTrim = 0;
            }
        }

        if (shouldTrim)
        {
            var dir = DiskCacheDirectory;
            var limit = MaxDiskCacheBytes;
            _ = Task.Run(() => PerformTrimDiskCache(dir, limit), CancellationToken.None);
        }
    }

    private string DiskFilePath(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var hex = Convert.ToHexStringLower(hash);
        return Path.Combine(DiskCacheDirectory, $"{hex}.img");
    }

    private static void PerformTrimDiskCache(string dir, long maxBytes)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

        if (maxBytes <= 0)
        {
            try
            {
                foreach (var filePath in Directory.EnumerateFiles(dir))
                {
                    try { File.Delete(filePath); } catch { }
                }
            }
            catch
            {
                // Ignore directory errors
            }
            return;
        }

        List<(string FullPath, string Name, long Size, DateTime LastWriteUtc)> entries = [];
        long total = 0;

        try
        {
            foreach (var filePath in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(filePath);
                if (name.Contains(".tmp.", StringComparison.Ordinal)) continue;

                try
                {
                    var fi = new FileInfo(filePath);
                    if (!fi.Exists) continue;
                    entries.Add((filePath, name, fi.Length, fi.LastWriteTimeUtc));
                    total += fi.Length;
                }
                catch
                {
                    // Skip transient files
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
                // Ignore locked files
            }
        }
    }

    private static RgbColor FromNormalized(double r, double g, double b) => new(
        (byte)Math.Clamp((int)Math.Round(r * 255.0), 0, 255),
        (byte)Math.Clamp((int)Math.Round(g * 255.0), 0, 255),
        (byte)Math.Clamp((int)Math.Round(b * 255.0), 0, 255));

    private static RgbColor[] CreateFallbackPalette() =>
    [
        FromNormalized(0.25, 0.20, 0.42),
        FromNormalized(0.48, 0.18, 0.34),
        FromNormalized(0.14, 0.28, 0.42),
        FromNormalized(0.10, 0.10, 0.16)
    ];
}
