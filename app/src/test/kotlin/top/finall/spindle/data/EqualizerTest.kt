package top.finall.spindle.data

import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.audio.AudioProcessor.AudioFormat
import androidx.media3.common.util.UnstableApi
import kotlinx.serialization.json.Json
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import top.finall.spindle.playback.EqualizerAudioProcessor
import top.finall.spindle.playback.EqualizerDsp
import top.finall.spindle.playback.planGainDb
import top.finall.spindle.playback.sessionBoostDb
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt

class EqualizerTest {

    @Test
    fun presetsAndGainEditing() {
        val flat = EqualizerConfig()
        assertEquals(10, flat.gains.size)
        assertEquals(EqualizerPreset.Flat, flat.preset)
        assertTrue(flat.isFlat)

        val bass = flat.withPreset(EqualizerPreset.Bass)
        assertEquals(EqualizerPreset.Bass, bass.preset)
        assertEquals(EqualizerPreset.Bass.gains, bass.gains)

        val custom = bass.withGain(0, 99f)
        assertEquals(EqualizerPreset.Custom, custom.preset)
        assertEquals(EqualizerBands.MAX_DB, custom.gains[0])

        val restored = custom.withGain(0, EqualizerPreset.Bass.gains[0])
        assertEquals(EqualizerPreset.Bass, restored.preset)

        val applied = EqualizerConfig().withPreset(EqualizerPreset.Custom)
        assertEquals(EqualizerPreset.Custom, applied.preset)
        assertTrue(applied.isFlat)
    }

    @Test
    fun globalGainClampsAndRoundsToHalfDb() {
        val config = EqualizerConfig(enabled = true, preampDb = 25f).normalized()
        assertEquals(EqualizerBands.PREAMP_MAX_DB, config.preampDb)
        val stepped = EqualizerConfig().withPreamp(-3.26f)
        assertEquals(-3.5f, stepped.preampDb)
        val reset = EqualizerConfig(enabled = true, preampDb = 4f).withPreset(EqualizerPreset.Rock).reset()
        assertFalse(reset.gains.any { it != 0f })
        assertEquals(0f, reset.preampDb)
        assertEquals(EqualizerPreset.Flat, reset.preset)
        assertTrue(reset.enabled)
    }

    @Test
    fun configSerializationRoundTrip() {
        val json = Json { ignoreUnknownKeys = true }
        val original = EqualizerConfig(enabled = true, gains = EqualizerPreset.Vocal.gains, preampDb = -2.5f, preset = EqualizerPreset.Vocal)
        val decoded = json.decodeFromString<EqualizerConfig>(json.encodeToString(original))
        assertEquals(original, decoded)
        val legacy = json.decodeFromString<EqualizerConfig>("{}")
        assertEquals(EqualizerConfig(), legacy)
    }

    @Test
    fun disabledOrFlatDspIsTransparent() {
        val dsp = EqualizerDsp()
        dsp.configure(48_000, 2)
        dsp.setConfig(EqualizerConfig(enabled = false, gains = EqualizerPreset.Rock.gains, preampDb = 6f))
        assertFalse(dsp.isActive)
        val samples = floatArrayOf(0.25f, -0.5f, 0.75f, -0.125f)
        val copy = samples.copyOf()
        dsp.processInterleaved(samples, 2)
        assertTrue(samples.contentEquals(copy))

        dsp.setConfig(EqualizerConfig(enabled = true, preampDb = 0f))
        assertFalse(dsp.isActive)
    }

    @Test
    fun preampScalesLowLevelSignal() {
        val dsp = EqualizerDsp()
        dsp.configure(48_000, 1)
        dsp.setConfig(EqualizerConfig(enabled = true, preampDb = 6f))
        assertTrue(dsp.isActive)
        val delay = dsp.latencyFrames
        val samples = FloatArray(delay + 3)
        samples[0] = 0.25f
        samples[1] = -0.25f
        samples[2] = 0f
        dsp.processInterleaved(samples, samples.size)
        val linear = 10.0.pow(6.0 / 20.0).toFloat()
        assertEquals(0.25f * linear, samples[delay], 0.0001f)
        assertEquals(-0.25f * linear, samples[delay + 1], 0.0001f)
        assertEquals(0f, samples[delay + 2], 0.0001f)
    }

    @Test
    fun limiterPreventsBassClipping() {
        val sr = 48_000
        val frames = 48_000
        val dsp = EqualizerDsp()
        dsp.configure(sr, 2)
        dsp.setConfig(
            EqualizerConfig(enabled = true, preampDb = 5f).withPreset(EqualizerPreset.Rock),
        )
        val samples = FloatArray(frames * 2) { i ->
            (sin(2.0 * PI * 60.0 * (i / 2) / sr) * 0.8).toFloat()
        }
        dsp.processInterleaved(samples, frames)

        var peak = 0.0
        var sumSquares = 0.0
        val start = frames / 2
        for (frame in 0 until frames) {
            for (ch in 0 until 2) {
                val v = samples[frame * 2 + ch].toDouble()
                assertTrue("sample should be finite", v.isFinite())
                assertTrue("sample should never hard clip: $v", abs(v) <= 1.0001)
                if (frame >= start) {
                    peak = maxOf(peak, abs(v))
                    sumSquares += v * v
                }
            }
        }
        // 持续过载区段由限制器线性压低到 0.98 以内
        assertTrue("sustained limiter ceiling: $peak", peak <= 0.9801)
        val rms = sqrt(sumSquares / ((frames - start) * 2))
        // 限幅后仍是完整正弦波而不是平顶削波
        val crestFactor = peak / rms
        assertTrue("crest factor should stay near sine: $crestFactor", crestFactor > 1.33 && crestFactor < 1.50)
    }

    @Test
    fun positiveGainStillRaisesLoudBassMixDuringPlayback() {
        val rate = 48_000
        val dsp = EqualizerDsp()
        dsp.configure(rate, 2)
        val rock = EqualizerConfig(enabled = true).withPreset(EqualizerPreset.Rock)
        val eqPeak = EqualizerDsp.peakEqBoostDb(rock, rate)
        fun level(db: Float): Double {
            val plan = planGainDb(db, 0f, eqPeak, 30f, sessionReady = true)
            dsp.setConfig(rock, plan.pcmPreampDb)
            var squares = 0.0
            // 同一段低音叠加中高频，分块送入，切换增益时保留滤波和限幅状态。
            repeat(100) { block ->
                val samples = FloatArray(960) { i ->
                    val t = 2 * PI * (block * 480 + i / 2) / rate
                    val mix = 0.48 * sin(60 * t) + 0.25 * sin(93 * t) +
                        0.15 * sin(880 * t) + 0.1 * sin(3100 * t)
                    (if (i % 2 == 0) mix else mix * 0.8).toFloat()
                }
                dsp.processInterleaved(samples, 480)
                for (sample in samples) {
                    assertTrue(abs(sample) <= 1f)
                    if (block >= 50) squares += sample * sample
                }
            }
            return sqrt(squares / rate) * 10.0.pow(plan.linearSessionBoostDb / 20.0)
        }
        val base = level(0f)
        for (step in 1..24) {
            val db = step * 0.5f
            assertEquals("gain $db", 10.0.pow(db / 20.0), level(db) / base, 0.02)
        }
        assertEquals(base, level(0f), 0.01)
    }

    @Test
    fun gainPlanCoversHeadroomBluetoothAndReplayGain() {
        assertEquals(0f, sessionBoostDb(-5f, 20f))
        assertEquals(0f, sessionBoostDb(12f, 0f))
        assertEquals(0f, sessionBoostDb(12f, Float.NaN))
        assertEquals(3.5f, sessionBoostDb(12f, 4.9f))
        assertEquals(5f, sessionBoostDb(5f, 20f))

        // 重低音预设在 0 dB 全局增益下，有余量时把 EQ 峰值提升交给线性会话，PCM 预留负前级
        val bass = EqualizerConfig(enabled = true).withPreset(EqualizerPreset.Bass)
        val eqPeak = EqualizerDsp.peakEqBoostDb(bass)
        assertTrue("bass eq peak should be > 7 dB: $eqPeak", eqPeak > 7f && eqPeak < 10f)
        val withHeadroom = planGainDb(0f, 0f, eqPeak, 20f, sessionReady = true)
        assertTrue("session should absorb EQ boost: ${withHeadroom.linearSessionBoostDb}", withHeadroom.linearSessionBoostDb >= 7.5f)
        assertEquals(0f, withHeadroom.loudnessBoostDb, 0.001f)
        assertEquals(-withHeadroom.linearSessionBoostDb, withHeadroom.pcmPreampDb, 0.001f)

        // 蓝牙绝对音量（0 余量）下正增益交给 LoudnessEnhancer，不送入 PCM 限幅器抵消
        val bluetooth = planGainDb(8f, 0f, eqPeak, 0f, sessionReady = true)
        assertEquals(0f, bluetooth.linearSessionBoostDb, 0.001f)
        assertEquals(8f, bluetooth.loudnessBoostDb, 0.001f)
        assertEquals(0f, bluetooth.pcmPreampDb, 0.001f)

        // ReplayGain -8 dB 与 +10 dB 全局增益合并为净 +2 dB，蓝牙下交给 LoudnessEnhancer
        val rgMerged = planGainDb(10f, -8f, 0f, 0f, sessionReady = true)
        assertEquals(0f, rgMerged.linearSessionBoostDb, 0.001f)
        assertEquals(2f, rgMerged.loudnessBoostDb, 0.001f)
        assertEquals(0f, rgMerged.pcmPreampDb, 0.001f)

        // 仅开启 ReplayGain 衰减（EQ 关闭）时，DSP 仍生效执行衰减
        val dsp = EqualizerDsp()
        dsp.configure(48_000, 1)
        dsp.setConfig(EqualizerConfig(enabled = false), pcmPreampDb = -6f)
        assertTrue(dsp.isActive)
    }

    @Test
    fun pcmFallbackPreservesTwoToneWaveformUnderOverload() {
        val rate = 48_000
        val dsp = EqualizerDsp()
        dsp.configure(rate, 1)
        val source = FloatArray(rate) { i ->
            val t = 2 * PI * i / rate
            (0.65 * sin(60 * t) + 0.34 * sin(997 * t)).toFloat()
        }
        for (db in listOf(5f, 8f, 12f)) {
            dsp.setConfig(EqualizerConfig(enabled = true, preampDb = db))
            val delay = dsp.latencyFrames
            val output = source.copyOf()
            dsp.processInterleaved(output, rate)
            assertTrue(output.all { abs(it) <= 0.9801f })
            val tail = (rate / 2) until rate
            val scale = tail.sumOf { output[it].toDouble() * source[it - delay] } /
                tail.sumOf { source[it - delay].toDouble() * source[it - delay] }
            val error = tail.sumOf { (output[it] - scale * source[it - delay]).pow(2) }
            val power = tail.sumOf { output[it].toDouble().pow(2) }
            assertTrue("residual at $db dB: ${sqrt(error / power)}", sqrt(error / power) < 0.005)
        }
    }

    @Test
    fun lookaheadEliminatesChunkBoundaryClicks() {
        val sr = 48_000
        val dsp = EqualizerDsp()
        dsp.configure(sr, 1)
        dsp.setConfig(EqualizerConfig(enabled = true, preampDb = 12f))
        val chunkSize = 128
        val totalChunks = 20
        val out = FloatArray(chunkSize * totalChunks)
        for (c in 0 until totalChunks) {
            val chunk = FloatArray(chunkSize) { i ->
                val idx = c * chunkSize + i
                // 跨块边界平滑爬坡至满幅低频，验证限幅器不会在块边界产生跳变
                val ramp = ((idx - 512).coerceIn(0, 480)) / 480.0
                val amp = 0.1 + 0.7 * ramp
                (sin(2.0 * PI * 60.0 * idx / sr) * amp).toFloat()
            }
            dsp.processInterleaved(chunk, chunkSize)
            chunk.copyInto(out, c * chunkSize)
        }
        assertTrue("output must never exceed ceiling", out.all { abs(it) <= 0.9801f })
        var maxStep = 0f
        for (i in 1 until out.size) {
            val diff = abs(out[i] - out[i - 1])
            if (diff > maxStep) maxStep = diff
        }
        // 60 Hz 满幅正弦最大单步差约为 2*pi*60/48000 = 0.0079，平滑前瞻不应产生大跳变
        assertTrue("boundary step should remain smooth: $maxStep", maxStep < 0.03f)
    }

    @Test
    fun isolatedTransientDoesNotPumpBass() {
        val sr = 48_000
        val frames = 4_800
        val dsp = EqualizerDsp()
        dsp.configure(sr, 1)
        dsp.setConfig(EqualizerConfig(enabled = true, preampDb = 6f))
        val delay = dsp.latencyFrames
        val samples = FloatArray(frames) { i ->
            (sin(2.0 * PI * 100.0 * i / sr) * 0.3).toFloat()
        }
        samples[100] = 0.8f
        dsp.processInterleaved(samples, frames)

        val linear = 10.0.pow(6.0 / 20.0).toFloat()
        val transientOut = samples[100 + delay]
        assertTrue("transient should be limited below full scale: $transientOut", transientOut <= 0.9801f && transientOut > 0.85f)
        var laterPeak = 0f
        for (i in (1_000 + delay) until (2_000 + delay)) {
            if (abs(samples[i]) > laterPeak) laterPeak = abs(samples[i])
        }
        val expected = 0.3f * linear
        assertEquals("bass after isolated transient should not duck", expected, laterPeak, 0.01f)
    }

    @Test
    fun peakingBandBoostsMatchingFrequency() {
        val sr = 48_000
        val frames = 8_000
        fun sineRun(freq: Double, config: EqualizerConfig): Double {
            val dsp = EqualizerDsp()
            dsp.configure(sr, 2)
            dsp.setConfig(config)
            val samples = FloatArray(frames * 2) { i ->
                (sin(2.0 * PI * freq * (i / 2) / sr) * 0.2).toFloat()
            }
            dsp.processInterleaved(samples, frames)
            var sum = 0.0
            val start = frames - 2_000
            for (i in start until frames) {
                val s = samples[i * 2]
                sum += s.toDouble() * s
            }
            return sqrt(sum / 2_000.0)
        }

        val base = EqualizerConfig(enabled = true)
        val boost1k = EqualizerConfig(enabled = true).withGain(5, 12f)
        val boost16k = EqualizerConfig(enabled = true).withGain(9, 12f)

        val flat1k = sineRun(1_000.0, base)
        val boosted1k = sineRun(1_000.0, boost1k)
        assertTrue("1k boost ratio=${boosted1k / flat1k}", boosted1k / flat1k > 2.5)

        val flatLow = sineRun(100.0, base)
        val highBoostLow = sineRun(100.0, boost16k)
        assertTrue("16k band should barely affect 100Hz: ${highBoostLow / flatLow}", highBoostLow / flatLow < 1.15)
    }

    @OptIn(UnstableApi::class)
    @Test
    fun media3ProcessorAppliesPreampOnPcm16AndFloat() {
        fun runPcm16(inputShorts: ShortArray, config: EqualizerConfig): ShortArray {
            val format = AudioFormat(48_000, 2, C.ENCODING_PCM_16BIT)
            val processor = EqualizerAudioProcessor()
            processor.updateConfig(config)
            assertEquals(format, processor.configure(format))
            processor.flush()
            val input = ByteBuffer.allocateDirect(inputShorts.size * 2).order(ByteOrder.LITTLE_ENDIAN)
            inputShorts.forEach { input.putShort(it) }
            input.flip()
            processor.queueInput(input)
            assertFalse(input.hasRemaining())
            val chunks = ArrayList<Short>()
            fun collect() {
                val output = processor.getOutput()
                while (output.remaining() >= 2) {
                    val lo = output.get().toInt() and 0xFF
                    val hi = output.get().toInt()
                    chunks += ((hi shl 8) or lo).toShort()
                }
            }
            collect()
            processor.queueEndOfStream()
            collect()
            processor.reset()
            return chunks.toShortArray()
        }

        val raw = shortArrayOf(8192, -8192, 4096, 0)
        val bypass = runPcm16(raw, EqualizerConfig(enabled = false, preampDb = 6f))
        assertTrue(raw.contentEquals(bypass))

        val boosted = runPcm16(raw, EqualizerConfig(enabled = true, preampDb = 6f))
        val linear = 10.0.pow(6.0 / 20.0).toFloat()
        val tailStart = boosted.size - raw.size
        assertEquals(8192 / 32768f * linear * 32767f, boosted[tailStart].toFloat(), 3f)
        assertEquals(-8192 / 32768f * linear * 32767f, boosted[tailStart + 1].toFloat(), 3f)
        assertEquals(4096 / 32768f * linear * 32767f, boosted[tailStart + 2].toFloat(), 3f)

        // 32-bit float 输出路径同样完整吐出延迟尾帧
        val floatFormat = AudioFormat(48_000, 2, C.ENCODING_PCM_FLOAT)
        val floatProc = EqualizerAudioProcessor()
        floatProc.updateConfig(EqualizerConfig(enabled = true), pcmPreampDb = -6f)
        assertEquals(floatFormat, floatProc.configure(floatFormat))
        floatProc.flush()
        val floatIn = ByteBuffer.allocateDirect(16).order(ByteOrder.LITTLE_ENDIAN)
        floatIn.putFloat(0.5f).putFloat(-0.5f).putFloat(0.25f).putFloat(0f).flip()
        floatProc.queueInput(floatIn)
        val floatOut = ArrayList<Float>()
        fun collectFloat() {
            val o = floatProc.getOutput()
            while (o.remaining() >= 4) {
                val b0 = o.get().toInt() and 0xFF
                val b1 = o.get().toInt() and 0xFF
                val b2 = o.get().toInt() and 0xFF
                val b3 = o.get().toInt() and 0xFF
                floatOut += Float.fromBits(b0 or (b1 shl 8) or (b2 shl 16) or (b3 shl 24))
            }
        }
        collectFloat()
        floatProc.queueEndOfStream()
        collectFloat()
        floatProc.reset()
        val atten = 10.0.pow(-6.0 / 20.0).toFloat()
        val fStart = floatOut.size - 4
        assertEquals(0.5f * atten, floatOut[fStart], 0.0005f)
        assertEquals(-0.5f * atten, floatOut[fStart + 1], 0.0005f)
    }
}
