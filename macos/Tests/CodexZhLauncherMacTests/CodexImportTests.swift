import Foundation
import XCTest
@testable import CodexZhLauncherMac

final class CodexImportTests: XCTestCase {
    private let id = String(repeating: "ab", count: 16)

    private func payload(_ changes: [String: String] = [:]) throws -> String {
        let base = [
            "format": "codexzh-v1", "id": id, "name": "测试服务商", "apiKey": "sk-example",
            "endpoint": "https://example.test/provider/v1/v1/", "model": "gpt-6.1-sol", "transport": "websocket"
        ]
        let data = try JSONEncoder().encode(base.merging(changes) { _, new in new })
        return String(decoding: data, as: UTF8.self)
    }

    private func temporaryStore() throws -> CodexImportStore {
        let root = FileManager.default.temporaryDirectory.resolvingSymlinksInPath()
            .appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: false)
        addTeardownBlock { try? FileManager.default.removeItem(at: root) }
        return try CodexImportStore(home: root.path)
    }

    func testHandoffAndManualPaste() throws {
        let expected = "codexzh://v1/import?id=" + id
        XCTAssertEqual(CodexImport.requestID(try XCTUnwrap(URL(string: expected))), id)
        for invalid in [expected + "&other=1", expected + "#other", expected + "a",
                        "ccswitch://v1/import?id=" + id, "codexzh://v1/import?id=" + id.uppercased()] {
            XCTAssertNil(CodexImport.requestID(try XCTUnwrap(URL(string: invalid))))
        }
        let text = try payload()
        XCTAssertThrowsError(try CodexImport.fromClipboard(text, matching: String(repeating: "0", count: 32)))
        let imported = try CodexImport.fromClipboard(text, matching: id)
        XCTAssertEqual(imported.endpoint, "https://example.test/provider/v1")
        XCTAssertEqual(imported.transport, .websocket)
        XCTAssertEqual(try CodexImport.fromClipboard(text).name, "测试服务商")
        let local = try payload(["endpoint": "http://127.0.0.1:8080", "transport": "http"])
        XCTAssertEqual(try CodexImport.fromClipboard(local).endpoint, "http://127.0.0.1:8080/v1")
    }

    func testRejectsUnsafeOrMalformedImports() throws {
        for item in [
            ["endpoint": "http://example.test"], ["endpoint": "https://a@b.test"],
            ["endpoint": "https://example.test?token=x"], ["endpoint": "https://example.test#fragment"],
            ["endpoint": "https://example.test/v1/responses"], ["endpoint": "file:///tmp/something"],
            ["apiKey": "sk-test\nsecret"], ["apiKey": "sk-****"], ["model": "x\n[hooks]"],
            ["name": "x\nmodel = 1"], ["transport": "unknown"], ["format": "other"], ["id": "short"],
            ["config": "[other]"], ["usageScript": "ignored"]
        ] {
            let text = try payload(item)
            XCTAssertThrowsError(try CodexImport.fromClipboard(text))
        }
        XCTAssertThrowsError(try CodexImportStore(home: "relative"))
        XCTAssertThrowsError(try CodexImportStore(home: "/tmp/../config"))
    }

    func testRepeatedImportPreservesOtherSettingsAndCredentials() throws {
        let store = try temporaryStore()
        let unrelated = """
        instructions = '''
        [model_providers.codexzh]
        model = "string content"
        '''
        hooks = [
            "item#1", # comment
            "item#2",
        ]
        [model_providers.other]
        name = "Other"
        [profiles.work]
        model = "keep"
        """
        let initial = "model_provider = 'other'\nmodel = \"old\" # keep\n" + unrelated + "\n"
        let old = Data(initial.replacingOccurrences(of: "\n", with: "\r\n").utf8)
        try old.write(to: store.target)
        let login = store.directory.appendingPathComponent("auth.json")
        try Data("unchanged".utf8).write(to: login)
        let first = try CodexImport.fromClipboard(payload(["apiKey": "sk-\"example\\"]))
        let backup = try XCTUnwrap(store.save(first))
        XCTAssertEqual(try Data(contentsOf: backup), old)
        for file in [backup, store.target] {
            let attributes = try FileManager.default.attributesOfItem(atPath: file.path)
            XCTAssertEqual((attributes[.posixPermissions] as? NSNumber)?.intValue, 0o600)
        }
        let updated = try String(contentsOf: store.target, encoding: .utf8)
        XCTAssertTrue(updated.contains("model = \"gpt-6.1-sol\" # keep\r\n"))
        XCTAssertTrue(updated.contains(unrelated.replacingOccurrences(of: "\n", with: "\r\n")))
        XCTAssertTrue(updated.contains("experimental_bearer_token = \"sk-\\\"example\\\\\""))
        XCTAssertTrue(updated.contains("supports_websockets = true"))
        XCTAssertNil(try store.save(first))
        let second = try CodexImport.fromClipboard(payload(["apiKey": "sk-updated", "transport": "http"]))
        _ = try store.save(second)
        let final = try String(contentsOf: store.target, encoding: .utf8)
        XCTAssertTrue(final.contains("supports_websockets = false"))
        XCTAssertTrue(final.contains("experimental_bearer_token = \"sk-updated\""))
        XCTAssertEqual(final.components(separatedBy: "# Managed by Codex Zh").count, 2)
        XCTAssertEqual(try Data(contentsOf: login), Data("unchanged".utf8))
    }

    func testNewHomeAndRefusalToOverwriteUnmanagedProvider() throws {
        let root = try temporaryStore()
        let store = try CodexImportStore(home: root.directory.appendingPathComponent("new").path)
        let value = try CodexImport.fromClipboard(payload())
        XCTAssertNil(try store.save(value))
        XCTAssertTrue(try String(contentsOf: store.target, encoding: .utf8).contains("model_provider = \"codexzh\""))
        for input in ["[model_providers.codexzh]\nname = 'manual'", "[model_providers]\ncodexzh = {}",
                      "[model_providers.codexzh] # Managed by Codex Zh\nunknown = true", "bad = \"unterminated"] {
            let data = Data(input.utf8)
            try data.write(to: store.target)
            XCTAssertThrowsError(try store.save(value))
            XCTAssertEqual(try Data(contentsOf: store.target), data)
        }
        try FileManager.default.createSymbolicLink(at: root.target, withDestinationURL: store.target)
        XCTAssertThrowsError(try root.save(value))
    }
}
