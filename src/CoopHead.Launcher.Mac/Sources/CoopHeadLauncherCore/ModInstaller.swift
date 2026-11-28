import Foundation

/// Inspects, installs, updates, and uninstalls BepInEx 5 (macOS Universal) and CoopHead plugin files.
public enum ModInstaller {
    public static let installedManifestFileName = "coophead-installed.json"

    private static let bepInExRootFiles = [
        "run_bepinex.sh",
        "libdoorstop.dylib",
        ".doorstop_version",
        "changelog.txt",
        "doorstop_config.ini",
        "winhttp.dll"
    ]

    public static func pluginDirectory(in cupheadDir: URL) -> URL {
        cupheadDir
            .appendingPathComponent("BepInEx", isDirectory: true)
            .appendingPathComponent("plugins", isDirectory: true)
            .appendingPathComponent("CoopHead", isDirectory: true)
    }

    public static func bepInExLogURL(in cupheadDir: URL) -> URL {
        cupheadDir
            .appendingPathComponent("BepInEx", isDirectory: true)
            .appendingPathComponent("LogOutput.log")
    }

    /// Inspects `cupheadDir` for game validity, BepInEx macOS Universal presence, and CoopHead files.
    public static func inspect(directory cupheadDir: URL?, isGameRunning: Bool = false) -> InstallStatus {
        guard let cupheadDir, SteamLibraryLocator.isValidCupheadDirectory(cupheadDir) else {
            return InstallStatus(isValidGameDirectory: false, isGameRunning: isGameRunning)
        }

        let fm = FileManager.default
        let runScript = cupheadDir.appendingPathComponent("run_bepinex.sh")
        let doorstop = cupheadDir.appendingPathComponent("libdoorstop.dylib")
        let bepCore = cupheadDir
            .appendingPathComponent("BepInEx", isDirectory: true)
            .appendingPathComponent("core", isDirectory: true)
            .appendingPathComponent("BepInEx.dll")
        let isBepInstalled = fm.fileExists(atPath: runScript.path)
            && fm.fileExists(atPath: doorstop.path)
            && fm.fileExists(atPath: bepCore.path)

        let pluginDir = pluginDirectory(in: cupheadDir)
        let pluginDll = pluginDir.appendingPathComponent("CoopHead.Plugin.dll")
        let coreDll = pluginDir.appendingPathComponent("CoopHead.Core.dll")
        let isModInstalled = fm.fileExists(atPath: pluginDll.path) && fm.fileExists(atPath: coreDll.path)

        var manifest: UpdateManifest?
        var versionLabel = ""
        if isModInstalled {
            manifest = readInstalledManifest(in: cupheadDir)
            if let manifest {
                versionLabel = manifest.version
            } else {
                versionLabel = "Local build"
            }
        }

        return InstallStatus(
            isValidGameDirectory: true,
            isBepInExInstalled: isBepInstalled,
            isCoopHeadInstalled: isModInstalled,
            isGameRunning: isGameRunning,
            installedPluginVersion: versionLabel,
            installedManifest: manifest
        )
    }

    public static func readInstalledManifest(in cupheadDir: URL) -> UpdateManifest? {
        let url = pluginDirectory(in: cupheadDir).appendingPathComponent(installedManifestFileName)
        guard let data = try? Data(contentsOf: url) else { return nil }
        return try? PluginUpdater.parseManifest(data)
    }

    /// Installs BepInEx (when missing or `forceReinstallBepInEx` is set) and writes verified CoopHead DLLs.
    public static func install(
        in cupheadDir: URL,
        bepInExZipData: Data?,
        pluginFiles: [String: Data],
        manifest: UpdateManifest?,
        forceReinstallBepInEx: Bool,
        isGameRunning: Bool = false,
        onProgress: ((Int, String) -> Void)? = nil
    ) throws {
        guard SteamLibraryLocator.isValidCupheadDirectory(cupheadDir) else {
            throw LauncherError.invalidGameDirectory
        }
        guard !isGameRunning else {
            throw LauncherError.gameIsRunning
        }

        for required in PluginUpdater.requiredFiles {
            guard let bytes = pluginFiles[required], !bytes.isEmpty else {
                throw LauncherError.missingPayload("CoopHead plugin payload is missing \(required).")
            }
        }
        for name in pluginFiles.keys {
            guard PluginUpdater.isSafeFileName(name) else {
                throw LauncherError.unsafeArchiveEntry(name)
            }
        }

        let current = inspect(directory: cupheadDir, isGameRunning: false)
        if !current.isBepInExInstalled || forceReinstallBepInEx {
            guard let zipData = bepInExZipData, !zipData.isEmpty else {
                throw LauncherError.missingPayload("BepInEx macOS Universal archive is missing.")
            }
            onProgress?(40, "Extracting BepInEx 5 (macOS Universal)...")
            try extractBepInExSafely(zipData: zipData, to: cupheadDir)
            try configureRunBepInExScript(in: cupheadDir)
            clearQuarantineAttributes(in: cupheadDir)
        } else {
            onProgress?(55, "BepInEx already installed, keeping configuration...")
        }

        onProgress?(75, "Installing CoopHead plugin assemblies...")
        let fm = FileManager.default
        let pluginDir = pluginDirectory(in: cupheadDir)
        try fm.createDirectory(at: pluginDir, withIntermediateDirectories: true)

        if let previous = readInstalledManifest(in: cupheadDir) {
            for oldFile in previous.files {
                if pluginFiles[oldFile.name] == nil && PluginUpdater.isSafeFileName(oldFile.name) {
                    let stale = pluginDir.appendingPathComponent(oldFile.name)
                    if fm.fileExists(atPath: stale.path) {
                        try? fm.removeItem(at: stale)
                    }
                }
            }
        }

        for (name, bytes) in pluginFiles {
            let target = pluginDir.appendingPathComponent(name)
            let temp = pluginDir.appendingPathComponent(name + ".tmp")
            try bytes.write(to: temp, options: .atomic)
            if fm.fileExists(atPath: target.path) {
                try fm.removeItem(at: target)
            }
            try fm.moveItem(at: temp, to: target)
        }

        let manifestURL = pluginDir.appendingPathComponent(installedManifestFileName)
        if let manifest {
            let serialized = try PluginUpdater.serializeManifest(manifest)
            try serialized.write(to: manifestURL, options: .atomic)
        } else if fm.fileExists(atPath: manifestURL.path) {
            try fm.removeItem(at: manifestURL)
        }

        onProgress?(100, manifest.map { "CoopHead \($0.version) installed!" } ?? "CoopHead installed!")
    }

    /// Removes the CoopHead plugin folder and optionally deletes BepInEx loader files.
    public static func uninstall(
        in cupheadDir: URL,
        removeBepInEx: Bool,
        isGameRunning: Bool = false,
        onProgress: ((Int, String) -> Void)? = nil
    ) throws {
        let fm = FileManager.default
        guard fm.fileExists(atPath: cupheadDir.path) else {
            throw LauncherError.invalidGameDirectory
        }
        guard !isGameRunning else {
            throw LauncherError.gameIsRunning
        }

        onProgress?(35, "Removing CoopHead plugin files...")
        let pluginDir = pluginDirectory(in: cupheadDir)
        if fm.fileExists(atPath: pluginDir.path) {
            try fm.removeItem(at: pluginDir)
        }

        if removeBepInEx {
            onProgress?(75, "Removing BepInEx loader files...")
            for rootFile in bepInExRootFiles {
                let target = cupheadDir.appendingPathComponent(rootFile)
                if fm.fileExists(atPath: target.path) {
                    try fm.removeItem(at: target)
                }
            }
            let bepDir = cupheadDir.appendingPathComponent("BepInEx", isDirectory: true)
            if fm.fileExists(atPath: bepDir.path) {
                try fm.removeItem(at: bepDir)
            }
        }

        onProgress?(100, "CoopHead uninstalled cleanly.")
    }

    // MARK: - Private helpers

    /// Validates archive entry paths and preserves user `BepInEx/config` files when extracting.
    static func extractBepInExSafely(zipData: Data, to cupheadDir: URL) throws {
        let fm = FileManager.default
        let staging = fm.temporaryDirectory.appendingPathComponent("CoopHead-BepInEx-\(UUID().uuidString)", isDirectory: true)
        let zipFile = staging.appendingPathComponent("bepinex.zip")
        let unpackedDir = staging.appendingPathComponent("unpacked", isDirectory: true)
        try fm.createDirectory(at: unpackedDir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: staging) }

        try zipData.write(to: zipFile, options: .atomic)

        let entryListOutput = try runCommand("/usr/bin/zipinfo", arguments: ["-1", zipFile.path])
        let entries = entryListOutput.split(separator: "\n").map(String.init)
        for entry in entries {
            if entry.hasPrefix("/") || entry.split(separator: "/").contains("..") {
                throw LauncherError.unsafeArchiveEntry(entry)
            }
        }

        _ = try runCommand("/usr/bin/ditto", arguments: ["-x", "-k", zipFile.path, unpackedDir.path])

        let normalizedRoot = cupheadDir.standardizedFileURL
        let subpaths = try fm.subpathsOfDirectory(atPath: unpackedDir.path)
        for relative in subpaths {
            if relative.isEmpty { continue }
            let sourceURL = unpackedDir.appendingPathComponent(relative)
            let destination = normalizedRoot.appendingPathComponent(relative)
            let values = try sourceURL.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
            if values.isDirectory == true && values.isSymbolicLink != true {
                try fm.createDirectory(at: destination, withIntermediateDirectories: true)
                continue
            }

            let isConfig = relative.lowercased().hasPrefix("bepinex/config/")
            if isConfig && fm.fileExists(atPath: destination.path) {
                continue
            }

            try fm.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
            if fm.fileExists(atPath: destination.path) {
                try fm.removeItem(at: destination)
            }
            try fm.copyItem(at: sourceURL, to: destination)
        }
    }

    /// Rewrites `executable_name="..."` in `run_bepinex.sh` to target `Cuphead.app` and marks it executable.
    static func configureRunBepInExScript(in cupheadDir: URL) throws {
        let scriptURL = cupheadDir.appendingPathComponent("run_bepinex.sh")
        guard let content = try? String(contentsOf: scriptURL, encoding: .utf8) else {
            throw LauncherError.processFailed("BepInEx archive did not contain run_bepinex.sh.")
        }

        let pattern = #"^executable_name=".*""#
        let regex = try NSRegularExpression(pattern: pattern, options: [.anchorsMatchLines])
        let range = NSRange(content.startIndex..<content.endIndex, in: content)
        let matches = regex.numberOfMatches(in: content, options: [], range: range)
        guard matches > 0 else {
            throw LauncherError.processFailed("Could not configure executable_name inside run_bepinex.sh.")
        }

        let updated = regex.stringByReplacingMatches(
            in: content,
            options: [],
            range: range,
            withTemplate: #"executable_name="Cuphead.app""#
        )
        try updated.write(to: scriptURL, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: scriptURL.path)
    }

    private static func clearQuarantineAttributes(in cupheadDir: URL) {
        let targets = [
            cupheadDir.appendingPathComponent("run_bepinex.sh").path,
            cupheadDir.appendingPathComponent("libdoorstop.dylib").path,
            cupheadDir.appendingPathComponent("BepInEx").path
        ]
        for path in targets where FileManager.default.fileExists(atPath: path) {
            _ = try? runCommand("/usr/bin/xattr", arguments: ["-dr", "com.apple.quarantine", path])
        }
    }

    @discardableResult
    private static func runCommand(_ executable: String, arguments: [String]) throws -> String {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: executable)
        process.arguments = arguments

        let stdout = Pipe()
        let stderr = Pipe()
        process.standardOutput = stdout
        process.standardError = stderr

        try process.run()
        process.waitUntilExit()

        let outData = stdout.fileHandleForReading.readDataToEndOfFile()
        let errData = stderr.fileHandleForReading.readDataToEndOfFile()
        guard process.terminationStatus == 0 else {
            let errText = String(data: errData, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            throw LauncherError.processFailed(errText.isEmpty ? "\(executable) exited with code \(process.terminationStatus)." : errText)
        }
        return String(data: outData, encoding: .utf8) ?? ""
    }
}
