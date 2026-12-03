package top.finall.spindle.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.launch
import top.finall.spindle.AppGraph
import top.finall.spindle.data.userMessage
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.components.CardShape
import top.finall.spindle.ui.components.Glyph
import top.finall.spindle.ui.components.PillButton
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.basic.TextField
import top.yukonga.miuix.kmp.theme.MiuixTheme

@Composable
fun LoginScreen(graph: AppGraph) {
    val colors = MiuixTheme.colorScheme
    var server by rememberSaveable { mutableStateOf("") }
    var user by rememberSaveable { mutableStateOf("") }
    var password by rememberSaveable { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()

    Box(Modifier.fillMaxSize().background(colors.background), contentAlignment = Alignment.TopCenter) {
        Column(
            Modifier.widthIn(max = 480.dp).fillMaxWidth().statusBarsPadding().imePadding()
                .verticalScroll(rememberScrollState()).padding(horizontal = 24.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Spacer(Modifier.height(72.dp))
            Box(
                Modifier.size(84.dp).background(Accent, top.finall.spindle.ui.components.CoverShapeMedium),
                contentAlignment = Alignment.Center,
            ) { Glyph(SpindleIcons.Playlist, androidx.compose.ui.graphics.Color.White, size = 40.dp) }
            Spacer(Modifier.height(20.dp))
            Text("留声", fontSize = 30.sp, fontWeight = FontWeight.SemiBold, color = colors.onBackground)
            Text("连接你的 Emby 服务器", fontSize = 14.sp, color = colors.onSurfaceVariantSummary, modifier = Modifier.padding(top = 6.dp))
            Spacer(Modifier.height(36.dp))
            Column(
                Modifier.fillMaxWidth().background(colors.surfaceContainer, CardShape).padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                TextField(
                    value = server, onValueChange = { server = it }, label = "服务器地址",
                    singleLine = true, modifier = Modifier.fillMaxWidth(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                )
                TextField(value = user, onValueChange = { user = it }, label = "用户名", singleLine = true, modifier = Modifier.fillMaxWidth())
                TextField(
                    value = password, onValueChange = { password = it }, label = "密码", singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                    visualTransformation = PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
                )
            }
            if (error != null) {
                Text(error!!, color = Accent, fontSize = 13.sp, modifier = Modifier.padding(top = 12.dp))
            }
            Spacer(Modifier.height(24.dp))
            PillButton(
                text = if (busy) "正在连接…" else "登录",
                icon = null,
                modifier = Modifier.fillMaxWidth(),
                onClick = {
                    if (busy || server.isBlank() || user.isBlank()) return@PillButton
                    busy = true; error = null
                    scope.launch {
                        runCatching { graph.client.login(server, user.trim(), password) }
                            .onSuccess { s ->
                                graph.onLoggedIn(s)
                                graph.library.sync(full = true)
                            }
                            .onFailure { error = it.userMessage(); busy = false }
                    }
                },
            )
            Text(
                "首次登录会下载整个音乐库的索引，之后只做增量同步。",
                fontSize = 12.sp, color = colors.onSurfaceVariantSummary, modifier = Modifier.padding(top = 16.dp),
            )
        }
    }
}
