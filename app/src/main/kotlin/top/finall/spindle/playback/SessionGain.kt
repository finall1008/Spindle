package top.finall.spindle.playback

import android.content.Context
import android.database.ContentObserver
import android.media.AudioAttributes
import android.media.AudioDeviceCallback
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.media.audiofx.DynamicsProcessing
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import top.finall.spindle.data.EqualizerConfig
import kotlin.math.floor

/** 留 1 dB 峰值余量，按滑块的 0.5 dB 步长向下取整，剩余部分交给 PCM。 */
internal fun sessionBoostDb(requestedDb: Float, headroomDb: Float): Float {
    if (!headroomDb.isFinite()) return 0f
    val available = floor((headroomDb - 1f) * 2f) / 2f
    return minOf(requestedDb, available).coerceAtLeast(0f)
}

/** 只放大本播放器的会话，不修改系统音量。所有操作在主线程执行。 */
internal class SessionGain(context: Context, private val processor: EqualizerAudioProcessor) {
    private val audio = context.getSystemService(AudioManager::class.java)
    private val resolver = context.contentResolver
    private val handler = Handler(Looper.getMainLooper())
    private val music = AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA)
        .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build()
    private var config = EqualizerConfig()
    private var sessionId = 0
    private var effect: DynamicsProcessing? = null
    private var appliedDb = 0f
    private val volumeObserver = object : ContentObserver(handler) {
        override fun onChange(selfChange: Boolean) = refresh()
    }
    private val devices = object : AudioDeviceCallback() {
        override fun onAudioDevicesAdded(addedDevices: Array<AudioDeviceInfo>) = refresh()
        override fun onAudioDevicesRemoved(removedDevices: Array<AudioDeviceInfo>) = refresh()
    }

    init {
        resolver.registerContentObserver(Settings.System.CONTENT_URI, true, volumeObserver)
        audio.registerAudioDeviceCallback(devices, handler)
    }

    fun attach(id: Int) {
        if (sessionId == id) return
        releaseEffect()
        sessionId = id
        refresh()
    }

    fun update(value: EqualizerConfig) {
        config = value.normalized()
        refresh()
    }

    private fun headroomDb(): Float = runCatching {
        val stream = AudioManager.STREAM_MUSIC
        val volume = audio.getStreamVolume(stream)
        if (audio.isVolumeFixed || volume == 0) return 0f
        // 蓝牙绝对音量可能在耳机端衰减，不能把它当作混音器余量。
        val outputs = audio.getAudioDevicesForAttributes(music)
        outputs.minOfOrNull { device ->
            when (device.type) {
                AudioDeviceInfo.TYPE_BUILTIN_SPEAKER, AudioDeviceInfo.TYPE_BUILTIN_EARPIECE,
                AudioDeviceInfo.TYPE_WIRED_HEADPHONES, AudioDeviceInfo.TYPE_WIRED_HEADSET,
                AudioDeviceInfo.TYPE_REMOTE_SUBMIX -> -audio.getStreamVolumeDb(stream, volume, device.type)
                else -> 0f
            }
        } ?: 0f
    }.getOrDefault(0f)

    fun refresh() {
        val requested = if (config.enabled) config.preampDb else 0f
        val boost = if (requested > 0f && sessionId > 0) {
            sessionBoostDb(requested, headroomDb())
        } else 0f
        if (boost == 0f) {
            releaseEffect()
        } else if (boost != appliedDb) {
            try {
                val fx = effect ?: DynamicsProcessing(
                    0, sessionId,
                    DynamicsProcessing.Config.Builder(
                        DynamicsProcessing.VARIANT_FAVOR_FREQUENCY_RESOLUTION, 2,
                        false, 0, false, 0, false, 0, false,
                    ).build(),
                ).also { effect = it }
                fx.setInputGainAllChannelsTo(boost)
                check(fx.setEnabled(true) == 0)
                appliedDb = boost
            } catch (_: RuntimeException) {
                releaseEffect()
            }
        }
        // 首次建立 AudioTrack 前不预先叠加正增益，避免缓冲中的音频被放大两次。
        val pcmDb = if (sessionId > 0) requested - appliedDb else minOf(0f, requested)
        processor.updateConfig(config.copy(preampDb = pcmDb))
    }

    private fun releaseEffect() {
        effect?.release()
        effect = null
        appliedDb = 0f
    }

    fun release() {
        resolver.unregisterContentObserver(volumeObserver)
        audio.unregisterAudioDeviceCallback(devices)
        sessionId = 0
        releaseEffect()
    }
}
