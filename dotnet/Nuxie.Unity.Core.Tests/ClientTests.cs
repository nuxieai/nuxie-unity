using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Nuxie.Unity;
using Nuxie.Unity.Internal;
using Xunit;
namespace Nuxie.Unity.Tests
{
    internal sealed class FakeTransport : ITransport
    {
        internal string Session;
        internal JObject Configuration;
        public string Platform => "ios";
        public event Action<string> Event;
        internal readonly List<string> Calls = new List<string>();
        internal int DisposeCount;
        internal Func<string,JObject,Task<string>> Handler;
        public void CheckThread() { }
        public void Dispose() { DisposeCount++; }
        internal static JObject Snapshot(string revision = "0", string generation = "0", string state = "unknown") => new JObject { ["revision"] = revision, ["identityGeneration"] = generation, ["state"] = state, ["all"] = new JObject() };
        internal void Emit(string name,JObject payload,string session = null) => Event?.Invoke(Wire.Encode(new JObject { ["name"] = name, ["payload"] = payload, ["session"] = session ?? Session }));
        public Task<string> Invoke(string method,JObject args)
        {
            Calls.Add(method);
            if (method == "configure") { Configuration = Wire.Object((string)args["configuration"]); Session = (string)Configuration["session"]; }
            if (Handler != null) return Handler(method,args);
            return Task.FromResult(method == "configure" ? Wire.Encode(new JObject { ["contract"] = Wire.BridgeContractVersion, ["session"] = Session, ["nativeVersion"] = "0.14.0", ["snapshot"] = Snapshot() }) : method == "identify" || method == "reset" ? Wire.Encode(Snapshot("1","1","ready")) : null);
        }
    }
    public sealed class ClientTests
    {
        private static NuxieOptions Options() => new NuxieOptions { IosApiKey = "public-ios", AndroidApiKey = "public-android" };
        [Fact] public async Task SetupSharesPendingTaskAndCopiesOptions()
        {
            var t = new FakeTransport(); var completion = new TaskCompletionSource<string>(); t.Handler = (m,a) => completion.Task;
            var c = new Client(t); var options = Options(); var first = c.ConfigureAsync(options);
            Assert.Same(first,c.ConfigureAsync(Options())); options.IosApiKey = "changed";
            await Assert.ThrowsAsync<NuxieException>(() => c.ConfigureAsync(options));
            completion.SetResult(Wire.Encode(new JObject { ["contract"] = Wire.BridgeContractVersion,["session"] = t.Session,["nativeVersion"] = "0.14.0",["snapshot"] = FakeTransport.Snapshot() }));
            await first; Assert.Equal(NuxieStatusKind.Configured,c.Status.State); Assert.Equal("0.14.0",c.Status.WrapperVersion); Assert.Single(t.Calls);
        }
        [Fact] public async Task SetupObserverCanReenterAndFailureCanRetry()
        {
            var t = new FakeTransport(); var c = new Client(t); Task nested = null;
            using var observer = c.SubscribeStatus(s => { if (s.State == NuxieStatusKind.Configuring) nested = c.ConfigureAsync(Options()); });
            t.Handler = (m,a) => Task.FromException<string>(new Exception("offline"));
            await Assert.ThrowsAsync<NuxieException>(() => c.ConfigureAsync(Options())); Assert.NotNull(nested);
            t.Handler = null; await c.ConfigureAsync(Options()); Assert.Equal(NuxieStatusKind.Configured,c.Status.State);
        }
        [Fact] public async Task SnapshotsPreservePrecisionAndIgnoreOldSessions()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options());
            t.Emit("features",FakeTransport.Snapshot("9007199254740993","1","ready"));
            t.Emit("features",FakeTransport.Snapshot("9007199254740992","1"));
            t.Emit("features",FakeTransport.Snapshot("9007199254740994","1"),"dead");
            Assert.Equal(9007199254740993UL,c.Features.Revision); Assert.Equal(FeatureStateKind.Ready,c.Features.State);
            Assert.Throws<NotSupportedException>(() => ((IDictionary<string,FeatureAccess>)c.Features.All).Add("bad",null));
        }
        [Fact] public async Task ScopedReadCannotCrossReset()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options());
            var pending = new TaskCompletionSource<string>(); t.Handler = (m,a) => m == "hasFeature" ? pending.Task : Task.FromResult(Wire.Encode(FakeTransport.Snapshot("1","1","ready")));
            var read = c.HasFeatureAsync("energy",new FeatureQuery { RequiredBalance = 1, Refresh = true }); await c.ResetAsync();
            pending.SetResult("{\"featureId\":\"energy\",\"allowed\":true,\"isMetered\":true,\"unlimited\":false,\"balance\":1,\"endsAtMs\":null,\"staleAtMs\":null}");
            var error = await Assert.ThrowsAsync<NuxieException>(() => read); Assert.Equal("staleOperation",error.Code);
        }
        [Fact] public async Task ShutdownSettlesPendingReadsBeforeNativeShutdownCompletes()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options());
            var pending = new TaskCompletionSource<string>(); var shutdown = new TaskCompletionSource<string>();
            t.Handler = (m,a) => m == "shutdown" ? shutdown.Task : pending.Task;
            var read = c.HasFeatureAsync("energy"); var stop = c.ShutdownAsync();
            var completed = await Task.WhenAny(read,Task.Delay(1000));
            Assert.Same(read,completed);
            var error = await Assert.ThrowsAsync<NuxieException>(() => read); Assert.Equal("sessionExpired",error.Code);
            shutdown.SetResult(null); await stop;
            Assert.Equal(NuxieStatusKind.Unconfigured,c.Status.State);
            t.Handler = null; await c.ConfigureAsync(Options());
            Assert.Equal(NuxieStatusKind.Configured,c.Status.State);
        }
        [Fact] public async Task NewSessionAcceptsItsOwnGenerationSequence()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options());
            t.Emit("features",FakeTransport.Snapshot("20","9","ready"));
            await c.ShutdownAsync(); await c.ConfigureAsync(Options());
            t.Emit("features",FakeTransport.Snapshot("1","0","ready"));
            Assert.Equal(0UL,c.Features.IdentityGeneration);
            Assert.Equal(FeatureStateKind.Ready,c.Features.State);
        }
        private sealed class PurchaseController : INuxiePurchaseController
        {
            internal int Calls;
            internal readonly TaskCompletionSource<PurchaseResult> Result = new TaskCompletionSource<PurchaseResult>();
            public Task<PurchaseResult> PurchaseAsync(StoreProduct product) { Calls++; return Result.Task; }
            public Task<RestoreResult> RestorePurchasesAsync() => Task.FromResult(new RestoreResult(RestoreOutcome.NoPurchases));
        }
        [Theory] [InlineData(false,"full")] [InlineData(true,"observer")]
        public async Task CheckoutOwnerAlsoOwnsNativeTransactionFinishing(bool external,string mode)
        {
            var t = new FakeTransport(); var c = new Client(t); var options = Options();
            if (external) options.Billing = NuxieBilling.External(new PurchaseController());
            await c.ConfigureAsync(options);
            Assert.Equal(mode,(string)t.Configuration["purchaseHandlingMode"]);
            Assert.Equal(external,(bool)t.Configuration["externalBilling"]);
            Assert.True((bool)t.Configuration["experiencesEnabled"]);
        }
        [Fact] public async Task DuplicatePurchaseCallbacksStartOnlyOneCheckout()
        {
            var t = new FakeTransport(); var c = new Client(t); var owner = new PurchaseController();
            var options = Options(); options.Billing = NuxieBilling.External(owner); await c.ConfigureAsync(options);
            var receipt = new TaskCompletionSource<JObject>();
            t.Handler = (m,a) => { if (m == "completePurchase") receipt.SetResult(Wire.Object((string)a["result"])); return Task.FromResult<string>(null); };
            var payload = JObject.Parse("{\"requestId\":\"checkout-1\",\"product\":{\"productId\":\"coins\"}}");
            t.Emit("purchase",payload); t.Emit("purchase",payload); Assert.Equal(1,owner.Calls);
            owner.Result.SetResult(new PurchaseResult(PurchaseOutcome.Pending));
            var completed = await Task.WhenAny(receipt.Task,Task.Delay(1000)); Assert.Same(receipt.Task,completed);
            Assert.Equal("pending",(string)(await receipt.Task)["type"]);
        }
        [Fact] public async Task CheckoutCompletionCannotEnterANewSession()
        {
            var t = new FakeTransport(); var c = new Client(t); var owner = new PurchaseController();
            var options = Options(); options.Billing = NuxieBilling.External(owner); await c.ConfigureAsync(options);
            t.Emit("purchase",JObject.Parse("{\"requestId\":\"checkout-1\",\"product\":{\"productId\":\"coins\"}}"));
            await c.ShutdownAsync(); await c.ConfigureAsync(Options());
            owner.Result.SetResult(new PurchaseResult(PurchaseOutcome.Purchased));
            await Task.Yield();
            Assert.DoesNotContain("completePurchase",t.Calls);
        }
        [Fact] public async Task DetachedRuntimeCannotDispatchThroughAnOldClientReference()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options());
            c.Detach(); await c.ShutdownAsync();
            Assert.Equal(NuxieStatusKind.Unconfigured,c.Status.State);
            await Assert.ThrowsAsync<NuxieException>(() => c.TriggerAsync("late"));
            await Assert.ThrowsAsync<NuxieException>(() => c.ConfigureAsync(Options()));
            Assert.Single(t.Calls);
        }
        [Fact] public async Task IdentityTransitionRetainsSnapshotsDeliveredBeforeItsCompletion()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options());
            t.Handler = (m,a) =>
            {
                t.Emit("features",FakeTransport.Snapshot("2","1","ready"));
                return Task.FromResult(Wire.Encode(FakeTransport.Snapshot("1","1","unknown")));
            };
            await c.IdentifyAsync("player");
            Assert.Equal(FeatureStateKind.Ready,c.Features.State);
            Assert.Equal(2UL,c.Features.Revision);
        }
        [Theory] [InlineData(0)] [InlineData(-1)] [InlineData(-42)]
        public async Task InvalidSpendAmountNeverReachesNative(int amount)
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options());
            await Assert.ThrowsAsync<NuxieException>(() => c.SpendFeatureAsync("energy",new FeatureSpend { Amount = amount, Operation = "op" })); Assert.Single(t.Calls);
        }
        [Fact] public async Task SpendResultPreservesAuthoritativeOutcomeAndRefusal()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options());
            t.Handler = (m,a) => Task.FromResult("{\"featureId\":\"energy\",\"operation\":\"turn-7\",\"amount\":1,\"spent\":true,\"reason\":null,\"balance\":0,\"unlimited\":false}");
            var r = await c.SpendFeatureAsync("energy",new FeatureSpend { Amount = 1, Operation = "turn-7" });
            Assert.True(r.Spent); Assert.Null(r.Reason); Assert.Equal(0,r.Balance); Assert.Equal("energy",r.FeatureId); Assert.Equal("turn-7",r.Operation);
            t.Handler = (m,a) => Task.FromResult("{\"featureId\":\"energy\",\"operation\":\"turn-8\",\"amount\":5,\"spent\":false,\"reason\":\"not_enough\",\"balance\":0,\"unlimited\":false}");
            var denied = await c.SpendFeatureAsync("energy",new FeatureSpend { Amount = 5, Operation = "turn-8" });
            Assert.False(denied.Spent); Assert.Equal("not_enough",denied.Reason); Assert.Equal(0,denied.Balance);
        }
        [Fact] public async Task RefreshFeaturesAndNavigateUseSyncContract()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options());
            t.Handler = (m,a) => m == "refreshFeatures"
                ? Task.FromResult("{\"all\":{\"pro\":{\"featureId\":\"pro\",\"allowed\":true,\"isMetered\":false,\"unlimited\":false,\"balance\":null,\"endsAtMs\":1797242087000,\"staleAtMs\":null}}}")
                : Task.FromResult("{\"handled\":true}");
            var all = await c.RefreshFeaturesAsync();
            Assert.True(all["pro"].Allowed);
            Assert.False(all["pro"].IsMetered);
            Assert.Equal(1797242087000L, all["pro"].EndsAtMs);
            Assert.True(await c.NavigateAsync("https://app.example/paywall"));
        }
        [Fact] public async Task FeatureObserversIgnoreUnrelatedUpdatesAndDispose()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options()); int notifications = 0;
            var d = c.ObserveFeature("energy",s => notifications++);
            t.Emit("features",FakeTransport.Snapshot("1","0","ready")); t.Emit("features",FakeTransport.Snapshot("2","0","ready"));
            Assert.Equal(2,notifications); d.Dispose(); t.Emit("features",FakeTransport.Snapshot("3","0")); Assert.Equal(2,notifications);
        }
        [Fact] public async Task ActionPayloadIsImmutableAndObserversAreIsolated()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options()); int errors = 0; AppAction action = null;
            c.SubscribeErrors(e => errors++); c.SubscribeAppAction(a => throw new Exception("listener")); c.SubscribeAppAction(a => action = a);
            t.Emit("appAction",JObject.Parse("{\"name\":\"continue\",\"payload\":{\"source\":\"lab\"},\"experience\":{\"experienceId\":\"exp\",\"experienceVersion\":\"v1\"}}"));
            Assert.Equal(1,errors); Assert.Equal("continue",action.Name); Assert.Equal("lab",action.Payload["source"]); Assert.Equal("exp",action.Experience.ExperienceId); Assert.Equal("v1",action.Experience.ExperienceVersion);
            Assert.Throws<NotSupportedException>(() => ((IDictionary<string,object>)action.Payload).Add("bad",true));
        }
        [Fact] public async Task CyclicPropertiesFailBeforeDispatch()
        {
            var t = new FakeTransport(); var c = new Client(t); await c.ConfigureAsync(Options()); var props = new Dictionary<string,object>(); props["cycle"] = props;
            await Assert.ThrowsAsync<NuxieException>(() => c.TriggerAsync("event",props)); Assert.Single(t.Calls);
        }
        [Fact] public async Task WebSurfaceSessionAndClaimApisRoundTripAndParseWebFunnelException()
        {
            var t = new FakeTransport(); var c = new Client(t);
            t.Handler = (m, a) => m == "canHandleWebClaimUrl" ? Task.FromResult("{\"canHandle\":true}") : Task.FromResult<string>(null);

            Assert.True(await c.CanHandleWebClaimUrlAsync("https://demo.nuxie.app/r/tok_1"));
            Assert.False(await c.CanHandleWebClaimUrlAsync("   "));

            t.Handler = null;
            await c.ConfigureAsync(Options());
            Assert.True((bool)t.Configuration["experiencesEnabled"]);

            JObject lastPrepareRequest = null;
            JObject lastOpenSession = null;
            t.Handler = (m, a) =>
            {
                if (m == "handleDeepLink") return Task.FromResult("{\"result\":{\"status\":\"redeemed\",\"outcome\":\"folded_web_person\",\"kind\":\"web_claim\",\"personId\":\"p1\",\"verifiedEmail\":\"alice@example.com\",\"stripeCustomerId\":\"cus_1\",\"entitlements\":{\"pro\":true},\"features\":{\"pro\":{\"active\":true,\"unlimited\":true,\"balance\":null,\"endsAtMs\":1800000000000}},\"customerProperties\":{\"plan\":\"yearly\",\"tags\":[\"vip\"]},\"webContext\":{\"experienceId\":\"exp1\",\"productId\":\"prod1\",\"returnScreen\":\"welcome\",\"quizAnswers\":{\"goal\":\"focus\",\"streak\":7},\"attribution\":{\"utm_source\":\"meta\"},\"values\":{\"plan\":\"yearly\"}},\"authoredExperienceId\":null,\"returnRoute\":null,\"returnParams\":null,\"returnMode\":null,\"persistedState\":null,\"sessionId\":null,\"cancelled\":false}}");
                if (m == "handleIntent") return Task.FromResult("{\"result\":null}");
                if (m == "redeemWebClaimUrl" || m == "redeemWebClaimToken") return Task.FromResult("{\"status\":\"redeemed\",\"outcome\":\"same_person\",\"kind\":\"web_session_return\",\"personId\":\"p1\",\"verifiedEmail\":null,\"stripeCustomerId\":null,\"entitlements\":{\"pro\":true},\"features\":{},\"customerProperties\":{\"tier\":\"pro\"},\"webContext\":null,\"authoredExperienceId\":\"auth_exp_1\",\"returnRoute\":\"complete\",\"returnParams\":{\"step\":\"done\"},\"returnMode\":\"replace\",\"persistedState\":{\"selectedPlan\":\"annual\",\"count\":2,\"nested\":{\"ok\":true},\"items\":[1,null,\"x\"]},\"sessionId\":\"wss_1\",\"cancelled\":false}");
                if (m == "prepareWebSession" || m == "openWebSessionRequest")
                {
                    lastPrepareRequest = Wire.Object((string)a["request"]);
                    return Task.FromResult("{\"sessionId\":\"wss_1\",\"sessionUrl\":\"https://demo.nuxie.app/s/wss_1\",\"expiresAtMs\":1800000600000,\"precreatedStripeSessionId\":\"cs_test_123\"}");
                }
                if (m == "openWebSession")
                {
                    lastOpenSession = Wire.Object((string)a["webSession"]);
                    return Task.FromResult<string>(null);
                }
                if (m == "getWebSessionStatus") return Task.FromResult("{\"sessionId\":\"wss_1\",\"status\":\"completed\",\"authoredExperienceId\":\"auth_exp_1\",\"targetRoute\":\"checkout\",\"returnRoute\":\"done\",\"returnParams\":{\"id\":\"42\"},\"returnMode\":\"push\",\"persistedState\":{\"paid\":true,\"steps\":[\"cart\",\"pay\"]},\"claimToken\":\"claim_tok_1\",\"completedAtMs\":1800000100000,\"expiresAtMs\":1800000600000}");
                if (m == "reconcilePendingWebSession") return Task.FromResult<string>(null);
                return Task.FromResult<string>(null);
            };

            var redeemed = await c.HandleDeepLinkAsync("https://demo.nuxie.app/r/tok_1");
            Assert.NotNull(redeemed);
            Assert.False(redeemed.IsWebSessionReturn);
            Assert.Equal("focus", redeemed.WebContext.QuizAnswers["goal"]);
            Assert.Equal("yearly", redeemed.CustomerProperties["plan"]);
            Assert.Throws<NotSupportedException>(() => ((IDictionary<string, object>)redeemed.CustomerProperties).Add("bad", 1));
            Assert.Null(await c.HandleIntentAsync("claim"));

            WebClaimRedemptionResult observed = null;
            WebFunnelException observedFailure = null;
            using var sub = c.SubscribeWebClaimRedeemed(r => observed = r);
            using var failSub = c.SubscribeWebClaimFailed(e => observedFailure = e);

            var urlClaim = await c.RedeemWebClaimUrlAsync("https://demo.nuxie.app/r/tok_wss_1", "claim");
            Assert.True(urlClaim.IsWebSessionReturn);
            Assert.Equal("wss_1", urlClaim.SessionId);
            Assert.Equal("auth_exp_1", urlClaim.AuthoredExperienceId);
            Assert.Equal("complete", urlClaim.ReturnRoute);
            Assert.Equal("done", urlClaim.ReturnParams["step"]);
            Assert.Equal(WebReturnMode.Replace, urlClaim.ReturnMode);
            Assert.Equal("annual", urlClaim.PersistedState["selectedPlan"]);
            Assert.False(urlClaim.Cancelled);
            Assert.Throws<NotSupportedException>(() => ((IDictionary<string, object>)urlClaim.PersistedState).Add("bad", 1));

            var tokenClaim = await c.RedeemWebClaimTokenAsync("tok_wss");
            Assert.True(tokenClaim.IsWebSessionReturn);
            Assert.Equal("wss_1", tokenClaim.SessionId);

            t.Emit("webClaimRedeemed", JObject.Parse("{\"status\":\"redeemed\",\"outcome\":\"same_person\",\"kind\":\"web_session_return\",\"entitlements\":{\"pro\":true},\"features\":{},\"authoredExperienceId\":\"auth_exp_1\",\"returnRoute\":\"home\",\"returnMode\":\"go\",\"sessionId\":\"wss_1\",\"cancelled\":true}"));
            Assert.Equal("wss_1", observed?.SessionId);
            Assert.Equal(WebReturnMode.Go, observed?.ReturnMode);
            Assert.True(observed?.Cancelled ?? false);

            t.Emit("webClaimFailed", JObject.Parse("{\"code\":\"claim_expired\",\"message\":\"Expired\",\"statusCode\":410,\"manageUrl\":\"https://demo.nuxie.app/manage\",\"retryAfterMs\":1500,\"isRetryable\":false}"));
            Assert.NotNull(observedFailure);
            Assert.Equal("claim_expired", observedFailure.Code);
            Assert.Equal(410, observedFailure.StatusCode);
            Assert.Equal("https://demo.nuxie.app/manage", observedFailure.ManageUrl);
            Assert.Equal(1500L, observedFailure.RetryAfterMs);
            Assert.False(observedFailure.IsRetryable);

            var prepared = await c.PrepareWebSessionAsync(new WebSessionRequest
            {
                AuthoredExperienceId = "auth_exp_1",
                ExperienceVersionId = "ver_1",
                TargetRoute = "checkout",
                TargetParams = new Dictionary<string, string> { ["tier"] = "annual" },
                TargetQuery = "coupon=SAVE20",
                PersistedState = new Dictionary<string, object>
                {
                    ["plan"] = "yearly",
                    ["annual"] = true,
                    ["nested"] = new Dictionary<string, object> { ["seats"] = 3 },
                    ["list"] = new List<object> { "a", null, 2 },
                },
                ProductId = "price_yearly",
                Locale = "en-US",
                CustomerEmail = "alice@example.com",
            });
            Assert.Equal("wss_1", prepared.SessionId);
            Assert.Equal("https://demo.nuxie.app/s/wss_1", prepared.SessionUrl);
            Assert.Equal(1800000600000L, prepared.ExpiresAtMs);
            Assert.Equal("cs_test_123", prepared.PrecreatedStripeSessionId);
            Assert.Equal("auth_exp_1", (string)lastPrepareRequest["authoredExperienceId"]);
            Assert.Equal("checkout", (string)lastPrepareRequest["targetRoute"]);
            Assert.Equal("annual", (string)lastPrepareRequest["targetParams"]["tier"]);
            Assert.Equal("coupon=SAVE20", (string)lastPrepareRequest["targetQuery"]);
            Assert.Equal(3, (int)lastPrepareRequest["persistedState"]["nested"]["seats"]);

            await c.OpenWebSessionAsync(prepared);
            Assert.Equal("wss_1", (string)lastOpenSession["sessionId"]);
            Assert.Equal("cs_test_123", (string)lastOpenSession["precreatedStripeSessionId"]);

            var opened = await c.OpenWebSessionAsync(new WebSessionRequest { ProductId = "price_yearly" });
            Assert.Equal(prepared, opened);

            var status = await c.GetWebSessionStatusAsync("wss_1");
            Assert.Equal("wss_1", status.SessionId);
            Assert.Equal(WebSessionLifecycleStatus.Completed, status.Status);
            Assert.Equal("auth_exp_1", status.AuthoredExperienceId);
            Assert.Equal("checkout", status.TargetRoute);
            Assert.Equal("done", status.ReturnRoute);
            Assert.Equal("42", status.ReturnParams["id"]);
            Assert.Equal(WebReturnMode.Push, status.ReturnMode);
            Assert.Equal(true, status.PersistedState["paid"]);
            Assert.Equal("claim_tok_1", status.ClaimToken);
            Assert.Equal(1800000100000L, status.CompletedAtMs);
            Assert.Equal(1800000600000L, status.ExpiresAtMs);

            await c.ReconcilePendingWebSessionAsync();
            Assert.Contains("reconcilePendingWebSession", t.Calls);

            await Assert.ThrowsAsync<NuxieException>(() => c.PrepareWebSessionAsync(new WebSessionRequest()));
            await Assert.ThrowsAsync<NuxieException>(() => c.PrepareWebSessionAsync(new WebSessionRequest { TargetRoute = "checkout" }));

            var parsedErr = Wire.ParseError(JObject.Parse("{\"code\":\"claim_expired\",\"message\":\"Expired\",\"isWebFunnelError\":true,\"statusCode\":410,\"manageUrl\":\"https://demo.nuxie.app/manage\",\"retryAfterMs\":2500,\"isRetryable\":false}"));
            var webErr = Assert.IsType<WebFunnelException>(parsedErr);
            Assert.Equal("claim_expired", webErr.Code);
            Assert.Equal(410, webErr.StatusCode);
            Assert.Equal("https://demo.nuxie.app/manage", webErr.ManageUrl);
            Assert.Equal(2500L, webErr.RetryAfterMs);
            Assert.False(webErr.IsRetryable);
        }
        [Fact] public async Task WebFunnelPreservesIsoDateStringsDisposesPreConfigTransportAndFencesClaims()
        {
            var t = new FakeTransport(); var c = new Client(t);
            t.Handler = (m, a) => m == "canHandleWebClaimUrl" ? Task.FromResult("{\"canHandle\":true}") : Task.FromResult<string>(null);

            Assert.True(await c.CanHandleWebClaimUrlAsync("https://demo.nuxie.app/r/abcdefghijklmnop"));
            Assert.Equal(1, t.DisposeCount);

            t.Handler = null;
            await c.ConfigureAsync(Options());
            t.Emit("features", FakeTransport.Snapshot("1", "2", "ready"));
            t.Handler = (m, a) =>
            {
                if (m == "handleDeepLink") return Task.FromResult("{\"result\":{\"status\":\"redeemed\",\"outcome\":\"folded_web_person\",\"kind\":\"web_claim\",\"personId\":\"p1\",\"verifiedEmail\":null,\"stripeCustomerId\":null,\"entitlements\":{\"pro\":true},\"features\":{},\"customerProperties\":{},\"webContext\":{\"experienceId\":\"exp1\",\"productId\":\"prod1\",\"returnScreen\":null,\"quizAnswers\":{\"startedAt\":\"2026-12-17T12:00:00Z\"},\"attribution\":{\"clicked_at\":\"2026-12-17T11:55:00Z\"},\"values\":{\"renewed\":\"2027-01-01T00:00:00Z\"}},\"authoredExperienceId\":null,\"returnRoute\":null,\"returnParams\":null,\"returnMode\":null,\"persistedState\":{\"savedAt\":\"2026-12-18T00:00:00Z\"},\"sessionId\":null,\"cancelled\":false}}");
                return Task.FromResult(Wire.Encode(FakeTransport.Snapshot("2", "3", "ready")));
            };
            var redeemed = await c.HandleDeepLinkAsync("https://demo.nuxie.app/r/abcdefghijklmnop");
            Assert.Equal("2026-12-17T12:00:00Z", Assert.IsType<string>(redeemed.WebContext.QuizAnswers["startedAt"]));
            Assert.Equal("2026-12-17T11:55:00Z", redeemed.WebContext.Attribution["clicked_at"]);
            Assert.Equal("2027-01-01T00:00:00Z", Assert.IsType<string>(redeemed.WebContext.Values["renewed"]));
            Assert.Equal("2026-12-18T00:00:00Z", Assert.IsType<string>(redeemed.PersistedState["savedAt"]));

            Assert.Throws<NuxieException>(() => Wire.Properties(new Dictionary<string, object> { ["huge"] = ulong.MaxValue }));

            var nestedStrings = new Dictionary<string, string> { ["tier"] = "pro" };
            var claimModel = new WebClaimRedemptionResult(
                "redeemed",
                "same_person",
                "web_claim",
                customerProperties: new Dictionary<string, object> { ["meta"] = nestedStrings });
            nestedStrings["tier"] = "mutated";
            var frozenMeta = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object>>(claimModel.CustomerProperties["meta"]);
            Assert.Equal("pro", frozenMeta["tier"]);
            Assert.Throws<NotSupportedException>(() => ((IDictionary<string, object>)frozenMeta).Add("extra", "x"));
            Assert.Throws<ArgumentException>(() => new WebClaimRedemptionResult(
                "redeemed",
                "same_person",
                "web_claim",
                customerProperties: new Dictionary<string, object> { ["bad"] = new object() }));
            Assert.Throws<ArgumentException>(() => new WebSessionStatus(
                "wss_1",
                WebSessionLifecycleStatus.Opened,
                1800000600000L,
                persistedState: new Dictionary<string, object> { ["segment"] = new ArraySegment<int>(new[] { 1, 2 }) }));
            var typedStatePayload = Wire.WebSessionRequestPayload(new WebSessionRequest
            {
                ProductId = "price_yearly",
                PersistedState = new Dictionary<string, object>
                {
                    ["labels"] = new Dictionary<string, string> { ["plan"] = "annual" },
                    ["counts"] = new Dictionary<string, int> { ["seats"] = 4 },
                },
            });
            Assert.Equal("annual", (string)typedStatePayload["persistedState"]["labels"]["plan"]);
            Assert.Equal(4, (int)typedStatePayload["persistedState"]["counts"]["seats"]);

            var observed = new List<WebClaimRedemptionResult>();
            var failures = new List<WebFunnelException>();
            using var sub = c.SubscribeWebClaimRedeemed(r => observed.Add(r));
            using var failSub = c.SubscribeWebClaimFailed(e => failures.Add(e));
            // Stale identity generation (< 2) is dropped
            t.Emit("webClaimRedeemed", JObject.Parse("{\"identityGeneration\":\"1\",\"status\":\"redeemed\",\"outcome\":\"same_person\",\"kind\":\"web_claim\",\"entitlements\":{},\"features\":{}}"));
            t.Emit("webClaimFailed", JObject.Parse("{\"identityGeneration\":\"1\",\"code\":\"claim_expired\",\"message\":\"Expired\"}"));
            Assert.Empty(observed);
            Assert.Empty(failures);
            // Current identity generation (2) is delivered
            t.Emit("webClaimRedeemed", JObject.Parse("{\"identityGeneration\":\"2\",\"status\":\"redeemed\",\"outcome\":\"same_person\",\"kind\":\"web_claim\",\"entitlements\":{},\"features\":{}}"));
            t.Emit("webClaimFailed", JObject.Parse("{\"identityGeneration\":\"2\",\"code\":\"claim_expired\",\"message\":\"Expired\",\"statusCode\":410,\"isRetryable\":false}"));
            Assert.Single(observed);
            Assert.Single(failures);

            // Suppressed during in-flight identity transition
            var pendingIdentify = new TaskCompletionSource<string>();
            t.Handler = (m, a) => m == "identify" ? pendingIdentify.Task : Task.FromResult<string>(null);
            var identifyTask = c.IdentifyAsync("user_2");
            t.Emit("webClaimRedeemed", JObject.Parse("{\"identityGeneration\":\"2\",\"status\":\"redeemed\",\"outcome\":\"same_person\",\"kind\":\"web_claim\",\"entitlements\":{},\"features\":{}}"));
            t.Emit("webClaimFailed", JObject.Parse("{\"identityGeneration\":\"2\",\"code\":\"claim_expired\",\"message\":\"Expired\"}"));
            Assert.Single(observed);
            Assert.Single(failures);
            pendingIdentify.SetResult(Wire.Encode(FakeTransport.Snapshot("3", "3", "ready")));
            await identifyTask;
        }
        [Fact] public async Task DiagnoseCapturesLifecycleStateWithoutLeakingSecrets()
        {
            var t = new FakeTransport(); var c = new Client(t);
            var before = c.Diagnose();
            Assert.Equal("ios", before.Platform);
            Assert.Equal("0.14.0", before.WrapperVersion);
            Assert.Null(before.NativeVersion);
            Assert.Equal(Wire.BridgeContractVersion, before.BridgeContractVersion);
            Assert.Equal(NuxieStatusKind.Unconfigured, before.Status);
            Assert.False(before.HasActiveSession);
            Assert.False(before.IsDetached);
            Assert.False(before.ExternalBillingEnabled);
            Assert.Null(before.Environment);
            Assert.Equal(0, before.ObserverCount);

            var options = new NuxieOptions
            {
                IosApiKey = "pk_live_super_secret_ios_key",
                AndroidApiKey = "pk_live_super_secret_android_key",
                Environment = NuxieEnvironment.Development,
                LogLevel = NuxieLogLevel.Debug,
                ExperiencesEnabled = false,
                Billing = NuxieBilling.External(new PurchaseController()),
            };
            using var statusSub = c.SubscribeStatus(_ => { });
            using var featureSub = c.SubscribeFeatures(_ => { });
            using var actionSub = c.SubscribeAppAction(_ => { });
            using var claimFailSub = c.SubscribeWebClaimFailed(_ => { });
            await c.ConfigureAsync(options);
            t.Emit("features", new JObject
            {
                ["identityGeneration"] = "4",
                ["revision"] = "19",
                ["state"] = "ready",
                ["all"] = new JObject
                {
                    ["pro"] = new JObject { ["featureId"] = "pro", ["allowed"] = true, ["isMetered"] = false, ["unlimited"] = false, ["balance"] = JValue.CreateNull(), ["endsAtMs"] = JValue.CreateNull(), ["staleAtMs"] = JValue.CreateNull() },
                },
            });

            var active = c.Diagnose();
            Assert.Equal(NuxieStatusKind.Configured, active.Status);
            Assert.Equal("0.14.0", active.NativeVersion);
            Assert.True(active.HasActiveSession);
            Assert.True(active.ExternalBillingEnabled);
            Assert.Equal(NuxieEnvironment.Development, active.Environment);
            Assert.Equal(NuxieLogLevel.Debug, active.LogLevel);
            Assert.False(active.ExperiencesEnabled);
            Assert.Equal(FeatureStateKind.Ready, active.FeatureState);
            Assert.Equal(4UL, active.IdentityGeneration);
            Assert.Equal(19UL, active.FeatureRevision);
            Assert.Equal(1, active.CachedFeatureCount);
            Assert.Equal(4, active.ObserverCount);

            var json = active.ToJson();
            Assert.DoesNotContain("pk_live_super_secret", json, StringComparison.Ordinal);
            var parsed = Wire.Object(json);
            Assert.Equal("0.14.0", (string)parsed["wrapperVersion"]);
            Assert.Equal("0.14.0", (string)parsed["nativeVersion"]);
            Assert.Equal("Configured", (string)parsed["status"]);
            Assert.Equal("4", (string)parsed["identityGeneration"]);
            Assert.Equal("19", (string)parsed["featureRevision"]);
            Assert.Equal(1, (int)parsed["cachedFeatureCount"]);
            Assert.Equal(4, (int)parsed["observerCount"]);

            c.Detach();
            var detached = c.Diagnose();
            Assert.True(detached.IsDetached);
            Assert.False(detached.HasActiveSession);
            Assert.Equal(NuxieStatusKind.Unconfigured, detached.Status);
            Assert.Null(detached.Environment);
        }
        [Fact] public async Task DiagnoseCapturesFailureCodeAndMessageOnConfigureError()
        {
            var t = new FakeTransport(); var c = new Client(t);
            t.Handler = (m, a) => Task.FromException<string>(new NuxieException("offline", "Network unreachable"));
            await Assert.ThrowsAsync<NuxieException>(() => c.ConfigureAsync(Options()));

            var failed = c.Diagnose();
            Assert.Equal(NuxieStatusKind.Failed, failed.Status);
            Assert.Equal("offline", failed.LastErrorCode);
            Assert.Equal("Network unreachable", failed.LastErrorMessage);
            Assert.False(failed.HasActiveSession);
            Assert.Null(failed.Environment);
        }
    }
}
