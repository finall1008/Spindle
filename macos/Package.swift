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
    targets: [
        .target(
            name: "SpindleCore",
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
