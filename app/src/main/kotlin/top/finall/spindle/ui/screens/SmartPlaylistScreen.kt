package top.finall.spindle.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aritxonly.teak.common.chrome.TeakTopGlassButton
import com.aritxonly.teak.common.modal.MiuixBottomSheet
import com.aritxonly.teak.common.modal.SheetHeight
import com.aritxonly.teak.common.modal.TextButton
import kotlinx.coroutines.launch
import top.finall.spindle.data.FieldKind
import top.finall.spindle.data.SmartField
import top.finall.spindle.data.SmartOp
import top.finall.spindle.data.SmartPlaylist
import top.finall.spindle.data.SmartRule
import top.finall.spindle.data.TrackSortKey
import top.finall.spindle.data.evaluate
import top.finall.spindle.data.userMessage
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.Route
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.TrackMenu
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.AnchoredMenu
import top.finall.spindle.ui.components.CardShape
import top.finall.spindle.ui.components.EmptyState
import top.finall.spindle.ui.components.Glyph
import top.finall.spindle.ui.components.ListPage
import top.finall.spindle.ui.components.MenuItem
import top.finall.spindle.ui.components.PillButton
import top.finall.spindle.ui.components.TrackMoreButton
import top.finall.spindle.ui.components.TrackRow
import top.finall.spindle.ui.components.formatTotal
import top.finall.spindle.ui.sheets.ConfirmDialog
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.basic.TextField
import top.yukonga.miuix.kmp.theme.MiuixTheme

/** 规则的一句话描述，用于列表副标题。 */
fun SmartPlaylist.describe(): String =
    if (rules.isEmpty()) "全部歌曲" else rules.joinToString(if (matchAll) " 且 " else " 或 ") { r ->
        when (r.field.kind) {
            FieldKind.Bool -> "${r.field.label}：${r.op.label}"
            FieldKind.Days -> "${r.field.label}${if (r.op == SmartOp.Within) "在最近 ${r.value} 天内" else "超过 ${r.value} 天"}"
            else -> "${r.field.label}${r.op.label}「${r.value}」"
        }
    }

@Composable
fun SmartIcon(modifier: Modifier) {
    Box(modifier.clip(CardShape).background(Accent.copy(alpha = 0.14f)), contentAlignment = Alignment.Center) {
        Glyph(SpindleIcons.Smart, Accent, size = 28.dp)
    }
}

@Composable
fun SmartPlaylistScreen(id: String) {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val smart by app.graph.smart.items.collectAsState()
    val player by app.graph.player.state.collectAsState()
    val p = smart.firstOrNull { it.id == id }
    val tracks = remember(snap, p) { p?.evaluate(snap.tracks.values) ?: emptyList() }
    var editing by remember { mutableStateOf(false) }
    var deleting by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val colors = MiuixTheme.colorScheme
    if (p == null) {
        ListPage("智能歌单", onBack = { app.back() }) { item { EmptyState("智能歌单不存在") } }
        return
    }

    ListPage(
        title = p.name, onBack = { app.back() }, showTitle = false,
        actions = {
            TeakTopGlassButton(onClick = { editing = true }) { Glyph(SpindleIcons.Edit, colors.onSurface, size = 22.dp) }
            Spacer(Modifier.width(8.dp))
            AnchoredMenu(items = {
                listOf(
                    MenuItem(if (app.graph.settings.isPinned("smart:$id")) "从首页取消固定" else "固定到首页", SpindleIcons.Pin) {
                        app.graph.settings.togglePinned("smart:$id")
                    },
                    MenuItem("保存为 Emby 歌单", SpindleIcons.AddPlaylist) {
                        scope.launch {
                            app.graph.library.createPlaylist(p.name, tracks.map { it.id })
                                .onSuccess { app.toast("已在 Emby 创建「${p.name}」（${tracks.size} 首）") }
                                .onFailure { app.toast("创建失败：${it.userMessage()}") }
                        }
                    },
                    MenuItem("下载全部", SpindleIcons.Download) { app.graph.downloads.enqueue(tracks); app.toast("已加入下载队列") },
                    MenuItem("删除智能歌单", SpindleIcons.Delete, danger = true) { deleting = true },
                )
            }) { open -> TeakTopGlassButton(onClick = open) { Glyph(SpindleIcons.More, colors.onSurface, size = 22.dp) } }
        },
    ) {
        item("header") {
            Column(Modifier.fillMaxWidth().padding(top = 64.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                SmartIcon(Modifier.size(150.dp))
                Spacer(Modifier.height(16.dp))
                Text(p.name, fontSize = 24.sp, fontWeight = FontWeight.SemiBold, color = colors.onBackground, textAlign = TextAlign.Center)
                Text("${tracks.size} 首 · ${formatTotal(tracks.sumOf { it.durationMs })}", fontSize = 13.sp, color = colors.onSurfaceVariantSummary, modifier = Modifier.padding(top = 4.dp))
                Text(p.describe(), fontSize = 12.sp, color = colors.onSurfaceVariantSummary, textAlign = TextAlign.Center, modifier = Modifier.padding(horizontal = 32.dp, vertical = 4.dp))
                Row(Modifier.padding(16.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    PillButton("播放", SpindleIcons.Play, { app.graph.player.play(tracks, 0, shuffle = false) }, Modifier.weight(1f))
                    PillButton("随机播放", SpindleIcons.Shuffle, { app.graph.player.play(tracks, shuffle = true) }, Modifier.weight(1f), primary = false)
                }
            }
        }
        if (tracks.isEmpty()) item { EmptyState("没有符合条件的歌曲") }
        itemsIndexed(tracks, key = { _, t -> t.id }) { i, t ->
            TrackRow(t, onClick = { app.graph.player.play(tracks, i) }, playing = player.current?.trackId == t.id, onLongClick = { app.trackMenu = TrackMenu(t) }) {
                TrackMoreButton(t)
            }
        }
    }

    SmartPlaylistEditor(show = editing, initial = p, onDismiss = { editing = false })
    if (deleting) {
        ConfirmDialog("删除智能歌单", "只删除本机保存的规则，不影响 Emby。", "删除", onDismiss = { deleting = false }) {
            deleting = false; app.graph.smart.delete(id); app.back()
        }
    }
}

private val SortKeys = TrackSortKey.entries.filter { it != TrackSortKey.Path }

@Composable
private fun Chip(text: String, onClick: () -> Unit, active: Boolean = false) {
    val colors = MiuixTheme.colorScheme
    Text(
        text, fontSize = 14.sp, color = if (active) Color.White else colors.onSurface,
        modifier = Modifier.clip(RoundedCornerShape(50)).background(if (active) Accent else colors.surfaceContainerHigh)
            .clickable(onClick = onClick).padding(horizontal = 14.dp, vertical = 8.dp),
    )
}

/** 新建 / 编辑智能歌单。保存时如果是新建，跳转到详情页。 */
@Composable
fun SmartPlaylistEditor(show: Boolean, initial: SmartPlaylist?, onDismiss: () -> Unit) {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val colors = MiuixTheme.colorScheme
    val key = initial?.id ?: "new"
    var name by remember(key, show) { mutableStateOf(initial?.name ?: "") }
    var matchAll by remember(key, show) { mutableStateOf(initial?.matchAll ?: true) }
    var sort by remember(key, show) { mutableStateOf(initial?.sort ?: TrackSortKey.Artist) }
    var desc by remember(key, show) { mutableStateOf(initial?.descending ?: false) }
    var limit by remember(key, show) { mutableStateOf(initial?.limit?.toString() ?: "") }
    val rules = remember(key, show) { mutableStateListOf<SmartRule>().apply { addAll(initial?.rules ?: listOf(SmartRule(SmartField.Genre, SmartOp.Contains, ""))) } }
    val draft = SmartPlaylist(initial?.id ?: "", name, rules.toList(), matchAll, sort, desc, limit.toIntOrNull())
    val count = remember(snap, draft) { draft.evaluate(snap.tracks.values).size }

    MiuixBottomSheet(
        show = show, title = if (initial == null) "新建智能歌单" else "编辑智能歌单", onDismissRequest = onDismiss,
        sheetHeight = SheetHeight.FULL, contentFadeHeight = 8.dp,
        endAction = {
            TextButton(onClick = {
                if (name.isBlank()) { app.toast("请填写名称"); return@TextButton }
                val saved = draft.copy(id = initial?.id ?: java.util.UUID.randomUUID().toString(), name = name.trim())
                app.graph.smart.save(saved)
                onDismiss()
                if (initial == null) app.push(Route.Smart(saved.id))
            }) { Text("保存", color = Accent, fontWeight = FontWeight.Medium) }
        },
    ) { pad ->
        Column(
            Modifier.verticalScroll(rememberScrollState()).padding(pad).padding(horizontal = 20.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            TextField(name, { name = it }, label = "名称", singleLine = true, modifier = Modifier.fillMaxWidth())
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("满足", color = colors.onSurfaceVariantSummary, fontSize = 14.sp)
                Chip("全部条件", { matchAll = true }, matchAll)
                Chip("任一条件", { matchAll = false }, !matchAll)
            }
            rules.forEachIndexed { i, rule ->
                Column(
                    Modifier.fillMaxWidth().clip(CardShape).background(colors.surfaceContainer).padding(12.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        AnchoredMenu(items = {
                            SmartField.entries.map { f ->
                                MenuItem(f.label, checked = f == rule.field) {
                                    rules[i] = if (f.kind == rule.field.kind) rule.copy(field = f) else SmartRule(f, SmartOp.forKind(f.kind).first(), "")
                                }
                            }
                        }) { open -> Chip(rule.field.label, open) }
                        AnchoredMenu(items = {
                            SmartOp.forKind(rule.field.kind).map { o -> MenuItem(o.label, checked = o == rule.op) { rules[i] = rule.copy(op = o) } }
                        }) { open -> Chip(rule.op.label, open) }
                        Spacer(Modifier.weight(1f))
                        Box(Modifier.size(36.dp).clip(RoundedCornerShape(50)).clickable { rules.removeAt(i) }, contentAlignment = Alignment.Center) {
                            Glyph(SpindleIcons.Close, colors.onSurfaceVariantSummary, size = 18.dp)
                        }
                    }
                    if (rule.field.kind != FieldKind.Bool) {
                        val numeric = rule.field.kind != FieldKind.Text
                        TextField(
                            rule.value, { rules[i] = rule.copy(value = it) },
                            label = when (rule.field.kind) { FieldKind.Days -> "天数"; FieldKind.Number -> "数值"; else -> "文字" },
                            singleLine = true, modifier = Modifier.fillMaxWidth(),
                            keyboardOptions = KeyboardOptions(keyboardType = if (numeric) KeyboardType.Number else KeyboardType.Text),
                        )
                    }
                }
            }
            Chip("＋ 添加条件", { rules.add(SmartRule(SmartField.Artist, SmartOp.Contains, "")) })
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("排序", color = colors.onSurfaceVariantSummary, fontSize = 14.sp)
                AnchoredMenu(items = { SortKeys.map { k -> MenuItem(k.label, checked = k == sort) { sort = k } } }) { open -> Chip(sort.label, open) }
                Chip(if (desc) "降序" else "升序", { desc = !desc })
            }
            TextField(
                limit, { limit = it.filter(Char::isDigit) }, label = "最多多少首（留空不限）", singleLine = true,
                modifier = Modifier.fillMaxWidth(), keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
            )
            Text("当前匹配 $count 首", color = Accent, fontSize = 13.sp)
            Text("智能歌单保存在本机，随音乐库实时更新；可在详情页保存为 Emby 歌单。", color = colors.onSurfaceVariantSummary, fontSize = 12.sp)
            Spacer(Modifier.height(32.dp))
        }
    }
}
