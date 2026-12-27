import Foundation

/// Validate each redirect before URLSession makes a request, not after downloading.
final class MirrorTransport: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    static func allows(_ url: URL?) -> Bool {
        guard let url, let parts = URLComponents(url: url, resolvingAgainstBaseURL: false),
              parts.scheme == "https", parts.user == nil, parts.password == nil,
              parts.port == nil || parts.port == 443 else { return false }
        if ["codexapp.agentsmirror.com", "codexapp-r2.agentsmirror.com", "codexapp-s3.agentsmirror.com"].contains(parts.host ?? "") { return true }
        let path = parts.percentEncodedPath
        return parts.host == "fgws3-ocloud.ihep.ac.cn" && path.hasPrefix("/20830-codex/") &&
            !path.contains("%") && !path.contains("\\") &&
            !path.split(separator: "/").contains(where: { $0 == "." || $0 == ".." })
    }

    static func redirect(_ request: URLRequest) -> URLRequest? {
        allows(request.url) ? request : nil
    }

    static func session() -> URLSession {
        URLSession(configuration: .ephemeral, delegate: MirrorTransport(), delegateQueue: nil)
    }

    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
                    completionHandler: @escaping (URLRequest?) -> Void) {
        // Never record the query: the community storage URL contains a temporary signature.
        completionHandler(Self.redirect(request))
    }
}
