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
                double n = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(n) || double.IsInfinity(n)) throw Invalid("Properties must contain finite numbers");
                return new JValue(value);
            }
            if (!parents.Add(value)) throw Invalid("Properties contain a cycle");
            try
            {
                if (value is IReadOnlyDictionary<string, object> map)
                { var result = new JObject(); foreach (var pair in map) result.Add(pair.Key, ToJson(pair.Value, parents, depth + 1)); return result; }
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
        internal static JObject Scalars(IReadOnlyDictionary<string, object> value)
        {
            var result = new JObject();
            if (value == null) return result;
            foreach (var pair in value)
            {
                if (pair.Value is string s) result.Add(pair.Key, s);
                else if (pair.Value is bool b) result.Add(pair.Key, b);
                else if (pair.Value is byte || pair.Value is sbyte || pair.Value is short || pair.Value is ushort || pair.Value is int || pair.Value is uint || pair.Value is long || pair.Value is ulong || pair.Value is float || pair.Value is double || pair.Value is decimal)
                {
                    if (pair.Value is ulong unsigned && unsigned > (ulong)long.MaxValue) throw Invalid("ScreenState integer exceeds signed 64-bit range");
                    double n = Convert.ToDouble(pair.Value, CultureInfo.InvariantCulture);
                    if (double.IsNaN(n) || double.IsInfinity(n)) throw Invalid("ScreenState must contain finite numbers");
                    result.Add(pair.Key, new JValue(pair.Value));
                }
                else throw Invalid("ScreenState values must be string, bool, or finite number");
            }
            return result;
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
            return new WebClaimRedemptionResult(
                String(v, "status"),
                String(v, "outcome"),
                String(v, "kind"),
                NullableString(v, "personId"),
                NullableString(v, "verifiedEmail"),
                NullableString(v, "stripeCustomerId"),
                BoolDict(v["entitlements"]),
                features,
                context,
                NullableString(v, "breakoutId"));
        }
        internal static WebBreakoutSession BreakoutSession(JObject v) => new WebBreakoutSession(
            String(v, "breakoutId"),
            String(v, "entryUrl"),
            Long(v, "expiresAtMs"));
        internal static JObject BreakoutRequestPayload(WebBreakoutRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var obj = new JObject
            {
                ["experienceId"] = Text(request.ExperienceId, "ExperienceId"),
                ["productId"] = Text(request.ProductId, "ProductId"),
            };
            if (request.VariantId != null) obj["variantId"] = Text(request.VariantId, "VariantId");
            if (request.Locale != null) obj["locale"] = Text(request.Locale, "Locale");
            if (request.CustomerEmail != null) obj["customerEmail"] = Text(request.CustomerEmail, "CustomerEmail");
            if (request.ScreenState != null) obj["screenState"] = Scalars(request.ScreenState);
            return obj;
        }
        internal static JObject BreakoutSessionPayload(WebBreakoutSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (session.ExpiresAtMs < 0) throw Invalid("ExpiresAtMs must be non-negative");
            return new JObject
            {
                ["breakoutId"] = Text(session.BreakoutId, "BreakoutId"),
                ["entryUrl"] = Text(session.EntryUrl, "EntryUrl"),
                ["expiresAtMs"] = session.ExpiresAtMs,
            };
        }
        internal static NuxieException ParseError(JObject error)
        {
            var code = (string)error["code"] ?? "nativeError";
            var message = (string)error["message"] ?? "Native request failed";
            if ((bool?)error["isWebFunnelError"] == true)
            {
                return new WebFunnelException(
                    code,
                    message,
                    error["statusCode"]?.Type == JTokenType.Integer ? (int?)error["statusCode"] : null,
                    error["manageUrl"]?.Type == JTokenType.String ? (string)error["manageUrl"] : null,
                    error["retryAfterMs"]?.Type == JTokenType.Integer ? (long?)error["retryAfterMs"] : null,
                    (bool?)error["isRetryable"] == true);
            }
            return new NuxieException(code, message);
        }
    }
}
