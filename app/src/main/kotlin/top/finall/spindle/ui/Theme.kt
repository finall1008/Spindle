package top.finall.spindle.ui

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalView
import androidx.core.view.WindowCompat
import com.aritxonly.teak.common.settings.hostActivity
import com.aritxonly.teak.common.theme.TeakTheme
import top.finall.spindle.data.Settings
import top.yukonga.miuix.kmp.theme.darkColorScheme as miuixDark
import top.yukonga.miuix.kmp.theme.lightColorScheme as miuixLight

/** 品牌色：偏暖的珊瑚红，和 HyperOS 音乐的红色同一色系但更柔和。 */
val Accent = Color(0xFFFF4D5E)
private val AccentDeep = Color(0xFFE23B4E)

private fun lightColors() = miuixLight(
    primary = Accent,
    onPrimary = Color.White,
    primaryVariant = Accent,
    onPrimaryVariant = Color(0xFF5A1F27),
    secondaryVariant = Accent,
    onSecondaryVariant = Color.White,
    background = Color(0xFFF3F3F3),
    onBackground = Color(0xFF191919),
    onBackgroundVariant = Color(0xFF6F6F6F),
    surface = Color(0xFFF3F3F3),
    onSurface = Color(0xFF191919),
    surfaceVariant = Color(0xFFECECEC),
    onSurfaceSecondary = Color(0xFF191919).copy(alpha = 0.8f),
    onSurfaceVariantSummary = Color(0xFF6F6F6F),
    disabledOnSurface = Color(0xFF6F6F6F).copy(alpha = 0.5f),
    surfaceContainer = Color(0xFFFFFFFF),
    onSurfaceContainer = Color(0xFF191919),
    onSurfaceContainerVariant = Color(0xFF6F6F6F),
    surfaceContainerHigh = Color(0xFFE8E8E8),
    onSurfaceContainerHigh = Color(0xFF191919),
    surfaceContainerHighest = Color(0xFFE8E8E8),
    onSurfaceContainerHighest = Color(0xFF191919),
    outline = Color(0xFFD9D9D9),
    dividerLine = Color(0xFFE0E0E0),
)

private fun darkColors() = miuixDark(
    primary = Accent,
    onPrimary = Color.White,
    primaryVariant = AccentDeep,
    onPrimaryVariant = Color(0xFFFFD9DD),
    secondaryVariant = AccentDeep,
    onSecondaryVariant = Color.White,
    background = Color(0xFF000000),
    onBackground = Color(0xFFF2F2F2),
    onBackgroundVariant = Color(0xFFA6A6A6),
    surface = Color(0xFF000000),
    onSurface = Color(0xFFF2F2F2),
    surfaceVariant = Color(0xFF333333),
    onSurfaceSecondary = Color(0xFFF2F2F2).copy(alpha = 0.8f),
    onSurfaceVariantSummary = Color(0xFFA6A6A6),
    disabledOnSurface = Color(0xFFA6A6A6).copy(alpha = 0.5f),
    surfaceContainer = Color(0xFF1C1C1E),
    onSurfaceContainer = Color(0xFFF2F2F2),
    onSurfaceContainerVariant = Color(0xFFA6A6A6),
    surfaceContainerHigh = Color(0xFF242424),
    onSurfaceContainerHigh = Color(0xFFF2F2F2),
    surfaceContainerHighest = Color(0xFF2D2D2D),
    onSurfaceContainerHighest = Color(0xFFF2F2F2),
    outline = Color(0xFF404040),
    dividerLine = Color(0xFF393939),
)

@Composable
fun SpindleTheme(
    settings: Settings,
    forceDarkSystemBars: () -> Boolean = { false },
    content: @Composable () -> Unit,
) {
    val dark = when (settings.themeMode) {
        1 -> false
        2 -> true
        else -> isSystemInDarkTheme()
    }
    val miuix = if (dark) darkColors() else lightColors()
    val base = if (dark) darkColorScheme() else lightColorScheme()
    val material = base.copy(
        primary = miuix.primary,
        background = miuix.background,
        onBackground = miuix.onBackground,
        surface = miuix.surface,
        onSurface = miuix.onSurface,
        surfaceVariant = miuix.surfaceVariant,
        onSurfaceVariant = miuix.onBackgroundVariant,
        surfaceContainer = miuix.surfaceContainer,
        surfaceContainerHigh = miuix.surfaceContainerHigh,
        surfaceContainerHighest = miuix.surfaceContainerHighest,
        outline = miuix.outline,
        outlineVariant = miuix.dividerLine,
    )
    TeakTheme(
        dark = dark,
        lightColors = lightColors(),
        darkColors = darkColors(),
        materialColors = material,
        blurEnabled = settings.blurEnabled,
        refractionEnabled = settings.blurEnabled,
    ) {
        SyncSystemBars(darkTheme = dark, forceDark = forceDarkSystemBars)
        content()
    }
}

@Composable
private fun SyncSystemBars(darkTheme: Boolean, forceDark: () -> Boolean) {
    val lightIcons = !darkTheme && !forceDark()
    val view = LocalView.current
    DisposableEffect(view, lightIcons) {
        view.context.hostActivity()?.window?.let { window ->
            WindowCompat.getInsetsController(window, window.decorView).apply {
                isAppearanceLightStatusBars = lightIcons
                isAppearanceLightNavigationBars = lightIcons
            }
        }
        onDispose { }
    }
}
