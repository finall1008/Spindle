import AppKit
import CryptoKit
import Foundation

/// 封面二级缓存 + 多色氛围调色板提取（用于 macOS 26/27 MeshGradient 封面流光背景）。
@MainActor
public final class ArtworkLoader {
    private let memory = NSCache<NSString, NSImage>()
    private let paletteCache = NSCache<NSString, NSArray>()
    private let cacheDir: URL
    private var inFlight: [String: Task<NSImage?, Never>] = [:]

    public init(directory: URL) {
        self.cacheDir = directory.appendingPathComponent("artwork-cache", isDirectory: true)
        memory.countLimit = 400
        try? FileManager.default.createDirectory(at: cacheDir, withIntermediateDirectories: true)
    }

    public func cachedImage(for url: URL) -> NSImage? {
        memory.object(forKey: url.absoluteString as NSString)
    }

    public func image(for url: URL) async -> NSImage? {
        let key = url.absoluteString
        if let hit = memory.object(forKey: key as NSString) {
            return hit
        }
        if let existing = inFlight[key] {
            return await existing.value
        }

        let file = diskFile(for: key)
        let task = Task<NSImage?, Never> {
            let loaded: NSImage? = await Task.detached(priority: .utility) {
                if let data = try? Data(contentsOf: file), let img = NSImage(data: data) {
                    return img
                }
                do {
                    let (data, resp) = try await URLSession.shared.data(from: url)
                    guard let http = resp as? HTTPURLResponse, (200..<300).contains(http.statusCode),
                          let img = NSImage(data: data) else { return nil }
                    try? data.write(to: file, options: .atomic)
                    return img
                } catch {
                    return nil
                }
            }.value
            return loaded
        }
        inFlight[key] = task
        let img = await task.value
        inFlight.removeValue(forKey: key)
        if let img {
            memory.setObject(img, forKey: key as NSString)
        }
        return img
    }

    /// 提取 4 个象限代表色（按饱和度与明度加权），供 3×3 MeshGradient 使用。
    public func paletteColors(for url: URL, image: NSImage) -> [NSColor] {
        let key = url.absoluteString as NSString
        if let hit = paletteCache.object(forKey: key) as? [NSColor], hit.count == 4 {
            return hit
        }
        let colors = Self.extractPalette(from: image)
        paletteCache.setObject(colors as NSArray, forKey: key)
        return colors
    }

    public func dominantColor(for url: URL, image: NSImage) -> NSColor {
        paletteColors(for: url, image: image).first ?? .controlAccentColor
    }

    public func clearCache() {
        memory.removeAllObjects()
        paletteCache.removeAllObjects()
        if let files = try? FileManager.default.contentsOfDirectory(at: cacheDir, includingPropertiesForKeys: nil) {
            for f in files { try? FileManager.default.removeItem(at: f) }
        }
    }

    private func diskFile(for key: String) -> URL {
        let digest = SHA256.hash(data: Data(key.utf8))
        let hex = digest.map { String(format: "%02x", $0) }.joined()
        return cacheDir.appendingPathComponent("\(hex).img")
    }

    private static func extractPalette(from image: NSImage) -> [NSColor] {
        let fallback: [NSColor] = [
            NSColor(calibratedRed: 0.25, green: 0.20, blue: 0.42, alpha: 1),
            NSColor(calibratedRed: 0.48, green: 0.18, blue: 0.34, alpha: 1),
            NSColor(calibratedRed: 0.14, green: 0.28, blue: 0.42, alpha: 1),
            NSColor(calibratedRed: 0.10, green: 0.10, blue: 0.16, alpha: 1),
        ]
        guard let cgImage = image.cgImage(forProposedRect: nil, context: nil, hints: nil) else {
            return fallback
        }
        let w = 24
        let h = 24
        var pixels = [UInt8](repeating: 0, count: w * h * 4)
        guard let ctx = CGContext(
            data: &pixels,
            width: w,
            height: h,
            bitsPerComponent: 8,
            bytesPerRow: w * 4,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else {
            return fallback
        }

        ctx.interpolationQuality = .low
        ctx.draw(cgImage, in: CGRect(x: 0, y: 0, width: w, height: h))

        // 把图分成 4 个象限，每个象限选出最有代表性的高饱和不过暗/过曝色
        let quadrants = [
            (0..<(w / 2), 0..<(h / 2)),
            ((w / 2)..<w, 0..<(h / 2)),
            (0..<(w / 2), (h / 2)..<h),
            ((w / 2)..<w, (h / 2)..<h),
        ]

        var out: [NSColor] = []
        for (xr, yr) in quadrants {
            var bestScore: CGFloat = -1
            var bestR: CGFloat = 0.2
            var bestG: CGFloat = 0.22
            var bestB: CGFloat = 0.32
            var sumR: CGFloat = 0
            var sumG: CGFloat = 0
            var sumB: CGFloat = 0
            var cnt: CGFloat = 0

            for y in yr {
                for x in xr {
                    let idx = (y * w + x) * 4
                    let r = CGFloat(pixels[idx]) / 255.0
                    let g = CGFloat(pixels[idx + 1]) / 255.0
                    let b = CGFloat(pixels[idx + 2]) / 255.0
                    sumR += r; sumG += g; sumB += b; cnt += 1

                    let maxC = max(r, g, b)
                    let minC = min(r, g, b)
                    let sat = maxC > 0 ? (maxC - minC) / maxC : 0
                    let lum = 0.299 * r + 0.587 * g + 0.114 * b
                    let score = sat * 1.2 + (1.0 - abs(lum - 0.45) * 1.5) * 0.4
                    if score > bestScore {
                        bestScore = score
                        bestR = r; bestG = g; bestB = b
                    }
                }
            }

            if bestScore < 0.25 && cnt > 0 {
                out.append(NSColor(calibratedRed: sumR / cnt, green: sumG / cnt, blue: sumB / cnt, alpha: 1))
            } else {
                out.append(NSColor(calibratedRed: bestR, green: bestG, blue: bestB, alpha: 1))
            }
        }
        return out.count == 4 ? out : fallback
    }
}
