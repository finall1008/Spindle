package com.aritxonly.teak.common.navigation

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.foundation.interaction.InteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer

/** 与分区胶囊一致的轻微按压与弹簧回弹。 */
@Composable
fun Modifier.teakPressScale(interaction: InteractionSource): Modifier {
    val pressed by interaction.collectIsPressedAsState()
    return teakPressScale(pressed)
}

@Composable
fun Modifier.teakPressScale(pressed: Boolean): Modifier {
    val scale by animateFloatAsState(if (pressed && com.aritxonly.teak.common.chrome.TeakMotion.enabled) 0.95f else 1f,
        spring(dampingRatio = 0.8f, stiffness = 320f), label = "teakPressScale")
    return graphicsLayer { scaleX = scale; scaleY = scale }
}
