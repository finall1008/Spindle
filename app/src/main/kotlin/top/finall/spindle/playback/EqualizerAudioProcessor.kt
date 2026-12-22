package top.finall.spindle.playback

import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.audio.AudioProcessor.AudioFormat
import androidx.media3.common.audio.AudioProcessor.UnhandledAudioFormatException
import androidx.media3.common.audio.BaseAudioProcessor
import androidx.media3.common.util.UnstableApi
import top.finall.spindle.data.EqualizerConfig
import java.nio.ByteBuffer
import kotlin.math.roundToInt
import kotlin.math.roundToLong

/**
 * Media3 音频处理器：挂在解码器与 AudioTrack 之间，对整条播放链路全局生效。
 * 配置在 UI 线程更新，音频线程只在下一块 PCM 开始时读取一次快照。
 */
@OptIn(UnstableApi::class)
class EqualizerAudioProcessor : BaseAudioProcessor() {
    private data class Snapshot(val config: EqualizerConfig, val pcmPreampDb: Float)

    @Volatile
    private var snapshot = Snapshot(EqualizerConfig(), 0f)

    private val dsp = EqualizerDsp()
    private var applied: Snapshot? = null
    private var scratch = FloatArray(0)

    fun updateConfig(
        value: EqualizerConfig,
        pcmPreampDb: Float = if (value.enabled) value.normalized().preampDb else 0f,
    ) {
        val normalized = value.normalized()
        snapshot = Snapshot(normalized, if (pcmPreampDb.isFinite()) pcmPreampDb else 0f)
    }

    override fun onConfigure(inputAudioFormat: AudioFormat): AudioFormat {
        when (inputAudioFormat.encoding) {
            C.ENCODING_PCM_8BIT,
            C.ENCODING_PCM_16BIT,
            C.ENCODING_PCM_24BIT,
            C.ENCODING_PCM_32BIT,
            C.ENCODING_PCM_FLOAT,
            -> Unit
            else -> throw UnhandledAudioFormatException(inputAudioFormat)
        }
        dsp.configure(inputAudioFormat.sampleRate, inputAudioFormat.channelCount)
        applied = null
        return inputAudioFormat
    }

    override fun queueInput(inputBuffer: ByteBuffer) {
        if (!inputBuffer.hasRemaining()) return
        val size = inputBuffer.remaining()
        val output = replaceOutputBuffer(size)

        val current = snapshot
        if (applied != current) {
            dsp.setConfig(current.config, current.pcmPreampDb)
            applied = current
        }

        if (!dsp.isActive) {
            output.put(inputBuffer)
            output.flip()
            return
        }

        val format = inputAudioFormat
        val channels = format.channelCount
        val sampleBytes = bytesPerSample(format.encoding)
        val bytesPerFrame = channels * sampleBytes
        if (bytesPerFrame <= 0 || size < bytesPerFrame) {
            output.put(inputBuffer)
            output.flip()
            return
        }
        val frames = size / bytesPerFrame
        val sampleCount = frames * channels
        if (scratch.size < sampleCount) scratch = FloatArray(sampleCount)

        decode(inputBuffer, format.encoding, scratch, sampleCount)
        dsp.processInterleaved(scratch, frames)
        encode(output, format.encoding, scratch, sampleCount)
        // 极端情况下尾部不足一帧的字节原样带上，避免丢数据
        val consumed = frames * bytesPerFrame
        if (consumed < size) {
            val remaining = inputBuffer.remaining()
            if (remaining > 0) output.put(inputBuffer)
        }
        output.flip()
    }

    override fun onQueueEndOfStream() {
        val pending = dsp.pendingDrainFrames
        if (pending <= 0) return
        val format = inputAudioFormat
        val channels = format.channelCount
        val sampleBytes = bytesPerSample(format.encoding)
        val bytesPerFrame = channels * sampleBytes
        if (bytesPerFrame <= 0) return
        val sampleCount = pending * channels
        if (scratch.size < sampleCount) scratch = FloatArray(sampleCount)
        val drained = dsp.drain(scratch, pending)
        if (drained <= 0) return
        val output = replaceOutputBuffer(drained * bytesPerFrame)
        encode(output, format.encoding, scratch, drained * channels)
        output.flip()
    }

    override fun onFlush() {
        dsp.resetState()
    }

    override fun onReset() {
        applied = null
    }

    private fun bytesPerSample(encoding: Int): Int = when (encoding) {
        C.ENCODING_PCM_8BIT -> 1
        C.ENCODING_PCM_16BIT -> 2
        C.ENCODING_PCM_24BIT -> 3
        C.ENCODING_PCM_32BIT -> 4
        C.ENCODING_PCM_FLOAT -> 4
        else -> 0
    }

    private fun decode(input: ByteBuffer, encoding: Int, out: FloatArray, count: Int) {
        when (encoding) {
            C.ENCODING_PCM_8BIT -> {
                for (i in 0 until count) {
                    val v = input.get().toInt() and 0xFF
                    out[i] = (v - 128) / 128f
                }
            }
            C.ENCODING_PCM_16BIT -> {
                for (i in 0 until count) {
                    val lo = input.get().toInt() and 0xFF
                    val hi = input.get().toInt()
                    val v = ((hi shl 8) or lo).toShort().toInt()
                    out[i] = v / 32768f
                }
            }
            C.ENCODING_PCM_24BIT -> {
                for (i in 0 until count) {
                    val b0 = input.get().toInt() and 0xFF
                    val b1 = input.get().toInt() and 0xFF
                    val b2 = input.get().toInt()
                    var v = b0 or (b1 shl 8) or (b2 shl 16)
                    if ((v and 0x800000) != 0) v = v or -0x1000000
                    out[i] = v / 8388608f
                }
            }
            C.ENCODING_PCM_32BIT -> {
                for (i in 0 until count) {
                    val b0 = input.get().toInt() and 0xFF
                    val b1 = input.get().toInt() and 0xFF
                    val b2 = input.get().toInt() and 0xFF
                    val b3 = input.get().toInt()
                    val v = b0 or (b1 shl 8) or (b2 shl 16) or (b3 shl 24)
                    out[i] = v / 2147483648f
                }
            }
            C.ENCODING_PCM_FLOAT -> {
                for (i in 0 until count) {
                    val b0 = input.get().toInt() and 0xFF
                    val b1 = input.get().toInt() and 0xFF
                    val b2 = input.get().toInt() and 0xFF
                    val b3 = input.get().toInt() and 0xFF
                    val bits = b0 or (b1 shl 8) or (b2 shl 16) or (b3 shl 24)
                    out[i] = Float.fromBits(bits)
                }
            }
        }
    }

    private fun encode(out: ByteBuffer, encoding: Int, samples: FloatArray, count: Int) {
        when (encoding) {
            C.ENCODING_PCM_8BIT -> {
                for (i in 0 until count) {
                    val v = (samples[i] * 127f).roundToInt().coerceIn(-128, 127) + 128
                    out.put(v.toByte())
                }
            }
            C.ENCODING_PCM_16BIT -> {
                for (i in 0 until count) {
                    val v = (samples[i].coerceIn(-1f, 1f) * 32767f).roundToInt().coerceIn(-32768, 32767)
                    out.put((v and 0xFF).toByte())
                    out.put(((v shr 8) and 0xFF).toByte())
                }
            }
            C.ENCODING_PCM_24BIT -> {
                for (i in 0 until count) {
                    val v = (samples[i].coerceIn(-1f, 1f) * 8388607f).roundToInt().coerceIn(-8388608, 8388607)
                    out.put((v and 0xFF).toByte())
                    out.put(((v shr 8) and 0xFF).toByte())
                    out.put(((v shr 16) and 0xFF).toByte())
                }
            }
            C.ENCODING_PCM_32BIT -> {
                for (i in 0 until count) {
                    val v = (samples[i].coerceIn(-1f, 1f).toDouble() * 2147483647.0)
                        .roundToLong().coerceIn(Int.MIN_VALUE.toLong(), Int.MAX_VALUE.toLong()).toInt()
                    out.put((v and 0xFF).toByte())
                    out.put(((v shr 8) and 0xFF).toByte())
                    out.put(((v shr 16) and 0xFF).toByte())
                    out.put(((v shr 24) and 0xFF).toByte())
                }
            }
            C.ENCODING_PCM_FLOAT -> {
                for (i in 0 until count) {
                    val bits = samples[i].toRawBits()
                    out.put((bits and 0xFF).toByte())
                    out.put(((bits shr 8) and 0xFF).toByte())
                    out.put(((bits shr 16) and 0xFF).toByte())
                    out.put(((bits shr 24) and 0xFF).toByte())
                }
            }
        }
    }
}
