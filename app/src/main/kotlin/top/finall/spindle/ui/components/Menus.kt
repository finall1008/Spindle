package top.finall.spindle.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aritxonly.teak.common.modal.TeakAnchoredGlassMenu
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.SpindleIcons
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.theme.MiuixTheme

data class MenuItem(val label: String, val icon: ImageVector? = null, val checked: Boolean = false, val danger: Boolean = false, val onClick: () -> Unit)

/** 锚定在触发控件上的玻璃菜单。[anchor] 内容点击后弹出。 */
@Composable
fun AnchoredMenu(
    items: () -> List<MenuItem>,
    anchor: @Composable (open: () -> Unit) -> Unit,
) {
    var open by remember { mutableStateOf(false) }
    var rect by remember { mutableStateOf(Rect.Zero) }
    Box(Modifier.onGloballyPositioned { rect = it.boundsInWindow() }) {
        anchor { open = true }
    }
    TeakAnchoredGlassMenu(visible = open, onDismiss = { open = false }, anchorInWindow = rect, minWidth = 180.dp) {
        items().forEach { item -> MenuRow(item) { open = false; item.onClick() } }
    }
}

@Composable
private fun MenuRow(item: MenuItem, onClick: () -> Unit) {
    val colors = MiuixTheme.colorScheme
    val fg = when {
        item.danger -> Accent
        item.checked -> Accent
        else -> colors.onSurface
    }
    Row(
        Modifier.fillMaxWidth().clickable(onClick = onClick).padding(horizontal = 18.dp, vertical = 13.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (item.icon != null) { Glyph(item.icon, fg, size = 19.dp); Spacer(Modifier.width(12.dp)) }
        Text(item.label, color = fg, fontSize = 15.sp, fontWeight = if (item.checked) FontWeight.Medium else FontWeight.Normal, modifier = Modifier.weight(1f))
        if (item.checked) Glyph(SpindleIcons.Check, Accent, size = 18.dp)
    }
}

/** 列表上方的排序条：「排序：标题 ↑」，点击弹出排序菜单。 */
@Composable
fun SortBar(
    keys: List<String>,
    selected: Int,
    descending: Boolean,
    onSelect: (Int) -> Unit,
    onToggleDirection: () -> Unit,
    modifier: Modifier = Modifier,
    horizontalPadding: androidx.compose.ui.unit.Dp = 16.dp,
    trailing: @Composable () -> Unit = {},
) {
    val colors = MiuixTheme.colorScheme
    Row(modifier.fillMaxWidth().padding(horizontal = horizontalPadding, vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
        AnchoredMenu(
            items = { keys.mapIndexed { i, k -> MenuItem(k, checked = i == selected) { onSelect(i) } } },
        ) { open ->
            Row(
                Modifier.clip(RoundedCornerShape(50)).background(colors.surfaceContainer).clickable(onClick = open)
                    .padding(horizontal = 14.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Glyph(SpindleIcons.Sort, colors.onSurfaceVariantSummary, size = 16.dp)
                Spacer(Modifier.width(6.dp))
                Text(keys.getOrElse(selected) { "" }, fontSize = 13.sp, color = colors.onSurface)
            }
        }
        Spacer(Modifier.width(8.dp))
        Box(
            Modifier.clip(RoundedCornerShape(50)).background(colors.surfaceContainer).clickable(onClick = onToggleDirection)
                .padding(horizontal = 12.dp, vertical = 8.dp),
        ) {
            Text(if (descending) "降序" else "升序", fontSize = 13.sp, color = colors.onSurface)
        }
        Spacer(Modifier.weight(1f))
        trailing()
    }
    Spacer(Modifier.height(4.dp))
}
