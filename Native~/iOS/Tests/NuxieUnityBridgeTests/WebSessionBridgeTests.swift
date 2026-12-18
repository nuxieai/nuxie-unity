import Foundation
import XCTest
@testable import NuxieUnityBridge
import Nuxie

@MainActor
final class WebSessionBridgeTests: XCTestCase {
  func testParseWebSessionRequestWithNestedJSONState() throws {
    let parsed = try parseWebSessionRequest([
      "authoredExperienceId": "auth_exp_1",
      "experienceId": "exp_1",
      "experienceVersionId": "ver_1",
      "targetRoute": "checkout",
      "targetParams": ["tier": "annual", "empty": ""],
      "targetQuery": "coupon=SAVE20",
      "persistedState": [
        "nullVal": NSNull(),
        "flag": true,
        "count": 42,
        "ratio": 1.5,
        "name": "yearly",
        "items": [1, "two", NSNull(), false],
        "nested": ["ok": true],
      ],
      "productId": "price_yearly",
      "locale": "en-US",
      "customerEmail": "alice@example.com",
    ])

    XCTAssertEqual(parsed.authoredExperienceId, "auth_exp_1")
    XCTAssertEqual(parsed.experienceId, "exp_1")
    XCTAssertEqual(parsed.experienceVersionId, "ver_1")
    XCTAssertEqual(parsed.targetRoute, "checkout")
    XCTAssertEqual(parsed.targetParams, ["tier": "annual", "empty": ""])
    XCTAssertEqual(parsed.targetQuery, "coupon=SAVE20")
    XCTAssertEqual(parsed.productId, "price_yearly")
    XCTAssertEqual(parsed.locale, "en-US")
    XCTAssertEqual(parsed.customerEmail, "alice@example.com")
    XCTAssertEqual(parsed.persistedState?["nullVal"], .null)
    XCTAssertEqual(parsed.persistedState?["flag"], .bool(true))
    XCTAssertEqual(parsed.persistedState?["count"], .int(42))
    XCTAssertEqual(parsed.persistedState?["ratio"], .double(1.5))
    XCTAssertEqual(parsed.persistedState?["name"], .string("yearly"))
    XCTAssertEqual(parsed.persistedState?["items"], .array([.int(1), .string("two"), .null, .bool(false)]))
    XCTAssertEqual(parsed.persistedState?["nested"], .object(["ok": .bool(true)]))
  }

  func testWebSessionAndStatusAndClaimWireDictionaries() throws {
    let expiresAt = Date(timeIntervalSince1970: 1_800_000_600)
    let completedAt = Date(timeIntervalSince1970: 1_800_000_100)
    let session = WebSession(
      sessionId: "wss_1",
      sessionUrl: try XCTUnwrap(URL(string: "https://demo.nuxie.app/s/wss_1")),
      expiresAt: expiresAt,
      precreatedStripeSessionId: "cs_test_1"
    )
    let sessionDict = webSessionDictionary(session)
    XCTAssertEqual(sessionDict["sessionId"] as? String, "wss_1")
    XCTAssertEqual(sessionDict["sessionUrl"] as? String, "https://demo.nuxie.app/s/wss_1")
    XCTAssertEqual(sessionDict["expiresAtMs"] as? Int64, 1_800_000_600_000)
    XCTAssertEqual(sessionDict["precreatedStripeSessionId"] as? String, "cs_test_1")

    let status = WebSessionStatus(
      sessionId: "wss_1",
      status: .completed,
      authoredExperienceId: "auth_exp_1",
      targetRoute: "checkout",
      returnRoute: "welcome",
      returnParams: ["step": "done"],
      returnMode: .replace,
      persistedState: ["paid": .bool(true), "count": .int(3)],
      claimToken: "tok_1234567890123456",
      completedAt: completedAt,
      expiresAt: expiresAt
    )
    let statusDict = webSessionStatusDictionary(status)
    XCTAssertEqual(statusDict["sessionId"] as? String, "wss_1")
    XCTAssertEqual(statusDict["status"] as? String, "completed")
    XCTAssertEqual(statusDict["authoredExperienceId"] as? String, "auth_exp_1")
    XCTAssertEqual(statusDict["targetRoute"] as? String, "checkout")
    XCTAssertEqual(statusDict["returnRoute"] as? String, "welcome")
    XCTAssertEqual(statusDict["returnParams"] as? [String: String], ["step": "done"])
    XCTAssertEqual(statusDict["returnMode"] as? String, "replace")
    XCTAssertEqual(statusDict["claimToken"] as? String, "tok_1234567890123456")
    XCTAssertEqual(statusDict["completedAtMs"] as? Int64, 1_800_000_100_000)
    XCTAssertEqual(statusDict["expiresAtMs"] as? Int64, 1_800_000_600_000)
    let persisted = try XCTUnwrap(statusDict["persistedState"] as? [String: Any])
    XCTAssertEqual(persisted["paid"] as? Bool, true)
    XCTAssertEqual(persisted["count"] as? Int, 3)

    let claim = WebClaimRedemptionResult(
      status: "redeemed",
      outcome: "same_person",
      kind: "web_session_return",
      personId: "p1",
      entitlements: ["pro": true],
      customerProperties: ["tier": .string("pro")],
      authoredExperienceId: "auth_exp_1",
      returnRoute: "done",
      returnParams: ["id": "42"],
      returnMode: .push,
      persistedState: ["done": .bool(true)],
      sessionId: "wss_1",
      cancelled: true
    )
    let claimDict = webClaimRedemptionDictionary(claim)
    XCTAssertEqual(claimDict["isWebSessionReturn"] as? Bool, true)
    XCTAssertEqual(claimDict["sessionId"] as? String, "wss_1")
    XCTAssertEqual(claimDict["authoredExperienceId"] as? String, "auth_exp_1")
    XCTAssertEqual(claimDict["returnRoute"] as? String, "done")
    XCTAssertEqual(claimDict["returnParams"] as? [String: String], ["id": "42"])
    XCTAssertEqual(claimDict["returnMode"] as? String, "push")
    XCTAssertEqual(claimDict["cancelled"] as? Bool, true)
    let customerProps = try XCTUnwrap(claimDict["customerProperties"] as? [String: Any])
    XCTAssertEqual(customerProps["tier"] as? String, "pro")

    let error = WebFunnelError(
      code: "claim_expired",
      message: "Expired",
      statusCode: 410,
      manageURL: URL(string: "https://demo.nuxie.app/manage"),
      retryAfter: 2.5,
      isRetryable: false
    )
    let errorDict = webFunnelErrorDictionary(error)
    XCTAssertEqual(errorDict["isWebFunnelError"] as? Bool, true)
    XCTAssertEqual(errorDict["code"] as? String, "claim_expired")
    XCTAssertEqual(errorDict["statusCode"] as? Int, 410)
    XCTAssertEqual(errorDict["manageUrl"] as? String, "https://demo.nuxie.app/manage")
    XCTAssertEqual(errorDict["retryAfterMs"] as? Int64, 2500)
    XCTAssertEqual(errorDict["isRetryable"] as? Bool, false)
  }

  func testDelegateBridgeForwardsClaimEvents() {
    var emitted: [(String, [String: Any])] = []
    let delegateBridge = NuxieDelegateBridge { name, payload in
      emitted.append((name, payload))
    }

    let claim = WebClaimRedemptionResult(
      status: "redeemed",
      outcome: "same_person",
      kind: "web_session_return",
      sessionId: "wss_1",
      cancelled: false
    )
    delegateBridge.nuxie(NuxieSDK.shared, didRedeemWebClaim: claim)

    let failure = WebFunnelError(
      code: "claim_expired",
      message: "Expired",
      statusCode: 410,
      isRetryable: false
    )
    delegateBridge.nuxie(NuxieSDK.shared, didFailWebClaim: failure)

    XCTAssertEqual(emitted.count, 2)
    XCTAssertEqual(emitted[0].0, "webClaimRedeemed")
    XCTAssertEqual(emitted[0].1["sessionId"] as? String, "wss_1")
    XCTAssertEqual(emitted[1].0, "webClaimFailed")
    XCTAssertEqual(emitted[1].1["code"] as? String, "claim_expired")
  }

  func testCanHandleWebClaimUrlWorksBeforeConfigure() async throws {
    let bridge = NuxieUnityBridge()
    let raw: Any? = try await withCheckedThrowingContinuation { continuation in
      bridge.invoke(
        "canHandleWebClaimUrl",
        arguments: [
          "url": "https://demo.nuxie.app/r/abcdefghijklmnop",
          "options": "{}",
        ],
        resolve: { continuation.resume(returning: $0) },
        reject: { code, message, _ in
          continuation.resume(throwing: NSError(domain: code, code: 1, userInfo: [NSLocalizedDescriptionKey: message]))
        }
      )
    }
    let json = try XCTUnwrap(raw as? String)
    let data = try XCTUnwrap(json.data(using: .utf8))
    let parsed = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
    XCTAssertEqual(parsed["canHandle"] as? Bool, true)
    bridge.invalidate()
  }
}
