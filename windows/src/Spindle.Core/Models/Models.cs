using System.Globalization;
using System.Text.Json.Serialization;

namespace Spindle.Core.Models;

public sealed record ServerSession(
    string BaseUrl,
    string UserId,
    string UserName,
    string Token,
    string ServerName = "",
    string ServerId = ""
);

public sealed record Track
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string SortName { get; init; } = "";
    public string Album { get; init; } = "";
    public string? AlbumId { get; init; }
    public IReadOnlyList<string> Artists { get; init; } = [];
    public IReadOnlyList<string> ArtistIds { get; init; } = [];
    public string AlbumArtist { get; init; } = "";
    public string? AlbumArtistId { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public int? Year { get; init; }
    public int? TrackNumber { get; init; }
    public int? DiscNumber { get; init; }
    public long DurationMs { get; init; }
    public long DateCreated { get; init; }
    public string Container { get; init; } = "";
    public string Codec { get; init; } = "";
    public int Bitrate { get; init; }
    public int SampleRate { get; init; }
    public int BitDepth { get; init; }
    public int Channels { get; init; }
    public long Size { get; init; }
    public string Path { get; init; } = "";
    public string? ImageTag { get; init; }
    public string? AlbumImageTag { get; init; }
    public string? ArtItemId { get; init; }
    public string? ArtTag { get; init; }
    public string? MediaSourceId { get; init; }
    public int? LyricsStreamIndex { get; init; }
    public int PlayCount { get; init; }
    public bool Favorite { get; init; }
    public long LastPlayed { get; init; }

    [JsonIgnore]
    public string EffectiveSortName => string.IsNullOrEmpty(SortName) ? Name : SortName;

    [JsonIgnore]
    public string ArtistText
    {
        get
        {
            var joined = string.Join(" / ", Artists);
            return string.IsNullOrWhiteSpace(joined) ? AlbumArtist : joined;
        }
    }

    [JsonIgnore]
    public string EffectiveArtItemId
    {
        get
        {
            if (!string.IsNullOrEmpty(ImageTag)) return Id;
            return ArtItemId ?? AlbumId ?? Id;
        }
    }

    [JsonIgnore]
    public string? EffectiveArtTag => ImageTag ?? ArtTag ?? AlbumImageTag;

    [JsonIgnore]
    public string AudioSpecSummary
    {
        get
        {
            var parts = new List<string>(3);
            var fmt = (string.IsNullOrEmpty(Codec) ? Container : Codec).ToUpperInvariant();
            if (!string.IsNullOrEmpty(fmt)) parts.Add(fmt);

            if (BitDepth > 0 && SampleRate > 0)
            {
                var khz = SampleRate / 1000.0;
                var khzStr = Math.Abs(khz % 1.0) < 1e-6
                    ? khz.ToString("0", CultureInfo.InvariantCulture) + " kHz"
                    : khz.ToString("0.0", CultureInfo.InvariantCulture) + " kHz";
                parts.Add($"{BitDepth}-bit / {khzStr}");
            }
            else if (SampleRate > 0)
            {
                var khz = SampleRate / 1000.0;
                parts.Add(khz.ToString("0.0", CultureInfo.InvariantCulture) + " kHz");
            }

            if (Bitrate > 0)
            {
                parts.Add($"{Bitrate / 1000} kbps");
            }
            return string.Join(" · ", parts);
        }
    }
}

public sealed record Album
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string SortName { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public string? AlbumArtistId { get; init; }
    public IReadOnlyList<string> Artists { get; init; } = [];
    public int? Year { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public long DateCreated { get; init; }
    public string? ImageTag { get; init; }
    public string? ImageItemId { get; init; }
    public int TrackCount { get; init; }
    public long DurationMs { get; init; }
    public bool Favorite { get; init; }
    public int PlayCount { get; init; }
    public long LastPlayed { get; init; }

    [JsonIgnore]
    public string EffectiveSortName => string.IsNullOrEmpty(SortName) ? Name : SortName;

    [JsonIgnore]
    public string EffectiveArtItemId => ImageItemId ?? Id;
}

public sealed record Artist
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string SortName { get; init; } = "";
    public string? ImageTag { get; init; }
    public int AlbumCount { get; init; }
    public int TrackCount { get; init; }
    public bool Favorite { get; init; }

    [JsonIgnore]
    public string EffectiveSortName => string.IsNullOrEmpty(SortName) ? Name : SortName;
}

public sealed record PlaylistEntry(string EntryId, string TrackId);

public sealed record Playlist
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public bool CanDelete { get; init; }
    public string? ImageTag { get; init; }
    public long DateCreated { get; init; }
    public IReadOnlyList<PlaylistEntry> Entries { get; init; } = [];

    [JsonIgnore]
    public bool IsFileBacked
    {
        get
        {
            var lower = Path.ToLowerInvariant();
            return lower.EndsWith(".m3u8", StringComparison.Ordinal) || lower.EndsWith(".m3u", StringComparison.Ordinal);
        }
    }
}

public sealed record LibrarySnapshot
{
    public const int CurrentSchema = 2;

    public Dictionary<string, Track> Tracks { get; init; } = new();
    public Dictionary<string, Album> Albums { get; init; } = new();
    public Dictionary<string, Artist> Artists { get; init; } = new();
    public List<Playlist> Playlists { get; init; } = [];
    public long LastSyncMs { get; init; }
    public string? SyncCursor { get; init; }
    public int Schema { get; init; }

    [JsonIgnore]
    public IReadOnlyList<string> Genres
    {
        get
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var track in Tracks.Values)
            {
                foreach (var genre in track.Genres)
                {
                    if (!string.IsNullOrEmpty(genre)) set.Add(genre);
                }
            }
            var list = set.ToList();
            list.Sort(TextOrder.Compare);
            return list;
        }
    }

    public List<Track> TracksForAlbum(string albumId)
    {
        var list = Tracks.Values.Where(t => t.AlbumId == albumId).ToList();
        list.Sort(AlbumTrackOrder.Compare);
        return list;
    }

    public List<Track> TracksForArtist(string artistId, string artistName)
    {
        var list = Tracks.Values
            .Where(t => t.ArtistIds.Contains(artistId) || t.AlbumArtistId == artistId || t.Artists.Contains(artistName))
            .ToList();
        list.Sort(AlbumTrackOrder.Compare);
        return list;
    }

    public List<Album> AlbumsForArtist(string artistId, string artistName)
    {
        var list = Albums.Values
            .Where(a => a.AlbumArtistId == artistId || a.AlbumArtist == artistName || a.Artists.Contains(artistName))
            .ToList();
        list.Sort((a, b) =>
        {
            var yearCmp = (b.Year ?? 0).CompareTo(a.Year ?? 0);
            return yearCmp != 0 ? yearCmp : TextOrder.Compare(a.EffectiveSortName, b.EffectiveSortName);
        });
        return list;
    }

    public List<Track> TracksForGenre(string genre)
    {
        var list = Tracks.Values.Where(t => t.Genres.Contains(genre)).ToList();
        list.Sort(AlbumTrackOrder.Compare);
        return list;
    }

    // Multi-word prefix-prioritized search (matches macOS LibrarySnapshot extension)
    public List<Track> SearchTracks(string query, int limit = 200)
    {
        if (limit <= 0) return [];
        var terms = Tokenize(query);
        if (terms.Length == 0) return [];

        var firstTerm = terms[0];
        var normalizedQuery = string.Join(' ', terms);

        int PrefixRank(Track t)
        {
            if (t.Name.StartsWith(normalizedQuery, StringComparison.OrdinalIgnoreCase)) return 0;
            if (t.Name.StartsWith(firstTerm, StringComparison.OrdinalIgnoreCase)) return 1;
            return 2;
        }

        var matched = Tracks.Values.Where(t => MatchesAllTerms(terms, t.Name, t.ArtistText, t.Album, t.AlbumArtist, t.Path)).ToList();
        matched.Sort((lhs, rhs) =>
        {
            var lr = PrefixRank(lhs);
            var rr = PrefixRank(rhs);
            if (lr != rr) return lr.CompareTo(rr);
            var cmp = TextOrder.Compare(lhs.EffectiveSortName, rhs.EffectiveSortName);
            return cmp != 0 ? cmp : string.CompareOrdinal(lhs.Id, rhs.Id);
        });
        return matched.Count > limit ? matched.GetRange(0, limit) : matched;
    }

    public List<Album> SearchAlbums(string query, int limit = 30)
    {
        if (limit <= 0) return [];
        var terms = Tokenize(query);
        if (terms.Length == 0) return [];

        var matched = Albums.Values.Where(a => MatchesAllTerms(terms, a.Name, a.AlbumArtist)).ToList();
        matched.Sort((lhs, rhs) =>
        {
            var cmp = TextOrder.Compare(lhs.EffectiveSortName, rhs.EffectiveSortName);
            return cmp != 0 ? cmp : string.CompareOrdinal(lhs.Id, rhs.Id);
        });
        return matched.Count > limit ? matched.GetRange(0, limit) : matched;
    }

    public List<Artist> SearchArtists(string query, int limit = 20)
    {
        if (limit <= 0) return [];
        var terms = Tokenize(query);
        if (terms.Length == 0) return [];

        var matched = Artists.Values.Where(a => MatchesAllTerms(terms, a.Name)).ToList();
        matched.Sort((lhs, rhs) =>
        {
            var cmp = TextOrder.Compare(lhs.EffectiveSortName, rhs.EffectiveSortName);
            return cmp != 0 ? cmp : string.CompareOrdinal(lhs.Id, rhs.Id);
        });
        return matched.Count > limit ? matched.GetRange(0, limit) : matched;
    }

    public List<Playlist> SearchPlaylists(string query)
    {
        var terms = Tokenize(query);
        if (terms.Length == 0) return [];

        var matched = Playlists.Where(p => MatchesAllTerms(terms, p.Name)).ToList();
        matched.Sort((lhs, rhs) =>
        {
            var cmp = TextOrder.Compare(lhs.Name, rhs.Name);
            return cmp != 0 ? cmp : string.CompareOrdinal(lhs.Id, rhs.Id);
        });
        return matched;
    }

    private static string[] Tokenize(string query) =>
        string.IsNullOrWhiteSpace(query)
            ? []
            : query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool MatchesAllTerms(string[] terms, params string[] fields)
    {
        foreach (var term in terms)
        {
            var found = false;
            foreach (var field in fields)
            {
                if (!string.IsNullOrEmpty(field) && field.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    break;
                }
            }
            if (!found) return false;
        }
        return true;
    }
}

public sealed record LyricLine(int Id, long? TimeMs, string Text);

public sealed record PendingPlaylistEdit(List<string> Base, List<string> Desired);

public sealed class PendingOps
{
    public Dictionary<string, PendingPlaylistEdit> Playlists { get; set; } = new();
    public Dictionary<string, bool> Favorites { get; set; } = new();

    [JsonIgnore]
    public bool IsEmpty => Playlists.Count == 0 && Favorites.Count == 0;
}

public sealed record MetadataEdit(
    string Title,
    List<string> Artists,
    string Album,
    string AlbumArtist,
    List<string> Genres,
    int? Year,
    int? TrackNumber,
    int? DiscNumber
);

public enum SyncStatusKind
{
    Idle,
    Running,
    Failed
}

public sealed record SyncState(SyncStatusKind Kind, string Message = "")
{
    public static SyncState Idle { get; } = new(SyncStatusKind.Idle);
    public static SyncState Running(string message) => new(SyncStatusKind.Running, message);
    public static SyncState Failed(string message) => new(SyncStatusKind.Failed, message);
}

/// <summary>
/// zh-CN case/diacritic-insensitive natural numeric string ordering, matching macOS TextOrder.
/// </summary>
public static class TextOrder
{
    private static readonly CompareInfo ZhCompare = CultureInfo.GetCultureInfo("zh-CN").CompareInfo;

    public static int Compare(string? lhs, string? rhs)
    {
        lhs ??= "";
        rhs ??= "";
        if (ReferenceEquals(lhs, rhs)) return 0;

        int i = 0, j = 0;
        while (i < lhs.Length && j < rhs.Length)
        {
            if (char.IsAsciiDigit(lhs[i]) && char.IsAsciiDigit(rhs[j]))
            {
                int iStart = i;
                while (i < lhs.Length && char.IsAsciiDigit(lhs[i])) i++;
                int jStart = j;
                while (j < rhs.Length && char.IsAsciiDigit(rhs[j])) j++;

                var aSpan = lhs.AsSpan(iStart, i - iStart).TrimStart('0');
                var bSpan = rhs.AsSpan(jStart, j - jStart).TrimStart('0');
                if (aSpan.Length != bSpan.Length)
                    return aSpan.Length.CompareTo(bSpan.Length);
                var numCmp = aSpan.SequenceCompareTo(bSpan);
                if (numCmp != 0) return numCmp;
                // Equal numeric value; shorter leading zeros first if needed later
            }
            else
            {
                int iStart = i;
                while (i < lhs.Length && !char.IsAsciiDigit(lhs[i])) i++;
                int jStart = j;
                while (j < rhs.Length && !char.IsAsciiDigit(rhs[j])) j++;

                var segCmp = ZhCompare.Compare(
                    lhs.AsSpan(iStart, i - iStart),
                    rhs.AsSpan(jStart, j - jStart),
                    CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
                if (segCmp != 0) return segCmp;
            }
        }

        if (i < lhs.Length) return 1;
        if (j < rhs.Length) return -1;
        return string.CompareOrdinal(lhs, rhs);
    }
}

public static class AlbumTrackOrder
{
    public static int Compare(Track lhs, Track rhs)
    {
        var ld = lhs.DiscNumber ?? 1;
        var rd = rhs.DiscNumber ?? 1;
        if (ld != rd) return ld.CompareTo(rd);

        var lt = lhs.TrackNumber ?? int.MaxValue;
        var rt = rhs.TrackNumber ?? int.MaxValue;
        if (lt != rt) return lt.CompareTo(rt);

        return TextOrder.Compare(lhs.EffectiveSortName, rhs.EffectiveSortName);
    }
}

public static class ListExtensions
{
    /// <summary>
    /// Equivalent to SwiftUI/Spindle `spindleMove(fromOffsets:toOffset:)`.
    /// </summary>
    public static void SpindleMove<T>(this List<T> list, IEnumerable<int> sourceIndices, int destination)
    {
        var sortedAsc = sourceIndices.Distinct().Where(i => i >= 0 && i < list.Count).OrderBy(i => i).ToList();
        if (sortedAsc.Count == 0) return;

        var moving = sortedAsc.Select(i => list[i]).ToList();
        var removedBeforeDest = sortedAsc.Count(i => i < destination);
        for (var idx = sortedAsc.Count - 1; idx >= 0; idx--)
        {
            list.RemoveAt(sortedAsc[idx]);
        }
        var target = Math.Clamp(destination - removedBeforeDest, 0, list.Count);
        list.InsertRange(target, moving);
    }
}

public static class Formatters
{
    public static string Duration(long ms)
    {
        var totalSec = (int)Math.Max(0, ms / 1000);
        var h = totalSec / 3600;
        var m = (totalSec % 3600) / 60;
        var s = totalSec % 60;
        return h > 0 ? $"{h}:{m:D2}:{s:D2}" : $"{m}:{s:D2}";
    }

    public static string TotalDuration(long ms)
    {
        var totalMin = (int)Math.Max(0, ms / 60_000);
        var h = totalMin / 60;
        var m = totalMin % 60;
        return h > 0 ? $"{h} 小时 {m} 分钟" : $"{m} 分钟";
    }

    public static string Bytes(long count)
    {
        if (count < 1024) return $"{Math.Max(0, count)} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double value = count / 1024.0;
        int unitIdx = 0;
        while (value >= 1024.0 && unitIdx < units.Length - 1)
        {
            value /= 1024.0;
            unitIdx++;
        }
        return $"{value:0.##} {units[unitIdx]}";
    }
}
