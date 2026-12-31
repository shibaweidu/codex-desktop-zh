import Foundation

enum CodexImportError: String, LocalizedError {
    case clipboard = "剪贴板中的配置无效或与网页请求不匹配。请重新复制并打开。"
    case endpoint = "请输入 HTTPS 地址或本机回环 HTTP 地址，不含账号、查询参数和片段。"
    case fields = "请检查服务名称、模型和 API 密钥。密钥须为不含空格的可打印 ASCII 字符。"
    case conflict = "已有配置存在冲突或无法安全合并。未覆盖配置，请检查 model、model_provider 和 codexzh 服务商设置。"
    case file = "无法安全写入配置。请检查 CODEX_HOME、文件权限或符号链接。"
    case changed = "配置已被其他程序修改。请重新导入。"

    var errorDescription: String? { rawValue }
}

struct CodexImport {
    enum Transport: String, Hashable { case http, websocket }

    var name = "GPTZR API"
    var endpoint = "https://gpt.zhangrui.xyz/v1"
    var model = "gpt-6.1-sol"
    var apiKey = ""
    var transport: Transport = .http

    static func requestID(_ url: URL) -> String? {
        let prefix = "codexzh://v1/import?id="
        let text = url.absoluteString
        guard text.hasPrefix(prefix) else { return nil }
        let id = String(text.dropFirst(prefix.count))
        return validID(id) ? id : nil
    }

    private static func validID(_ id: String) -> Bool {
        id.utf8.count == 32 && id.utf8.allSatisfy { (48...57).contains($0) || (97...102).contains($0) }
    }

    static func fromClipboard(_ text: String?, matching id: String? = nil) throws -> CodexImport {
        guard let text, text.utf16.count <= 16_384,
              let payload = try? JSONDecoder().decode([String: String].self, from: Data(text.utf8)),
              payload.count == 7, payload["format"] == "codexzh-v1",
              let sourceID = payload["id"], validID(sourceID), id == nil || sourceID == id,
              let name = payload["name"], let endpoint = payload["endpoint"], let model = payload["model"],
              let apiKey = payload["apiKey"], let transport = Transport(rawValue: payload["transport"] ?? "")
        else { throw CodexImportError.clipboard }
        return try CodexImport(name: name, endpoint: endpoint, model: model, apiKey: apiKey,
                               transport: transport).validated()
    }

    func validated() throws -> CodexImport {
        var result = self
        result.name = name.trimmingCharacters(in: .whitespaces)
        guard !result.name.isEmpty, result.name.utf16.count <= 80,
              name.rangeOfCharacter(from: .controlCharacters.union(.newlines)) == nil,
              model.range(of: #"\A[A-Za-z0-9][A-Za-z0-9_./:-]{0,127}\z"#, options: .regularExpression) != nil,
              (1...4096).contains(apiKey.utf8.count), apiKey.utf8.allSatisfy({ (33...126).contains($0) }),
              !apiKey.contains("****"), !apiKey.contains("...")
        else { throw CodexImportError.fields }

        guard endpoint.utf16.count <= 1024,
              endpoint.rangeOfCharacter(from: .whitespacesAndNewlines.union(.controlCharacters)) == nil,
              !endpoint.contains("\\"), var url = URLComponents(string: endpoint),
              let host = url.host?.lowercased(), !host.isEmpty,
              url.user == nil, url.password == nil, url.query == nil, url.fragment == nil,
              url.scheme?.lowercased() == "https" ||
                (url.scheme?.lowercased() == "http" && ["localhost", "127.0.0.1", "[::1]", "::1"].contains(host)),
              (1...65535).contains(url.port ?? 443),
              url.path.rangeOfCharacter(from: .controlCharacters) == nil,
              !url.path.contains("\\"), !url.path.split(separator: "/").contains(where: { $0 == "." || $0 == ".." })
        else { throw CodexImportError.endpoint }
        var path = url.percentEncodedPath
        while path.hasSuffix("/") { path.removeLast() }
        while path.hasSuffix("/v1") {
            path.removeLast(3)
            while path.hasSuffix("/") { path.removeLast() }
        }
        guard !path.lowercased().hasSuffix("/responses") else { throw CodexImportError.endpoint }
        url.percentEncodedPath = path + "/v1"
        guard let normalized = url.url?.absoluteString else { throw CodexImportError.endpoint }
        result.endpoint = normalized
        return result
    }
}
