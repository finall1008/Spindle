package com.aritxonly.teak.common.settings

import androidx.compose.ui.layout.boundsInWindow
import com.aritxonly.teak.common.theme.TeakUiStyle

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.animation.core.MutableTransitionState
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.rememberTransition
import androidx.compose.animation.core.snap
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.dropShadow
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.shadow.Shadow
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.BlurEffect
import androidx.compose.ui.graphics.TileMode
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInWindow
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.DialogWindowProvider
import com.aritxonly.teak.common.chrome.TeakChromeDefaults
import com.aritxonly.teak.common.chrome.TeakContinuousCornerShape
import com.aritxonly.teak.common.chrome.TeakLargeTitle
import com.aritxonly.teak.common.chrome.TeakMotion
import com.aritxonly.teak.common.chrome.TeakPageChrome
import com.aritxonly.teak.common.chrome.TeakPageScrollState
import com.aritxonly.teak.common.chrome.TrackTeakPageScroll
import com.aritxonly.teak.common.material.LocalTeakBackdrop
import com.aritxonly.teak.common.material.TeakGlassPanel
import kotlinx.coroutines.delay
import top.yukonga.miuix.kmp.basic.Scaffold
import top.yukonga.miuix.kmp.basic.Switch
import top.yukonga.miuix.kmp.blur.layerBackdrop
import top.yukonga.miuix.kmp.blur.rememberLayerBackdrop
import top.yukonga.miuix.kmp.basic.Surface
import top.yukonga.miuix.kmp.glass.GlassDropdownPreference
import top.yukonga.miuix.kmp.theme.MiuixTheme

private val CardShape = TeakContinuousCornerShape(22.dp)

/**
 * 设置页外壳：滚动大标题 + 返回键进度 + 统一列表间距。
 *
 * 页面内容按 [LazyListScope] 追加；卡片本身用 [TeakSettingsCard]，
 * 行用 [TeakSettingsSwitchRow] / [TeakSettingsDropdownRow] / [TeakSettingsActionRow]。
 */
@Composable
fun TeakSettingsPage(
    title: String,
    modifier: Modifier = Modifier,
    pageState: TeakPageScrollState = com.aritxonly.teak.common.chrome.LocalTeakPageScrollState.current,
    subtitle: String? = null,
    contentPadding: PaddingValues = PaddingValues(
        start = TeakUiStyle.design.contentInset(TeakChromeDefaults.ContentHorizontalPadding),
        end = TeakUiStyle.design.contentInset(TeakChromeDefaults.ContentHorizontalPadding),
        top = TeakChromeDefaults.ContentTopPadding,
        bottom = TeakChromeDefaults.ContentBottomPadding,
    ),
    verticalArrangement: Arrangement.Vertical = Arrangement.Top,
    content: LazyListScope.() -> Unit,
) {
    val listState = rememberLazyListState()
    TrackTeakPageScroll(listState, pageState)
    // Miuix 玻璃下拉菜单必须有它自己的 Scaffold 弹出宿主。
    // 这里用透明、无 inset 的 Scaffold，只提供 popupHost，不改变现有排版。
    //
    // 玻璃菜单不能采样包含它自己的整页 backdrop，否则会递归采样、卡死 GPU。
    // 给设置内容单独录一层 backdrop；弹出宿主在录层之外，只采样设置内容。
    val settingsBackground = MiuixTheme.colorScheme.background
    val settingsBackdrop = rememberLayerBackdrop {
        drawRect(settingsBackground)
        drawContent()
    }
    CompositionLocalProvider(LocalTeakBackdrop provides settingsBackdrop) {
        Scaffold(
            containerColor = Color.Transparent,
            contentWindowInsets = WindowInsets(0, 0, 0, 0),
        ) {
            LazyColumn(
                state = listState,
                modifier = modifier
                    .fillMaxSize()
                    .layerBackdrop(settingsBackdrop),
                contentPadding = PaddingValues(
                    start = contentPadding.calculateLeftPadding(androidx.compose.ui.platform.LocalLayoutDirection.current),
                    end = contentPadding.calculateRightPadding(androidx.compose.ui.platform.LocalLayoutDirection.current),
                    top = contentPadding.calculateTopPadding() + WindowInsets.statusBars.asPaddingValues().calculateTopPadding(),
                    bottom = contentPadding.calculateBottomPadding(),
                ),
                verticalArrangement = verticalArrangement,
            ) {
                item(key = "teak_settings_header") {
                    TeakLargeTitle(
                        title = title,
                        subtitle = subtitle,
                        pageState = pageState,
                    )
                }
                content()
            }
        }
    }
}

/** 设置分组卡片：保持原来的连续曲率圆角卡片，只让内部每一行使用统一行样式。 */
@Composable
fun TeakSettingsCard(
    title: String? = null,
    modifier: Modifier = Modifier,
    content: @Composable ColumnScope.() -> Unit,
) {
    val colors = MiuixTheme.colorScheme
    val classic = TeakUiStyle.isClassic
    Column(modifier = modifier.padding(top = if (classic) 8.dp else 12.dp)) {
        if (!title.isNullOrBlank()) {
            Text(
                text = title,
                modifier = Modifier.padding(
                    start = TeakUiStyle.design.sectionTitleStart,
                    top = TeakUiStyle.design.sectionTitleTop,
                    bottom = 5.dp,
                ),
                color = colors.onBackgroundVariant,
                fontSize = 11.5.sp,
            )
        }
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .teakSectionSurface(TeakUiStyle.design, CardShape, colors.surfaceContainer),
            content = content,
        )
    }
}

@Composable
fun TeakSettingsSwitchRow(
    title: String,
    description: String = "",
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit,
) {
    top.yukonga.miuix.kmp.preference.SwitchPreference(
        title = title,
        summary = description.takeIf { it.isNotBlank() },
        checked = checked,
        onCheckedChange = onCheckedChange,
    )
}

@Composable
fun TeakSettingsValueRow(
    title: String,
    value: String,
) {
    val colors = MiuixTheme.colorScheme
    top.yukonga.miuix.kmp.basic.BasicComponent(
        title = title,
        endActions = {
            top.yukonga.miuix.kmp.basic.Text(
                text = value,
                color = colors.onSurfaceVariantActions,
                fontSize = 14.sp,
            )
        },
    )
}

@Composable
fun TeakSettingsActionRow(
    title: String,
    trailing: String = "",
    color: Color? = null,
    onClick: () -> Unit,
) {
    val colors = MiuixTheme.colorScheme
    top.yukonga.miuix.kmp.preference.ArrowPreference(
        title = title,
        titleColor = top.yukonga.miuix.kmp.basic.BasicComponentDefaults.titleColor(
            color = color ?: colors.onBackground,
        ),
        endActions = {
            if (trailing.isNotBlank()) {
                top.yukonga.miuix.kmp.basic.Text(
                    text = trailing,
                    color = colors.onSurfaceVariantActions,
                    fontSize = 13.sp,
                )
            }
        },
        onClick = onClick,
    )
}

/**
 * 点击整行后弹出选项：弹簧 + 由模糊变清晰的玻璃二级菜单。
 *
 * 菜单宽度 196dp，右对齐到当前行，纵向盖住行本身；点外部收起，打开后的 260ms 内不响应外部点击。
 */
@Composable
fun TeakSettingsDropdownRow(
    title: String,
    description: String = "",
    options: List<String>,
    selected: Int,
    onSelected: (Int) -> Unit,
    modifier: Modifier = Modifier,
    accentColor: Color? = null,
    panelWidth: androidx.compose.ui.unit.Dp = 220.dp,
    /** 关闭时右侧显示的文字；为空时用当前选项。用于 CDN 这种“收起不显示测速”的场景。 */
    closedValue: String? = null,
    /** 展开瞬间的回调，用于 CDN 这类“打开选择框才测速”的场景。 */
    onOpen: (() -> Unit)? = null,
) {
    if (options.isEmpty()) return
    if (TeakUiStyle.isClassic && com.aritxonly.teak.common.theme.LocalTeakPredictiveBackEnabled.current) {
        PredictiveClassicDropdown(title, description, options, selected, onSelected, modifier, panelWidth, closedValue, onOpen)
        return
    }
    // 经典样式使用 Miuix 的普通 Overlay 下拉，平面菜单不带玻璃和圆角浮层。
    if (TeakUiStyle.isClassic) {
        top.yukonga.miuix.kmp.preference.OverlayDropdownPreference(
            items = options,
            selectedIndex = selected.coerceIn(0, options.lastIndex),
            title = title,
            modifier = modifier,
            summary = description.takeIf { it.isNotBlank() },
            showValue = true,
            renderInRootScaffold = true,
            onExpandedChange = { if (it) onOpen?.invoke() },
            onSelectedIndexChange = onSelected,
        )
        return
    }
    // 设置页的二级菜单统一使用玻璃版；没有可采样背景时由组件自己退化为纯色。
    // 经典样式不采样玻璃，直接退化为纯色菜单。
    val backdrop = if (TeakUiStyle.isClassic) null else LocalTeakBackdrop.current
    GlassDropdownPreference(
        onSelectedIndexChange = onSelected,
        items = options,
        selectedIndex = selected.coerceIn(0, options.lastIndex),
        title = title,
        backdrop = backdrop,
        modifier = modifier,
        summary = description.takeIf { it.isNotBlank() },
        showValue = true,
        renderInRootScaffold = false,
        onExpandedChange = { expanded ->
            if (expanded) onOpen?.invoke()
            if (TeakDebugLog.enabled) {
                TeakDebugLog.record(
                    "MENU",
                    "glass title=$title expanded=$expanded options=${options.size} " +
                        "selected=$selected backdrop=${backdrop != null}",
                )
            }
        },
    )
}

@Composable
private fun PredictiveClassicDropdown(
    title: String, description: String, options: List<String>, selected: Int,
    onSelected: (Int) -> Unit, modifier: Modifier, panelWidth: androidx.compose.ui.unit.Dp,
    closedValue: String?, onOpen: (() -> Unit)?,
) {
    var expanded by remember { mutableStateOf(false) }
    var bounds by remember { mutableStateOf(androidx.compose.ui.geometry.Rect.Zero) }
    top.yukonga.miuix.kmp.basic.BasicComponent(
        title = title,
        summary = description.takeIf { it.isNotBlank() },
        modifier = modifier.onGloballyPositioned { bounds = it.boundsInWindow() },
        endActions = {
            top.yukonga.miuix.kmp.basic.Text(
                text = closedValue ?: options.getOrNull(selected).orEmpty(),
                color = MiuixTheme.colorScheme.onSurfaceVariantActions,
                fontSize = 14.sp,
            )
        },
        onClick = { expanded = true; onOpen?.invoke() },
    )
    com.aritxonly.teak.common.modal.TeakAnchoredGlassMenu(
        visible = expanded, onDismiss = { expanded = false }, anchorInWindow = bounds,
        minWidth = panelWidth, maxWidth = panelWidth,
    ) {
        options.forEachIndexed { index, option ->
            top.yukonga.miuix.kmp.glass.GlassPopupItem(
                text = option, selected = selected == index,
                onClick = { expanded = false; onSelected(index) },
            )
        }
    }
}
