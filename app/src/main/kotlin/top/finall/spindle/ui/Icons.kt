package top.finall.spindle.ui

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.unit.dp

/**
 * 线性图标（24 视口、圆头圆角，Lucide 风格，ISC 许可见 TeakUI/docs/licenses）。
 * 播放控制类用实心圆角图形。
 */
object SpindleIcons {
    private fun line(name: String, vararg paths: String, width: Float = 1.9f): ImageVector =
        ImageVector.Builder(name, 24.dp, 24.dp, 24f, 24f).apply {
            paths.forEach {
                addPath(
                    PathParser().parsePathString(it).toNodes(),
                    stroke = SolidColor(Color.Black), strokeLineWidth = width,
                    strokeLineCap = StrokeCap.Round, strokeLineJoin = StrokeJoin.Round,
                )
            }
        }.build()

    private fun solid(name: String, vararg paths: String): ImageVector =
        ImageVector.Builder(name, 24.dp, 24.dp, 24f, 24f).apply {
            paths.forEach { addPath(PathParser().parsePathString(it).toNodes(), fill = SolidColor(Color.Black)) }
        }.build()

    val Play = solid("play", "M7.2 4.1C6.2 3.5 5 4.2 5 5.4v13.2c0 1.2 1.2 1.9 2.2 1.3l11-6.6c1-.6 1-2 0-2.6z")
    val Pause = solid("pause", "M7.5 4h1.8c.8 0 1.5.7 1.5 1.5v13c0 .8-.7 1.5-1.5 1.5H7.5C6.7 20 6 19.3 6 18.5v-13C6 4.7 6.7 4 7.5 4z", "M14.7 4h1.8c.8 0 1.5.7 1.5 1.5v13c0 .8-.7 1.5-1.5 1.5h-1.8c-.8 0-1.5-.7-1.5-1.5v-13c0-.8.7-1.5 1.5-1.5z")
    val Next = solid("next", "M4.6 5.3C3.9 4.8 3 5.3 3 6.2v11.6c0 .9.9 1.4 1.6.9l8.4-5.8c.6-.4.6-1.4 0-1.8z", "M12.6 5.3c-.7-.5-1.6 0-1.6.9v11.6c0 .9.9 1.4 1.6.9l8.4-5.8c.6-.4.6-1.4 0-1.8z")
    val Previous = solid("prev", "M19.4 5.3c.7-.5 1.6 0 1.6.9v11.6c0 .9-.9 1.4-1.6.9L11 12.9c-.6-.4-.6-1.4 0-1.8z", "M11.4 5.3c.7-.5 1.6 0 1.6.9v11.6c0 .9-.9 1.4-1.6.9L3 12.9c-.6-.4-.6-1.4 0-1.8z")
    val Shuffle = line("shuffle", "M2 18h1.4c1.3 0 2.5-.6 3.3-1.7l6.1-8.6c.7-1.1 2-1.7 3.3-1.7H22", "M18 2l4 4-4 4", "M2 6h1.9c1.5 0 2.9.9 3.6 2.2", "M22 18h-5.9c-1.3 0-2.6-.7-3.3-1.8l-.5-.8", "M18 14l4 4-4 4")
    val Repeat = line("repeat", "M17 2l4 4-4 4", "M3 11v-1a4 4 0 0 1 4-4h14", "M7 22l-4-4 4-4", "M21 13v1a4 4 0 0 1-4 4H3")
    val RepeatOne = line("repeat1", "M17 2l4 4-4 4", "M3 11v-1a4 4 0 0 1 4-4h14", "M7 22l-4-4 4-4", "M21 13v1a4 4 0 0 1-4 4H3", "M11 10h1v4")
    val Queue = line("queue", "M3 6h12", "M3 12h12", "M3 18h7", "M20 9v9", "M17.5 20.5a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5z")
    val Lyrics = line("lyrics", "M17 6H3", "M21 12H8", "M21 18H8", "M3 12v6")
    val Heart = line("heart", "M19 14c1.5-1.5 3-3.2 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.8 0-3 .5-4.5 2-1.5-1.5-2.7-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.3 1.5 4 3 5.5l7 7z")
    val HeartFilled = solid("heartf", "M19 14c1.5-1.5 3-3.2 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.8 0-3 .5-4.5 2-1.5-1.5-2.7-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.3 1.5 4 3 5.5l7 7z")
    val More = solid("more", "M12 13.6a1.6 1.6 0 1 0 0-3.2 1.6 1.6 0 0 0 0 3.2z", "M5 13.6a1.6 1.6 0 1 0 0-3.2 1.6 1.6 0 0 0 0 3.2z", "M19 13.6a1.6 1.6 0 1 0 0-3.2 1.6 1.6 0 0 0 0 3.2z")
    val Search = line("search", "M11 19a8 8 0 1 0 0-16 8 8 0 0 0 0 16z", "M21 21l-4.3-4.3")
    val Home = line("home", "M3 10a2 2 0 0 1 .7-1.5l7-6a2 2 0 0 1 2.6 0l7 6A2 2 0 0 1 21 10v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z", "M15 21v-8a1 1 0 0 0-1-1h-4a1 1 0 0 0-1 1v8")
    val Library = line("library", "M16 6l4 14", "M12 6v14", "M8 8v12", "M4 4v16")
    val Playlist = line("playlist", "M16 5H3", "M11 12H3", "M11 19H3", "M21 16V5", "M18.5 18.5a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5z")
    val Settings = line("settings", "M12.2 2h-.4a2 2 0 0 0-2 2v.2a2 2 0 0 1-1 1.7l-.4.3a2 2 0 0 1-2 0l-.2-.1a2 2 0 0 0-2.7.7l-.2.4a2 2 0 0 0 .7 2.7l.2.1a2 2 0 0 1 1 1.7v.5a2 2 0 0 1-1 1.7l-.2.1a2 2 0 0 0-.7 2.7l.2.4a2 2 0 0 0 2.7.7l.2-.1a2 2 0 0 1 2 0l.4.3a2 2 0 0 1 1 1.7v.2a2 2 0 0 0 2 2h.4a2 2 0 0 0 2-2v-.2a2 2 0 0 1 1-1.7l.4-.3a2 2 0 0 1 2 0l.2.1a2 2 0 0 0 2.7-.7l.2-.4a2 2 0 0 0-.7-2.7l-.2-.1a2 2 0 0 1-1-1.7v-.5a2 2 0 0 1 1-1.7l.2-.1a2 2 0 0 0 .7-2.7l-.2-.4a2 2 0 0 0-2.7-.7l-.2.1a2 2 0 0 1-2 0l-.4-.3a2 2 0 0 1-1-1.7V4a2 2 0 0 0-2-2z", "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z")
    val ChevronDown = line("chevdown", "M6 9l6 6 6-6", width = 2.2f)
    val ChevronRight = line("chevright", "M9 18l6-6-6-6")
    val Back = line("back", "M15 18l-6-6 6-6", width = 2.2f)
    val Drag = line("drag", "M9 6h.01", "M9 12h.01", "M9 18h.01", "M15 6h.01", "M15 12h.01", "M15 18h.01", width = 2.8f)
    val Sort = line("sort", "M3 7h12", "M3 12h9", "M3 17h6", "M18 6v13", "M15 16l3 3 3-3")
    val Edit = line("edit", "M12 20h9", "M16.4 3.6a2.1 2.1 0 1 1 3 3L7 19l-4 1 1-4z")
    val Check = line("check", "M20 6L9 17l-5-5", width = 2.2f)
    val Close = line("close", "M18 6L6 18", "M6 6l12 12")
    val Add = line("add", "M12 5v14", "M5 12h14")
    val Delete = line("delete", "M3 6h18", "M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6", "M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2", "M10 11v6", "M14 11v6")
    val PlayNext = line("playnext", "M3 6h13", "M3 12h9", "M3 18h9", "M16 12l5 3-5 3z")
    val AddQueue = line("addqueue", "M3 6h13", "M3 12h13", "M3 18h7", "M18 15v6", "M15 18h6")
    val AddPlaylist = line("addpl", "M11 12H3", "M16 6H3", "M16 18H3", "M18 9v6", "M21 12h-6")
    val Album = line("album", "M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20z", "M12 14.5a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5z")
    val Artist = line("artist", "M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2", "M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z")
    val Radio = line("radio", "M4.9 19.1C1 15.2 1 8.8 4.9 4.9", "M7.8 16.2c-2.3-2.3-2.3-6.1 0-8.5", "M16.2 7.8c2.3 2.3 2.3 6.1 0 8.5", "M19.1 4.9C23 8.8 23 15.1 19.1 19", "M12 14a2 2 0 1 0 0-4 2 2 0 0 0 0 4z")
    val Info = line("info", "M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20z", "M12 16v-4", "M12 8h.01")
    val Refresh = line("refresh", "M3 12a9 9 0 0 1 9-9 9.8 9.8 0 0 1 6.7 2.7L21 8", "M21 3v5h-5", "M21 12a9 9 0 0 1-9 9 9.8 9.8 0 0 1-6.7-2.7L3 16", "M8 16H3v5")
    val Timer = line("timer", "M10 2h4", "M12 14l3-3", "M12 22a8 8 0 1 0 0-16 8 8 0 0 0 0 16z")
    val Download = line("download", "M12 15V3", "M7 10l5 5 5-5", "M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4")
    val Downloaded = line("downloaded", "M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20z", "M8 12l3 3 5-6")
    val Speed = line("speed", "M12 14l4-4", "M3.3 19a10 10 0 1 1 17.4 0")
    val Equalizer = line("eq", "M4 21v-7", "M4 10V3", "M12 21v-9", "M12 8V3", "M20 21v-5", "M20 12V3", "M2 14h4", "M10 8h4", "M18 16h4")
    val Smart = line("smart", "M9.9 2.7l1.5 3.5 3.5 1.5-3.5 1.5-1.5 3.5-1.5-3.5L4.9 7.7l3.5-1.5z", "M18 13l.9 2.1L21 16l-2.1.9L18 19l-.9-2.1L15 16l2.1-.9z", "M5 17h6", "M5 21h10")
    val Pin = line("pin", "M12 17v5", "M9 10.8a2 2 0 0 1-1.1 1.8l-1.8.9A2 2 0 0 0 5 15.2V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.8a2 2 0 0 0-1.1-1.8l-1.8-.9A2 2 0 0 1 15 10.8V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z")
    val Cloud = line("cloud", "M17.5 19H9a7 7 0 1 1 6.7-9h1.8a4.5 4.5 0 1 1 0 9z")
}
