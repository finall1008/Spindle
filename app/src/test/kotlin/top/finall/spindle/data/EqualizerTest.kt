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
        val samples = floatArrayOf(0.25f, -0.25f, 0f)
        dsp.processInterleaved(samples, 3)
        val linear = 10.0.pow(6.0 / 20.0).toFloat()
        assertEquals(0.25f * linear, samples[0], 0.00005f)
        assertEquals(-0.25f * linear, samples[1], 0.00005f)
        assertEquals(0f, samples[2], 0.00005f)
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
        fun level(db: Float): Double {
            val boost = sessionBoostDb(db, 30f)
            dsp.setConfig(rock.withPreamp(db - boost))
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
            return sqrt(squares / rate) * 10.0.pow(boost / 20.0)
        }
        val base = level(0f)
        for (step in 1..24) {
            val db = step * 0.5f
            assertEquals("gain $db", 10.0.pow(db / 20.0), level(db) / base, 0.01)
        }
        assertEquals(base, level(0f), 0.005)
    }

    @Test
    fun sessionBoostStaysWithinMixerHeadroom() {
        assertEquals(0f, sessionBoostDb(-5f, 20f))
        assertEquals(0f, sessionBoostDb(12f, 0f))
        assertEquals(0f, sessionBoostDb(12f, Float.NaN))
        assertEquals(3.5f, sessionBoostDb(12f, 4.9f))
        assertEquals(5f, sessionBoostDb(5f, 20f))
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
            val output = source.copyOf()
            dsp.processInterleaved(output, rate)
            assertTrue(output.all { abs(it) <= 0.9801f })
            val tail = rate / 2 until rate
            val scale = tail.sumOf { output[it].toDouble() * source[it] } /
                tail.sumOf { source[it].toDouble() * source[it] }
            val error = tail.sumOf { (output[it] - scale * source[it]).pow(2) }
            val power = tail.sumOf { output[it].toDouble().pow(2) }
            assertTrue("residual at $db dB: ${sqrt(error / power)}", sqrt(error / power) < 0.005)
        }
    }

    @Test
    fun isolatedTransientDoesNotPumpBass() {
        val sr = 48_000
        val frames = 4_800
        val dsp = EqualizerDsp()
        dsp.configure(sr, 1)
        dsp.setConfig(EqualizerConfig(enabled = true, preampDb = 6f))
        val samples = FloatArray(frames) { i ->
            (sin(2.0 * PI * 100.0 * i / sr) * 0.3).toFloat()
        }
        samples[100] = 0.8f
        dsp.processInterleaved(samples, frames)

        val linear = 10.0.pow(6.0 / 20.0).toFloat()
        assertTrue("transient should be limited below full scale", samples[100] <= 1f && samples[100] > 0.9f)
        var laterPeak = 0f
        for (i in 1_000 until 2_000) {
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
    fun media3ProcessorAppliesPreampOnPcm16() {
        val format = AudioFormat(48_000, 2, C.ENCODING_PCM_16BIT)
        fun runSamples(inputShorts: ShortArray, config: EqualizerConfig): ShortArray {
            val processor = EqualizerAudioProcessor()
            processor.updateConfig(config)
            assertEquals(format, processor.configure(format))
            processor.flush()
            val input = ByteBuffer.allocateDirect(inputShorts.size * 2).order(ByteOrder.LITTLE_ENDIAN)
            inputShorts.forEach { input.putShort(it) }
            input.flip()
            processor.queueInput(input)
            assertFalse(input.hasRemaining())
            val output = processor.getOutput()
            assertEquals(inputShorts.size * 2, output.remaining())
            val result = ShortArray(inputShorts.size)
            for (i in result.indices) {
                val lo = output.get().toInt() and 0xFF
                val hi = output.get().toInt()
                result[i] = ((hi shl 8) or lo).toShort()
            }
            processor.reset()
            return result
        }

        val raw = shortArrayOf(8192, -8192, 4096, 0)
        val bypass = runSamples(raw, EqualizerConfig(enabled = false, preampDb = 6f))
        assertTrue(raw.contentEquals(bypass))

        val boosted = runSamples(raw, EqualizerConfig(enabled = true, preampDb = 6f))
        val linear = 10.0.pow(6.0 / 20.0).toFloat()
        assertEquals(8192 / 32768f * linear * 32767f, boosted[0].toFloat(), 3f)
        assertEquals(-8192 / 32768f * linear * 32767f, boosted[1].toFloat(), 3f)
        assertEquals(4096 / 32768f * linear * 32767f, boosted[2].toFloat(), 3f)
    }
}
