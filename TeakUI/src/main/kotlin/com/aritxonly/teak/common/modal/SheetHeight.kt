// Migrated from Deadliner 3b561656 working tree; see docs/deadliner-modal-migration.md.
package com.aritxonly.teak.common.modal

import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

/** FULL leaves an 8dp gap below the top system safe area; MEDIUM retains the 600dp body. */
enum class SheetHeight { MEDIUM, FULL }

internal fun SheetHeight.topInset(systemTop: Dp): Dp =
    systemTop.coerceAtLeast(0.dp) + if (this == SheetHeight.FULL) 8.dp else 0.dp

internal fun SheetHeight.bodyHeight(windowHeight: Dp, systemTop: Dp): Dp {
    // The overlay's existing handle strip consumes another 8dp above the Scaffold.
    val available = (windowHeight - topInset(systemTop) - 8.dp).coerceAtLeast(0.dp)
    return if (this == SheetHeight.FULL) available else minOf(600.dp, available)
}

/**
 * 面板实际高度。
 *
 * 传了 [maxBodyHeight]（视频页用它把面板最高点压到播放器下沿）就按它定高：
 * 不能再和 MEDIUM 的 600dp 自然高度取小，否则面板永远够不到播放器底部那条线。
 */
internal fun resolveSheetBodyHeight(
    naturalHeight: Dp,
    maxBodyHeight: Dp?,
    maxAvailableHeight: Dp,
): Dp = maxBodyHeight?.let { minOf(it, maxAvailableHeight) } ?: naturalHeight
