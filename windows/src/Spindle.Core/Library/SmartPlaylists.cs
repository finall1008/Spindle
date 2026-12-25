using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Spindle.Core.Models;
using Spindle.Core.Settings;
using Spindle.Core.Sorting;

namespace Spindle.Core.Library;

public enum FieldKind
{
    Text,
    Number,
    Days,
    Bool
}

public enum SmartField
{
    Title,
    Artist,
    Album,
    AlbumArtist,
    Genre,
    Path,
    Codec,
    Year,
    PlayCount,
    DurationMin,
    Added,
    LastPlayed,
    Favorite
}

public enum SmartOp
{
    Contains,
    NotContains,
    Equals,
    AtLeast,
    AtMost,
    Is,
    Within,
    NotWithin,
    IsTrue,
    IsFalse
}

public static class SmartPlaylistExtensions
{
    public static string Label(this SmartField field) => field switch
    {
        SmartField.Title => "标题",
        SmartField.Artist => "艺术家",
        SmartField.Album => "专辑",
        SmartField.AlbumArtist => "专辑艺术家",
        SmartField.Genre => "流派",
        SmartField.Path => "文件路径",
        SmartField.Codec => "格式",
        SmartField.Year => "年份",
        SmartField.PlayCount => "播放次数",
        SmartField.DurationMin => "时长（分钟）",
        SmartField.Added => "添加时间",
        SmartField.LastPlayed => "最近播放",
        SmartField.Favorite => "我喜欢",
        _ => field.ToString()
    };

    public static FieldKind Kind(this SmartField field) => field switch
    {
        SmartField.Title or SmartField.Artist or SmartField.Album or SmartField.AlbumArtist
            or SmartField.Genre or SmartField.Path or SmartField.Codec => FieldKind.Text,
        SmartField.Year or SmartField.PlayCount or SmartField.DurationMin => FieldKind.Number,
        SmartField.Added or SmartField.LastPlayed => FieldKind.Days,
        SmartField.Favorite => FieldKind.Bool,
        _ => FieldKind.Text
    };

    public static string Label(this SmartOp op) => op switch
    {
        SmartOp.Contains => "包含",
        SmartOp.NotContains => "不包含",
        SmartOp.Equals => "等于",
        SmartOp.AtLeast => "≥",
        SmartOp.AtMost => "≤",
        SmartOp.Is => "=",
        SmartOp.Within => "最近 N 天内",
        SmartOp.NotWithin => "超过 N 天",
        SmartOp.IsTrue => "是",
        SmartOp.IsFalse => "否",
        _ => op.ToString()
    };

    public static FieldKind Kind(this SmartOp op) => op switch
    {
        SmartOp.Contains or SmartOp.NotContains or SmartOp.Equals => FieldKind.Text,
        SmartOp.AtLeast or SmartOp.AtMost or SmartOp.Is => FieldKind.Number,
        SmartOp.Within or SmartOp.NotWithin => FieldKind.Days,
        SmartOp.IsTrue or SmartOp.IsFalse => FieldKind.Bool,
        _ => FieldKind.Text
    };

    extension(SmartOp)
    {
        public static IReadOnlyList<SmartOp> ForKind(FieldKind kind) =>
            Enum.GetValues<SmartOp>().Where(o => o.Kind() == kind).ToList();
    }
}

public sealed record SmartRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public SmartField Field { get; init; }
    public SmartOp Op { get; init; }
    public string Value { get; init; } = "";

    public SmartRule()
    {
    }

    public SmartRule(SmartField field, SmartOp op, string value = "", string? id = null)
    {
        Id = string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString() : id;
        Field = field;
        Op = op;
        Value = value;
    }

    public bool Matches(Track track, long nowMs)
    {
        const long dayMs = 86_400_000L;

        IReadOnlyList<string> Texts() => Field switch
        {
            SmartField.Title => [track.Name],
            SmartField.Artist => track.Artists.Count == 0 ? [track.AlbumArtist] : track.Artists,
            SmartField.Album => [track.Album],
            SmartField.AlbumArtist => [track.AlbumArtist],
            SmartField.Genre => track.Genres,
            SmartField.Path => [track.Path],
            SmartField.Codec => [track.Codec, track.Container],
            _ => []
        };

        double? Number() => Field switch
        {
            SmartField.Year => track.Year.HasValue ? (double)track.Year.Value : null,
            SmartField.PlayCount => track.PlayCount,
            SmartField.DurationMin => track.DurationMs / 60_000.0,
            _ => null
        };

        long TimeMs() => Field switch
        {
            SmartField.Added => track.DateCreated,
            SmartField.LastPlayed => track.LastPlayed,
            _ => 0L
        };

        var trimmed = (Value ?? "").Trim();
        switch (Op)
        {
            case SmartOp.Contains:
                if (trimmed.Length == 0) return true;
                return Texts().Any(t => !string.IsNullOrEmpty(t) && t.Contains(trimmed, StringComparison.OrdinalIgnoreCase));

            case SmartOp.NotContains:
                if (trimmed.Length == 0) return true;
                return !Texts().Any(t => !string.IsNullOrEmpty(t) && t.Contains(trimmed, StringComparison.OrdinalIgnoreCase));

            case SmartOp.Equals:
                return Texts().Any(t => string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase));

            case SmartOp.AtLeast:
                if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var minTarget))
                    return false;
                return Number() is double minVal && minVal >= minTarget;

            case SmartOp.AtMost:
                if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var maxTarget))
                    return false;
                return Number() is double maxVal && maxVal <= maxTarget;

            case SmartOp.Is:
                if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var eqTarget))
                    return false;
                return Number() is double eqVal && Math.Abs(eqVal - eqTarget) < 1e-6;

            case SmartOp.Within:
                if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var withinDays))
                    return false;
                var wt = TimeMs();
                return wt > 0 && nowMs - wt <= withinDays * dayMs;

            case SmartOp.NotWithin:
                if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var notWithinDays))
                    return false;
                var nwt = TimeMs();
                return nwt == 0 || nowMs - nwt > notWithinDays * dayMs;

            case SmartOp.IsTrue:
                return Field == SmartField.Favorite && track.Favorite;

            case SmartOp.IsFalse:
                return Field == SmartField.Favorite && !track.Favorite;

            default:
                return false;
        }
    }
}

public sealed record SmartPlaylist
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public string Name { get; init; } = "";
    public List<SmartRule> Rules { get; init; } = [];
    public bool MatchAll { get; init; } = true;
    public TrackSortKey Sort { get; init; } = TrackSortKey.Artist;
    public bool Descending { get; init; }
    public int? Limit { get; init; }

    public SmartPlaylist()
    {
    }

    public SmartPlaylist(
        string name,
        List<SmartRule>? rules = null,
        bool matchAll = true,
        TrackSortKey sort = TrackSortKey.Artist,
        bool descending = false,
        int? limit = null,
        string? id = null)
    {
        Id = string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString() : id;
        Name = name;
        Rules = rules ?? [];
        MatchAll = matchAll;
        Sort = sort;
        Descending = descending;
        Limit = limit;
    }

    public List<Track> Evaluate(IEnumerable<Track> tracks, long? nowMs = null)
    {
        var now = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var matched = new List<Track>();
        foreach (var track in tracks)
        {
            bool ok;
            if (Rules.Count == 0)
            {
                ok = true;
            }
            else if (MatchAll)
            {
                ok = Rules.All(r => r.Matches(track, now));
            }
            else
            {
                ok = Rules.Any(r => r.Matches(track, now));
            }

            if (ok)
            {
                matched.Add(track);
            }
        }

        var sorted = matched.SortedBy(Sort, Descending);
        if (Limit is > 0 && sorted.Count > Limit.Value)
        {
            return sorted.GetRange(0, Limit.Value);
        }
        return sorted;
    }
}

public sealed class SmartPlaylistStore : ObservableObject
{
    private readonly string _filePath;
    private readonly Lock _persistLock = new();
    private List<SmartPlaylist> _items = [];

    public IReadOnlyList<SmartPlaylist> Items => _items;

    public event Action? ItemsChanged;

    public SmartPlaylistStore(string directory)
    {
        _filePath = Path.Combine(directory, "smart_playlists.json");
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var bytes = File.ReadAllBytes(_filePath);
            var decoded = JsonSerializer.Deserialize<List<SmartPlaylist>>(bytes, SpindleJson.Options);
            if (decoded is not null)
            {
                _items = decoded;
            }
        }
        catch
        {
            // Ignore corrupt store file
        }
    }

    public void Save(SmartPlaylist playlist)
    {
        var next = new List<SmartPlaylist>(_items);
        var idx = next.FindIndex(p => p.Id == playlist.Id);
        if (idx >= 0)
        {
            next[idx] = playlist;
        }
        else
        {
            next.Add(playlist);
        }
        _items = next;
        Persist();
        OnPropertyChanged(nameof(Items));
        ItemsChanged?.Invoke();
    }

    public void Delete(string id)
    {
        var next = _items.Where(p => p.Id != id).ToList();
        _items = next;
        Persist();
        OnPropertyChanged(nameof(Items));
        ItemsChanged?.Invoke();
    }

    private void Persist()
    {
        var snapshot = _items;
        lock (_persistLock)
        {
            try
            {
                SpindleJson.WriteAtomic(_filePath, snapshot);
            }
            catch
            {
                // 忽略临时写入错误，下次保存重试
            }
        }
    }
}
