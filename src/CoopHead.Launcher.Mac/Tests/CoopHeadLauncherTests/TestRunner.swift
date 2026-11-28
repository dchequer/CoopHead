import Foundation

struct TestFailure: Error, CustomStringConvertible {
    let description: String
}

enum TestAssert {
    static func expect(_ condition: @autoclosure () -> Bool, _ message: String = "Expectation failed", file: StaticString = #file, line: UInt = #line) throws {
        if !condition() {
            throw TestFailure(description: "\(file):\(line): \(message)")
        }
    }

    static func equal<T: Equatable>(_ actual: T, _ expected: T, _ message: String = "", file: StaticString = #file, line: UInt = #line) throws {
        if actual != expected {
            let prefix = message.isEmpty ? "" : "\(message) — "
            throw TestFailure(description: "\(file):\(line): \(prefix)expected \(expected), got \(actual)")
        }
    }

    static func throwsError<T>(_ block: () throws -> T, _ message: String = "Expected error", file: StaticString = #file, line: UInt = #line) throws {
        do {
            _ = try block()
            throw TestFailure(description: "\(file):\(line): \(message)")
        } catch is TestFailure {
            throw TestFailure(description: "\(file):\(line): \(message)")
        } catch {
            return
        }
    }

    static func throwsSpecificAsync<E: Error & Equatable>(
        _ expected: E,
        _ block: () async throws -> Void,
        file: StaticString = #file,
        line: UInt = #line
    ) async throws {
        do {
            try await block()
            throw TestFailure(description: "\(file):\(line): Expected error \(expected), succeeded instead")
        } catch let actual as E {
            if actual != expected {
                throw TestFailure(description: "\(file):\(line): Expected \(expected), got \(actual)")
            }
        } catch let failure as TestFailure {
            throw failure
        } catch {
            throw TestFailure(description: "\(file):\(line): Expected \(expected), got \(error)")
        }
    }
}

@main
struct CoopHeadLauncherTestRunner {
    static func main() async {
        var cases: [(String, () async throws -> Void)] = []
        cases.append(contentsOf: SteamLibraryLocatorTests.allTests)
        cases.append(contentsOf: PluginUpdaterTests.allTests)
        cases.append(contentsOf: ModInstallerTests.allTests)

        var passed = 0
        var failed = 0
        for (name, body) in cases {
            do {
                try await body()
                print("PASS  \(name)")
                passed += 1
            } catch {
                fputs("FAIL  \(name): \(error)\n", stderr)
                failed += 1
            }
        }

        print("CoopHeadLauncherTests: \(passed) passed, \(failed) failed (\(cases.count) total)")
        if failed > 0 {
            exit(1)
        }
    }
}
