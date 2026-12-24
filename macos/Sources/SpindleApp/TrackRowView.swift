import SpindleCore
import SwiftUI

struct TrackRowView: View {
    @Environment(AppModel.self) private var app
    let track: Track
    var indexLabel: String? = nil
    var showArtwork: Bool = true
    var showAlbum: Bool = true
    var playlistContext: (playlistId: String, position: Int)? = nil
    let onPlay: () -> Void

    @State private var hovered = false

    private var isCurrent: Bool {
        app.player.currentTrack?.id == track.id
    }

    var body: some View {
        HStack(spacing: 12) {
            if let indexLabel {
                ZStack {
                    if hovered {
                        Button(action: onPlay) {
                            Image(systemName: isCurrent && app.player.isPlaying ? "pause.fill" : "play.fill")
                                .font(.system(size: 11, weight: .semibold))
                                .foregroundStyle(Color.accentColor)
                        }
                        .buttonStyle(.plain)
                    } else if isCurrent {
                        Image(systemName: app.player.isPlaying ? "waveform" : "pause.fill")
                            .font(.system(size: 11, weight: .semibold))
                            .foregroundStyle(Color.accentColor)
                            .symbolEffect(.variableColor.iterative, isActive: app.player.isPlaying)
                    } else {
                        Text(indexLabel)
                            .font(.system(size: 12).monospacedDigit())
                            .foregroundStyle(.secondary)
                    }
                }
                .frame(width: 26, alignment: .trailing)
            }

            if showArtwork {
                ZStack {
                    ArtworkView(
                        itemId: track.effectiveArtItemId,
                        tag: track.effectiveArtTag,
                        size: 40,
                        cornerRadius: 6,
                        requestSize: 128
                    )
                    if hovered || isCurrent {
                        RoundedRectangle(cornerRadius: 6, style: .continuous)
                            .fill(.black.opacity(hovered ? 0.42 : 0.28))
                            .frame(width: 40, height: 40)
                        Image(systemName: isCurrent && app.player.isPlaying ? "waveform" : "play.fill")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(.white)
                            .symbolEffect(.variableColor.iterative, isActive: isCurrent && app.player.isPlaying)
                    }
                }
                .onTapGesture(perform: onPlay)
            }

            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(track.name)
                        .font(.system(size: 13.5, weight: isCurrent ? .semibold : .medium))
                        .foregroundStyle(isCurrent ? Color.accentColor : .primary)
                        .lineLimit(1)

                    DownloadStatusBadge(status: app.cache.downloadStates[track.id])
                }

                Text(track.artistText.isEmpty ? "未知艺术家" : track.artistText)
                    .font(.system(size: 12))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            .frame(minWidth: 110, maxWidth: .infinity, alignment: .leading)

            if showAlbum {
                Text(track.album)
                    .font(.system(size: 12.5))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .frame(minWidth: 60, maxWidth: 170, alignment: .leading)
            }

            let codecBadge = (track.codec.isEmpty ? track.container : track.codec).uppercased()
            if !codecBadge.isEmpty {
                Text(codecBadge)
                    .font(.system(size: 10, weight: .semibold, design: .rounded))
                    .foregroundStyle(.secondary)
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .background(.quaternary.opacity(0.6), in: Capsule())
                    .frame(width: 56, alignment: .center)
            }

            Button {
                app.library.setFavorite(trackId: track.id, favorite: !track.favorite)
            } label: {
                Image(systemName: track.favorite ? "heart.fill" : "heart")
                    .font(.system(size: 12.5))
                    .foregroundStyle(track.favorite ? .pink : .secondary.opacity(hovered ? 0.9 : 0.0))
            }
            .buttonStyle(.plain)
            .frame(width: 24)

            Text(Formatters.duration(track.durationMs))
                .font(.system(size: 12).monospacedDigit())
                .foregroundStyle(.secondary)
                .frame(width: 44, alignment: .trailing)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 6)
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(isCurrent ? Color.accentColor.opacity(0.1) : (hovered ? Color.primary.opacity(0.05) : .clear))
        )
        .contentShape(Rectangle())
        .onHover { hovered = $0 }
        .onTapGesture(count: 2, perform: onPlay)
        .contextMenu {
            Button("立即播放", systemImage: "play.fill", action: onPlay)
            Button("下一首播放", systemImage: "text.insert") {
                app.player.enqueueNext([track])
                app.library.toast("已添加到下一首播放")
            }
            Button("添加到播放队列末尾", systemImage: "text.append") {
                app.player.enqueueEnd([track])
                app.library.toast("已加入播放队列")
            }
            Divider()
            Button(track.favorite ? "取消我喜欢" : "添加到我喜欢", systemImage: track.favorite ? "heart.slash" : "heart") {
                app.library.setFavorite(trackId: track.id, favorite: !track.favorite)
            }
            Button("添加到歌单…", systemImage: "plus.rectangle.on.folder") {
                app.addToPlaylistTracks = [track]
            }
            Button("即时混音", systemImage: "sparkles") {
                app.startInstantMix(for: track)
            }
            Divider()
            if let albumId = track.albumId {
                Button("查看专辑", systemImage: "square.stack") {
                    app.openAlbum(albumId)
                }
            }
            if let artistId = track.artistIds.first ?? track.albumArtistId {
                Button("查看艺术家", systemImage: "music.mic") {
                    app.openArtist(artistId)
                }
            }
            Button("编辑元数据…", systemImage: "pencil") {
                app.editingTrack = track
            }
            Divider()
            TrackDownloadMenuButton(track: track)
            if let ctx = playlistContext {
                Divider()
                Button("从此歌单移除", systemImage: "minus.circle", role: .destructive) {
                    app.library.removeFromPlaylist(playlistId: ctx.playlistId, positions: IndexSet(integer: ctx.position))
                }
            }
        }
    }
}

struct DownloadStatusBadge: View {
    let status: DownloadStatus?

    var body: some View {
        switch status {
        case .done:
            Image(systemName: "arrow.down.circle.fill")
                .font(.system(size: 10))
                .foregroundStyle(.secondary)
                .help("已离线下载")
        case .running(let progress):
            let clamped = min(max(progress, 0), 1)
            let percent = Int((clamped * 100).rounded())
            HStack(spacing: 3) {
                ZStack {
                    Circle()
                        .stroke(Color.secondary.opacity(0.25), lineWidth: 1.5)
                    Circle()
                        .trim(from: 0, to: clamped)
                        .stroke(Color.accentColor, style: StrokeStyle(lineWidth: 1.5, lineCap: .round))
                        .rotationEffect(.degrees(-90))
                }
                .frame(width: 10, height: 10)
                Text("\(percent)%")
                    .font(.system(size: 10, weight: .medium).monospacedDigit())
                    .foregroundStyle(.secondary)
            }
            .help("正在离线下载（\(percent)%）")
        case .queued:
            Image(systemName: "clock")
                .font(.system(size: 10))
                .foregroundStyle(.secondary)
                .help("排队下载中")
        case .failed(let msg):
            Image(systemName: "exclamationmark.circle.fill")
                .font(.system(size: 10))
                .foregroundStyle(.red)
                .help("下载失败：\(msg)")
        case nil:
            EmptyView()
        }
    }
}

struct TrackDownloadMenuButton: View {
    @Environment(AppModel.self) private var app
    let track: Track

    var body: some View {
        switch app.cache.downloadStates[track.id] {
        case .done:
            Button("删除离线文件", systemImage: "trash", role: .destructive) {
                app.cache.removeDownload(trackId: track.id)
                app.library.toast("已删除离线文件")
            }
        case .queued, .running:
            Button("取消下载", systemImage: "xmark.circle") {
                app.cache.cancelDownload(trackId: track.id)
                app.library.toast("已取消下载")
            }
        case .failed:
            Button("重新下载", systemImage: "arrow.clockwise.circle") {
                app.cache.retryDownload(track: track)
                app.library.toast("已重新加入下载队列")
            }
        case nil:
            Button("离线下载", systemImage: "arrow.down.circle") {
                app.cache.download(track: track)
                app.library.toast("已加入离线下载队列")
            }
        }
    }
}
