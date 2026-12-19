import Foundation

struct MacDownloadPayload: Sendable {
    let url: URL
    let name: String
    let length: Int64
    let hash: String
}

extension MacDownloadPlan {
    func payload(for install: CodexInstall?) throws -> MacDownloadPayload? {
        if let install {
            guard install.bundleIdentifier == bundleIdentifier else {
                throw WorkspaceServiceError.invalid("当前应用不是社区镜像支持的 Codex 官方客户端。")
            }
            guard try Self.needsUpdate(installed: install.version, installedBuild: install.buildVersion,
                                       latest: version, latestBuild: packageVersion) else { return nil }
            return MacDownloadPayload(url: archiveURL, name: archiveName, length: archiveLength, hash: archiveSHA256)
        }
        return MacDownloadPayload(url: url, name: "Codex-\(architecture)-\(version)-\(packageVersion).dmg", length: length, hash: sha256)
    }
}
