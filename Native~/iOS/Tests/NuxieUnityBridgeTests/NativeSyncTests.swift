import Foundation
import XCTest
@_spi(Testing) import Nuxie
@testable import NuxieUnityBridge

/// Exercises the shipped Swift bridge against the real Nuxie Sync API,
/// Nux + NuxMachine native libraries, and Ed25519 publication verification.
@MainActor
final class NativeSyncTests: XCTestCase {
  func testSignedPublicationSyncSpendAndEventsThroughBridge() async throws {
    try await exercise("accepted", admitted: true)
  }

  func testUnsignedPublicationIsDroppedByNativeSyncVerifier() async throws {
    try await exercise("unsigned", admitted: false)
  }

  func testTamperedManifestBytesAreDroppedByNativeSyncVerifier() async throws {
    try await exercise("tampered", admitted: false)
  }

  func testCrossExperienceSubstitutionIsDroppedByNativeSyncVerifier() async throws {
    try await exercise("substituted", admitted: false)
  }

  private func invoke(_ bridge: NuxieUnityBridge, _ method: String, _ arguments: [String: Any]) async throws -> Any? {
    try await withCheckedThrowingContinuation { continuation in
      bridge.invoke(method, arguments: arguments, resolve: { value in continuation.resume(returning: value) },
        reject: { code, message, _ in continuation.resume(throwing: NSError(domain: code, code: 1,
          userInfo: [NSLocalizedDescriptionKey: message])) })
    }
  }

  private func json(_ value: Any) throws -> String {
    String(decoding: try JSONSerialization.data(withJSONObject: value, options: [.sortedKeys]), as: UTF8.self)
  }

  private func parseObject(_ raw: Any?) throws -> [String: Any] {
    let text = try XCTUnwrap(raw as? String)
    let data = try XCTUnwrap(text.data(using: .utf8))
    return try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
  }

  private func wait(_ label: String, _ condition: () async throws -> Bool) async throws {
    let deadline = Date().addingTimeInterval(20)
    var satisfied = try await condition()
    while !satisfied && Date() < deadline {
      try await Task.sleep(nanoseconds: 50_000_000)
      satisfied = try await condition()
    }
    XCTAssertTrue(satisfied, label)
    if !satisfied { throw NSError(domain: "NativeSyncTests", code: 1, userInfo: [NSLocalizedDescriptionKey: label]) }
  }

  private func exercise(_ vector: String, admitted: Bool) async throws {
    XCTAssertFalse(NuxieSDK.shared.isSetup)
    let fixture = try NativeSyncFixtureClient()
    let apiKey = "pk_test_wrapper_\(UUID().uuidString)"
    let customer = "wrapper-sync-\(UUID().uuidString)"
    _ = try await fixture.post("/sync-test/register", [
      "vector": vector,
      "apiKey": apiKey,
      "customerId": customer,
      "processId": Int(ProcessInfo.processInfo.processIdentifier),
    ])
    XCTAssertEqual(ProcessInfo.processInfo.environment["NUXIE_UNITY_API_ENDPOINT"], fixture.endpoint.absoluteString)

    let bridge = NuxieUnityBridge()
    var emittedFeatures: [[String: Any]] = []
    bridge.emit = { value in
      if let data = value.data(using: .utf8),
         let envelope = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
         envelope["name"] as? String == "features",
         let payload = envelope["payload"] as? [String: Any] {
        emittedFeatures.append(payload)
      }
    }

    let session = UUID().uuidString
    var observation: [String: Any] = [:]
    do {
      let configured = try parseObject(try await invoke(bridge, "configure", ["configuration": try json([
        "contract": 2,
        "session": session,
        "apiKey": apiKey,
        "environment": "development",
        "logLevel": "debug",
        "experiencesEnabled": true,
        "purchaseHandlingMode": "observer",
        "externalBilling": false,
      ])]))
      XCTAssertEqual(configured["contract"] as? Int, 2)
      observation["nativeVersion"] = try XCTUnwrap(configured["nativeVersion"] as? String)

      try await wait("Initial startup sync must complete") {
        !(try await fixture.syncs(apiKey)).isEmpty
      }

      _ = try await invoke(bridge, "identify", ["session": session, "customerId": customer, "properties": "{}"])
      try await wait("Identified customer sync must publish ready features") {
        NuxieSDK.shared.features.state == .ready
      }

      let identity = try parseObject(try await invoke(bridge, "getIdentity", ["session": session]))
      XCTAssertEqual(identity["distinctId"] as? String, customer)
      XCTAssertEqual(identity["isIdentified"] as? Bool, true)

      let refreshed = try parseObject(try await invoke(bridge, "refreshFeatures", ["session": session]))
      let allFeatures = try XCTUnwrap(refreshed["all"] as? [String: Any])
      let pro = try XCTUnwrap(allFeatures["pro"] as? [String: Any])
      let energy = try XCTUnwrap(allFeatures["energy"] as? [String: Any])
      XCTAssertEqual(pro["featureId"] as? String, "pro")
      XCTAssertEqual(pro["allowed"] as? Bool, true)
      XCTAssertEqual(pro["isMetered"] as? Bool, false)
      XCTAssertEqual(energy["featureId"] as? String, "energy")
      XCTAssertEqual(energy["allowed"] as? Bool, true)
      XCTAssertEqual(energy["isMetered"] as? Bool, true)
      XCTAssertEqual(energy["balance"] as? Int, 10)

      let cachedAccess = try parseObject(try await invoke(bridge, "hasFeature", [
        "session": session,
        "featureId": "energy",
        "options": try json(["requiredBalance": 1, "refresh": false]),
      ]))
      XCTAssertEqual(cachedAccess["allowed"] as? Bool, true)
      XCTAssertEqual(cachedAccess["balance"] as? Int, 10)

      if admitted {
        let operation = "op-\(UUID().uuidString.lowercased())"
        let firstSpend = try parseObject(try await invoke(bridge, "spendFeature", [
          "session": session,
          "featureId": "energy",
          "options": try json(["amount": 3, "operation": operation]),
        ]))
        XCTAssertEqual(firstSpend["spent"] as? Bool, true)
        XCTAssertEqual(firstSpend["balance"] as? Int, 7)
        XCTAssertTrue(firstSpend["reason"] is NSNull)

        let replaySpend = try parseObject(try await invoke(bridge, "spendFeature", [
          "session": session,
          "featureId": "energy",
          "options": try json(["amount": 3, "operation": operation]),
        ]))
        XCTAssertEqual(replaySpend["spent"] as? Bool, true)
        XCTAssertEqual(replaySpend["balance"] as? Int, 7)

        let deniedSpend = try parseObject(try await invoke(bridge, "spendFeature", [
          "session": session,
          "featureId": "energy",
          "options": try json(["amount": 100, "operation": "op-deny-\(UUID().uuidString.lowercased())"]),
        ]))
        XCTAssertEqual(deniedSpend["spent"] as? Bool, false)
        XCTAssertEqual(deniedSpend["reason"] as? String, "not_enough")
        XCTAssertEqual(deniedSpend["balance"] as? Int, 7)

        let affordYes = try parseObject(try await invoke(bridge, "hasFeature", [
          "session": session,
          "featureId": "energy",
          "options": try json(["requiredBalance": 7, "refresh": false]),
        ]))
        XCTAssertEqual(affordYes["allowed"] as? Bool, true)

        let affordNo = try parseObject(try await invoke(bridge, "hasFeature", [
          "session": session,
          "featureId": "energy",
          "options": try json(["requiredBalance": 8, "refresh": false]),
        ]))
        XCTAssertEqual(affordNo["allowed"] as? Bool, false)

        let navResult = try parseObject(try await invoke(bridge, "navigate", [
          "session": session,
          "url": "https://app.example/paywall",
        ]))
        XCTAssertEqual(navResult["handled"] as? Bool, false)
        _ = try await invoke(bridge, "dismiss", ["session": session])
      }

      let probeValues: [String: Any] = [
        "probeNumber": 42,
        "probeText": "native-sync-wrapper",
        "probeBoolean": true,
      ]
      _ = try await invoke(bridge, "trigger", [
        "session": session,
        "event": "wrapper_sync_counted_probe",
        "properties": try json(probeValues),
      ])
      _ = try await invoke(bridge, "trigger", [
        "session": session,
        "event": "wrapper_sync_edge_probe",
        "properties": try json(probeValues),
      ])
      _ = try await NuxieSDK.shared.flushEventsForTesting()
      try await NuxieSDK.shared.syncForTesting()

      observation["finalFeatureState"] = String(describing: NuxieSDK.shared.features.state)
      observation["emittedFeatureSnapshots"] = emittedFeatures.count
      XCTAssertGreaterThan(emittedFeatures.count, 0)

      _ = try await invoke(bridge, "reset", ["session": session])
      let afterReset = try parseObject(try await invoke(bridge, "getIdentity", ["session": session]))
      XCTAssertEqual(afterReset["isIdentified"] as? Bool, false)
      XCTAssertNotEqual(afterReset["distinctId"] as? String, customer)

      _ = try await invoke(bridge, "shutdown", ["session": session])
      XCTAssertFalse(NuxieSDK.shared.isSetup)
      _ = try await fixture.post("/sync-test/finish", [
        "apiKey": apiKey,
        "teardownCompleted": !NuxieSDK.shared.isSetup,
        "observation": observation,
        "failure": NSNull(),
      ])
    } catch {
      _ = try? await invoke(bridge, "shutdown", ["session": session])
      _ = try? await fixture.post("/sync-test/finish", [
        "apiKey": apiKey,
        "teardownCompleted": !NuxieSDK.shared.isSetup,
        "observation": observation,
        "failure": String(describing: error),
      ])
      throw error
    }
    XCTAssertFalse(NuxieSDK.shared.isSetup)
  }
}

@MainActor
private struct NativeSyncFixtureClient {
  let endpoint: URL

  init() throws {
    guard let value = ProcessInfo.processInfo.environment["NUXIE_NATIVE_SYNC_FIXTURE_ENDPOINT"],
          let endpoint = URL(string: value), endpoint.scheme == "http",
          endpoint.host == "127.0.0.1", endpoint.port != nil else {
      throw NSError(domain: "NativeSyncTests", code: 1,
        userInfo: [NSLocalizedDescriptionKey: "Run the owning test-ios frontend with its private loopback fixture"])
    }
    self.endpoint = endpoint
  }

  func request(_ path: String, body: [String: Any]? = nil) async throws -> [String: Any] {
    var request = URLRequest(url: try XCTUnwrap(URL(string: path, relativeTo: endpoint)))
    request.timeoutInterval = 5
    if let body {
      request.httpMethod = "POST"
      request.setValue("application/json", forHTTPHeaderField: "Content-Type")
      request.httpBody = try JSONSerialization.data(withJSONObject: body)
    }
    let (data, response) = try await URLSession.shared.data(for: request)
    guard (response as? HTTPURLResponse)?.statusCode == 200 else {
      throw NSError(domain: "NativeSyncTests", code: 1,
        userInfo: [NSLocalizedDescriptionKey: "Fixture HTTP failure: " + String(decoding: data, as: UTF8.self)])
    }
    return try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
  }

  func post(_ path: String, _ body: [String: Any]) async throws -> [String: Any] { try await request(path, body: body) }
  func snapshot(_ apiKey: String) async throws -> [String: Any] { try await request("/sync-test/status?apiKey=" + apiKey) }
  func syncs(_ apiKey: String) async throws -> [[String: Any]] {
    let value = try await snapshot(apiKey)
    return try XCTUnwrap(value["syncs"] as? [[String: Any]])
  }
}
