import Foundation

/// A downloaded file stays bound to its original installation intent.
struct MacInstallRequest: Sendable {
    let target: URL?
    init(install: CodexInstall?) { target = install?.bundleURL.standardizedFileURL }
    var isFirstInstall: Bool { target == nil }

    func validate(current: CodexInstall?) throws {
        guard target == current?.bundleURL.standardizedFileURL else {
            throw WorkspaceServiceError.invalid("下载期间安装目标已改变。请重新检测，未覆盖任何应用。")
        }
    }
}
