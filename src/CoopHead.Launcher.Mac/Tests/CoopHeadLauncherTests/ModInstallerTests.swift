import CoopHeadLauncherCore
import Foundation

enum ModInstallerTests {
    static let allTests: [(String, () async throws -> Void)] = [
        ("ModInstaller.fullInstallUpgradeUninstallCycle", testFullInstallUpgradeUninstallCycle),
        ("ModInstaller.rejectsUnsafePluginFilename", testRejectsUnsafePluginFilename)
    ]

    static func testFullInstallUpgradeUninstallCycle() throws {
        let fm = FileManager.default
        let tempRoot = fm.temporaryDirectory.appendingPathComponent("CoopHeadMacInstallTest-\(UUID().uuidString)", isDirectory: true)
        let gameDir = tempRoot.appendingPathComponent("Cuphead", isDirectory: true)
        let managedDir = gameDir.appendingPathComponent("Cuphead.app/Contents/Resources/Data/Managed", isDirectory: true)
        try fm.createDirectory(at: managedDir, withIntermediateDirectories: true)
        try Data([1, 2, 3]).write(to: managedDir.appendingPathComponent("Assembly-CSharp.dll"))
        defer { try? fm.removeItem(at: tempRoot) }

        let fakeZipData = try makeZipArchive(in: tempRoot, files: [
            "run_bepinex.sh": "#!/bin/bash\nexecutable_name=\"\"\necho run\n",
            "libdoorstop.dylib": "fake-doorstop",
            ".doorstop_version": "4.0.0",
            "BepInEx/core/BepInEx.dll": "fake-bepinex",
            "BepInEx/config/BepInEx.cfg": "default-cfg"
        ])

        let pluginV1 = Data("plugin-v1".utf8)
        let coreV1 = Data("core-v1".utf8)
        let extraV1 = Data("extra-v1".utf8)
        let manifestV1 = UpdateManifest(
            version: "0.1.2",
            tag: "v0.1.2",
            files: [
                UpdateFile(name: "CoopHead.Plugin.dll", sha256: PluginUpdater.computeSha256(pluginV1), size: Int64(pluginV1.count)),
                UpdateFile(name: "CoopHead.Core.dll", sha256: PluginUpdater.computeSha256(coreV1), size: Int64(coreV1.count)),
                UpdateFile(name: "CoopHead.Extra.txt", sha256: PluginUpdater.computeSha256(extraV1), size: Int64(extraV1.count))
            ]
        )

        // 1. Fresh install
        try ModInstaller.install(
            in: gameDir,
            bepInExZipData: fakeZipData,
            pluginFiles: [
                "CoopHead.Plugin.dll": pluginV1,
                "CoopHead.Core.dll": coreV1,
                "CoopHead.Extra.txt": extraV1
            ],
            manifest: manifestV1,
            forceReinstallBepInEx: false
        )

        let afterInstall = ModInstaller.inspect(directory: gameDir)
        try TestAssert.expect(afterInstall.isValidGameDirectory, "Should be valid Cuphead folder")
        try TestAssert.expect(afterInstall.isBepInExInstalled, "BepInEx should be installed")
        try TestAssert.expect(afterInstall.isCoopHeadInstalled, "CoopHead plugin should be installed")
        try TestAssert.equal(afterInstall.installedManifest?.version, "0.1.2")

        let runScriptText = try String(contentsOf: gameDir.appendingPathComponent("run_bepinex.sh"), encoding: .utf8)
        try TestAssert.expect(runScriptText.contains("executable_name=\"Cuphead.app\""), "run_bepinex.sh should target Cuphead.app")
        try TestAssert.expect(fm.isExecutableFile(atPath: gameDir.appendingPathComponent("run_bepinex.sh").path), "run_bepinex.sh should be executable")

        // 2. Customize config & upgrade removing stale file
        let cfgURL = gameDir.appendingPathComponent("BepInEx/config/BepInEx.cfg")
        try "user-custom-cfg".write(to: cfgURL, atomically: true, encoding: .utf8)

        let pluginV2 = Data("plugin-v2".utf8)
        let coreV2 = Data("core-v2".utf8)
        let manifestV2 = UpdateManifest(
            version: "0.1.3",
            tag: "v0.1.3",
            files: [
                UpdateFile(name: "CoopHead.Plugin.dll", sha256: PluginUpdater.computeSha256(pluginV2), size: Int64(pluginV2.count)),
                UpdateFile(name: "CoopHead.Core.dll", sha256: PluginUpdater.computeSha256(coreV2), size: Int64(coreV2.count))
            ]
        )

        try ModInstaller.install(
            in: gameDir,
            bepInExZipData: fakeZipData,
            pluginFiles: ["CoopHead.Plugin.dll": pluginV2, "CoopHead.Core.dll": coreV2],
            manifest: manifestV2,
            forceReinstallBepInEx: true
        )

        try TestAssert.equal(try String(contentsOf: cfgURL, encoding: .utf8), "user-custom-cfg")
        try TestAssert.expect(!fm.fileExists(atPath: ModInstaller.pluginDirectory(in: gameDir).appendingPathComponent("CoopHead.Extra.txt").path), "Stale file should be cleaned")
        try TestAssert.expect(PluginUpdater.isInstalledUpToDate(in: gameDir, manifest: manifestV2), "Installed files should match v2 manifest")

        // 3. Uninstall plugin only
        try ModInstaller.uninstall(in: gameDir, removeBepInEx: false)
        let afterPluginRemove = ModInstaller.inspect(directory: gameDir)
        try TestAssert.expect(!afterPluginRemove.isCoopHeadInstalled, "Plugin should be removed")
        try TestAssert.expect(afterPluginRemove.isBepInExInstalled, "BepInEx should remain")

        // 4. Uninstall everything including BepInEx
        try ModInstaller.uninstall(in: gameDir, removeBepInEx: true)
        let afterFullRemove = ModInstaller.inspect(directory: gameDir)
        try TestAssert.expect(!afterFullRemove.isCoopHeadInstalled, "Plugin should be removed")
        try TestAssert.expect(!afterFullRemove.isBepInExInstalled, "BepInEx should be removed")
        try TestAssert.expect(fm.fileExists(atPath: managedDir.appendingPathComponent("Assembly-CSharp.dll").path), "Game files should remain untouched")
    }

    static func testRejectsUnsafePluginFilename() throws {
        let fm = FileManager.default
        let tempRoot = fm.temporaryDirectory.appendingPathComponent("CoopHeadMacUnsafeTest-\(UUID().uuidString)", isDirectory: true)
        let gameDir = tempRoot.appendingPathComponent("Cuphead", isDirectory: true)
        let managedDir = gameDir.appendingPathComponent("Cuphead.app/Contents/Resources/Data/Managed", isDirectory: true)
        try fm.createDirectory(at: managedDir, withIntermediateDirectories: true)
        try Data([1, 2, 3]).write(to: managedDir.appendingPathComponent("Assembly-CSharp.dll"))
        defer { try? fm.removeItem(at: tempRoot) }

        try TestAssert.throwsError({
            try ModInstaller.install(
                in: gameDir,
                bepInExZipData: nil,
                pluginFiles: [
                    "CoopHead.Plugin.dll": Data("a".utf8),
                    "CoopHead.Core.dll": Data("b".utf8),
                    "../bad.dll": Data("c".utf8)
                ],
                manifest: nil,
                forceReinstallBepInEx: false
            )
        })
    }

    private static func makeZipArchive(in root: URL, files: [String: String]) throws -> Data {
        let fm = FileManager.default
        let stage = root.appendingPathComponent("zip-stage-\(UUID().uuidString)", isDirectory: true)
        let outZip = root.appendingPathComponent("archive-\(UUID().uuidString).zip")
        try fm.createDirectory(at: stage, withIntermediateDirectories: true)

        for (rel, content) in files {
            let dest = stage.appendingPathComponent(rel)
            try fm.createDirectory(at: dest.deletingLastPathComponent(), withIntermediateDirectories: true)
            try content.write(to: dest, atomically: true, encoding: .utf8)
        }

        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
        proc.arguments = ["-c", "-k", "--norsrc", ".", outZip.path]
        proc.currentDirectoryURL = stage
        try proc.run()
        proc.waitUntilExit()
        try TestAssert.equal(proc.terminationStatus, 0)

        return try Data(contentsOf: outZip)
    }
}
