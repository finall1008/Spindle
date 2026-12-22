package top.finall.spindle.playback

import top.finall.spindle.data.EqualizerBands
import top.finall.spindle.data.EqualizerConfig
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin

/**
 * 纯 Kotlin 的 10 段峰值均衡器 + 全局增益（前级），在 PCM 浮点样本上原地处理。
 * 音频线程复用预分配数组，不在 process 中分配内存。
 */
class EqualizerDsp {
    private val bands = EqualizerBands.count
    private var sampleRate = 48_000
    private var channels = 2

    /** 每个频点 5 个系数：b0, b1, b2, a1, a2（a0 已归一化）。 */
    private val coefficients = DoubleArray(bands * 5)

    /** 每个声道每个频点的 DF2T 两个状态量。 */
    private var states = DoubleArray(channels * bands * 2)

    private var preamp = 1.0

    var isActive: Boolean = false
        private set

    fun configure(sampleRate: Int, channelCount: Int) {
        if (this.sampleRate == sampleRate && channels == channelCount) return
        this.sampleRate = sampleRate.coerceAtLeast(1)
        this.channels = channelCount.coerceAtLeast(1)
        states = DoubleArray(channels * bands * 2)
    }

    fun setConfig(config: EqualizerConfig) {
        val normalized = config.normalized()
        preamp = 10.0.pow(normalized.preampDb / 20.0)

        var anyBand = false
        for (band in 0 until bands) {
            val gainDb = normalized.gains[band]
            if (abs(gainDb) > 0.001f) anyBand = true
            val f0 = min(EqualizerBands.frequencies[band].toDouble(), sampleRate * 0.45)
            val omega = 2.0 * PI * f0 / sampleRate
            val sinOmega = sin(omega)
            val cosOmega = kotlin.math.cos(omega)
            val q = 1.41
            val alpha = sinOmega / (2.0 * q)
            val a = 10.0.pow(gainDb / 40.0)
            val a0 = 1.0 + alpha / a
            val base = band * 5
            coefficients[base] = (1.0 + alpha * a) / a0
            coefficients[base + 1] = (-2.0 * cosOmega) / a0
            coefficients[base + 2] = (1.0 - alpha * a) / a0
            coefficients[base + 3] = (-2.0 * cosOmega) / a0
            coefficients[base + 4] = (1.0 - alpha / a) / a0
        }

        isActive = normalized.enabled && (anyBand || abs(normalized.preampDb) > 0.001f)
        resetState()
    }

    fun resetState() {
        states.fill(0.0)
    }

    /** 原地处理交织的浮点 PCM 样本；样本应位于 [-1, 1]。 */
    fun processInterleaved(samples: FloatArray, frameCount: Int) {
        if (!isActive) return
        val chCount = channels
        val bandCount = bands
        val coeff = coefficients
        val z = states
        var index = 0
        for (frame in 0 until frameCount) {
            for (channel in 0 until chCount) {
                var sample = samples[index] * preamp
                val stateBase = channel * bandCount * 2
                for (band in 0 until bandCount) {
                    val c = band * 5
                    val s = stateBase + band * 2
                    val y = coeff[c] * sample + z[s]
                    z[s] = coeff[c + 1] * sample - coeff[c + 3] * y + z[s + 1]
                    z[s + 1] = coeff[c + 2] * sample - coeff[c + 4] * y
                    sample = y
                }
                val out = sample.toFloat()
                samples[index] = if (out.isFinite()) out.coerceIn(-1f, 1f) else 0f
                index++
            }
        }
    }
}
