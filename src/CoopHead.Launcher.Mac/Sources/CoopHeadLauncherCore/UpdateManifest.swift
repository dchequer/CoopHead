import Foundation

/// Describes a published CoopHead plugin release (`coophead-manifest.json`).
public struct UpdateManifest: Codable, Sendable, Equatable {
    public var version: String
    public var tag: String
    public var commit: String
    public var publishedUtc: Date?
    public var files: [UpdateFile]

    public init(
        version: String,
        tag: String,
        commit: String = "",
        publishedUtc: Date? = nil,
        files: [UpdateFile] = []
    ) {
        self.version = version
        self.tag = tag
        self.commit = commit
        self.publishedUtc = publishedUtc
        self.files = files
    }
}

/// One downloadable plugin file inside an `UpdateManifest`.
public struct UpdateFile: Codable, Sendable, Equatable {
    public var name: String
    public var sha256: String
    public var size: Int64

    public init(name: String, sha256: String, size: Int64 = 0) {
        self.name = name
        self.sha256 = sha256
        self.size = size
    }
}

/// Snapshot of Cuphead, BepInEx, and CoopHead installation state for a directory.
public struct InstallStatus: Sendable, Equatable {
    public var isValidGameDirectory: Bool
    public var isBepInExInstalled: Bool
    public var isCoopHeadInstalled: Bool
    public var isGameRunning: Bool
    public var installedPluginVersion: String
    public var installedManifest: UpdateManifest?

    public init(
        isValidGameDirectory: Bool = false,
        isBepInExInstalled: Bool = false,
        isCoopHeadInstalled: Bool = false,
        isGameRunning: Bool = false,
        installedPluginVersion: String = "",
        installedManifest: UpdateManifest? = nil
    ) {
        self.isValidGameDirectory = isValidGameDirectory
        self.isBepInExInstalled = isBepInExInstalled
        self.isCoopHeadInstalled = isCoopHeadInstalled
        self.isGameRunning = isGameRunning
        self.installedPluginVersion = installedPluginVersion
        self.installedManifest = installedManifest
    }
}

/// Typed errors surfaced cleanly in the launcher UI.
public enum LauncherError: LocalizedError, Equatable {
    case invalidGameDirectory
    case gameIsRunning
    case networkFailure(String)
    case invalidManifest(String)
    case checksumMismatch(file: String)
    case sizeMismatch(file: String, expected: Int64, actual: Int64)
    case missingPayload(String)
    case unsafeArchiveEntry(String)
    case processFailed(String)

    public var errorDescription: String? {
        switch self {
        case .invalidGameDirectory:
            return "Selected folder is not a valid macOS Cuphead installation."
        case .gameIsRunning:
            return "Cuphead is currently running. Close the game first."
        case .networkFailure(let detail):
            return detail
        case .invalidManifest(let detail):
            return detail
        case .checksumMismatch(let file):
            return "\(file): SHA-256 verification failed. The download may be corrupt or tampered with."
        case .sizeMismatch(let file, let expected, let actual):
            return "\(file): size mismatch (expected \(expected) bytes, got \(actual))."
        case .missingPayload(let detail):
            return detail
        case .unsafeArchiveEntry(let entry):
            return "Unsafe archive entry path: \(entry)"
        case .processFailed(let detail):
            return detail
        }
    }
}
