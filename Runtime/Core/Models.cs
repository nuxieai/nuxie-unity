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
    public enum WebCheckoutRouting { ExperienceControlled, PreferWebBreakout }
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
        public WebCheckoutRouting WebCheckoutRouting { get; set; } = WebCheckoutRouting.ExperienceControlled;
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
        public string WrapperVersion => "0.11.0";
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
        public bool IsBreakoutReturn => Kind == "breakout_return";
        public string PersonId { get; }
        public string VerifiedEmail { get; }
        public string StripeCustomerId { get; }
        public IReadOnlyDictionary<string, bool> Entitlements { get; }
        public IReadOnlyDictionary<string, WebClaimFeatureAccess> Features { get; }
        public WebClaimContext WebContext { get; }
        public string BreakoutId { get; }
        public WebClaimRedemptionResult(string status, string outcome, string kind, string personId = null,
            string verifiedEmail = null, string stripeCustomerId = null, IDictionary<string, bool> entitlements = null,
            IDictionary<string, WebClaimFeatureAccess> features = null, WebClaimContext webContext = null, string breakoutId = null)
        {
            Status = status; Outcome = outcome; Kind = kind; PersonId = personId; VerifiedEmail = verifiedEmail;
            StripeCustomerId = stripeCustomerId;
            Entitlements = new ReadOnlyDictionary<string, bool>(entitlements != null ? new Dictionary<string, bool>(entitlements) : new Dictionary<string, bool>());
            Features = new ReadOnlyDictionary<string, WebClaimFeatureAccess>(features != null ? new Dictionary<string, WebClaimFeatureAccess>(features) : new Dictionary<string, WebClaimFeatureAccess>());
            WebContext = webContext; BreakoutId = breakoutId;
        }
    }
    public sealed class WebBreakoutRequest
    {
        public string ExperienceId { get; set; }
        public string ProductId { get; set; }
        public string VariantId { get; set; }
        public string Locale { get; set; }
        public IReadOnlyDictionary<string, object> ScreenState { get; set; }
        public string CustomerEmail { get; set; }
    }
    public sealed class WebBreakoutSession : IEquatable<WebBreakoutSession>
    {
        public string BreakoutId { get; }
        public string EntryUrl { get; }
        public long ExpiresAtMs { get; }
        public WebBreakoutSession(string breakoutId, string entryUrl, long expiresAtMs)
        { BreakoutId = breakoutId; EntryUrl = entryUrl; ExpiresAtMs = expiresAtMs; }
        public bool Equals(WebBreakoutSession other) => other != null && BreakoutId == other.BreakoutId && EntryUrl == other.EntryUrl && ExpiresAtMs == other.ExpiresAtMs;
        public override bool Equals(object other) => Equals(other as WebBreakoutSession);
        public override int GetHashCode() => (BreakoutId, EntryUrl, ExpiresAtMs).GetHashCode();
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
