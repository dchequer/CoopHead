// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "CoopHeadLauncher",
    platforms: [
        .macOS(.v13)
    ],
    products: [
        .library(
            name: "CoopHeadLauncherCore",
            targets: ["CoopHeadLauncherCore"]
        ),
        .executable(
            name: "CoopHeadLauncher",
            targets: ["CoopHeadLauncherApp"]
        ),
        .executable(
            name: "CoopHeadLauncherTests",
            targets: ["CoopHeadLauncherTests"]
        )
    ],
    targets: [
        .target(
            name: "CoopHeadLauncherCore",
            path: "Sources/CoopHeadLauncherCore"
        ),
        .executableTarget(
            name: "CoopHeadLauncherApp",
            dependencies: ["CoopHeadLauncherCore"],
            path: "Sources/CoopHeadLauncherApp"
        ),
        .executableTarget(
            name: "CoopHeadLauncherTests",
            dependencies: ["CoopHeadLauncherCore"],
            path: "Tests/CoopHeadLauncherTests"
        )
    ]
)
