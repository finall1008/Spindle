// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "SpindleMac",
    defaultLocalization: "zh-Hans",
    platforms: [
        .macOS(.v26),
    ],
    products: [
        .library(name: "SpindleCore", targets: ["SpindleCore"]),
        .executable(name: "Spindle", targets: ["SpindleApp"]),
    ],
    dependencies: [
        .package(url: "https://github.com/mpvkit/MPVKit.git", from: "1.1.1"),
    ],
    targets: [
        .target(
            name: "SpindleCore",
            dependencies: [
                .product(name: "MPVKit", package: "MPVKit"),
            ],
            path: "Sources/SpindleCore",
            swiftSettings: [
                .swiftLanguageMode(.v6),
            ]
        ),
        .executableTarget(
            name: "SpindleApp",
            dependencies: ["SpindleCore"],
            path: "Sources/SpindleApp",
            swiftSettings: [
                .swiftLanguageMode(.v6),
            ]
        ),
        .testTarget(
            name: "SpindleCoreTests",
            dependencies: ["SpindleCore"],
            path: "Tests/SpindleCoreTests",
            swiftSettings: [
                .swiftLanguageMode(.v6),
            ]
        ),
    ]
)
