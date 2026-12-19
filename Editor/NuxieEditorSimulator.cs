using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Nuxie.Unity.Internal;
namespace Nuxie.Unity.Editor
{
    /// <summary>Explicit, in-memory simulation. Never connects to Nuxie or a store.</summary>
    public sealed class NuxieEditorSimulator : IDisposable
    {
        private readonly Simulation transport = new Simulation();
        public INuxieClient Client { get; }
        public NuxieEditorSimulator() { Client = new Client(transport); }
        public void EmitAppAction(string name) => transport.Action(name);
        public void Dispose() => ((Client)Client).Detach();
        private sealed class Simulation : ITransport
        {
            private string session;
            private string customer;
            private string anonymous = Guid.NewGuid().ToString("N");
            private ulong generation;
            private ulong revision;
            private readonly Dictionary<string, int> balances = new Dictionary<string, int>();
            private readonly Dictionary<string, JObject> spends = new Dictionary<string, JObject>();
            private readonly Dictionary<string, JObject> webSessions = new Dictionary<string, JObject>();
            private readonly Dictionary<string, string> prestagedByRequest = new Dictionary<string, string>();
            private string pendingWebSessionId;
            public string Platform => "ios";
            public event Action<string> Event;
            public void CheckThread() { }
            public void Dispose() { Event = null; }
            private string Key(string feature) => (customer ?? anonymous) + ":" + feature;
            private int Balance(string feature) => balances.TryGetValue(Key(feature), out var n) ? n : 100;
            private JObject Access(string featureId, int balance, int required = 1) => new JObject
            {
                ["featureId"] = featureId,
                ["allowed"] = balance >= Math.Max(1, required),
                ["isMetered"] = true,
                ["unlimited"] = false,
                ["balance"] = balance,
                ["endsAtMs"] = JValue.CreateNull(),
                ["staleAtMs"] = JValue.CreateNull(),
            };
            private JObject AllFeatures() => new JObject { ["energy"] = Access("energy", Balance("energy")) };
            private JObject Snapshot() => new JObject { ["identityGeneration"] = generation.ToString(), ["revision"] = (++revision).ToString(), ["state"] = "ready", ["all"] = AllFeatures() };
            private void Emit(string name, JObject payload) => Event?.Invoke(Wire.Encode(new JObject { ["session"] = session, ["name"] = name, ["payload"] = payload }));
            public void Action(string name) => Emit("appAction", new JObject { ["name"] = name, ["payload"] = new JObject { ["simulated"] = true }, ["experience"] = new JObject { ["experienceId"] = "editor-simulation", ["experienceVersion"] = JValue.CreateNull() } });
            private static bool IsValidToken(string raw)
            {
                if (string.IsNullOrEmpty(raw) || raw.Length < 16 || raw.Length > 256) return false;
                for (int i = 0; i < raw.Length; i++)
                {
                    char c = raw[i];
                    bool ok = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '-' || c == '_';
                    if (!ok) return false;
                }
                return true;
            }
            private static string ExtractWebClaimToken(string rawUrl, string claimQueryParameter)
            {
                if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri)) return null;
                var scheme = uri.Scheme.ToLowerInvariant();
                if (scheme == "javascript" || scheme == "data" || scheme == "vbscript" || scheme == "file" || scheme == "content" || scheme == "blob" || scheme == "about" || scheme == "intent" || scheme == "android-app" || scheme == "package") return null;
                if ((scheme == "https" || scheme == "http") && !string.IsNullOrEmpty(uri.Host))
                {
                    var segments = uri.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                    if (segments.Length == 2 && segments[0] == "r")
                    {
                        var decoded = Uri.UnescapeDataString(segments[1]);
                        if (IsValidToken(decoded)) return decoded;
                    }
                    else if (segments.Length == 4 && segments[0] == "funnels" && segments[2] == "r")
                    {
                        var decoded = Uri.UnescapeDataString(segments[3]);
                        if (IsValidToken(decoded)) return decoded;
                    }
                }
                var query = uri.Query;
                if (!string.IsNullOrEmpty(query) && query.Length > 1)
                {
                    var candidates = new List<string>();
                    if (!string.IsNullOrWhiteSpace(claimQueryParameter)) candidates.Add(claimQueryParameter.Trim());
                    if (!candidates.Contains("nuxie_claim")) candidates.Add("nuxie_claim");
                    if (!candidates.Contains("deep_link_sub1")) candidates.Add("deep_link_sub1");
                    var pairs = query.Substring(1).Split('&');
                    foreach (var name in candidates)
                    {
                        foreach (var pair in pairs)
                        {
                            if (string.IsNullOrEmpty(pair)) continue;
                            var eq = pair.IndexOf('=');
                            if (eq <= 0) continue;
                            var k = Uri.UnescapeDataString(pair.Substring(0, eq).Replace('+', ' '));
                            if (k != name) continue;
                            var v = Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                            if (IsValidToken(v)) return v;
                        }
                    }
                }
                return null;
            }
            private JObject SimulatedClaimRedemption(string kind = "web_claim", string sessionId = null, string authoredExperienceId = null, JToken persistedState = null, bool cancelled = false) => new JObject
            {
                ["status"] = "redeemed",
                ["outcome"] = "same_person",
                ["kind"] = kind,
                ["personId"] = customer ?? anonymous,
                ["verifiedEmail"] = JValue.CreateNull(),
                ["stripeCustomerId"] = JValue.CreateNull(),
                ["entitlements"] = new JObject(),
                ["features"] = new JObject(),
                ["customerProperties"] = new JObject(),
                ["webContext"] = JValue.CreateNull(),
                ["authoredExperienceId"] = (JToken)authoredExperienceId ?? JValue.CreateNull(),
                ["returnRoute"] = JValue.CreateNull(),
                ["returnParams"] = JValue.CreateNull(),
                ["returnMode"] = JValue.CreateNull(),
                ["persistedState"] = persistedState != null ? persistedState.DeepClone() : JValue.CreateNull(),
                ["sessionId"] = (JToken)sessionId ?? JValue.CreateNull(),
                ["cancelled"] = cancelled,
            };
            private static JToken CanonicalizeToken(JToken token)
            {
                if (token is JObject obj)
                {
                    var sorted = new JObject();
                    var props = new List<JProperty>(obj.Properties());
                    props.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                    foreach (var p in props) sorted.Add(p.Name, CanonicalizeToken(p.Value));
                    return sorted;
                }
                if (token is JArray arr)
                {
                    var copy = new JArray();
                    foreach (var item in arr) copy.Add(CanonicalizeToken(item));
                    return copy;
                }
                return token.DeepClone();
            }
            private static string CanonicalRequestKey(JObject request) => Wire.Encode((JObject)CanonicalizeToken(request));
            private static JObject WebSessionSummary(JObject record) => new JObject
            {
                ["sessionId"] = record["sessionId"].DeepClone(),
                ["sessionUrl"] = record["sessionUrl"].DeepClone(),
                ["expiresAtMs"] = record["expiresAtMs"].DeepClone(),
                ["precreatedStripeSessionId"] = record["precreatedStripeSessionId"].DeepClone(),
            };
            private JObject CreateSimulatedWebSession(JObject request, bool markOpened)
            {
                var requestKey = CanonicalRequestKey(request);
                var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (markOpened && prestagedByRequest.TryGetValue(requestKey, out var prestagedId))
                {
                    prestagedByRequest.Remove(requestKey);
                    if (webSessions.TryGetValue(prestagedId, out var candidate) &&
                        (string)candidate["status"] == "prepared" &&
                        (long)candidate["expiresAtMs"] > nowMs)
                    {
                        candidate["status"] = "opened";
                        pendingWebSessionId = prestagedId;
                        return WebSessionSummary(candidate);
                    }
                }
                var sessionId = "wss_sim_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                var sessionUrl = "https://simulator.nuxie.app/s/" + sessionId;
                var expiresAtMs = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeMilliseconds();
                var record = new JObject
                {
                    ["sessionId"] = sessionId,
                    ["sessionUrl"] = sessionUrl,
                    ["requestKey"] = requestKey,
                    ["status"] = markOpened ? "opened" : "prepared",
                    ["authoredExperienceId"] = request["authoredExperienceId"]?.DeepClone() ?? JValue.CreateNull(),
                    ["targetRoute"] = request["targetRoute"]?.DeepClone() ?? JValue.CreateNull(),
                    ["returnRoute"] = JValue.CreateNull(),
                    ["returnParams"] = JValue.CreateNull(),
                    ["returnMode"] = JValue.CreateNull(),
                    ["persistedState"] = request["persistedState"] != null ? request["persistedState"].DeepClone() : JValue.CreateNull(),
                    ["claimToken"] = JValue.CreateNull(),
                    ["completedAtMs"] = JValue.CreateNull(),
                    ["expiresAtMs"] = expiresAtMs,
                    ["precreatedStripeSessionId"] = JValue.CreateNull(),
                };
                webSessions[sessionId] = record;
                if (markOpened) pendingWebSessionId = sessionId;
                else prestagedByRequest[requestKey] = sessionId;
                return WebSessionSummary(record);
            }
            private void ClearWebSessions() { webSessions.Clear(); prestagedByRequest.Clear(); pendingWebSessionId = null; }
            public Task<string> Invoke(string method, JObject args)
            {
                JObject result = null;
                if (method == "configure") ClearWebSessions();
                switch (method)
                {
                    case "configure": var config = Wire.Object((string)args["configuration"]); session = (string)config["session"]; result = new JObject { ["contract"] = Wire.BridgeContractVersion, ["session"] = session, ["nativeVersion"] = "SIMULATED", ["snapshot"] = Snapshot() }; break;
                    case "shutdown": session = null; ClearWebSessions(); break;
                    case "identify": customer = (string)args["customerId"]; generation++; ClearWebSessions(); result = Snapshot(); Emit("features", result); break;
                    case "reset": customer = null; anonymous = Guid.NewGuid().ToString("N"); generation++; ClearWebSessions(); result = Snapshot(); Emit("features", result); break;
                    case "getIdentity": result = new JObject { ["distinctId"] = customer ?? anonymous, ["anonymousId"] = anonymous, ["isIdentified"] = customer != null }; break;
                    case "navigate": result = new JObject { ["handled"] = false }; break;
                    case "canHandleWebClaimUrl":
                        var canHandleOptions = args["options"] != null ? Wire.Object((string)args["options"]) : new JObject();
                        var canHandleToken = ExtractWebClaimToken((string)args["url"], (string)canHandleOptions["claimQueryParameter"]);
                        result = new JObject { ["canHandle"] = canHandleToken != null };
                        break;
                    case "handleDeepLink":
                        var deepLinkOptions = args["options"] != null ? Wire.Object((string)args["options"]) : new JObject();
                        var deepLinkToken = ExtractWebClaimToken((string)args["url"], (string)deepLinkOptions["claimQueryParameter"]);
                        if (deepLinkToken != null)
                        {
                            var redeemed = SimulatedClaimRedemption();
                            var evt = (JObject)redeemed.DeepClone();
                            evt["identityGeneration"] = generation.ToString();
                            Emit("webClaimRedeemed", evt);
                            result = new JObject { ["result"] = redeemed };
                        }
                        else
                        {
                            result = new JObject { ["result"] = JValue.CreateNull() };
                        }
                        break;
                    case "handleIntent":
                        result = new JObject { ["result"] = JValue.CreateNull() };
                        break;
                    case "redeemWebClaimUrl":
                        var redeemUrlOptions = args["options"] != null ? Wire.Object((string)args["options"]) : new JObject();
                        var redeemUrlToken = ExtractWebClaimToken((string)args["url"], (string)redeemUrlOptions["claimQueryParameter"]);
                        if (redeemUrlToken == null)
                            throw new WebFunnelException("invalid_url", "URL does not carry a valid web claim token.");
                        result = SimulatedClaimRedemption();
                        var urlClaimEvt = (JObject)result.DeepClone();
                        urlClaimEvt["identityGeneration"] = generation.ToString();
                        Emit("webClaimRedeemed", urlClaimEvt);
                        break;
                    case "redeemWebClaimToken":
                        var rawToken = ((string)args["token"] ?? "").Trim();
                        if (!IsValidToken(rawToken))
                        {
                            var failurePayload = new JObject
                            {
                                ["isWebFunnelError"] = true,
                                ["code"] = "invalid_token",
                                ["message"] = "Claim token must be 16 to 256 URL-safe characters.",
                                ["isRetryable"] = false,
                                ["identityGeneration"] = generation.ToString(),
                            };
                            Emit("webClaimFailed", failurePayload);
                            throw new WebFunnelException("invalid_token", "Claim token must be 16 to 256 URL-safe characters.");
                        }
                        result = SimulatedClaimRedemption();
                        var claimEvt = (JObject)result.DeepClone();
                        claimEvt["identityGeneration"] = generation.ToString();
                        Emit("webClaimRedeemed", claimEvt);
                        break;
                    case "prepareWebSession":
                        result = CreateSimulatedWebSession(Wire.Object((string)args["request"]), markOpened: false);
                        break;
                    case "openWebSessionRequest":
                        result = CreateSimulatedWebSession(Wire.Object((string)args["request"]), markOpened: true);
                        break;
                    case "openWebSession":
                        var targetSession = Wire.Object((string)args["webSession"]);
                        var targetId = (string)targetSession["sessionId"];
                        if (targetId == null || !webSessions.TryGetValue(targetId, out var storedSession) ||
                            (string)storedSession["sessionUrl"] != (string)targetSession["sessionUrl"] ||
                            (long)storedSession["expiresAtMs"] != (long)targetSession["expiresAtMs"] ||
                            (string)storedSession["precreatedStripeSessionId"] != (string)targetSession["precreatedStripeSessionId"])
                        {
                            throw new WebFunnelException("web_session_identity_mismatch", "Web session is no longer active or belongs to a different account; prepare a fresh session.");
                        }
                        var openNowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        if ((long)storedSession["expiresAtMs"] <= openNowMs)
                        {
                            if ((string)storedSession["status"] == "prepared" || (string)storedSession["status"] == "opened")
                                storedSession["status"] = "expired";
                            throw new WebFunnelException("web_session_expired", "Web session has expired; prepare a fresh session.", statusCode: 410);
                        }
                        if ((string)storedSession["status"] != "prepared")
                        {
                            throw new WebFunnelException("web_session_not_openable", "Web session has already been opened or completed; prepare a fresh session.", statusCode: 409);
                        }
                        storedSession["status"] = "opened";
                        var storedKey = (string)storedSession["requestKey"];
                        if (storedKey != null && prestagedByRequest.TryGetValue(storedKey, out var mappedId) && mappedId == targetId)
                            prestagedByRequest.Remove(storedKey);
                        pendingWebSessionId = targetId;
                        break;
                    case "getWebSessionStatus":
                        var statusId = (string)args["sessionId"];
                        if (statusId == null || !webSessions.TryGetValue(statusId, out var statusRecord))
                            throw new WebFunnelException("web_session_not_found", "Simulated web session not found.", statusCode: 404);
                        if (((string)statusRecord["status"] == "prepared" || (string)statusRecord["status"] == "opened") &&
                            (long)statusRecord["expiresAtMs"] <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                        {
                            statusRecord["status"] = "expired";
                            if (pendingWebSessionId == statusId) pendingWebSessionId = null;
                        }
                        result = new JObject
                        {
                            ["sessionId"] = statusRecord["sessionId"].DeepClone(),
                            ["status"] = statusRecord["status"].DeepClone(),
                            ["authoredExperienceId"] = statusRecord["authoredExperienceId"].DeepClone(),
                            ["targetRoute"] = statusRecord["targetRoute"].DeepClone(),
                            ["returnRoute"] = statusRecord["returnRoute"].DeepClone(),
                            ["returnParams"] = statusRecord["returnParams"].DeepClone(),
                            ["returnMode"] = statusRecord["returnMode"].DeepClone(),
                            ["persistedState"] = statusRecord["persistedState"].DeepClone(),
                            ["claimToken"] = statusRecord["claimToken"].DeepClone(),
                            ["completedAtMs"] = statusRecord["completedAtMs"].DeepClone(),
                            ["expiresAtMs"] = statusRecord["expiresAtMs"].DeepClone(),
                        };
                        break;
                    case "reconcilePendingWebSession":
                        if (pendingWebSessionId != null && webSessions.TryGetValue(pendingWebSessionId, out var pendingRecord))
                        {
                            var reconcileNowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                            var reconciledId = pendingWebSessionId;
                            pendingWebSessionId = null;
                            if ((long)pendingRecord["expiresAtMs"] <= reconcileNowMs)
                            {
                                pendingRecord["status"] = "expired";
                                break;
                            }
                            pendingRecord["status"] = "completed";
                            pendingRecord["completedAtMs"] = reconcileNowMs;
                            var reconciled = SimulatedClaimRedemption(
                                kind: "web_session_return",
                                sessionId: reconciledId,
                                authoredExperienceId: pendingRecord["authoredExperienceId"]?.Type == JTokenType.String ? (string)pendingRecord["authoredExperienceId"] : null,
                                persistedState: pendingRecord["persistedState"]);
                            var reconciledEvt = (JObject)reconciled.DeepClone();
                            reconciledEvt["identityGeneration"] = generation.ToString();
                            Emit("webClaimRedeemed", reconciledEvt);
                        }
                        break;
                    case "hasFeature":
                        var q = Wire.Object((string)args["options"]);
                        var queriedFeature = (string)args["featureId"];
                        result = Access(queriedFeature, Balance(queriedFeature), (int)q["requiredBalance"]);
                        break;
                    case "refreshFeatures":
                        var refreshed = Snapshot();
                        Emit("features", refreshed);
                        result = new JObject { ["all"] = (JObject)refreshed["all"].DeepClone() };
                        break;
                    case "spendFeature":
                        var command = Wire.Object((string)args["options"]);
                        var feature = (string)args["featureId"];
                        var operation = (string)command["operation"];
                        var amount = (int)command["amount"];
                        var key = Key(feature);
                        var spendKey = (customer ?? anonymous) + ":" + operation;
                        if (spends.TryGetValue(spendKey, out var previous))
                        {
                            if ((string)previous["featureId"] != feature || (int)previous["amount"] != amount)
                                throw new NuxieException("operationConflict", "Simulated operation ID conflict");
                            result = (JObject)previous.DeepClone();
                            break;
                        }
                        var before = Balance(feature);
                        var spent = before >= amount;
                        var after = spent ? before - amount : before;
                        balances[key] = after;
                        result = new JObject
                        {
                            ["featureId"] = feature,
                            ["operation"] = operation,
                            ["amount"] = amount,
                            ["spent"] = spent,
                            ["reason"] = spent ? (JToken)JValue.CreateNull() : "not_enough",
                            ["balance"] = after,
                            ["unlimited"] = false,
                        };
                        spends[spendKey] = (JObject)result.DeepClone();
                        Emit("features", Snapshot());
                        break;
                    case "restorePurchases": result = new JObject { ["type"] = "noPurchases" }; break;
                }
                return Task.FromResult(result == null ? null : Wire.Encode(result));
            }
        }
    }
}
