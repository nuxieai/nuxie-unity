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
            return Task.FromResult(method == "configure" ? Wire.Encode(new JObject { ["contract"] = Wire.BridgeContractVersion, ["session"] = Session, ["nativeVersion"] = "0.11.0", ["snapshot"] = Snapshot() }) : method == "identify" || method == "reset" ? Wire.Encode(Snapshot("1","1","ready")) : null);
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
            completion.SetResult(Wire.Encode(new JObject { ["contract"] = Wire.BridgeContractVersion,["session"] = t.Session,["nativeVersion"] = "0.11.0",["snapshot"] = FakeTransport.Snapshot() }));
            await first; Assert.Equal(NuxieStatusKind.Configured,c.Status.State); Assert.Equal("0.11.0",c.Status.WrapperVersion); Assert.Single(t.Calls);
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
        [Fact] public async Task WebFunnelAndBreakoutApisRoundTripAndParseWebFunnelException()
        {
            var t = new FakeTransport(); var c = new Client(t);
            t.Handler = (m, a) => m == "canHandleWebClaimUrl" ? Task.FromResult("{\"canHandle\":true}") : Task.FromResult<string>(null);

            Assert.True(await c.CanHandleWebClaimUrlAsync("https://demo.nuxie.app/r/tok_1"));
            Assert.False(await c.CanHandleWebClaimUrlAsync("   "));

            t.Handler = null;
            var opts = Options(); opts.WebCheckoutRouting = WebCheckoutRouting.PreferWebBreakout;
            await c.ConfigureAsync(opts);
            Assert.Equal("prefer_web_breakout", (string)t.Configuration["webCheckoutRouting"]);

            t.Handler = (m, a) =>
            {
                if (m == "handleDeepLink") return Task.FromResult("{\"result\":{\"status\":\"redeemed\",\"outcome\":\"folded_web_person\",\"kind\":\"web_claim\",\"personId\":\"p1\",\"verifiedEmail\":\"alice@example.com\",\"stripeCustomerId\":\"cus_1\",\"entitlements\":{\"pro\":true},\"features\":{\"pro\":{\"active\":true,\"unlimited\":true,\"balance\":null,\"endsAtMs\":1800000000000}},\"webContext\":{\"experienceId\":\"exp1\",\"productId\":\"prod1\",\"returnScreen\":\"welcome\",\"quizAnswers\":{\"goal\":\"focus\",\"streak\":7},\"attribution\":{\"utm_source\":\"meta\"},\"values\":{\"plan\":\"yearly\"}},\"breakoutId\":null}}");
                if (m == "handleIntent") return Task.FromResult("{\"result\":null}");
                if (m == "redeemWebClaim") return Task.FromResult("{\"status\":\"redeemed\",\"outcome\":\"same_person\",\"kind\":\"breakout_return\",\"personId\":\"p1\",\"verifiedEmail\":null,\"stripeCustomerId\":null,\"entitlements\":{\"pro\":true},\"features\":{},\"webContext\":null,\"breakoutId\":\"brk_1\"}");
                if (m == "prepareWebBreakout" || m == "startWebBreakout") return Task.FromResult("{\"breakoutId\":\"brk_1\",\"entryUrl\":\"https://demo.nuxie.app/b/brk_1\",\"expiresAtMs\":1800000600000}");
                return Task.FromResult<string>(null);
            };

            var redeemed = await c.HandleDeepLinkAsync("https://demo.nuxie.app/r/tok_1");
            Assert.NotNull(redeemed);
            Assert.False(redeemed.IsBreakoutReturn);
            Assert.Equal("focus", redeemed.WebContext.QuizAnswers["goal"]);
            Assert.Null(await c.HandleIntentAsync("claim"));

            WebClaimRedemptionResult observed = null;
            using var sub = c.SubscribeWebClaimRedeemed(r => observed = r);
            var brkClaim = await c.RedeemWebClaimAsync("tok_brk");
            Assert.True(brkClaim.IsBreakoutReturn);
            t.Emit("webClaimRedeemed", JObject.Parse("{\"status\":\"redeemed\",\"outcome\":\"same_person\",\"kind\":\"breakout_return\",\"entitlements\":{\"pro\":true},\"features\":{},\"breakoutId\":\"brk_1\"}"));
            Assert.Equal("brk_1", observed?.BreakoutId);

            var prepared = await c.PrepareWebBreakoutAsync(new WebBreakoutRequest
            {
                ExperienceId = "exp_paywall",
                ProductId = "price_yearly",
                ScreenState = new Dictionary<string, object> { ["plan"] = "yearly", ["annual"] = true },
            });
            Assert.Equal("brk_1", prepared.BreakoutId);
            await c.OpenWebBreakoutAsync(prepared);
            var started = await c.StartWebBreakoutAsync(new WebBreakoutRequest { ExperienceId = "exp_paywall", ProductId = "price_yearly" });
            Assert.Equal("brk_1", started.BreakoutId);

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
                if (m == "handleDeepLink") return Task.FromResult("{\"result\":{\"status\":\"redeemed\",\"outcome\":\"folded_web_person\",\"kind\":\"web_claim\",\"personId\":\"p1\",\"verifiedEmail\":null,\"stripeCustomerId\":null,\"entitlements\":{\"pro\":true},\"features\":{},\"webContext\":{\"experienceId\":\"exp1\",\"productId\":\"prod1\",\"returnScreen\":null,\"quizAnswers\":{\"startedAt\":\"2026-12-17T12:00:00Z\"},\"attribution\":{\"clicked_at\":\"2026-12-17T11:55:00Z\"},\"values\":{\"renewed\":\"2027-01-01T00:00:00Z\"}},\"breakoutId\":null}}");
                return Task.FromResult(Wire.Encode(FakeTransport.Snapshot("2", "3", "ready")));
            };
            var redeemed = await c.HandleDeepLinkAsync("https://demo.nuxie.app/r/abcdefghijklmnop");
            Assert.Equal("2026-12-17T12:00:00Z", Assert.IsType<string>(redeemed.WebContext.QuizAnswers["startedAt"]));
            Assert.Equal("2026-12-17T11:55:00Z", redeemed.WebContext.Attribution["clicked_at"]);
            Assert.Equal("2027-01-01T00:00:00Z", Assert.IsType<string>(redeemed.WebContext.Values["renewed"]));

            Assert.Throws<NuxieException>(() => Wire.Scalars(new Dictionary<string, object> { ["huge"] = ulong.MaxValue }));

            var observed = new List<WebClaimRedemptionResult>();
            using var sub = c.SubscribeWebClaimRedeemed(r => observed.Add(r));
            // Stale identity generation (< 2) is dropped
            t.Emit("webClaimRedeemed", JObject.Parse("{\"identityGeneration\":\"1\",\"status\":\"redeemed\",\"outcome\":\"same_person\",\"kind\":\"web_claim\",\"entitlements\":{},\"features\":{}}"));
            Assert.Empty(observed);
            // Current identity generation (2) is delivered
            t.Emit("webClaimRedeemed", JObject.Parse("{\"identityGeneration\":\"2\",\"status\":\"redeemed\",\"outcome\":\"same_person\",\"kind\":\"web_claim\",\"entitlements\":{},\"features\":{}}"));
            Assert.Single(observed);

            // Suppressed during in-flight identity transition
            var pendingIdentify = new TaskCompletionSource<string>();
            t.Handler = (m, a) => m == "identify" ? pendingIdentify.Task : Task.FromResult<string>(null);
            var identifyTask = c.IdentifyAsync("user_2");
            t.Emit("webClaimRedeemed", JObject.Parse("{\"identityGeneration\":\"2\",\"status\":\"redeemed\",\"outcome\":\"same_person\",\"kind\":\"web_claim\",\"entitlements\":{},\"features\":{}}"));
            Assert.Single(observed);
            pendingIdentify.SetResult(Wire.Encode(FakeTransport.Snapshot("3", "3", "ready")));
            await identifyTask;
        }
    }
}
