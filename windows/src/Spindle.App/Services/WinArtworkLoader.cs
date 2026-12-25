using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Spindle.Core.Cache;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace Spindle.App.Services;

/// <summary>
/// WinUI 3 artwork loader: wraps <see cref="ArtworkCache"/> with an in-memory BitmapImage LRU cache
/// and WIC-based 24x24 downsampling for 4-quadrant ambient palette extraction.
/// </summary>
public sealed class WinArtworkLoader : IDisposable
{
    private const int MemoryCacheCapacity = 180;

    private readonly ArtworkCache _diskCache;
    private readonly SemaphoreSlim _loadGate = new(6, 6);
    private readonly LinkedList<string> _lruOrder = new();
    private readonly Dictionary<string, (LinkedListNode<string> Node, BitmapImage Image)> _memory = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Color[]> _paletteCache = new(StringComparer.Ordinal);
    private readonly object _memLock = new();

    public WinArtworkLoader(string appDataDir)
    {
        _diskCache = new ArtworkCache(appDataDir);
    }

    public ArtworkCache DiskCache => _diskCache;

    public BitmapImage? TryGetCachedImage(Uri url)
    {
        var key = url.AbsoluteUri;
        lock (_memLock)
        {
            if (_memory.TryGetValue(key, out var entry))
            {
                _lruOrder.Remove(entry.Node);
                _lruOrder.AddLast(entry.Node);
                return entry.Image;
            }
        }
        return null;
    }

    /// <summary>
    /// Must be called on the WinUI UI thread (BitmapImage requires DispatcherQueue thread).
    /// </summary>
    public async Task<BitmapImage?> GetImageAsync(Uri url, int decodePixelWidth = 0, CancellationToken ct = default)
    {
        var key = url.AbsoluteUri;
        if (TryGetCachedImage(url) is { } hit)
            return hit;

        if (ct.IsCancellationRequested)
            return null;

        var acquired = false;
        byte[]? bytes;
        try
        {
            await _loadGate.WaitAsync(ct);
            acquired = true;
            if (ct.IsCancellationRequested)
                return null;
            bytes = await _diskCache.GetBytesAsync(url, ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (acquired) _loadGate.Release();
        }
        if (bytes is null || bytes.Length == 0 || ct.IsCancellationRequested)
            return null;

        try
        {
            using var ras = new InMemoryRandomAccessStream();
            await ras.WriteAsync(bytes.AsBuffer());
            ras.Seek(0);

            var bmp = new BitmapImage();
            if (decodePixelWidth > 0)
            {
                bmp.DecodePixelWidth = decodePixelWidth;
                bmp.DecodePixelType = DecodePixelType.Logical;
            }
            await bmp.SetSourceAsync(ras);

            PutMemory(key, bmp);
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public async Task<Color[]> GetPaletteAsync(Uri url, CancellationToken ct = default)
    {
        var key = url.AbsoluteUri;
        if (_paletteCache.TryGetValue(key, out var cached) && cached.Length == 4)
            return cached;

        byte[]? bytes;
        try
        {
            bytes = await _diskCache.GetBytesAsync(url, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return DefaultPalette();
        }
        catch
        {
            return DefaultPalette();
        }
        if (bytes is null || bytes.Length == 0)
            return DefaultPalette();

        var palette = await ExtractPaletteAsync(bytes).ConfigureAwait(false);
        _paletteCache[key] = palette;
        return palette;
    }

    public async Task<byte[]?> GetBytesAsync(Uri url, CancellationToken ct = default)
    {
        try
        {
            return await _diskCache.GetBytesAsync(url, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    public void ClearCache()
    {
        lock (_memLock)
        {
            _memory.Clear();
            _lruOrder.Clear();
        }
        _paletteCache.Clear();
        _diskCache.ClearCache();
    }

    public void Dispose()
    {
        _diskCache.Dispose();
        _loadGate.Dispose();
    }

    private void PutMemory(string key, BitmapImage img)
    {
        lock (_memLock)
        {
            if (_memory.TryGetValue(key, out var existing))
            {
                _lruOrder.Remove(existing.Node);
                _lruOrder.AddLast(existing.Node);
                _memory[key] = (existing.Node, img);
                return;
            }

            var node = _lruOrder.AddLast(key);
            _memory[key] = (node, img);

            while (_memory.Count > MemoryCacheCapacity && _lruOrder.First is { } oldest)
            {
                _lruOrder.RemoveFirst();
                _memory.Remove(oldest.Value);
            }
        }
    }

    private static async Task<Color[]> ExtractPaletteAsync(byte[] imageBytes)
    {
        try
        {
            using var ras = new InMemoryRandomAccessStream();
            await ras.WriteAsync(imageBytes.AsBuffer());
            ras.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(ras);
            const uint targetSize = 24;
            var transform = new BitmapTransform
            {
                ScaledWidth = targetSize,
                ScaledHeight = targetSize,
                InterpolationMode = BitmapInterpolationMode.Linear
            };

            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage);

            var bytes = pixelData.DetachPixelData();
            var rgb = ArtworkCache.ExtractPaletteFromBgra32(bytes, (int)targetSize, (int)targetSize);
            return rgb.Select(c => Color.FromArgb(255, c.R, c.G, c.B)).ToArray();
        }
        catch
        {
            return DefaultPalette();
        }
    }

    public static Color[] DefaultPalette() =>
    [
        Color.FromArgb(255, 64, 51, 107),
        Color.FromArgb(255, 122, 46, 87),
        Color.FromArgb(255, 36, 71, 107),
        Color.FromArgb(255, 25, 25, 41)
    ];
}
