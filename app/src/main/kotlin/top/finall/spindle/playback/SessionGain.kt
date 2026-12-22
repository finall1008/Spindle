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
import android.media.audiofx.LoudnessEnhancer
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import top.finall.spindle.data.EqualizerConfig
import kotlin.math.floor
import kotlin.math.roundToInt

internal data class GainPlan(
    /** 走系统混音器余量的纯线性会话增益（DynamicsProcessing inputGain，dB）。 */
    val linearSessionBoostDb: Float,
    /** 无系统余量时走原生响度增强的正增益（LoudnessEnhancer targetGain，dB）。 */
    val loudnessBoostDb: Float,
    /** 留在 PCM 端的前级增益（dB，通常 <= 0，仅在音效不可用时回退正增益）。 */
    val pcmPreampDb: Float,
)

/**
 * 统一规划「用户全局增益 + ReplayGain + EQ 频段峰值」的三段分配：
 * 1. 有系统混音器余量时（外放、有线、USB 非满音量）：优先用纯线性会话增益吸收，PCM 预留负前级，完全无损。
 * 2. 无系统余量时（蓝牙绝对音量、系统满音量）：剩余正前级交给原生 LoudnessEnhancer，
 *    避免送入 PCM 峰值限幅器后被 1:1 抵消导致音量上不去。
 * 3. 两种会话音效都不可用时，安全回退到 PCM 前级与 5 ms 真前瞻限幅。
 */
internal fun planGainDb(
    requestedPreampDb: Float,
    replayGainDb: Float,
    eqPeakBoostDb: Float,
    headroomDb: Float,
    sessionReady: Boolean,
    allowLoudnessEnhancer: Boolean = true,
): GainPlan {
    val safePreamp = if (requestedPreampDb.isFinite()) requestedPreampDb else 0f
    val safeRg = if (replayGainDb.isFinite()) replayGainDb else 0f
    val safeEqPeak = if (eqPeakBoostDb.isFinite()) eqPeakBoostDb.coerceAtLeast(0f) else 0f
    val totalPreamp = safePreamp + safeRg

    if (!sessionReady) {
        // 首次建立 AudioTrack 前不预先叠加正增益，避免缓冲中的音频被放大两次。
        return GainPlan(
            linearSessionBoostDb = 0f,
            loudnessBoostDb = 0f,
            pcmPreampDb = minOf(0f, totalPreamp),
        )
    }

    val desiredLinear = (totalPreamp + safeEqPeak).coerceAtLeast(0f)
    val linearBoost = sessionBoostDb(desiredLinear, headroomDb)
    val afterLinear = totalPreamp - linearBoost

    if (afterLinear > 0f && allowLoudnessEnhancer) {
        return GainPlan(
            linearSessionBoostDb = linearBoost,
            loudnessBoostDb = afterLinear,
            pcmPreampDb = 0f,
        )
    }

    return GainPlan(
        linearSessionBoostDb = linearBoost,
        loudnessBoostDb = 0f,
        pcmPreampDb = afterLinear,
    )
}

/** 留 1 dB 峰值余量，按滑块的 0.5 dB 步长向下取整，剩余部分交给后续链路。 */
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
    private var replayGainDb = 0f
    private var sessionId = 0
    private var dynamics: DynamicsProcessing? = null
    private var appliedLinearDb = 0f
    private var loudness: LoudnessEnhancer? = null
    private var appliedLoudnessMb = 0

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
        releaseEffects()
        sessionId = id
        refresh()
    }

    fun update(value: EqualizerConfig) {
        config = value.normalized()
        refresh()
    }

    fun updateReplayGain(db: Float) {
        val next = if (db.isFinite()) db else 0f
        if (replayGainDb == next) return
        replayGainDb = next
        refresh()
    }

    private fun headroomDb(): Float = runCatching {
        val stream = AudioManager.STREAM_MUSIC
        val volume = audio.getStreamVolume(stream)
        if (audio.isVolumeFixed || volume == 0) return 0f
        // 蓝牙绝对音量在耳机端衰减，不能把系统音量档位当作混音器余量；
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
        val eqPreamp = if (config.enabled) config.preampDb else 0f
        val eqPeak = if (config.enabled) EqualizerDsp.peakEqBoostDb(config) else 0f
        val ready = sessionId > 0
        val plan = planGainDb(
            requestedPreampDb = eqPreamp,
            replayGainDb = replayGainDb,
            eqPeakBoostDb = eqPeak,
            headroomDb = if (ready) headroomDb() else 0f,
            sessionReady = ready,
        )

        applyLinearSessionGain(plan.linearSessionBoostDb)

        val totalPreamp = eqPreamp + replayGainDb
        val remainingAfterLinear = totalPreamp - appliedLinearDb
        val targetLoudnessDb = if (ready && remainingAfterLinear > 0f) remainingAfterLinear else 0f
        applyLoudnessEnhancer(targetLoudnessDb)

        val appliedLoudnessDb = appliedLoudnessMb / 100f
        val actualPcmDb = if (ready) {
            totalPreamp - appliedLinearDb - appliedLoudnessDb
        } else {
            minOf(0f, totalPreamp)
        }
        processor.updateConfig(config, actualPcmDb)
    }

    private fun applyLinearSessionGain(boostDb: Float) {
        if (boostDb <= 0f || sessionId <= 0) {
            releaseDynamics()
            return
        }
        if (boostDb == appliedLinearDb && dynamics != null) return
        try {
            val fx = dynamics ?: DynamicsProcessing(
                0, sessionId,
                DynamicsProcessing.Config.Builder(
                    DynamicsProcessing.VARIANT_FAVOR_FREQUENCY_RESOLUTION, 2,
                    false, 0, false, 0, false, 0, false,
                ).build(),
            ).also { dynamics = it }
            fx.setInputGainAllChannelsTo(boostDb)
            check(fx.setEnabled(true) == 0)
            appliedLinearDb = boostDb
        } catch (_: RuntimeException) {
            releaseDynamics()
        }
    }

    private fun applyLoudnessEnhancer(boostDb: Float) {
        val targetMb = (boostDb * 100f).roundToInt().coerceAtLeast(0)
        if (targetMb <= 0 || sessionId <= 0) {
            releaseLoudness()
            return
        }
        if (targetMb == appliedLoudnessMb && loudness != null) return
        try {
            val fx = loudness ?: LoudnessEnhancer(sessionId).also { loudness = it }
            fx.setTargetGain(targetMb)
            check(fx.setEnabled(true) == 0)
            appliedLoudnessMb = targetMb
        } catch (_: RuntimeException) {
            releaseLoudness()
        }
    }

    private fun releaseDynamics() {
        runCatching { dynamics?.release() }
        dynamics = null
        appliedLinearDb = 0f
    }

    private fun releaseLoudness() {
        runCatching { loudness?.release() }
        loudness = null
        appliedLoudnessMb = 0
    }

    private fun releaseEffects() {
        releaseDynamics()
        releaseLoudness()
    }

    fun release() {
        resolver.unregisterContentObserver(volumeObserver)
        runCatching { context.unregisterReceiver(volumeReceiver) }
        audio.unregisterAudioDeviceCallback(devices)
        sessionId = 0
        releaseEffects()
    }

    private companion object {
        const val ACTION_VOLUME_CHANGED = "android.media.VOLUME_CHANGED_ACTION"
        const val EXTRA_VOLUME_STREAM_TYPE = "android.media.EXTRA_VOLUME_STREAM_TYPE"
    }
}
