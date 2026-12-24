import SpindleCore
import SwiftUI

// MARK: - Add To Playlist Sheet

struct AddToPlaylistSheet: View {
    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss
    let tracks: [Track]

    @State private var newName = ""
    @State private var busy = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("添加到歌单（\(tracks.count) 首）")
                .font(.title3.weight(.bold))

            HStack(spacing: 8) {
                TextField("或输入新歌单名称…", text: $newName)
                    .textFieldStyle(.roundedBorder)
                Button("新建并加入") {
                    let name = newName.trimmingCharacters(in: .whitespacesAndNewlines)
                    guard !name.isEmpty else { return }
                    busy = true
                    Task {
                        do {
                            _ = try await app.library.createPlaylist(name: name, trackIds: tracks.map(\.id))
                            dismiss()
                        } catch {
                            app.library.toast("创建失败：\(error.localizedDescription)")
                        }
                        busy = false
                    }
                }
                .buttonStyle(.glassProminent)
                .disabled(busy || newName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }

            Divider()

            ScrollView {
                VStack(spacing: 6) {
                    ForEach(app.library.snapshot.playlists) { pl in
                        let ids = app.library.playlistTrackIds(playlistId: pl.id)
                        let plTracks = app.library.tracks(for: ids)
                        let alreadyContains = tracks.count == 1 && ids.contains(tracks[0].id)
                        Button {
                            app.library.addToPlaylist(playlistId: pl.id, trackIds: tracks.map(\.id))
                            app.library.toast("已添加到「\(pl.name)」")
                            dismiss()
                        } label: {
                            HStack(spacing: 12) {
                                PlaylistMosaicArtwork(tracks: plTracks, size: 42, cornerRadius: 8)
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(pl.name)
                                        .font(.body.weight(.medium))
                                        .lineLimit(1)
                                    Text(alreadyContains ? "\(ids.count) 首 · 已包含这首歌" : "\(ids.count) 首")
                                        .font(.caption)
                                        .foregroundStyle(alreadyContains ? Color.accentColor : .secondary)
                                }
                                Spacer()
                                Image(systemName: "plus.circle")
                                    .foregroundStyle(.secondary)
                            }
                            .padding(.horizontal, 12)
                            .padding(.vertical, 8)
                        }
                        .buttonStyle(.plain)
                        .glassEffect(.regular.interactive(), in: .rect(cornerRadius: 12))
                    }
                }
            }
            .frame(minHeight: 180, maxHeight: 300)

            HStack {
                Spacer()
                Button("关闭") { dismiss() }
                    .buttonStyle(.glass)
                    .keyboardShortcut(.cancelAction)
            }
        }
        .padding(22)
        .frame(width: 430)
    }
}

// MARK: - Create / Rename Playlist Sheets

struct CreatePlaylistSheet: View {
    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var busy = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("新建歌单").font(.title3.weight(.bold))
            TextField("歌单名称", text: $name)
                .textFieldStyle(.roundedBorder)
                .onSubmit(create)
            HStack {
                Spacer()
                Button("取消") { dismiss() }
                    .buttonStyle(.glass)
                    .keyboardShortcut(.cancelAction)
                Button("创建", action: create)
                    .buttonStyle(.glassProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(busy || name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .padding(22)
        .frame(width: 360)
    }

    private func create() {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, !busy else { return }
        busy = true
        Task {
            do {
                let id = try await app.library.createPlaylist(name: trimmed, trackIds: [])
                app.selection = .playlist(id)
                dismiss()
            } catch {
                app.library.toast("创建失败：\(error.localizedDescription)")
            }
            busy = false
        }
    }
}

struct RenamePlaylistSheet: View {
    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss
    let playlist: Playlist
    @State private var name = ""
    @State private var busy = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("重命名歌单").font(.title3.weight(.bold))
            TextField("新名称", text: $name)
                .textFieldStyle(.roundedBorder)
                .onSubmit(save)
            HStack {
                Spacer()
                Button("取消") { dismiss() }
                    .buttonStyle(.glass)
                    .keyboardShortcut(.cancelAction)
                Button("保存", action: save)
                    .buttonStyle(.glassProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(busy || name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .padding(22)
        .frame(width: 360)
        .onAppear { name = playlist.name }
    }

    private func save() {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, !busy else { return }
        busy = true
        Task {
            do {
                try await app.library.renamePlaylist(playlistId: playlist.id, name: trimmed)
                dismiss()
            } catch {
                app.library.toast("重命名失败：\(error.localizedDescription)")
            }
            busy = false
        }
    }
}

// MARK: - Metadata Editor Sheet

struct MetadataEditorSheet: View {
    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss
    let track: Track

    @State private var title = ""
    @State private var artistsText = ""
    @State private var album = ""
    @State private var albumArtist = ""
    @State private var genresText = ""
    @State private var yearText = ""
    @State private var trackNoText = ""
    @State private var discNoText = ""
    @State private var busy = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("编辑信息")
                .font(.title3.weight(.bold))

            Form {
                TextField("标题", text: $title)
                TextField("艺术家（多个用 / 分隔）", text: $artistsText)
                TextField("专辑", text: $album)
                TextField("专辑艺术家", text: $albumArtist)
                TextField("流派（多个用 / 分隔）", text: $genresText)
                HStack {
                    TextField("年份", text: $yearText)
                    TextField("曲号", text: $trackNoText)
                    TextField("碟号", text: $discNoText)
                }
            }
            .formStyle(.grouped)

            HStack {
                Text(track.path)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.middle)
                Spacer()
                Button("取消") { dismiss() }
                    .buttonStyle(.glass)
                    .keyboardShortcut(.cancelAction)
                Button(busy ? "保存中…" : "保存", action: save)
                    .buttonStyle(.glassProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(busy || title.trimmingCharacters(in: .whitespaces).isEmpty)
            }
        }
        .padding(22)
        .frame(width: 500)
        .onAppear {
            title = track.name
            artistsText = track.artists.joined(separator: " / ")
            album = track.album
            albumArtist = track.albumArtist
            genresText = track.genres.joined(separator: " / ")
            yearText = track.year.map(String.init) ?? ""
            trackNoText = track.trackNumber.map(String.init) ?? ""
            discNoText = track.discNumber.map(String.init) ?? ""
        }
    }

    private func splitList(_ s: String) -> [String] {
        s.split(whereSeparator: { $0 == "/" || $0 == "、" || $0 == ";" })
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
    }

    private func save() {
        busy = true
        let edit = MetadataEdit(
            title: title.trimmingCharacters(in: .whitespaces),
            artists: splitList(artistsText),
            album: album.trimmingCharacters(in: .whitespaces),
            albumArtist: albumArtist.trimmingCharacters(in: .whitespaces),
            genres: splitList(genresText),
            year: Int(yearText.trimmingCharacters(in: .whitespaces)),
            trackNumber: Int(trackNoText.trimmingCharacters(in: .whitespaces)),
            discNumber: Int(discNoText.trimmingCharacters(in: .whitespaces))
        )
        Task {
            do {
                try await app.library.editMetadata(trackId: track.id, edit: edit)
                dismiss()
            } catch {
                app.library.toast("保存失败：\(error.localizedDescription)")
            }
            busy = false
        }
    }
}

// MARK: - Modern Tab-based macOS Settings Scene (⌘,)

struct SettingsView: View {
    @Environment(AppModel.self) private var app
    @State private var confirmLogout = false

    var body: some View {
        @Bindable var settings = app.settings

        TabView {
            Tab("账户与同步", systemImage: "person.crop.circle") {
                Form {
                    if let session = app.settings.session {
                        Section("当前 Emby 服务器") {
                            LabeledContent("服务器", value: session.serverName.isEmpty ? session.baseUrl : session.serverName)
                            LabeledContent("地址", value: session.baseUrl)
                            LabeledContent("用户", value: session.userName)
                            HStack {
                                Button("增量同步") {
                                    Task { _ = await app.library.sync(full: false) }
                                }
                                Button("完整重建索引") {
                                    Task { _ = await app.library.sync(full: true) }
                                }
                                Spacer()
                                Button("退出登录", role: .destructive) {
                                    confirmLogout = true
                                }
                            }
                        }
                    } else {
                        Text("尚未登录 Emby 服务器")
                            .foregroundStyle(.secondary)
                    }

                    Section("自动同步") {
                        Picker("同步间隔", selection: $settings.syncInterval) {
                            ForEach(SyncInterval.allCases) { i in
                                Text(i.label).tag(i)
                            }
                        }
                        .onChange(of: app.settings.syncInterval) { _, _ in
                            app.syncScheduler.schedulePeriodic()
                        }
                    }
                }
                .formStyle(.grouped)
            }

            Tab("播放与外观", systemImage: "slider.horizontal.3") {
                Form {
                    Section("音频与播放") {
                        Picker("串流音质", selection: $settings.streamQuality) {
                            ForEach(StreamQuality.allCases) { q in
                                Text(q.label).tag(q)
                            }
                        }
                        Picker("ReplayGain", selection: $settings.replayGainMode) {
                            ForEach(ReplayGainMode.allCases) { mode in
                                Text(mode.label).tag(mode)
                            }
                        }
                        .onChange(of: app.settings.replayGainMode) { _, _ in
                            app.player.applyReplayGain()
                        }
                        if app.settings.replayGainMode != .off {
                            Picker("无标签时的增益", selection: $settings.replayGainFallbackDb) {
                                ForEach([-12, -9, -6, -3, 0], id: \.self) { db in
                                    Text("\(db) dB").tag(db)
                                }
                            }
                            .onChange(of: app.settings.replayGainFallbackDb) { _, _ in
                                app.player.applyReplayGain()
                            }
                        }
                        Toggle("向 Emby 上报播放记录与进度", isOn: $settings.reportPlayback)
                    }
                    Section("外观") {
                        Picker("界面主题", selection: $settings.appearanceMode) {
                            ForEach(AppearanceMode.allCases) { m in
                                Text(m.label).tag(m)
                            }
                        }
                        Toggle("动态背景", isOn: $settings.blurEnabled)
                        Toggle("菜单栏显示实时歌词", isOn: $settings.menuBarLyricsEnabled)
                    }
                }
                .formStyle(.grouped)
            }

            Tab("均衡器", systemImage: "slider.vertical.3") {
                EqualizerView()
            }

            Tab("存储与缓存", systemImage: "internaldrive") {
                let dlStats = downloadQueueStats
                Form {
                    Section("边听边存缓存") {
                        Picker("缓存上限", selection: $settings.cacheSizeMb) {
                            Text("关闭").tag(0)
                            Text("512 MB").tag(512)
                            Text("1 GB").tag(1024)
                            Text("2 GB").tag(2048)
                            Text("5 GB").tag(5120)
                            Text("10 GB").tag(10240)
                        }
                        .onChange(of: app.settings.cacheSizeMb) { _, _ in
                            app.cache.trimStreamCacheNow()
                        }
                        LabeledContent("当前流缓存占用", value: Formatters.bytes(app.cache.streamCacheBytes))
                        HStack {
                            Button("清理音频流缓存") {
                                app.cache.clearStreamCache()
                                app.library.toast("已清理音频流缓存")
                            }
                            Button("清理封面缓存") {
                                app.artwork.clearCache()
                                app.library.toast("已清理封面缓存")
                            }
                        }
                    }
                    Section("离线下载") {
                        LabeledContent("已下载歌曲", value: "\(app.cache.downloadedIds.count) 首（\(Formatters.bytes(app.cache.downloadBytes))）")
                        LabeledContent(
                            "下载队列",
                            value: "进行中 \(dlStats.running) · 排队中 \(dlStats.queued) · 失败 \(dlStats.failed)"
                        )
                        Button("清空全部离线下载", role: .destructive) {
                            app.cache.clearAllDownloads()
                            app.library.toast("已清空全部离线下载")
                        }
                        .disabled(app.cache.downloadedIds.isEmpty && app.cache.downloadStates.isEmpty)
                    }
                }
                .formStyle(.grouped)
            }
        }
        .frame(width: 580, height: 520)
        .alert("确认退出登录？", isPresented: $confirmLogout) {
            Button("取消", role: .cancel) {}
            Button("退出登录", role: .destructive) {
                app.logout()
            }
        } message: {
            Text("退出后将清除本地音乐库索引、播放队列与离线下载。")
        }
    }

    private var downloadQueueStats: (running: Int, queued: Int, failed: Int) {
        var running = 0
        var queued = 0
        var failed = 0
        for status in app.cache.downloadStates.values {
            switch status {
            case .running: running += 1
            case .queued: queued += 1
            case .failed: failed += 1
            case .done: break
            }
        }
        return (running, queued, failed)
    }
}
