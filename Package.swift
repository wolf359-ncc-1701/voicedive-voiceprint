// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "VoiceDive",
    platforms: [.macOS(.v26)],
    dependencies: [
        .package(url: "https://github.com/FluidInference/FluidAudio.git", from: "0.18.8", traits: []),
    ],
    targets: [
        .target(name: "DiveCore"),
        .executableTarget(
            name: "VoiceDive",
            dependencies: [
                "DiveCore",
                .product(name: "FluidAudio", package: "FluidAudio"),
            ]
        ),
        .executableTarget(name: "DiveFixture"),
        .testTarget(name: "DiveCoreTests", dependencies: ["DiveCore"]),
    ],
    swiftLanguageModes: [.v5]
)
