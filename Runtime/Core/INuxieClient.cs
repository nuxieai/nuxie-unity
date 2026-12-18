using System;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace Nuxie.Unity
{
    public interface INuxieClient
    {
        NuxieStatus Status { get; }
        FeatureSnapshot Features { get; }
        NuxieDiagnostics Diagnose();
        Task ConfigureAsync(NuxieOptions options);
        Task ShutdownAsync();
        Task<Identity> GetIdentityAsync();
        Task IdentifyAsync(string customerId, IdentityOptions options = null);
        Task ResetAsync();
        Task TriggerAsync(string eventName, IReadOnlyDictionary<string, object> properties = null);
        Task DismissAsync();
        Task<bool> NavigateAsync(string url);
        Task<bool> CanHandleWebClaimUrlAsync(string url, string claimQueryParameter = null);
        Task<WebClaimRedemptionResult> HandleDeepLinkAsync(string url, string claimQueryParameter = null);
        Task<WebClaimRedemptionResult> HandleIntentAsync(string claimQueryParameter = null);
        Task<WebClaimRedemptionResult> RedeemWebClaimUrlAsync(string url, string claimQueryParameter = null);
        Task<WebClaimRedemptionResult> RedeemWebClaimTokenAsync(string token);
        Task<WebSession> PrepareWebSessionAsync(WebSessionRequest request);
        Task<WebSession> OpenWebSessionAsync(WebSessionRequest request);
        Task OpenWebSessionAsync(WebSession session);
        Task<WebSessionStatus> GetWebSessionStatusAsync(string sessionId);
        Task ReconcilePendingWebSessionAsync();
        Task<FeatureAccess> HasFeatureAsync(string featureId, FeatureQuery query = null);
        Task<SpendResult> SpendFeatureAsync(string featureId, FeatureSpend spend = null);
        Task<IReadOnlyDictionary<string, FeatureAccess>> RefreshFeaturesAsync();
        Task<RestoreResult> RestorePurchasesAsync();
        IDisposable SubscribeStatus(Action<NuxieStatus> observer);
        IDisposable SubscribeFeatures(Action<FeatureSnapshot> observer);
        IDisposable ObserveFeature(string featureId, Action<FeatureState> observer);
        IDisposable SubscribeAppAction(Action<AppAction> observer);
        IDisposable SubscribeWebClaimRedeemed(Action<WebClaimRedemptionResult> observer);
        IDisposable SubscribeWebClaimFailed(Action<WebFunnelException> observer);
        IDisposable SubscribeErrors(Action<NuxieException> observer);
    }
}
