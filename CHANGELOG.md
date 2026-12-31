## 留声 Spindle 0.3.14 (Windows)

修复 Windows 系统在运行期间从暗色模式切换为亮色模式（或应用内切换浅/深色外观）时，标题栏操作图标及多处页面控件颜色滞留旧主题的问题（仅 Windows 端更新）。

- **Windows 端（WinUI 3）**：
  - 修复标题栏右侧 4 个图标（桌面歌词、均衡器、歌词面板、播放队列）在系统从暗色切回亮色模式后仍残留白色的问题：订阅 `ActualThemeChanged`，未激活态通过 `ClearValue` 恢复继承按钮主题色，激活态按当前有效主题实时解析强调色。
  - 在 `MainWindow` 与 `App.ResolveThemeBrush` 中引入基于实时 `{ThemeResource}` 视觉树探针的系统画刷解析机制，解决 WinUI 3 直接读取 `Application.Current.Resources[...]` 在运行时始终锁死于启动主题的限制，同时保留 `App.xaml` 中的暗色 ACM 表面覆写与高对比度适配，并补全自定义主题下原生标题栏按钮的悬停/按下/失焦配色。
  - 全量排查并修复底栏播放控制条、曲目列表行（`TrackRowView` / `SongsCollectionPage`）、侧边栏图钉与新建歌单入口、歌词与播放队列面板（含沉浸式深色「正在播放」页强调色）、均衡器预设与标签、专辑页下载图标与多碟标题、搜索结果歌单卡片、首页固定歌单悬停恢复、智能歌单规则编辑器及各确认弹窗的主题实时切换。
  - **MSIX 安装版（推荐，带自签名证书与 DigiCert 时间戳）**：首次安装请下载 `Spindle-0.3.14-win-x64.msix`、`Spindle.cer` 和 `install-msix.ps1` 到同一目录，右键 `install-msix.ps1` 选择「使用 PowerShell 运行」（证书指纹 `85B26B39183AC848FC7B54BA89E0BE896D3702D5`）；已信任证书的机器直接双击 `.msix` 即可无损覆盖升级。
  - **免安装便携版**：下载 `Spindle-0.3.14-win-x64-portable.zip` 解压运行 `Spindle.exe`。

系统要求：Windows 10 (2004 / 19041) / Windows 11 x64。
