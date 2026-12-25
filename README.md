# 留声 Spindle

一个连接 Emby 的音乐播放器：Android 端采用 HyperOS 风格，macOS 端（见 [macos/](macos/)）使用原生 SwiftUI（macOS 26+）实现，Windows 端（见 [windows/](windows/)）使用原生 WinUI 3（Windows 10/11）实现。

## 功能

- **音乐库**：首次登录同步完整索引，之后增量同步；前台时通过 Emby WebSocket 实时同步，后台定时同步。浏览歌曲、专辑、艺术家、流派，按任意元数据排序，全文搜索。
- **歌单**：新建、重命名、删除；加歌、删歌、拖动排序，或按标题 / 艺术家 / 专辑 / 年份 / 添加时间 / 播放次数等一键排序。修改会自动写回 Emby，文件型（m3u / m3u8）歌单直接写回原文件。
- **智能歌单**：按条件组合筛选，随音乐库实时更新，可保存为 Emby 歌单。
- **固定的歌单**：把常听的歌单固定到首页，卡片上一键随机播放。
- **播放**：原始音质串流，Wi-Fi 与移动网络分别设置转码码率；边听边存缓存；离线下载；ReplayGain；倍速；10 段全局均衡器（含全局增益）；定时停止；向 Emby 上报播放记录。
- **播放队列**：拖动排序、左滑移除、下一首播放；随机播放会真正打乱队列（当前曲目保持不动），关闭后恢复原顺序；退出后能恢复队列和进度。
- **正在播放**：封面取色模糊背景、带时间轴的滚动歌词、队列面板；底部唱片按钮显示播放进度，点击从唱片处展开。
- **Android Auto**：可浏览歌单、专辑、最常播放、我喜欢、已下载。

## 安装

系统要求：Android 13 及以上。在 [Releases](../../releases) 下载最新 APK。

## 构建

环境：JDK 21、Android SDK Platform 37.2、Build Tools 37.0.0。

```bash
./gradlew :app:assembleDebug
```

正式签名有两种配置方式，都没有时自动退回 debug 签名：

- 环境变量：`RELEASE_STORE_FILE`、`RELEASE_STORE_PASSWORD`、`RELEASE_KEY_ALIAS`、`RELEASE_KEY_PASSWORD`；
- 根目录 `keystore.properties`：`storeFile`、`keyAlias`、`keychainService`、`keychainAccount`，密码从 macOS 钥匙串读取。

## 发布

推送 `v<versionName>` 标签即可触发 GitHub Actions：先跑单元测试，再构建签名 APK，核对签名证书指纹后发布 Release。签名材料保存在仓库的 Actions Secrets：`RELEASE_JKS_BASE64`、`RELEASE_STORE_PASSWORD`、`RELEASE_KEY_PASSWORD`、`RELEASE_KEY_ALIAS`。

## 许可

GPL-3.0。界面组件 `TeakUI` 来自 [bdFun](https://github.com/QxTeak/bdFun)（GPL-3.0），并依赖 [Miuix](https://github.com/miuix-kotlin-multiplatform/miuix)（Apache-2.0）；来源与改动见 `TeakUI/README.md`。

## Code Signing Policy (Windows)

Free code signing for Windows releases provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- **Maintainers & Reviewers**: Repository maintainers (`finall1008`) review source code changes and approve release signing requests.
- **Build Environment**: Signed Windows release binaries are built exclusively on GitHub-hosted Actions runners from public source commits in this repository (see [`.github/workflows/release-windows.yml`](.github/workflows/release-windows.yml)).
- **Privacy**: This application communicates only with the user-configured Emby server. It does not collect telemetry, analytics, or personal data.
