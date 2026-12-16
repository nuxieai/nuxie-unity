package ai.nuxie.unity

import ai.nuxie.sdk.*
import ai.nuxie.sdk.billing.PurchaseHandlingMode
import ai.nuxie.sdk.billing.RestoreResult
import ai.nuxie.sdk.features.FeatureAccess
import ai.nuxie.sdk.features.FeatureInfo
import kotlinx.coroutines.*
import org.json.JSONArray
import org.json.JSONObject
import java.lang.ref.WeakReference

class NuxieUnityBridge(activity: android.app.Activity, private val callback: Callback) {
  interface Callback { fun onMessage(message: String) }
  private val activityReference = WeakReference(activity)
  private val context = activity.applicationContext
  companion object {
    const val NAME = "Nuxie"
    private const val BRIDGE_CONTRACT_VERSION = 2
    private var owner = WeakReference<NuxieUnityBridge>(null)
    private var configurationKey: String? = null
  }
  private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
  private var session: String? = null
  private var snapshotJob: Job? = null
  private val purchases = NuxiePurchaseDelegateBridge(emitEvent = { name, value -> scope.launch { send(name, value) } })
  private val listener = object : NuxieListener {
    override fun onAppActionRequested(sdk: Nuxie, action: AppAction) {
      scope.launch { send("appAction", mapOf("name" to action.name,
        "payload" to action.payload?.mapValues { (_, v) -> when(v) {
          is AppActionValue.String -> v.value; is AppActionValue.Int -> v.value
          is AppActionValue.Double -> v.value; is AppActionValue.Bool -> v.value
        } }, "experience" to mapOf("experienceId" to action.experience.experienceId,
          "experienceVersion" to action.experience.experienceVersion))) }
    }
  }
  fun invalidate() {
    scope.launch {
      snapshotJob?.cancel(); purchases.cancelPending("runtime_invalidated")
      session = null
      if (owner.get() === this@NuxieUnityBridge) { owner.clear(); if (Nuxie.listener === listener) Nuxie.listener = null }
      scope.cancel()
    }
  }
  private class Promise(private val id: String, private val callback: Callback) {
    fun resolve(value: Any?) { callback.onMessage(JSONObject(mapOf("requestId" to id, "result" to (value ?: JSONObject.NULL))).toString()) }
    fun reject(code: String, message: String?, error: Exception) { callback.onMessage(JSONObject(mapOf("requestId" to id, "error" to mapOf("code" to code, "message" to (message ?: "Native operation failed")))).toString()) }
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
        "hasFeature" -> hasFeature(s, a.getString("featureId"), a.getString("options"), promise)
        "spendFeature" -> spendFeature(s, a.getString("featureId"), a.getString("options"), promise)
        "refreshFeatures" -> refreshFeatures(s, promise)
        "restorePurchases" -> restorePurchases(s, promise)
        "completePurchase" -> completePurchase(s, a.getString("requestId"), a.getString("result"), promise)
        "completeRestore" -> completeRestore(s, a.getString("requestId"), a.getString("result"), promise)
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
      } catch (error: Exception) { promise.reject((error as? BridgeFailure)?.code ?: "nativeError", error.message, error) }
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
    purchases.cancelPending("session_replaced"); snapshotJob?.cancel()
    try {
      val activity = activityReference.get()?.takeUnless { it.isDestroyed }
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
    snapshotJob?.cancel(); purchases.cancelPending("shutdown")
    Nuxie.shutdownAndAwait()
    if (Nuxie.listener === listener) Nuxie.listener = null
    this.session = null; owner.clear(); configurationKey = null; null
  }
  private fun identify(session: String, customerId: String, properties: String, promise: Promise) = run(promise, session) {
    val options = JSONObject(properties)
    Nuxie.identify(customerId, options.optJSONObject("properties")?.toMap(), options.optJSONObject("propertiesSetOnce")?.toMap()); JSONObject(Nuxie.features.snapshot.value.toWire()).toString()
  }
  private fun reset(session: String, promise: Promise) = run(promise, session) {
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
