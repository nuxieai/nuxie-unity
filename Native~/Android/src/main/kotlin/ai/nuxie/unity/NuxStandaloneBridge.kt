package ai.nuxie.unity

import ai.nuxie.nux.bridge.NuxBridgeEvent
import ai.nuxie.nux.bridge.NuxBridgeFailure
import ai.nuxie.nux.bridge.NuxBridgeWire
import ai.nuxie.nux.bridge.NuxStandaloneBridgeCore
import android.app.Activity
import android.content.Context
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

/**
 * Thin Unity Android adapter delegating standalone Nux lifecycle and wire codecs
 * to the shared [NuxStandaloneBridgeCore] in `nuxie-android`.
 */
internal class UnityNuxStandaloneBridge(
  applicationContext: Context,
  private val scope: CoroutineScope,
  activityProvider: () -> Activity?,
  private val emitMessage: (String) -> Unit,
) {
  private val invalidated = AtomicBoolean(false)
  private val core = NuxStandaloneBridgeCore(
    contextProvider = { applicationContext },
    activityProvider = activityProvider,
    eventSink = ::deliverEvent,
  )

  private fun deliverEvent(event: NuxBridgeEvent): Boolean {
    if (invalidated.get() || !scope.isActive) return false
    val json = runCatching { event.toEnvelopeJson() }.getOrNull() ?: return false
    val job = scope.launch { emitMessage(json) }
    return !job.isCancelled
  }

  suspend fun preload(sourceJson: String) = core.preload(sourceJson)

  fun present(startPayloadJson: String) {
    if (invalidated.get()) {
      throw NuxBridgeFailure("runtimeDetached", "Unity bridge was invalidated before presentation started.")
    }
    core.present(startPayloadJson)
  }

  fun updateResources(sessionId: String, resourcesJson: String) =
    core.updateResources(sessionId, resourcesJson)

  fun setColorScheme(sessionId: String, colorScheme: String) =
    core.setColorScheme(sessionId, colorScheme)

  fun updateHandlers(sessionId: String, handlersJson: String) =
    core.updateHandlers(sessionId, handlersJson)

  suspend fun dismiss(sessionId: String, reason: String?) =
    core.dismiss(sessionId, reason)

  fun completeExternCall(requestId: String, resultJson: String) =
    core.completeExternCall(requestId, resultJson)

  fun completeStoreProduct(requestId: String, responseJson: String) =
    core.completeStoreProduct(requestId, responseJson)

  fun completeStoreHas(requestId: String, responseJson: String) =
    core.completeStoreHas(requestId, responseJson)

  fun completeStoreStatus(requestId: String, status: String) =
    core.completeStoreStatus(requestId, status)

  fun cancelAll(reason: String) {
    invalidated.set(true)
    core.setEventSink(null)
    core.cancelAll(reason)
  }

  companion object {
    fun errorCodeAndMessage(error: Throwable): Pair<String, String> =
      NuxBridgeWire.errorCodeAndMessage(error)
  }
}
