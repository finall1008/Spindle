import AppKit
import SpindleCore
import SwiftUI

final class SpindleAppDelegate: NSObject, NSApplicationDelegate {
    var onTerminate: (() -> Void)?

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.regular)
        NSApp.activate(ignoringOtherApps: true)
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        false
    }

    func applicationWillTerminate(_ notification: Notification) {
        onTerminate?()
    }
}

@main
struct SpindleMacApp: App {
    @NSApplicationDelegateAdaptor(SpindleAppDelegate.self) private var delegate
    @Environment(\.openWindow) private var openWindow
    @State private var app = AppModel()

    private var menuBarTitle: String {
        let raw: String
        if let lyric = app.player.activeLyricLine?.trimmingCharacters(in: .whitespacesAndNewlines),
           !lyric.isEmpty {
            raw = lyric
        } else if let name = app.player.currentTrack?.name, !name.isEmpty {
            raw = name
        } else {
            raw = "留声"
        }
        let limit = 28
        if raw.count > limit {
            return String(raw.prefix(limit)) + "…"
        }
        return raw
    }

    private func showMainWindow() {
        NSApp.activate(ignoringOtherApps: true)
        if let window = NSApp.windows.first(where: { $0.canBecomeMain && !$0.isSheet }) {
            if window.isMiniaturized {
                window.deminiaturize(nil)
            }
            window.makeKeyAndOrderFront(nil)
        } else {
            openWindow(id: "main")
        }
    }

    var body: some Scene {
        WindowGroup("留声 Spindle", id: "main") {
            Group {
                if app.isLoggedIn {
                    MainShellView()
                } else {
                    LoginView()
                }
            }
            .environment(app)
            .preferredColorScheme(app.preferredColorScheme)
            .frame(minWidth: 1020, minHeight: 640)
            .onAppear {
                delegate.onTerminate = {
                    Task { @MainActor in
                        app.player.persistState()
                    }
                }
            }
        }
        .windowStyle(.automatic)
        .windowToolbarStyle(.unified)
        .defaultSize(width: 1260, height: 800)
        .commands {
            CommandMenu("播放") {
                Button(app.player.isPlaying ? "暂停" : "播放") {
                    app.player.togglePlayPause()
                }
                .keyboardShortcut(.space, modifiers: [.command])
                .disabled(app.player.currentTrack == nil)

                Button("上一首") {
                    app.player.previousTrack()
                }
                .keyboardShortcut(.leftArrow, modifiers: [.command])
                .disabled(app.player.currentTrack == nil)

                Button("下一首") {
                    app.player.nextTrack()
                }
                .keyboardShortcut(.rightArrow, modifiers: [.command])
                .disabled(app.player.currentTrack == nil)

                Divider()

                Button(app.player.queue.shuffleEnabled ? "关闭随机播放" : "开启随机播放") {
                    app.player.toggleShuffle()
                }
                .keyboardShortcut("s", modifiers: [.command, .shift])

                Button("切换循环模式（\(app.player.queue.repeatMode.label)）") {
                    app.player.cycleRepeatMode()
                }
                .keyboardShortcut("r", modifiers: [.command, .shift])

                Divider()

                Button(app.nowPlayingExpanded ? "收起正在播放" : "展开正在播放") {
                    withAnimation(.spring(duration: 0.36, bounce: 0.1)) {
                        app.nowPlayingExpanded.toggle()
                    }
                }
                .keyboardShortcut("p", modifiers: [.command, .option])
                .disabled(app.player.currentTrack == nil)

                Divider()

                Button("均衡器…") {
                    app.showingEqualizerSheet = true
                }
                .keyboardShortcut("e", modifiers: [.command])
                .disabled(!app.isLoggedIn)
            }

            CommandMenu("音乐库") {
                Button("同步") {
                    Task { _ = await app.library.sync(full: false) }
                }
                .keyboardShortcut("r", modifiers: [.command])
                .disabled(!app.isLoggedIn)

                Button("完整重建索引") {
                    Task { _ = await app.library.sync(full: true) }
                }
                .disabled(!app.isLoggedIn)

                Divider()

                Button("新建歌单…") {
                    app.creatingPlaylistSheet = true
                }
                .keyboardShortcut("n", modifiers: [.command])
                .disabled(!app.isLoggedIn)

                Button("新建智能歌单…") {
                    app.creatingSmartPlaylist = true
                }
                .keyboardShortcut("n", modifiers: [.command, .option])
                .disabled(!app.isLoggedIn)

                Divider()

                Button("切换歌词面板") {
                    app.toggleInspector(.lyrics)
                }
                .keyboardShortcut("l", modifiers: [.command])
                .disabled(!app.isLoggedIn)

                Button("切换播放队列") {
                    app.toggleInspector(.queue)
                }
                .keyboardShortcut("u", modifiers: [.command, .shift])
                .disabled(!app.isLoggedIn)
            }
        }

        Settings {
            SettingsView()
                .environment(app)
                .preferredColorScheme(app.preferredColorScheme)
        }

        MenuBarExtra(
            isInserted: Binding(
                get: { app.settings.menuBarLyricsEnabled },
                set: { app.settings.menuBarLyricsEnabled = $0 }
            )
        ) {
            if let track = app.player.currentTrack {
                Text(track.name)
                if !track.artistText.isEmpty {
                    Text(track.artistText)
                }
            } else {
                Text("未在播放")
            }

            Divider()

            Button("上一首") {
                app.player.previousTrack()
            }
            .disabled(app.player.currentTrack == nil)

            Button(app.player.isPlaying ? "暂停" : "播放") {
                app.player.togglePlayPause()
            }
            .disabled(app.player.currentTrack == nil)

            Button("下一首") {
                app.player.nextTrack()
            }
            .disabled(app.player.currentTrack == nil)

            Divider()

            Button("显示主窗口") {
                showMainWindow()
            }

            Button("关闭菜单栏歌词") {
                app.settings.menuBarLyricsEnabled = false
            }
        } label: {
            HStack(spacing: 4) {
                Image(systemName: "music.note")
                Text(menuBarTitle)
            }
        }
    }
}
