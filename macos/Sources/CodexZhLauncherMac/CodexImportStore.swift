import Darwin
import Foundation

/// Keep Codex's auth.json untouched. Only the explicitly managed provider and
/// the two top-level selection keys can be replaced.
struct CodexImportStore {
    let directory: URL
    var target: URL { directory.appendingPathComponent("config.toml") }

    init(home: String? = ProcessInfo.processInfo.environment["CODEX_HOME"]) throws {
        let path = home.flatMap { $0.isEmpty ? nil : $0 }
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".codex").path
        guard path.hasPrefix("/"), path != "/", !path.split(separator: "/").contains(".."),
              path.rangeOfCharacter(from: .controlCharacters) == nil else { throw CodexImportError.file }
        directory = URL(fileURLWithPath: path, isDirectory: true)
    }

    /// Called only after the user has approved the destination and provider.
    func save(_ input: CodexImport) throws -> URL? {
        let provider = try input.validated()
        let fm = FileManager.default
        guard directory.path == directory.resolvingSymlinksInPath().path else { throw CodexImportError.file }
        try fm.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        guard directory.path == directory.resolvingSymlinksInPath().path else { throw CodexImportError.file }

        let previous = try current()
        guard let text = String(data: previous ?? Data(), encoding: .utf8) else { throw CodexImportError.conflict }
        let updated = Data(try CodexToml.merging(provider, into: text).utf8)
        guard updated != previous else { return nil }

        let pending = directory.appendingPathComponent(".codexzh-\(UUID().uuidString).tmp")
        try writePrivate(updated, to: pending)
        defer { unlink(pending.path) }
        var backup: URL?
        if let previous {
            let copy = directory.appendingPathComponent("config.toml.codexzh-\(UUID().uuidString).bak")
            try writePrivate(previous, to: copy)
            backup = copy
        }
        guard try current() == previous else { throw CodexImportError.changed }
        let status = pending.path.withCString { source in
            target.path.withCString { destination in
                renamex_np(source, destination, previous == nil ? UInt32(RENAME_EXCL) : 0)
            }
        }
        guard status == 0 else { throw CodexImportError.file }
        return backup
    }

    private func current() throws -> Data? {
        let fd = open(target.path, O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC)
        if fd == -1 && errno == ENOENT { return nil }
        guard fd >= 0 else { throw CodexImportError.file }
        let file = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        defer { try? file.close() }
        var info = stat()
        guard fstat(fd, &info) == 0, info.st_mode & mode_t(S_IFMT) == mode_t(S_IFREG), info.st_nlink == 1,
              info.st_uid == geteuid(), info.st_size <= 4_194_304 else { throw CodexImportError.file }
        let content = try file.read(upToCount: 4_194_305) ?? Data()
        guard content.count == Int(info.st_size) else { throw CodexImportError.changed }
        return content
    }

    private func writePrivate(_ data: Data, to url: URL) throws {
        let fd = open(url.path, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW | O_CLOEXEC, 0o600)
        guard fd >= 0 else { throw CodexImportError.file }
        let file = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        do {
            try file.write(contentsOf: data)
            try file.synchronize()
            try file.close()
        } catch {
            try? file.close()
            unlink(url.path)
            throw CodexImportError.file
        }
    }
}

private enum CodexToml {
    static let header = "[model_providers.codexzh] # Managed by Codex Zh"

    static func quote(_ value: String) -> String {
        "\"" + value.replacingOccurrences(of: "\\", with: "\\\\")
            .replacingOccurrences(of: "\"", with: "\\\"") + "\""
    }

    static func merging(_ settings: CodexImport, into original: String) throws -> String {
        let selection = ["model_provider": "\"codexzh\"", "model": quote(settings.model)]
        let provider = [
            ("name", quote(settings.name)), ("base_url", quote(settings.endpoint)), ("wire_api", "\"responses\""),
            ("requires_openai_auth", "false"), ("experimental_bearer_token", quote(settings.apiKey)),
            ("supports_websockets", String(settings.transport == .websocket))
        ]
        let bom = original.hasPrefix("\u{feff}") ? "\u{feff}" : ""
        let newline = original.contains("\r\n") ? "\r\n" : "\n"
        let body = String(original.dropFirst(bom.count)).replacingOccurrences(of: "\r\n", with: "\n")
        var root = true, managed = false, found = false, providers = false
        var remaining = selection
        var managedFields = Dictionary(uniqueKeysWithValues: provider)
        var output: [String] = []
        for record in try statements(body) {
            let line = record.trimmingCharacters(in: .whitespaces)
            if line.hasPrefix("[") {
                root = false
                let section = String(line.prefix { $0 != "#" }.filter { !"[] \t\"'".contains($0) })
                providers = section == "model_providers"
                managed = line == header
                if managed {
                    guard !found else { throw CodexImportError.conflict }
                    found = true
                } else if section == "model_providers.codexzh" || section.hasPrefix("model_providers.codexzh.") ||
                            section == "model" || section == "model_provider" || section.contains("\\u") || section.contains("\\U") {
                    throw CodexImportError.conflict
                }
            } else if (root || managed || providers) && !line.isEmpty && !line.hasPrefix("#") {
                guard let equal = line.firstIndex(of: "=") else { throw CodexImportError.conflict }
                let raw = String(line[..<equal]).trimmingCharacters(in: .whitespaces)
                let key = raw.trimmingCharacters(in: CharacterSet(charactersIn: "\"'"))
                let compact = raw.filter { !" \t\"'".contains($0) }
                if raw.contains("\\") ||
                    (root && (compact == "model_providers" || compact.hasPrefix("model_providers.") ||
                              compact.hasPrefix("model_provider.") || compact.hasPrefix("model."))) ||
                    (providers && (compact == "codexzh" || compact.hasPrefix("codexzh."))) {
                    throw CodexImportError.conflict
                }
                if managed {
                    guard let value = managedFields.removeValue(forKey: raw) else { throw CodexImportError.conflict }
                    output.append(try replacingValue(record, with: value))
                    continue
                } else if root, let value = selection[key] {
                    guard remaining.removeValue(forKey: key) != nil else { throw CodexImportError.conflict }
                    output.append(try replacingValue(record, with: value))
                    continue
                }
            }
            output.append(record)
        }
        let leading = ["model_provider", "model"].compactMap { key in remaining[key].map { "\(key) = \($0)" } }
        output.insert(contentsOf: leading, at: 0)
        if !found {
            if output.last != "" { output.append("") }
            output.append(header)
            output += provider.map { "\($0.0) = \($0.1)" }
        } else if !managedFields.isEmpty {
            throw CodexImportError.conflict
        }
        return bom + output.joined(separator: newline) + newline
    }

    /// Replace only simple literal values, retaining indentation and comments.
    private static func replacingValue(_ record: String, with replacement: String) throws -> String {
        let pattern = #"\A[^=\n]+=[ \t]*("(?:\\.|[^"\\\n])*"|'[^'\n]*'|true|false)[ \t]*(?:#.*)?\z"#
        let regex = try NSRegularExpression(pattern: pattern)
        guard let match = regex.firstMatch(in: record, range: NSRange(record.startIndex..., in: record)),
              let range = Range(match.range(at: 1), in: record) else { throw CodexImportError.conflict }
        return record.replacingCharacters(in: range, with: replacement)
    }

    /// Preserve multiline values as one record so that an apparent header or
    /// key inside a string, comment, or array never changes the merge scope.
    private static func statements(_ text: String) throws -> [String] {
        let bytes = Array(text.utf8)
        var start = 0, i = 0
        var quoted: UInt8?, multiline = false
        var closers: [UInt8] = []
        var result: [String] = []
        func triple(_ byte: UInt8) -> Bool {
            i + 2 < bytes.count && bytes[i + 1] == byte && bytes[i + 2] == byte
        }
        while i < bytes.count {
            let c = bytes[i]
            if let delimiter = quoted {
                if delimiter == 34 && c == 92 { i += 1 }
                else if c == delimiter && (!multiline || triple(c)) {
                    if multiline {
                        i += 2
                        while i + 1 < bytes.count && bytes[i + 1] == c { i += 1 }
                    }
                    quoted = nil
                } else if c == 10 && !multiline { throw CodexImportError.conflict }
            } else if c == 34 || c == 39 {
                quoted = c
                multiline = triple(c)
                if multiline { i += 2 }
            } else if c == 35 {
                while i < bytes.count && bytes[i] != 10 { i += 1 }
                continue
            } else if c == 91 || c == 123 {
                closers.append(c == 91 ? 93 : 125)
            } else if c == 93 || c == 125 {
                guard closers.popLast() == c else { throw CodexImportError.conflict }
            } else if c == 10 && closers.isEmpty {
                result.append(String(decoding: bytes[start..<i], as: UTF8.self))
                start = i + 1
            }
            i += 1
        }
        guard quoted == nil, closers.isEmpty else { throw CodexImportError.conflict }
        if start < bytes.count { result.append(String(decoding: bytes[start...], as: UTF8.self)) }
        return result
    }
}
