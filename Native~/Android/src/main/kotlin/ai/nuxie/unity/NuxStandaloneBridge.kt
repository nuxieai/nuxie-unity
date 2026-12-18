package ai.nuxie.unity

import ai.nuxie.nux.NuxCachePolicy
import ai.nuxie.nux.NuxColorSchemeMode
import ai.nuxie.nux.NuxConfiguration
import ai.nuxie.nux.NuxDefaultAppAdapter
import ai.nuxie.nux.NuxError
import ai.nuxie.nux.NuxExternHandler
import ai.nuxie.nux.NuxExternKey
import ai.nuxie.nux.NuxExternResult
import ai.nuxie.nux.NuxFailureCode
import ai.nuxie.nux.NuxLoader
import ai.nuxie.nux.NuxOutcome
import ai.nuxie.nux.NuxPlayBillingAdapter
import ai.nuxie.nux.NuxPresentationHandle
import ai.nuxie.nux.NuxPresentationMode
import ai.nuxie.nux.NuxPresenter
import ai.nuxie.nux.NuxPublicKey
import ai.nuxie.nux.NuxSource
import ai.nuxie.nux.NuxStoreDelegate
import ai.nuxie.nux.NuxStoreError
import ai.nuxie.nux.NuxStoreOffer
import ai.nuxie.nux.NuxStoreOfferKind
import ai.nuxie.nux.NuxStoreProduct
import ai.nuxie.nux.NuxStorePurchaseStatus
import ai.nuxie.nux.NuxTrustPolicy
import ai.nuxie.nux.NuxValue
import android.app.Activity
import android.content.Context
import java.io.File
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONArray
import org.json.JSONObject

internal class UnityNuxStandaloneBridge(
  private val applicationContext: Context,
  private val scope: CoroutineScope,
  private val activityProvider: () -> Activity?,
  private val emitMessage: (String) -> Unit,
) {
  private data class ActiveSession(
    val handle: NuxPresentationHandle,
    val useDefaultAppAdapter: Boolean,
    val storeMode: String,
  )

  private data class Pending<T>(
    val sessionId: String,
    val deferred: CompletableDeferred<T>,
  )

  private val loader = NuxLoader(applicationContext)
  private val sessions = ConcurrentHashMap<String, ActiveSession>()
  private val pendingExterns = ConcurrentHashMap<String, Pending<NuxExternResult>>()
  private val pendingStoreProducts = ConcurrentHashMap<String, Pending<Result<NuxStoreProduct?>>>()
  private val pendingStoreHas = ConcurrentHashMap<String, Pending<Result<Boolean>>>()
  private val pendingStoreStatuses = ConcurrentHashMap<String, Pending<NuxStorePurchaseStatus>>()

  private fun emitStandaloneEvent(name: String, payload: JSONObject) {
    val json = JSONObject()
      .put("standalone", true)
      .put("name", name)
      .put("payload", payload)
      .toString()
    scope.launch { emitMessage(json) }
  }

  suspend fun preload(sourceJson: String) {
    val source = parseSource(JSONObject(sourceJson))
    loader.load(source, applicationContext)
  }

  fun present(startPayloadJson: String) {
    val hostActivity = activityProvider()?.takeUnless { it.isDestroyed }
      ?: throw UnityNuxBridgeFailure("noHostActivity", "No active Android Activity is available to present Nux.")
    val parsed = parseSessionStart(JSONObject(startPayloadJson))
    val handle = NuxPresenter.present(
      activity = hostActivity,
      source = parsed.source,
      configuration = parsed.configuration,
    )
    if (!parsed.outcomeFired.get()) {
      sessions[parsed.sessionId] = ActiveSession(
        handle = handle,
        useDefaultAppAdapter = parsed.useDefaultAppAdapter,
        storeMode = parsed.storeMode,
      )
    }
  }

  fun updateResources(sessionId: String, resourcesJson: String) {
    sessions[sessionId]?.handle?.updateResources(parseValueMap(JSONObject(resourcesJson)))
  }

  fun setColorScheme(sessionId: String, colorScheme: String) {
    sessions[sessionId]?.handle?.setColorScheme(parseColorScheme(colorScheme))
  }

  fun updateHandlers(sessionId: String, handlersJson: String) {
    val obj = JSONObject(handlersJson)
    val session = sessions[sessionId] ?: return
    val useDefaultAppAdapter = obj.optBoolean("useDefaultAppAdapter", session.useDefaultAppAdapter)
    val storeMode = obj.optString("storeMode", session.storeMode)
    if (storeMode != "default" && storeMode != "disabled" && storeMode != "custom") {
      throw UnityNuxBridgeFailure("invalidArgument", "Unknown storeMode '$storeMode'.")
    }
    if (useDefaultAppAdapter != session.useDefaultAppAdapter || storeMode != session.storeMode) {
      throw UnityNuxBridgeFailure(
        "unsupportedOperation",
        "Android modal Nux presentations do not support changing app or store adapters after start.",
      )
    }
    val orderedKeys = uniqueOrderedKeys(
      parseWireExternKeys(obj.optJSONArray("sendKeys")),
      parseWireExternKeys(obj.optJSONArray("sourceKeys")),
    )
    session.handle.updateHandlers(
      makeExternHandlers(sessionId, "send", orderedKeys),
      makeExternHandlers(sessionId, "source", orderedKeys),
    )
  }

  suspend fun dismiss(sessionId: String, reason: String?) {
    sessions[sessionId]?.handle?.dismiss(reason)
    sessions.remove(sessionId)
    cancelPending(sessionId, reason ?: "dismissed")
  }

  fun completeExternCall(requestId: String, resultJson: String) {
    pendingExterns.remove(requestId)?.deferred?.complete(parseExternResult(resultJson))
  }

  fun completeStoreProduct(requestId: String, responseJson: String) {
    pendingStoreProducts.remove(requestId)?.deferred?.complete(parseStoreProductResponse(responseJson))
  }

  fun completeStoreHas(requestId: String, responseJson: String) {
    pendingStoreHas.remove(requestId)?.deferred?.complete(parseStoreHasResponse(responseJson))
  }

  fun completeStoreStatus(requestId: String, status: String) {
    pendingStoreStatuses.remove(requestId)?.deferred?.complete(parseStorePurchaseStatus(status))
  }

  fun cancelAll(reason: String) {
    // Tear down active modal handles without invoking `handle.dismiss()` so persisted
    // checkpoints survive Unity runtime teardown / application quit.
    val active = sessions.values.toList()
    sessions.clear()
    active.forEach { runCatching { it.handle.teardown() } }
    pendingExterns.values.forEach {
      it.deferred.complete(NuxExternResult.Failure(NuxFailureCode.REFUSED, reason, "Unity bridge detached."))
    }
    pendingExterns.clear()
    pendingStoreProducts.values.forEach { it.deferred.complete(Result.failure(NuxStoreError.Other(reason))) }
    pendingStoreProducts.clear()
    pendingStoreHas.values.forEach { it.deferred.complete(Result.failure(NuxStoreError.Other(reason))) }
    pendingStoreHas.clear()
    pendingStoreStatuses.values.forEach { it.deferred.complete(NuxStorePurchaseStatus.FAILED) }
    pendingStoreStatuses.clear()
  }

  private fun cancelPending(sessionId: String, reason: String) {
    val eIter = pendingExterns.entries.iterator()
    while (eIter.hasNext()) {
      val entry = eIter.next()
      if (entry.value.sessionId == sessionId) {
        eIter.remove()
        entry.value.deferred.complete(NuxExternResult.Failure(NuxFailureCode.REFUSED, reason, "Standalone Nux session ended."))
      }
    }
    val pIter = pendingStoreProducts.entries.iterator()
    while (pIter.hasNext()) {
      val entry = pIter.next()
      if (entry.value.sessionId == sessionId) {
        pIter.remove()
        entry.value.deferred.complete(Result.failure(NuxStoreError.Other(reason)))
      }
    }
    val hIter = pendingStoreHas.entries.iterator()
    while (hIter.hasNext()) {
      val entry = hIter.next()
      if (entry.value.sessionId == sessionId) {
        hIter.remove()
        entry.value.deferred.complete(Result.failure(NuxStoreError.Other(reason)))
      }
    }
    val sIter = pendingStoreStatuses.entries.iterator()
    while (sIter.hasNext()) {
      val entry = sIter.next()
      if (entry.value.sessionId == sessionId) {
        sIter.remove()
        entry.value.deferred.complete(NuxStorePurchaseStatus.FAILED)
      }
    }
  }

  private suspend fun invokeExtern(
    sessionId: String,
    kind: String,
    key: NuxExternKey,
    arguments: Map<String, NuxValue>,
  ): NuxExternResult {
    val requestId = UUID.randomUUID().toString()
    val deferred = CompletableDeferred<NuxExternResult>()
    pendingExterns[requestId] = Pending(sessionId, deferred)
    val payload = JSONObject()
      .put("requestId", requestId)
      .put("sessionId", sessionId)
      .put("kind", kind)
      .put("name", key.name)
      .put("awaited", kind == "source")
      .put("arguments", encodeValueMap(arguments))
    if (key.library != null) payload.put("library", key.library)
    if (kind == "source") payload.put("expiresAtMs", System.currentTimeMillis() + 30_000L)
    emitStandaloneEvent("nuxExternCall", payload)
    return try {
      withTimeoutOrNull(30_000L) { deferred.await() }
        ?: NuxExternResult.Failure(NuxFailureCode.TIMEOUT, "extern_timeout", "Unity handler for ${key.displayName} timed out.")
    } finally {
      pendingExterns.remove(requestId)
    }
  }

  private suspend fun requestStoreProduct(sessionId: String, productId: String): NuxStoreProduct? {
    val requestId = UUID.randomUUID().toString()
    val deferred = CompletableDeferred<Result<NuxStoreProduct?>>()
    pendingStoreProducts[requestId] = Pending(sessionId, deferred)
    emitStandaloneEvent(
      "nuxStoreRequest",
      JSONObject()
        .put("requestId", requestId)
        .put("sessionId", sessionId)
        .put("operation", "product")
        .put("productId", productId)
        .put("expiresAtMs", System.currentTimeMillis() + 30_000L),
    )
    return try {
      (withTimeoutOrNull(30_000L) { deferred.await() } ?: Result.failure(NuxStoreError.Timeout())).getOrThrow()
    } finally {
      pendingStoreProducts.remove(requestId)
    }
  }

  private suspend fun requestStoreHas(sessionId: String, productId: String): Boolean {
    val requestId = UUID.randomUUID().toString()
    val deferred = CompletableDeferred<Result<Boolean>>()
    pendingStoreHas[requestId] = Pending(sessionId, deferred)
    emitStandaloneEvent(
      "nuxStoreRequest",
      JSONObject()
        .put("requestId", requestId)
        .put("sessionId", sessionId)
        .put("operation", "has")
        .put("productId", productId)
        .put("expiresAtMs", System.currentTimeMillis() + 30_000L),
    )
    return try {
      (withTimeoutOrNull(30_000L) { deferred.await() } ?: Result.failure(NuxStoreError.Timeout())).getOrThrow()
    } finally {
      pendingStoreHas.remove(requestId)
    }
  }

  private suspend fun requestStoreStatus(sessionId: String, operation: String, productId: String?): NuxStorePurchaseStatus {
    val requestId = UUID.randomUUID().toString()
    val deferred = CompletableDeferred<NuxStorePurchaseStatus>()
    pendingStoreStatuses[requestId] = Pending(sessionId, deferred)
    val payload = JSONObject()
      .put("requestId", requestId)
      .put("sessionId", sessionId)
      .put("operation", operation)
      .put("expiresAtMs", System.currentTimeMillis() + 120_000L)
    if (productId != null) payload.put("productId", productId)
    emitStandaloneEvent("nuxStoreRequest", payload)
    return try {
      withTimeoutOrNull(120_000L) { deferred.await() } ?: NuxStorePurchaseStatus.FAILED
    } finally {
      pendingStoreStatuses.remove(requestId)
    }
  }

  private data class ParsedSessionStart(
    val sessionId: String,
    val source: NuxSource,
    val configuration: NuxConfiguration,
    val useDefaultAppAdapter: Boolean,
    val storeMode: String,
    val outcomeFired: AtomicBoolean,
  )

  private fun parseSessionStart(payload: JSONObject): ParsedSessionStart {
    val sessionId = payload.optString("sessionId", "")
    if (sessionId.isEmpty()) throw UnityNuxBridgeFailure("invalidArgument", "Missing standalone sessionId.")
    val sourceObj = payload.optJSONObject("source")
      ?: throw UnityNuxBridgeFailure("invalidArgument", "Missing standalone source.")
    val source = parseSource(sourceObj)
    val resources = payload.optJSONObject("resources")?.let(::parseValueMap) ?: emptyMap()
    val startEvent = payload.optString("startEvent", "").takeIf { it.isNotEmpty() }
    val startArguments = payload.optJSONObject("startArguments")?.let(::parseValueMap) ?: emptyMap()
    val presentationMode = parsePresentationMode(payload.optString("presentationMode", "automatic"))
    val colorScheme = parseColorScheme(payload.optString("colorScheme", "system"))
    val persistenceFile = payload.optString("persistencePath", "").takeIf { it.isNotEmpty() }?.let(::File)
    val useDefaultAppAdapter = payload.optBoolean("useDefaultAppAdapter", true)
    val storeMode = payload.optString("storeMode", "default")
    val orderedKeys = uniqueOrderedKeys(
      parseWireExternKeys(payload.optJSONArray("sendKeys")),
      parseWireExternKeys(payload.optJSONArray("sourceKeys")),
    )
    val outcomeFired = AtomicBoolean(false)

    val configuration = NuxConfiguration(
      resources = resources,
      startEvent = startEvent,
      startArguments = startArguments,
      presentationMode = presentationMode,
      colorScheme = colorScheme,
      persistenceFile = persistenceFile,
      loader = loader,
      app = if (useDefaultAppAdapter) NuxDefaultAppAdapter() else null,
      store = makeStoreDelegate(sessionId, storeMode),
      sendHandlers = makeExternHandlers(sessionId, "send", orderedKeys),
      sourceHandlers = makeExternHandlers(sessionId, "source", orderedKeys),
      onOutcome = { outcome ->
        outcomeFired.set(true)
        sessions.remove(sessionId)
        cancelPending(sessionId, "session_ended")
        emitStandaloneEvent("nuxOutcome", encodeOutcomePayload(sessionId, outcome))
      },
    )
    return ParsedSessionStart(sessionId, source, configuration, useDefaultAppAdapter, storeMode, outcomeFired)
  }

  private fun uniqueOrderedKeys(first: List<NuxExternKey>, second: List<NuxExternKey>): List<NuxExternKey> {
    val result = LinkedHashSet<NuxExternKey>(first.size + second.size)
    result.addAll(first)
    result.addAll(second)
    return result.toList()
  }

  private fun makeExternHandlers(sessionId: String, kind: String, keys: List<NuxExternKey>): Map<NuxExternKey, NuxExternHandler> {
    val handlers = LinkedHashMap<NuxExternKey, NuxExternHandler>(keys.size)
    for (key in keys) handlers[key] = NuxExternHandler { args -> invokeExtern(sessionId, kind, key, args) }
    return handlers
  }

  private fun makeStoreDelegate(sessionId: String, storeMode: String): NuxStoreDelegate? = when (storeMode) {
    "default" -> NuxPlayBillingAdapter()
    "disabled" -> null
    "custom" -> object : NuxStoreDelegate {
      override suspend fun product(id: String): NuxStoreProduct? = requestStoreProduct(sessionId, id)
      override suspend fun has(id: String): Boolean = requestStoreHas(sessionId, id)
      override suspend fun purchase(productId: String): NuxStorePurchaseStatus = requestStoreStatus(sessionId, "purchase", productId)
      override suspend fun restore(): NuxStorePurchaseStatus = requestStoreStatus(sessionId, "restore", null)
    }
    else -> throw UnityNuxBridgeFailure("invalidArgument", "Unknown storeMode '$storeMode'.")
  }

  private fun parseSource(obj: JSONObject): NuxSource = when (val kind = obj.optString("kind", "")) {
    "app_bundle" -> {
      val name = obj.optString("name", "")
      if (name.isEmpty()) throw UnityNuxBridgeFailure("invalidArgument", "Missing app_bundle name.")
      NuxSource.Asset(assetPath = name, trust = NuxTrustPolicy.AppBundle)
    }
    "directory" -> {
      val path = obj.optString("path", "")
      if (path.isEmpty()) throw UnityNuxBridgeFailure("invalidArgument", "Missing directory path.")
      NuxSource.Directory(directory = File(path), trust = parseTrustPolicy(obj.optJSONObject("trust")))
    }
    "archive" -> {
      val path = obj.optString("path", "")
      if (path.isEmpty()) throw UnityNuxBridgeFailure("invalidArgument", "Missing archive path.")
      NuxSource.Archive(file = File(path), trust = parseTrustPolicy(obj.optJSONObject("trust")))
    }
    "remote" -> {
      val url = obj.optString("url", "")
      if (url.isEmpty()) throw UnityNuxBridgeFailure("invalidURL", "Missing remote NuxSource URL.")
      NuxSource.Remote(
        url = url,
        trust = parseTrustPolicy(obj.optJSONObject("trust")),
        cachePolicy = parseCachePolicy(obj.optString("cachePolicy", "cache_first_then_refresh")),
      )
    }
    else -> throw UnityNuxBridgeFailure("invalidArgument", "Unsupported NuxSource kind '$kind'.")
  }

  private fun parseTrustPolicy(obj: JSONObject?): NuxTrustPolicy = when (val kind = obj?.optString("kind", "") ?: "") {
    "app_bundle" -> NuxTrustPolicy.AppBundle
    "development" -> NuxTrustPolicy.Development(allowLoopbackHttp = obj!!.optBoolean("allowLoopbackHttp", true))
    "unsigned_remote_unsafe" -> NuxTrustPolicy.UnsignedRemoteUnsafe
    "signed" -> {
      val rawKeys = obj!!.optJSONArray("publicKeys")
        ?: throw UnityNuxBridgeFailure("invalidTrustPolicy", "Signed policy requires publicKeys.")
      val keys = ArrayList<NuxPublicKey>(rawKeys.length())
      for (i in 0 until rawKeys.length()) {
        val entry = rawKeys.getJSONObject(i)
        keys.add(NuxPublicKey.parse(entry.optString("key", ""), id = entry.optString("id", "").takeIf { it.isNotEmpty() }))
      }
      val bundleId = obj.optString("bundleId", "")
      val minimumVersion = if (obj.has("minimumVersion") && !obj.isNull("minimumVersion")) obj.getLong("minimumVersion") else null
      val enforceMonotonic = obj.optBoolean("enforceMonotonicVersion", false)
      val trustDomain = if (obj.has("antiRollbackTrustDomain") && !obj.isNull("antiRollbackTrustDomain")) {
        obj.getString("antiRollbackTrustDomain")
      } else {
        null
      }
      NuxTrustPolicy.Signed(
        publicKeys = keys,
        bundleId = bundleId,
        minimumVersion = minimumVersion,
        enforceExpiration = obj.optBoolean("enforceExpiration", true),
        clockSkewToleranceMillis = obj.optLong("clockSkewToleranceMs", NuxTrustPolicy.Signed.DEFAULT_CLOCK_SKEW_MILLIS),
        enforceMonotonicVersion = enforceMonotonic,
        watermarkStoreFile = obj.optString("watermarkStoragePath", "").takeIf { it.isNotEmpty() }?.let(::File),
        antiRollbackTrustDomain = trustDomain,
      )
    }
    else -> throw UnityNuxBridgeFailure("invalidTrustPolicy", "Unknown NuxTrustPolicy kind '$kind'.")
  }

  private fun parseCachePolicy(value: String): NuxCachePolicy = when (value) {
    "cache_first_then_refresh" -> NuxCachePolicy.CACHE_FIRST_THEN_REFRESH
    "network_first_with_fallback" -> NuxCachePolicy.NETWORK_FIRST_WITH_FALLBACK
    "cache_only" -> NuxCachePolicy.CACHE_ONLY
    else -> throw UnityNuxBridgeFailure("invalidArgument", "Unknown NuxCachePolicy '$value'.")
  }

  private fun parsePresentationMode(value: String): NuxPresentationMode = when (value) {
    "automatic" -> NuxPresentationMode.AUTOMATIC
    "inline_only" -> throw UnityNuxBridgeFailure(
      "unsupportedOperation",
      "Unity standalone Nux only supports modal presentation ('automatic' or 'native_modals').",
    )
    "native_modals" -> NuxPresentationMode.NATIVE_MODALS
    else -> throw UnityNuxBridgeFailure("invalidArgument", "Unknown NuxPresentationMode '$value'.")
  }

  private fun parseColorScheme(value: String): NuxColorSchemeMode = when (value) {
    "system" -> NuxColorSchemeMode.SYSTEM
    "light" -> NuxColorSchemeMode.LIGHT
    "dark" -> NuxColorSchemeMode.DARK
    else -> throw UnityNuxBridgeFailure("invalidArgument", "Unknown NuxColorSchemeMode '$value'.")
  }

  private fun parseWireExternKeys(array: JSONArray?): List<NuxExternKey> {
    if (array == null) return emptyList()
    val result = ArrayList<NuxExternKey>(array.length())
    for (i in 0 until array.length()) {
      val entry = array.getJSONObject(i)
      val name = entry.optString("name", "")
      if (name.isEmpty()) throw UnityNuxBridgeFailure("invalidArgument", "Extern key requires a non-empty name.")
      result.add(NuxExternKey(library = entry.optString("library", "").takeIf { it.isNotEmpty() }, name = name))
    }
    return result
  }

  private fun parseValueMap(obj: JSONObject): Map<String, NuxValue> {
    val result = LinkedHashMap<String, NuxValue>(obj.length())
    val iter = obj.keys()
    while (iter.hasNext()) {
      val k = iter.next()
      result[k] = parseValue(obj.getJSONObject(k), 0)
    }
    return result
  }

  private fun parseValue(obj: JSONObject, depth: Int): NuxValue {
    if (depth > 64) throw UnityNuxBridgeFailure("invalidValue", "NuxValue exceeds maximum nesting depth.")
    return when (val tag = obj.optString("t", "")) {
      "null" -> NuxValue.Null
      "bool" -> NuxValue.Bool(obj.getBoolean("v"))
      "number" -> {
        val v = obj.getDouble("v")
        if (!v.isFinite()) throw UnityNuxBridgeFailure("invalidValue", "Non-finite number in NuxValue.")
        NuxValue.Number(v)
      }
      "string" -> NuxValue.StringValue(obj.getString("v"))
      "duration_ms" -> NuxValue.DurationMillis(obj.getLong("v"))
      "moment_ms" -> NuxValue.MomentMillis(obj.getLong("v"))
      "list" -> {
        val arr = obj.getJSONArray("v")
        val items = ArrayList<NuxValue>(arr.length())
        for (i in 0 until arr.length()) items.add(parseValue(arr.getJSONObject(i), depth + 1))
        NuxValue.ListValue(items)
      }
      "record" -> {
        val fieldsObj = obj.getJSONObject("v")
        val fields = LinkedHashMap<String, NuxValue>(fieldsObj.length())
        val iter = fieldsObj.keys()
        while (iter.hasNext()) {
          val k = iter.next()
          fields[k] = parseValue(fieldsObj.getJSONObject(k), depth + 1)
        }
        NuxValue.Record(fields)
      }
      else -> throw UnityNuxBridgeFailure("invalidValue", "Unknown tagged NuxValue tag '$tag'.")
    }
  }

  private fun encodeValue(value: NuxValue): JSONObject = when (value) {
    NuxValue.Null -> JSONObject().put("t", "null")
    is NuxValue.Bool -> JSONObject().put("t", "bool").put("v", value.value)
    is NuxValue.Number -> JSONObject().put("t", "number").put("v", if (value.value.isFinite()) value.value else 0.0)
    is NuxValue.StringValue -> JSONObject().put("t", "string").put("v", value.value)
    is NuxValue.DurationMillis -> JSONObject().put("t", "duration_ms").put("v", value.milliseconds)
    is NuxValue.MomentMillis -> JSONObject().put("t", "moment_ms").put("v", value.milliseconds)
    is NuxValue.ListValue -> {
      val arr = JSONArray()
      for (item in value.items) arr.put(encodeValue(item))
      JSONObject().put("t", "list").put("v", arr)
    }
    is NuxValue.Record -> {
      val obj = JSONObject()
      for ((k, v) in value.fields) obj.put(k, encodeValue(v))
      JSONObject().put("t", "record").put("v", obj)
    }
  }

  private fun encodeValueMap(values: Map<String, NuxValue>): JSONObject {
    val obj = JSONObject()
    for ((k, v) in values) obj.put(k, encodeValue(v))
    return obj
  }

  private fun parseExternResult(resultJson: String): NuxExternResult {
    val obj = runCatching { JSONObject(resultJson) }.getOrNull()
      ?: return NuxExternResult.Failure(NuxFailureCode.SHAPE, "invalid_extern_result", "Malformed extern result JSON.")
    return when (obj.optString("kind", "")) {
      "ok" -> {
        val valueObj = obj.optJSONObject("value")
        if (valueObj == null) NuxExternResult.Ok(null)
        else runCatching { NuxExternResult.Ok(parseValue(valueObj, 0)) }
          .getOrElse { NuxExternResult.Failure(NuxFailureCode.SHAPE, "invalid_extern_value", it.message ?: "Malformed value.") }
      }
      "fields" -> {
        val arr = obj.optJSONArray("fields")
          ?: return NuxExternResult.Failure(NuxFailureCode.SHAPE, "invalid_extern_fields", "Missing extern fields.")
        runCatching {
          val values = ArrayList<NuxValue>(arr.length())
          for (i in 0 until arr.length()) values.add(parseValue(arr.getJSONObject(i), 0))
          NuxExternResult.Fields(values)
        }.getOrElse { NuxExternResult.Failure(NuxFailureCode.SHAPE, "invalid_extern_fields", it.message ?: "Malformed fields.") }
      }
      else -> {
        val code = NuxFailureCode.entries.firstOrNull { it.wireValue == obj.optString("code", "") } ?: NuxFailureCode.ERROR
        NuxExternResult.Failure(code, obj.optString("reason", "extern_failed"), obj.optString("message", "Unity extern handler failed."))
      }
    }
  }

  private fun parseStoreProductResponse(json: String): Result<NuxStoreProduct?> {
    val obj = runCatching { JSONObject(json) }.getOrNull()
      ?: return Result.failure(NuxStoreError.Other("Malformed store product response."))
    val errorCode = obj.optString("errorCode", "").takeIf { it.isNotEmpty() }
    if (errorCode != null) return Result.failure(parseStoreError(errorCode, obj.optString("errorMessage", "").takeIf { it.isNotEmpty() }))
    if (!obj.optBoolean("found", false)) return Result.success(null)
    val raw = obj.optJSONObject("product") ?: return Result.success(null)
    val id = raw.optString("id", "").takeIf { it.isNotEmpty() } ?: return Result.success(null)
    val offer = raw.optJSONObject("offer")?.let { rawOffer ->
      val kind = NuxStoreOfferKind.entries.firstOrNull { it.wireValue == rawOffer.optString("kind", "") } ?: return@let null
      NuxStoreOffer(
        kind = kind,
        price = rawOffer.optString("price", "").takeIf { it.isNotEmpty() },
        period = rawOffer.optString("period", "").takeIf { it.isNotEmpty() },
        units = if (rawOffer.has("units") && !rawOffer.isNull("units")) rawOffer.getDouble("units") else null,
        periods = if (rawOffer.has("periods") && !rawOffer.isNull("periods")) rawOffer.getDouble("periods") else null,
        eligible = rawOffer.optBoolean("eligible", true),
      )
    }
    return Result.success(
      NuxStoreProduct(
        id = id,
        title = raw.optString("title", ""),
        price = raw.optString("price", ""),
        period = raw.optString("period", ""),
        perMonth = raw.optString("perMonth", "").takeIf { it.isNotEmpty() },
        owned = raw.optBoolean("owned", false),
        offer = offer,
      ),
    )
  }

  private fun parseStoreHasResponse(json: String): Result<Boolean> {
    val obj = runCatching { JSONObject(json) }.getOrNull()
      ?: return Result.failure(NuxStoreError.Other("Malformed store entitlement response."))
    val errorCode = obj.optString("errorCode", "").takeIf { it.isNotEmpty() }
    if (errorCode != null) return Result.failure(parseStoreError(errorCode, obj.optString("errorMessage", "").takeIf { it.isNotEmpty() }))
    return Result.success(obj.optBoolean("owned", false))
  }

  private fun parseStoreError(code: String, message: String?): NuxStoreError = when (code) {
    "offline" -> NuxStoreError.Offline(message ?: "You're offline.")
    "timeout" -> NuxStoreError.Timeout(message ?: "The store did not answer in time.")
    else -> NuxStoreError.Other(message ?: "Store lookup failed.")
  }

  private fun parseStorePurchaseStatus(raw: String): NuxStorePurchaseStatus =
    NuxStorePurchaseStatus.entries.firstOrNull { it.wireValue == raw } ?: NuxStorePurchaseStatus.FAILED

  private fun encodeOutcomePayload(sessionId: String, outcome: NuxOutcome): JSONObject = when (outcome) {
    NuxOutcome.Exited -> JSONObject().put("sessionId", sessionId).put("kind", "exited")
    is NuxOutcome.Dismissed -> JSONObject().put("sessionId", sessionId).put("kind", "dismissed").apply {
      if (outcome.reason != null) put("reason", outcome.reason)
    }
    is NuxOutcome.Failed -> {
      val (code, message) = errorCodeAndMessage(outcome.error)
      JSONObject().put("sessionId", sessionId).put("kind", "failed").put("errorCode", code).put("errorMessage", message)
    }
  }

  companion object {
    fun errorCodeAndMessage(error: Throwable): Pair<String, String> {
      if (error is UnityNuxBridgeFailure) return error.code to (error.message ?: error.code)
      if (error is NuxError) {
        val code = when (error) {
          is NuxError.BundleNotFound -> "bundleNotFound"
          is NuxError.BoundaryEscape -> "outsideAppBundle"
          is NuxError.InvalidManifest -> "invalidManifest"
          is NuxError.InvalidTrustPolicy -> "invalidTrustPolicy"
          is NuxError.UnsupportedPlanFormat -> "unsupportedPlanFormat"
          is NuxError.UnsupportedEngineApi -> "unsupportedEngineApi"
          is NuxError.SignatureRequired -> "missingSignature"
          is NuxError.SignatureInvalid -> "invalidSignature"
          is NuxError.PublicKeyInvalid -> "invalidPublicKey"
          is NuxError.BundleIdMismatch -> "bundleIdMismatch"
          is NuxError.VersionRollback -> "rollbackRejected"
          is NuxError.ManifestExpired -> "expired"
          is NuxError.IntegrityMismatch -> "integrityMismatch"
          is NuxError.AssetNotFound -> "assetNotFound"
          is NuxError.UnsupportedMediaType -> "unsupportedMediaType"
          is NuxError.LimitExceeded -> "limitExceeded"
          is NuxError.InvalidArchive -> "invalidArchive"
          is NuxError.UntrustedFeature -> "untrustedFeature"
          is NuxError.NetworkError -> "networkError"
          is NuxError.Offline -> "offline"
          is NuxError.InvalidValue -> "invalidValue"
          is NuxError.StartFailed -> "startFailed"
          is NuxError.MachineFault -> error.code
          is NuxError.UnsupportedPlatform -> "unsupportedPlatform"
          is NuxError.IoError -> "ioError"
        }
        return code to (error.message ?: code)
      }
      return "nuxError" to (error.message ?: error.toString())
    }
  }
}

internal class UnityNuxBridgeFailure(val code: String, message: String) : IllegalStateException(message)
