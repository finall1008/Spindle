package top.finall.spindle.playback

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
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

internal data class GainSplit(
    val sessionBoostDb: Float,
    val pcmPreampDb: Float,
)

/**
 * 留 1 dB 峰值余量，按 0.5 dB 步长向下取整计算会话可承担的正增益。
 * 优先把「用户全局增益 + EQ 频段峰值提升」一并交给会话，PCM 端预留对应负前级，
 * 避免 EQ 频段提升先在 PCM 端超 0 dBFS 触发限幅与抽吸。
 */
internal fun splitGainDb(
    requestedPreampDb: Float,
    eqPeakBoostDb: Float,
    headroomDb: Float,
): GainSplit {
    val safePreamp = if (requestedPreampDb.isFinite()) requestedPreampDb else 0f
    val safeEqPeak = if (eqPeakBoostDb.isFinite()) eqPeakBoostDb.coerceAtLeast(0f) else 0f
    val desiredSession = (safePreamp + safeEqPeak).coerceAtLeast(0f)
    val boost = sessionBoostDb(desiredSession, headroomDb)
    return GainSplit(
        sessionBoostDb = boost,
        pcmPreampDb = safePreamp - boost,
    )
}

/** 留 1 dB 峰值余量，按滑块的 0.5 dB 步长向下取整，剩余部分交给 PCM。 */
internal fun sessionBoostDb(requestedDb: Float, headroomDb: Float): Float {
    if (!headroomDb.isFinite() || !requestedDb.isFinite()) return 0f
    val available = floor((headroomDb - 1f) * 2f) / 2f
    return minOf(requestedDb, available).coerceAtLeast(0f)
}

/** 只放大本播放器的会话，不修改系统音量。所有操作在主线程执行。 */
internal class SessionGain(private val context: Context, private val processor: EqualizerAudioProcessor) {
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
    private val volumeReceiver = object : BroadcastReceiver() {
        override fun onReceive(ctx: Context?, intent: Intent?) {
            val stream = intent?.getIntExtra(EXTRA_VOLUME_STREAM_TYPE, AudioManager.STREAM_MUSIC)
            if (stream == AudioManager.STREAM_MUSIC) refresh()
        }
    }
    private val devices = object : AudioDeviceCallback() {
        override fun onAudioDevicesAdded(addedDevices: Array<AudioDeviceInfo>) = refresh()
        override fun onAudioDevicesRemoved(removedDevices: Array<AudioDeviceInfo>) = refresh()
    }

    init {
        resolver.registerContentObserver(Settings.System.CONTENT_URI, true, volumeObserver)
        context.registerReceiver(
            volumeReceiver,
            IntentFilter(ACTION_VOLUME_CHANGED),
            Context.RECEIVER_NOT_EXPORTED,
        )
        audio.registerAudioDeviceCallback(devices, handler)
    }

    fun attach(id: Int) {
        if (id <= 0 || sessionId == id) return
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
        // 蓝牙绝对音量可能在耳机端衰减，不能把它当作混音器余量；
        // 扬声器、有线耳机与 USB 音频走系统混音器衰减，可安全利用余量。
        val outputs = audio.getAudioDevicesForAttributes(music)
        outputs.minOfOrNull { device ->
            when (device.type) {
                AudioDeviceInfo.TYPE_BUILTIN_SPEAKER,
                AudioDeviceInfo.TYPE_BUILTIN_EARPIECE,
                AudioDeviceInfo.TYPE_WIRED_HEADPHONES,
                AudioDeviceInfo.TYPE_WIRED_HEADSET,
                AudioDeviceInfo.TYPE_USB_HEADSET,
                AudioDeviceInfo.TYPE_USB_DEVICE,
                AudioDeviceInfo.TYPE_LINE_ANALOG,
                AudioDeviceInfo.TYPE_LINE_DIGITAL,
                AudioDeviceInfo.TYPE_AUX_LINE,
                AudioDeviceInfo.TYPE_REMOTE_SUBMIX,
                -> -audio.getStreamVolumeDb(stream, volume, device.type)
                else -> 0f
            }
        } ?: 0f
    }.getOrDefault(0f)

    fun refresh() {
        if (!config.enabled) {
            releaseEffect()
            processor.updateConfig(config, 0f)
            return
        }
        val eqPeak = EqualizerDsp.peakEqBoostDb(config)
        val split = if (sessionId > 0) {
            splitGainDb(config.preampDb, eqPeak, headroomDb())
        } else {
            // 首次建立 AudioTrack 前不预先叠加正增益，避免缓冲中的音频被放大两次。
            GainSplit(sessionBoostDb = 0f, pcmPreampDb = minOf(0f, config.preampDb))
        }

        if (split.sessionBoostDb <= 0f) {
            releaseEffect()
        } else if (split.sessionBoostDb != appliedDb) {
            try {
                val fx = effect ?: DynamicsProcessing(
                    0, sessionId,
                    DynamicsProcessing.Config.Builder(
                        DynamicsProcessing.VARIANT_FAVOR_FREQUENCY_RESOLUTION, 2,
                        false, 0, false, 0, false, 0, false,
                    ).build(),
                ).also { effect = it }
                fx.setInputGainAllChannelsTo(split.sessionBoostDb)
                check(fx.setEnabled(true) == 0)
                appliedDb = split.sessionBoostDb
            } catch (_: RuntimeException) {
                releaseEffect()
            }
        }

        val actualPcmDb = if (sessionId > 0) config.preampDb - appliedDb else minOf(0f, config.preampDb)
        processor.updateConfig(config, actualPcmDb)
    }

    private fun releaseEffect() {
        effect?.release()
        effect = null
        appliedDb = 0f
    }

    fun release() {
        resolver.unregisterContentObserver(volumeObserver)
        runCatching { context.unregisterReceiver(volumeReceiver) }
        audio.unregisterAudioDeviceCallback(devices)
        sessionId = 0
        releaseEffect()
    }

    private companion object {
        const val ACTION_VOLUME_CHANGED = "android.media.VOLUME_CHANGED_ACTION"
        const val EXTRA_VOLUME_STREAM_TYPE = "android.media.EXTRA_VOLUME_STREAM_TYPE"
    }
}
