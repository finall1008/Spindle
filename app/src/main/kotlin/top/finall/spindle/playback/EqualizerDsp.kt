package top.finall.spindle.playback

import top.finall.spindle.data.EqualizerBands
import top.finall.spindle.data.EqualizerConfig
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.ln
import kotlin.math.log10
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt

/**
 * 10 段峰值均衡器 + 5 ms 真前瞻声道联动限幅器。
 *
 * - 滤波与前级增益均在双精度下计算，避免低频段系数舍入误差。
 * - 5 ms 环形延迟缓冲 + 单调队列滑动窗口峰值 + 等长滑动平均增益平滑，
 *   确保跨 PCM 块边界无跳变咔哒声，且峰值出口处严格不超过上限。
 * - 持续过载时保持 20 ms（覆盖 31 Hz 半周期）并 50 ms 平滑释放，
 *   孤立瞬态采用 3 ms 快速释放，兼顾低音波形保真与抗抽吸。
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

    private var targetPreamp = 1.0
    private var currentPreamp = 1.0
    private var preampSmooth = 1.0

    // 5 ms 真前瞻限幅器状态
    private var lookaheadFrames = 240
    private var delayFrames = 239
    private var delayBuffer = FloatArray(0)
    private var delayPos = 0
    private var delayFilled = 0

    // 单调队列（滑动窗口最大峰值），O(1) 均摊
    private var dequeIndices = LongArray(0)
    private var dequeValues = DoubleArray(0)
    private var dequeHead = 0
    private var dequeTail = 0
    private var frameCounter = 0L

    // 增益包络与等长滑动平均
    private var envelopeGain = 1.0
    private var sustained = false
    private var overloadRun = 0
    private var holdFrames = 0
    private var holdDuration = 0
    private var release = 0.0
    private var transientRelease = 0.0
    private var gainRing = DoubleArray(0)
    private var gainRingPos = 0
    private var gainRingSum = 0.0
    private var sumRecalcCounter = 0

    var isActive: Boolean = false
        private set

    val latencyFrames: Int
        get() = if (isActive) delayFrames else 0

    val pendingDrainFrames: Int
        get() = if (isActive) delayFilled else 0

    fun configure(sampleRate: Int, channelCount: Int) {
        this.sampleRate = sampleRate.coerceAtLeast(1)
        channels = channelCount.coerceAtLeast(1)
        states = DoubleArray(channels * bands * 2)

        lookaheadFrames = (0.005 * this.sampleRate).toInt().coerceAtLeast(1)
        delayFrames = (lookaheadFrames - 1).coerceAtLeast(0)
        delayBuffer = FloatArray(delayFrames.coerceAtLeast(1) * channels)

        val cap = (lookaheadFrames + 2).coerceAtLeast(4)
        dequeIndices = LongArray(cap)
        dequeValues = DoubleArray(cap)

        gainRing = DoubleArray(lookaheadFrames)

        holdDuration = (0.020 * this.sampleRate).toInt().coerceAtLeast(1)
        release = 1.0 - exp(-1.0 / (0.050 * this.sampleRate))
        transientRelease = 1.0 - exp(-1.0 / (0.003 * this.sampleRate))
        preampSmooth = 1.0 - exp(-1.0 / (0.005 * this.sampleRate))

        resetState()
    }

    fun setConfig(config: EqualizerConfig, pcmPreampDb: Float = if (config.enabled) config.preampDb else 0f) {
        val normalized = config.normalized()
        val effectivePreampDb = if (pcmPreampDb.isFinite()) pcmPreampDb else 0f
        targetPreamp = 10.0.pow(effectivePreampDb / 20.0)

        var anyBand = false
        for (band in 0 until bands) {
            val gainDb = normalized.gains[band]
            val frequency = EqualizerBands.frequencies[band].toDouble()
            val runs = normalized.enabled && abs(gainDb) > 0.01f && frequency < sampleRate * 0.45
            if (runs && !activeBands[band]) clearBandState(band)
            activeBands[band] = runs
            if (!runs) continue
            anyBand = true
            val omega = 2.0 * PI * frequency / sampleRate
            val sinOmega = sin(omega)
            val cosOmega = cos(omega)
            val alpha = sinOmega / (2.0 * Q_FACTOR)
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
        isActive = anyBand || abs(effectivePreampDb) > 0.001f
        if (!wasActive && isActive) {
            resetState()
            currentPreamp = targetPreamp
        }
    }

    fun resetState() {
        states.fill(0.0)
        delayBuffer.fill(0f)
        delayPos = 0
        delayFilled = 0
        dequeHead = 0
        dequeTail = 0
        frameCounter = 0L
        envelopeGain = 1.0
        sustained = false
        overloadRun = 0
        holdFrames = 0
        if (gainRing.isNotEmpty()) {
            gainRing.fill(1.0)
            gainRingSum = gainRing.size.toDouble()
        } else {
            gainRingSum = 0.0
        }
        gainRingPos = 0
        sumRecalcCounter = 0
        currentPreamp = targetPreamp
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
        val dFrames = delayFrames
        val dBuf = delayBuffer

        var index = 0
        for (frame in 0 until frameCount) {
            currentPreamp += (targetPreamp - currentPreamp) * preampSmooth
            val pre = currentPreamp
            var framePeak = 0.0
            val baseIdx = index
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
                val out = sample * pre
                val clean = if (out.isFinite()) out.toFloat() else 0f
                samples[index] = clean
                val magnitude = abs(clean.toDouble())
                if (magnitude > framePeak) framePeak = magnitude
                index++
            }

            val smoothGain = stepLimiter(framePeak)

            if (dFrames > 0) {
                val ringOffset = delayPos * chCount
                val hasDelayed = delayFilled >= dFrames
                for (ch in 0 until chCount) {
                    val incoming = samples[baseIdx + ch]
                    val delayed = if (hasDelayed) dBuf[ringOffset + ch] else 0f
                    dBuf[ringOffset + ch] = incoming
                    samples[baseIdx + ch] = (delayed * smoothGain).toFloat().coerceIn(-1f, 1f)
                }
                delayPos++
                if (delayPos >= dFrames) delayPos = 0
                if (delayFilled < dFrames) delayFilled++
            } else {
                for (ch in 0 until chCount) {
                    samples[baseIdx + ch] = (samples[baseIdx + ch] * smoothGain).toFloat().coerceIn(-1f, 1f)
                }
            }
        }
    }

    /** 流结束时吐出前瞻延迟缓冲中剩余的尾帧。返回实际写入的帧数。 */
    fun drain(out: FloatArray, maxFrames: Int): Int {
        if (!isActive || delayFrames <= 0 || delayFilled <= 0 || maxFrames <= 0) return 0
        val count = minOf(delayFilled, maxFrames)
        val chCount = channels
        val dFrames = delayFrames
        val dBuf = delayBuffer
        var startPos = delayPos - delayFilled
        if (startPos < 0) startPos += dFrames

        var outIdx = 0
        for (i in 0 until count) {
            val smoothGain = stepLimiter(0.0)
            val ringOffset = startPos * chCount
            for (ch in 0 until chCount) {
                out[outIdx++] = (dBuf[ringOffset + ch] * smoothGain).toFloat().coerceIn(-1f, 1f)
                dBuf[ringOffset + ch] = 0f
            }
            startPos++
            if (startPos >= dFrames) startPos = 0
            delayFilled--
        }
        return count
    }

    private fun stepLimiter(framePeak: Double): Double {
        val cap = dequeIndices.size
        val now = frameCounter++
        val expireBefore = now - lookaheadFrames + 1

        while (dequeHead != dequeTail && dequeIndices[dequeHead] < expireBefore) {
            dequeHead++
            if (dequeHead == cap) dequeHead = 0
        }
        while (dequeHead != dequeTail) {
            var last = dequeTail - 1
            if (last < 0) last = cap - 1
            if (dequeValues[last] <= framePeak) {
                dequeTail = last
            } else {
                break
            }
        }
        dequeIndices[dequeTail] = now
        dequeValues[dequeTail] = framePeak
        dequeTail++
        if (dequeTail == cap) dequeTail = 0

        val windowPeak = dequeValues[dequeHead]
        val target = if (windowPeak > CEILING) CEILING / windowPeak else 1.0

        if (target < 1.0) {
            overloadRun++
            if (overloadRun > lookaheadFrames) sustained = true
        } else {
            overloadRun = 0
        }

        if (target < 1.0 && target <= envelopeGain * 1.01) {
            envelopeGain = minOf(envelopeGain, target)
            if (sustained) holdFrames = holdDuration
        } else if (holdFrames > 0) {
            holdFrames--
        } else {
            envelopeGain += (target - envelopeGain) * if (sustained) release else transientRelease
            if (envelopeGain >= 0.9999) {
                envelopeGain = 1.0
                sustained = false
            }
        }

        val ring = gainRing
        val len = ring.size
        if (len <= 1) return envelopeGain
        gainRingSum += envelopeGain - ring[gainRingPos]
        ring[gainRingPos] = envelopeGain
        gainRingPos++
        if (gainRingPos >= len) gainRingPos = 0
        sumRecalcCounter++
        if (sumRecalcCounter >= 4096) {
            var exact = 0.0
            for (v in ring) exact += v
            gainRingSum = exact
            sumRecalcCounter = 0
        }
        return (gainRingSum / len).coerceIn(0.0, 1.0)
    }

    companion object {
        const val CEILING = 0.98
        private const val Q_FACTOR = 1.41

        /**
         * 计算当前 10 段均衡器在全频带内的最大正增益峰值（dB），
         * 供 SessionGain 预留等量 PCM 负前级，避免 EQ 自身先触发限幅导致抽吸。
         */
        fun peakEqBoostDb(config: EqualizerConfig, sampleRate: Int = 48_000): Float {
            val normalized = config.normalized()
            if (!normalized.enabled) return 0f
            val sr = sampleRate.coerceAtLeast(8_000).toDouble()
            val nyquistSafe = sr * 0.45

            val b0 = DoubleArray(EqualizerBands.count)
            val b1 = DoubleArray(EqualizerBands.count)
            val b2 = DoubleArray(EqualizerBands.count)
            val a1 = DoubleArray(EqualizerBands.count)
            val a2 = DoubleArray(EqualizerBands.count)
            var activeCount = 0
            for (i in 0 until EqualizerBands.count) {
                val gainDb = normalized.gains[i]
                val freq = EqualizerBands.frequencies[i].toDouble()
                if (abs(gainDb) <= 0.01f || freq >= nyquistSafe) continue
                val w = 2.0 * PI * freq / sr
                val sinW = sin(w)
                val cosW = cos(w)
                val alpha = sinW / (2.0 * Q_FACTOR)
                val a = 10.0.pow(gainDb / 40.0)
                val a0 = 1.0 + alpha / a
                b0[activeCount] = (1.0 + alpha * a) / a0
                b1[activeCount] = (-2.0 * cosW) / a0
                b2[activeCount] = (1.0 - alpha * a) / a0
                a1[activeCount] = (-2.0 * cosW) / a0
                a2[activeCount] = (1.0 - alpha / a) / a0
                activeCount++
            }
            if (activeCount == 0) return 0f

            var maxMagSq = 1.0
            val minF = 20.0
            val maxF = minOf(20_000.0, nyquistSafe)
            val steps = 96
            val logMin = ln(minF)
            val logMax = ln(maxF)

            fun evalAt(freq: Double) {
                val w = 2.0 * PI * freq / sr
                val cosW = cos(w)
                val sinW = sin(w)
                val cos2W = cos(2.0 * w)
                val sin2W = sin(2.0 * w)
                var magSq = 1.0
                for (i in 0 until activeCount) {
                    val numR = b0[i] + b1[i] * cosW + b2[i] * cos2W
                    val numI = -(b1[i] * sinW + b2[i] * sin2W)
                    val denR = 1.0 + a1[i] * cosW + a2[i] * cos2W
                    val denI = -(a1[i] * sinW + a2[i] * sin2W)
                    val denSq = denR * denR + denI * denI
                    if (denSq > 1e-24) {
                        magSq *= (numR * numR + numI * numI) / denSq
                    }
                }
                if (magSq > maxMagSq) maxMagSq = magSq
            }

            for (s in 0..steps) {
                val f = exp(logMin + (logMax - logMin) * s / steps)
                evalAt(f)
            }
            for (f in EqualizerBands.frequencies) {
                if (f < nyquistSafe) evalAt(f.toDouble())
            }
            return (10.0 * log10(maxMagSq)).toFloat().coerceAtLeast(0f)
        }
    }
}
