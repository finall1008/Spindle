package top.finall.spindle.playback

import top.finall.spindle.data.EqualizerBands
import top.finall.spindle.data.EqualizerConfig
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.pow
import kotlin.math.sin

/**
 * 10 段峰值均衡器。会话无法承担的增益在 PCM 中施加。
 * 超出满幅时按左右声道共同的峰值降低增益，不逐样本软削波。
 */
class EqualizerDsp {
    private val bands = EqualizerBands.count
    private var sampleRate = 48_000
    private var channels = 2

    /** 每个频点 5 个系数：b0, b1, b2, a1, a2（a0 已归一化）。 */
    private val coefficients = DoubleArray(bands * 5)
    private val activeBands = BooleanArray(bands)

    /** 每个声道每个频点的 DF2T 两个状态量。 */
    private var states = DoubleArray(channels * bands * 2)

    private var preamp = 1.0
    private var gain = 1.0
    private var sustained = false
    private var holdFrames = 0
    private var holdDuration = 0
    private var release = 0.0
    private var transientRelease = 0.0
    private var attackStep = 0.0
    private var gains = DoubleArray(0)

    var isActive: Boolean = false
        private set

    fun configure(sampleRate: Int, channelCount: Int) {
        this.sampleRate = sampleRate.coerceAtLeast(1)
        channels = channelCount.coerceAtLeast(1)
        states = DoubleArray(channels * bands * 2)
        holdDuration = (0.030 * this.sampleRate).toInt()
        release = 1.0 - exp(-1.0 / (0.100 * this.sampleRate))
        transientRelease = 1.0 - exp(-1.0 / (0.003 * this.sampleRate))
        attackStep = 1.0 / (0.005 * this.sampleRate)
        resetState()
    }

    fun setConfig(config: EqualizerConfig) {
        val normalized = config.normalized()
        preamp = 10.0.pow(normalized.preampDb / 20.0)

        var anyBand = false
        for (band in 0 until bands) {
            val gainDb = normalized.gains[band]
            val frequency = EqualizerBands.frequencies[band].toDouble()
            // 超出奈奎斯特安全范围的频段无法实现，直接跳过，避免把高频段硬搬到错误频点
            val runs = abs(gainDb) > 0.01f && frequency < sampleRate * 0.45
            if (runs && !activeBands[band]) clearBandState(band)
            activeBands[band] = runs
            if (!runs) continue
            anyBand = true
            val omega = 2.0 * PI * frequency / sampleRate
            val sinOmega = sin(omega)
            val cosOmega = cos(omega)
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

        val wasActive = isActive
        isActive = normalized.enabled && (anyBand || abs(normalized.preampDb) > 0.001f)
        if (!wasActive && isActive) resetState()
    }

    fun resetState() {
        states.fill(0.0)
        gain = 1.0
        sustained = false
        holdFrames = 0
    }

    private fun clearBandState(band: Int) {
        for (channel in 0 until channels) {
            val s = (channel * bands + band) * 2
            states[s] = 0.0
            states[s + 1] = 0.0
        }
    }

    /** 原地处理交织的浮点 PCM 样本；样本应位于 [-1, 1]。 */
    fun processInterleaved(samples: FloatArray, frameCount: Int) {
        if (!isActive || frameCount <= 0) return
        val chCount = channels
        val bandCount = bands
        val coeff = coefficients
        val active = activeBands
        val z = states
        if (gains.size < frameCount) gains = DoubleArray(frameCount)
        var index = 0
        for (frame in 0 until frameCount) {
            var framePeak = 0f
            for (channel in 0 until chCount) {
                var sample = samples[index].toDouble()
                val stateBase = channel * bandCount * 2
                for (band in 0 until bandCount) {
                    if (!active[band]) continue
                    val c = band * 5
                    val s = stateBase + band * 2
                    val y = coeff[c] * sample + z[s]
                    z[s] = coeff[c + 1] * sample - coeff[c + 3] * y + z[s + 1]
                    z[s + 1] = coeff[c + 2] * sample - coeff[c + 4] * y
                    sample = y
                }
                val out = (sample * preamp).toFloat()
                val clean = if (out.isFinite()) out else 0f
                samples[index] = clean
                val magnitude = abs(clean)
                if (magnitude > framePeak) framePeak = magnitude
                index++
            }
            // 连续过载时保持增益，避免在低音的每个周期内反复压缩和释放。
            val target = if (framePeak > CEILING) CEILING / framePeak else 1.0
            if (target < 1.0 && gain < 0.9999) sustained = true
            if (target < 1.0 && target <= gain * 1.01) {
                gain = minOf(gain, target)
                if (sustained) holdFrames = holdDuration
            } else if (holdFrames > 0) {
                holdFrames--
            } else {
                gain += (target - gain) * if (sustained) release else transientRelease
                if (gain >= 0.9999) sustained = false
            }
            gains[frame] = gain
        }

        // 在已收到的 PCM 块内提前平滑衰减，不增加播放延迟。
        for (frame in frameCount - 2 downTo 0) {
            gains[frame] = minOf(gains[frame], gains[frame + 1] + attackStep)
        }
        index = 0
        for (frame in 0 until frameCount) {
            repeat(chCount) {
                samples[index] = (samples[index] * gains[frame]).toFloat()
                index++
            }
        }
    }

    private companion object {
        const val CEILING = 0.98
    }
}
