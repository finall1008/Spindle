## 留声 Spindle 0.3.13

修复 Windows 11 开启自动管理应用颜色（ACM）时暗色模式窗口发灰泛白的问题，并同步三端版本号至 0.3.13。

- **Windows 端（WinUI 3）**：
  - 修复在 Windows 11 开启 ACM（自动管理应用颜色）的宽色域屏幕上，暗色模式主内容区（`NavigationViewContentBackground` / `LayerFillColorDefaultBrush`）、卡片（`CardBackgroundFillColorDefaultBrush` / `SettingsCard` / `SettingsExpander`）与悬浮 Acrylic 播放条因 8-bit sRGB 半透明灰白底被传递函数抬亮而出现发灰发雾的问题（此前按 `Win+Shift+S` 截图回读时发灰消失）。
  - 暗色主题下将大面积背景层与卡片覆写为低 RGB 深黑半透明并配合 1px 细边框撑开层次，压低 Acrylic 深色底色与亮度混合权重，让原生 `MicaAlt` 材质色彩渐变自然透出；同步保留浅色模式与高对比度模式原版系统画刷。
  - 将沉浸式「正在播放」页的队列面板与玻璃按钮从高白低透明遮罩改为低 RGB 深色烟熏玻璃，消除 Win2D 动态流光背景上的泛白雾感；修复应用内手动切换浅/深色主题时首页固定歌单悬停与智能歌单规则卡的画刷解析。
  - **MSIX 安装版（推荐，带自签名证书与 DigiCert 时间戳）**：首次安装请下载 `Spindle-0.3.13-win-x64.msix`、`Spindle.cer` 和 `install-msix.ps1` 到同一目录，右键 `install-msix.ps1` 选择「使用 PowerShell 运行」（证书指纹 `85B26B39183AC848FC7B54BA89E0BE896D3702D5`）；已信任证书的机器直接双击 `.msix` 即可无损覆盖升级。
  - **免安装便携版**：下载 `Spindle-0.3.13-win-x64-portable.zip` 解压运行 `Spindle.exe`。
- **macOS / Android 端**：与 0.3.12 功能保持一致，同步版本号至 0.3.13。

系统要求：Android 13 及以上；macOS 26 及以上（Apple Silicon）；Windows 10 (2004 / 19041) / Windows 11 x64。
