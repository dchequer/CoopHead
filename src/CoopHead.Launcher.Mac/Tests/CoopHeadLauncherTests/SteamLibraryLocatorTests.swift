import CoopHeadLauncherCore
import Foundation

enum SteamLibraryLocatorTests {
    static let allTests: [(String, () async throws -> Void)] = [
        ("SteamLibraryLocator.parseLibraryFoldersVdf", testParseLibraryFoldersVdf),
        ("SteamLibraryLocator.parseAcfValue", testParseAcfValue),
        ("SteamLibraryLocator.normalizeSelection", testNormalizeSelection),
        ("SteamLibraryLocator.findCupheadViaLibraryVdf", testFindCupheadViaLibraryVdf),
        ("SteamLibraryLocator.displayPath", testDisplayPath)
    ]

    static func testParseLibraryFoldersVdf() throws {
        let vdf = """
        "libraryfolders"
        {
            "0"
            {
                "path"        "/Users/alice/Library/Application Support/Steam"
            }
            "1"
            {
                "path"        "/Volumes/Games/SteamLibrary"
                "apps"
                {
                    "268910"        "5792271770"
                }
            }
        }
        """

        let paths = SteamLibraryLocator.parseLibraryFoldersVdf(vdf)
        try TestAssert.equal(paths, [
            "/Users/alice/Library/Application Support/Steam",
            "/Volumes/Games/SteamLibrary"
        ])
    }

    static func testParseAcfValue() throws {
        let acf = """
        "AppState"
        {
            "appid"        "268910"
            "installdir"   "Cuphead"
        }
        """

        try TestAssert.equal(SteamLibraryLocator.parseAcfValue(acf, key: "installdir"), "Cuphead")
        try TestAssert.equal(SteamLibraryLocator.parseAcfValue(acf, key: "missing"), nil)
    }

    static func testNormalizeSelection() throws {
        let parent = URL(fileURLWithPath: "/Games/Cuphead", isDirectory: true)
        let bundle = parent.appendingPathComponent("Cuphead.app", isDirectory: true)
        try TestAssert.equal(SteamLibraryLocator.normalizeSelection(bundle), parent)
        try TestAssert.equal(SteamLibraryLocator.normalizeSelection(parent), parent)
    }

    static func testFindCupheadViaLibraryVdf() throws {
        let tempRoot = FileManager.default.temporaryDirectory
            .appendingPathComponent("CoopHeadLocatorTest-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: tempRoot) }

        let steamRoot = tempRoot.appendingPathComponent("Steam", isDirectory: true)
        let secondaryLib = tempRoot.appendingPathComponent("ExternalSteam", isDirectory: true)
        let cupheadDir = secondaryLib.appendingPathComponent("steamapps/common/CupheadCustom", isDirectory: true)
        let managedDir = cupheadDir.appendingPathComponent("Cuphead.app/Contents/Resources/Data/Managed", isDirectory: true)

        try FileManager.default.createDirectory(at: steamRoot.appendingPathComponent("steamapps"), withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: secondaryLib.appendingPathComponent("steamapps"), withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: managedDir, withIntermediateDirectories: true)
        try Data([1, 2, 3]).write(to: managedDir.appendingPathComponent("Assembly-CSharp.dll"))

        let vdf = """
        "libraryfolders"
        {
            "0" { "path" "\(steamRoot.path)" }
            "1" { "path" "\(secondaryLib.path)" }
        }
        """
        try vdf.write(to: steamRoot.appendingPathComponent("steamapps/libraryfolders.vdf"), atomically: true, encoding: .utf8)

        let acf = """
        "AppState"
        {
            "appid" "268910"
            "installdir" "CupheadCustom"
        }
        """
        try acf.write(to: secondaryLib.appendingPathComponent("steamapps/appmanifest_268910.acf"), atomically: true, encoding: .utf8)

        let found = SteamLibraryLocator.findCupheadDirectory(steamRoots: [steamRoot], environment: [:])
        try TestAssert.equal(found?.standardizedFileURL, cupheadDir.standardizedFileURL)
    }

    static func testDisplayPath() throws {
        let home = URL(fileURLWithPath: "/Users/mugman", isDirectory: true)
        let target = URL(fileURLWithPath: "/Users/mugman/Library/Application Support/Steam", isDirectory: true)
        try TestAssert.equal(SteamLibraryLocator.displayPath(target, homeDirectory: home), "~/Library/Application Support/Steam")
    }
}
