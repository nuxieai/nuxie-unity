import Foundation
import Nux

/// Thin Unity iOS adapter delegating standalone Nux lifecycle and wire codecs
/// to the shared `NuxStandaloneBridgeCore` in `nuxie-ios`.
internal final class UnityNuxStandaloneBridge: @unchecked Sendable {
  private let core: NuxStandaloneBridgeCore
  private let emitJSON: @Sendable (String) -> Void
  private let lock = NSLock()
  private var invalidated = false

  init(emitJSON: @escaping @Sendable (String) -> Void) {
    self.emitJSON = emitJSON
    self.core = NuxStandaloneBridgeCore(
      options: NuxStandaloneBridgeOptions(bridgeLabel: "Unity")
    )
    self.core.setEventSink { [weak self] event in
      guard let self, !self.isInvalidated else { return false }
      guard let json = try? event.envelopeJSONString() else { return false }
      self.emitJSON(json)
      return true
    }
  }

  private var isInvalidated: Bool {
    lock.withLock { invalidated }
  }

  func preload(sourceJson: String) async throws {
    try await core.preload(sourceJson: sourceJson)
  }

  @MainActor
  func present(startPayloadJson: String) async throws {
    guard !isInvalidated else {
      throw NuxBridgeFailure(
        code: "runtimeDetached",
        message: "Unity bridge was invalidated before presentation started."
      )
    }
    try await core.presentAsync(startPayloadJson: startPayloadJson)
  }

  @MainActor
  func updateResources(sessionId: String, resourcesJson: String) throws {
    try core.updateResources(sessionId: sessionId, resourcesJson: resourcesJson)
  }

  @MainActor
  func setColorScheme(sessionId: String, colorScheme: String) throws {
    try core.setColorScheme(sessionId: sessionId, colorScheme: colorScheme)
  }

  @MainActor
  func updateHandlers(sessionId: String, handlersJson: String) throws {
    try core.updateHandlers(sessionId: sessionId, handlersJson: handlersJson)
  }

  @MainActor
  func dismiss(sessionId: String, reason: String?) async {
    await core.dismiss(sessionId: sessionId, reason: reason)
  }

  func completeExternCall(requestId: String, resultJson: String) {
    core.completeExternCall(requestId: requestId, resultJson: resultJson)
  }

  func completeStoreProduct(requestId: String, responseJson: String) {
    core.completeStoreProduct(requestId: requestId, responseJson: responseJson)
  }

  func completeStoreHas(requestId: String, responseJson: String) {
    core.completeStoreHas(requestId: requestId, responseJson: responseJson)
  }

  func completeStoreStatus(requestId: String, status: String) {
    core.completeStoreStatus(requestId: requestId, status: status)
  }

  func cancelAll(reason: String) {
    lock.withLock { invalidated = true }
    core.setEventSink(nil)
    core.cancelAll(reason: reason)
  }

  static func errorCodeAndMessage(_ error: Error) -> (String, String) {
    let (code, message) = NuxBridgeWire.errorCodeAndMessage(error)
    return (code, message)
  }
}
