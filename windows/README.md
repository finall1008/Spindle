# 留声 Spindle for Windows

面向 Emby 音乐库的原生 **Windows 11 WinUI 3 (Fluent Design 2)** 客户端，功能与体验全面对标 [finall1008/Spindle](https://github.com/finall1008/Spindle) macOS 版。

## 核心能力

- **全库本地索引 + 增量 / WebSocket 实时同步**：首次全量分页同步，后续按双游标增量同步并监听 Emby WebSocket 推送与定时周期同步；本地数据原子持久化到 `%LOCALAPPDATA%\Spindle\`。
- **Emby 歌单与 `.m3u8` 原文件安全写回**：支持列表内拖拽重排、按 12 种元数据一键永久排序写回、批量多选移除；完整移植三方合并、LIS 最少移动步数、两轮整单安全重建及 400ms 稳态校验。
- **本地规则型智能歌单**：13 种元数据维度 × 10 种运算符 × AND/OR 组合 × 12 种排序键 × 数量上限，实时预览并支持一键保存为 Emby 歌单。
- **原生 `libmpv` WASAPI 播放引擎**：全格式无损解码与原生 Gapless 无缝切换、单流边听边存本地 HTTP Range 代理 + LRU 裁剪、2 并发持久化离线下载队列（进度 / 续传 / 取消 / 重试）、Win2D 10 段图形均衡器（含前级增益与 9 种预设）与 ReplayGain、真随机打乱与精确还原队列。
- **Windows 11 Fluent Design 2 体验**：`MicaAlt` 窗口材质与统一自定义标题栏、底部悬浮 Acrylic 播放条、右侧可折叠歌词/拖拽队列面板、Win2D 四象限封面取色动态流光正在播放页、**Windows SMTC 系统媒体控制**、**系统托盘图标**与**可点击穿透的悬浮桌面歌词条**，支持 **MSIX 打包**与便携免安装分发。

## 环境要求

- Windows 10 2004 (19041) / Windows 11 x64
- .NET 10 SDK (`global.json` 锁定 `10.0.203`)
- Windows 11 SDK (`10.0.26100.0`)

## 构建、测试与打包

```powershell
# 1. 拉取预编译 x64 libmpv-2.dll（下载到 native/win-x64/，不提交到 Git）
powershell -ExecutionPolicy Bypass -File scripts/fetch-libmpv.ps1

# 2. 运行核心库单元测试
dotnet test tests/Spindle.Core.Tests/Spindle.Core.Tests.csproj

# 3. 构建 WinUI 3 应用（Debug x64）
dotnet build src/Spindle.App/Spindle.App.csproj -p:Platform=x64

# 4. 构建未签名 MSIX 安装包（输出到 dist/msix/ 与 dist/release/）
powershell -ExecutionPolicy Bypass -File scripts/build-msix.ps1 -Version 1.0.0

# 5. 或构建免安装便携版（附加 -ZipPortable 同步打成 .zip）
powershell -ExecutionPolicy Bypass -File scripts/build-msix.ps1 -Version 1.0.0 -Unpackaged -ZipPortable
```

## GitHub Release 自动构建与 SignPath 签名

本项目已内置 [`.github/workflows/release-windows.yml`](../.github/workflows/release-windows.yml)，推送 `v*` 标签（如 `v1.0.0`）或手动触发 `workflow_dispatch` 时，会在 GitHub 托管的 `windows-latest` Runner 上自动完成：拉取 `libmpv-2.dll` → 运行 `Spindle.Core.Tests` → 打包未签名 MSIX 与绿色便携版 `.zip` → 提交 **SignPath Foundation** 签名 → 校验签名并附带 `.sha256` 发布至 GitHub Release。

在 GitHub 仓库的 **Settings → Secrets and variables → Actions** 中配置以下项即可启用 MSIX 正式签名（未配置前工作流会自动跳过签名，仅发布便携版 `.zip`）：

| 类型 | 名称 | 说明 |
|---|---|---|
| Secret | `SIGNPATH_API_TOKEN` | SignPath CI User 的 API Token |
| Variable | `SIGNPATH_ORG_ID` | SignPath Organization ID |
| Variable | `SIGNPATH_PROJECT_SLUG` | SignPath Project Slug（例如 `spindle-windows`） |
| Variable | `SIGNPATH_SIGNING_POLICY_SLUG` | SignPath Signing Policy Slug（默认 `release-signing`） |
| Variable | `SIGNPATH_PUBLISHER` | SignPath 证书的完整 `Subject` DN（必须与证书逐字一致，构建时自动写入 `Package.appxmanifest`） |

> 在 SignPath 后台配置 Artifact Configuration 时，由于 `actions/upload-artifact@v4` 上传的产物外层为 `.zip`，请选择处理单个 `.msix` 文件（`zip-file` 解包后对 `*.msix` 执行 `msix-signing`）。

## Code Signing Policy

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- **Maintainers & Reviewers**: Repository maintainers (`finall1008`) review source code changes and approve release signing requests.
- **Build Environment**: Signed release binaries are built exclusively on GitHub-hosted Actions runners from public source commits in this repository.
- **Privacy**: This application communicates only with the user-configured Emby server (and optionally fetches prebuilt `libmpv` only during CI/local build time). It does not collect telemetry, analytics, or personal data.

## License

This project is licensed under the [GNU General Public License v3.0](../LICENSE).

## 快捷键

| 快捷键 | 功能 |
|---|---|
| `Ctrl+Space` | 播放 / 暂停 |
| `Ctrl+←` / `Ctrl+→` | 上一首 / 下一首 |
| `Ctrl+Shift+S` | 切换随机播放 |
| `Ctrl+Shift+R` | 切换循环模式 |
| `Ctrl+Alt+P` / `Esc` | 展开 / 收起沉浸式正在播放 |
| `Ctrl+E` | 打开 10 段均衡器 |
| `Ctrl+R` | 立即与 Emby 增量同步 |
| `Ctrl+L` / `Ctrl+Shift+U` | 切换歌词 / 播放队列面板 |
| `Ctrl+N` / `Ctrl+Alt+N` | 新建歌单 / 新建智能歌单 |
| `Ctrl+F` | 聚焦全局搜索 |
