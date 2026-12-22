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
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.PI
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
    fun preampScalesAndClips() {
        val dsp = EqualizerDsp()
        dsp.configure(48_000, 1)
        dsp.setConfig(EqualizerConfig(enabled = true, preampDb = 6f))
        assertTrue(dsp.isActive)
        val samples = floatArrayOf(0.25f, 0.8f, -0.25f)
        dsp.processInterleaved(samples, 3)
        val linear = 10.0.pow(6.0 / 20.0).toFloat()
        assertEquals(0.25f * linear, samples[0], 0.0005f)
        assertEquals(1f, samples[1], 0.0001f)
        assertEquals(-0.25f * linear, samples[2], 0.0005f)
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

        val raw = shortArrayOf(8192, -8192, 30000, 0)
        val bypass = runSamples(raw, EqualizerConfig(enabled = false, preampDb = 6f))
        assertTrue(raw.contentEquals(bypass))

        val boosted = runSamples(raw, EqualizerConfig(enabled = true, preampDb = 6f))
        val linear = 10.0.pow(6.0 / 20.0).toFloat()
        assertEquals(8192 / 32768f * linear * 32767f, boosted[0].toFloat(), 3f)
        assertEquals(-8192 / 32768f * linear * 32767f, boosted[1].toFloat(), 3f)
        assertEquals(32767, boosted[2].toInt())
    }
}
