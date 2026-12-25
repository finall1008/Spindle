using System.Globalization;
using System.Text.Json.Serialization;

namespace Spindle.Core.Audio;

public static class EqualizerBands
{
    public static readonly int[] Frequencies = [31, 62, 125, 250, 500, 1_000, 2_000, 4_000, 8_000, 16_000];
    public static readonly string[] Labels = ["31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"];
    public const int Count = 10;
    public const float MinDb = -12f;
    public const float MaxDb = 12f;
    public const float PreampMinDb = -12f;
    public const float PreampMaxDb = 12f;
    public const float StepDb = 0.5f;
}

public enum EqualizerPreset
{
    Custom,
    Flat,
    Pop,
    Rock,
    Jazz,
    Classical,
    Vocal,
    Bass,
    Treble
}

public static class EqualizerPresetExtensions
{
    public static string Label(this EqualizerPreset preset) => preset switch
    {
        EqualizerPreset.Custom => "自定义",
        EqualizerPreset.Flat => "平坦",
        EqualizerPreset.Pop => "流行",
        EqualizerPreset.Rock => "摇滚",
        EqualizerPreset.Jazz => "爵士",
        EqualizerPreset.Classical => "古典",
        EqualizerPreset.Vocal => "人声",
        EqualizerPreset.Bass => "重低音",
        EqualizerPreset.Treble => "高音",
        _ => preset.ToString()
    };

    public static float[] Gains(this EqualizerPreset preset) => preset switch
    {
        EqualizerPreset.Custom => [],
        EqualizerPreset.Flat => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        EqualizerPreset.Pop => [-1, 2, 4, 3, 0, -1, -1, 1, 2, 2],
        EqualizerPreset.Rock => [5, 4, 2, -1, -2, -1, 2, 4, 5, 5],
        EqualizerPreset.Jazz => [3, 2, 1, 2, -1, -1, 1, 2, 3, 4],
        EqualizerPreset.Classical => [4, 3, 1, 0, -1, -1, 0, 2, 3, 4],
        EqualizerPreset.Vocal => [-2, -2, -1, 2, 4, 4, 3, 1, 0, 0],
        EqualizerPreset.Bass => [7, 6, 4, 2, 0, -1, -2, -2, -1, 0],
        EqualizerPreset.Treble => [0, 0, -1, -1, 0, 2, 4, 5, 6, 6],
        _ => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
    };
}

public sealed record EqualizerConfig
{
    public bool Enabled { get; init; }
    public float[] Gains { get; init; } = EqualizerPreset.Flat.Gains();
    public float PreampDb { get; init; }
    public EqualizerPreset Preset { get; init; } = EqualizerPreset.Flat;

    public bool Equals(EqualizerConfig? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Enabled == other.Enabled
            && Math.Abs(PreampDb - other.PreampDb) < 1e-4f
            && Preset == other.Preset
            && Gains.SequenceEqual(other.Gains);
    }

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Enabled);
        hc.Add(PreampDb);
        hc.Add(Preset);
        foreach (var g in Gains) hc.Add(g);
        return hc.ToHashCode();
    }

    public EqualizerConfig Normalized()
    {
        var normalizedGains = new float[EqualizerBands.Count];
        for (int i = 0; i < EqualizerBands.Count; i++)
        {
            var raw = i < Gains.Length ? Gains[i] : 0f;
            var safe = float.IsFinite(raw) ? raw : 0f;
            var clamped = Math.Clamp(safe, EqualizerBands.MinDb, EqualizerBands.MaxDb);
            normalizedGains[i] = RoundToStep(clamped);
        }

        var safePreamp = float.IsFinite(PreampDb) ? PreampDb : 0f;
        var clampedPreamp = Math.Clamp(safePreamp, EqualizerBands.PreampMinDb, EqualizerBands.PreampMaxDb);
        var normalizedPreamp = RoundToStep(clampedPreamp);

        var normalizedPreset = Preset == EqualizerPreset.Custom
            ? EqualizerPreset.Custom
            : Preset.Gains().SequenceEqual(normalizedGains)
                ? Preset
                : DetectPreset(normalizedGains);

        return new EqualizerConfig
        {
            Enabled = Enabled,
            Gains = normalizedGains,
            PreampDb = normalizedPreamp,
            Preset = normalizedPreset
        };
    }

    public EqualizerConfig WithEnabled(bool value) => this with { Enabled = value };

    public EqualizerConfig WithGain(int index, float db)
    {
        if (index < 0 || index >= EqualizerBands.Count) return this;
        var next = new float[EqualizerBands.Count];
        for (int i = 0; i < EqualizerBands.Count; i++)
        {
            var raw = i == index ? db : (i < Gains.Length ? Gains[i] : 0f);
            var safe = float.IsFinite(raw) ? raw : 0f;
            next[i] = RoundToStep(Math.Clamp(safe, EqualizerBands.MinDb, EqualizerBands.MaxDb));
        }
        return new EqualizerConfig
        {
            Enabled = Enabled,
            Gains = next,
            PreampDb = PreampDb,
            Preset = DetectPreset(next)
        };
    }

    public EqualizerConfig WithPreamp(float db) => (Normalized() with { PreampDb = db }).Normalized();

    public EqualizerConfig WithPreset(EqualizerPreset value)
    {
        var copy = Normalized();
        return value == EqualizerPreset.Custom
            ? copy with { Preset = EqualizerPreset.Custom }
            : copy with { Gains = value.Gains(), Preset = value };
    }

    public EqualizerConfig Reset() => Normalized() with
    {
        Gains = EqualizerPreset.Flat.Gains(),
        PreampDb = 0f,
        Preset = EqualizerPreset.Flat
    };

    [JsonIgnore]
    public bool IsFlat => Gains.All(g => Math.Abs(g) < 0.001f) && Math.Abs(PreampDb) < 0.001f;

    [JsonIgnore]
    public string Summary => Enabled ? Preset.Label() : "关闭";

    public static EqualizerPreset DetectPreset(float[] gains)
    {
        foreach (var preset in Enum.GetValues<EqualizerPreset>())
        {
            if (preset != EqualizerPreset.Custom && preset.Gains().SequenceEqual(gains))
                return preset;
        }
        return EqualizerPreset.Custom;
    }

    public static string FormatDb(float db)
    {
        var safe = float.IsFinite(db) ? db : 0f;
        var raw = MathF.Round(safe * 10f) / 10f;
        var rounded = raw == 0f ? 0f : raw;
        var sign = rounded > 0f ? "+" : "";
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{rounded:0.0} dB");
    }

    private static float RoundToStep(float value)
    {
        var steps = MathF.Round(value / EqualizerBands.StepDb);
        var result = steps * EqualizerBands.StepDb;
        return result == 0f ? 0f : result;
    }
}

public enum ReplayGainMode
{
    Off = 0,
    Track = 1,
    Album = 2
}

public static class ReplayGainModeExtensions
{
    public static string Label(this ReplayGainMode mode) => mode switch
    {
        ReplayGainMode.Off => "关闭",
        ReplayGainMode.Track => "按曲目",
        ReplayGainMode.Album => "按专辑",
        _ => "关闭"
    };

    public static string MpvOptionValue(this ReplayGainMode mode) => mode switch
    {
        ReplayGainMode.Off => "no",
        ReplayGainMode.Track => "track",
        ReplayGainMode.Album => "album",
        _ => "no"
    };
}

public static class MpvAudioFilterBuilder
{
    public static string BuildFilterString(EqualizerConfig config, bool includeLimiter = true)
    {
        var normalized = config.Normalized();
        if (!normalized.Enabled || normalized.IsFlat) return "";

        static string FormatVal(float v)
        {
            var clean = v == 0f ? 0f : v;
            return Math.Abs(clean % 1f) < 1e-4f
                ? clean.ToString("0", CultureInfo.InvariantCulture)
                : clean.ToString("0.0", CultureInfo.InvariantCulture);
        }

        var stages = new List<string>(EqualizerBands.Count + 2);
        if (Math.Abs(normalized.PreampDb) >= 0.001f)
        {
            stages.Add($"volume={FormatVal(normalized.PreampDb)}dB");
        }
        for (int i = 0; i < EqualizerBands.Frequencies.Length; i++)
        {
            var gain = normalized.Gains[i];
            if (Math.Abs(gain) >= 0.001f)
            {
                stages.Add($"equalizer=f={EqualizerBands.Frequencies[i]}:t=q:w=1.41:g={FormatVal(gain)}");
            }
        }
        if (stages.Count == 0) return "";
        if (includeLimiter)
        {
            stages.Add("alimiter=limit=0.98:attack=5:release=50:level=disabled");
        }
        return $"lavfi=[{string.Join(',', stages)}]";
    }
}
