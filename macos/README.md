# 留声 Spindle for macOS

面向 Emby 音乐库的原生 macOS SwiftUI 客户端，完整移植 Android 版 Spindle 的核心同步、歌单对账与智能歌单能力。

## 核心能力

- **全库本地索引 + 增量 / WebSocket 实时同步**：首次全量同步，之后增量同步并监听 Emby WebSocket 推送。
- **Emby 歌单与 `.m3u8` 原文件安全写回**：支持列表内直接拖拽排序、按 12 种元数据一键永久重排写回；内置三方合并、LIS 最少移动步数、整单两轮重建及写入后状态稳定校验（防止 `.m3u8` 二次载入覆盖丢数据）。
- **本地规则型智能歌单**：13 种元数据维度（含文件路径与音频格式）× 10 种运算符 × AND/OR 组合，实时计算，支持一键保存为 Emby 歌单。
- **原生 macOS 播放体验**：基于 `libmpv` 全格式解码与原生无缝播放（Gapless）、单流边听边存 LRU 缓存、持久化离线下载队列（真实进度 / 续传 / 取消 / 重试）、10 段全局均衡器与 ReplayGain、真随机打乱与精确还原队列、时间轴滚动歌词与菜单栏实时歌词、封面取色动态背景、系统媒体中心与键盘媒体键支持。

## 运行与打包

```bash
# 运行单元测试
swift test --package-path macos

# 打包原生 macOS 应用 (输出到 macos/dist/Spindle.app)
bash macos/scripts/build-app.sh
```

## CI 自动发布

推送 `v*` 标签或手动触发 [`.github/workflows/release-macos.yml`](../.github/workflows/release-macos.yml) 时，会在 ARM64 Linux Runner（`ubuntu-24.04-arm`）上通过 [`owngoal-dev/xcodebuild-linux-action-arm64`](https://github.com/owngoal-dev/xcodebuild-linux-action-arm64) 完成单元测试、Release 编译、签名与打包，产出 `Spindle-<version>-macos-arm64.dmg`、`Spindle-<version>-macos-arm64.zip` 及其 `.sha256` 校验文件。
