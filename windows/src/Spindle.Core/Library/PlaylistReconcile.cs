using Spindle.Core.Models;

namespace Spindle.Core.Library;

public sealed class ReconcileException : Exception
{
    public IReadOnlyList<string> Server { get; }
    public IReadOnlyList<string> Target { get; }

    public ReconcileException(IReadOnlyList<string> server, IReadOnlyList<string> target)
        : base($"服务器上的歌单与预期不一致（{server.Count} 首，应为 {target.Count} 首），已保留修改稍后重试")
    {
        Server = server;
        Target = target;
    }
}

public interface IPlaylistRemote
{
    Task<List<PlaylistEntry>> GetEntriesAsync(string playlistId, CancellationToken ct = default);
    Task AddAsync(string playlistId, IReadOnlyList<string> trackIds, CancellationToken ct = default);
    Task RemoveAsync(string playlistId, IReadOnlyList<string> entryIds, CancellationToken ct = default);
    Task MoveAsync(string playlistId, string entryId, int newIndex, CancellationToken ct = default);
    Task PauseAsync(int ms, CancellationToken ct = default) => Task.Delay(ms, ct);
}

/// <summary>
/// 播放列表的「目标序列对账」：
/// Emby 每次改动播放列表后会按位置重新编号条目 ID，且文件型 m3u8 歌单每次写入后可能二次载入。
/// 本地保存编辑起点 base 与期望序列 desired，写回时先三方合并，再用最少接口调用收敛并校验状态稳定。
/// </summary>
public static class PlaylistReconcile
{
    public const int MaxIncrementalMoves = 3;
    public const int AddChunk = 1000;
    public const int SettleMs = 400;
    public const int MaxRounds = 10;

    /// <summary>
    /// 三方合并：本地期望为主；服务器在 base 之后新增的曲目追加到末尾，服务器上删掉的曲目从期望中去掉。
    /// </summary>
    public static List<string> Merge(
        IReadOnlyList<string> @base,
        IReadOnlyList<string> server,
        IReadOnlyList<string> desired)
    {
        if (server.SequenceEqual(@base))
        {
            return [.. desired];
        }

        var baseCount = Counts(@base);
        var serverCount = Counts(server);
        var result = new List<string>(desired);

        foreach (var (id, n) in baseCount)
        {
            var removed = n - serverCount.GetValueOrDefault(id);
            while (removed > 0)
            {
                var idx = result.LastIndexOf(id);
                if (idx < 0) break;
                result.RemoveAt(idx);
                removed--;
            }
        }

        // 按 server 出现顺序追加远端新增项，保证确定性
        var addedRemaining = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (id, n) in serverCount)
        {
            var diff = n - baseCount.GetValueOrDefault(id);
            if (diff > 0)
            {
                addedRemaining[id] = diff;
            }
        }
        foreach (var id in server)
        {
            if (addedRemaining.TryGetValue(id, out var left) && left > 0)
            {
                result.Add(id);
                addedRemaining[id] = left - 1;
            }
        }

        return result;
    }

    /// <summary>
    /// 多重集差：a 中去掉 b 的元素（按数量），返回 a 中多余元素的下标。
    /// </summary>
    public static List<int> SurplusIndices(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var need = Counts(b);
        var surplus = new List<int>();
        for (var i = 0; i < a.Count; i++)
        {
            var id = a[i];
            if (need.TryGetValue(id, out var left) && left > 0)
            {
                need[id] = left - 1;
            }
            else
            {
                surplus.Add(i);
            }
        }
        return surplus;
    }

    /// <summary>
    /// b 中有而 a 中没有的元素（按数量）。
    /// </summary>
    public static List<string> Missing(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var have = Counts(a);
        var output = new List<string>();
        foreach (var id in b)
        {
            if (have.TryGetValue(id, out var left) && left > 0)
            {
                have[id] = left - 1;
            }
            else
            {
                output.Add(id);
            }
        }
        return output;
    }

    /// <summary>
    /// 同一多重集的两个序列之间，按「移除后插入到 newIndex」语义求最少移动步骤。
    /// </summary>
    public static List<(int From, int To)> PlanMoves(IReadOnlyList<string> current, IReadOnlyList<string> target)
    {
        if (current.Count != target.Count)
        {
            throw new ArgumentException("current and target must have the same length.");
        }
        if (current.Count == 0)
        {
            return [];
        }

        static List<string> Tag(IReadOnlyList<string> list)
        {
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var tagged = new List<string>(list.Count);
            foreach (var id in list)
            {
                var k = seen.GetValueOrDefault(id) + 1;
                seen[id] = k;
                tagged.Add($"{id}#{k}");
            }
            return tagged;
        }

        var cur = Tag(current);
        var tgt = Tag(target);
        var targetPos = new Dictionary<string, int>(tgt.Count, StringComparer.Ordinal);
        for (var idx = 0; idx < tgt.Count; idx++)
        {
            targetPos[tgt[idx]] = idx;
        }

        var seq = new int[cur.Count];
        for (var i = 0; i < cur.Count; i++)
        {
            seq[i] = targetPos[cur[i]];
        }

        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var lisIdx in LisMembers(seq))
        {
            keep.Add(cur[lisIdx]);
        }

        var moves = new List<(int From, int To)>();
        for (var i = 0; i < tgt.Count; i++)
        {
            var item = tgt[i];
            if (keep.Contains(item)) continue;
            var from = cur.IndexOf(item);
            if (from < 0) continue;
            cur.RemoveAt(from);
            var to = i == 0 ? 0 : cur.IndexOf(tgt[i - 1]) + 1;
            cur.Insert(to, item);
            if (from != to)
            {
                moves.Add((from, to));
            }
            keep.Add(item);
        }

        if (!cur.SequenceEqual(tgt))
        {
            throw new InvalidOperationException("PlanMoves failed to converge to target sequence.");
        }

        return moves;
    }

    private static List<int> LisMembers(int[] seq)
    {
        if (seq.Length == 0) return [];
        var tailsIdx = new int[seq.Length];
        var prev = new int[seq.Length];
        Array.Fill(prev, -1);
        var len = 0;

        for (var i = 0; i < seq.Length; i++)
        {
            var lo = 0;
            var hi = len;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (seq[tailsIdx[mid]] < seq[i])
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }
            if (lo > 0) prev[i] = tailsIdx[lo - 1];
            tailsIdx[lo] = i;
            if (lo == len) len++;
        }

        var output = new List<int>(len);
        var k = tailsIdx[len - 1];
        while (k >= 0)
        {
            output.Add(k);
            k = prev[k];
        }
        output.Reverse();
        return output;
    }

    private static Dictionary<string, int> Counts(IEnumerable<string> list)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in list)
        {
            map[item] = map.GetValueOrDefault(item) + 1;
        }
        return map;
    }

    private static bool SameMultiset(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count) return false;
        var ca = Counts(a);
        var cb = Counts(b);
        if (ca.Count != cb.Count) return false;
        foreach (var (k, v) in ca)
        {
            if (!cb.TryGetValue(k, out var bv) || bv != v) return false;
        }
        return true;
    }

    private static async Task<List<PlaylistEntry>> SettledAsync(
        IPlaylistRemote remote,
        string playlistId,
        CancellationToken ct)
    {
        var prev = await remote.GetEntriesAsync(playlistId, ct).ConfigureAwait(false);
        for (var i = 0; i < 12; i++)
        {
            await remote.PauseAsync(SettleMs, ct).ConfigureAwait(false);
            var cur = await remote.GetEntriesAsync(playlistId, ct).ConfigureAwait(false);
            if (TrackIdsEqual(cur, prev))
            {
                return cur;
            }
            prev = cur;
        }
        return prev;
    }

    private static bool TrackIdsEqual(IReadOnlyList<PlaylistEntry> a, IReadOnlyList<PlaylistEntry> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].TrackId != b[i].TrackId) return false;
        }
        return true;
    }

    public static async Task<List<PlaylistEntry>> ReconcileAsync(
        IPlaylistRemote remote,
        string playlistId,
        IReadOnlyList<string> @base,
        IReadOnlyList<string> desired,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        var entries = await remote.GetEntriesAsync(playlistId, ct).ConfigureAwait(false);
        var target = Merge(@base, entries.Select(e => e.TrackId).ToList(), desired);
        var n = target.Count;

        for (var round = 0; round < MaxRounds; round++)
        {
            var cur = entries.Select(e => e.TrackId).ToList();
            if (cur.SequenceEqual(target))
            {
                return entries;
            }

            if (cur.Count == 2 * n &&
                cur.GetRange(n, n).SequenceEqual(target) &&
                SameMultiset(cur.GetRange(0, n), target))
            {
                onProgress?.Invoke("整理中");
                var entryIds = entries.Take(n).Select(e => e.EntryId).ToList();
                await remote.RemoveAsync(playlistId, entryIds, ct).ConfigureAwait(false);
            }
            else if (SameMultiset(cur, target))
            {
                var moves = PlanMoves(cur, target);
                if (moves.Count <= MaxIncrementalMoves && moves.Count > 0)
                {
                    onProgress?.Invoke("调整顺序");
                    var first = moves[0];
                    await remote.MoveAsync(playlistId, entries[first.From].EntryId, first.To, ct).ConfigureAwait(false);
                }
                else
                {
                    onProgress?.Invoke($"重排 {n} 首");
                    var start = 0;
                    var chunkIdx = 0;
                    while (start < target.Count)
                    {
                        var end = Math.Min(start + AddChunk, target.Count);
                        if (chunkIdx > 0)
                        {
                            _ = await SettledAsync(remote, playlistId, ct).ConfigureAwait(false);
                        }
                        await remote.AddAsync(playlistId, target.GetRange(start, end - start), ct).ConfigureAwait(false);
                        start = end;
                        chunkIdx++;
                    }
                }
            }
            else
            {
                var surplus = SurplusIndices(cur, target);
                if (surplus.Count > 0)
                {
                    onProgress?.Invoke($"移除 {surplus.Count} 首");
                    var entryIds = surplus.Select(idx => entries[idx].EntryId).ToList();
                    await remote.RemoveAsync(playlistId, entryIds, ct).ConfigureAwait(false);
                }
                else
                {
                    var miss = Missing(cur, target);
                    onProgress?.Invoke($"添加 {miss.Count} 首");
                    var start = 0;
                    var chunkIdx = 0;
                    while (start < miss.Count)
                    {
                        var end = Math.Min(start + AddChunk, miss.Count);
                        if (chunkIdx > 0)
                        {
                            _ = await SettledAsync(remote, playlistId, ct).ConfigureAwait(false);
                        }
                        await remote.AddAsync(playlistId, miss.GetRange(start, end - start), ct).ConfigureAwait(false);
                        start = end;
                        chunkIdx++;
                    }
                }
            }

            entries = await SettledAsync(remote, playlistId, ct).ConfigureAwait(false);
        }

        var finalIds = entries.Select(e => e.TrackId).ToList();
        if (finalIds.SequenceEqual(target))
        {
            return entries;
        }
        throw new ReconcileException(finalIds, target);
    }
}
