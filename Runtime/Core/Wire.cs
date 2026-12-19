using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Nuxie.Unity.Internal
{
    internal static class Wire
    {
        internal const int BridgeContractVersion = 2;
        internal static NuxieException Invalid(string message) => new NuxieException("invalidArgument", message);
        internal static string Text(string value, string name) => !string.IsNullOrWhiteSpace(value) ? value : throw Invalid(name + " must not be empty");
        internal static int PositiveInt(int value, string name) => value >= 1 ? value : throw Invalid(name + " must be a positive integer");
        internal static JObject Object(string value)
        {
            using (var sr = new System.IO.StringReader(value))
            using (var jr = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None })
                return JObject.Load(jr);
        }
        internal static JObject ObjectNoDateParsing(string value)
        {
            using (var stringReader = new System.IO.StringReader(value))
            using (var jsonReader = new JsonTextReader(stringReader) { DateParseHandling = DateParseHandling.None, MaxDepth = 160 })
            {
                return JObject.Load(jsonReader);
            }
        }
        internal static string Encode(JObject value) => value.ToString(Formatting.None);
        internal static string String(JObject value, string key) => value[key]?.Type == JTokenType.String ? (string)value[key] : throw Invalid("Missing string: " + key);
        internal static string NullableString(JObject value, string key) => value[key] == null || value[key].Type == JTokenType.Null ? null : String(value, key);
        internal static bool Bool(JObject value, string key) => value[key]?.Type == JTokenType.Boolean ? (bool)value[key] : throw Invalid("Missing boolean: " + key);
        internal static int Int(JObject value, string key)
        {
            var token = value[key];
            if (token == null || token.Type != JTokenType.Integer) throw Invalid("Missing integer: " + key);
            var raw = (long)token;
            if (raw < int.MinValue || raw > int.MaxValue) throw Invalid("Integer out of range: " + key);
            return (int)raw;
        }
        internal static int? NullableInt(JObject value, string key) => value[key] == null || value[key].Type == JTokenType.Null ? (int?)null : Int(value, key);
        internal static long? NullableLong(JObject value, string key)
        {
            var token = value[key];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type != JTokenType.Integer) throw Invalid("Missing integer: " + key);
            return (long)token;
        }
        internal static JObject Properties(IReadOnlyDictionary<string, object> value)
        {
            return value == null ? new JObject() : (JObject)ToJson(value, new HashSet<object>(), 0);
        }
        private static JToken ToJson(object value, HashSet<object> parents, int depth)
        {
            if (depth > 32) throw Invalid("Properties exceed maximum nesting depth");
            if (value == null) return JValue.CreateNull();
            if (value is string || value is bool) return new JValue(value);
            if (value is byte || value is sbyte || value is short || value is ushort || value is int || value is uint || value is long || value is ulong || value is float || value is double || value is decimal)
            {
                if (value is ulong unsigned && unsigned > (ulong)long.MaxValue) throw Invalid("Properties integer exceeds signed 64-bit range");
                double n = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(n) || double.IsInfinity(n)) throw Invalid("Properties must contain finite numbers");
                return new JValue(value);
            }
            if (!parents.Add(value)) throw Invalid("Properties contain a cycle");
            try
            {
                if (value is IReadOnlyDictionary<string, object> map)
                { var result = new JObject(); foreach (var pair in map) result.Add(pair.Key, ToJson(pair.Value, parents, depth + 1)); return result; }
                if (value is IDictionary<string, object> dict)
                { var result = new JObject(); foreach (var pair in dict) result.Add(pair.Key, ToJson(pair.Value, parents, depth + 1)); return result; }
                if (value is IDictionary nonGenericDict)
                {
                    var result = new JObject();
                    foreach (DictionaryEntry entry in nonGenericDict)
                    {
                        if (!(entry.Key is string key)) throw Invalid("Property dictionary keys must be strings");
                        result.Add(key, ToJson(entry.Value, parents, depth + 1));
                    }
                    return result;
                }
                if (value is IList list)
                { var result = new JArray(); foreach (var item in list) result.Add(ToJson(item, parents, depth + 1)); return result; }
                throw Invalid("Unsupported property type: " + value.GetType().Name);
            }
            finally { parents.Remove(value); }
        }
        internal static object Freeze(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token is JObject map)
            { var result = new Dictionary<string, object>(); foreach (var p in map.Properties()) result.Add(p.Name, Freeze(p.Value)); return new ReadOnlyDictionary<string, object>(result); }
            if (token is JArray array)
            { var result = new List<object>(); foreach (var item in array) result.Add(Freeze(item)); return result.AsReadOnly(); }
            return ((JValue)token).Value;
        }
        internal static IReadOnlyDictionary<string, object> Map(JToken token) => (IReadOnlyDictionary<string, object>)Freeze(token);
        internal static T EnumValue<T>(JObject value, string key) where T : struct
        { if (Enum.TryParse<T>(String(value, key), true, out var result) && Enum.IsDefined(typeof(T), result)) return result; throw Invalid("Unknown " + key); }
        internal static FeatureAccess Access(JObject v) => new FeatureAccess(
            String(v, "featureId"),
            Bool(v, "allowed"),
            Bool(v, "isMetered"),
            Bool(v, "unlimited"),
            NullableInt(v, "balance"),
            NullableLong(v, "endsAtMs"),
            NullableLong(v, "staleAtMs"));
        internal static IReadOnlyDictionary<string, FeatureAccess> FeatureMap(JObject v)
        {
            var all = new Dictionary<string, FeatureAccess>();
            foreach (var p in v.Properties()) all.Add(p.Name, Access((JObject)p.Value));
            return new ReadOnlyDictionary<string, FeatureAccess>(all);
        }
        internal static FeatureSnapshot Snapshot(JObject v)
        {
            var all = new Dictionary<string, FeatureAccess>();
            foreach (var p in ((JObject)v["all"]).Properties()) all.Add(p.Name, Access((JObject)p.Value));
            return new FeatureSnapshot(EnumValue<FeatureStateKind>(v, "state"), ulong.Parse(String(v, "identityGeneration"), CultureInfo.InvariantCulture), ulong.Parse(String(v, "revision"), CultureInfo.InvariantCulture), all);
        }
        internal static SpendResult Spend(JObject v) => new SpendResult(
            String(v, "featureId"),
            String(v, "operation"),
            Int(v, "amount"),
            Bool(v, "spent"),
            NullableString(v, "reason"),
            Int(v, "balance"),
            Bool(v, "unlimited"));
        internal static long Long(JObject value, string key)
        {
            var token = value[key];
            if (token == null || token.Type != JTokenType.Integer) throw Invalid("Missing integer: " + key);
            return (long)token;
        }
        internal static WebReturnMode? NullableWebReturnMode(JObject value, string key)
        {
            var raw = NullableString(value, key);
            if (raw == null) return null;
            switch (raw)
            {
                case "push": return WebReturnMode.Push;
                case "replace": return WebReturnMode.Replace;
                case "go": return WebReturnMode.Go;
                default: throw Invalid("Unknown " + key);
            }
        }
        internal static WebSessionLifecycleStatus WebSessionStatusValue(JObject value, string key)
        {
            var raw = String(value, key);
            switch (raw)
            {
                case "prepared": return WebSessionLifecycleStatus.Prepared;
                case "opened": return WebSessionLifecycleStatus.Opened;
                case "completed": return WebSessionLifecycleStatus.Completed;
                case "cancelled": return WebSessionLifecycleStatus.Cancelled;
                case "expired": return WebSessionLifecycleStatus.Expired;
                default: throw Invalid("Unknown " + key);
            }
        }
        private static Dictionary<string, object> ScalarDict(JToken token)
        {
            var result = new Dictionary<string, object>();
            if (token is JObject obj)
            {
                foreach (var p in obj.Properties())
                {
                    if (p.Value is JValue v && (v.Type == JTokenType.String || v.Type == JTokenType.Boolean || v.Type == JTokenType.Integer || v.Type == JTokenType.Float))
                        result.Add(p.Name, v.Value);
                    else throw Invalid("Expected scalar value for " + p.Name);
                }
            }
            return result;
        }
        private static Dictionary<string, string> StringDict(JToken token)
        {
            var result = new Dictionary<string, string>();
            if (token is JObject obj)
            {
                foreach (var p in obj.Properties())
                {
                    if (p.Value.Type != JTokenType.String) throw Invalid("Expected string value for " + p.Name);
                    result.Add(p.Name, (string)p.Value);
                }
            }
            return result;
        }
        private static Dictionary<string, string> NullableStringDict(JObject value, string key)
        {
            var token = value[key];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (!(token is JObject)) throw Invalid("Expected object for " + key);
            return StringDict(token);
        }
        private static IReadOnlyDictionary<string, object> NullableObjectMap(JObject value, string key)
        {
            var token = value[key];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (!(token is JObject)) throw Invalid("Expected object for " + key);
            return Map(token);
        }
        private static IReadOnlyDictionary<string, object> ObjectMapOrEmpty(JObject value, string key)
        {
            var token = value[key];
            if (token == null || token.Type == JTokenType.Null) return new ReadOnlyDictionary<string, object>(new Dictionary<string, object>());
            if (!(token is JObject)) throw Invalid("Expected object for " + key);
            return Map(token);
        }
        private static Dictionary<string, bool> BoolDict(JToken token)
        {
            var result = new Dictionary<string, bool>();
            if (token is JObject obj)
            {
                foreach (var p in obj.Properties())
                {
                    if (p.Value.Type != JTokenType.Boolean) throw Invalid("Expected boolean value for " + p.Name);
                    result.Add(p.Name, (bool)p.Value);
                }
            }
            return result;
        }
        internal static WebClaimRedemptionResult WebClaimRedemption(JObject v)
        {
            var features = new Dictionary<string, WebClaimFeatureAccess>();
            if (v["features"] is JObject featObj)
            {
                foreach (var p in featObj.Properties())
                {
                    var f = (JObject)p.Value;
                    features.Add(p.Name, new WebClaimFeatureAccess(Bool(f, "active"), Bool(f, "unlimited"), NullableInt(f, "balance"), NullableLong(f, "endsAtMs")));
                }
            }
            WebClaimContext context = null;
            if (v["webContext"] is JObject ctx)
            {
                context = new WebClaimContext(
                    NullableString(ctx, "experienceId"),
                    NullableString(ctx, "productId"),
                    NullableString(ctx, "returnScreen"),
                    ScalarDict(ctx["quizAnswers"]),
                    StringDict(ctx["attribution"]),
                    ScalarDict(ctx["values"]));
            }
            bool cancelled = v["cancelled"] != null && v["cancelled"].Type != JTokenType.Null && Bool(v, "cancelled");
            return new WebClaimRedemptionResult(
                String(v, "status"),
                String(v, "outcome"),
                String(v, "kind"),
                NullableString(v, "personId"),
                NullableString(v, "verifiedEmail"),
                NullableString(v, "stripeCustomerId"),
                BoolDict(v["entitlements"]),
                features,
                ObjectMapOrEmpty(v, "customerProperties"),
                context,
                NullableString(v, "authoredExperienceId"),
                NullableString(v, "returnRoute"),
                NullableStringDict(v, "returnParams"),
                NullableWebReturnMode(v, "returnMode"),
                NullableObjectMap(v, "persistedState"),
                NullableString(v, "sessionId"),
                cancelled);
        }
        internal static WebSession WebSessionModel(JObject v) => new WebSession(
            String(v, "sessionId"),
            String(v, "sessionUrl"),
            Long(v, "expiresAtMs"),
            NullableString(v, "precreatedStripeSessionId"));
        internal static WebSessionStatus WebSessionStatusModel(JObject v) => new WebSessionStatus(
            String(v, "sessionId"),
            WebSessionStatusValue(v, "status"),
            Long(v, "expiresAtMs"),
            NullableString(v, "authoredExperienceId"),
            NullableString(v, "targetRoute"),
            NullableString(v, "returnRoute"),
            NullableStringDict(v, "returnParams"),
            NullableWebReturnMode(v, "returnMode"),
            NullableObjectMap(v, "persistedState"),
            NullableString(v, "claimToken"),
            NullableLong(v, "completedAtMs"));
        internal static JObject WebSessionRequestPayload(WebSessionRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var authoredExperienceId = request.AuthoredExperienceId != null ? Text(request.AuthoredExperienceId, "AuthoredExperienceId") : null;
            var experienceId = request.ExperienceId != null ? Text(request.ExperienceId, "ExperienceId") : null;
            var targetRoute = request.TargetRoute != null ? Text(request.TargetRoute, "TargetRoute") : null;
            var productId = request.ProductId != null ? Text(request.ProductId, "ProductId") : null;
            if (targetRoute == null && productId == null)
                throw Invalid("Either TargetRoute or ProductId must be provided");
            if (targetRoute != null && authoredExperienceId == null && experienceId == null)
                throw Invalid("AuthoredExperienceId or ExperienceId must be provided when TargetRoute is specified");
            var obj = new JObject();
            if (authoredExperienceId != null) obj["authoredExperienceId"] = authoredExperienceId;
            if (experienceId != null) obj["experienceId"] = experienceId;
            if (request.ExperienceVersionId != null) obj["experienceVersionId"] = Text(request.ExperienceVersionId, "ExperienceVersionId");
            if (targetRoute != null) obj["targetRoute"] = targetRoute;
            if (request.TargetParams != null)
            {
                var paramsObj = new JObject();
                foreach (var pair in request.TargetParams)
                {
                    if (string.IsNullOrEmpty(pair.Key)) throw Invalid("TargetParams keys must not be empty");
                    if (pair.Value == null) throw Invalid("TargetParams values must not be null");
                    paramsObj.Add(pair.Key, pair.Value);
                }
                obj["targetParams"] = paramsObj;
            }
            if (request.TargetQuery != null) obj["targetQuery"] = request.TargetQuery;
            if (request.PersistedState != null) obj["persistedState"] = Properties(request.PersistedState);
            if (productId != null) obj["productId"] = productId;
            if (request.Locale != null) obj["locale"] = Text(request.Locale, "Locale");
            if (request.CustomerEmail != null) obj["customerEmail"] = Text(request.CustomerEmail, "CustomerEmail");
            return obj;
        }
        internal static JObject WebSessionPayload(WebSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (session.ExpiresAtMs < 0) throw Invalid("ExpiresAtMs must be non-negative");
            var obj = new JObject
            {
                ["sessionId"] = Text(session.SessionId, "SessionId"),
                ["sessionUrl"] = Text(session.SessionUrl, "SessionUrl"),
                ["expiresAtMs"] = session.ExpiresAtMs,
            };
            if (session.PrecreatedStripeSessionId != null)
                obj["precreatedStripeSessionId"] = Text(session.PrecreatedStripeSessionId, "PrecreatedStripeSessionId");
            return obj;
        }
        internal static WebFunnelException ParseWebFunnelError(JObject error)
        {
            var code = (string)error["code"] ?? "web_claim_failed";
            var message = (string)error["message"] ?? "Web claim failed";
            return new WebFunnelException(
                code,
                message,
                error["statusCode"]?.Type == JTokenType.Integer ? (int?)error["statusCode"] : null,
                error["manageUrl"]?.Type == JTokenType.String ? (string)error["manageUrl"] : null,
                error["retryAfterMs"]?.Type == JTokenType.Integer ? (long?)error["retryAfterMs"] : null,
                (bool?)error["isRetryable"] == true);
        }
        internal static NuxieException ParseError(JObject error)
        {
            if ((bool?)error["isWebFunnelError"] == true) return ParseWebFunnelError(error);
            var code = (string)error["code"] ?? "nativeError";
            var message = (string)error["message"] ?? "Native request failed";
            return new NuxieException(code, message);
        }
    }
}
