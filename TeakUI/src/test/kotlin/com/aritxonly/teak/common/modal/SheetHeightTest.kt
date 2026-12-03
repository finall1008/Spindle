package com.aritxonly.teak.common.modal

import androidx.compose.ui.unit.dp
import org.junit.Assert.assertEquals
import org.junit.Test

class SheetHeightTest {
    @Test fun fullIncludesHandleAndStopsEightDpBelowTheSystemSafeArea() {
        assertEquals(32.dp, SheetHeight.FULL.topInset(24.dp))
        assertEquals(859.dp, SheetHeight.FULL.bodyHeight(899.dp, 24.dp))
        assertEquals(899.dp - 24.dp - 8.dp,
            SheetHeight.FULL.bodyHeight(899.dp, 24.dp) + 8.dp)
    }
    @Test fun mediumKeepsTheExistingBodyHeightAndFitsSmallWindows() {
        assertEquals(600.dp, SheetHeight.MEDIUM.bodyHeight(899.dp, 24.dp))
        assertEquals(368.dp, SheetHeight.MEDIUM.bodyHeight(400.dp, 24.dp))
        assertEquals(24.dp, SheetHeight.MEDIUM.topInset(24.dp))
    }
    @Test fun fullRecomputesForLandscapeAndDoesNotProduceNegativeConstraints() {
        assertEquals(360.dp, SheetHeight.FULL.bodyHeight(400.dp, 24.dp))
        assertEquals(0.dp, SheetHeight.FULL.bodyHeight(30.dp, 24.dp))
    }

    /**
     * 视频页把播放器下沿当作面板最高点：显式上限不能再被 MEDIUM 的 600dp 截短，
     * 否则「贴住播放器底部」永远差一截；同时仍受窗口可用高度约束。
     */
    @Test fun explicitMaxBodyHeightWinsOverTheMediumNaturalCap() {
        assertEquals(750.dp, resolveSheetBodyHeight(600.dp, 750.dp, 979.dp))
        assertEquals(600.dp, resolveSheetBodyHeight(600.dp, null, 979.dp))
        assertEquals(979.dp, resolveSheetBodyHeight(600.dp, 1200.dp, 979.dp))
        assertEquals(480.dp, resolveSheetBodyHeight(600.dp, 480.dp, 979.dp))
    }
}
