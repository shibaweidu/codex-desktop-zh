import Foundation
import XCTest
@testable import CodexZhLauncherMac

final class MacFirstInstallTests: XCTestCase {
    private var root: URL!
    private var applications: URL { root.appendingPathComponent("Applications") }
    private var image: URL { root.appendingPathComponent("download.dmg") }
    private var target: URL { applications.appendingPathComponent("Codex.app") }
    private let fixtureHash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"

    override func setUpWithError() throws {
        root = FileManager.default.temporaryDirectory.resolvingSymlinksInPath()
            .appendingPathComponent("Codex-first-install-test-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: false)
        try Data("abc".utf8).write(to: image)
    }

    override func tearDownWithError() throws { try FileManager.default.removeItem(at: root) }

    private func plan(architecture: String = "arm64") -> MacDownloadPlan {
        MacDownloadPlan(version: "26.1.2", packageVersion: "42", architecture: architecture,
            url: URL(string: "https://codexapp.agentsmirror.com/latest/mac-arm64")!, length: 3, sha256: fixtureHash,
            archiveURL: URL(string: "https://codexapp.agentsmirror.com/latest/mac/arm64/Codex.zip")!, archiveName: "Codex.zip",
            archiveLength: 3, archiveSHA256: fixtureHash, bundleIdentifier: "com.openai.codex", teamIdentifier: "2DC432GLL2")
    }

    private func fixture(_ app: URL, version: String = "26.1.2") throws {
        let binary = app.appendingPathComponent("Contents/MacOS/Codex")
        try FileManager.default.createDirectory(at: binary.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data("#!/bin/sh\nexit 0\n".utf8).write(to: binary)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: binary.path)
        let info = ["CFBundleIdentifier": "com.openai.codex", "CFBundleExecutable": "Codex",
                    "CFBundleShortVersionString": version, "CFBundleVersion": "42"]
        try PropertyListSerialization.data(fromPropertyList: info, format: .xml, options: 0)
            .write(to: app.appendingPathComponent("Contents/Info.plist"))
    }

    /// Substitute only OS image-mount, copy and signature boundaries. Real fixture
    /// bytes, hashing, paths, cancellation, publication and discovery remain in use.
    private func system() -> MacFirstInstall.System {
        var os = MacFirstInstall.System()
        os.mount = { [self] _, point in try fixture(point.appendingPathComponent("Codex.app")) }
        os.detach = { _ in }
        os.verify = { app, expected in
            let installed = try CodexDiscovery().buildInstall(bundleURL: app, kind: "fixture")
            guard installed.bundleIdentifier == expected.bundleIdentifier, installed.version == expected.version,
                  installed.buildVersion == expected.packageVersion else { throw WorkspaceServiceError.invalid("Fixture identity mismatch") }
        }
        os.copy = { try FileManager.default.copyItem(at: $0, to: $1) }
        os.markDownloaded = { _ in }
        return os
    }

    private func noStagingRemains() throws -> Bool {
        guard FileManager.default.fileExists(atPath: applications.path) else { return true }
        return try FileManager.default.contentsOfDirectory(atPath: applications.path).allSatisfy { !$0.hasPrefix(".Codex-install-") }
    }

    func testFreshInstallPublishesDiscoverableAppAndKeepsDownload() throws {
        let result = try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { false }, system: system())
        XCTAssertEqual(result.bundleURL, target)
        XCTAssertTrue(result.isValid)
        XCTAssertEqual(try CodexDiscovery().buildInstall(bundleURL: target, kind: "test").version, "26.1.2")
        XCTAssertEqual(try Data(contentsOf: image), Data("abc".utf8))
        XCTAssertTrue(try noStagingRemains())
    }

    func testOtherInstalledCopyPreventsFirstInstall() throws {
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { true }, system: system()))
        XCTAssertFalse(FileManager.default.fileExists(atPath: target.path))
    }

    func testConcurrentInstallIsNeverReplaced() throws {
        var os = system()
        os.copy = { [self] source, destination in
            try FileManager.default.copyItem(at: source, to: destination)
            try fixture(target, version: "99.0.0")
        }
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { false }, system: os))
        XCTAssertEqual(try CodexDiscovery().buildInstall(bundleURL: target, kind: "test").version, "99.0.0")
        XCTAssertTrue(try noStagingRemains())
    }

    func testHashFailureLeavesTargetUntouched() throws {
        try Data("xyz".utf8).write(to: image)
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { false }, system: system()))
        XCTAssertFalse(FileManager.default.fileExists(atPath: target.path))
        XCTAssertTrue(try noStagingRemains())
    }

    func testSignatureFailurePreservesCacheForRetry() throws {
        var os = system()
        os.verify = { _, _ in throw WorkspaceServiceError.invalid("Signature rejected") }
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { false }, system: os))
        XCTAssertFalse(FileManager.default.fileExists(atPath: target.path))
        XCTAssertTrue(try noStagingRemains())
        XCTAssertTrue(try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { false }, system: system()).isValid)
    }

    func testInvalidArchitectureIsRejectedBeforeMount() throws {
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(architecture: "ppc"), applications: applications, hasExisting: { false }, system: system()))
        XCTAssertFalse(FileManager.default.fileExists(atPath: applications.path))
    }

    func testArchitectureMismatchDoesNotPublish() throws {
        var os = system()
        os.verify = { _, _ in throw WorkspaceServiceError.invalid("Architecture mismatch") }
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(architecture: "x64"), applications: applications, hasExisting: { false }, system: os))
        XCTAssertFalse(FileManager.default.fileExists(atPath: target.path))
    }

    func testCopyFailureRemovesPartialStaging() throws {
        var os = system()
        os.copy = { _, destination in
            try FileManager.default.createDirectory(at: destination, withIntermediateDirectories: false)
            throw WorkspaceServiceError.invalid("Disk full")
        }
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { false }, system: os))
        XCTAssertTrue(try noStagingRemains())
        XCTAssertFalse(FileManager.default.fileExists(atPath: target.path))
    }

    func testExistingBrokenLinkIsNotReplaced() throws {
        try FileManager.default.createDirectory(at: applications, withIntermediateDirectories: true)
        try FileManager.default.createSymbolicLink(at: target, withDestinationURL: root.appendingPathComponent("missing.app"))
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { false }, system: system()))
        XCTAssertEqual(try FileManager.default.destinationOfSymbolicLink(atPath: target.path), root.appendingPathComponent("missing.app").path)
    }

    func testSymlinkedApplicationsDirectoryIsRejected() throws {
        let outside = root.appendingPathComponent("outside")
        try FileManager.default.createDirectory(at: outside, withIntermediateDirectories: false)
        try FileManager.default.createSymbolicLink(at: applications, withDestinationURL: outside)
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { false }, system: system()))
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: outside.path), [])
    }

    func testEscapingBundleSymlinkIsRejected() throws {
        var os = system()
        os.mount = { [self] _, point in
            let app = point.appendingPathComponent("Codex.app")
            try fixture(app)
            try FileManager.default.createSymbolicLink(at: app.appendingPathComponent("escape"), withDestinationURL: root)
        }
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { false }, system: os))
        XCTAssertFalse(FileManager.default.fileExists(atPath: target.path))
        XCTAssertTrue(try noStagingRemains())
    }

    func testDetachFailureDoesNotPublishOrRecurseIntoMountedImage() throws {
        var os = system()
        os.detach = { _ in throw WorkspaceServiceError.invalid("Image busy") }
        XCTAssertThrowsError(try MacFirstInstall.install(image: image, plan: plan(), applications: applications, hasExisting: { false }, system: os))
        XCTAssertFalse(FileManager.default.fileExists(atPath: target.path))
        XCTAssertFalse(try noStagingRemains()) // a fake mount is safe for tearDown; a real busy mount must remain intact
    }

    func testCancelledTaskDoesNotStartInstall() async throws {
        let outcome = await Task { () -> Bool in
            withUnsafeCurrentTask { $0?.cancel() }
            do {
                _ = try MacFirstInstall.install(image: self.image, plan: self.plan(), applications: self.applications, hasExisting: { false }, system: self.system())
                return false
            } catch is CancellationError { return true }
            catch { return false }
        }.value
        XCTAssertTrue(outcome)
        XCTAssertFalse(FileManager.default.fileExists(atPath: target.path))
        XCTAssertEqual(try Data(contentsOf: image), Data("abc".utf8))
    }

    func testProductionSignatureCheckRejectsUnsignedFixture() throws {
        try fixture(target)
        let os = MacFirstInstall.System()
        XCTAssertThrowsError(try os.verify(target, plan()))
    }
}
