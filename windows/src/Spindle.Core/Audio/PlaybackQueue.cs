using System.Text.Json.Serialization;
using Spindle.Core.Models;

namespace Spindle.Core.Audio;

public enum RepeatMode
{
    Off = 0,
    All = 1,
    One = 2
}

public static class RepeatModeExtensions
{
    public static RepeatMode Next(this RepeatMode mode) => mode switch
    {
        RepeatMode.Off => RepeatMode.All,
        RepeatMode.All => RepeatMode.One,
        RepeatMode.One => RepeatMode.Off,
        _ => RepeatMode.Off
    };

    public static string Label(this RepeatMode mode) => mode switch
    {
        RepeatMode.Off => "不循环",
        RepeatMode.All => "列表循环",
        RepeatMode.One => "单曲循环",
        _ => "不循环"
    };
}

/// <summary>
/// True-shuffle playback queue state machine matching macOS SpindleCore <c>PlaybackQueue</c>:
/// enabling shuffle physically shuffles the queue (keeping the current track at index 0);
/// disabling shuffle accurately restores <see cref="OriginalOrder"/> while preserving any
/// tracks inserted or appended during shuffle mode.
/// </summary>
public sealed class PlaybackQueue : IEquatable<PlaybackQueue>
{
    public List<string> TrackIds { get; set; } = [];
    public int CurrentIndex { get; set; }
    public bool ShuffleEnabled { get; set; }
    public List<string>? OriginalOrder { get; set; }
    public RepeatMode RepeatMode { get; set; } = RepeatMode.Off;

    public PlaybackQueue()
    {
    }

    public PlaybackQueue(
        IEnumerable<string> trackIds,
        int currentIndex = 0,
        bool shuffleEnabled = false,
        IEnumerable<string>? originalOrder = null,
        RepeatMode repeatMode = RepeatMode.Off)
    {
        TrackIds = [.. trackIds];
        CurrentIndex = currentIndex;
        ShuffleEnabled = shuffleEnabled;
        OriginalOrder = originalOrder is not null ? [.. originalOrder] : null;
        RepeatMode = repeatMode;
    }

    [JsonIgnore]
    public string? CurrentTrackId =>
        CurrentIndex >= 0 && CurrentIndex < TrackIds.Count ? TrackIds[CurrentIndex] : null;

    public void SetQueue(IEnumerable<string> ids, int startIndex = 0, Random? rng = null)
    {
        var list = ids.ToList();
        TrackIds = list;
        CurrentIndex = list.Count == 0 ? 0 : Math.Clamp(startIndex, 0, list.Count - 1);
        OriginalOrder = null;
        if (ShuffleEnabled)
        {
            ShuffleQueue(keepOriginal: false, rng);
        }
    }

    public void SetShuffle(bool enabled, Random? rng = null)
    {
        if (enabled == ShuffleEnabled) return;
        ShuffleEnabled = enabled;
        if (enabled)
        {
            ShuffleQueue(keepOriginal: false, rng);
        }
        else
        {
            RestoreQueue();
        }
    }

    public void Reshuffle(Random? rng = null)
    {
        if (!ShuffleEnabled) return;
        ShuffleQueue(keepOriginal: true, rng);
    }

    private void ShuffleQueue(bool keepOriginal, Random? rng)
    {
        if (!keepOriginal || OriginalOrder is null)
        {
            OriginalOrder = [.. TrackIds];
        }
        if (TrackIds.Count < 2) return;

        var idx = Math.Clamp(CurrentIndex, 0, TrackIds.Count - 1);
        var cur = TrackIds[idx];
        var rest = new List<string>(TrackIds.Count - 1);
        for (int i = 0; i < TrackIds.Count; i++)
        {
            if (i != idx) rest.Add(TrackIds[i]);
        }

        var random = rng ?? Random.Shared;
        for (int i = rest.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (rest[i], rest[j]) = (rest[j], rest[i]);
        }

        var shuffled = new List<string>(rest.Count + 1) { cur };
        shuffled.AddRange(rest);
        TrackIds = shuffled;
        CurrentIndex = 0;
    }

    private void RestoreQueue()
    {
        if (OriginalOrder is not { } original) return;
        OriginalOrder = null;
        if (TrackIds.Count == 0) return;

        var curId = CurrentTrackId;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in TrackIds)
        {
            counts.TryGetValue(id, out var c);
            counts[id] = c + 1;
        }

        var restored = new List<string>(TrackIds.Count);
        foreach (var id in original)
        {
            if (counts.TryGetValue(id, out var left) && left > 0)
            {
                restored.Add(id);
                counts[id] = left - 1;
            }
        }
        // Fallback for items added during shuffle that are absent from originalOrder
        foreach (var id in TrackIds)
        {
            if (counts.TryGetValue(id, out var left) && left > 0)
            {
                restored.Add(id);
                counts[id] = left - 1;
            }
        }

        TrackIds = restored;
        if (curId is not null)
        {
            var newIdx = TrackIds.IndexOf(curId);
            CurrentIndex = newIdx >= 0 ? newIdx : 0;
        }
        else
        {
            CurrentIndex = 0;
        }
    }

    public void Append(IEnumerable<string> ids)
    {
        var list = ids as IList<string> ?? ids.ToList();
        if (list.Count == 0) return;
        OriginalOrder?.AddRange(list);
        TrackIds.AddRange(list);
    }

    public void PlayNext(IEnumerable<string> ids)
    {
        var list = ids as IList<string> ?? ids.ToList();
        if (list.Count == 0) return;
        if (TrackIds.Count == 0)
        {
            SetQueue(list, startIndex: 0);
            return;
        }

        var insertAt = Math.Clamp(CurrentIndex + 1, 0, TrackIds.Count);
        var curId = CurrentTrackId;
        TrackIds.InsertRange(insertAt, list);
        if (OriginalOrder is not null)
        {
            if (curId is not null)
            {
                var origIdx = OriginalOrder.IndexOf(curId);
                if (origIdx >= 0)
                {
                    OriginalOrder.InsertRange(origIdx + 1, list);
                }
                else
                {
                    OriginalOrder.AddRange(list);
                }
            }
            else
            {
                OriginalOrder.AddRange(list);
            }
        }
    }

    public void Move(IEnumerable<int> sourceIndices, int destination)
    {
        if (TrackIds.Count == 0) return;
        var curId = CurrentTrackId;
        var oldCurrentOccurrence = 0;
        if (curId is not null)
        {
            var prefixLen = Math.Min(CurrentIndex + 1, TrackIds.Count);
            for (int i = 0; i < prefixLen; i++)
            {
                if (TrackIds[i] == curId)
                {
                    oldCurrentOccurrence++;
                }
            }
        }

        TrackIds.SpindleMove(sourceIndices, destination);

        if (curId is not null)
        {
            var seen = 0;
            for (int idx = 0; idx < TrackIds.Count; idx++)
            {
                if (TrackIds[idx] == curId)
                {
                    seen++;
                    if (seen == oldCurrentOccurrence)
                    {
                        CurrentIndex = idx;
                        break;
                    }
                }
            }
        }
    }

    public bool RemoveAt(int index)
    {
        if (index < 0 || index >= TrackIds.Count) return false;
        var wasCurrent = index == CurrentIndex;
        TrackIds.RemoveAt(index);
        if (TrackIds.Count == 0)
        {
            CurrentIndex = 0;
            OriginalOrder = null;
            return wasCurrent;
        }

        if (index < CurrentIndex)
        {
            CurrentIndex -= 1;
        }
        else if (CurrentIndex >= TrackIds.Count)
        {
            CurrentIndex = TrackIds.Count - 1;
        }
        return wasCurrent;
    }

    public void Clear()
    {
        TrackIds = [];
        CurrentIndex = 0;
        OriginalOrder = null;
    }

    public int? NextIndex(bool manual)
    {
        if (TrackIds.Count == 0) return null;
        if (!manual && RepeatMode == RepeatMode.One)
        {
            return CurrentIndex;
        }
        if (CurrentIndex + 1 < TrackIds.Count)
        {
            return CurrentIndex + 1;
        }
        if (RepeatMode == RepeatMode.All || (manual && RepeatMode == RepeatMode.One))
        {
            return 0;
        }
        return null;
    }

    public int? PreviousIndex()
    {
        if (TrackIds.Count == 0) return null;
        if (CurrentIndex > 0)
        {
            return CurrentIndex - 1;
        }
        if (RepeatMode == RepeatMode.All)
        {
            return TrackIds.Count - 1;
        }
        return null;
    }

    public PlaybackQueue Clone() => new()
    {
        TrackIds = [.. TrackIds],
        CurrentIndex = CurrentIndex,
        ShuffleEnabled = ShuffleEnabled,
        OriginalOrder = OriginalOrder is not null ? [.. OriginalOrder] : null,
        RepeatMode = RepeatMode
    };

    public bool Equals(PlaybackQueue? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        var origEqual = (OriginalOrder, other.OriginalOrder) switch
        {
            (null, null) => true,
            (not null, not null) => OriginalOrder.SequenceEqual(other.OriginalOrder, StringComparer.Ordinal),
            _ => false
        };

        return CurrentIndex == other.CurrentIndex
            && ShuffleEnabled == other.ShuffleEnabled
            && RepeatMode == other.RepeatMode
            && TrackIds.SequenceEqual(other.TrackIds, StringComparer.Ordinal)
            && origEqual;
    }

    public override bool Equals(object? obj) => Equals(obj as PlaybackQueue);

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(CurrentIndex);
        hc.Add(ShuffleEnabled);
        hc.Add(RepeatMode);
        foreach (var id in TrackIds) hc.Add(id, StringComparer.Ordinal);
        if (OriginalOrder is not null)
        {
            hc.Add(OriginalOrder.Count);
            foreach (var id in OriginalOrder) hc.Add(id, StringComparer.Ordinal);
        }
        return hc.ToHashCode();
    }
}
