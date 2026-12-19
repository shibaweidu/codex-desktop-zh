import Darwin
import Foundation

/// First install is deliberately separate from replacement: it never removes an
/// existing destination and does not launch apps, request elevation, or clear quarantine.
enum MacFirstInstall {
    struct System {
        var mount: (URL, URL) throws -> Void = { image, point in
            try MacFirstInstall.command("/usr/bin/hdiutil", ["attach", "-readonly", "-nobrowse", "-noautoopen", "-mountpoint", point.path, image.path])
        }
        var detach: (URL) throws -> Void = { point in
            try MacFirstInstall.command("/usr/bin/hdiutil", ["detach", point.path])
        }
        var verify: (URL, MacDownloadPlan) throws -> Void = { app, plan in
            _ = try CodexAppUpdateInstaller.validate(app, version: plan.version, packageVersion: plan.packageVersion,
                team: plan.teamIdentifier, architecture: plan.architecture, bundleIdentifier: plan.bundleIdentifier)
        }
        var copy: (URL, URL) throws -> Void = { source, destination in
            try MacFirstInstall.command("/usr/bin/ditto", ["--rsrc", "--extattr", "--acl", source.path, destination.path])
        }
        var markDownloaded: (URL) throws -> Void = { app in
            // URLSession does not promise Finder's download quarantine metadata.
            // Add it rather than silently bypassing the normal first-open checks.
            let timestamp = String(Int(Date().timeIntervalSince1970), radix: 16)
            try MacFirstInstall.command("/usr/bin/xattr", ["-w", "com.apple.quarantine", "0083;\(timestamp);CodexZhLauncher;", app.path])
        }
    }

    static var applicationsDirectory: URL {
        FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Applications", isDirectory: true)
    }

    static func install(image: URL, plan: MacDownloadPlan, applications: URL = applicationsDirectory,
                        hasExisting: () throws -> Bool, system: System = System()) throws -> CodexInstall {
        let fm = FileManager.default
        guard plan.bundleIdentifier == "com.openai.codex", plan.teamIdentifier == "2DC432GLL2",
              ["arm64", "x64"].contains(plan.architecture) else {
            throw WorkspaceServiceError.invalid("安装计划不是受支持的 Codex 官方客户端。")
        }
        try Task.checkCancellation()
        guard try !hasExisting() else { throw conflict() }
        let parent = applications.standardizedFileURL
        guard parent.path == parent.resolvingSymlinksInPath().path, parent.lastPathComponent == "Applications" else {
            throw WorkspaceServiceError.invalid("应用程序目录包含符号链接或路径无效，未安装。")
        }
        try fm.createDirectory(at: parent, withIntermediateDirectories: true)
        let target = parent.appendingPathComponent("Codex.app", isDirectory: true)
        guard !existsIncludingLink(target) else { throw conflict() }
        let workspace = parent.appendingPathComponent(".Codex-install-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: workspace, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        let point = workspace.appendingPathComponent("image", isDirectory: true)
        let snapshot = workspace.appendingPathComponent("verified.dmg")
        let staged = workspace.appendingPathComponent("Codex.app", isDirectory: true)
        var mounted = false
        defer {
            if mounted {
                do { try system.detach(point); mounted = false }
                catch { AppLogger.shared.write("codex.install.detach.failed \(point.path): \(error)") }
            }
            // Never recurse into an image that could not be detached.
            if !mounted { try? fm.removeItem(at: workspace) }
        }
        // Validate a private snapshot, not a cache path another process could replace.
        try fm.copyItem(at: image, to: snapshot)
        guard try MacCodexDownloads.checksum(snapshot, expectedLength: plan.length) == plan.sha256 else {
            throw WorkspaceServiceError.invalid("DMG SHA-256 复核失败，未安装。")
        }
        try fm.createDirectory(at: point, withIntermediateDirectories: false)
        try Task.checkCancellation()
        // Mark before attach so partial attach failures also attempt detach.
        mounted = true
        try system.mount(snapshot, point)
        let apps = try fm.contentsOfDirectory(at: point, includingPropertiesForKeys: nil)
            .filter { $0.pathExtension.lowercased() == "app" }
        guard apps.count == 1, let app = apps.first else {
            throw WorkspaceServiceError.invalid("安装映像必须包含唯一的 Codex.app。")
        }
        try validateLinks(app)
        try system.verify(app, plan)
        try Task.checkCancellation()
        try system.copy(app, staged)
        try validateLinks(staged)
        try system.verify(staged, plan)
        try system.markDownloaded(staged)
        let prepared = try CodexDiscovery().buildInstall(bundleURL: staged, kind: "官方客户端")
        try system.detach(point); mounted = false
        try Task.checkCancellation()
        guard try !hasExisting(), !existsIncludingLink(target), parent.path == parent.resolvingSymlinksInPath().path else { throw conflict() }
        // RENAME_EXCL makes the last step atomic and refuses a concurrently created app.
        let moved = staged.path.withCString { source in
            target.path.withCString { destination in renamex_np(source, destination, UInt32(RENAME_EXCL)) }
        }
        guard moved == 0 else {
            throw WorkspaceServiceError.invalid("发布安装目录失败（\(errno)），未覆盖已有应用。请重新检测后重试。")
        }
        let relativeExecutable = String(prepared.executableURL.path.dropFirst(staged.path.count + 1))
        return CodexInstall(kind: "官方客户端", displayName: prepared.displayName, version: prepared.version,
            bundleURL: target, executableURL: target.appendingPathComponent(relativeExecutable),
            bundleIdentifier: prepared.bundleIdentifier, buildVersion: prepared.buildVersion)
    }

    static func existsIncludingLink(_ url: URL) -> Bool {
        (try? FileManager.default.attributesOfItem(atPath: url.path)) != nil ||
            (try? FileManager.default.destinationOfSymbolicLink(atPath: url.path)) != nil
    }

    private static func validateLinks(_ app: URL) throws {
        let canonical = app.standardizedFileURL
        guard canonical.path == canonical.resolvingSymlinksInPath().path,
              let files = FileManager.default.enumerator(at: app, includingPropertiesForKeys: [.isSymbolicLinkKey]) else {
            throw WorkspaceServiceError.invalid("应用目录是符号链接或无法读取。")
        }
        for case let entry as URL in files {
            let resolved = entry.standardizedFileURL.resolvingSymlinksInPath().path
            guard resolved.hasPrefix(canonical.path + "/") || resolved == canonical.path else {
                throw WorkspaceServiceError.invalid("应用包含越界符号链接，未安装。")
            }
        }
    }

    private static func conflict() -> WorkspaceServiceError {
        .invalid("已发现 Codex 或目标路径已被占用。未覆盖已有应用，请重新检测并检查更新。")
    }

    private static func command(_ executable: String, _ arguments: [String]) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: executable); process.arguments = arguments
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = FileHandle.nullDevice; process.standardError = FileHandle.nullDevice
        try process.run(); process.waitUntilExit()
        guard process.terminationStatus == 0 else {
            throw WorkspaceServiceError.invalid("安装操作 \(URL(fileURLWithPath: executable).lastPathComponent) 失败（\(process.terminationStatus)）。缓存已保留，可重试。")
        }
    }
}
