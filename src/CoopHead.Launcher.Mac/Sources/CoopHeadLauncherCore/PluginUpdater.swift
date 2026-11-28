import CryptoKit
import Foundation

/// Minimal async HTTP transport abstraction so network fetches can be unit-tested offline.
public protocol HTTPTransport: Sendable {
    func fetchData(from url: URL) async throws -> (Data, HTTPURLResponse)
}

/// Default `URLSession`-backed HTTP transport.
public final class URLSessionHTTPTransport: HTTPTransport {
    private let session: URLSession

    public init(timeoutSeconds: TimeInterval = 45) {
        let config = URLSessionConfiguration.default
        config.timeoutIntervalForRequest = timeoutSeconds
        config.timeoutIntervalForResource = timeoutSeconds * 3
        config.httpAdditionalHeaders = ["User-Agent": "CoopHeadLauncher-macOS"]
        self.session = URLSession(configuration: config)
    }

    public func fetchData(from url: URL) async throws -> (Data, HTTPURLResponse) {
        let (data, response) = try await session.data(from: url)
        guard let http = response as? HTTPURLResponse else {
            throw LauncherError.networkFailure("Invalid server response for \(url.lastPathComponent).")
        }
        return (data, http)
    }
}

/// Fetches, parses, and verifies CoopHead plugin releases and BepInEx macOS Universal archives.
public final class PluginUpdater: Sendable {
    public static let manifestFileName = "coophead-manifest.json"
    public static let defaultReleasesBaseURL = URL(string: "https://github.com/dchequer/CoopHead/releases")!
    public static let requiredFiles = ["CoopHead.Plugin.dll", "CoopHead.Core.dll"]

    public static let bepInExVersion = "5.4.23.6"
    public static let bepInExArchiveName = "BepInEx_macos_universal_5.4.23.6.zip"
    public static let bepInExDownloadURL = URL(
        string: "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_macos_universal_5.4.23.6.zip"
    )!
    public static let bepInExExpectedSha256 = "2e711e21f6570da964fce4654b1976500dbe043f61778bce0008500078564638"

    private let transport: HTTPTransport
    private let releasesBaseURL: URL

    public init(
        transport: HTTPTransport = URLSessionHTTPTransport(),
        releasesBaseURL: URL = PluginUpdater.defaultReleasesBaseURL
    ) {
        self.transport = transport
        self.releasesBaseURL = releasesBaseURL
    }

    /// Fetches and validates the latest `coophead-manifest.json` from GitHub Releases.
    public func fetchLatestManifest() async throws -> UpdateManifest {
        let url = releasesBaseURL
            .appendingPathComponent("latest")
            .appendingPathComponent("download")
            .appendingPathComponent(Self.manifestFileName)
        let (data, response) = try await transport.fetchData(from: url)
        guard (200...299).contains(response.statusCode) else {
            throw LauncherError.networkFailure("No published CoopHead update found (HTTP \(response.statusCode)).")
        }
        return try Self.parseManifest(data)
    }

    /// Downloads every file declared in `manifest` and verifies byte size and SHA-256 hash.
    public func downloadPluginFiles(
        for manifest: UpdateManifest,
        onProgress: (@Sendable (Int, String) -> Void)? = nil
    ) async throws -> [String: Data] {
        var result: [String: Data] = [:]
        for (index, file) in manifest.files.enumerated() {
            onProgress?(index, "Downloading \(file.name)...")
            let url = releasesBaseURL
                .appendingPathComponent("download")
                .appendingPathComponent(manifest.tag)
                .appendingPathComponent(file.name)
            let (data, response) = try await transport.fetchData(from: url)
            guard (200...299).contains(response.statusCode) else {
                throw LauncherError.networkFailure("Failed to download \(file.name) (HTTP \(response.statusCode)).")
            }
            if file.size > 0 && Int64(data.count) != file.size {
                throw LauncherError.sizeMismatch(file: file.name, expected: file.size, actual: Int64(data.count))
            }
            let actualHash = Self.computeSha256(data)
            guard actualHash.caseInsensitiveCompare(file.sha256) == .orderedSame else {
                throw LauncherError.checksumMismatch(file: file.name)
            }
            result[file.name] = data
        }
        return result
    }

    /// Downloads the official macOS Universal BepInEx archive on demand and verifies its SHA-256 digest.
    public func downloadAndVerifyBepInEx() async throws -> Data {
        let (data, response) = try await transport.fetchData(from: Self.bepInExDownloadURL)
        guard (200...299).contains(response.statusCode) else {
            throw LauncherError.networkFailure("Could not download BepInEx \(Self.bepInExVersion) (HTTP \(response.statusCode)).")
        }
        let actualHash = Self.computeSha256(data)
        guard actualHash.caseInsensitiveCompare(Self.bepInExExpectedSha256) == .orderedSame else {
            throw LauncherError.checksumMismatch(file: Self.bepInExArchiveName)
        }
        return data
    }

    /// Decodes and validates JSON bytes into an `UpdateManifest`.
    public static func parseManifest(_ data: Data) throws -> UpdateManifest {
        let decoder = makeDecoder()
        let manifest: UpdateManifest
        do {
            manifest = try decoder.decode(UpdateManifest.self, from: data)
        } catch {
            throw LauncherError.invalidManifest("Could not parse update manifest: \(error.localizedDescription)")
        }
        try validate(manifest)
        return manifest
    }

    /// Encodes `manifest` cleanly using `.NET`-compatible ISO-8601 timestamps.
    public static func serializeManifest(_ manifest: UpdateManifest) throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        encoder.dateEncodingStrategy = .custom { date, encoder in
            var container = encoder.singleValueContainer()
            let formatter = ISO8601DateFormatter()
            formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
            try container.encode(formatter.string(from: date))
        }
        return try encoder.encode(manifest)
    }

    /// Validates required manifest fields, SHA-256 formatting, and safe file names.
    public static func validate(_ manifest: UpdateManifest) throws {
        if manifest.version.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ||
           manifest.tag.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            throw LauncherError.invalidManifest("Update manifest is missing version or tag.")
        }
        if manifest.files.isEmpty {
            throw LauncherError.invalidManifest("Update manifest lists no files.")
        }
        for file in manifest.files {
            if !isSafeFileName(file.name) {
                throw LauncherError.invalidManifest("Unsafe file name in update manifest: \(file.name)")
            }
            if file.sha256.count != 64 || file.sha256.range(of: "^[0-9a-fA-F]{64}$", options: .regularExpression) == nil {
                throw LauncherError.invalidManifest("Invalid SHA-256 for \(file.name).")
            }
        }
        for required in requiredFiles {
            if !manifest.files.contains(where: { $0.name.caseInsensitiveCompare(required) == .orderedSame }) {
                throw LauncherError.invalidManifest("Update manifest is missing required file \(required).")
            }
        }
    }

    /// Returns `true` when every manifest file exists on disk in `cupheadDir` with a matching SHA-256.
    public static func isInstalledUpToDate(in cupheadDir: URL, manifest: UpdateManifest) -> Bool {
        let pluginDir = ModInstaller.pluginDirectory(in: cupheadDir)
        for file in manifest.files {
            let fileURL = pluginDir.appendingPathComponent(file.name)
            guard let bytes = try? Data(contentsOf: fileURL) else {
                return false
            }
            if computeSha256(bytes).caseInsensitiveCompare(file.sha256) != .orderedSame {
                return false
            }
        }
        return true
    }

    public static func formatBuildLabel(_ manifest: UpdateManifest) -> String {
        trimBuildMetadata(manifest.version)
    }

    public static func trimBuildMetadata(_ version: String) -> String {
        guard !version.isEmpty else { return "" }
        if let plus = version.firstIndex(of: "+") {
            return String(version[..<plus])
        }
        return version
    }

    public static func computeSha256(_ data: Data) -> String {
        let digest = SHA256.hash(data: data)
        return digest.map { String(format: "%02x", $0) }.joined()
    }

    static func isSafeFileName(_ name: String) -> Bool {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, trimmed != ".", trimmed != ".." else { return false }
        guard !name.contains("/"), !name.contains("\\"), !name.contains("\0") else { return false }
        let ext = URL(fileURLWithPath: name).pathExtension.lowercased()
        return ext == "dll" || ext == "pdb" || ext == "json" || ext == "txt"
    }

    private static func makeDecoder() -> JSONDecoder {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .custom { decoder in
            let container = try decoder.singleValueContainer()
            let str = try container.decode(String.self)
            let withFraction = ISO8601DateFormatter()
            withFraction.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
            if let date = withFraction.date(from: str) {
                return date
            }
            let standard = ISO8601DateFormatter()
            standard.formatOptions = [.withInternetDateTime]
            if let date = standard.date(from: str) {
                return date
            }
            throw DecodingError.dataCorruptedError(in: container, debugDescription: "Invalid ISO8601 date: \(str)")
        }
        return decoder
    }
}
