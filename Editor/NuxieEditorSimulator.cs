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
            public Task<string> Invoke(string method, JObject args)
            {
                JObject result = null;
                switch (method)
                {
                    case "configure": var config = Wire.Object((string)args["configuration"]); session = (string)config["session"]; result = new JObject { ["contract"] = Wire.BridgeContractVersion, ["session"] = session, ["nativeVersion"] = "SIMULATED", ["snapshot"] = Snapshot() }; break;
                    case "shutdown": session = null; break;
                    case "identify": customer = (string)args["customerId"]; generation++; result = Snapshot(); Emit("features", result); break;
                    case "reset": customer = null; anonymous = Guid.NewGuid().ToString("N"); generation++; result = Snapshot(); Emit("features", result); break;
                    case "getIdentity": result = new JObject { ["distinctId"] = customer ?? anonymous, ["anonymousId"] = anonymous, ["isIdentified"] = customer != null }; break;
                    case "navigate": result = new JObject { ["handled"] = false }; break;
                    case "canHandleWebClaimUrl":
                        var rawUrl = (string)args["url"] ?? "";
                        result = new JObject { ["canHandle"] = rawUrl.Contains("/r/") || rawUrl.Contains("claim=") };
                        break;
                    case "handleDeepLink":
                    case "handleIntent":
                        result = new JObject { ["result"] = JValue.CreateNull() };
                        break;
                    case "redeemWebClaim":
                        result = new JObject
                        {
                            ["status"] = "redeemed",
                            ["outcome"] = "same_person",
                            ["kind"] = "web_claim",
                            ["personId"] = customer ?? anonymous,
                            ["verifiedEmail"] = JValue.CreateNull(),
                            ["stripeCustomerId"] = JValue.CreateNull(),
                            ["entitlements"] = new JObject(),
                            ["features"] = new JObject(),
                            ["webContext"] = JValue.CreateNull(),
                            ["breakoutId"] = JValue.CreateNull(),
                        };
                        Emit("webClaimRedeemed", (JObject)result.DeepClone());
                        break;
                    case "prepareWebBreakout":
                    case "startWebBreakout":
                        var breakoutId = "brk_sim_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        result = new JObject
                        {
                            ["breakoutId"] = breakoutId,
                            ["entryUrl"] = "https://simulator.nuxie.app/b/" + breakoutId,
                            ["expiresAtMs"] = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeMilliseconds(),
                        };
                        break;
                    case "openWebBreakout": break;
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
