// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "Clipword",
    platforms: [
        // Liquid Glass (NSGlassEffectView, .glass bezels) ships with macOS 26.
        .macOS(.v26),
    ],
    products: [
        .executable(name: "Clipword", targets: ["Clipword"]),
    ],
    dependencies: [
        .package(url: "https://github.com/sindresorhus/Defaults", from: "8.2.0"),
        .package(url: "https://github.com/krisk/fuse-swift", from: "1.4.0"),
        .package(url: "https://github.com/sindresorhus/KeyboardShortcuts", from: "2.4.0"),
    ],
    targets: [
        // Everything except `main` lives in a library so tests can
        // `@testable import` the store, palette model and views.
        .target(
            name: "ClipwordKit",
            dependencies: [
                .product(name: "Defaults", package: "Defaults"),
                .product(name: "Fuse", package: "fuse-swift"),
                .product(name: "KeyboardShortcuts", package: "KeyboardShortcuts"),
            ],
            swiftSettings: [
                .swiftLanguageMode(.v5),
            ]
        ),
        .executableTarget(
            name: "Clipword",
            dependencies: ["ClipwordKit"],
            swiftSettings: [
                .swiftLanguageMode(.v5),
            ]
        ),
        .testTarget(
            name: "ClipwordKitTests",
            dependencies: ["ClipwordKit"],
            swiftSettings: [
                .swiftLanguageMode(.v5),
            ]
        ),
    ]
)
