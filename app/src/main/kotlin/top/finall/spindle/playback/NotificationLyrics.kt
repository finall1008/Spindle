package top.finall.spindle.playback

import top.finall.spindle.data.LyricLine

data class LyricCue(val timeMs: Long, val text: String?)

/**
 * 通知栏实时歌词的时间轴解析与下一次切换延迟计算。
 * 与正在播放页一致提前 150ms 触发，抵消系统通知刷新延迟。
 */
object NotificationLyrics {
    const val LEAD_MS = 150L
    private const val MIN_DELAY_MS = 30L
    private const val MAX_DELAY_MS = 2_000L

    data class Evaluation(val text: String?, val nextDelayMs: Long?)

    /**
     * 将带时间戳的歌词整理为按时间升序排列的切换点：
     * - 无时间戳的纯文本歌词返回空列表（回退显示歌曲标题）；
     * - 同一时间戳存在多行（例如双语歌词）时优先取首条非空文本；
     * - 某时间戳下全部为空行时保留 `text = null`，间奏段自动回退歌曲标题。
     */
    fun buildCues(lines: List<LyricLine>): List<LyricCue> {
        val timed = lines.filter { it.timeMs != null }
        if (timed.isEmpty()) return emptyList()
        val grouped = LinkedHashMap<Long, MutableList<String>>()
        for (line in timed.sortedBy { it.timeMs!! }) {
            grouped.getOrPut(line.timeMs!!) { ArrayList(2) }.add(line.text.trim())
        }
        val cues = grouped.entries.map { (timeMs, texts) ->
            LyricCue(timeMs, texts.firstOrNull { it.isNotEmpty() })
        }
        return if (cues.any { it.text != null }) cues else emptyList()
    }

    /** 根据当前播放进度和倍速，返回应显示的歌词文本以及距下一次切换的真实等待毫秒数。 */
    fun evaluate(
        cues: List<LyricCue>,
        positionMs: Long,
        speed: Float = 1f,
        leadMs: Long = LEAD_MS,
    ): Evaluation {
        if (cues.isEmpty()) return Evaluation(null, null)
        val effectivePos = positionMs + leadMs
        val idx = cues.indexOfLast { it.timeMs <= effectivePos }
        val text = if (idx >= 0) cues[idx].text else null
        val next = cues.getOrNull(idx + 1) ?: return Evaluation(text, null)
        val deltaMediaMs = (next.timeMs - effectivePos).coerceAtLeast(16L)
        val safeSpeed = speed.coerceAtLeast(0.1f)
        val waitRealMs = (deltaMediaMs / safeSpeed).toLong().coerceIn(MIN_DELAY_MS, MAX_DELAY_MS)
        return Evaluation(text, waitRealMs)
    }
}
