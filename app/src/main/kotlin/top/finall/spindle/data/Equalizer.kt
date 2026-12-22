package top.finall.spindle.data

import kotlinx.serialization.Serializable
import kotlin.math.abs
import kotlin.math.round

/** 10 段图形均衡器的频点与增益范围。 */
object EqualizerBands {
    val frequencies = intArrayOf(31, 62, 125, 250, 500, 1_000, 2_000, 4_000, 8_000, 16_000)
    val labels = listOf("31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k")
    val count: Int get() = frequencies.size
    const val MIN_DB = -12f
    const val MAX_DB = 12f
    const val PREAMP_MIN_DB = -12f
    const val PREAMP_MAX_DB = 12f
    const val PREAMP_STEP_DB = 0.5f
}

@Serializable
enum class EqualizerPreset(val label: String, val gains: List<Float>) {
    Custom("自定义", emptyList()),
    Flat("平坦", listOf(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f)),
    Pop("流行", listOf(-1f, 2f, 4f, 3f, 0f, -1f, -1f, 1f, 2f, 2f)),
    Rock("摇滚", listOf(5f, 4f, 2f, -1f, -2f, -1f, 2f, 4f, 5f, 5f)),
    Jazz("爵士", listOf(3f, 2f, 1f, 2f, -1f, -1f, 1f, 2f, 3f, 4f)),
    Classical("古典", listOf(4f, 3f, 1f, 0f, -1f, -1f, 0f, 2f, 3f, 4f)),
    Vocal("人声", listOf(-2f, -2f, -1f, 2f, 4f, 4f, 3f, 1f, 0f, 0f)),
    Bass("重低音", listOf(7f, 6f, 4f, 2f, 0f, -1f, -2f, -2f, -1f, 0f)),
    Treble("高音", listOf(0f, 0f, -1f, -1f, 0f, 2f, 4f, 5f, 6f, 6f)),
}

/** 应用内全局均衡器设置：10 段增益 + 全局增益（前级）。 */
@Serializable
data class EqualizerConfig(
    val enabled: Boolean = false,
    val gains: List<Float> = List(EqualizerBands.count) { 0f },
    val preampDb: Float = 0f,
    val preset: EqualizerPreset = EqualizerPreset.Flat,
) {
    fun normalized(): EqualizerConfig {
        val normalizedGains = List(EqualizerBands.count) { i ->
            roundToStep((gains.getOrNull(i) ?: 0f).coerceIn(EqualizerBands.MIN_DB, EqualizerBands.MAX_DB))
        }
        val normalizedPreamp = roundToStep(preampDb.coerceIn(EqualizerBands.PREAMP_MIN_DB, EqualizerBands.PREAMP_MAX_DB))
        val normalizedPreset = when {
            preset == EqualizerPreset.Custom -> EqualizerPreset.Custom
            preset.gains == normalizedGains -> preset
            else -> detectPreset(normalizedGains)
        }
        return copy(gains = normalizedGains, preampDb = normalizedPreamp, preset = normalizedPreset)
    }

    fun withEnabled(value: Boolean): EqualizerConfig = copy(enabled = value)

    fun withGain(index: Int, db: Float): EqualizerConfig {
        if (index !in 0 until EqualizerBands.count) return this
        val next = List(EqualizerBands.count) { i ->
            val value = if (i == index) db else gains.getOrNull(i) ?: 0f
            roundToStep(value.coerceIn(EqualizerBands.MIN_DB, EqualizerBands.MAX_DB))
        }
        return copy(gains = next, preset = detectPreset(next))
    }

    fun withPreamp(db: Float): EqualizerConfig =
        normalized().copy(preampDb = db).normalized()

    /** 选择预设：自定义保留当前频段，其余预设套用对应曲线。 */
    fun withPreset(value: EqualizerPreset): EqualizerConfig =
        if (value == EqualizerPreset.Custom) normalized().copy(preset = value)
        else normalized().copy(gains = value.gains, preset = value)

    fun reset(): EqualizerConfig =
        normalized().copy(gains = EqualizerPreset.Flat.gains, preampDb = 0f, preset = EqualizerPreset.Flat)

    val isFlat: Boolean
        get() = gains.all { abs(it) < 0.001f } && abs(preampDb) < 0.001f

    val summary: String
        get() = if (!enabled) "关闭" else preset.label

    companion object {
        private fun roundToStep(value: Float): Float = round(value * 2f) / 2f

        fun detectPreset(gains: List<Float>): EqualizerPreset =
            EqualizerPreset.entries.firstOrNull { it != EqualizerPreset.Custom && it.gains == gains }
                ?: EqualizerPreset.Custom
    }
}

fun formatDb(db: Float): String {
    val rounded = round(db * 10f) / 10f
    val sign = if (rounded > 0f) "+" else ""
    return "$sign${"%.1f".format(rounded)} dB"
}
