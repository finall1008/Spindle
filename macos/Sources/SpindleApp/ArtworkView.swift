import AppKit
import SpindleCore
import SwiftUI

struct ArtworkView: View {
    @Environment(AppModel.self) private var app
    let itemId: String?
    let tag: String?
    var size: CGFloat = 48
    var cornerRadius: CGFloat = 8
    var requestSize: Int = 384
    var placeholderSymbol: String = "music.note"

    @State private var image: NSImage?

    private var url: URL? {
        guard let itemId else { return nil }
        return app.client.imageURL(itemId: itemId, tag: tag, size: requestSize)
    }

    var body: some View {
        ZStack {
            if let image {
                Image(nsImage: image)
                    .resizable()
                    .scaledToFill()
                    .frame(width: size, height: size)
                    .clipped()
            } else {
                LinearGradient(
                    colors: [
                        Color.accentColor.opacity(0.22),
                        Color.secondary.opacity(0.14),
                    ],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )
                Image(systemName: placeholderSymbol)
                    .font(.system(size: max(12, size * 0.36), weight: .medium))
                    .foregroundStyle(.secondary)
            }
        }
        .frame(width: size, height: size)
        .clipShape(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                .strokeBorder(.primary.opacity(0.08), lineWidth: 0.5)
        )
        .task(id: url?.absoluteString ?? "none") {
            guard let url else {
                image = nil
                return
            }
            if let cached = app.artwork.cachedImage(for: url) {
                image = cached
                return
            }
            image = await app.artwork.image(for: url)
        }
    }
}

struct PlaylistMosaicArtwork: View {
    let tracks: [Track]
    var size: CGFloat = 140
    var cornerRadius: CGFloat = 12

    private var uniqueArtTracks: [Track] {
        var seen = Set<String>()
        var out: [Track] = []
        for t in tracks {
            guard let tag = t.effectiveArtTag, !tag.isEmpty else { continue }
            let key = "\(t.effectiveArtItemId)#\(tag)"
            if seen.insert(key).inserted {
                out.append(t)
                if out.count == 4 { break }
            }
        }
        return out
    }

    var body: some View {
        let arts = uniqueArtTracks
        Group {
            if arts.count >= 4 {
                let cell = size / 2
                VStack(spacing: 0) {
                    HStack(spacing: 0) {
                        ArtworkView(itemId: arts[0].effectiveArtItemId, tag: arts[0].effectiveArtTag, size: cell, cornerRadius: 0, requestSize: 256)
                        ArtworkView(itemId: arts[1].effectiveArtItemId, tag: arts[1].effectiveArtTag, size: cell, cornerRadius: 0, requestSize: 256)
                    }
                    HStack(spacing: 0) {
                        ArtworkView(itemId: arts[2].effectiveArtItemId, tag: arts[2].effectiveArtTag, size: cell, cornerRadius: 0, requestSize: 256)
                        ArtworkView(itemId: arts[3].effectiveArtItemId, tag: arts[3].effectiveArtTag, size: cell, cornerRadius: 0, requestSize: 256)
                    }
                }
            } else if let first = arts.first {
                ArtworkView(itemId: first.effectiveArtItemId, tag: first.effectiveArtTag, size: size, cornerRadius: 0, requestSize: 512)
            } else {
                ArtworkView(itemId: nil, tag: nil, size: size, cornerRadius: 0, placeholderSymbol: "music.note.list")
            }
        }
        .frame(width: size, height: size)
        .clipShape(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                .strokeBorder(.primary.opacity(0.1), lineWidth: 0.75)
        )
        .shadow(color: .black.opacity(0.14), radius: 10, y: 4)
    }
}
