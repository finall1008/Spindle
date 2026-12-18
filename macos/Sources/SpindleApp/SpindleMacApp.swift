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
    @State private var app = AppModel()

    var body: some Scene {
        WindowGroup("留声 Spindle") {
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
    }
}
