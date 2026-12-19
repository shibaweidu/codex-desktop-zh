import Foundation
import XCTest
@testable import CodexZhLauncherMac

final class MacInstallRequestTests: XCTestCase {
    private func installed(_ path: String = "/Applications/Codex.app", version: String = "26.1.2") -> CodexInstall {
        let url = URL(fileURLWithPath: path)
        return CodexInstall(kind: "test", displayName: "Codex", version: version, bundleURL: url,
            executableURL: url.appendingPathComponent("Contents/MacOS/Codex"), bundleIdentifier: "com.openai.codex", buildVersion: "42")
    }

    func testFirstInstallRefusesConcurrentInstall() throws {
        let request = MacInstallRequest(install: nil)
        XCTAssertTrue(request.isFirstInstall)
        XCTAssertNoThrow(try request.validate(current: nil))
        XCTAssertThrowsError(try request.validate(current: installed()))
    }

    func testUpdateCannotBecomeFreshInstallOrChangeTargets() throws {
        let request = MacInstallRequest(install: installed())
        XCTAssertFalse(request.isFirstInstall)
        XCTAssertNoThrow(try request.validate(current: installed(version: "26.1.3")))
        XCTAssertThrowsError(try request.validate(current: nil))
        XCTAssertThrowsError(try request.validate(current: installed("/Users/test/Applications/Codex.app")))
    }
}
