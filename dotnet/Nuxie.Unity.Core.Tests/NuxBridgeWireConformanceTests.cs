using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Nuxie.Unity;
using Nuxie.Unity.Internal;
using Xunit;

namespace Nuxie.Unity.Tests
{
    /// <summary>
    /// Verifies C# standalone Nux wire encoding, decoding, and event dispatch against
    /// the canonical cross-wrapper conformance vectors in <c>nux-bridge-conformance.json</c>.
    /// </summary>
    public sealed class NuxBridgeWireConformanceTests
    {
        private static JObject LoadFixture()
        {
            foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var current = new DirectoryInfo(start);
                while (current != null)
                {
                    var candidate = Path.Combine(
                        current.FullName,
                        "dotnet",
                        "Nuxie.Unity.Core.Tests",
                        "Fixtures",
                        "nux-bridge-conformance.json");
                    if (File.Exists(candidate))
                    {
                        using (var sr = new StringReader(File.ReadAllText(candidate)))
                        using (var jr = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None, MaxDepth = 256 })
                        {
                            return JObject.Load(jr);
                        }
                    }
                    current = current.Parent;
                }
            }
            throw new InvalidOperationException("Unable to locate Fixtures/nux-bridge-conformance.json.");
        }

        private static bool JsonEquivalent(JToken expected, JToken actual)
        {
            if (ReferenceEquals(expected, actual)) return true;
            if (expected == null || actual == null) return false;
            if (expected is JObject eo && actual is JObject ao)
            {
                if (eo.Count != ao.Count) return false;
                foreach (var prop in eo.Properties())
                {
                    if (!ao.TryGetValue(prop.Name, out var actualProp)) return false;
                    if (!JsonEquivalent(prop.Value, actualProp)) return false;
                }
                return true;
            }
            if (expected is JArray ea && actual is JArray aa)
            {
                if (ea.Count != aa.Count) return false;
                for (int i = 0; i < ea.Count; i++)
                {
                    if (!JsonEquivalent(ea[i], aa[i])) return false;
                }
                return true;
            }
            bool expNum = expected.Type == JTokenType.Integer || expected.Type == JTokenType.Float;
            bool actNum = actual.Type == JTokenType.Integer || actual.Type == JTokenType.Float;
            if (expNum && actNum)
            {
                if (expected.Type == JTokenType.Integer && actual.Type == JTokenType.Integer)
                {
                    return expected.Value<long>() == actual.Value<long>();
                }
                return Convert.ToDouble(((JValue)expected).Value, System.Globalization.CultureInfo.InvariantCulture)
                    .Equals(Convert.ToDouble(((JValue)actual).Value, System.Globalization.CultureInfo.InvariantCulture));
            }
            return expected.Type == actual.Type && JToken.DeepEquals(expected, actual);
        }

        private static string KindWireName(NuxValueKind kind)
        {
            switch (kind)
            {
                case NuxValueKind.Null: return "null";
                case NuxValueKind.Bool: return "bool";
                case NuxValueKind.Number: return "number";
                case NuxValueKind.String: return "string";
                case NuxValueKind.DurationMilliseconds: return "duration_ms";
                case NuxValueKind.MomentMilliseconds: return "moment_ms";
                case NuxValueKind.List: return "list";
                case NuxValueKind.Record: return "record";
                default: throw new InvalidOperationException("Unknown kind: " + kind);
            }
        }

        private static NuxTrustPolicy BuildTrustPolicyFromWire(JObject wire)
        {
            var kind = (string)wire["kind"];
            switch (kind)
            {
                case "app_bundle":
                    return NuxTrustPolicy.AppBundle();
                case "development":
                    return NuxTrustPolicy.Development(
                        allowLoopbackHttp: wire["allowLoopbackHttp"] != null ? (bool)wire["allowLoopbackHttp"] : true);
                case "unsigned_remote_unsafe":
                    return NuxTrustPolicy.UnsignedRemoteUnsafe();
                case "signed":
                    var keys = new List<NuxPublicKey>();
                    if (wire["publicKeys"] is JArray keyArray)
                    {
                        foreach (JObject entry in keyArray)
                        {
                            keys.Add(new NuxPublicKey((string)entry["key"], (string)entry["id"]));
                        }
                    }
                    return NuxTrustPolicy.Signed(
                        publicKeys: keys,
                        bundleId: (string)wire["bundleId"],
                        minimumVersion: wire["minimumVersion"] != null ? (long?)wire["minimumVersion"] : null,
                        enforceExpiration: wire["enforceExpiration"] != null ? (bool)wire["enforceExpiration"] : true,
                        clockSkewToleranceMs: wire["clockSkewToleranceMs"] != null ? (long)wire["clockSkewToleranceMs"] : 300_000,
                        enforceMonotonicVersion: wire["enforceMonotonicVersion"] != null ? (bool)wire["enforceMonotonicVersion"] : false,
                        watermarkStoragePath: (string)wire["watermarkStoragePath"],
                        antiRollbackTrustDomain: (string)wire["antiRollbackTrustDomain"]);
                default:
                    throw new NuxieException("invalidTrustPolicy", "Unknown trust kind: " + kind);
            }
        }

        private static NuxCachePolicy ParseCachePolicyWire(string wire)
        {
            switch (wire)
            {
                case null:
                case "cache_first_then_refresh": return NuxCachePolicy.CacheFirstThenRefresh;
                case "network_first_with_fallback": return NuxCachePolicy.NetworkFirstWithFallback;
                case "cache_only": return NuxCachePolicy.CacheOnly;
                default: throw new NuxieException("invalidArgument", "Unknown cachePolicy: " + wire);
            }
        }

        private static NuxSource BuildSourceFromWire(JObject wire)
        {
            var kind = (string)wire["kind"];
            switch (kind)
            {
                case "app_bundle":
                    return NuxSource.AppBundle((string)wire["name"]);
                case "directory":
                    return NuxSource.Directory((string)wire["path"], BuildTrustPolicyFromWire((JObject)wire["trust"]));
                case "archive":
                    return NuxSource.Archive((string)wire["path"], wire["trust"] is JObject at ? BuildTrustPolicyFromWire(at) : null);
                case "remote":
                    return NuxSource.Remote(
                        (string)wire["url"],
                        wire["trust"] is JObject rt ? BuildTrustPolicyFromWire(rt) : null,
                        ParseCachePolicyWire((string)wire["cachePolicy"]));
                default:
                    throw new NuxieException("invalidArgument", "Unsupported kind: " + kind);
            }
        }

        [Fact]
        public void FixtureMetadataMatchesExpectedContract()
        {
            var fixture = LoadFixture();
            Assert.Equal(1, (int)fixture["schemaVersion"]);
            Assert.Equal("nux-standalone-bridge-wire-v1", (string)fixture["contract"]);
        }

        [Fact]
        public void NuxValueValidVectorsRoundTripLosslessly()
        {
            var fixture = LoadFixture();
            var validCases = (JArray)fixture["nuxValue"]["valid"];
            Assert.NotEmpty(validCases);

            foreach (JObject vector in validCases)
            {
                var id = (string)vector["id"];
                var expectedKind = (string)vector["kind"];
                var wire = (JObject)vector["wire"];

                var decoded = NuxValue.FromTaggedJson(wire);
                Assert.True(
                    expectedKind == KindWireName(decoded.Kind),
                    "Vector " + id + " decoded unexpected kind " + decoded.Kind);

                var reencoded = decoded.ToTaggedJson();
                var roundTripped = NuxValue.FromTaggedJson(reencoded);
                Assert.Equal(decoded, roundTripped);
                Assert.Equal(expectedKind, (string)reencoded["t"]);
            }

            // Decimal-string 64-bit integer compatibility for stringifyInt64 bridges.
            var maxMoment = NuxValue.FromTaggedJson(new JObject { ["t"] = "moment_ms", ["v"] = long.MaxValue.ToString() });
            Assert.Equal(NuxValueKind.MomentMilliseconds, maxMoment.Kind);
            Assert.Equal(long.MaxValue, maxMoment.MillisecondsValue);

            var negDuration = NuxValue.FromTaggedJson(new JObject { ["t"] = "duration_ms", ["v"] = "-250" });
            Assert.Equal(NuxValueKind.DurationMilliseconds, negDuration.Kind);
            Assert.Equal(-250L, negDuration.MillisecondsValue);
        }

        [Fact]
        public void NuxValueInvalidVectorsFailWithExpectedErrorCode()
        {
            var fixture = LoadFixture();
            var invalidCases = (JArray)fixture["nuxValue"]["invalid"];
            Assert.NotEmpty(invalidCases);

            foreach (JObject vector in invalidCases)
            {
                var id = (string)vector["id"];
                var expectedCode = (string)vector["expectedErrorCode"];
                var wire = vector["wire"];
                var maxDepth = vector["maxDepthLimit"] != null ? (int)vector["maxDepthLimit"] : 64;

                var ex = Assert.Throws<NuxieException>(() => NuxValue.FromTaggedJson(wire, depth: 0, maxDepth: maxDepth));
                Assert.True(
                    expectedCode == ex.Code,
                    "Vector " + id + " threw code '" + ex.Code + "', expected '" + expectedCode + "'");
            }
        }

        [Fact]
        public void NuxSourceAndTrustPolicyVectorsConformToWireSchema()
        {
            var fixture = LoadFixture();

            foreach (JObject vector in (JArray)fixture["nuxTrustPolicy"]["valid"])
            {
                var id = (string)vector["id"];
                var wire = (JObject)vector["wire"];
                var expectedKind = (string)vector["expectedKind"];

                var policy = BuildTrustPolicyFromWire(wire);
                var encoded = policy.ToWireJson();
                Assert.True(expectedKind == (string)encoded["kind"], "Trust vector " + id + " kind mismatch");

                if (expectedKind == "signed")
                {
                    Assert.Equal((string)wire["bundleId"], (string)encoded["bundleId"]);
                    if (wire["antiRollbackTrustDomain"] != null)
                        Assert.Equal((string)wire["antiRollbackTrustDomain"], (string)encoded["antiRollbackTrustDomain"]);
                    if (wire["watermarkStoragePath"] != null)
                        Assert.Equal((string)wire["watermarkStoragePath"], (string)encoded["watermarkStoragePath"]);
                    if (wire["minimumVersion"] != null)
                        Assert.Equal((long)wire["minimumVersion"], (long)encoded["minimumVersion"]);
                }
            }

            foreach (JObject vector in (JArray)fixture["nuxSource"]["valid"])
            {
                var id = (string)vector["id"];
                var wire = (JObject)vector["wire"];
                var expectedKind = (string)vector["expectedKind"];

                var source = BuildSourceFromWire(wire);
                var encoded = source.ToWireJson();
                Assert.True(expectedKind == (string)encoded["kind"], "Source vector " + id + " kind mismatch");
                if (wire["name"] != null) Assert.Equal((string)wire["name"], (string)encoded["name"]);
                if (wire["path"] != null) Assert.Equal((string)wire["path"], (string)encoded["path"]);
                if (wire["url"] != null) Assert.Equal((string)wire["url"], (string)encoded["url"]);
                if (wire["cachePolicy"] != null) Assert.Equal((string)wire["cachePolicy"], (string)encoded["cachePolicy"]);
            }

            // C#-enforced invalid source vectors
            var invalidSourceById = ((JArray)fixture["nuxSource"]["invalid"])
                .OfType<JObject>()
                .ToDictionary(v => (string)v["id"], v => v);

            Assert.Equal("invalidArgument", Assert.Throws<NuxieException>(() =>
                BuildSourceFromWire((JObject)invalidSourceById["app_bundle_empty_name"]["wire"])).Code);
            Assert.Equal("invalidArgument", Assert.Throws<NuxieException>(() =>
                BuildSourceFromWire((JObject)invalidSourceById["directory_empty_path"]["wire"])).Code);
            Assert.Throws<ArgumentNullException>(() =>
                BuildSourceFromWire((JObject)invalidSourceById["archive_missing_trust"]["wire"]));
            Assert.Equal("invalidURL", Assert.Throws<NuxieException>(() =>
                BuildSourceFromWire((JObject)invalidSourceById["remote_empty_url"]["wire"])).Code);
            Assert.Equal("invalidURL", Assert.Throws<NuxieException>(() =>
                BuildSourceFromWire((JObject)invalidSourceById["remote_loopback_http_disallowed"]["wire"])).Code);

            // C#-enforced invalid trust vectors
            var invalidTrustById = ((JArray)fixture["nuxTrustPolicy"]["invalid"])
                .OfType<JObject>()
                .ToDictionary(v => (string)v["id"], v => v);

            Assert.Equal("invalidTrustPolicy", Assert.Throws<NuxieException>(() =>
                BuildTrustPolicyFromWire((JObject)invalidTrustById["signed_empty_public_keys"]["wire"])).Code);
            Assert.Equal("invalidTrustPolicy", Assert.Throws<NuxieException>(() =>
                BuildTrustPolicyFromWire((JObject)invalidTrustById["signed_blank_bundle_id"]["wire"])).Code);
            Assert.Equal("invalidTrustPolicy", Assert.Throws<NuxieException>(() =>
                BuildTrustPolicyFromWire((JObject)invalidTrustById["signed_zero_minimum_version"]["wire"])).Code);
        }

        [Fact]
        public async Task PolicyEnumWireTokensMatchConformanceFixture()
        {
            var fixture = LoadFixture();

            // Cache policy tokens
            var expectedCacheTokens = ((JArray)fixture["nuxCachePolicy"]["valid"])
                .Select(v => (string)v["wire"])
                .ToHashSet(StringComparer.Ordinal);
            var actualCacheTokens = new[]
            {
                NuxCachePolicy.CacheFirstThenRefresh,
                NuxCachePolicy.NetworkFirstWithFallback,
                NuxCachePolicy.CacheOnly,
            }.Select(p => (string)NuxSource.Remote("https://cdn.example.com/a.nux", NuxTrustPolicy.Development(), p).ToWireJson()["cachePolicy"])
             .ToHashSet(StringComparer.Ordinal);
            Assert.Equal(expectedCacheTokens, actualCacheTokens);

            // Color scheme & presentation mode tokens via start payload
            var transport = new StandaloneFakeTransport { Platform = "ios" };
            var client = new StandaloneNuxClient(transport);

            var expectedSchemes = ((JArray)fixture["nuxColorSchemeMode"]["valid"])
                .Select(v => (string)v["wire"])
                .ToHashSet(StringComparer.Ordinal);
            var actualSchemes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mode in new[] { NuxColorSchemeMode.System, NuxColorSchemeMode.Light, NuxColorSchemeMode.Dark })
            {
                var h = await client.PresentAsync(NuxSource.AppBundle("intro.nux"), new NuxConfiguration { ColorScheme = mode });
                var start = Wire.Object((string)transport.Calls[transport.Calls.Count - 1].Args["startPayloadJson"]);
                actualSchemes.Add((string)start["colorScheme"]);
                transport.EmitStandalone("nuxOutcome", new JObject { ["sessionId"] = h.SessionId, ["kind"] = "exited" });
            }
            Assert.Equal(expectedSchemes, actualSchemes);

            var expectedModalModes = ((JArray)fixture["nuxPresentationMode"]["valid"])
                .Select(v => (string)v["wire"])
                .Where(w => w != "inline_only")
                .ToHashSet(StringComparer.Ordinal);
            var actualModalModes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pMode in new[] { NuxPresentationMode.Automatic, NuxPresentationMode.NativeModals })
            {
                var h = await client.PresentAsync(NuxSource.AppBundle("intro.nux"), new NuxConfiguration { PresentationMode = pMode });
                var start = Wire.Object((string)transport.Calls[transport.Calls.Count - 1].Args["startPayloadJson"]);
                actualModalModes.Add((string)start["presentationMode"]);
                transport.EmitStandalone("nuxOutcome", new JObject { ["sessionId"] = h.SessionId, ["kind"] = "exited" });
            }
            Assert.Equal(expectedModalModes, actualModalModes);
        }

        [Fact]
        public void ExternResultValidVectorsEncodeToExactWireJson()
        {
            var fixture = LoadFixture();
            var validResults = (JArray)fixture["nuxExternResult"]["valid"];
            Assert.NotEmpty(validResults);

            foreach (JObject vector in validResults)
            {
                var id = (string)vector["id"];
                var wire = (JObject)vector["wire"];
                var kind = (string)vector["expectedKind"];

                NuxCallResult constructed;
                if (kind == "ok")
                {
                    constructed = wire["value"] != null
                        ? NuxCallResult.Ok(NuxValue.FromTaggedJson(wire["value"]))
                        : NuxCallResult.Ok();
                }
                else if (kind == "fields")
                {
                    var fields = ((JArray)wire["fields"]).Select(tok => NuxValue.FromTaggedJson(tok)).ToList();
                    constructed = NuxCallResult.Fields(fields);
                }
                else
                {
                    var failureCode = (NuxFailureCode)Enum.Parse(typeof(NuxFailureCode), (string)wire["code"], ignoreCase: true);
                    constructed = NuxCallResult.Failure((string)wire["reason"], (string)wire["message"], failureCode);
                }

                var encoded = constructed.ToWireJson();
                Assert.True(
                    JsonEquivalent(wire, encoded),
                    "ExternResult vector " + id + " mismatch.\nExpected: " + wire + "\nActual: " + encoded);
            }
        }

        [Fact]
        public async Task StoreProductHasAndPurchaseStatusConformToWireSchema()
        {
            var fixture = LoadFixture();
            var storeProductValid = (JArray)fixture["nuxStoreProduct"]["valid"];
            var storeProductErrors = (JArray)fixture["nuxStoreProduct"]["errors"];
            var storeHasValid = (JArray)fixture["nuxStoreHas"]["valid"];
            var storeHasErrors = (JArray)fixture["nuxStoreHas"]["errors"];
            var storeStatuses = (JArray)fixture["nuxStorePurchaseStatus"]["valid"];

            // Verify NuxStoreProduct.ToWireJson matches every found product vector
            foreach (JObject vector in storeProductValid)
            {
                var id = (string)vector["id"];
                var wire = (JObject)vector["wire"];
                if (!(bool)vector["expectedFound"]) continue;

                var p = (JObject)wire["product"];
                NuxStoreOffer offer = null;
                if (p["offer"] is JObject o)
                {
                    var offerKind = (string)o["kind"] == "free_trial" ? NuxStoreOfferKind.FreeTrial
                        : (string)o["kind"] == "pay_as_you_go" ? NuxStoreOfferKind.PayAsYouGo
                        : NuxStoreOfferKind.PayUpFront;
                    offer = new NuxStoreOffer(
                        offerKind,
                        price: (string)o["price"],
                        period: (string)o["period"],
                        units: o["units"] != null ? (double?)o["units"] : null,
                        periods: o["periods"] != null ? (double?)o["periods"] : null,
                        eligible: (bool)o["eligible"]);
                }
                var product = new NuxStoreProduct(
                    id: (string)p["id"],
                    title: (string)p["title"],
                    price: (string)p["price"],
                    period: (string)p["period"],
                    perMonth: (string)p["perMonth"],
                    owned: (bool)p["owned"],
                    offer: offer);

                var encoded = product.ToWireJson();
                Assert.True(
                    JsonEquivalent(p, encoded),
                    "StoreProduct vector " + id + " mismatch.\nExpected: " + p + "\nActual: " + encoded);
            }

            // Drive StandaloneNuxClient against store error & status vectors
            var transport = new StandaloneFakeTransport { Platform = "android" };
            var replies = new Dictionary<string, (string Method, JObject Args)>();
            transport.Handler = (method, args) =>
            {
                if (method.StartsWith("completeNuxStore", StringComparison.Ordinal))
                {
                    replies[(string)args["requestId"]] = (method, args);
                }
                return Task.FromResult<string>(null);
            };

            var storeDelegate = new ConformanceStoreDelegate();
            var client = new StandaloneNuxClient(transport);
            var handle = await client.PresentAsync(
                NuxSource.AppBundle("paywall.nux"),
                new NuxConfiguration { Store = NuxStoreConfig.Custom(storeDelegate) });

            // Product errors
            foreach (JObject vector in storeProductErrors)
            {
                var id = (string)vector["id"];
                var expected = (JObject)vector["wire"];
                var code = (string)vector["expectedStoreError"];
                storeDelegate.NextProduct = _ => throw MakeStoreError(code, (string)expected["errorMessage"]);
                transport.EmitStandalone("nuxStoreRequest", new JObject
                {
                    ["requestId"] = id,
                    ["sessionId"] = handle.SessionId,
                    ["operation"] = "product",
                    ["productId"] = "pro_annual",
                });
                await WaitForReply(replies, id);
                var body = Wire.Object((string)replies[id].Args["responseJson"]);
                Assert.False((bool)body["found"]);
                Assert.Equal((string)expected["errorCode"], (string)body["errorCode"]);
                Assert.Equal((string)expected["errorMessage"], (string)body["errorMessage"]);
            }

            // Has valid + errors
            foreach (JObject vector in storeHasValid)
            {
                var id = (string)vector["id"];
                var owned = (bool)vector["expectedOwned"];
                storeDelegate.NextHas = _ => Task.FromResult(owned);
                transport.EmitStandalone("nuxStoreRequest", new JObject
                {
                    ["requestId"] = id,
                    ["sessionId"] = handle.SessionId,
                    ["operation"] = "has",
                    ["productId"] = "pro_annual",
                });
                await WaitForReply(replies, id);
                var body = Wire.Object((string)replies[id].Args["responseJson"]);
                Assert.Equal(owned, (bool)body["owned"]);
            }

            foreach (JObject vector in storeHasErrors)
            {
                var id = (string)vector["id"];
                var expected = (JObject)vector["wire"];
                var code = (string)vector["expectedStoreError"];
                storeDelegate.NextHas = _ => throw MakeStoreError(code, (string)expected["errorMessage"]);
                transport.EmitStandalone("nuxStoreRequest", new JObject
                {
                    ["requestId"] = id,
                    ["sessionId"] = handle.SessionId,
                    ["operation"] = "has",
                    ["productId"] = "pro_annual",
                });
                await WaitForReply(replies, id);
                var body = Wire.Object((string)replies[id].Args["responseJson"]);
                Assert.Equal((string)expected["errorCode"], (string)body["errorCode"]);
                Assert.Equal((string)expected["errorMessage"], (string)body["errorMessage"]);
            }

            // Purchase status tokens
            foreach (JObject vector in storeStatuses)
            {
                var id = "status_" + (string)vector["id"];
                var wireStatus = (string)vector["wire"];
                var parsed = (NuxStorePurchaseStatus)Enum.Parse(typeof(NuxStorePurchaseStatus), wireStatus, ignoreCase: true);
                storeDelegate.NextPurchase = _ => Task.FromResult(parsed);
                transport.EmitStandalone("nuxStoreRequest", new JObject
                {
                    ["requestId"] = id,
                    ["sessionId"] = handle.SessionId,
                    ["operation"] = "purchase",
                    ["productId"] = "pro_annual",
                });
                await WaitForReply(replies, id);
                Assert.Equal(wireStatus, (string)replies[id].Args["status"]);
            }
        }

        [Fact]
        public async Task EventEnvelopesAndOutcomesDecodeAndDispatchConformantly()
        {
            var fixture = LoadFixture();
            var envelopes = (JObject)fixture["eventEnvelopes"];

            // 1. nuxExternCall envelopes
            {
                var transport = new StandaloneFakeTransport { Platform = "ios" };
                var replies = new Dictionary<string, JObject>();
                transport.Handler = (method, args) =>
                {
                    if (method == "completeNuxExternCall")
                        replies[(string)args["requestId"]] = Wire.Object((string)args["resultJson"]);
                    return Task.FromResult<string>(null);
                };

                var seenCalls = new Dictionary<string, NuxExternCall>();
                var client = new StandaloneNuxClient(transport);
                var handle = await client.PresentAsync(
                    NuxSource.AppBundle("intro.nux"),
                    new NuxConfiguration
                    {
                        SendHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                        {
                            [new NuxExternKey("track", library: "acme/analytics")] = call =>
                            {
                                seenCalls["track"] = call;
                                return Task.FromResult(NuxCallResult.Ok());
                            },
                        },
                        SourceHandlers = new Dictionary<NuxExternKey, NuxExternHandler>
                        {
                            [new NuxExternKey("profile", library: "acme/account")] = call =>
                            {
                                seenCalls["profile"] = call;
                                return Task.FromResult(NuxCallResult.Ok(NuxValue.String("ok")));
                            },
                            [new NuxExternKey("currentStreak")] = call =>
                            {
                                seenCalls["currentStreak"] = call;
                                return Task.FromResult(NuxCallResult.Ok(NuxValue.Number(7)));
                            },
                        },
                    });

                var futureMs = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds();
                foreach (JObject entry in (JArray)envelopes["nuxExternCall"])
                {
                    var env = (JObject)entry["envelope"].DeepClone();
                    var payload = (JObject)env["payload"];
                    payload["sessionId"] = handle.SessionId;
                    if (payload["expiresAtMs"] != null) payload["expiresAtMs"] = futureMs;
                    transport.EmitRaw(Wire.Encode(env));
                    await WaitForReply(replies, (string)payload["requestId"]);
                    Assert.Equal("ok", (string)replies[(string)payload["requestId"]]["kind"]);
                }

                Assert.Equal("acme/analytics", seenCalls["track"].Library);
                Assert.False(seenCalls["track"].Awaited);
                Assert.Equal(1.0, seenCalls["track"].Arguments["step"].NumberValue);
                Assert.Equal("welcome", seenCalls["track"].Arguments["screen"].StringValue);

                Assert.Equal("acme/account", seenCalls["profile"].Library);
                Assert.True(seenCalls["profile"].Awaited);
                Assert.Equal(5000L, seenCalls["profile"].Arguments["ttl"].MillisecondsValue);

                Assert.Null(seenCalls["currentStreak"].Library);
                Assert.True(seenCalls["currentStreak"].Awaited);
            }

            // 2. nuxStoreRequest envelopes
            {
                var transport = new StandaloneFakeTransport { Platform = "android" };
                var replies = new Dictionary<string, (string Method, JObject Args)>();
                transport.Handler = (method, args) =>
                {
                    if (method.StartsWith("completeNuxStore", StringComparison.Ordinal))
                        replies[(string)args["requestId"]] = (method, args);
                    return Task.FromResult<string>(null);
                };

                var storeDelegate = new ConformanceStoreDelegate
                {
                    NextProduct = id => Task.FromResult(new NuxStoreProduct(id, "Pro", "$49.99", "year")),
                    NextHas = _ => Task.FromResult(true),
                    NextPurchase = _ => Task.FromResult(NuxStorePurchaseStatus.Completed),
                    NextRestore = () => Task.FromResult(NuxStorePurchaseStatus.Completed),
                };
                var client = new StandaloneNuxClient(transport);
                var handle = await client.PresentAsync(
                    NuxSource.AppBundle("paywall.nux"),
                    new NuxConfiguration { Store = NuxStoreConfig.Custom(storeDelegate) });

                var futureMs = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds();
                foreach (JObject entry in (JArray)envelopes["nuxStoreRequest"])
                {
                    var env = (JObject)entry["envelope"].DeepClone();
                    var payload = (JObject)env["payload"];
                    payload["sessionId"] = handle.SessionId;
                    if (payload["expiresAtMs"] != null) payload["expiresAtMs"] = futureMs;
                    transport.EmitRaw(Wire.Encode(env));
                    await WaitForReply(replies, (string)payload["requestId"]);
                }

                Assert.Equal(4, replies.Count);
            }

            // 3. nuxOutcome vectors & envelopes + nuxIntrinsicSize tolerance
            var outcomePayloads = ((JArray)fixture["nuxOutcome"]["valid"])
                .Select(v => (JObject)v["wire"])
                .Concat(((JArray)envelopes["nuxOutcome"]).Select(e => (JObject)e["envelope"]["payload"]))
                .ToList();

            foreach (var rawPayload in outcomePayloads)
            {
                var transport = new StandaloneFakeTransport { Platform = "ios" };
                var client = new StandaloneNuxClient(transport);
                var handle = await client.PresentAsync(NuxSource.AppBundle("intro.nux"));

                // Emit nuxIntrinsicSize envelopes first to verify modal-only C# host ignores them cleanly.
                foreach (JObject sizeEntry in (JArray)envelopes["nuxIntrinsicSize"])
                {
                    var sizeEnv = (JObject)sizeEntry["envelope"].DeepClone();
                    sizeEnv["payload"]["sessionId"] = handle.SessionId;
                    transport.EmitRaw(Wire.Encode(sizeEnv));
                }

                var payload = (JObject)rawPayload.DeepClone();
                payload["sessionId"] = handle.SessionId;
                transport.EmitRaw(Wire.Encode(new JObject
                {
                    ["standalone"] = true,
                    ["name"] = "nuxOutcome",
                    ["payload"] = payload,
                }));

                var outcome = await handle.OutcomeTask;
                var expectedKind = (string)payload["kind"];
                if (expectedKind == "exited")
                {
                    Assert.Equal(NuxOutcome.Exited(), outcome);
                }
                else if (expectedKind == "dismissed")
                {
                    Assert.Equal(NuxOutcome.Dismissed((string)payload["reason"]), outcome);
                }
                else
                {
                    Assert.Equal(
                        NuxOutcome.Failed((string)payload["errorCode"], (string)payload["errorMessage"]),
                        outcome);
                }
            }
        }

        private static NuxStoreException MakeStoreError(string code, string message)
        {
            if (code == "offline") return NuxStoreException.Offline(message);
            if (code == "timeout") return NuxStoreException.Timeout(message);
            return NuxStoreException.Other(message);
        }

        private static async Task WaitForReply<T>(IDictionary<string, T> replies, string requestId)
        {
            for (var i = 0; i < 100 && !replies.ContainsKey(requestId); i++)
            {
                await Task.Delay(5);
            }
            Assert.True(replies.ContainsKey(requestId), "Timed out waiting for reply to request " + requestId);
        }

        private sealed class ConformanceStoreDelegate : INuxStoreDelegate
        {
            internal Func<string, Task<NuxStoreProduct>> NextProduct = _ => Task.FromResult<NuxStoreProduct>(null);
            internal Func<string, Task<bool>> NextHas = _ => Task.FromResult(false);
            internal Func<string, Task<NuxStorePurchaseStatus>> NextPurchase = _ => Task.FromResult(NuxStorePurchaseStatus.Failed);
            internal Func<Task<NuxStorePurchaseStatus>> NextRestore = () => Task.FromResult(NuxStorePurchaseStatus.Failed);

            public Task<NuxStoreProduct> ProductAsync(string id) => NextProduct(id);
            public Task<bool> HasAsync(string id) => NextHas(id);
            public Task<NuxStorePurchaseStatus> PurchaseAsync(string productId) => NextPurchase(productId);
            public Task<NuxStorePurchaseStatus> RestoreAsync() => NextRestore();
        }
    }
}
