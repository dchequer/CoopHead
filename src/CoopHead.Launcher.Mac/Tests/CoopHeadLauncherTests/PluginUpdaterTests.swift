import CoopHeadLauncherCore
import Foundation

private final class MockHTTPTransport: HTTPTransport, @unchecked Sendable {
    var responses: [String: (Int, Data)] = [:]

    func fetchData(from url: URL) async throws -> (Data, HTTPURLResponse) {
        let key = url.absoluteString
        let (status, data) = responses[key] ?? (404, Data())
        let response = HTTPURLResponse(url: url, statusCode: status, httpVersion: nil, headerFields: nil)!
        return (data, response)
    }
}

enum PluginUpdaterTests {
    static let allTests: [(String, () async throws -> Void)] = [
        ("PluginUpdater.parseDotNetManifest", testParseDotNetManifest),
        ("PluginUpdater.validateRejectsUnsafeManifests", testValidateRejectsUnsafeManifests),
        ("PluginUpdater.downloadAndVerifyPluginFiles", testDownloadAndVerifyPluginFiles),
        ("PluginUpdater.downloadBepInExRejectsBadHash", testDownloadBepInExRejectsBadHash),
        ("PluginUpdater.trimBuildMetadata", testTrimBuildMetadata)
    ]

    static func testParseDotNetManifest() throws {
        let pluginBytes = Data("plugin".utf8)
        let coreBytes = Data("core".utf8)
        let json = """
        {
          "version": "0.1.3",
          "tag": "v0.1.3",
          "commit": "d3999d6",
          "publishedUtc": "2026-11-28T02:02:00.1234567Z",
          "files": [
            { "name": "CoopHead.Plugin.dll", "sha256": "\(PluginUpdater.computeSha256(pluginBytes))", "size": \(pluginBytes.count) },
            { "name": "CoopHead.Core.dll", "sha256": "\(PluginUpdater.computeSha256(coreBytes))", "size": \(coreBytes.count) }
          ]
        }
        """

        let manifest = try PluginUpdater.parseManifest(Data(json.utf8))
        try TestAssert.equal(manifest.version, "0.1.3")
        try TestAssert.equal(manifest.tag, "v0.1.3")
        try TestAssert.expect(manifest.publishedUtc != nil, "publishedUtc should decode")
        try TestAssert.equal(manifest.files.count, 2)
    }

    static func testValidateRejectsUnsafeManifests() throws {
        let validHash = PluginUpdater.computeSha256(Data("abc".utf8))
        let missingCore = UpdateManifest(
            version: "0.1.3",
            tag: "v0.1.3",
            files: [UpdateFile(name: "CoopHead.Plugin.dll", sha256: validHash, size: 3)]
        )
        try TestAssert.throwsError({
            try PluginUpdater.validate(missingCore)
        })

        let traversal = UpdateManifest(
            version: "0.1.3",
            tag: "v0.1.3",
            files: [
                UpdateFile(name: "CoopHead.Plugin.dll", sha256: validHash, size: 3),
                UpdateFile(name: "CoopHead.Core.dll", sha256: validHash, size: 3),
                UpdateFile(name: "../evil.dll", sha256: validHash, size: 3)
            ]
        )
        try TestAssert.throwsError({
            try PluginUpdater.validate(traversal)
        })
    }

    static func testDownloadAndVerifyPluginFiles() async throws {
        let pluginBytes = Data("plugin-ok".utf8)
        let coreBytes = Data("core-ok".utf8)
        let manifest = UpdateManifest(
            version: "0.1.4",
            tag: "v0.1.4",
            files: [
                UpdateFile(name: "CoopHead.Plugin.dll", sha256: PluginUpdater.computeSha256(pluginBytes), size: Int64(pluginBytes.count)),
                UpdateFile(name: "CoopHead.Core.dll", sha256: PluginUpdater.computeSha256(coreBytes), size: Int64(coreBytes.count))
            ]
        )

        let transport = MockHTTPTransport()
        transport.responses["https://github.com/dchequer/CoopHead/releases/download/v0.1.4/CoopHead.Plugin.dll"] = (200, pluginBytes)
        transport.responses["https://github.com/dchequer/CoopHead/releases/download/v0.1.4/CoopHead.Core.dll"] = (200, coreBytes)

        let updater = PluginUpdater(transport: transport)
        let downloaded = try await updater.downloadPluginFiles(for: manifest)
        try TestAssert.equal(downloaded["CoopHead.Plugin.dll"], pluginBytes)
        try TestAssert.equal(downloaded["CoopHead.Core.dll"], coreBytes)

        transport.responses["https://github.com/dchequer/CoopHead/releases/download/v0.1.4/CoopHead.Core.dll"] = (200, Data("core-NO".utf8))
        try await TestAssert.throwsSpecificAsync(LauncherError.checksumMismatch(file: "CoopHead.Core.dll")) {
            _ = try await updater.downloadPluginFiles(for: manifest)
        }
    }

    static func testDownloadBepInExRejectsBadHash() async throws {
        let transport = MockHTTPTransport()
        transport.responses[PluginUpdater.bepInExDownloadURL.absoluteString] = (200, Data("corrupt-zip".utf8))
        let updater = PluginUpdater(transport: transport)

        try await TestAssert.throwsSpecificAsync(LauncherError.checksumMismatch(file: PluginUpdater.bepInExArchiveName)) {
            _ = try await updater.downloadAndVerifyBepInEx()
        }
    }

    static func testTrimBuildMetadata() throws {
        try TestAssert.equal(PluginUpdater.trimBuildMetadata("0.1.1+20261128.0202.9592879"), "0.1.1")
        try TestAssert.equal(PluginUpdater.trimBuildMetadata("0.1.3"), "0.1.3")
    }
}
