using Spindle.Core.Models;

namespace Spindle.Core.Sorting;

public enum TrackSortKey
{
    Title,
    Artist,
    Album,
    AlbumArtist,
    Year,
    DateAdded,
    PlayCount,
    LastPlayed,
    Duration,
    Genre,
    Path,
    Random
}

public enum AlbumSortKey
{
    Name,
    Artist,
    Year,
    DateAdded,
    PlayCount,
    Random
}

public static class SortExtensions
{
    public static string Label(this TrackSortKey key) => key switch
    {
        TrackSortKey.Title => "标题",
        TrackSortKey.Artist => "艺术家",
        TrackSortKey.Album => "专辑",
        TrackSortKey.AlbumArtist => "专辑艺术家",
        TrackSortKey.Year => "年份",
        TrackSortKey.DateAdded => "添加时间",
        TrackSortKey.PlayCount => "播放次数",
        TrackSortKey.LastPlayed => "最近播放",
        TrackSortKey.Duration => "时长",
        TrackSortKey.Genre => "流派",
        TrackSortKey.Path => "文件路径",
        TrackSortKey.Random => "随机",
        _ => key.ToString()
    };

    public static int CompareTracks(this TrackSortKey key, Track lhs, Track rhs)
    {
        int primary = key switch
        {
            TrackSortKey.Title => TextOrder.Compare(lhs.EffectiveSortName, rhs.EffectiveSortName),
            TrackSortKey.Artist => TextOrder.Compare(lhs.ArtistText, rhs.ArtistText),
            TrackSortKey.Album => TextOrder.Compare(lhs.Album, rhs.Album),
            TrackSortKey.AlbumArtist => TextOrder.Compare(
                string.IsNullOrWhiteSpace(lhs.AlbumArtist) ? lhs.ArtistText : lhs.AlbumArtist,
                string.IsNullOrWhiteSpace(rhs.AlbumArtist) ? rhs.ArtistText : rhs.AlbumArtist),
            TrackSortKey.Year => (lhs.Year ?? int.MaxValue).CompareTo(rhs.Year ?? int.MaxValue),
            TrackSortKey.DateAdded => lhs.DateCreated.CompareTo(rhs.DateCreated),
            TrackSortKey.PlayCount => lhs.PlayCount.CompareTo(rhs.PlayCount),
            TrackSortKey.LastPlayed => lhs.LastPlayed.CompareTo(rhs.LastPlayed),
            TrackSortKey.Duration => lhs.DurationMs.CompareTo(rhs.DurationMs),
            TrackSortKey.Genre => TextOrder.Compare(
                lhs.Genres.Count > 0 ? lhs.Genres[0] : "\uFFFF",
                rhs.Genres.Count > 0 ? rhs.Genres[0] : "\uFFFF"),
            TrackSortKey.Path => TextOrder.Compare(lhs.Path, rhs.Path),
            TrackSortKey.Random => 0,
            _ => 0
        };

        if (primary != 0) return primary;
        var albumTie = TextOrder.Compare(lhs.Album, rhs.Album);
        if (albumTie != 0) return albumTie;
        return AlbumTrackOrder.Compare(lhs, rhs);
    }

    public static List<Track> SortedBy(this IEnumerable<Track> tracks, TrackSortKey key, bool descending = false, Random? rng = null)
    {
        var list = tracks.ToList();
        if (key == TrackSortKey.Random)
        {
            var r = rng ?? Random.Shared;
            for (var i = list.Count - 1; i > 0; i--)
            {
                var j = r.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
            return list;
        }
        list.Sort((a, b) =>
        {
            var res = key.CompareTracks(a, b);
            return descending ? -res : res;
        });
        return list;
    }

    public static string Label(this AlbumSortKey key) => key switch
    {
        AlbumSortKey.Name => "名称",
        AlbumSortKey.Artist => "艺术家",
        AlbumSortKey.Year => "年份",
        AlbumSortKey.DateAdded => "添加时间",
        AlbumSortKey.PlayCount => "播放次数",
        AlbumSortKey.Random => "随机",
        _ => key.ToString()
    };

    public static int CompareAlbums(this AlbumSortKey key, Album lhs, Album rhs)
    {
        return key switch
        {
            AlbumSortKey.Name => TextOrder.Compare(lhs.EffectiveSortName, rhs.EffectiveSortName),
            AlbumSortKey.Artist => CompareAlbumArtist(lhs, rhs),
            AlbumSortKey.Year => CompareAlbumYear(lhs, rhs),
            AlbumSortKey.DateAdded => lhs.DateCreated != rhs.DateCreated
                ? lhs.DateCreated.CompareTo(rhs.DateCreated)
                : TextOrder.Compare(lhs.EffectiveSortName, rhs.EffectiveSortName),
            AlbumSortKey.PlayCount => lhs.PlayCount != rhs.PlayCount
                ? lhs.PlayCount.CompareTo(rhs.PlayCount)
                : TextOrder.Compare(lhs.EffectiveSortName, rhs.EffectiveSortName),
            AlbumSortKey.Random => 0,
            _ => 0
        };
    }

    private static int CompareAlbumArtist(Album lhs, Album rhs)
    {
        var a = TextOrder.Compare(lhs.AlbumArtist, rhs.AlbumArtist);
        if (a != 0) return a;
        return CompareAlbumYear(lhs, rhs);
    }

    private static int CompareAlbumYear(Album lhs, Album rhs)
    {
        var ly = lhs.Year ?? 0;
        var ry = rhs.Year ?? 0;
        return ly != ry ? ly.CompareTo(ry) : TextOrder.Compare(lhs.EffectiveSortName, rhs.EffectiveSortName);
    }

    public static List<Album> SortedBy(this IEnumerable<Album> albums, AlbumSortKey key, bool descending = false, Random? rng = null)
    {
        var list = albums.ToList();
        if (key == AlbumSortKey.Random)
        {
            var r = rng ?? Random.Shared;
            for (var i = list.Count - 1; i > 0; i--)
            {
                var j = r.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
            return list;
        }
        list.Sort((a, b) =>
        {
            var res = key.CompareAlbums(a, b);
            return descending ? -res : res;
        });
        return list;
    }
}
