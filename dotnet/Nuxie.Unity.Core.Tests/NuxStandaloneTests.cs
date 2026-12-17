using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Nuxie.Unity;
using Nuxie.Unity.Internal;
using Xunit;

namespace Nuxie.Unity.Tests
{
    internal sealed class StandaloneFakeTransport : ITransport
    {
        public string Platform { get; set; } = "ios";
        public event Action<string> Event;
        internal readonly List<(string Method, JObject Args)> Calls = new List<(string, JObject)>();
        internal Func<string, JObject, Task<string>> Handler;

        public void CheckThread() { }
        public void Dispose() { }

        internal void EmitRaw(string rawJson)
        {
            Event?.Invoke(rawJson);
        }

        internal void EmitStandalone(string name, JObject payload)
        {
            Event?.Invoke(Wire.Encode(new JObject
            {
                ["standalone"] = true,
                ["name"] = name,
                ["payload"] = payload,
            }));
        }

        internal void EmitCloud(string name, JObject payload)
        {
            Event?.Invoke(Wire.Encode(new JObject
            {
                ["session"] = "cloud-session",
                ["name"] = name,
                ["payload"] = payload,
            }));
        }

        public Task<string> Invoke(string method, JObject args)
        {
            Calls.Add((method, args));
            if (Handler != null) return Handler(method, args);
            return Task.FromResult<string>(null);
        }
    }

    public sealed class NuxStandaloneTests
    {
        private sealed class FakeStoreDelegate : INuxStoreDelegate
        {
            internal readonly List<string> Calls = new List<string>();
            internal Func<string, Task<NuxStoreProduct>> OnProduct;
            internal Func<string, Task<bool>> OnHas;
            internal Func<string, Task<NuxStorePurchaseStatus>> OnPurchase;
            internal Func<Task<NuxStorePurchaseStatus>> OnRestore;

            public Task<NuxStoreProduct> ProductAsync(string id)
            {
                Calls.Add("product:" + id);
                return OnProduct != null ? OnProduct(id) : Task.FromResult<NuxStoreProduct>(null);
            }

            public Task<bool> HasAsync(string id)
            {
                Calls.Add("has:" + id);
                return OnHas != null ? OnHas(id) : Task.FromResult(false);
            }

            public Task<NuxStorePurchaseStatus> PurchaseAsync(string productId)
            {
                Calls.Add("purchase:" + productId);
                return OnPurchase != null ? OnPurchase(productId) : Task.FromResult(NuxStorePurchaseStatus.Failed);
            }

            public Task<NuxStorePurchaseStatus> RestoreAsync()
            {
                Calls.Add("restore");
                return OnRestore != null ? OnRestore() : Task.FromResult(NuxStorePurchaseStatus.Canceled);
            }
        }

        [Fact]
        public void NuxValueRoundTripsAllTaggedVariantsLosslessly()
        {
            var original = NuxValue.Record(new Dictionary<string, NuxValue>
            {
                ["nothing"] = NuxValue.Null(),
                ["flag"] = NuxValue.Bool(true),
                ["count"] = NuxValue.Number(42.5),
                ["title"] = NuxValue.String("Standalone"),
                ["timeout"] = NuxValue.Duration(TimeSpan.FromSeconds(15)),
                ["startedAt"] = NuxValue.MomentMilliseconds(1797242087000L),
                ["items"] = NuxValue.List(new[]
                {
                    NuxValue.Number(1),
                    NuxValue.DurationMilliseconds(500),
                    NuxValue.Record(new Dictionary<string, NuxValue> { ["nested"] = NuxValue.String("ok") }),
                }),
            });

            var tagged = original.ToTaggedJson();
            var decoded = NuxValue.FromTaggedJson(tagged);
            Assert.Equal(original, decoded);
            Assert.Equal("duration_ms", (string)tagged["v"]["timeout"]["t"]);
            Assert.Equal(15000L, (long)tagged["v"]["timeout"]["v"]);
            Assert.Equal("moment_ms", (string)tagged["v"]["startedAt"]["t"]);
            Assert.Equal(1797242087000L, (long)tagged["v"]["startedAt"]["v"]);

            var fromObj = NuxValue.FromObject(new Dictionary<string, object>
            {
                ["n"] = 7,
                ["d"] = TimeSpan.FromMilliseconds(250),
                ["arr"] = new object[] { "a", false, null },
            });
            Assert.Equal(NuxValueKind.Record, fromObj.Kind);
            Assert.Equal(250L, fromObj.RecordValue["d"].MillisecondsValue);
            Assert.Equal(NuxValueKind.Null, fromObj.RecordValue["arr"].ListValue[2].Kind);

            Assert.Throws<NuxieException>(() => NuxValue.Number(double.NaN));
            Assert.Throws<NuxieException>(() => NuxValue.Number(double.PositiveInfinity));
        }

        [Fact]
        public void TrustPolicyAndSourceValidationEnforcesInvariants()
        {
            Assert.Throws<NuxieException>(() => new NuxPublicKey("   "));
            Assert.Throws<NuxieException>(() => NuxTrustPolicy.Signed(Array.Empty<NuxPublicKey>(), "com.example.welcome"));
            Assert.Throws<NuxieException>(() => NuxTrustPolicy.Signed(new[] { new NuxPublicKey("nux-pk-1:abc") }, " "));
            Assert.Throws<NuxieException>(() => NuxTrustPolicy.Signed(new[] { new NuxPublicKey("nux-pk-1:abc") }, "com.example.welcome", minimumVersion: 0));
            Assert.Throws<NuxieException>(() => NuxTrustPolicy.Signed(new[] { new NuxPublicKey("nux-pk-1:abc") }, "com.example.welcome", clockSkewToleranceMs: -1));
            Assert.Throws<NuxieException>(() => NuxSource.Remote("ftp://cdn.example.com/welcome.nux", NuxTrustPolicy.Development()));
            Assert.Throws<NuxieException>(() => NuxSource.AppBundle(""));

            var signed = NuxTrustPolicy.Signed(
                publicKeys: new[]
                {
                    new NuxPublicKey("nux-pk-1:key1", id: "release-2026"),
                    new NuxPublicKey("nux-pk-1:key2"),
                },
                bundleId: "com.example.welcome",
                minimumVersion: 3,
                enforceExpiration: false,
                clockSkewToleranceMs: 60_000,
                enforceMonotonicVersion: true,
                watermarkStoragePath: "/tmp/wm.json",
                antiRollbackTrustDomain: "com.example.cdn");

            var source = NuxSource.Remote(
                "https://cdn.example.com/welcome.nux",
                signed,
                NuxCachePolicy.NetworkFirstWithFallback);

            var wire = source.ToWireJson();
            Assert.Equal("remote", (string)wire["kind"]);
            Assert.Equal("https://cdn.example.com/welcome.nux", (string)wire["url"]);
            Assert.Equal("network_first_with_fallback", (string)wire["cachePolicy"]);
            var trustWire = (JObject)wire["trust"];
            Assert.Equal("signed", (string)trustWire["kind"]);
            Assert.Equal("com.example.welcome", (string)trustWire["bundleId"]);
            Assert.Equal(3L, (long)trustWire["minimumVersion"]);
            Assert.False((bool)trustWire["enforceExpiration"]);
            Assert.Equal(60_000L, (long)trustWire["clockSkewToleranceMs"]);
            Assert.True((bool)trustWire["enforceMonotonicVersion"]);
            Assert.Equal("/tmp/wm.json", (string)trustWire["watermarkStoragePath"]);
            Assert.Equal("com.example.cdn", (string)trustWire["antiRollbackTrustDomain"]);
            Assert.Equal(2, ((JArray)trustWire["publicKeys"]).Count);
        }

        [Fact]
        public async Task PreloadAndPresentWorkWithoutCloudSetupAndSupportReactiveUpdates()
        {
            var transport = new StandaloneFakeTransport();
            var client = new StandaloneNuxClient(transport);

            var appSource = NuxSource.AppBundle("welcome");
            await client.PreloadAsync(appSource);
            Assert.Single(transport.Calls);
            Assert.Equal("nuxPreload", transport.Calls[0].Method);
            var preloadPayload = Wire.Object((string)transport.Calls[0].Args["sourceJson"]);
            Assert.Equal("app_bundle", (string)preloadPayload["kind"]);
            Assert.Equal("welcome", (string)preloadPayload["name"]);

            NuxOutcome callbackOutcome = null;
            var handle = await client.PresentAsync(
                NuxSource.Directory("/tmp/welcome.nuxdir", NuxTrustPolicy.Development(allowLoopbackHttp: false)),
                new NuxConfiguration
                {
                    Resources = new Dictionary<string, NuxValue>
                    {
                        ["userName"] = NuxValue.String("Levi"),
                        ["cooldown"] = NuxValue.DurationMilliseconds(3000),
                    },
                    StartEvent = "launch",
                    StartArguments = new Dictionary<string, NuxValue> { ["tier"] = NuxValue.String("pro") },
                    PresentationMode = NuxPresentationMode.NativeModals,
                    ColorScheme = NuxColorSchemeMode.Dark,
                    PersistencePath = "/tmp/state.json",
                    UseDefaultAppAdapter = false,
                    Store = NuxStoreConfig.Disabled(),
                    OnOutcome = o => callbackOutcome = o,
                });

            Assert.Equal("nuxPresent", transport.Calls[1].Method);
            var startPayload = Wire.Object((string)transport.Calls[1].Args["startPayloadJson"]);
            Assert.Equal(handle.SessionId, (string)startPayload["sessionId"]);
            Assert.Equal("directory", (string)startPayload["source"]["kind"]);
            Assert.Equal("development", (string)startPayload["source"]["trust"]["kind"]);
            Assert.False((bool)startPayload["source"]["trust"]["allowLoopbackHttp"]);
            Assert.Equal("launch", (string)startPayload["startEvent"]);
            Assert.Equal("native_modals", (string)startPayload["presentationMode"]);
            Assert.Equal("dark", (string)startPayload["colorScheme"]);
            Assert.False((bool)startPayload["useDefaultAppAdapter"]);
            Assert.Equal("disabled", (string)startPayload["storeMode"]);
            Assert.Equal("Levi", (string)startPayload["resources"]["userName"]["v"]);

            await handle.SetResourceAsync("points", NuxValue.Number(99));
            Assert.Equal("nuxUpdateResources", transport.Calls[2].Method);
            var updatedRes = Wire.Object((string)transport.Calls[2].Args["resourcesJson"]);
            Assert.Equal(99.0, (double)updatedRes["points"]["v"]);

            await handle.SetColorSchemeAsync(NuxColorSchemeMode.Light);
            Assert.Equal("nuxSetColorScheme", transport.Calls[3].Method);
            Assert.Equal("light", (string)transport.Calls[3].Args["colorScheme"]);

            await handle.DismissAsync("user_closed");
            Assert.Equal("nuxDismiss", transport.Calls[4].Method);
            Assert.Equal("user_closed", (string)transport.Calls[4].Args["reason"]);

            // Cloud events are ignored by standalone client.
            transport.EmitCloud("nuxOutcome", new JObject { ["sessionId"] = handle.SessionId, ["kind"] = "exited" });
            Assert.Null(handle.Outcome);

            transport.EmitStandalone("nuxOutcome", new JObject
            {
                ["sessionId"] = handle.SessionId,
                ["kind"] = "dismissed",
                ["reason"] = "user_closed",
            });
            var outcome = await handle.OutcomeTask;
            Assert.Equal(NuxOutcome.Dismissed("user_closed"), outcome);
            Assert.Equal(outcome, handle.Outcome);
            Assert.Equal(outcome, callbackOutcome);

            // Post-terminal updates are no-ops.
            var countBefore = transport.Calls.Count;
            await handle.SetResourceAsync("late", NuxValue.Bool(true));
            await handle.DismissAsync();
            Assert.Equal(countBefore, transport.Calls.Count);
        }

        [Fact]
        public async Task ExternHandlersDispatchAsyncByLibraryAndSupportLiveUpdates()
        {
            var transport = new StandaloneFakeTransport();
            var client = new StandaloneNuxClient(transport);

            var externResponses = new List<(string RequestId, JObject Result)>();
            transport.Handler = (method, args) =>
            {
                if (method == "completeNuxExternCall")
                {
                    externResponses.Add(((string)args["requestId"], Wire.Object((string)args["resultJson"])));
                }
                return Task.FromResult<string>(null);
            };

            NuxExternCall capturedCall = null;
            var handle = await client.PresentAsync(
                NuxSource.AppBundle("welcome"),
                new NuxConfiguration
                {
                    SendHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("track", library: "analytics")] = call =>
                        {
                            capturedCall = call;
                            return Task.FromResult(NuxCallResult.Ok(NuxValue.String("recorded")));
                        },
                    },
                    SourceHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("profile")] = _ => Task.FromResult(
                            NuxCallResult.Fields(new[] { NuxValue.String("Levi"), NuxValue.Bool(true) })),
                        [new NuxExternKey("boom")] = _ => throw new InvalidOperationException("broken"),
                    },
                });

            // 1. Library-qualified send handler
            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "req-1",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "send",
                ["library"] = "analytics",
                ["name"] = "track",
                ["awaited"] = false,
                ["arguments"] = new JObject
                {
                    ["screen"] = NuxValue.String("hero").ToTaggedJson(),
                },
            });
            await Task.Delay(25);
            Assert.NotNull(capturedCall);
            Assert.Equal("analytics", capturedCall.Library);
            Assert.Equal("track", capturedCall.Name);
            Assert.False(capturedCall.Awaited);
            Assert.Equal("hero", capturedCall.Arguments["screen"].StringValue);
            Assert.Equal("req-1", externResponses[0].RequestId);
            Assert.Equal("ok", (string)externResponses[0].Result["kind"]);
            Assert.Equal("recorded", (string)externResponses[0].Result["value"]["v"]);

            // 2. Source handler returning fields
            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "req-2",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "source",
                ["name"] = "profile",
                ["awaited"] = true,
                ["arguments"] = new JObject(),
            });
            await Task.Delay(25);
            Assert.Equal("req-2", externResponses[1].RequestId);
            Assert.Equal("fields", (string)externResponses[1].Result["kind"]);
            Assert.Equal(2, ((JArray)externResponses[1].Result["fields"]).Count);

            // 3. Throwing handler maps to failure(error)
            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "req-3",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "source",
                ["name"] = "boom",
                ["awaited"] = true,
                ["arguments"] = new JObject(),
            });
            await Task.Delay(25);
            Assert.Equal("failure", (string)externResponses[2].Result["kind"]);
            Assert.Equal("error", (string)externResponses[2].Result["code"]);
            Assert.Equal("broken", (string)externResponses[2].Result["message"]);

            // 4. Live handler update swaps handlers and sends updated keys to native
            await handle.UpdateHandlersAsync(
                sendHandlers: new Dictionary<NuxExternKey, NuxExternHandler>
                {
                    [new NuxExternKey("v2_send")] = _ => Task.FromResult(NuxCallResult.Ok()),
                });
            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "req-4",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "send",
                ["library"] = "analytics",
                ["name"] = "track",
                ["awaited"] = false,
                ["arguments"] = new JObject(),
            });
            await Task.Delay(25);
            Assert.Equal("failure", (string)externResponses[3].Result["kind"]);
            Assert.Equal("refused", (string)externResponses[3].Result["code"]);
        }

        [Fact]
        public async Task CustomStoreDelegateHandlesProductHasPurchaseAndRestore()
        {
            var transport = new StandaloneFakeTransport();
            var client = new StandaloneNuxClient(transport);
            var store = new FakeStoreDelegate
            {
                OnProduct = id => id == "pro_annual"
                    ? Task.FromResult(new NuxStoreProduct(
                        id: "pro_annual",
                        title: "Pro Annual",
                        price: "$49.99",
                        period: "year",
                        perMonth: "$4.17",
                        owned: false,
                        offer: new NuxStoreOffer(NuxStoreOfferKind.FreeTrial, period: "week", units: 1, periods: 1, eligible: true)))
                    : throw NuxStoreException.Offline("No network"),
                OnHas = id => Task.FromResult(id == "pro_annual"),
                OnPurchase = _ => Task.FromResult(NuxStorePurchaseStatus.Completed),
                OnRestore = () => Task.FromResult(NuxStorePurchaseStatus.Pending),
            };

            var responses = new Dictionary<string, (string Method, JObject Args)>();
            transport.Handler = (method, args) =>
            {
                if (method.StartsWith("completeNuxStore", StringComparison.Ordinal))
                {
                    responses[(string)args["requestId"]] = (method, args);
                }
                return Task.FromResult<string>(null);
            };

            var handle = await client.PresentAsync(
                NuxSource.AppBundle("paywall"),
                new NuxConfiguration { Store = NuxStoreConfig.Custom(store) });

            transport.EmitStandalone("nuxStoreRequest", new JObject
            {
                ["requestId"] = "s-1",
                ["sessionId"] = handle.SessionId,
                ["operation"] = "product",
                ["productId"] = "pro_annual",
            });
            transport.EmitStandalone("nuxStoreRequest", new JObject
            {
                ["requestId"] = "s-2",
                ["sessionId"] = handle.SessionId,
                ["operation"] = "product",
                ["productId"] = "missing",
            });
            transport.EmitStandalone("nuxStoreRequest", new JObject
            {
                ["requestId"] = "s-3",
                ["sessionId"] = handle.SessionId,
                ["operation"] = "has",
                ["productId"] = "pro_annual",
            });
            transport.EmitStandalone("nuxStoreRequest", new JObject
            {
                ["requestId"] = "s-4",
                ["sessionId"] = handle.SessionId,
                ["operation"] = "purchase",
                ["productId"] = "pro_annual",
            });
            transport.EmitStandalone("nuxStoreRequest", new JObject
            {
                ["requestId"] = "s-5",
                ["sessionId"] = handle.SessionId,
                ["operation"] = "restore",
            });

            await Task.Delay(50);

            var p1 = Wire.Object((string)responses["s-1"].Args["responseJson"]);
            Assert.True((bool)p1["found"]);
            Assert.Equal("Pro Annual", (string)p1["product"]["title"]);
            Assert.Equal("free_trial", (string)p1["product"]["offer"]["kind"]);

            var p2 = Wire.Object((string)responses["s-2"].Args["responseJson"]);
            Assert.False((bool)p2["found"]);
            Assert.Equal("offline", (string)p2["errorCode"]);

            var h3 = Wire.Object((string)responses["s-3"].Args["responseJson"]);
            Assert.True((bool)h3["owned"]);

            Assert.Equal("completed", (string)responses["s-4"].Args["status"]);
            Assert.Equal("pending", (string)responses["s-5"].Args["status"]);
        }

        [Fact]
        public async Task DetachSettlesActiveSessionsAndUnsupportedPlatformFailsFast()
        {
            var editorTransport = new StandaloneFakeTransport { Platform = "editor" };
            var editorClient = new StandaloneNuxClient(editorTransport);
            var platformErr = await Assert.ThrowsAsync<NuxieException>(() => editorClient.PreloadAsync(NuxSource.AppBundle("welcome")));
            Assert.Equal("unsupportedPlatform", platformErr.Code);

            var androidTransport = new StandaloneFakeTransport { Platform = "android" };
            var androidClient = new StandaloneNuxClient(androidTransport);
            var handle = await androidClient.PresentAsync(NuxSource.AppBundle("welcome"));
            androidClient.Detach();
            var outcome = await handle.OutcomeTask;
            Assert.Equal(NuxOutcome.Dismissed("runtime_detached"), outcome);
            var detachErr = await Assert.ThrowsAsync<NuxieException>(() => androidClient.PreloadAsync(NuxSource.AppBundle("welcome")));
            Assert.Equal("runtimeDetached", detachErr.Code);
        }

        [Fact]
        public async Task FailedAndOverlappingHandlerUpdatesSerializeAndPreserveRegistrations()
        {
            var transport = new StandaloneFakeTransport { Platform = "android" };
            var client = new StandaloneNuxClient(transport);
            var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var updateCalls = new List<JObject>();
            var failNext = false;
            transport.Handler = (method, args) =>
            {
                if (method == "nuxUpdateHandlers")
                {
                    if (failNext)
                    {
                        failNext = false;
                        throw new NuxieException("unsupportedOperation", "cannot change adapters");
                    }
                    updateCalls.Add(Wire.Object((string)args["handlersJson"]));
                    if (updateCalls.Count == 1) return gate.Task;
                }
                return Task.FromResult<string>(null);
            };

            var origCount = 0;
            var handle = await client.PresentAsync(
                NuxSource.AppBundle("welcome"),
                new NuxConfiguration
                {
                    SendHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("orig")] = _ =>
                        {
                            origCount += 1;
                            return Task.FromResult(NuxCallResult.Ok());
                        },
                    },
                });

            failNext = true;
            var err = await Assert.ThrowsAsync<NuxieException>(() => handle.UpdateHandlersAsync(
                sendHandlers: new Dictionary<NuxExternKey, NuxExternHandler>
                {
                    [new NuxExternKey("other")] = _ => Task.FromResult(NuxCallResult.Ok()),
                }));
            Assert.Equal("unsupportedOperation", err.Code);

            // Original registration remains intact after native rejection.
            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "keep-1",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "send",
                ["name"] = "orig",
                ["awaited"] = false,
                ["arguments"] = new JObject(),
            });
            await Task.Delay(25);
            Assert.Equal(1, origCount);

            // Overlapping updates serialize without clobbering sibling fields.
            var first = handle.UpdateHandlersAsync(
                sendHandlers: new Dictionary<NuxExternKey, NuxExternHandler>
                {
                    [new NuxExternKey("a")] = _ => Task.FromResult(NuxCallResult.Ok()),
                });
            var second = handle.UpdateHandlersAsync(
                sourceHandlers: new Dictionary<NuxExternKey, NuxExternHandler>
                {
                    [new NuxExternKey("b")] = _ => Task.FromResult(NuxCallResult.Ok()),
                });
            gate.SetResult(null);
            await Task.WhenAll(first, second);

            Assert.Equal(2, updateCalls.Count);
            Assert.Single((JArray)updateCalls[0]["sendKeys"]);
            Assert.Empty((JArray)updateCalls[0]["sourceKeys"]);
            Assert.Single((JArray)updateCalls[1]["sendKeys"]);
            Assert.Single((JArray)updateCalls[1]["sourceKeys"]);
        }

        [Fact]
        public async Task FireAndForgetSendSurvivesTerminalOutcomeWhileSourceRefuses()
        {
            var transport = new StandaloneFakeTransport { Platform = "android" };
            var client = new StandaloneNuxClient(transport);
            var replies = new Dictionary<string, JObject>();
            transport.Handler = (method, args) =>
            {
                if (method == "completeNuxExternCall")
                {
                    replies[(string)args["requestId"]] = Wire.Object((string)args["resultJson"]);
                }
                return Task.FromResult<string>(null);
            };

            var seen = new List<string>();
            var handle = await client.PresentAsync(
                NuxSource.AppBundle("finish"),
                new NuxConfiguration
                {
                    SendHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("done", library: "analytics")] = call =>
                        {
                            seen.Add(call.Name);
                            return Task.FromResult(NuxCallResult.Ok());
                        },
                    },
                });

            transport.EmitStandalone("nuxOutcome", new JObject
            {
                ["sessionId"] = handle.SessionId,
                ["kind"] = "exited",
            });
            Assert.Equal(NuxOutcome.Exited(), await handle.OutcomeTask);

            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "late-send",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "send",
                ["library"] = "analytics",
                ["name"] = "done",
                ["awaited"] = false,
                ["arguments"] = new JObject(),
            });
            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "late-source",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "source",
                ["library"] = "analytics",
                ["name"] = "done",
                ["awaited"] = true,
                ["arguments"] = new JObject(),
            });
            await Task.Delay(25);

            Assert.Equal(new[] { "done" }, seen);
            Assert.Equal("ok", (string)replies["late-send"]["kind"]);
            Assert.Equal("session_closed", (string)replies["late-source"]["reason"]);
        }

        [Fact]
        public async Task InlineOnlyPresentationModeFailsFastWithUnsupportedOperation()
        {
            var transport = new StandaloneFakeTransport { Platform = "ios" };
            var client = new StandaloneNuxClient(transport);

            var err = await Assert.ThrowsAsync<NuxieException>(() => client.PresentAsync(
                NuxSource.AppBundle("welcome"),
                new NuxConfiguration { PresentationMode = NuxPresentationMode.InlineOnly }));
            Assert.Equal("unsupportedOperation", err.Code);
            Assert.Empty(transport.Calls);
        }

        [Fact]
        public async Task DetachPreservesCheckpointsAndDiscardsInFlightCallbackReplies()
        {
            var transport = new StandaloneFakeTransport { Platform = "ios" };
            var client = new StandaloneNuxClient(transport);
            var externGate = new TaskCompletionSource<NuxCallResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var storeGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var store = new FakeStoreDelegate { OnHas = _ => storeGate.Task };

            var handle = await client.PresentAsync(
                NuxSource.AppBundle("welcome"),
                new NuxConfiguration
                {
                    PersistencePath = "/tmp/welcome.checkpoint",
                    Store = NuxStoreConfig.Custom(store),
                    SourceHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("slow")] = _ => externGate.Task,
                    },
                });

            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "ext-late",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "source",
                ["name"] = "slow",
                ["awaited"] = true,
                ["arguments"] = new JObject(),
            });
            transport.EmitStandalone("nuxStoreRequest", new JObject
            {
                ["requestId"] = "store-late",
                ["sessionId"] = handle.SessionId,
                ["operation"] = "has",
                ["productId"] = "pro",
            });

            client.Detach();
            Assert.Equal(NuxOutcome.Dismissed("runtime_detached"), await handle.OutcomeTask);
            Assert.DoesNotContain(transport.Calls, call => call.Method == "nuxDismiss");

            var callsAtDetach = transport.Calls.Count;
            externGate.SetResult(NuxCallResult.Ok(NuxValue.String("late")));
            storeGate.SetResult(true);
            await Task.Delay(30);
            Assert.Equal(callsAtDetach, transport.Calls.Count);
        }

        [Fact]
        public async Task Iso8601ExternArgumentsRemainStringsWithoutDateMangling()
        {
            var transport = new StandaloneFakeTransport { Platform = "ios" };
            var client = new StandaloneNuxClient(transport);
            NuxExternCall captured = null;
            var handle = await client.PresentAsync(
                NuxSource.AppBundle("welcome"),
                new NuxConfiguration
                {
                    SendHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("log_ts")] = call =>
                        {
                            captured = call;
                            return Task.FromResult(NuxCallResult.Ok());
                        },
                    },
                });

            const string iso = "2026-12-17T07:12:11.897Z";
            var rawJson = "{\"standalone\":true,\"name\":\"nuxExternCall\",\"payload\":{\"requestId\":\"iso-1\",\"sessionId\":\""
                + handle.SessionId
                + "\",\"kind\":\"send\",\"name\":\"log_ts\",\"awaited\":false,\"arguments\":{\"ts\":{\"t\":\"string\",\"v\":\""
                + iso
                + "\"}}}}";
            transport.EmitRaw(rawJson);
            await Task.Delay(30);

            Assert.NotNull(captured);
            Assert.Equal(NuxValueKind.String, captured.Arguments["ts"].Kind);
            Assert.Equal(iso, captured.Arguments["ts"].StringValue);
        }

        [Fact]
        public async Task IncomingExternCallWaitsForInFlightHandlerUpdateCommit()
        {
            var transport = new StandaloneFakeTransport { Platform = "android" };
            var client = new StandaloneNuxClient(transport);
            var updateGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = new List<string>();
            transport.Handler = (method, _) => method == "nuxUpdateHandlers" ? updateGate.Task : Task.FromResult<string>(null);

            var handle = await client.PresentAsync(
                NuxSource.AppBundle("welcome"),
                new NuxConfiguration
                {
                    SendHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("ping")] = _ =>
                        {
                            calls.Add("v1");
                            return Task.FromResult(NuxCallResult.Ok());
                        },
                    },
                });

            var updateTask = handle.UpdateHandlersAsync(
                sendHandlers: new Dictionary<NuxExternKey, NuxExternHandler>
                {
                    [new NuxExternKey("ping")] = _ =>
                    {
                        calls.Add("v2");
                        return Task.FromResult(NuxCallResult.Ok());
                    },
                });

            // Simulate native completing nuxUpdateHandlers and emitting nuxExternCall in the same frame.
            updateGate.SetResult(null);
            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "race-1",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "send",
                ["name"] = "ping",
                ["awaited"] = false,
                ["arguments"] = new JObject(),
            });

            await updateTask;
            await Task.Delay(30);
            Assert.Equal(new[] { "v2" }, calls);
        }

        [Fact]
        public async Task ExpiredStoreRequestSkipsDelegateAndDoesNotStartPurchase()
        {
            var transport = new StandaloneFakeTransport { Platform = "ios" };
            var client = new StandaloneNuxClient(transport);
            var store = new FakeStoreDelegate();
            var handle = await client.PresentAsync(
                NuxSource.AppBundle("paywall"),
                new NuxConfiguration { Store = NuxStoreConfig.Custom(store) });

            var callsBefore = transport.Calls.Count;
            transport.EmitStandalone("nuxStoreRequest", new JObject
            {
                ["requestId"] = "expired-1",
                ["sessionId"] = handle.SessionId,
                ["operation"] = "purchase",
                ["productId"] = "pro_annual",
                ["expiresAtMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000,
            });
            await Task.Delay(30);

            Assert.Empty(store.Calls);
            Assert.Equal(callsBefore, transport.Calls.Count);
        }

        [Fact]
        public async Task SameFrameHandlerUpdateOutcomeAndDrainingSendUsesUpdatedHandler()
        {
            var transport = new StandaloneFakeTransport { Platform = "android" };
            var client = new StandaloneNuxClient(transport);
            var updateGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = new List<string>();
            transport.Handler = (method, _) => method == "nuxUpdateHandlers" ? updateGate.Task : Task.FromResult<string>(null);

            var handle = await client.PresentAsync(
                NuxSource.AppBundle("welcome"),
                new NuxConfiguration
                {
                    SendHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("finish")] = _ =>
                        {
                            calls.Add("old");
                            return Task.FromResult(NuxCallResult.Ok());
                        },
                    },
                });

            var updateTask = handle.UpdateHandlersAsync(
                sendHandlers: new Dictionary<NuxExternKey, NuxExternHandler>
                {
                    [new NuxExternKey("finish")] = _ =>
                    {
                        calls.Add("new");
                        return Task.FromResult(NuxCallResult.Ok());
                    },
                });

            // Simulate reply + outcome + draining fire-and-forget send arriving in the same frame.
            updateGate.SetResult(null);
            transport.EmitStandalone("nuxOutcome", new JObject
            {
                ["sessionId"] = handle.SessionId,
                ["kind"] = "exited",
            });
            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "late-v2",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "send",
                ["name"] = "finish",
                ["awaited"] = false,
                ["arguments"] = new JObject(),
            });

            await updateTask;
            await handle.OutcomeTask;
            await Task.Delay(30);
            Assert.Equal(new[] { "new" }, calls);
        }

        [Fact]
        public async Task DeepTaggedArgumentsParseAndUnencodableResultReturnsShapeFailure()
        {
            var transport = new StandaloneFakeTransport { Platform = "ios" };
            var client = new StandaloneNuxClient(transport);
            var replies = new Dictionary<string, JObject>();
            transport.Handler = (method, args) =>
            {
                if (method == "completeNuxExternCall")
                {
                    replies[(string)args["requestId"]] = Wire.ObjectNoDateParsing((string)args["resultJson"]);
                }
                return Task.FromResult<string>(null);
            };

            // Build a valid 40-level nested list (80+ JSON container levels) and an invalid 70-level return value.
            var deepArg = NuxValue.String("leaf");
            for (var i = 0; i < 40; i++) deepArg = NuxValue.List(new[] { deepArg });

            var tooDeepReturn = NuxValue.String("overflow");
            for (var i = 0; i < 70; i++) tooDeepReturn = NuxValue.List(new[] { tooDeepReturn });

            NuxValue receivedArg = null;
            var handle = await client.PresentAsync(
                NuxSource.AppBundle("deep"),
                new NuxConfiguration
                {
                    SourceHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("echo")] = call =>
                        {
                            receivedArg = call.Arguments["payload"];
                            return Task.FromResult(NuxCallResult.Ok(tooDeepReturn));
                        },
                    },
                });

            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "deep-1",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "source",
                ["name"] = "echo",
                ["awaited"] = true,
                ["arguments"] = new JObject { ["payload"] = deepArg.ToTaggedJson() },
            });
            await Task.Delay(30);

            Assert.Equal(deepArg, receivedArg);
            Assert.Equal("failure", (string)replies["deep-1"]["kind"]);
            Assert.Equal("shape", (string)replies["deep-1"]["code"]);
        }

        [Fact]
        public async Task ExpiredAwaitedExternSkipsHandlerAndCloudClientIgnoresDeepStandaloneEvents()
        {
            var transport = new StandaloneFakeTransport { Platform = "ios" };
            var standalone = new StandaloneNuxClient(transport);
            var cloud = new Client(transport);
            var cloudErrors = new List<NuxieException>();
            using var sub = cloud.SubscribeErrors(err => cloudErrors.Add(err));

            var sourceInvoked = 0;
            var sendInvoked = 0;
            var handle = await standalone.PresentAsync(
                NuxSource.AppBundle("welcome"),
                new NuxConfiguration
                {
                    SourceHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("slow_source")] = _ =>
                        {
                            sourceInvoked += 1;
                            return Task.FromResult(NuxCallResult.Ok());
                        },
                    },
                    SendHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                    {
                        [new NuxExternKey("late_send")] = _ =>
                        {
                            sendInvoked += 1;
                            return Task.FromResult(NuxCallResult.Ok());
                        },
                    },
                });

            var deep = NuxValue.String("leaf");
            for (var i = 0; i < 40; i++) deep = NuxValue.List(new[] { deep });

            // Expired awaited source call must not invoke handler.
            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "exp-src",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "source",
                ["name"] = "slow_source",
                ["awaited"] = true,
                ["expiresAtMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000,
                ["arguments"] = new JObject { ["deep"] = deep.ToTaggedJson() },
            });

            // Fire-and-forget send still runs even with deep arguments and causes zero cloud observer errors.
            transport.EmitStandalone("nuxExternCall", new JObject
            {
                ["requestId"] = "ok-send",
                ["sessionId"] = handle.SessionId,
                ["kind"] = "send",
                ["name"] = "late_send",
                ["awaited"] = false,
                ["arguments"] = new JObject { ["deep"] = deep.ToTaggedJson() },
            });

            await Task.Delay(30);
            Assert.Equal(0, sourceInvoked);
            Assert.Equal(1, sendInvoked);
            Assert.Empty(cloudErrors);
        }
    }
}
