# Public API

Namespace `Nuxie.Unity`; `Nuxie.Client` implements `INuxieClient`. Configuration/input objects use setters and are copied at invocation; returned models and collections are immutable.

| Member | Result and meaning |
| --- | --- |
| Status | Setup state, native/wrapper versions (`0.15.0`), typed setup error. |
| Features | Global snapshot: Unknown, Reconciling, Ready; ulong identity generation/revision and Feature map. Reading does not fetch. |
| Diagnose() | Returns an immutable `NuxieDiagnostics` snapshot (versions, contract, status, error, feature metadata, observer counts) without leaking API keys. |
| ConfigureAsync(NuxieOptions) | Shared asynchronous setup (`IosApiKey`, `AndroidApiKey`, `Environment`, `LogLevel`, `ExperiencesEnabled`, `Billing`); conflicting options require shutdown. |
| GetIdentityAsync() | Coherent CustomerId, AnonymousId and IsIdentified. |
| IdentifyAsync(customerId, IdentityOptions) | Identity transition; optional properties/set-once properties. Concurrent identity transitions reject with identityBusy. |
| ResetAsync() | Rotate to anonymous identity and invalidate old observations. |
| TriggerAsync(eventName, properties) | Native event acceptance and local Nux Experience offer. |
| DismissAsync() | Native presentation dismissal completion. |
| NavigateAsync(url) | Routes a deep link URL to any currently presented Nux Experience; returns whether it was handled. |
| HasFeatureAsync(featureId, FeatureQuery) | Positive integer `RequiredBalance` and optional `Refresh` (`false` reads cached facts when current; `true` syncs). |
| SpendFeatureAsync(featureId, FeatureSpend) | Authoritative `POST /v1/spend` with positive integer `Amount` and idempotent `Operation`. Check `Spent` and `Reason`. |
| RefreshFeaturesAsync() | Forces a fresh sync and returns all evaluated `FeatureAccess` entries. |
| RestorePurchasesAsync() | Restored, NoPurchases or Failed. |
| CanHandleWebClaimUrlAsync(url, claimQueryParameter) | Checks whether a URL carries a Nuxie Web2App `/r/<token>` or query claim link (safe to call before `ConfigureAsync`). |
| HandleDeepLinkAsync(url, claimQueryParameter) | Routes a Host-App preview link or redeems a Web2App claim URL; returns nullable `WebClaimRedemptionResult` for web claims. |
| HandleIntentAsync(claimQueryParameter) | Android helper that inspects the current launch/resume Activity `Intent` for Host-App preview links or Web2App claims (`null` on iOS). |
| RedeemWebClaimUrlAsync(url, claimQueryParameter) | Extracts and redeems a claim token from `url`, throwing `WebFunnelException` (`invalid_url`) if absent. |
| RedeemWebClaimTokenAsync(token) | Redeems a raw claim token directly and returns `WebClaimRedemptionResult`. |
| PrepareWebSessionAsync(WebSessionRequest) | Pre-stages an App-to-Web surface session (`WebSession`). |
| OpenWebSessionAsync(WebSessionRequest) | Prepares (or reuses a matching pre-staged) `WebSession`, opens it in the browser, and arms foreground reconciliation. |
| OpenWebSessionAsync(WebSession) | Opens a prepared `WebSession` in the browser and arms foreground reconciliation. |
| GetWebSessionStatusAsync(sessionId) | Fetches the authoritative server lifecycle snapshot (`WebSessionStatus`) for a Web Surface Session. |
| ReconcilePendingWebSessionAsync() | Reconciles any pending App-to-Web surface session on demand. |
| ShutdownAsync() | Explicit native shutdown; scene destruction does not invoke it. |
| SubscribeStatus / SubscribeFeatures | IDisposable subscription; immediate current state and subsequent updates. |
| ObserveFeature(featureId, observer) | IDisposable selected observation; suppresses unrelated Feature updates. |
| SubscribeAppAction / SubscribeWebClaimRedeemed / SubscribeWebClaimFailed / SubscribeErrors | IDisposable main-thread notifications. Listener exceptions are isolated. |

Feature access: `FeatureId`, `Allowed`, `IsMetered`, `Unlimited`, nullable integer `Balance`, nullable millisecond timestamps `EndsAtMs` and `StaleAtMs`, plus helpers `HasAccess`, `HasBalance`, and `CanAfford(int requiredBalance = 1)`. Unknown does not mean denied. Ready can be empty. Delayed reads after an identity/session change fail as `staleOperation`.

Spend result: `FeatureId`, `Operation`, `Amount`, `Spent`, nullable `Reason` (such as `"not_enough"`), integer `Balance`, and `Unlimited`. Preserve operation IDs across retries. Generations and revisions preserve ulong precision using decimal strings across the private bridge (contract v2).

Use `NuxieBilling.External(controller)` for existing checkout ownership. `INuxiePurchaseController` exposes `Task<PurchaseResult> PurchaseAsync(StoreProduct)` and `Task<RestoreResult> RestorePurchasesAsync()`. Results preserve Purchased/Cancelled/Pending/Failed and Restored/NoPurchases/Failed. `StoreProduct` includes exact product/offer IDs, nullable placement, display fields, eligibility evidence and immutable `Details` containing native pricing phases and introductory terms. The native delegate enforces timeout and exactly-once settlement. Do not grant access just because checkout started.

`NuxieException.Code` distinguishes `invalidArgument`, `notConfigured`, `alreadyConfigured`, `wrongThread`, `unsupportedPlatform`, `staleOperation`, `identityBusy`, and native errors. `WebFunnelException` subclasses `NuxieException` with optional `StatusCode`, `ManageUrl`, `RetryAfterMs`, and `IsRetryable` for structured Web2App and Web Surface Session errors. No public cancellation claims to undo a durable spend. A scene can stop observing while native work continues; retry uncertain commands with the original operation ID.
