using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

namespace Nuxie.Unity
{
    public enum NuxieEnvironment { Production, Development }
    public enum NuxieLogLevel { Warning, Debug, Info, Error, None }
    public enum NuxieStatusKind { Unconfigured, Configuring, Configured, Failed }
    public enum FeatureStateKind { Unknown, Reconciling, Ready }
    public enum WebReturnMode { Push, Replace, Go }
    public enum WebSessionLifecycleStatus { Prepared, Opened, Completed, Cancelled, Expired }
    internal static class ModelCollections
    {
        internal static IReadOnlyDictionary<string, string> CopyStringMap(IReadOnlyDictionary<string, string> source)
        {
            var copy = new Dictionary<string, string>();
            if (source != null)
            {
                foreach (var pair in source) copy.Add(pair.Key, pair.Value);
            }
            return new ReadOnlyDictionary<string, string>(copy);
        }
        internal static IReadOnlyDictionary<string, object> CopyObjectMap(IReadOnlyDictionary<string, object> source)
        {
            var copy = new Dictionary<string, object>();
            if (source != null)
            {
                var seen = new HashSet<object> { source };
                foreach (var pair in source) copy.Add(pair.Key, FreezeValue(pair.Value, seen, 1));
            }
            return new ReadOnlyDictionary<string, object>(copy);
        }
        private static bool IsImmutableJsonScalar(object value) =>
            value is string || value is bool || value is byte || value is sbyte || value is short || value is ushort ||
            value is int || value is uint || value is long || value is ulong || value is float || value is double || value is decimal;
        private static object FreezeValue(object value, HashSet<object> seen, int depth)
        {
            if (value == null || IsImmutableJsonScalar(value)) return value;
            if (depth > 32) throw new ArgumentException("Nested collection exceeds maximum depth");
            if (!seen.Add(value)) throw new ArgumentException("Nested collection contains a cycle");
            try
            {
                if (value is IReadOnlyDictionary<string, object> roMap)
                {
                    var copy = new Dictionary<string, object>();
                    foreach (var pair in roMap) copy.Add(pair.Key, FreezeValue(pair.Value, seen, depth + 1));
                    return new ReadOnlyDictionary<string, object>(copy);
                }
                if (value is IDictionary<string, object> dict)
                {
                    var copy = new Dictionary<string, object>();
                    foreach (var pair in dict) copy.Add(pair.Key, FreezeValue(pair.Value, seen, depth + 1));
                    return new ReadOnlyDictionary<string, object>(copy);
                }
                if (value is System.Collections.IDictionary nonGenericDict)
                {
                    var copy = new Dictionary<string, object>();
                    foreach (System.Collections.DictionaryEntry entry in nonGenericDict)
                    {
                        if (!(entry.Key is string key)) throw new ArgumentException("Nested dictionary keys must be strings");
                        copy.Add(key, FreezeValue(entry.Value, seen, depth + 1));
                    }
                    return new ReadOnlyDictionary<string, object>(copy);
                }
                if (value is System.Collections.IList list)
                {
                    var copy = new List<object>(list.Count);
                    foreach (var item in list) copy.Add(FreezeValue(item, seen, depth + 1));
                    return copy.AsReadOnly();
                }
                throw new ArgumentException("Unsupported nested value type: " + value.GetType().Name);
            }
            finally { seen.Remove(value); }
        }
    }
    public class NuxieException : Exception
    {
        public string Code { get; }
        public NuxieException(string code, string message, Exception inner = null) : base(message, inner) { Code = code; }
    }
    public sealed class WebFunnelException : NuxieException
    {
        public int? StatusCode { get; }
        public string ManageUrl { get; }
        public long? RetryAfterMs { get; }
        public bool IsRetryable { get; }
        public WebFunnelException(string code, string message, int? statusCode = null, string manageUrl = null,
            long? retryAfterMs = null, bool isRetryable = false, Exception inner = null) : base(code, message, inner)
        { StatusCode = statusCode; ManageUrl = manageUrl; RetryAfterMs = retryAfterMs; IsRetryable = isRetryable; }
    }
    public sealed class NuxieOptions
    {
        public string IosApiKey { get; set; }
        public string AndroidApiKey { get; set; }
        public NuxieEnvironment Environment { get; set; }
        public NuxieLogLevel LogLevel { get; set; } = NuxieLogLevel.Warning;
        public bool ExperiencesEnabled { get; set; } = true;
        public NuxieBilling Billing { get; set; } = NuxieBilling.Native;
    }
    public sealed class IdentityOptions
    {
        public IReadOnlyDictionary<string, object> Properties { get; set; }
        public IReadOnlyDictionary<string, object> PropertiesSetOnce { get; set; }
    }
    public sealed class FeatureQuery
    {
        public int RequiredBalance { get; set; } = 1;
        public bool Refresh { get; set; }
    }
    public sealed class FeatureSpend
    {
        public int Amount { get; set; } = 1;
        public string Operation { get; set; }
    }
    public sealed class NuxieStatus
    {
        public NuxieStatusKind State { get; }
        public NuxieException Error { get; }
        public string WrapperVersion => "0.15.0";
        public string NativeVersion { get; }
        public NuxieStatus(NuxieStatusKind state, string nativeVersion = null, NuxieException error = null)
        { State = state; NativeVersion = nativeVersion; Error = error; }
    }
    public sealed class Identity
    {
        public string CustomerId { get; }
        public string AnonymousId { get; }
        public bool IsIdentified { get; }
        public Identity(string customerId, string anonymousId, bool isIdentified)
        { CustomerId = customerId; AnonymousId = anonymousId; IsIdentified = isIdentified; }
    }
    public sealed class FeatureAccess : IEquatable<FeatureAccess>
    {
        public string FeatureId { get; }
        public bool Allowed { get; }
        public bool IsMetered { get; }
        public bool Unlimited { get; }
        public int? Balance { get; }
        public long? EndsAtMs { get; }
        public long? StaleAtMs { get; }
        public bool HasAccess => Allowed;
        public bool HasBalance => Unlimited || (Balance ?? 0) > 0;
        public FeatureAccess(string featureId, bool allowed, bool isMetered = false, bool unlimited = false,
            int? balance = null, long? endsAtMs = null, long? staleAtMs = null)
        { FeatureId = featureId; Allowed = allowed; IsMetered = isMetered; Unlimited = unlimited; Balance = balance; EndsAtMs = endsAtMs; StaleAtMs = staleAtMs; }
        public bool CanAfford(int requiredBalance = 1) => Allowed && (!IsMetered || Unlimited || (Balance ?? 0) >= Math.Max(1, requiredBalance));
        public bool Equals(FeatureAccess other) => other != null && FeatureId == other.FeatureId && Allowed == other.Allowed && IsMetered == other.IsMetered && Unlimited == other.Unlimited && Balance == other.Balance && EndsAtMs == other.EndsAtMs && StaleAtMs == other.StaleAtMs;
        public override bool Equals(object other) => Equals(other as FeatureAccess);
        public override int GetHashCode() => (FeatureId, Allowed, IsMetered, Unlimited, Balance, EndsAtMs, StaleAtMs).GetHashCode();
    }
    public sealed class FeatureSnapshot
    {
        public FeatureStateKind State { get; }
        public ulong IdentityGeneration { get; }
        public ulong Revision { get; }
        public IReadOnlyDictionary<string, FeatureAccess> All { get; }
        public FeatureSnapshot(FeatureStateKind state, ulong generation, ulong revision, IDictionary<string, FeatureAccess> all)
        { State = state; IdentityGeneration = generation; Revision = revision; All = new ReadOnlyDictionary<string, FeatureAccess>(new Dictionary<string, FeatureAccess>(all)); }
        internal static FeatureSnapshot Empty(ulong generation = 0) => new FeatureSnapshot(FeatureStateKind.Unknown, generation, 0, new Dictionary<string, FeatureAccess>());
    }
    public sealed class FeatureState
    {
        public FeatureStateKind State { get; }
        public FeatureAccess Access { get; }
        public FeatureState(FeatureStateKind state, FeatureAccess access) { State = state; Access = access; }
    }
    public sealed class SpendResult
    {
        public string FeatureId { get; }
        public string Operation { get; }
        public int Amount { get; }
        public bool Spent { get; }
        public string Reason { get; }
        public int Balance { get; }
        public bool Unlimited { get; }
        public SpendResult(string featureId, string operation, int amount, bool spent, string reason, int balance, bool unlimited)
        { FeatureId = featureId; Operation = operation; Amount = amount; Spent = spent; Reason = reason; Balance = balance; Unlimited = unlimited; }
    }
    public sealed class ExperienceRef
    {
        public string ExperienceId { get; }
        public string ExperienceVersion { get; }
        public ExperienceRef(string id, string version = null) { ExperienceId = id; ExperienceVersion = version; }
    }
    public sealed class AppAction
    {
        public string Name { get; }
        public IReadOnlyDictionary<string, object> Payload { get; }
        public ExperienceRef Experience { get; }
        internal AppAction(string name, IReadOnlyDictionary<string, object> payload, ExperienceRef experience) { Name = name; Payload = payload; Experience = experience; }
    }
    public sealed class WebClaimFeatureAccess : IEquatable<WebClaimFeatureAccess>
    {
        public bool Active { get; }
        public bool Unlimited { get; }
        public int? Balance { get; }
        public long? EndsAtMs { get; }
        public WebClaimFeatureAccess(bool active, bool unlimited = false, int? balance = null, long? endsAtMs = null)
        { Active = active; Unlimited = unlimited; Balance = balance; EndsAtMs = endsAtMs; }
        public bool Equals(WebClaimFeatureAccess other) => other != null && Active == other.Active && Unlimited == other.Unlimited && Balance == other.Balance && EndsAtMs == other.EndsAtMs;
        public override bool Equals(object other) => Equals(other as WebClaimFeatureAccess);
        public override int GetHashCode() => (Active, Unlimited, Balance, EndsAtMs).GetHashCode();
    }
    public sealed class WebClaimContext
    {
        public string ExperienceId { get; }
        public string ProductId { get; }
        public string ReturnScreen { get; }
        public IReadOnlyDictionary<string, object> QuizAnswers { get; }
        public IReadOnlyDictionary<string, string> Attribution { get; }
        public IReadOnlyDictionary<string, object> Values { get; }
        public WebClaimContext(string experienceId = null, string productId = null, string returnScreen = null,
            IDictionary<string, object> quizAnswers = null, IDictionary<string, string> attribution = null, IDictionary<string, object> values = null)
        {
            ExperienceId = experienceId; ProductId = productId; ReturnScreen = returnScreen;
            QuizAnswers = new ReadOnlyDictionary<string, object>(quizAnswers != null ? new Dictionary<string, object>(quizAnswers) : new Dictionary<string, object>());
            Attribution = new ReadOnlyDictionary<string, string>(attribution != null ? new Dictionary<string, string>(attribution) : new Dictionary<string, string>());
            Values = new ReadOnlyDictionary<string, object>(values != null ? new Dictionary<string, object>(values) : new Dictionary<string, object>());
        }
    }
    public sealed class WebClaimRedemptionResult
    {
        public string Status { get; }
        public string Outcome { get; }
        public string Kind { get; }
        public bool IsWebSessionReturn => Kind == "web_session_return";
        public string PersonId { get; }
        public string VerifiedEmail { get; }
        public string StripeCustomerId { get; }
        public IReadOnlyDictionary<string, bool> Entitlements { get; }
        public IReadOnlyDictionary<string, WebClaimFeatureAccess> Features { get; }
        public IReadOnlyDictionary<string, object> CustomerProperties { get; }
        public WebClaimContext WebContext { get; }
        public string AuthoredExperienceId { get; }
        public string ReturnRoute { get; }
        public IReadOnlyDictionary<string, string> ReturnParams { get; }
        public WebReturnMode? ReturnMode { get; }
        public IReadOnlyDictionary<string, object> PersistedState { get; }
        public string SessionId { get; }
        public bool Cancelled { get; }
        public WebClaimRedemptionResult(string status, string outcome, string kind, string personId = null,
            string verifiedEmail = null, string stripeCustomerId = null, IDictionary<string, bool> entitlements = null,
            IDictionary<string, WebClaimFeatureAccess> features = null, IReadOnlyDictionary<string, object> customerProperties = null,
            WebClaimContext webContext = null, string authoredExperienceId = null, string returnRoute = null,
            IReadOnlyDictionary<string, string> returnParams = null, WebReturnMode? returnMode = null,
            IReadOnlyDictionary<string, object> persistedState = null, string sessionId = null, bool cancelled = false)
        {
            Status = status; Outcome = outcome; Kind = kind; PersonId = personId; VerifiedEmail = verifiedEmail;
            StripeCustomerId = stripeCustomerId;
            Entitlements = new ReadOnlyDictionary<string, bool>(entitlements != null ? new Dictionary<string, bool>(entitlements) : new Dictionary<string, bool>());
            Features = new ReadOnlyDictionary<string, WebClaimFeatureAccess>(features != null ? new Dictionary<string, WebClaimFeatureAccess>(features) : new Dictionary<string, WebClaimFeatureAccess>());
            CustomerProperties = ModelCollections.CopyObjectMap(customerProperties);
            WebContext = webContext;
            AuthoredExperienceId = authoredExperienceId;
            ReturnRoute = returnRoute;
            ReturnParams = returnParams != null ? ModelCollections.CopyStringMap(returnParams) : null;
            ReturnMode = returnMode;
            PersistedState = persistedState != null ? ModelCollections.CopyObjectMap(persistedState) : null;
            SessionId = sessionId;
            Cancelled = cancelled;
        }
    }
    public sealed class WebSessionRequest
    {
        public string AuthoredExperienceId { get; set; }
        public string ExperienceId { get; set; }
        public string ExperienceVersionId { get; set; }
        public string TargetRoute { get; set; }
        public IReadOnlyDictionary<string, string> TargetParams { get; set; }
        public string TargetQuery { get; set; }
        public IReadOnlyDictionary<string, object> PersistedState { get; set; }
        public string ProductId { get; set; }
        public string Locale { get; set; }
        public string CustomerEmail { get; set; }
    }
    public sealed class WebSession : IEquatable<WebSession>
    {
        public string SessionId { get; }
        public string SessionUrl { get; }
        public long ExpiresAtMs { get; }
        public string PrecreatedStripeSessionId { get; }
        public WebSession(string sessionId, string sessionUrl, long expiresAtMs, string precreatedStripeSessionId = null)
        { SessionId = sessionId; SessionUrl = sessionUrl; ExpiresAtMs = expiresAtMs; PrecreatedStripeSessionId = precreatedStripeSessionId; }
        public bool Equals(WebSession other) => other != null && SessionId == other.SessionId && SessionUrl == other.SessionUrl && ExpiresAtMs == other.ExpiresAtMs && PrecreatedStripeSessionId == other.PrecreatedStripeSessionId;
        public override bool Equals(object other) => Equals(other as WebSession);
        public override int GetHashCode() => (SessionId, SessionUrl, ExpiresAtMs, PrecreatedStripeSessionId).GetHashCode();
    }
    public sealed class WebSessionStatus
    {
        public string SessionId { get; }
        public WebSessionLifecycleStatus Status { get; }
        public string AuthoredExperienceId { get; }
        public string TargetRoute { get; }
        public string ReturnRoute { get; }
        public IReadOnlyDictionary<string, string> ReturnParams { get; }
        public WebReturnMode? ReturnMode { get; }
        public IReadOnlyDictionary<string, object> PersistedState { get; }
        public string ClaimToken { get; }
        public long? CompletedAtMs { get; }
        public long ExpiresAtMs { get; }
        public WebSessionStatus(string sessionId, WebSessionLifecycleStatus status, long expiresAtMs,
            string authoredExperienceId = null, string targetRoute = null, string returnRoute = null,
            IReadOnlyDictionary<string, string> returnParams = null, WebReturnMode? returnMode = null,
            IReadOnlyDictionary<string, object> persistedState = null, string claimToken = null, long? completedAtMs = null)
        {
            SessionId = sessionId;
            Status = status;
            ExpiresAtMs = expiresAtMs;
            AuthoredExperienceId = authoredExperienceId;
            TargetRoute = targetRoute;
            ReturnRoute = returnRoute;
            ReturnParams = returnParams != null ? ModelCollections.CopyStringMap(returnParams) : null;
            ReturnMode = returnMode;
            PersistedState = persistedState != null ? ModelCollections.CopyObjectMap(persistedState) : null;
            ClaimToken = claimToken;
            CompletedAtMs = completedAtMs;
        }
    }
    public sealed class StoreProduct
    {
        public string Platform { get; }
        public string ProductId { get; }
        public string StoreProductId { get; }
        public string BasePlanId { get; }
        public string OfferId { get; }
        public string PurchaseOptionId { get; }
        public string PlacementId { get; }
        public string DisplayName { get; }
        public string DisplayPrice { get; }
        public string EligibilityJws { get; }
        /// <summary>Immutable native-selected product metadata, including pricingPhases and introductoryTerms.</summary>
        public IReadOnlyDictionary<string, object> Details { get; }
        internal StoreProduct(IReadOnlyDictionary<string, object> details)
        {
            Details = details;
            Platform = Text("platform"); ProductId = Text("productId"); StoreProductId = Text("storeProductId");
            BasePlanId = Text("basePlanId"); OfferId = Text("offerId"); PurchaseOptionId = Text("purchaseOptionId");
            PlacementId = Text("placementId"); DisplayName = Text("displayName"); DisplayPrice = Text("displayPrice"); EligibilityJws = Text("eligibilityJws");
        }
        private string Text(string key) => Details.TryGetValue(key, out var value) ? value as string : null;
    }
    public enum PurchaseOutcome { Purchased, Cancelled, Pending, Failed }
    public enum RestoreOutcome { Restored, NoPurchases, Failed }
    public sealed class PurchaseResult
    {
        public PurchaseOutcome Outcome { get; }
        public string Message { get; }
        public PurchaseResult(PurchaseOutcome outcome, string message = null) { Outcome = outcome; Message = message; }
    }
    public sealed class RestoreResult
    {
        public RestoreOutcome Outcome { get; }
        public string Message { get; }
        public RestoreResult(RestoreOutcome outcome, string message = null) { Outcome = outcome; Message = message; }
    }
    public interface INuxiePurchaseController
    {
        Task<PurchaseResult> PurchaseAsync(StoreProduct product);
        Task<RestoreResult> RestorePurchasesAsync();
    }
    public sealed class NuxieBilling
    {
        public static NuxieBilling Native { get; } = new NuxieBilling(null);
        internal INuxiePurchaseController Controller { get; }
        private NuxieBilling(INuxiePurchaseController controller) { Controller = controller; }
        public static NuxieBilling External(INuxiePurchaseController controller) => new NuxieBilling(controller ?? throw new ArgumentNullException(nameof(controller)));
    }
}
