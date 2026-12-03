package com.aritxonly.teak.common.interaction

import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.isImeVisible
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController

/** 等控件处理完手势再判断是否为空白点击，保留点击、滑动和长按。 */
@Composable
fun Modifier.teakBlankTap(enabled: Boolean, onTap: () -> Unit): Modifier {
    val current by rememberUpdatedState(onTap)
    if (!enabled) return this
    return pointerInput(Unit) {
        awaitEachGesture {
            val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Final)
            var eligible = !down.isConsumed
            var pointer = down
            while (pointer.pressed) {
                val event = awaitPointerEvent(PointerEventPass.Final)
                pointer = event.changes.firstOrNull { it.id == down.id } ?: break
                if (pointer.isConsumed || (pointer.position - down.position).getDistance() > viewConfiguration.touchSlop ||
                    pointer.uptimeMillis - down.uptimeMillis >= viewConfiguration.longPressTimeoutMillis || event.changes.size > 1
                ) eligible = false
            }
            if (eligible && !pointer.pressed) current()
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun Modifier.teakDismissKeyboardOnBlank(): Modifier {
    val focus = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    return teakBlankTap(WindowInsets.isImeVisible) {
        focus.clearFocus()
        keyboard?.hide()
    }
}
