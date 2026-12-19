using System;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Nuxie.Unity
{
    /// <summary>
    /// Immutable point-in-time diagnostic snapshot of the Unity SDK client state,
    /// bridge contract, feature snapshot metadata, and active lifecycle flags.
    /// Safe to log or attach to support tickets (never contains API keys or user properties).
    /// </summary>
    public sealed class NuxieDiagnostics
    {
        public string Platform { get; }
        public string WrapperVersion { get; }
        public string NativeVersion { get; }
        public int BridgeContractVersion { get; }
        public NuxieStatusKind Status { get; }
        public string LastErrorCode { get; }
        public string LastErrorMessage { get; }
        public bool IsDetached { get; }
        public bool IsShuttingDown { get; }
        public bool IsChangingIdentity { get; }
        public bool HasActiveSession { get; }
        public bool ExternalBillingEnabled { get; }
        public NuxieEnvironment? Environment { get; }
        public NuxieLogLevel? LogLevel { get; }
        public bool? ExperiencesEnabled { get; }
        public FeatureStateKind FeatureState { get; }
        public ulong IdentityGeneration { get; }
        public ulong FeatureRevision { get; }
        public int CachedFeatureCount { get; }
        public int PendingCommerceRequestCount { get; }
        public int ObserverCount { get; }
        public DateTimeOffset CapturedAtUtc { get; }

        public NuxieDiagnostics(
            string platform,
            string wrapperVersion,
            string nativeVersion,
            int bridgeContractVersion,
            NuxieStatusKind status,
            string lastErrorCode,
            string lastErrorMessage,
            bool isDetached,
            bool isShuttingDown,
            bool isChangingIdentity,
            bool hasActiveSession,
            bool externalBillingEnabled,
            NuxieEnvironment? environment,
            NuxieLogLevel? logLevel,
            bool? experiencesEnabled,
            FeatureStateKind featureState,
            ulong identityGeneration,
            ulong featureRevision,
            int cachedFeatureCount,
            int pendingCommerceRequestCount,
            int observerCount,
            DateTimeOffset capturedAtUtc)
        {
            Platform = platform ?? "unknown";
            WrapperVersion = wrapperVersion ?? "";
            NativeVersion = nativeVersion;
            BridgeContractVersion = bridgeContractVersion;
            Status = status;
            LastErrorCode = lastErrorCode;
            LastErrorMessage = lastErrorMessage;
            IsDetached = isDetached;
            IsShuttingDown = isShuttingDown;
            IsChangingIdentity = isChangingIdentity;
            HasActiveSession = hasActiveSession;
            ExternalBillingEnabled = externalBillingEnabled;
            Environment = environment;
            LogLevel = logLevel;
            ExperiencesEnabled = experiencesEnabled;
            FeatureState = featureState;
            IdentityGeneration = identityGeneration;
            FeatureRevision = featureRevision;
            CachedFeatureCount = cachedFeatureCount;
            PendingCommerceRequestCount = pendingCommerceRequestCount;
            ObserverCount = observerCount;
            CapturedAtUtc = capturedAtUtc;
        }

        public string ToJson(bool indented = false)
        {
            var obj = new JObject
            {
                ["platform"] = Platform,
                ["wrapperVersion"] = WrapperVersion,
                ["nativeVersion"] = NativeVersion != null ? (JToken)NativeVersion : JValue.CreateNull(),
                ["bridgeContractVersion"] = BridgeContractVersion,
                ["status"] = Status.ToString(),
                ["lastErrorCode"] = LastErrorCode != null ? (JToken)LastErrorCode : JValue.CreateNull(),
                ["lastErrorMessage"] = LastErrorMessage != null ? (JToken)LastErrorMessage : JValue.CreateNull(),
                ["isDetached"] = IsDetached,
                ["isShuttingDown"] = IsShuttingDown,
                ["isChangingIdentity"] = IsChangingIdentity,
                ["hasActiveSession"] = HasActiveSession,
                ["externalBillingEnabled"] = ExternalBillingEnabled,
                ["environment"] = Environment.HasValue ? (JToken)Environment.Value.ToString() : JValue.CreateNull(),
                ["logLevel"] = LogLevel.HasValue ? (JToken)LogLevel.Value.ToString() : JValue.CreateNull(),
                ["experiencesEnabled"] = ExperiencesEnabled.HasValue ? (JToken)ExperiencesEnabled.Value : JValue.CreateNull(),
                ["featureState"] = FeatureState.ToString(),
                ["identityGeneration"] = IdentityGeneration.ToString(CultureInfo.InvariantCulture),
                ["featureRevision"] = FeatureRevision.ToString(CultureInfo.InvariantCulture),
                ["cachedFeatureCount"] = CachedFeatureCount,
                ["pendingCommerceRequestCount"] = PendingCommerceRequestCount,
                ["observerCount"] = ObserverCount,
                ["capturedAtUtc"] = CapturedAtUtc.ToString("O", CultureInfo.InvariantCulture),
            };
            return obj.ToString(indented ? Formatting.Indented : Formatting.None);
        }

        public override string ToString() => ToJson(indented: false);
    }
}
