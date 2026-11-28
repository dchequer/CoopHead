import Foundation

/// Locates and validates the macOS Steam installation of Cuphead.
public enum SteamLibraryLocator {
    public static let cupheadAppId = "268910"

    /// Returns the default Steam Application Support folder for the current user.
    public static func defaultSteamRoot(homeDirectory: URL = FileManager.default.homeDirectoryForCurrentUser) -> URL {
        homeDirectory
            .appendingPathComponent("Library", isDirectory: true)
            .appendingPathComponent("Application Support", isDirectory: true)
            .appendingPathComponent("Steam", isDirectory: true)
    }

    /// Normalizes a user-selected URL so selecting `Cuphead.app` resolves to its parent game folder.
    public static func normalizeSelection(_ url: URL) -> URL {
        if url.lastPathComponent.caseInsensitiveCompare("Cuphead.app") == .orderedSame {
            return url.deletingLastPathComponent()
        }
        return url
    }

    /// Verifies that `directory` contains `Cuphead.app` with its managed Unity assemblies.
    public static func isValidCupheadDirectory(_ directory: URL?) -> Bool {
        guard let directory else { return false }
        var isDir: ObjCBool = false
        guard FileManager.default.fileExists(atPath: directory.path, isDirectory: &isDir), isDir.boolValue else {
            return false
        }
        let managedAsm = directory
            .appendingPathComponent("Cuphead.app", isDirectory: true)
            .appendingPathComponent("Contents", isDirectory: true)
            .appendingPathComponent("Resources", isDirectory: true)
            .appendingPathComponent("Data", isDirectory: true)
            .appendingPathComponent("Managed", isDirectory: true)
            .appendingPathComponent("Assembly-CSharp.dll")
        return FileManager.default.fileExists(atPath: managedAsm.path)
    }

    /// Searches Steam libraries (and common fallbacks) for a valid macOS Cuphead directory.
    public static func findCupheadDirectory(
        steamRoots: [URL]? = nil,
        environment: [String: String] = ProcessInfo.processInfo.environment
    ) -> URL? {
        if let override = environment["CupheadDir"], !override.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            let overrideURL = normalizeSelection(URL(fileURLWithPath: override))
            if isValidCupheadDirectory(overrideURL) {
                return overrideURL
            }
        }

        let roots = steamRoots ?? [defaultSteamRoot()]
        for steamRoot in roots {
            for library in libraryFolders(in: steamRoot) {
                let manifestPath = library
                    .appendingPathComponent("steamapps", isDirectory: true)
                    .appendingPathComponent("appmanifest_\(cupheadAppId).acf")
                if let acfText = try? String(contentsOf: manifestPath, encoding: .utf8),
                   let installDir = parseAcfValue(acfText, key: "installdir"),
                   !installDir.isEmpty {
                    let fromManifest = library
                        .appendingPathComponent("steamapps", isDirectory: true)
                        .appendingPathComponent("common", isDirectory: true)
                        .appendingPathComponent(installDir, isDirectory: true)
                    if isValidCupheadDirectory(fromManifest) {
                        return fromManifest
                    }
                }

                let defaultPath = library
                    .appendingPathComponent("steamapps", isDirectory: true)
                    .appendingPathComponent("common", isDirectory: true)
                    .appendingPathComponent("Cuphead", isDirectory: true)
                if isValidCupheadDirectory(defaultPath) {
                    return defaultPath
                }
            }
        }

        let fallbacks = [
            URL(fileURLWithPath: "/Applications/Cuphead", isDirectory: true)
        ]
        for fallback in fallbacks where isValidCupheadDirectory(fallback) {
            return fallback
        }

        return nil
    }

    /// Returns the root Steam library plus every additional library listed in `libraryfolders.vdf`.
    public static func libraryFolders(in steamRoot: URL) -> [URL] {
        var libraries: [URL] = [steamRoot.standardizedFileURL]
        var seen = Set([steamRoot.standardizedFileURL.path.lowercased()])

        let vdfURL = steamRoot
            .appendingPathComponent("steamapps", isDirectory: true)
            .appendingPathComponent("libraryfolders.vdf")
        guard let vdfContent = try? String(contentsOf: vdfURL, encoding: .utf8) else {
            return libraries
        }

        for rawPath in parseLibraryFoldersVdf(vdfContent) {
            let url = URL(fileURLWithPath: rawPath, isDirectory: true).standardizedFileURL
            if seen.insert(url.path.lowercased()).inserted {
                libraries.append(url)
            }
        }
        return libraries
    }

    /// Parses Steam's `libraryfolders.vdf` format for modern `"path"` entries and legacy numeric entries.
    public static func parseLibraryFoldersVdf(_ content: String) -> [String] {
        guard !content.isEmpty else { return [] }
        var results: [String] = []
        var seen = Set<String>()

        let patterns = [
            #""path"\s+"([^"]+)""#,
            #"^\s*"\d+"\s+"((?:/|[A-Za-z]:)[^"]+)""#
        ]

        for (index, pattern) in patterns.enumerated() {
            let options: NSRegularExpression.Options = index == 0 ? [.caseInsensitive] : [.anchorsMatchLines]
            guard let regex = try? NSRegularExpression(pattern: pattern, options: options) else { continue }
            let range = NSRange(content.startIndex..<content.endIndex, in: content)
            for match in regex.matches(in: content, options: [], range: range) {
                guard let groupRange = Range(match.range(at: 1), in: content) else { continue }
                let unescaped = String(content[groupRange]).replacingOccurrences(of: #"\\"#, with: #"\"#)
                if !unescaped.trimmingCharacters(in: .whitespaces).isEmpty,
                   seen.insert(unescaped).inserted {
                    results.append(unescaped)
                }
            }
        }
        return results
    }

    /// Extracts a quoted value for `key` from a Valve ACF manifest.
    public static func parseAcfValue(_ content: String, key: String) -> String? {
        guard !content.isEmpty, !key.isEmpty else { return nil }
        let escapedKey = NSRegularExpression.escapedPattern(for: key)
        let pattern = #""\#(escapedKey)"\s+"([^"]+)""#
        guard let regex = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]) else {
            return nil
        }
        let range = NSRange(content.startIndex..<content.endIndex, in: content)
        guard let match = regex.firstMatch(in: content, options: [], range: range),
              let valueRange = Range(match.range(at: 1), in: content) else {
            return nil
        }
        return String(content[valueRange]).replacingOccurrences(of: #"\\"#, with: #"\"#)
    }

    /// Formats a file path with `~` contraction for clean UI display.
    public static func displayPath(_ url: URL, homeDirectory: URL = FileManager.default.homeDirectoryForCurrentUser) -> String {
        let homePath = homeDirectory.standardizedFileURL.path
        let targetPath = url.standardizedFileURL.path
        if targetPath == homePath {
            return "~"
        }
        if targetPath.hasPrefix(homePath + "/") {
            return "~" + targetPath.dropFirst(homePath.count)
        }
        return targetPath
    }
}
