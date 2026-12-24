package ai.nuxie.unity

import ai.nuxie.nux.bridge.NuxBridgeFailure
import ai.nuxie.sdk.*
import ai.nuxie.sdk.billing.PurchaseHandlingMode
import ai.nuxie.sdk.billing.RestoreResult
import ai.nuxie.sdk.features.FeatureAccess
import ai.nuxie.sdk.features.FeatureInfo
import ai.nuxie.sdk.webfunnel.WebClaimRedemptionResult
import ai.nuxie.sdk.webfunnel.WebFunnelException
import ai.nuxie.sdk.webfunnel.WebSession
import ai.nuxie.sdk.webfunnel.WebSessionRequest
import ai.nuxie.sdk.webfunnel.WebSessionStatus
import kotlinx.coroutines.*
import org.json.JSONArray
import org.json.JSONObject
import java.lang.ref.WeakReference

class NuxieUnityBridge(activity: android.app.Activity, private val callback: Callback) {
  interface Callback { fun onMessage(message: String) }
  @Volatile private var activityReference = WeakReference(activity)
  private val initialActivityReference = WeakReference(activity)
  private val context = activity.applicationContext
  private val application: android.app.Application? = activity.application ?: (activity.applicationContext as? android.app.Application)
  private val lifecycleCallbacks = object : android.app.Application.ActivityLifecycleCallbacks {
    override fun onActivityCreated(activity: android.app.Activity, savedInstanceState: android.os.Bundle?) {
      activityReference = WeakReference(activity)
    }
    override fun onActivityStarted(activity: android.app.Activity) {
      activityReference = WeakReference(activity)
    }
    override fun onActivityResumed(activity: android.app.Activity) {
      activityReference = WeakReference(activity)
    }
    override fun onActivityPaused(activity: android.app.Activity) {}
    override fun onActivityStopped(activity: android.app.Activity) {}
    override fun onActivitySaveInstanceState(activity: android.app.Activity, outState: android.os.Bundle) {}
    override fun onActivityDestroyed(activity: android.app.Activity) {
      if (activityReference.get() === activity) activityReference = WeakReference(null)
    }
  }
  init {
    application?.registerActivityLifecycleCallbacks(lifecycleCallbacks)
  }
  private fun resolveCurrentActivity(): android.app.Activity? {
    val unityCurrent = runCatching {
      val clazz = Class.forName("com.unity3d.player.UnityPlayer")
      clazz.getField("currentActivity").get(null) as? android.app.Activity
    }.getOrNull()?.takeUnless { it.isFinishing || it.isDestroyed }
    if (unityCurrent != null) return unityCurrent
    val tracked = activityReference.get()?.takeUnless { it.isFinishing || it.isDestroyed }
    if (tracked != null) return tracked
    return initialActivityReference.get()?.takeUnless { it.isFinishing || it.isDestroyed }
  }
  companion object {
    const val NAME = "Nuxie"
    private const val BRIDGE_CONTRACT_VERSION = 2
    private var owner = WeakReference<NuxieUnityBridge>(null)
    private var configurationKey: String? = null
  }
  private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
  private var session: String? = null
  private var snapshotJob: Job? = null
  private val cachedWebSessions = LinkedHashMap<String, WebSession>()
  private val openedWebSessions = LinkedHashSet<String>()
  private val purchases = NuxiePurchaseDelegateBridge(emitEvent = { name, value -> scope.launch { send(name, value) } })
  private val standalone = UnityNuxStandaloneBridge(
    applicationContext = context,
    scope = scope,
    activityProvider = { resolveCurrentActivity() },
    emitMessage = { message -> callback.onMessage(message) },
  )
  private val listener = object : NuxieListener {
    override fun onAppActionRequested(sdk: Nuxie, action: AppAction) {
      scope.launch { send("appAction", mapOf("name" to action.name,
        "payload" to action.payload?.mapValues { (_, v) -> v.toWire() },
        "experience" to mapOf("experienceId" to action.experience.experienceId,
          "experienceVersion" to action.experience.experienceVersion))) }
    }
    override fun onWebClaimRedeemed(sdk: Nuxie, result: WebClaimRedemptionResult) {
      scope.launch {
        send("webClaimRedeemed", result.toWire() + ("identityGeneration" to Nuxie.features.snapshot.value.identityGeneration.toString()))
      }
    }
  }
  fun invalidate() {
    application?.unregisterActivityLifecycleCallbacks(lifecycleCallbacks)
    scope.launch {
      snapshotJob?.cancel(); purchases.cancelPending("runtime_invalidated"); clearWebSessionCache()
      standalone.cancelAll("runtime_invalidated")
      session = null
      if (owner.get() === this@NuxieUnityBridge) { owner.clear(); if (Nuxie.listener === listener) Nuxie.listener = null }
      scope.cancel()
    }
  }
  private class Promise(private val id: String, private val callback: Callback) {
    fun resolve(value: Any?) { callback.onMessage(JSONObject(mapOf("requestId" to id, "result" to (value ?: JSONObject.NULL))).toString()) }
    fun reject(code: String, message: String?, error: Exception) {
      val payload = if (error is WebFunnelException) {
        error.toWire().toMutableMap().apply {
          this["code"] = code
          this["message"] = message ?: "Native operation failed"
        }
      } else {
        mutableMapOf<String, Any?>("code" to code, "message" to (message ?: "Native operation failed"))
      }
      callback.onMessage(toJsonObject(mapOf("requestId" to id, "error" to payload)).toString())
    }
  }
  fun dispatch(json: String) {
    val request = JSONObject(json)
    val promise = Promise(request.getString("requestId"), callback)
    try {
      val a = request.getJSONObject("arguments")
      val s = a.optString("session")
      when(request.getString("method")) {
        "configure" -> configure(a.getString("configuration"), promise)
        "shutdown" -> shutdown(s, promise)
        "identify" -> identify(s, a.getString("customerId"), a.getString("properties"), promise)
        "reset" -> reset(s, promise)
        "getIdentity" -> getIdentity(s, promise)
        "trigger" -> trigger(s, a.getString("event"), a.getString("properties"), promise)
        "dismiss" -> dismiss(s, promise)
        "navigate" -> navigate(s, a.getString("url"), promise)
        "canHandleWebClaimUrl" -> canHandleWebClaimUrl(a.getString("url"), a.getString("options"), promise)
        "handleDeepLink" -> handleDeepLink(s, a.getString("url"), a.getString("options"), promise)
        "handleIntent" -> handleIntent(s, a.getString("options"), promise)
        "redeemWebClaimUrl" -> redeemWebClaimUrl(s, a.getString("url"), a.getString("options"), promise)
        "redeemWebClaimToken" -> redeemWebClaimToken(s, a.getString("token"), promise)
        "prepareWebSession" -> prepareWebSession(s, a.getString("request"), promise)
        "openWebSession" -> openWebSession(s, a.getString("webSession"), promise)
        "openWebSessionRequest" -> openWebSessionRequest(s, a.getString("request"), promise)
        "getWebSessionStatus" -> getWebSessionStatus(s, a.getString("sessionId"), promise)
        "reconcilePendingWebSession" -> reconcilePendingWebSession(s, promise)
        "hasFeature" -> hasFeature(s, a.getString("featureId"), a.getString("options"), promise)
        "spendFeature" -> spendFeature(s, a.getString("featureId"), a.getString("options"), promise)
        "refreshFeatures" -> refreshFeatures(s, promise)
        "restorePurchases" -> restorePurchases(s, promise)
        "completePurchase" -> completePurchase(s, a.getString("requestId"), a.getString("result"), promise)
        "completeRestore" -> completeRestore(s, a.getString("requestId"), a.getString("result"), promise)
        "nuxPreload" -> run(promise) { standalone.preload(a.getString("sourceJson")); null }
        "nuxPresent" -> run(promise) { standalone.present(a.getString("startPayloadJson")); null }
        "nuxUpdateResources" -> run(promise) { standalone.updateResources(a.getString("sessionId"), a.getString("resourcesJson")); null }
        "nuxSetColorScheme" -> run(promise) { standalone.setColorScheme(a.getString("sessionId"), a.getString("colorScheme")); null }
        "nuxUpdateHandlers" -> run(promise) { standalone.updateHandlers(a.getString("sessionId"), a.getString("handlersJson")); null }
        "nuxDismiss" -> run(promise) { standalone.dismiss(a.getString("sessionId"), if (a.has("reason") && !a.isNull("reason")) a.getString("reason") else null); null }
        "completeNuxExternCall" -> run(promise) { standalone.completeExternCall(a.getString("requestId"), a.getString("resultJson")); null }
        "completeNuxStoreProduct" -> run(promise) { standalone.completeStoreProduct(a.getString("requestId"), a.getString("responseJson")); null }
        "completeNuxStoreHas" -> run(promise) { standalone.completeStoreHas(a.getString("requestId"), a.getString("responseJson")); null }
        "completeNuxStoreStatus" -> run(promise) { standalone.completeStoreStatus(a.getString("requestId"), a.getString("status")); null }
        else -> throw BridgeFailure("invalidMethod", "Unknown bridge method")
      }
    } catch (e: Exception) { promise.reject("invalidArgument", e.message, e) }
  }
  private fun send(name: String, payload: Map<String, Any?>) {
    val attached = session ?: return
    callback.onMessage(toJsonObject(mapOf("session" to attached, "name" to name, "payload" to payload)).toString())
  }
  private fun run(promise: Promise, attached: String? = null, block: suspend () -> Any?) {
    scope.launch {
      try {
        if (attached != null && (attached != session || owner.get() !== this@NuxieUnityBridge)) throw BridgeFailure("sessionExpired", "Configure Nuxie in this runtime first")
        promise.resolve(block())
      } catch (error: WebFunnelException) {
        promise.reject(error.code, error.message, error)
      } catch (error: Exception) {
        val code = when (error) {
          is BridgeFailure -> error.code
          is NuxBridgeFailure -> error.code
          is ai.nuxie.nux.NuxError -> UnityNuxStandaloneBridge.errorCodeAndMessage(error).first
          else -> "nativeError"
        }
        promise.reject(code, error.message, error)
      }
    }
  }
  private fun configure(configuration: String, promise: Promise) = run(promise) {
    if (!android.os.Build.SUPPORTED_ABIS.any { it == "arm64-v8a" || it == "x86_64" }) throw BridgeFailure("unsupportedArchitecture", "Nuxie requires a 64-bit Android device")
    val input = JSONObject(configuration)
    if (input.getInt("contract") != BRIDGE_CONTRACT_VERSION) throw BridgeFailure("incompatibleBridge", "Rebuild the app with the matching native SDK")
    val attached = input.getString("session")
    val apiKey = input.getString("apiKey")
    require(apiKey.isNotBlank() && attached.isNotBlank())
    input.remove("session")
    val key = JSONObject(input.toMap().toSortedMap()).toString()
    if (owner.get() != null && owner.get() !== this) throw BridgeFailure("engineAlreadyAttached", "Another runtime owns Nuxie")
    if (configurationKey != null && configurationKey != key) throw BridgeFailure("alreadyConfigured", "Shutdown before changing configuration")
    if (Nuxie.isSetup && configurationKey == null) throw BridgeFailure("alreadyConfigured", "Nuxie was configured outside Unity")
    owner = WeakReference(this); session = attached
    purchases.cancelPending("session_replaced"); snapshotJob?.cancel(); clearWebSessionCache()
    try {
      val activity = resolveCurrentActivity()
        ?: throw BridgeFailure("missingActivity", "The Unity Activity is no longer available")
      val config = NuxieConfiguration(apiKey = apiKey).apply {
        environment = if (input.optString("environment") == "development") NuxieEnvironment.DEVELOPMENT else NuxieEnvironment.PRODUCTION
        logLevel = when(input.optString("logLevel")) {
          "verbose" -> LogLevel.VERBOSE; "debug" -> LogLevel.DEBUG; "info" -> LogLevel.INFO
          "error" -> LogLevel.ERROR; "none" -> LogLevel.NONE; else -> LogLevel.WARN
        }
        experiencesEnabled = input.optBoolean("experiencesEnabled", true)
        purchaseHandlingMode = if (input.optString("purchaseHandlingMode") == "observer") PurchaseHandlingMode.APP_MANAGED else PurchaseHandlingMode.NUXIE_MANAGED
        purchaseDelegate = if (input.optBoolean("externalBilling")) purchases else null
      }
      if ((context.applicationInfo.flags and android.content.pm.ApplicationInfo.FLAG_DEBUGGABLE) != 0) {
        activity.intent?.getStringExtra("NUXIE_UNITY_API_ENDPOINT")?.let {
          config.testingOverrides.apiEndpoint = java.net.URL(it)
        }
      }
      Nuxie.listener = listener
      if (Nuxie.isSetup) Nuxie.setPurchaseDelegate(config.purchaseDelegate)
      else Nuxie.setup(activity, config)
      configurationKey = key
      snapshotJob = scope.launch { Nuxie.features.snapshot.collect { send("features", it.toWire()) } }
      JSONObject(mapOf("session" to attached, "contract" to BRIDGE_CONTRACT_VERSION, "nativeVersion" to Nuxie.version,
        "snapshot" to Nuxie.features.snapshot.value.toWire())).toString()
    } catch (error: Exception) {
      if (!Nuxie.isSetup) { owner.clear(); session = null; if (Nuxie.listener === listener) Nuxie.listener = null }
      throw error
    }
  }
  private fun shutdown(session: String, promise: Promise) = run(promise, session) {
    snapshotJob?.cancel(); purchases.cancelPending("shutdown"); clearWebSessionCache()
    Nuxie.shutdownAndAwait()
    if (Nuxie.listener === listener) Nuxie.listener = null
    this.session = null; owner.clear(); configurationKey = null; null
  }
  private fun identify(session: String, customerId: String, properties: String, promise: Promise) = run(promise, session) {
    clearWebSessionCache()
    val options = JSONObject(properties)
    Nuxie.identify(customerId, options.optJSONObject("properties")?.toMap(), options.optJSONObject("propertiesSetOnce")?.toMap()); JSONObject(Nuxie.features.snapshot.value.toWire()).toString()
  }
  private fun reset(session: String, promise: Promise) = run(promise, session) {
    clearWebSessionCache()
    Nuxie.reset()
    JSONObject(Nuxie.features.snapshot.value.toWire()).toString()
  }
  private fun getIdentity(session: String, promise: Promise) = run(promise, session) {
    JSONObject(mapOf("distinctId" to Nuxie.distinctId, "anonymousId" to Nuxie.anonymousId, "isIdentified" to Nuxie.isIdentified)).toString()
  }
  private fun trigger(session: String, event: String, properties: String, promise: Promise) = run(promise, session) { Nuxie.trigger(event, JSONObject(properties).toMap()); null }
  private fun dismiss(session: String, promise: Promise) = run(promise, session) { Nuxie.dismiss(); null }
  private fun navigate(session: String, url: String, promise: Promise) = run(promise, session) {
    JSONObject(mapOf("handled" to Nuxie.navigate(url))).toString()
  }
  private fun canHandleWebClaimUrl(url: String, options: String, promise: Promise) = run(promise) {
    val param = JSONObject(options).nullableString("claimQueryParameter")
    JSONObject(mapOf("canHandle" to Nuxie.canHandleWebClaimUrl(url, param))).toString()
  }
  private fun handleDeepLink(session: String, url: String, options: String, promise: Promise) = run(promise, session) {
    val param = JSONObject(options).nullableString("claimQueryParameter")
    val result = runWebClaimOperation(session) {
      (Nuxie.handleDeepLink(url, param) as? NuxieDeepLinkResult.WebClaim)?.result
    }
    toJsonObject(mapOf("result" to result?.toWire())).toString()
  }
  private fun handleIntent(session: String, options: String, promise: Promise) = run(promise, session) {
    val activity = requireLiveActivity()
    val param = JSONObject(options).nullableString("claimQueryParameter")
    val result = runWebClaimOperation(session) {
      (Nuxie.handleIntent(activity.intent, param) as? NuxieDeepLinkResult.WebClaim)?.result
    }
    toJsonObject(mapOf("result" to result?.toWire())).toString()
  }
  private fun redeemWebClaimUrl(session: String, url: String, options: String, promise: Promise) = run(promise, session) {
    val param = JSONObject(options).nullableString("claimQueryParameter")
    val uri = android.net.Uri.parse(url.trim())
    val result = runWebClaimOperation(session) { Nuxie.redeemWebClaim(uri, param) }
      ?: throw WebFunnelException(
        code = "invalid_url",
        message = "URL does not carry a valid web claim token.",
        isRetryable = false,
      )
    toJsonObject(result.toWire()).toString()
  }
  private fun redeemWebClaimToken(session: String, token: String, promise: Promise) = run(promise, session) {
    val result = runWebClaimOperation(session) { Nuxie.redeemWebClaim(token) }
    toJsonObject(result.toWire()).toString()
  }
  private fun prepareWebSession(session: String, request: String, promise: Promise) = run(promise, session) {
    val prepared = Nuxie.prepareWebSession(parseWebSessionRequest(JSONObject(request)))
    cacheWebSession(prepared)
    toJsonObject(prepared.toWire()).toString()
  }
  private fun openWebSession(session: String, webSession: String, promise: Promise) = run(promise, session) {
    val activity = requireLiveActivity()
    val resolved = resolveWebSession(JSONObject(webSession))
    Nuxie.openWebSession(activity, resolved)
    markWebSessionOpened(resolved.sessionId)
    null
  }
  private fun openWebSessionRequest(session: String, request: String, promise: Promise) = run(promise, session) {
    val activity = requireLiveActivity()
    val opened = Nuxie.openWebSession(activity, parseWebSessionRequest(JSONObject(request)))
    markWebSessionOpened(opened.sessionId)
    toJsonObject(opened.toWire()).toString()
  }
  private fun getWebSessionStatus(session: String, sessionId: String, promise: Promise) = run(promise, session) {
    toJsonObject(Nuxie.getWebSessionStatus(sessionId).toWire()).toString()
  }
  private fun reconcilePendingWebSession(session: String, promise: Promise) = run(promise, session) {
    runWebClaimOperation(session) { Nuxie.reconcilePendingWebSession() }
    null
  }
  private suspend fun <T> runWebClaimOperation(attachedSession: String, block: suspend () -> T): T {
    val startGeneration = Nuxie.features.snapshot.value.identityGeneration
    try {
      return block()
    } catch (error: WebFunnelException) {
      if (session == attachedSession && owner.get() === this) {
        val currentGeneration = Nuxie.features.snapshot.value.identityGeneration
        if (currentGeneration == startGeneration) {
          send("webClaimFailed", error.toWire() + ("identityGeneration" to currentGeneration.toString()))
        }
      }
      throw error
    }
  }
  private fun requireLiveActivity(): android.app.Activity =
    resolveCurrentActivity()
      ?: throw BridgeFailure("missingActivity", "A foreground Activity is required for this Web Funnel operation")
  private fun cacheWebSession(session: WebSession) {
    cachedWebSessions.remove(session.sessionId)
    cachedWebSessions[session.sessionId] = session
    while (cachedWebSessions.size > 64) {
      val oldest = cachedWebSessions.keys.firstOrNull() ?: break
      cachedWebSessions.remove(oldest)
    }
  }
  private fun markWebSessionOpened(sessionId: String) {
    cachedWebSessions.remove(sessionId)
    openedWebSessions.remove(sessionId)
    openedWebSessions.add(sessionId)
    while (openedWebSessions.size > 64) {
      val oldest = openedWebSessions.firstOrNull() ?: break
      openedWebSessions.remove(oldest)
    }
  }
  private fun clearWebSessionCache() {
    cachedWebSessions.clear()
    openedWebSessions.clear()
  }
  private fun resolveWebSession(input: JSONObject): WebSession {
    val sessionId = input.nullableString("sessionId") ?: throw BridgeFailure("invalidArgument", "Missing sessionId")
    val sessionUrl = input.nullableString("sessionUrl") ?: throw BridgeFailure("invalidArgument", "Missing sessionUrl")
    if (!input.has("expiresAtMs") || input.isNull("expiresAtMs")) throw BridgeFailure("invalidArgument", "Missing expiresAtMs")
    val expiresAtMs = input.getLong("expiresAtMs")
    val precreatedStripeSessionId = input.nullableString("precreatedStripeSessionId")
    if (openedWebSessions.contains(sessionId)) {
      throw WebFunnelException(
        code = "web_session_not_openable",
        message = "Web session has already been opened; prepare a fresh session.",
        statusCode = 409,
        isRetryable = false,
      )
    }
    val cached = cachedWebSessions[sessionId]
    if (cached != null &&
      cached.sessionUrl == sessionUrl &&
      cached.expiresAtMillis == expiresAtMs &&
      cached.precreatedStripeSessionId == precreatedStripeSessionId
    ) {
      return cached
    }
    throw WebFunnelException(
      code = "web_session_identity_mismatch",
      message = "Web session is no longer active or belongs to a different account; prepare a fresh session.",
      isRetryable = false,
    )
  }
  private fun hasFeature(session: String, featureId: String, options: String, promise: Promise) = run(promise, session) {
    val input = JSONObject(options)
    val result = Nuxie.hasFeature(featureId, positiveInt(input, "requiredBalance", 1), input.optBoolean("refresh", false))
    JSONObject(result.toWire()).toString()
  }
  private fun spendFeature(session: String, featureId: String, options: String, promise: Promise) = run(promise, session) {
    val input = JSONObject(options)
    val result = Nuxie.spendFeature(featureId, positiveInt(input, "amount", 1), input.getString("operation"))
    JSONObject(mapOf(
      "featureId" to result.featureId,
      "operation" to result.operation,
      "amount" to result.amount,
      "spent" to result.spent,
      "reason" to result.reason,
      "balance" to result.balance,
      "unlimited" to result.unlimited,
    )).toString()
  }
  private fun refreshFeatures(session: String, promise: Promise) = run(promise, session) {
    val refreshed = Nuxie.refreshFeatures()
    JSONObject(mapOf("all" to refreshed.mapValues { it.value.toWire() })).toString()
  }
  private fun restorePurchases(session: String, promise: Promise) = run(promise, session) {
    JSONObject(when(Nuxie.restorePurchases()) {
      RestoreResult.Restored -> mapOf("type" to "restored")
      RestoreResult.NoPurchases -> mapOf("type" to "noPurchases")
      is RestoreResult.Failed -> mapOf("type" to "failed", "message" to "Restore failed")
    }).toString()
  }
  private fun completePurchase(session: String, requestId: String, result: String, promise: Promise) = run(promise, session) { purchases.completePurchase(requestId, JSONObject(result).toMap()); null }
  private fun completeRestore(session: String, requestId: String, result: String, promise: Promise) = run(promise, session) { purchases.completeRestore(requestId, JSONObject(result).toMap()); null }
}
private class BridgeFailure(val code: String, message: String) : IllegalStateException(message)
private fun positiveInt(input: JSONObject, key: String, defaultValue: Int): Int {
  if (!input.has(key) || input.isNull(key)) return defaultValue
  val value = input.getInt(key)
  if (value < 1) throw BridgeFailure("invalidArgument", "$key must be a positive integer")
  return value
}
private fun FeatureAccess.toWire() = mapOf(
  "featureId" to featureId,
  "allowed" to allowed,
  "isMetered" to isMetered,
  "unlimited" to unlimited,
  "balance" to balance,
  "endsAtMs" to endsAtMillis,
  "staleAtMs" to staleAtMillis,
)
private fun FeatureInfo.Snapshot.toWire(): Map<String, Any?> = mapOf("identityGeneration" to identityGeneration.toString(), "revision" to revision.toString(),
  "state" to when(state) { FeatureInfo.State.Unknown -> "unknown"; FeatureInfo.State.Ready -> "ready"; FeatureInfo.State.Reconciling -> "reconciling" },
  "all" to all.mapValues { it.value.toWire() })
private fun JSONObject.toMap(): Map<String, Any?> = keys().asSequence().associateWith { key -> jsonValue(get(key)) }
private fun jsonValue(value: Any?): Any? = when(value) {
  JSONObject.NULL -> null
  is JSONObject -> value.toMap()
  is JSONArray -> (0 until value.length()).map { jsonValue(value.get(it)) }
  else -> value
}
private fun JSONObject.nullableString(key: String): String? = if (!has(key) || isNull(key)) null else getString(key)
private fun AppActionValue.toWire(): Any = when(this) {
  is AppActionValue.String -> value
  is AppActionValue.Int -> value
  is AppActionValue.Double -> value
  is AppActionValue.Bool -> value
}
private fun toJsonObject(map: Map<*, *>): JSONObject = JSONObject().apply {
  for ((k, v) in map) {
    if (k is String) put(k, toJsonCompatible(v))
  }
}
private fun toJsonCompatible(value: Any?): Any = when (value) {
  null -> JSONObject.NULL
  is JSONObject, is JSONArray -> value
  is Boolean, is Int, is Long, is String -> value
  is Double -> if (value.isFinite()) value else JSONObject.NULL
  is Float -> if (value.isFinite()) value.toDouble() else JSONObject.NULL
  is Number -> {
    val dbl = value.toDouble()
    if (dbl.isFinite()) dbl else JSONObject.NULL
  }
  is Map<*, *> -> toJsonObject(value)
  is Iterable<*> -> JSONArray().apply { for (item in value) put(toJsonCompatible(item)) }
  is Array<*> -> JSONArray().apply { for (item in value) put(toJsonCompatible(item)) }
  else -> value.toString()
}
private fun WebFunnelException.toWire(): Map<String, Any?> = buildMap {
  put("isWebFunnelError", true)
  put("code", code)
  put("message", message)
  put("isRetryable", isRetryable)
  statusCode?.let { put("statusCode", it) }
  manageUrl?.let { put("manageUrl", it) }
  retryAfterMillis?.let { put("retryAfterMs", it) }
}
private fun WebClaimRedemptionResult.toWire(): Map<String, Any?> = mapOf(
  "status" to status,
  "outcome" to outcome,
  "kind" to kind,
  "isWebSessionReturn" to isWebSessionReturn,
  "personId" to personId,
  "verifiedEmail" to verifiedEmail,
  "stripeCustomerId" to stripeCustomerId,
  "entitlements" to entitlements,
  "features" to features.mapValues { (_, access) ->
    mapOf("active" to access.active, "unlimited" to access.unlimited, "balance" to access.balance, "endsAtMs" to access.endsAtMillis)
  },
  "customerProperties" to customerProperties,
  "webContext" to webContext?.let { ctx ->
    mapOf(
      "experienceId" to ctx.experienceId,
      "productId" to ctx.productId,
      "returnScreen" to ctx.returnScreen,
      "quizAnswers" to ctx.quizAnswers.mapValues { (_, v) -> v.toWire() },
      "attribution" to ctx.attribution,
      "values" to ctx.values.mapValues { (_, v) -> v.toWire() },
    )
  },
  "authoredExperienceId" to authoredExperienceId,
  "returnRoute" to returnRoute,
  "returnParams" to returnParams,
  "returnMode" to returnMode?.wireValue,
  "persistedState" to persistedState,
  "sessionId" to sessionId,
  "cancelled" to cancelled,
)
private fun WebSession.toWire(): Map<String, Any?> = mapOf(
  "sessionId" to sessionId,
  "sessionUrl" to sessionUrl,
  "expiresAtMs" to expiresAtMillis,
  "precreatedStripeSessionId" to precreatedStripeSessionId,
)
private fun WebSessionStatus.toWire(): Map<String, Any?> = mapOf(
  "sessionId" to sessionId,
  "status" to status.wireValue,
  "authoredExperienceId" to authoredExperienceId,
  "targetRoute" to targetRoute,
  "returnRoute" to returnRoute,
  "returnParams" to returnParams,
  "returnMode" to returnMode?.wireValue,
  "persistedState" to persistedState,
  "claimToken" to claimToken,
  "completedAtMs" to completedAtMillis,
  "expiresAtMs" to expiresAtMillis,
)
private fun parseWebSessionRequest(input: JSONObject): WebSessionRequest {
  val targetParams = if (input.has("targetParams") && !input.isNull("targetParams")) {
    val obj = input.optJSONObject("targetParams")
      ?: throw BridgeFailure("invalidArgument", "targetParams must be an object")
    val map = LinkedHashMap<String, String>()
    val keys = obj.keys()
    while (keys.hasNext()) {
      val key = keys.next()
      val item = obj.get(key)
      if (item !is String) throw BridgeFailure("invalidArgument", "targetParams.$key must be a string")
      map[key] = item
    }
    map
  } else {
    null
  }
  val persistedState = if (input.has("persistedState") && !input.isNull("persistedState")) {
    val obj = input.optJSONObject("persistedState")
      ?: throw BridgeFailure("invalidArgument", "persistedState must be an object")
    obj.toMap()
  } else {
    null
  }
  return WebSessionRequest(
    authoredExperienceId = input.nullableString("authoredExperienceId"),
    experienceId = input.nullableString("experienceId"),
    experienceVersionId = input.nullableString("experienceVersionId"),
    targetRoute = input.nullableString("targetRoute"),
    targetParams = targetParams,
    targetQuery = input.nullableString("targetQuery"),
    persistedState = persistedState,
    productId = input.nullableString("productId"),
    locale = input.nullableString("locale"),
    customerEmail = input.nullableString("customerEmail"),
  )
}
