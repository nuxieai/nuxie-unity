import Foundation
import Combine
#if DEBUG
@_spi(Testing) import Nuxie
#else
import Nuxie
#endif

private let bridgeContractVersion = 2

@objc(NuxieUnityBridge)
public final class NuxieUnityBridge: NSObject {
  @objc public var emit: ((String) -> Void)?
  private var session: String?
  private var snapshotSubscription: AnyCancellable?
  private var cachedWebSessions: [String: WebSession] = [:]
  private var cachedWebSessionOrder: [String] = []
  private var openedWebSessions: Set<String> = []
  private var openedWebSessionOrder: [String] = []
  private static weak var owner: NuxieUnityBridge?
  private static var configurationKey: String?
  private lazy var purchases = NuxiePurchaseDelegateBridge { [weak self] name, payload in
    Task { @MainActor [weak self] in self?.send(name, payload) }
  }
  private lazy var standalone = UnityNuxStandaloneBridge { [weak self] json in
    Task { @MainActor [weak self] in self?.emit?(json) }
  }
  @MainActor private lazy var delegate = NuxieDelegateBridge { [weak self] name, payload in self?.send(name, payload) }

  @objc public func invalidate() {
    Task { @MainActor in
      self.snapshotSubscription?.cancel()
      self.purchases.cancelPending()
      self.clearWebSessionCache()
      self.standalone.cancelAll(reason: "bridge_invalidated")
      self.session = nil
      self.emit = nil
      if Self.owner === self {
        NuxieSDK.shared.delegate = nil
        Self.owner = nil
      }
    }
  }

  @MainActor private func send(_ name: String, _ payload: [String: Any]) {
    guard let session else { return }
    if let json = try? encode(["session": session, "name": name, "payload": payload]) { emit?(json) }
  }

  @MainActor private func snapshot(_ value: FeatureInfo.Snapshot) -> [String: Any] {
    ["identityGeneration": String(value.identityGeneration), "revision": String(value.revision),
     "state": String(describing: value.state), "all": value.all.mapValues(featureAccessDictionary)]
  }

  private static let standaloneMethods: Set<String> = [
    "nuxPreload",
    "nuxPresent",
    "nuxUpdateResources",
    "nuxSetColorScheme",
    "nuxUpdateHandlers",
    "nuxDismiss",
    "completeNuxExternCall",
    "completeNuxStoreProduct",
    "completeNuxStoreHas",
    "completeNuxStoreStatus",
  ]

  @objc public func invoke(_ method: String, arguments: [String: Any],
    resolve: @escaping (Any?) -> Void, reject: @escaping (String, String, NSError?) -> Void) {
    Task { @MainActor in
      do {
        if Self.standaloneMethods.contains(method) {
          switch method {
          case "nuxPreload":
            try await self.standalone.preload(sourceJson: try required(arguments, "sourceJson"))
            resolve(nil)
          case "nuxPresent":
            try await self.standalone.present(startPayloadJson: try required(arguments, "startPayloadJson"))
            resolve(nil)
          case "nuxUpdateResources":
            try self.standalone.updateResources(
              sessionId: try required(arguments, "sessionId"),
              resourcesJson: try required(arguments, "resourcesJson")
            )
            resolve(nil)
          case "nuxSetColorScheme":
            try self.standalone.setColorScheme(
              sessionId: try required(arguments, "sessionId"),
              colorScheme: try required(arguments, "colorScheme")
            )
            resolve(nil)
          case "nuxUpdateHandlers":
            try self.standalone.updateHandlers(
              sessionId: try required(arguments, "sessionId"),
              handlersJson: try required(arguments, "handlersJson")
            )
            resolve(nil)
          case "nuxDismiss":
            let reason = arguments["reason"] as? String
            await self.standalone.dismiss(sessionId: try required(arguments, "sessionId"), reason: reason)
            resolve(nil)
          case "completeNuxExternCall":
            self.standalone.completeExternCall(
              requestId: try required(arguments, "requestId"),
              resultJson: try required(arguments, "resultJson")
            )
            resolve(nil)
          case "completeNuxStoreProduct":
            self.standalone.completeStoreProduct(
              requestId: try required(arguments, "requestId"),
              responseJson: try required(arguments, "responseJson")
            )
            resolve(nil)
          case "completeNuxStoreHas":
            self.standalone.completeStoreHas(
              requestId: try required(arguments, "requestId"),
              responseJson: try required(arguments, "responseJson")
            )
            resolve(nil)
          case "completeNuxStoreStatus":
            self.standalone.completeStoreStatus(
              requestId: try required(arguments, "requestId"),
              status: try required(arguments, "status")
            )
            resolve(nil)
          default:
            throw failure("invalidMethod", "Unsupported standalone bridge method")
          }
          return
        }
        if method != "configure" && method != "canHandleWebClaimUrl" {
          guard Self.owner === self, let session = self.session, arguments["session"] as? String == session else {
            throw failure("sessionExpired", "Configure Nuxie in this Unity runtime before calling its API")
          }
        }
        let sdk = NuxieSDK.shared
        switch method {
        case "configure":
          let input = try object(arguments["configuration"])
          guard input["contract"] as? Int == bridgeContractVersion else { throw failure("incompatibleBridge", "Rebuild the app with the matching Nuxie native module") }
          let session = try required(input, "session")
          let apiKey = try required(input, "apiKey")
          var keyInput = input; keyInput.removeValue(forKey: "session")
          let key = try encode(keyInput)
          if let owner = Self.owner, owner !== self { throw failure("engineAlreadyAttached", "Another runtime owns Nuxie") }
          if let previous = Self.configurationKey, previous != key { throw failure("alreadyConfigured", "Shutdown before changing Nuxie configuration") }
          if sdk.isSetup && Self.configurationKey == nil { throw failure("alreadyConfigured", "Nuxie was configured outside Unity") }
          Self.owner = self
          self.session = session
          self.purchases.cancelPending()
          self.snapshotSubscription?.cancel()
          self.clearWebSessionCache()
          let config = NuxieConfiguration(apiKey: apiKey)
          config.environment = input["environment"] as? String == "development" ? .development : .production
          switch input["logLevel"] as? String {
          case "verbose": config.logLevel = .verbose
          case "debug": config.logLevel = .debug
          case "info": config.logLevel = .info
          case "error": config.logLevel = .error
          case "none": config.logLevel = .none
          default: config.logLevel = .warning
          }
          config.experiencesEnabled = (input["experiencesEnabled"] as? Bool) ?? true
          config.purchaseHandlingMode = input["purchaseHandlingMode"] as? String == "observer" ? .observer : .full
          config.purchaseDelegate = input["externalBilling"] as? Bool == true ? self.purchases : nil
#if DEBUG
          if let endpoint = ProcessInfo.processInfo.environment["NUXIE_UNITY_API_ENDPOINT"], let url = URL(string: endpoint) {
            config.testingOverrides.apiEndpoint = url
          }
#endif
          sdk.delegate = self.delegate
          if sdk.isSetup { sdk.setPurchaseDelegate(config.purchaseDelegate) }
          else { try sdk.setup(with: config) }
          Self.configurationKey = key
          self.snapshotSubscription = sdk.features.$snapshot.sink { [weak self] value in
            guard let self else { return }
            self.send("features", self.snapshot(value))
          }
          resolve(try encode(["contract": bridgeContractVersion, "session": session, "nativeVersion": sdk.version,
            "snapshot": self.snapshot(sdk.features.snapshot)]))
        case "shutdown":
          self.snapshotSubscription?.cancel()
          self.purchases.cancelPending()
          self.clearWebSessionCache()
          await sdk.shutdown()
          sdk.delegate = nil
          self.session = nil; Self.owner = nil; Self.configurationKey = nil
          resolve(nil)
        case "identify":
          self.clearWebSessionCache()
          let options = try object(arguments["properties"])
          sdk.identify(try required(arguments, "customerId"), userProperties: options["properties"] as? [String: Any],
            userPropertiesSetOnce: options["propertiesSetOnce"] as? [String: Any])
          resolve(try encode(self.snapshot(sdk.features.snapshot)))
        case "reset":
          self.clearWebSessionCache()
          await sdk.reset()
          resolve(try encode(self.snapshot(sdk.features.snapshot)))
        case "getIdentity":
          resolve(try encode(["distinctId": sdk.getDistinctId(), "anonymousId": sdk.getAnonymousId(), "isIdentified": sdk.isIdentified]))
        case "trigger":
          sdk.trigger(try required(arguments, "event"), properties: try object(arguments["properties"]))
          resolve(nil)
        case "dismiss":
          await sdk.dismiss()
          resolve(nil)
        case "navigate":
          let rawUrl = try required(arguments, "url")
          guard let url = URL(string: rawUrl) else { throw failure("invalidArgument", "Invalid navigation URL") }
          resolve(try encode(["handled": sdk.navigate(to: url)]))
        case "canHandleWebClaimUrl":
          guard let rawUrl = arguments["url"] as? String else {
            resolve(try encode(["canHandle": false]))
            return
          }
          let trimmedUrl = rawUrl.trimmingCharacters(in: .whitespacesAndNewlines)
          guard !trimmedUrl.isEmpty, let url = URL(string: trimmedUrl) else {
            resolve(try encode(["canHandle": false]))
            return
          }
          let options = try object(arguments["options"])
          let param = try optionalString(options["claimQueryParameter"])
          resolve(try encode(["canHandle": sdk.canHandleWebClaimURL(url, claimQueryParameter: param)]))
        case "handleDeepLink":
          let rawUrl = try required(arguments, "url")
          let options = try object(arguments["options"])
          let param = try optionalString(options["claimQueryParameter"])
          guard let url = URL(string: rawUrl.trimmingCharacters(in: .whitespacesAndNewlines)) else {
            resolve(try encode(["result": NSNull()]))
            return
          }
          let deepLinkResult = try await sdk.handleDeepLink(url, claimQueryParameter: param)
          let claimResult: WebClaimRedemptionResult?
          if case .some(.webClaim(let claim)) = deepLinkResult {
            claimResult = claim
          } else {
            claimResult = nil
          }
          resolve(try encode(["result": nuxieNullable(claimResult.map(webClaimRedemptionDictionary))]))
        case "handleIntent":
          _ = try object(arguments["options"])
          resolve(try encode(["result": NSNull()]))
        case "redeemWebClaimUrl":
          let rawUrl = try required(arguments, "url")
          let options = try object(arguments["options"])
          let param = try optionalString(options["claimQueryParameter"])
          guard let url = URL(string: rawUrl.trimmingCharacters(in: .whitespacesAndNewlines)) else {
            throw WebFunnelError(
              code: "invalid_url",
              message: "URL does not carry a valid web claim token.",
              isRetryable: false
            )
          }
          let result = try await sdk.redeemWebClaim(url: url, claimQueryParameter: param)
          resolve(try encode(webClaimRedemptionDictionary(result)))
        case "redeemWebClaimToken":
          let token = try required(arguments, "token")
          let result = try await sdk.redeemWebClaim(token: token)
          resolve(try encode(webClaimRedemptionDictionary(result)))
        case "prepareWebSession":
          let request = try parseWebSessionRequest(try object(arguments["request"]))
          let prepared = try await sdk.prepareWebSession(request)
          self.cacheWebSession(prepared)
          resolve(try encode(webSessionDictionary(prepared)))
        case "openWebSession":
          let resolved = try self.resolveWebSession(try object(arguments["webSession"]))
          try await sdk.openWebSession(resolved)
          self.markWebSessionOpened(resolved.sessionId)
          resolve(nil)
        case "openWebSessionRequest":
          let request = try parseWebSessionRequest(try object(arguments["request"]))
          let opened = try await sdk.openWebSession(request)
          self.markWebSessionOpened(opened.sessionId)
          resolve(try encode(webSessionDictionary(opened)))
        case "getWebSessionStatus":
          let sessionId = try required(arguments, "sessionId")
          let status = try await sdk.getWebSessionStatus(sessionId: sessionId)
          resolve(try encode(webSessionStatusDictionary(status)))
        case "reconcilePendingWebSession":
          await sdk.reconcilePendingWebSession()
          resolve(nil)
        case "hasFeature":
          let options = try object(arguments["options"])
          let access = try await sdk.hasFeature(try required(arguments, "featureId"),
            requiredBalance: try positiveInt(options["requiredBalance"], defaultValue: 1),
            refresh: options["refresh"] as? Bool ?? false)
          resolve(try encode(featureAccessDictionary(access)))
        case "spendFeature":
          let options = try object(arguments["options"])
          let result = try await sdk.spendFeature(try required(arguments, "featureId"),
            amount: try positiveInt(options["amount"], defaultValue: 1),
            operation: try required(options, "operation"))
          resolve(try encode(["featureId": result.featureId, "operation": result.operation, "amount": result.amount,
            "spent": result.spent, "reason": nuxieNullable(result.reason), "balance": result.balance,
            "unlimited": result.unlimited]))
        case "refreshFeatures":
          let refreshed = try await sdk.refreshFeatures()
          resolve(try encode(["all": refreshed.mapValues(featureAccessDictionary)]))
        case "restorePurchases":
          let result = await sdk.restorePurchases()
          switch result {
          case .restored: resolve(try encode(["type": "restored"]))
          case .noPurchases: resolve(try encode(["type": "noPurchases"]))
          case .failed: resolve(try encode(["type": "failed", "message": "Restore failed"]))
          }
        case "completePurchase": self.purchases.completePurchase(requestId: try required(arguments, "requestId"), payload: try object(arguments["result"])); resolve(nil)
        case "completeRestore": self.purchases.completeRestore(requestId: try required(arguments, "requestId"), payload: try object(arguments["result"])); resolve(nil)
        default: throw failure("invalidMethod", "Unsupported bridge method")
        }
      } catch {
        if method == "configure", !NuxieSDK.shared.isSetup {
          self.snapshotSubscription?.cancel(); self.purchases.cancelPending()
          self.session = nil
          if Self.owner === self { Self.owner = nil; NuxieSDK.shared.delegate = nil }
        }
        if let webError = error as? WebFunnelError {
          var userInfo = webFunnelErrorDictionary(webError)
          userInfo[NSLocalizedDescriptionKey] = webError.message
          let nsError = NSError(domain: "ai.nuxie.webfunnel", code: webError.statusCode ?? 1, userInfo: userInfo)
          reject(webError.code, webError.message, nsError)
          return
        }
        let nsError = error as NSError
        if let code = nsError.userInfo["code"] as? String {
          reject(code, nsError.localizedDescription, nsError)
        } else {
          let (nuxCode, nuxMessage) = UnityNuxStandaloneBridge.errorCodeAndMessage(error)
          reject(nuxCode == "nuxError" ? "nativeError" : nuxCode, nuxMessage, nsError)
        }
      }
    }
  }

  @MainActor private func cacheWebSession(_ session: WebSession) {
    if cachedWebSessions[session.sessionId] == nil { cachedWebSessionOrder.append(session.sessionId) }
    cachedWebSessions[session.sessionId] = session
    while cachedWebSessionOrder.count > 64 {
      let oldest = cachedWebSessionOrder.removeFirst()
      cachedWebSessions.removeValue(forKey: oldest)
    }
  }

  @MainActor private func markWebSessionOpened(_ sessionId: String) {
    cachedWebSessions.removeValue(forKey: sessionId)
    cachedWebSessionOrder.removeAll { $0 == sessionId }
    if openedWebSessions.insert(sessionId).inserted {
      openedWebSessionOrder.append(sessionId)
    }
    while openedWebSessionOrder.count > 64 {
      let oldest = openedWebSessionOrder.removeFirst()
      openedWebSessions.remove(oldest)
    }
  }

  @MainActor private func clearWebSessionCache() {
    cachedWebSessions.removeAll()
    cachedWebSessionOrder.removeAll()
    openedWebSessions.removeAll()
    openedWebSessionOrder.removeAll()
  }

  @MainActor private func resolveWebSession(_ input: [String: Any]) throws -> WebSession {
    let sessionId = try required(input, "sessionId")
    let rawUrl = try required(input, "sessionUrl")
    guard let sessionURL = URL(string: rawUrl) else { throw failure("invalidArgument", "Invalid sessionUrl") }
    guard let expiresAtMs = try optionalInt64(input["expiresAtMs"]) else { throw failure("invalidArgument", "Missing expiresAtMs") }
    let stripeSessionId = try optionalString(input["precreatedStripeSessionId"])
    if openedWebSessions.contains(sessionId) {
      throw WebFunnelError(
        code: "web_session_not_openable",
        message: "Web session has already been opened; prepare a fresh session.",
        statusCode: 409,
        isRetryable: false
      )
    }
    if let cached = cachedWebSessions[sessionId],
       cached.sessionUrl.absoluteString == sessionURL.absoluteString,
       Int64((cached.expiresAt.timeIntervalSince1970 * 1_000).rounded()) == expiresAtMs,
       cached.precreatedStripeSessionId == stripeSessionId {
      return cached
    }
    throw WebFunnelError(
      code: "web_session_identity_mismatch",
      message: "Web session is no longer active or belongs to a different account; prepare a fresh session.",
      isRetryable: false
    )
  }
}

private func failure(_ code: String, _ message: String) -> NSError {
  NSError(domain: "ai.nuxie.unity", code: 1, userInfo: ["code": code, NSLocalizedDescriptionKey: message])
}
private func required(_ object: [String: Any], _ key: String) throws -> String {
  guard let value = object[key] as? String, !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
    throw failure("invalidArgument", "Missing or empty \(key)")
  }
  return value
}
private func positiveInt(_ raw: Any?, defaultValue: Int) throws -> Int {
  guard let raw, !(raw is NSNull) else { return defaultValue }
  if let number = raw as? NSNumber, CFGetTypeID(number) == CFBooleanGetTypeID() {
    throw failure("invalidArgument", "Expected a positive integer")
  }
  guard let value = raw as? Int, value >= 1 else {
    throw failure("invalidArgument", "Expected a positive integer")
  }
  return value
}
private func object(_ raw: Any?) throws -> [String: Any] {
  guard let raw = raw as? String, let data = raw.data(using: .utf8),
    let value = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
    throw failure("invalidArgument", "Expected a JSON object")
  }
  return value
}
private func encode(_ value: [String: Any]) throws -> String {
  String(decoding: try JSONSerialization.data(withJSONObject: value, options: [.sortedKeys]), as: UTF8.self)
}
private func optionalString(_ raw: Any?) throws -> String? {
  guard let raw, !(raw is NSNull) else { return nil }
  guard let value = raw as? String else { throw failure("invalidArgument", "Expected a string") }
  let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
  return trimmed.isEmpty ? nil : trimmed
}
private func optionalInt64(_ raw: Any?) throws -> Int64? {
  guard let raw, !(raw is NSNull) else { return nil }
  guard let number = raw as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID() else { throw failure("invalidArgument", "Expected an integer") }
  return number.int64Value
}
private func parseWebJSONValue(_ raw: Any, depth: Int = 0) throws -> WebJSONValue {
  if depth > 32 { throw failure("invalidArgument", "persistedState exceeds maximum nesting depth") }
  if raw is NSNull { return .null }
  if let str = raw as? String { return .string(str) }
  if let num = raw as? NSNumber {
    if CFGetTypeID(num) == CFBooleanGetTypeID() { return .bool(num.boolValue) }
    let dbl = num.doubleValue
    if !dbl.isFinite { throw failure("invalidArgument", "persistedState must contain finite numbers") }
    let signed = num.int64Value
    if !CFNumberIsFloatType(num), NSNumber(value: signed).compare(num) == .orderedSame {
      return .int(Int(signed))
    }
    return .double(dbl)
  }
  if let array = raw as? [Any] {
    return .array(try array.map { try parseWebJSONValue($0, depth: depth + 1) })
  }
  if let dict = raw as? [String: Any] {
    var mapped: [String: WebJSONValue] = [:]
    for (key, value) in dict {
      mapped[key] = try parseWebJSONValue(value, depth: depth + 1)
    }
    return .object(mapped)
  }
  throw failure("invalidArgument", "Unsupported JSON value in persistedState")
}

func parseWebSessionRequest(_ input: [String: Any]) throws -> WebSessionRequest {
  let authoredExperienceId = try optionalString(input["authoredExperienceId"])
  let experienceId = try optionalString(input["experienceId"])
  let experienceVersionId = try optionalString(input["experienceVersionId"])
  let targetRoute = try optionalString(input["targetRoute"])
  let productId = try optionalString(input["productId"])
  var targetParams: [String: String]? = nil
  if let rawParams = input["targetParams"], !(rawParams is NSNull) {
    guard let map = rawParams as? [String: Any] else {
      throw failure("invalidArgument", "targetParams must be an object")
    }
    var parsed: [String: String] = [:]
    for (key, item) in map {
      guard let str = item as? String else {
        throw failure("invalidArgument", "targetParams.\(key) must be a string")
      }
      parsed[key] = str
    }
    targetParams = parsed
  }
  let targetQuery: String?
  if let rawQuery = input["targetQuery"], !(rawQuery is NSNull) {
    guard let str = rawQuery as? String else {
      throw failure("invalidArgument", "targetQuery must be a string")
    }
    targetQuery = str
  } else {
    targetQuery = nil
  }
  var persistedState: [String: WebJSONValue]? = nil
  if let rawState = input["persistedState"], !(rawState is NSNull) {
    guard let map = rawState as? [String: Any] else {
      throw failure("invalidArgument", "persistedState must be an object")
    }
    var parsed: [String: WebJSONValue] = [:]
    for (key, item) in map {
      parsed[key] = try parseWebJSONValue(item)
    }
    persistedState = parsed
  }
  return WebSessionRequest(
    authoredExperienceId: authoredExperienceId,
    experienceId: experienceId,
    experienceVersionId: experienceVersionId,
    targetRoute: targetRoute,
    targetParams: targetParams,
    targetQuery: targetQuery,
    persistedState: persistedState,
    productId: productId,
    locale: try optionalString(input["locale"]),
    customerEmail: try optionalString(input["customerEmail"])
  )
}
