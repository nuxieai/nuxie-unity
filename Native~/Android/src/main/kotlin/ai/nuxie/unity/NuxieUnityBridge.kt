package ai.nuxie.unity

import ai.nuxie.sdk.*
import ai.nuxie.sdk.billing.PurchaseHandlingMode
import ai.nuxie.sdk.billing.RestoreResult
import ai.nuxie.sdk.features.FeatureAccess
import ai.nuxie.sdk.features.FeatureInfo
import ai.nuxie.sdk.webfunnel.WebBreakoutRequest
import ai.nuxie.sdk.webfunnel.WebBreakoutSession
import ai.nuxie.sdk.webfunnel.WebClaimRedemptionResult
import ai.nuxie.sdk.webfunnel.WebFunnelException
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
  private val cachedBreakoutSessions = LinkedHashMap<String, WebBreakoutSession>()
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
      snapshotJob?.cancel(); purchases.cancelPending("runtime_invalidated"); cachedBreakoutSessions.clear()
      standalone.cancelAll("runtime_invalidated")
      session = null
      if (owner.get() === this@NuxieUnityBridge) { owner.clear(); if (Nuxie.listener === listener) Nuxie.listener = null }
      scope.cancel()
    }
  }
  private class Promise(private val id: String, private val callback: Callback) {
    fun resolve(value: Any?) { callback.onMessage(JSONObject(mapOf("requestId" to id, "result" to (value ?: JSONObject.NULL))).toString()) }
    fun reject(code: String, message: String?, error: Exception) {
      val payload = mutableMapOf<String, Any?>("code" to code, "message" to (message ?: "Native operation failed"))
      if (error is WebFunnelException) {
        payload["isWebFunnelError"] = true
        payload["isRetryable"] = error.isRetryable
        error.statusCode?.let { payload["statusCode"] = it }
        error.manageUrl?.let { payload["manageUrl"] = it }
        error.retryAfterMillis?.let { payload["retryAfterMs"] = it }
      }
      callback.onMessage(JSONObject(mapOf("requestId" to id, "error" to payload)).toString())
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
        "redeemWebClaim" -> redeemWebClaim(s, a.getString("token"), promise)
        "prepareWebBreakout" -> prepareWebBreakout(s, a.getString("request"), promise)
        "openWebBreakout" -> openWebBreakout(s, a.getString("breakoutSession"), promise)
        "startWebBreakout" -> startWebBreakout(s, a.getString("request"), promise)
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
    callback.onMessage(JSONObject(mapOf("session" to attached, "name" to name, "payload" to payload)).toString())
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
          is UnityNuxBridgeFailure -> error.code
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
    purchases.cancelPending("session_replaced"); snapshotJob?.cancel(); cachedBreakoutSessions.clear()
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
        webCheckoutRouting = if (input.optString("webCheckoutRouting") == "prefer_web_breakout") {
          WebCheckoutRouting.PREFER_WEB_BREAKOUT
        } else {
          WebCheckoutRouting.EXPERIENCE_CONTROLLED
        }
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
    snapshotJob?.cancel(); purchases.cancelPending("shutdown"); cachedBreakoutSessions.clear()
    Nuxie.shutdownAndAwait()
    if (Nuxie.listener === listener) Nuxie.listener = null
    this.session = null; owner.clear(); configurationKey = null; null
  }
  private fun identify(session: String, customerId: String, properties: String, promise: Promise) = run(promise, session) {
    cachedBreakoutSessions.clear()
    val options = JSONObject(properties)
    Nuxie.identify(customerId, options.optJSONObject("properties")?.toMap(), options.optJSONObject("propertiesSetOnce")?.toMap()); JSONObject(Nuxie.features.snapshot.value.toWire()).toString()
  }
  private fun reset(session: String, promise: Promise) = run(promise, session) {
    cachedBreakoutSessions.clear()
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
    val result = Nuxie.handleDeepLink(url, param)
    JSONObject(mapOf("result" to result?.toWire())).toString()
  }
  private fun handleIntent(session: String, options: String, promise: Promise) = run(promise, session) {
    val activity = requireLiveActivity()
    val param = JSONObject(options).nullableString("claimQueryParameter")
    val result = Nuxie.handleIntent(activity.intent, param)
    JSONObject(mapOf("result" to result?.toWire())).toString()
  }
  private fun redeemWebClaim(session: String, token: String, promise: Promise) = run(promise, session) {
    JSONObject(Nuxie.redeemWebClaim(token).toWire()).toString()
  }
  private fun prepareWebBreakout(session: String, request: String, promise: Promise) = run(promise, session) {
    val prepared = Nuxie.prepareWebBreakout(parseBreakoutRequest(JSONObject(request)))
    cacheBreakoutSession(prepared)
    JSONObject(prepared.toWire()).toString()
  }
  private fun openWebBreakout(session: String, breakoutSession: String, promise: Promise) = run(promise, session) {
    val activity = requireLiveActivity()
    Nuxie.openWebBreakout(activity, resolveBreakoutSession(JSONObject(breakoutSession)))
    null
  }
  private fun startWebBreakout(session: String, request: String, promise: Promise) = run(promise, session) {
    val activity = requireLiveActivity()
    val started = Nuxie.startWebBreakout(activity, parseBreakoutRequest(JSONObject(request)))
    cacheBreakoutSession(started)
    JSONObject(started.toWire()).toString()
  }
  private fun requireLiveActivity(): android.app.Activity {
    val activity = activityReference.get()
    if (activity == null || activity.isFinishing || activity.isDestroyed) {
      throw BridgeFailure("missingActivity", "A foreground Activity is required for this Web Funnel operation")
    }
    return activity
  }
  private fun cacheBreakoutSession(session: WebBreakoutSession) {
    cachedBreakoutSessions.remove(session.breakoutId)
    cachedBreakoutSessions[session.breakoutId] = session
    while (cachedBreakoutSessions.size > 64) {
      val oldest = cachedBreakoutSessions.keys.firstOrNull() ?: break
      cachedBreakoutSessions.remove(oldest)
    }
  }
  private fun resolveBreakoutSession(input: JSONObject): WebBreakoutSession {
    val breakoutId = input.nullableString("breakoutId") ?: throw BridgeFailure("invalidArgument", "Missing breakoutId")
    val entryUrl = input.nullableString("entryUrl") ?: throw BridgeFailure("invalidArgument", "Missing entryUrl")
    if (!input.has("expiresAtMs") || input.isNull("expiresAtMs")) throw BridgeFailure("invalidArgument", "Missing expiresAtMs")
    val expiresAtMs = input.getLong("expiresAtMs")
    val cached = cachedBreakoutSessions[breakoutId]
    if (cached != null && cached.entryUrl == entryUrl && cached.expiresAtMillis == expiresAtMs) return cached
    throw WebFunnelException(
      code = "breakout_identity_mismatch",
      message = "Breakout checkout session is no longer active or belongs to a different account; prepare a fresh session.",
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
private fun WebClaimRedemptionResult.toWire(): Map<String, Any?> = mapOf(
  "status" to status,
  "outcome" to outcome,
  "kind" to kind,
  "isBreakoutReturn" to isBreakoutReturn,
  "personId" to personId,
  "verifiedEmail" to verifiedEmail,
  "stripeCustomerId" to stripeCustomerId,
  "entitlements" to entitlements,
  "features" to features.mapValues { (_, access) ->
    mapOf("active" to access.active, "unlimited" to access.unlimited, "balance" to access.balance, "endsAtMs" to access.endsAtMillis)
  },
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
  "breakoutId" to breakoutId,
)
private fun WebBreakoutSession.toWire(): Map<String, Any?> = mapOf(
  "breakoutId" to breakoutId,
  "entryUrl" to entryUrl,
  "expiresAtMs" to expiresAtMillis,
)
private fun parseBreakoutRequest(input: JSONObject): WebBreakoutRequest {
  val experienceId = input.nullableString("experienceId")?.trim()
  val productId = input.nullableString("productId")?.trim()
  if (experienceId.isNullOrEmpty() || productId.isNullOrEmpty()) throw BridgeFailure("invalidArgument", "experienceId and productId are required")
  val state = LinkedHashMap<String, AppActionValue>()
  input.optJSONObject("screenState")?.let { obj ->
    val keys = obj.keys()
    while (keys.hasNext()) {
      val key = keys.next()
      val item = obj.get(key)
      state[key] = when (item) {
        is String -> AppActionValue.String(item)
        is Boolean -> AppActionValue.Bool(item)
        is Int -> AppActionValue.Int(item.toLong())
        is Long -> AppActionValue.Int(item)
        is Number -> {
          val dbl = item.toDouble()
          if (!dbl.isFinite()) throw BridgeFailure("invalidArgument", "screenState.$key must be finite")
          if (dbl % 1.0 == 0.0 && dbl >= -9007199254740991.0 && dbl <= 9007199254740991.0) AppActionValue.Int(dbl.toLong()) else AppActionValue.Double(dbl)
        }
        else -> throw BridgeFailure("invalidArgument", "screenState.$key must be a scalar value")
      }
    }
  }
  return WebBreakoutRequest(
    experienceId = experienceId,
    productId = productId,
    variantId = input.nullableString("variantId"),
    locale = input.nullableString("locale"),
    screenState = state,
    customerEmail = input.nullableString("customerEmail"),
  )
}
