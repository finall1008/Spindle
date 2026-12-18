#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIST_DIR="$ROOT_DIR/dist"
APP_BUNDLE="$DIST_DIR/Spindle.app"
CONTENTS="$APP_BUNDLE/Contents"
MACOS_DIR="$CONTENTS/MacOS"
RESOURCES_DIR="$CONTENTS/Resources"

cd "$ROOT_DIR"
echo "=> 编译 Release 二进制..."
swift build -c release

BIN_PATH="$ROOT_DIR/.build/release/Spindle"
if [[ ! -f "$BIN_PATH" ]]; then
  echo "找不到编译产物: $BIN_PATH" >&2
  exit 1
fi

echo "=> 组装 Spindle.app..."
rm -rf "$APP_BUNDLE"
mkdir -p "$MACOS_DIR" "$RESOURCES_DIR"
cp "$BIN_PATH" "$MACOS_DIR/Spindle"
chmod +x "$MACOS_DIR/Spindle"

# 用 Swift + CoreGraphics 生成干净的唱片渐变应用图标 (.icns)
ICONSET_DIR="$(mktemp -d)/Spindle.iconset"
mkdir -p "$ICONSET_DIR"
swift - "$ICONSET_DIR" <<'SWIFT'
import AppKit
import Foundation

let dir = URL(fileURLWithPath: CommandLine.arguments[1])
let sizes = [16, 32, 64, 128, 256, 512]

func renderIcon(px: Int) -> Data {
    let rep = NSBitmapImageRep(
        bitmapDataPlanes: nil,
        pixelsWide: px,
        pixelsHigh: px,
        bitsPerSample: 8,
        samplesPerPixel: 4,
        hasAlpha: true,
        isPlanar: false,
        colorSpaceName: .deviceRGB,
        bytesPerRow: 0,
        bitsPerPixel: 0
    )!
    rep.size = NSSize(width: px, height: px)
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)

    let rect = NSRect(x: 0, y: 0, width: px, height: px)
    let pad = CGFloat(px) * 0.08
    let card = rect.insetBy(dx: pad, dy: pad)
    let radius = card.width * 0.24
    let path = NSBezierPath(roundedRect: card, xRadius: radius, yRadius: radius)

    let grad = NSGradient(colors: [
        NSColor(calibratedRed: 0.96, green: 0.28, blue: 0.38, alpha: 1.0),
        NSColor(calibratedRed: 0.56, green: 0.21, blue: 0.86, alpha: 1.0),
    ])!
    grad.draw(in: path, angle: -45)

    // 居中黑胶唱片环
    let center = NSPoint(x: CGFloat(px) / 2, y: CGFloat(px) / 2)
    let discR = card.width * 0.34
    let disc = NSBezierPath(ovalIn: NSRect(x: center.x - discR, y: center.y - discR, width: discR * 2, height: discR * 2))
    NSColor.white.withAlphaComponent(0.92).setFill()
    disc.fill()

    let grooveR = discR * 0.66
    let groove = NSBezierPath(ovalIn: NSRect(x: center.x - grooveR, y: center.y - grooveR, width: grooveR * 2, height: grooveR * 2))
    groove.lineWidth = max(1, CGFloat(px) * 0.018)
    NSColor(calibratedRed: 0.72, green: 0.24, blue: 0.62, alpha: 0.28).setStroke()
    groove.stroke()

    let holeR = discR * 0.28
    let hole = NSBezierPath(ovalIn: NSRect(x: center.x - holeR, y: center.y - holeR, width: holeR * 2, height: holeR * 2))
    NSColor(calibratedRed: 0.78, green: 0.24, blue: 0.56, alpha: 1.0).setFill()
    hole.fill()

    let pinR = discR * 0.1
    let pin = NSBezierPath(ovalIn: NSRect(x: center.x - pinR, y: center.y - pinR, width: pinR * 2, height: pinR * 2))
    NSColor.white.setFill()
    pin.fill()

    NSGraphicsContext.restoreGraphicsState()
    return rep.representation(using: .png, properties: [:])!
}

for s in sizes {
    try renderIcon(px: s).write(to: dir.appendingPathComponent("icon_\(s)x\(s).png"))
    try renderIcon(px: s * 2).write(to: dir.appendingPathComponent("icon_\(s)x\(s)@2x.png"))
}
SWIFT

iconutil -c icns "$ICONSET_DIR" -o "$RESOURCES_DIR/AppIcon.icns"
rm -rf "$(dirname "$ICONSET_DIR")"

cat > "$CONTENTS/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleDevelopmentRegion</key>
    <string>zh_CN</string>
    <key>CFBundleDisplayName</key>
    <string>留声 Spindle</string>
    <key>CFBundleExecutable</key>
    <string>Spindle</string>
    <key>CFBundleIconFile</key>
    <string>AppIcon</string>
    <key>CFBundleIdentifier</key>
    <string>top.finall.spindle.macos</string>
    <key>CFBundleInfoDictionaryVersion</key>
    <string>6.0</string>
    <key>CFBundleName</key>
    <string>Spindle</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleShortVersionString</key>
    <string>1.0.0</string>
    <key>CFBundleVersion</key>
    <string>1</string>
    <key>LSMinimumSystemVersion</key>
    <string>26.0</string>
    <key>NSHighResolutionCapable</key>
    <true/>
    <key>NSAppTransportSecurity</key>
    <dict>
        <key>NSAllowsArbitraryLoads</key>
        <true/>
    </dict>
</dict>
</plist>
PLIST

codesign --force --deep --sign - "$APP_BUNDLE" >/dev/null 2>&1 || true
echo "=> 构建完成: $APP_BUNDLE"
