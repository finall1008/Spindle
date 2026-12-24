import SpindleCore
import SwiftUI

struct SmartPlaylistDetailView: View {
    @Environment(AppModel.self) private var app
    let smartPlaylistId: String

    @State private var confirmDelete = false
    @State private var savingToEmby = false

    private var smartPlaylist: SmartPlaylist? {
        app.smartPlaylists.items.first { $0.id == smartPlaylistId }
    }

    var body: some View {
        if let sp = smartPlaylist {
            let tracks = sp.evaluate(tracks: app.library.snapshot.tracks.values)
            let pinKey = "smart:\(sp.id)"
            VStack(spacing: 0) {
                HStack(alignment: .bottom, spacing: 22) {
                    PlaylistMosaicArtwork(tracks: tracks, size: 154, cornerRadius: 16)

                    VStack(alignment: .leading, spacing: 6) {
                        Text(sp.name)
                            .font(.system(size: 28, weight: .bold))

                        Text("\(tracks.count) 首 · \(Formatters.totalDuration(tracks.reduce(0) { $0 + $1.durationMs }))")
                            .font(.subheadline)
                            .foregroundStyle(.secondary)

                        GlassEffectContainer(spacing: 8) {
                            HStack(spacing: 8) {
                                Button {
                                    app.player.play(tracks: tracks, startIndex: 0)
                                } label: {
                                    Label("播放", systemImage: "play.fill")
                                }
                                .buttonStyle(.glassProminent)
                                .fixedSize()
                                .disabled(tracks.isEmpty)

                                Button {
                                    app.player.playShuffled(tracks: tracks)
                                } label: {
                                    Label("随机", systemImage: "shuffle")
                                }
                                .buttonStyle(.glass)
                                .fixedSize()
                                .disabled(tracks.isEmpty)

                                Button {
                                    app.editingSmartPlaylist = sp
                                } label: {
                                    Label("规则", systemImage: "slider.horizontal.3")
                                }
                                .buttonStyle(.glass)
                                .fixedSize()

                                Button {
                                    app.cache.download(tracks: tracks)
                                    app.library.toast("已开始离线下载「\(sp.name)」（\(tracks.count) 首）")
                                } label: {
                                    Image(systemName: "arrow.down.circle")
                                }
                                .buttonStyle(.glass)
                                .fixedSize()
                                .help("离线下载全部")
                                .disabled(tracks.isEmpty)

                                Button {
                                    savingToEmby = true
                                    Task {
                                        do {
                                            let newId = try await app.library.createPlaylist(name: sp.name, trackIds: tracks.map(\.id))
                                            app.selection = .playlist(newId)
                                        } catch {
                                            app.library.toast("保存失败：\(error.localizedDescription)")
                                        }
                                        savingToEmby = false
                                    }
                                } label: {
                                    Image(systemName: "square.and.arrow.down")
                                }
                                .buttonStyle(.glass)
                                .fixedSize()
                                .help("存为歌单")
                                .disabled(savingToEmby || tracks.isEmpty)

                                let pinned = app.settings.isPinned(pinKey)
                                Button {
                                    app.settings.togglePinned(pinKey)
                                } label: {
                                    Image(systemName: pinned ? "pin.fill" : "pin")
                                }
                                .buttonStyle(.glass)
                                .fixedSize()
                                .help(pinned ? "取消固定" : "固定到首页")

                                Button(role: .destructive) {
                                    confirmDelete = true
                                } label: {
                                    Image(systemName: "trash")
                                }
                                .buttonStyle(.glass)
                                .fixedSize()
                                .help("删除")
                            }
                        }
                        .padding(.top, 4)
                    }
                    Spacer()
                }
                .padding(.horizontal, 24)
                .padding(.vertical, 22)
                .background(
                    LinearGradient(
                        colors: [Color.purple.opacity(0.14), Color.accentColor.opacity(0.08), .clear],
                        startPoint: .topLeading,
                        endPoint: .bottomTrailing
                    )
                    .backgroundExtensionEffect()
                )

                if tracks.isEmpty {
                    ContentUnavailableView("暂无符合条件的曲目", systemImage: "wand.and.stars", description: Text("点击「编辑规则」调整筛选条件"))
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    ScrollView {
                        LazyVStack(spacing: 2) {
                            ForEach(Array(tracks.enumerated()), id: \.element.id) { idx, track in
                                TrackRowView(track: track, indexLabel: "\(idx + 1)") {
                                    app.player.play(tracks: tracks, startIndex: idx)
                                }
                            }
                        }
                        .padding(.horizontal, 16)
                        .padding(.vertical, 10)
                    }
                }
            }
            .navigationTitle(sp.name)
            .alert("删除智能歌单「\(sp.name)」？", isPresented: $confirmDelete) {
                Button("取消", role: .cancel) {}
                Button("删除", role: .destructive) {
                    if app.settings.isPinned(pinKey) {
                        app.settings.togglePinned(pinKey)
                    }
                    app.smartPlaylists.delete(id: sp.id)
                    app.selection = .home
                }
            }
        } else {
            ContentUnavailableView("智能歌单不存在", systemImage: "wand.and.stars")
        }
    }
}

struct SmartPlaylistEditorSheet: View {
    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss

    let existing: SmartPlaylist?

    @State private var name: String = ""
    @State private var rules: [SmartRule] = [SmartRule(field: .codec, op: .equals, value: "flac")]
    @State private var matchAll: Bool = true
    @State private var sort: TrackSortKey = .artist
    @State private var descending: Bool = false
    @State private var limitText: String = ""

    private var draft: SmartPlaylist {
        SmartPlaylist(
            id: existing?.id ?? UUID().uuidString,
            name: name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? "未命名智能歌单" : name.trimmingCharacters(in: .whitespacesAndNewlines),
            rules: rules,
            matchAll: matchAll,
            sort: sort,
            descending: descending,
            limit: Int(limitText.trimmingCharacters(in: .whitespaces)).flatMap { $0 > 0 ? $0 : nil }
        )
    }

    var body: some View {
        let previewCount = draft.evaluate(tracks: app.library.snapshot.tracks.values).count

        VStack(alignment: .leading, spacing: 16) {
            HStack {
                Text(existing == nil ? "新建智能歌单" : "编辑智能歌单")
                    .font(.title3.weight(.bold))
                Spacer()
                Text("\(previewCount) 首")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }

            HStack(spacing: 12) {
                Text("名称").frame(width: 48, alignment: .trailing).foregroundStyle(.secondary)
                TextField("例如：高码率常听 OST", text: $name)
                    .textFieldStyle(.roundedBorder)
            }

            HStack(spacing: 12) {
                Text("匹配").frame(width: 48, alignment: .trailing).foregroundStyle(.secondary)
                Picker("", selection: $matchAll) {
                    Text("满足以下全部条件（AND）").tag(true)
                    Text("满足以下任一条件（OR）").tag(false)
                }
                .labelsHidden()
                .pickerStyle(.segmented)
                .frame(width: 340)
            }

            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text("筛选规则").font(.subheadline.weight(.semibold))
                    Spacer()
                    Button {
                        rules.append(SmartRule(field: .artist, op: .contains, value: ""))
                    } label: {
                        Label("添加规则", systemImage: "plus")
                    }
                    .buttonStyle(.glass)
                    .controlSize(.small)
                }

                ScrollView {
                    VStack(spacing: 8) {
                        ForEach($rules) { $rule in
                            HStack(spacing: 8) {
                                Picker("", selection: Binding(
                                    get: { rule.field },
                                    set: { newField in
                                        rule.field = newField
                                        let validOps = SmartOp.forKind(newField.kind)
                                        if !validOps.contains(rule.op), let first = validOps.first {
                                            rule.op = first
                                        }
                                    }
                                )) {
                                    ForEach(SmartField.allCases) { f in
                                        Text(f.label).tag(f)
                                    }
                                }
                                .labelsHidden()
                                .frame(width: 128)

                                Picker("", selection: $rule.op) {
                                    ForEach(SmartOp.forKind(rule.field.kind)) { op in
                                        Text(op.label).tag(op)
                                    }
                                }
                                .labelsHidden()
                                .frame(width: 124)

                                if rule.field.kind != .bool {
                                    TextField(placeholder(for: rule.field.kind), text: $rule.value)
                                        .textFieldStyle(.roundedBorder)
                                } else {
                                    Spacer()
                                }

                                Button(role: .destructive) {
                                    rules.removeAll { $0.id == rule.id }
                                } label: {
                                    Image(systemName: "minus.circle.fill")
                                        .foregroundStyle(.secondary)
                                }
                                .buttonStyle(.plain)
                            }
                            .padding(8)
                            .background(.quaternary.opacity(0.35), in: RoundedRectangle(cornerRadius: 10))
                        }
                    }
                }
                .frame(minHeight: 140, maxHeight: 240)
            }

            Divider()

            HStack(spacing: 16) {
                HStack(spacing: 8) {
                    Text("排序").foregroundStyle(.secondary)
                    Picker("", selection: $sort) {
                        ForEach(TrackSortKey.allCases) { k in
                            Text(k.label).tag(k)
                        }
                    }
                    .labelsHidden()
                    .frame(width: 120)

                    Toggle("降序", isOn: $descending)
                        .disabled(sort == .random)
                }

                Spacer()

                HStack(spacing: 8) {
                    Text("数量上限").foregroundStyle(.secondary)
                    TextField("不限", text: $limitText)
                        .textFieldStyle(.roundedBorder)
                        .frame(width: 72)
                }
            }

            HStack {
                Spacer()
                Button("取消") { dismiss() }
                    .buttonStyle(.glass)
                    .keyboardShortcut(.cancelAction)
                Button("保存") {
                    let saved = draft
                    app.smartPlaylists.save(saved)
                    app.selection = .smartPlaylist(saved.id)
                    dismiss()
                }
                .buttonStyle(.glassProminent)
                .keyboardShortcut(.defaultAction)
            }
            .padding(.top, 6)
        }
        .padding(22)
        .frame(width: 580)
        .onAppear {
            if let existing {
                name = existing.name
                rules = existing.rules
                matchAll = existing.matchAll
                sort = existing.sort
                descending = existing.descending
                limitText = existing.limit.map(String.init) ?? ""
            }
        }
    }

    private func placeholder(for kind: FieldKind) -> String {
        switch kind {
        case .text: "关键词"
        case .number: "数字"
        case .days: "天数（如 30）"
        case .bool: ""
        }
    }
}
