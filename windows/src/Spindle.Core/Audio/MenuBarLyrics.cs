using Spindle.Core.Models;

namespace Spindle.Core.Audio;

public sealed record LyricCue(long TimeMs, string? Text);

public sealed record LyricEvaluation(string? Text, long? NextDelayMs);

/// <summary>
/// Real-time status-bar / desktop lyrics timeline cue builder and next-switch delay evaluator.
/// Matches macOS <c>MenuBarLyrics</c> and Android <c>NotificationLyrics</c>: triggers 150ms ahead
/// to compensate for UI/system bar refresh latency.
/// </summary>
public static class MenuBarLyrics
{
    public const long LeadMs = 150;
    public const long MinDelayMs = 30;
    public const long MaxDelayMs = 2_000;

    /// <summary>
    /// Normalizes timestamped lyric lines into ascending switch points:
    /// - Returns an empty list for plain/untimed lyrics;
    /// - When multiple lines share the same timestamp (e.g. bilingual lyrics), picks the first non-empty text;
    /// - When all lines at a timestamp are empty, preserves <c>Text = null</c> so instrumental interludes clear out.
    /// </summary>
    public static List<LyricCue> BuildCues(IReadOnlyList<LyricLine> lines)
    {
        if (lines.Count == 0) return [];

        var timed = new List<(int Index, long TimeMs, string Text)>(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.TimeMs is long timeMs)
            {
                timed.Add((i, timeMs, line.Text.Trim()));
            }
        }
        if (timed.Count == 0) return [];

        timed.Sort((lhs, rhs) =>
        {
            var cmp = lhs.TimeMs.CompareTo(rhs.TimeMs);
            return cmp != 0 ? cmp : lhs.Index.CompareTo(rhs.Index);
        });

        var cues = new List<LyricCue>(timed.Count);
        var hasText = false;
        int idx = 0;
        while (idx < timed.Count)
        {
            var t = timed[idx].TimeMs;
            string? chosen = null;
            while (idx < timed.Count && timed[idx].TimeMs == t)
            {
                if (chosen is null && timed[idx].Text.Length > 0)
                {
                    chosen = timed[idx].Text;
                    hasText = true;
                }
                idx++;
            }
            cues.Add(new LyricCue(t, chosen));
        }

        return hasText ? cues : [];
    }

    /// <summary>
    /// Evaluates the lyric text to display for the given playback position and speed,
    /// along with the real-time delay in milliseconds until the next cue transition.
    /// </summary>
    public static LyricEvaluation Evaluate(
        IReadOnlyList<LyricCue> cues,
        long positionMs,
        float speed = 1.0f,
        long leadMs = LeadMs)
    {
        if (cues.Count == 0)
        {
            return new LyricEvaluation(null, null);
        }

        var effectivePos = positionMs + leadMs;
        var idx = -1;
        for (int i = cues.Count - 1; i >= 0; i--)
        {
            if (cues[i].TimeMs <= effectivePos)
            {
                idx = i;
                break;
            }
        }

        var text = idx >= 0 ? cues[idx].Text : null;
        var nextIndex = idx + 1;
        if (nextIndex >= cues.Count)
        {
            return new LyricEvaluation(text, null);
        }

        var next = cues[nextIndex];
        var deltaMediaMs = Math.Max(16L, next.TimeMs - effectivePos);
        var safeSpeed = Math.Max(0.1, float.IsFinite(speed) ? (double)speed : 1.0);
        var waitRealMs = Math.Clamp((long)(deltaMediaMs / safeSpeed), MinDelayMs, MaxDelayMs);
        return new LyricEvaluation(text, waitRealMs);
    }
}
