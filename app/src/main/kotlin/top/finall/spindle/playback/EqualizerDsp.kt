package top.finall.spindle.playback

import top.finall.spindle.data.EqualizerBands
import top.finall.spindle.data.EqualizerConfig
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt
import kotlin.math.tanh

/**
 * 纯 Kotlin 的 10 段峰值均衡器 + 全局增益（前级），在 PCM 浮点样本上原地处理。
 *
 * 输出保护采用安卓播放器常见的组合策略：
 * - 偶发瞬态峰值用软削波（tanh）平滑压到满刻度以内，不触发全曲音量抽吸；
 * - 持续过载（如低频大幅提升 + 正增益）才启动声道联动的保持式峰值限制器，
 *   以 30ms 保持 / 100ms 释放平滑降低增益，避免逐样本硬削波把低音削平。
 *
 * 音频线程复用预分配数组，不在 process 中分配内存。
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
    private var peakEnvelope = 0.0
    private var peakHoldFrames = 0
    private var overloadRatio = 0.0
    private var overloadAlpha = 0.0
    private var releaseDecay = 0.0
    private var peakHoldFramesSetting = 0
    private var power = 0.0
    private var powerAlpha = 0.0
    private var maxBoost = 1.0
    private var limitedFrames = 0
    private var settleFrames = 1

    var isActive: Boolean = false
        private set

    fun configure(sampleRate: Int, channelCount: Int) {
        this.sampleRate = sampleRate.coerceAtLeast(1)
        channels = channelCount.coerceAtLeast(1)
        states = DoubleArray(channels * bands * 2)
        settleFrames = (0.040 * this.sampleRate).toInt().coerceAtLeast(1)
        powerAlpha = 1.0 - exp(-1.0 / (0.020 * this.sampleRate))
        overloadAlpha = 1.0 - exp(-1.0 / (0.005 * this.sampleRate))
        releaseDecay = exp(-1.0 / (0.100 * this.sampleRate))
        peakHoldFramesSetting = (0.030 * this.sampleRate).toInt().coerceAtLeast(1)
        resetState()
    }

    fun setConfig(config: EqualizerConfig) {
        val normalized = config.normalized()
        preamp = 10.0.pow(normalized.preampDb / 20.0)

        // 限幅期间每增加 2 dB 最多补回 1 dB，最大约 4 dB。
        maxBoost = sqrt(preamp).coerceIn(1.0, 1.58)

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
        power = 0.0
        limitedFrames = 0
        peakEnvelope = 0.0
        peakHoldFrames = 0
        overloadRatio = 0.0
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
        var index = 0
        for (frame in 0 until frameCount) {
            val start = index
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
            val rawPeak = framePeak.toDouble()
            power += (rawPeak * rawPeak - power) * powerAlpha
            index = start
            val overloaded = if (rawPeak > CEILING) 1.0 else 0.0
            overloadRatio += (overloaded - overloadRatio) * overloadAlpha
            if (overloaded == 0.0 && overloadRatio < 1e-9) overloadRatio = 0.0
            val sustained = overloadRatio >= SUSTAINED_THRESHOLD

            var gain = 1.0
            if (sustained) {
                if (rawPeak >= peakEnvelope) {
                    peakEnvelope = rawPeak
                    peakHoldFrames = peakHoldFramesSetting
                } else if (peakHoldFrames > 0) {
                    peakHoldFrames--
                } else {
                    peakEnvelope = rawPeak + (peakEnvelope - rawPeak) * releaseDecay
                }
                if (peakEnvelope > CEILING) gain = CEILING / peakEnvelope
            } else if (peakEnvelope > CEILING) {
                // 过载结束后继续按释放曲线恢复，避免增益骤变
                if (peakHoldFrames > 0) {
                    peakHoldFrames--
                } else {
                    peakEnvelope = rawPeak + (peakEnvelope - rawPeak) * releaseDecay
                    if (peakEnvelope <= CEILING) peakEnvelope = 0.0
                }
                if (peakEnvelope > CEILING) gain = CEILING / peakEnvelope
            }

            // 峰值限幅会把正增益完全抵消。只在峰值明显高于短时均方根时补偿，
            // 为持续正弦波（峰均比约 1.414）留余量，起音时等功率估计稳定。
            limitedFrames = if (gain < 1.0) minOf(limitedFrames + 1, 2 * settleFrames) else 0
            if (limitedFrames > settleFrames && maxBoost > 1.0) {
                val ramp = (limitedFrames - settleFrames).toDouble() / settleFrames
                val crestRoom = peakEnvelope / sqrt(2.4 * power)
                gain = minOf(1.0, gain * crestRoom.coerceIn(1.0, 1.0 + ramp * (maxBoost - 1.0)))
            }
            val linear = sustained && gain * peakEnvelope <= CEILING + 1e-6
            for (channel in 0 until chCount) {
                val scaled = samples[index] * gain
                val out = if (linear) {
                    scaled.coerceIn(-CEILING, CEILING)
                } else {
                    softLimit(scaled)
                }
                samples[index] = out.toFloat().coerceIn(-1.0f, 1.0f)
                index++
            }
        }
    }

    /** 孤立峰值超过 0.9 后平滑趋向 1.0，低于膝点原样通过。 */
    private fun softLimit(sample: Double): Double {
        val magnitude = abs(sample)
        if (magnitude <= SOFT_KNEE) return sample
        val headroom = 1.0 - SOFT_KNEE
        val limited = SOFT_KNEE + headroom * tanh((magnitude - SOFT_KNEE) / headroom)
        return if (sample < 0.0) -limited else limited
    }

    private companion object {
        const val CEILING = 0.98
        const val SOFT_KNEE = 0.90
        const val SUSTAINED_THRESHOLD = 0.10
    }
}
