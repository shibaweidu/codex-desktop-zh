import Foundation
import XCTest
@testable import CodexZhLauncherMac

final class MirrorTransportTests: XCTestCase {
    func testCommunityStorageRedirectRetainsSignedURLAndRange() {
        let url = URL(string: "https://fgws3-ocloud.ihep.ac.cn/20830-codex/latest/mac-arm64?X-Amz-Signature=fixture")!
        var request = URLRequest(url: url)
        request.setValue("bytes=2-", forHTTPHeaderField: "Range")
        let accepted = MirrorTransport.redirect(request)
        XCTAssertEqual(accepted?.url, url)
        XCTAssertEqual(accepted?.value(forHTTPHeaderField: "Range"), "bytes=2-")
    }

    func testRejectsRedirectOutsideApprovedBucketBeforeFollowing() {
        for address in [
            "http://fgws3-ocloud.ihep.ac.cn/20830-codex/latest/mac-arm64",
            "https://fgws3-ocloud.ihep.ac.cn:444/20830-codex/latest/mac-arm64",
            "https://user@fgws3-ocloud.ihep.ac.cn/20830-codex/latest/mac-arm64",
            "https://fgws3-ocloud.ihep.ac.cn/other-bucket/latest/mac-arm64",
            "https://fgws3-ocloud.ihep.ac.cn/20830-codex-evil/latest/mac-arm64",
            "https://fgws3-ocloud.ihep.ac.cn/20830-codex/%2Fother/mac-arm64",
            "https://fgws3-ocloud.ihep.ac.cn/20830-codex/../other/mac-arm64",
            "https://fgws3-ocloud.ihep.ac.cn.evil.test/20830-codex/latest/mac-arm64"
        ] {
            XCTAssertNil(MirrorTransport.redirect(URLRequest(url: URL(string: address)!)), address)
        }
    }

    func testOriginalMirrorHostsRemainSupported() {
        for host in ["codexapp.agentsmirror.com", "codexapp-r2.agentsmirror.com", "codexapp-s3.agentsmirror.com"] {
            XCTAssertNotNil(MirrorTransport.redirect(URLRequest(url: URL(string: "https://\(host)/latest/manifest")!)))
        }
    }
}
