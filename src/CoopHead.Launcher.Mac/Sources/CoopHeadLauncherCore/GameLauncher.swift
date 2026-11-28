import AppKit
import Foundation

/// Handles macOS process detection, Steam App ID setup, and launching Cuphead via `run_bepinex.sh`.
public enum GameLauncher {
    public static let githubURL = URL(string: "https://github.com/dchequer/CoopHead")!

    /// Checks whether Cuphead is currently running (scoped to `cupheadDir` when provided).
    public static func isCupheadRunning(in cupheadDir: URL? = nil) -> Bool {
        let apps = NSWorkspace.shared.runningApplications
        let normalizedDir = cupheadDir?.standardizedFileURL.path
        for app in apps {
            let bundlePath = app.bundleURL?.standardizedFileURL.path
            let execPath = app.executableURL?.standardizedFileURL.path
            let matchesName = app.localizedName?.caseInsensitiveCompare("Cuphead") == .orderedSame
                || app.bundleIdentifier?.lowercased().contains("cuphead") == true
                || bundlePath?.hasSuffix("/Cuphead.app") == true

            guard matchesName else { continue }
            guard let normalizedDir else { return true }
            if bundlePath?.hasPrefix(normalizedDir + "/") == true || execPath?.hasPrefix(normalizedDir + "/") == true {
                return true
            }
        }
        return false
    }

    public static func isSteamRunning() -> Bool {
        NSWorkspace.shared.runningApplications.contains {
            $0.bundleIdentifier == "com.valvesoftware.steam"
                || $0.localizedName?.caseInsensitiveCompare("Steam") == .orderedSame
        }
    }

    /// Ensures `steam_appid.txt` exists so direct `run_bepinex.sh` launches initialize Steamworks cleanly.
    public static func ensureSteamAppId(in cupheadDir: URL) throws {
        let appIdURL = cupheadDir.appendingPathComponent("steam_appid.txt")
        if !FileManager.default.fileExists(atPath: appIdURL.path) {
            try SteamLibraryLocator.cupheadAppId.write(to: appIdURL, atomically: true, encoding: .utf8)
        }
    }

    /// Launches a single modded Cuphead instance through BepInEx (`run_bepinex.sh`).
    public static func launchCuphead(in cupheadDir: URL) throws {
        try ensureSteamAppId(in: cupheadDir)
        try spawnBepInEx(in: cupheadDir, arguments: [])
    }

    /// Launches two local UDP instances for solo co-op testing (mirrors `scripts/macos/dev.sh twin`).
    public static func launchTwinTest(
        in cupheadDir: URL,
        swapRoles: Bool,
        hostPort: Int = 27055,
        guestPort: Int = 27056
    ) throws {
        try ensureSteamAppId(in: cupheadDir)
        let firstRole = swapRoles ? "guest" : "host"
        let secondRole = swapRoles ? "host" : "guest"

        try spawnBepInEx(in: cupheadDir, arguments: [
            "--coop-role=\(firstRole)",
            "--coop-input=gamepad",
            "--coop-host-port=\(hostPort)",
            "--coop-guest-port=\(guestPort)",
            "-screen-fullscreen", "0"
        ])

        try spawnBepInEx(in: cupheadDir, arguments: [
            "--coop-role=\(secondRole)",
            "--coop-input=keyboard",
            "--coop-host-port=\(hostPort)",
            "--coop-guest-port=\(guestPort)",
            "-screen-fullscreen", "0"
        ])
    }

    /// Returns the Steam Launch Options string for players who want Steam's Play button to invoke BepInEx.
    public static func steamLaunchOption(for cupheadDir: URL) -> String {
        let scriptPath = cupheadDir.appendingPathComponent("run_bepinex.sh").path
        return "\"\(scriptPath)\" %command%"
    }

    private static func spawnBepInEx(in cupheadDir: URL, arguments: [String]) throws {
        let scriptURL = cupheadDir.appendingPathComponent("run_bepinex.sh")
        guard FileManager.default.fileExists(atPath: scriptURL.path) else {
            throw LauncherError.missingPayload("run_bepinex.sh is missing. Click Repair to reinstall BepInEx.")
        }
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: scriptURL.path)

        let process = Process()
        process.currentDirectoryURL = cupheadDir
        process.executableURL = URL(fileURLWithPath: "/bin/bash")
        process.arguments = [scriptURL.path] + arguments
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
    }
}
