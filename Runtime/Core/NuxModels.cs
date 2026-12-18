using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Nuxie.Unity
{
    public sealed class NuxPublicKey : IEquatable<NuxPublicKey>
    {
        public string Id { get; }
        public string Key { get; }

        public NuxPublicKey(string key, string id = null)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new NuxieException("invalidPublicKey", "Pinned public key text must not be empty.");
            Key = key;
            Id = string.IsNullOrWhiteSpace(id) ? null : id;
        }

        internal JObject ToWireJson()
        {
            var obj = new JObject { ["key"] = Key };
            if (Id != null) obj["id"] = Id;
            return obj;
        }

        public bool Equals(NuxPublicKey other) => other != null && Id == other.Id && Key == other.Key;
        public override bool Equals(object obj) => Equals(obj as NuxPublicKey);
        public override int GetHashCode() => HashCode.Combine(Id, Key);
    }

    public enum NuxCachePolicy
    {
        CacheFirstThenRefresh,
        NetworkFirstWithFallback,
        CacheOnly,
    }

    public enum NuxTrustPolicyKind
    {
        AppBundle,
        Signed,
        Development,
        UnsignedRemoteUnsafe,
    }

    public sealed class NuxTrustPolicy
    {
        public NuxTrustPolicyKind Kind { get; }
        public IReadOnlyList<NuxPublicKey> PublicKeys { get; }
        public string BundleId { get; }
        public long? MinimumVersion { get; }
        public bool EnforceExpiration { get; }
        public long ClockSkewToleranceMs { get; }
        public bool EnforceMonotonicVersion { get; }
        public string WatermarkStoragePath { get; }
        public string AntiRollbackTrustDomain { get; }
        public bool AllowLoopbackHttp { get; }

        private NuxTrustPolicy(
            NuxTrustPolicyKind kind,
            IReadOnlyList<NuxPublicKey> publicKeys = null,
            string bundleId = null,
            long? minimumVersion = null,
            bool enforceExpiration = true,
            long clockSkewToleranceMs = 300_000,
            bool enforceMonotonicVersion = false,
            string watermarkStoragePath = null,
            string antiRollbackTrustDomain = null,
            bool allowLoopbackHttp = true)
        {
            Kind = kind;
            PublicKeys = publicKeys;
            BundleId = bundleId;
            MinimumVersion = minimumVersion;
            EnforceExpiration = enforceExpiration;
            ClockSkewToleranceMs = clockSkewToleranceMs;
            EnforceMonotonicVersion = enforceMonotonicVersion;
            WatermarkStoragePath = watermarkStoragePath;
            AntiRollbackTrustDomain = antiRollbackTrustDomain;
            AllowLoopbackHttp = allowLoopbackHttp;
        }

        public static NuxTrustPolicy AppBundle() => new NuxTrustPolicy(NuxTrustPolicyKind.AppBundle);

        public static NuxTrustPolicy Signed(
            IReadOnlyList<NuxPublicKey> publicKeys,
            string bundleId,
            long? minimumVersion = null,
            bool enforceExpiration = true,
            long clockSkewToleranceMs = 300_000,
            bool enforceMonotonicVersion = false,
            string watermarkStoragePath = null,
            string antiRollbackTrustDomain = null)
        {
            if (publicKeys == null || publicKeys.Count < 1 || publicKeys.Count > 16)
                throw new NuxieException("invalidTrustPolicy", "Signed trust policy requires between 1 and 16 pinned public keys.");
            var copied = new List<NuxPublicKey>(publicKeys.Count);
            foreach (var key in publicKeys)
            {
                if (key == null) throw new NuxieException("invalidPublicKey", "Pinned public key must not be null.");
                copied.Add(key);
            }
            if (string.IsNullOrWhiteSpace(bundleId))
                throw new NuxieException("invalidTrustPolicy", "Signed trust policy requires a non-empty bundleId.");
            if (minimumVersion.HasValue && minimumVersion.Value < 1)
                throw new NuxieException("invalidTrustPolicy", "minimumVersion must be >= 1.");
            if (clockSkewToleranceMs < 0)
                throw new NuxieException("invalidTrustPolicy", "clockSkewToleranceMs must be >= 0.");
            return new NuxTrustPolicy(
                NuxTrustPolicyKind.Signed,
                publicKeys: copied.AsReadOnly(),
                bundleId: bundleId,
                minimumVersion: minimumVersion,
                enforceExpiration: enforceExpiration,
                clockSkewToleranceMs: clockSkewToleranceMs,
                enforceMonotonicVersion: enforceMonotonicVersion,
                watermarkStoragePath: watermarkStoragePath,
                antiRollbackTrustDomain: antiRollbackTrustDomain);
        }

        public static NuxTrustPolicy Development(bool allowLoopbackHttp = true) =>
            new NuxTrustPolicy(NuxTrustPolicyKind.Development, allowLoopbackHttp: allowLoopbackHttp);

        public static NuxTrustPolicy UnsignedRemoteUnsafe() =>
            new NuxTrustPolicy(NuxTrustPolicyKind.UnsignedRemoteUnsafe);

        internal JObject ToWireJson()
        {
            switch (Kind)
            {
                case NuxTrustPolicyKind.AppBundle:
                    return new JObject { ["kind"] = "app_bundle" };
                case NuxTrustPolicyKind.Development:
                    return new JObject { ["kind"] = "development", ["allowLoopbackHttp"] = AllowLoopbackHttp };
                case NuxTrustPolicyKind.UnsignedRemoteUnsafe:
                    return new JObject { ["kind"] = "unsigned_remote_unsafe" };
                case NuxTrustPolicyKind.Signed:
                    var keys = new JArray();
                    foreach (var k in PublicKeys) keys.Add(k.ToWireJson());
                    var obj = new JObject
                    {
                        ["kind"] = "signed",
                        ["publicKeys"] = keys,
                        ["bundleId"] = BundleId,
                        ["enforceExpiration"] = EnforceExpiration,
                        ["clockSkewToleranceMs"] = ClockSkewToleranceMs,
                        ["enforceMonotonicVersion"] = EnforceMonotonicVersion,
                    };
                    if (MinimumVersion.HasValue) obj["minimumVersion"] = MinimumVersion.Value;
                    if (!string.IsNullOrEmpty(WatermarkStoragePath)) obj["watermarkStoragePath"] = WatermarkStoragePath;
                    if (!string.IsNullOrEmpty(AntiRollbackTrustDomain)) obj["antiRollbackTrustDomain"] = AntiRollbackTrustDomain;
                    return obj;
                default:
                    throw new NuxieException("invalidTrustPolicy", "Unknown trust policy kind.");
            }
        }
    }

    public enum NuxSourceKind
    {
        AppBundle,
        Directory,
        Archive,
        Remote,
    }

    public sealed class NuxSource
    {
        public NuxSourceKind Kind { get; }
        public string Location { get; }
        public NuxTrustPolicy Trust { get; }
        public NuxCachePolicy CachePolicy { get; }

        private NuxSource(NuxSourceKind kind, string location, NuxTrustPolicy trust, NuxCachePolicy cachePolicy = NuxCachePolicy.CacheFirstThenRefresh)
        {
            Kind = kind;
            Location = location;
            Trust = trust;
            CachePolicy = cachePolicy;
        }

        public static NuxSource AppBundle(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new NuxieException("invalidArgument", "Bundle name must not be empty.");
            return new NuxSource(NuxSourceKind.AppBundle, name, NuxTrustPolicy.AppBundle());
        }

        public static NuxSource Directory(string path, NuxTrustPolicy trust = null)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new NuxieException("invalidArgument", "Directory path must not be empty.");
            return new NuxSource(NuxSourceKind.Directory, path, trust ?? NuxTrustPolicy.Development());
        }

        public static NuxSource Archive(string path, NuxTrustPolicy trust)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new NuxieException("invalidArgument", "Archive path must not be empty.");
            if (trust == null) throw new ArgumentNullException(nameof(trust));
            return new NuxSource(NuxSourceKind.Archive, path, trust);
        }

        public static NuxSource Remote(string url, NuxTrustPolicy trust, NuxCachePolicy cachePolicy = NuxCachePolicy.CacheFirstThenRefresh)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
                throw new NuxieException("invalidURL", "Remote NuxSource URL must use http or https.");
            if (trust == null) throw new ArgumentNullException(nameof(trust));
            if (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && trust.Kind == NuxTrustPolicyKind.Development && !trust.AllowLoopbackHttp)
                throw new NuxieException("invalidURL", "Loopback HTTP is disabled by NuxTrustPolicy.Development(allowLoopbackHttp: false).");
            return new NuxSource(NuxSourceKind.Remote, url, trust, cachePolicy);
        }

        internal JObject ToWireJson()
        {
            switch (Kind)
            {
                case NuxSourceKind.AppBundle:
                    return new JObject { ["kind"] = "app_bundle", ["name"] = Location, ["trust"] = Trust.ToWireJson() };
                case NuxSourceKind.Directory:
                    return new JObject { ["kind"] = "directory", ["path"] = Location, ["trust"] = Trust.ToWireJson() };
                case NuxSourceKind.Archive:
                    return new JObject { ["kind"] = "archive", ["path"] = Location, ["trust"] = Trust.ToWireJson() };
                case NuxSourceKind.Remote:
                    var cacheWire = CachePolicy == NuxCachePolicy.NetworkFirstWithFallback
                        ? "network_first_with_fallback"
                        : CachePolicy == NuxCachePolicy.CacheOnly ? "cache_only" : "cache_first_then_refresh";
                    return new JObject
                    {
                        ["kind"] = "remote",
                        ["url"] = Location,
                        ["trust"] = Trust.ToWireJson(),
                        ["cachePolicy"] = cacheWire,
                    };
                default:
                    throw new NuxieException("invalidArgument", "Unsupported NuxSource kind.");
            }
        }
    }

    public enum NuxValueKind
    {
        Null,
        Bool,
        Number,
        String,
        DurationMilliseconds,
        MomentMilliseconds,
        List,
        Record,
    }

    public sealed class NuxValue : IEquatable<NuxValue>
    {
        private const int MaxDepth = 64;

        public NuxValueKind Kind { get; }
        public bool BoolValue { get; }
        public double NumberValue { get; }
        public string StringValue { get; }
        public long MillisecondsValue { get; }
        public IReadOnlyList<NuxValue> ListValue { get; }
        public IReadOnlyDictionary<string, NuxValue> RecordValue { get; }

        private NuxValue(
            NuxValueKind kind,
            bool boolValue = false,
            double numberValue = 0,
            string stringValue = null,
            long millisecondsValue = 0,
            IReadOnlyList<NuxValue> listValue = null,
            IReadOnlyDictionary<string, NuxValue> recordValue = null)
        {
            Kind = kind;
            BoolValue = boolValue;
            NumberValue = numberValue;
            StringValue = stringValue;
            MillisecondsValue = millisecondsValue;
            ListValue = listValue;
            RecordValue = recordValue;
        }

        public static NuxValue Null() => new NuxValue(NuxValueKind.Null);
        public static NuxValue Bool(bool value) => new NuxValue(NuxValueKind.Bool, boolValue: value);
        public static NuxValue Number(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new NuxieException("invalidValue", "NuxValue.Number must be finite.");
            return new NuxValue(NuxValueKind.Number, numberValue: value);
        }
        public static NuxValue String(string value) =>
            value == null ? Null() : new NuxValue(NuxValueKind.String, stringValue: value);
        public static NuxValue DurationMilliseconds(long milliseconds) =>
            new NuxValue(NuxValueKind.DurationMilliseconds, millisecondsValue: milliseconds);
        public static NuxValue Duration(TimeSpan duration) =>
            DurationMilliseconds((long)Math.Round(duration.TotalMilliseconds));
        public static NuxValue MomentMilliseconds(long milliseconds) =>
            new NuxValue(NuxValueKind.MomentMilliseconds, millisecondsValue: milliseconds);
        public static NuxValue Moment(DateTimeOffset instant) =>
            MomentMilliseconds(instant.ToUnixTimeMilliseconds());
        public static NuxValue List(IEnumerable<NuxValue> items)
        {
            var copied = new List<NuxValue>();
            if (items != null)
            {
                foreach (var item in items) copied.Add(item ?? Null());
            }
            return new NuxValue(NuxValueKind.List, listValue: copied.AsReadOnly());
        }
        public static NuxValue Record(IReadOnlyDictionary<string, NuxValue> fields)
        {
            var copied = new Dictionary<string, NuxValue>();
            if (fields != null)
            {
                foreach (var pair in fields) copied[pair.Key] = pair.Value ?? Null();
            }
            return new NuxValue(NuxValueKind.Record, recordValue: new ReadOnlyDictionary<string, NuxValue>(copied));
        }

        public static NuxValue FromObject(object raw) => FromObjectBounded(raw, 0);

        private static NuxValue FromObjectBounded(object raw, int depth)
        {
            if (depth > MaxDepth) throw new NuxieException("invalidValue", "NuxValue exceeds maximum nesting depth.");
            if (raw == null) return Null();
            if (raw is NuxValue existing) return existing;
            if (raw is bool b) return Bool(b);
            if (raw is string s) return String(s);
            if (raw is TimeSpan ts) return Duration(ts);
            if (raw is DateTimeOffset dto) return Moment(dto);
            if (raw is DateTime dt) return Moment(new DateTimeOffset(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt));
            if (raw is byte || raw is sbyte || raw is short || raw is ushort || raw is int || raw is uint || raw is long || raw is ulong || raw is float || raw is double || raw is decimal)
            {
                return Number(Convert.ToDouble(raw, CultureInfo.InvariantCulture));
            }
            if (raw is IReadOnlyDictionary<string, object> roDict)
            {
                var mapped = new Dictionary<string, NuxValue>();
                foreach (var pair in roDict) mapped[pair.Key] = FromObjectBounded(pair.Value, depth + 1);
                return Record(mapped);
            }
            if (raw is IDictionary dict)
            {
                var mapped = new Dictionary<string, NuxValue>();
                foreach (DictionaryEntry entry in dict)
                {
                    if (!(entry.Key is string key)) throw new NuxieException("invalidValue", "NuxValue record keys must be strings.");
                    mapped[key] = FromObjectBounded(entry.Value, depth + 1);
                }
                return Record(mapped);
            }
            if (raw is IEnumerable enumerable)
            {
                var items = new List<NuxValue>();
                foreach (var item in enumerable) items.Add(FromObjectBounded(item, depth + 1));
                return List(items);
            }
            throw new NuxieException("invalidValue", "Unsupported NuxValue type: " + raw.GetType().Name);
        }

        internal JObject ToTaggedJson(int depth = 0)
        {
            if (depth > MaxDepth) throw new NuxieException("invalidValue", "NuxValue exceeds maximum nesting depth.");
            switch (Kind)
            {
                case NuxValueKind.Null:
                    return new JObject { ["t"] = "null" };
                case NuxValueKind.Bool:
                    return new JObject { ["t"] = "bool", ["v"] = BoolValue };
                case NuxValueKind.Number:
                    return new JObject { ["t"] = "number", ["v"] = NumberValue };
                case NuxValueKind.String:
                    return new JObject { ["t"] = "string", ["v"] = StringValue };
                case NuxValueKind.DurationMilliseconds:
                    return new JObject { ["t"] = "duration_ms", ["v"] = MillisecondsValue };
                case NuxValueKind.MomentMilliseconds:
                    return new JObject { ["t"] = "moment_ms", ["v"] = MillisecondsValue };
                case NuxValueKind.List:
                    var arr = new JArray();
                    foreach (var item in ListValue) arr.Add(item.ToTaggedJson(depth + 1));
                    return new JObject { ["t"] = "list", ["v"] = arr };
                case NuxValueKind.Record:
                    var obj = new JObject();
                    foreach (var pair in RecordValue) obj[pair.Key] = pair.Value.ToTaggedJson(depth + 1);
                    return new JObject { ["t"] = "record", ["v"] = obj };
                default:
                    throw new NuxieException("invalidValue", "Unknown NuxValue kind.");
            }
        }

        internal static NuxValue FromTaggedJson(JToken token, int depth = 0, int maxDepth = MaxDepth)
        {
            if (depth > maxDepth) throw new NuxieException("invalidValue", "NuxValue exceeds maximum nesting depth.");
            if (!(token is JObject obj)) throw new NuxieException("invalidValue", "Expected tagged NuxValue object.");
            var tagToken = obj["t"];
            if (tagToken == null || tagToken.Type != JTokenType.String)
                throw new NuxieException("invalidValue", "Missing or non-string tagged NuxValue tag.");
            var tag = (string)tagToken;
            var valueToken = obj["v"];
            switch (tag)
            {
                case "null": return Null();
                case "bool":
                    if (valueToken == null || valueToken.Type != JTokenType.Boolean)
                        throw new NuxieException("invalidValue", "Expected boolean in tagged NuxValue.");
                    return Bool(valueToken.Value<bool>());
                case "number":
                    if (valueToken == null || (valueToken.Type != JTokenType.Integer && valueToken.Type != JTokenType.Float))
                        throw new NuxieException("invalidValue", "Expected finite number in tagged NuxValue.");
                    return Number(Convert.ToDouble(((JValue)valueToken).Value, CultureInfo.InvariantCulture));
                case "string":
                    if (valueToken == null || valueToken.Type != JTokenType.String)
                        throw new NuxieException("invalidValue", "Expected string in tagged NuxValue.");
                    return String((string)valueToken);
                case "duration_ms":
                    return DurationMilliseconds(ParseStrictInt64Token(valueToken, "duration_ms"));
                case "moment_ms":
                    return MomentMilliseconds(ParseStrictInt64Token(valueToken, "moment_ms"));
                case "list":
                    if (!(valueToken is JArray arr))
                        throw new NuxieException("invalidValue", "Expected array in NuxValue.list.");
                    var items = new List<NuxValue>(arr.Count);
                    foreach (var item in arr) items.Add(FromTaggedJson(item, depth + 1, maxDepth));
                    return List(items);
                case "record":
                    if (!(valueToken is JObject fieldsObj))
                        throw new NuxieException("invalidValue", "Expected object in NuxValue.record.");
                    var fields = new Dictionary<string, NuxValue>();
                    foreach (var prop in fieldsObj.Properties()) fields[prop.Name] = FromTaggedJson(prop.Value, depth + 1, maxDepth);
                    return Record(fields);
                default:
                    throw new NuxieException("invalidValue", "Unknown tagged NuxValue tag: " + tag);
            }
        }

        private static long ParseStrictInt64Token(JToken token, string field)
        {
            if (token == null)
                throw new NuxieException("invalidValue", "Expected integer milliseconds for " + field + ".");
            if (token.Type == JTokenType.Integer)
                return token.Value<long>();
            if (token.Type == JTokenType.String)
            {
                var raw = (string)token;
                if (!string.IsNullOrEmpty(raw) && IsStrictInt64String(raw) &&
                    long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
                {
                    return parsed;
                }
            }
            throw new NuxieException("invalidValue", "Expected integer milliseconds for " + field + ".");
        }

        private static bool IsStrictInt64String(string value)
        {
            int start = value[0] == '-' ? 1 : 0;
            if (start >= value.Length) return false;
            for (int i = start; i < value.Length; i++)
            {
                char c = value[i];
                if (c < '0' || c > '9') return false;
            }
            return true;
        }

        internal static JObject EncodeMap(IReadOnlyDictionary<string, NuxValue> values)
        {
            var obj = new JObject();
            if (values != null)
            {
                foreach (var pair in values) obj[pair.Key] = (pair.Value ?? Null()).ToTaggedJson();
            }
            return obj;
        }

        internal static IReadOnlyDictionary<string, NuxValue> DecodeMap(JObject obj)
        {
            var map = new Dictionary<string, NuxValue>();
            if (obj != null)
            {
                foreach (var prop in obj.Properties()) map[prop.Name] = FromTaggedJson(prop.Value);
            }
            return new ReadOnlyDictionary<string, NuxValue>(map);
        }

        public bool Equals(NuxValue other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null || Kind != other.Kind) return false;
            switch (Kind)
            {
                case NuxValueKind.Null: return true;
                case NuxValueKind.Bool: return BoolValue == other.BoolValue;
                case NuxValueKind.Number: return NumberValue.Equals(other.NumberValue);
                case NuxValueKind.String: return StringValue == other.StringValue;
                case NuxValueKind.DurationMilliseconds:
                case NuxValueKind.MomentMilliseconds: return MillisecondsValue == other.MillisecondsValue;
                case NuxValueKind.List:
                    if (ListValue.Count != other.ListValue.Count) return false;
                    for (int i = 0; i < ListValue.Count; i++) if (!ListValue[i].Equals(other.ListValue[i])) return false;
                    return true;
                case NuxValueKind.Record:
                    if (RecordValue.Count != other.RecordValue.Count) return false;
                    foreach (var pair in RecordValue)
                        if (!other.RecordValue.TryGetValue(pair.Key, out var rhs) || !pair.Value.Equals(rhs)) return false;
                    return true;
                default: return false;
            }
        }

        public override bool Equals(object obj) => Equals(obj as NuxValue);
        public override int GetHashCode() => Kind.GetHashCode();
    }

    public enum NuxFailureCode
    {
        Offline,
        Timeout,
        Refused,
        Shape,
        Error,
    }

    public sealed class NuxExternKey : IEquatable<NuxExternKey>
    {
        public string Library { get; }
        public string Name { get; }
        public string DisplayName => string.IsNullOrEmpty(Library) ? Name : Library + "::" + Name;

        public NuxExternKey(string name, string library = null)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new NuxieException("invalidArgument", "Extern name must not be empty.");
            Name = name;
            Library = string.IsNullOrWhiteSpace(library) ? null : library;
        }

        internal JObject ToWireJson()
        {
            var obj = new JObject { ["name"] = Name };
            if (Library != null) obj["library"] = Library;
            return obj;
        }

        public bool Equals(NuxExternKey other) => other != null && Library == other.Library && Name == other.Name;
        public override bool Equals(object obj) => Equals(obj as NuxExternKey);
        public override int GetHashCode() => HashCode.Combine(Library, Name);
        public override string ToString() => DisplayName;
    }

    public sealed class NuxExternCall
    {
        public string Library { get; }
        public string Name { get; }
        public bool Awaited { get; }
        public IReadOnlyDictionary<string, NuxValue> Arguments { get; }
        public NuxExternKey Key => new NuxExternKey(Name, Library);

        public NuxExternCall(string name, bool awaited, IReadOnlyDictionary<string, NuxValue> arguments = null, string library = null)
        {
            Name = name;
            Awaited = awaited;
            Arguments = arguments ?? new ReadOnlyDictionary<string, NuxValue>(new Dictionary<string, NuxValue>());
            Library = string.IsNullOrWhiteSpace(library) ? null : library;
        }
    }

    public enum NuxCallResultKind { Ok, Fields, Failure }

    public sealed class NuxCallResult
    {
        public NuxCallResultKind Kind { get; }
        public NuxValue Value { get; }
        public IReadOnlyList<NuxValue> FieldValues { get; }
        public NuxFailureCode FailureCode { get; }
        public string Reason { get; }
        public string Message { get; }

        private NuxCallResult(
            NuxCallResultKind kind,
            NuxValue value = null,
            IReadOnlyList<NuxValue> fieldValues = null,
            NuxFailureCode failureCode = NuxFailureCode.Error,
            string reason = null,
            string message = null)
        {
            Kind = kind;
            Value = value;
            FieldValues = fieldValues;
            FailureCode = failureCode;
            Reason = reason;
            Message = message;
        }

        public static NuxCallResult Ok(NuxValue value = null) => new NuxCallResult(NuxCallResultKind.Ok, value: value);
        public static NuxCallResult Fields(IReadOnlyList<NuxValue> values) =>
            new NuxCallResult(NuxCallResultKind.Fields, fieldValues: values ?? Array.Empty<NuxValue>());
        public static NuxCallResult Failure(string reason, string message, NuxFailureCode code = NuxFailureCode.Error) =>
            new NuxCallResult(NuxCallResultKind.Failure, failureCode: code, reason: reason ?? "extern_failed", message: message ?? "Extern handler failed.");

        internal JObject ToWireJson()
        {
            switch (Kind)
            {
                case NuxCallResultKind.Ok:
                    var ok = new JObject { ["kind"] = "ok" };
                    if (Value != null) ok["value"] = Value.ToTaggedJson();
                    return ok;
                case NuxCallResultKind.Fields:
                    var arr = new JArray();
                    foreach (var v in FieldValues) arr.Add((v ?? NuxValue.Null()).ToTaggedJson());
                    return new JObject { ["kind"] = "fields", ["fields"] = arr };
                default:
                    return new JObject
                    {
                        ["kind"] = "failure",
                        ["code"] = FailureCode.ToString().ToLowerInvariant(),
                        ["reason"] = Reason,
                        ["message"] = Message,
                    };
            }
        }
    }

    public delegate Task<NuxCallResult> NuxExternHandler(NuxExternCall call);

    public enum NuxPresentationMode { Automatic, InlineOnly, NativeModals }
    public enum NuxColorSchemeMode { System, Light, Dark }
    public enum NuxStoreOfferKind { FreeTrial, PayAsYouGo, PayUpFront }

    public sealed class NuxStoreOffer
    {
        public NuxStoreOfferKind Kind { get; }
        public string Price { get; }
        public string Period { get; }
        public double? Units { get; }
        public double? Periods { get; }
        public bool Eligible { get; }

        public NuxStoreOffer(NuxStoreOfferKind kind, string price = null, string period = null, double? units = null, double? periods = null, bool eligible = true)
        {
            Kind = kind;
            Price = price;
            Period = period;
            Units = units;
            Periods = periods;
            Eligible = eligible;
        }

        internal JObject ToWireJson()
        {
            var kindWire = Kind == NuxStoreOfferKind.FreeTrial ? "free_trial"
                : Kind == NuxStoreOfferKind.PayAsYouGo ? "pay_as_you_go" : "pay_up_front";
            var obj = new JObject { ["kind"] = kindWire, ["eligible"] = Eligible };
            if (Price != null) obj["price"] = Price;
            if (Period != null) obj["period"] = Period;
            if (Units.HasValue) obj["units"] = Units.Value;
            if (Periods.HasValue) obj["periods"] = Periods.Value;
            return obj;
        }
    }

    public sealed class NuxStoreProduct
    {
        public string Id { get; }
        public string Title { get; }
        public string Price { get; }
        public string Period { get; }
        public string PerMonth { get; }
        public bool Owned { get; }
        public NuxStoreOffer Offer { get; }

        public NuxStoreProduct(string id, string title, string price, string period = "", string perMonth = null, bool owned = false, NuxStoreOffer offer = null)
        {
            Id = id;
            Title = title;
            Price = price;
            Period = period ?? "";
            PerMonth = perMonth;
            Owned = owned;
            Offer = offer;
        }

        internal JObject ToWireJson()
        {
            var obj = new JObject
            {
                ["id"] = Id,
                ["title"] = Title,
                ["price"] = Price,
                ["period"] = Period,
                ["owned"] = Owned,
            };
            if (PerMonth != null) obj["perMonth"] = PerMonth;
            if (Offer != null) obj["offer"] = Offer.ToWireJson();
            return obj;
        }
    }

    public enum NuxStorePurchaseStatus { Completed, Canceled, Failed, Pending }
    public enum NuxStoreErrorCode { Offline, Timeout, Other }

    public sealed class NuxStoreException : Exception
    {
        public NuxStoreErrorCode Code { get; }
        public NuxStoreException(NuxStoreErrorCode code, string message) : base(message) { Code = code; }
        public static NuxStoreException Offline(string message = "You're offline.") => new NuxStoreException(NuxStoreErrorCode.Offline, message);
        public static NuxStoreException Timeout(string message = "The store did not answer in time.") => new NuxStoreException(NuxStoreErrorCode.Timeout, message);
        public static NuxStoreException Other(string message) => new NuxStoreException(NuxStoreErrorCode.Other, message);
    }

    public interface INuxStoreDelegate
    {
        Task<NuxStoreProduct> ProductAsync(string id);
        Task<bool> HasAsync(string id);
        Task<NuxStorePurchaseStatus> PurchaseAsync(string productId);
        Task<NuxStorePurchaseStatus> RestoreAsync();
    }

    public enum NuxStoreMode { Default, Disabled, Custom }

    public sealed class NuxStoreConfig
    {
        public NuxStoreMode Mode { get; }
        public INuxStoreDelegate Delegate { get; }

        private NuxStoreConfig(NuxStoreMode mode, INuxStoreDelegate storeDelegate = null)
        {
            Mode = mode;
            Delegate = storeDelegate;
        }

        public static NuxStoreConfig NativeDefault() => new NuxStoreConfig(NuxStoreMode.Default);
        public static NuxStoreConfig Disabled() => new NuxStoreConfig(NuxStoreMode.Disabled);
        public static NuxStoreConfig Custom(INuxStoreDelegate storeDelegate)
        {
            if (storeDelegate == null) throw new ArgumentNullException(nameof(storeDelegate));
            return new NuxStoreConfig(NuxStoreMode.Custom, storeDelegate);
        }

        internal string WireMode => Mode.ToString().ToLowerInvariant();
    }

    public enum NuxOutcomeKind { Exited, Dismissed, Failed }

    public sealed class NuxOutcome : IEquatable<NuxOutcome>
    {
        public NuxOutcomeKind Kind { get; }
        public string Reason { get; }
        public string ErrorCode { get; }
        public string ErrorMessage { get; }

        private NuxOutcome(NuxOutcomeKind kind, string reason = null, string errorCode = null, string errorMessage = null)
        {
            Kind = kind;
            Reason = reason;
            ErrorCode = errorCode;
            ErrorMessage = errorMessage;
        }

        public static NuxOutcome Exited() => new NuxOutcome(NuxOutcomeKind.Exited);
        public static NuxOutcome Dismissed(string reason = null) => new NuxOutcome(NuxOutcomeKind.Dismissed, reason: reason);
        public static NuxOutcome Failed(string code, string message) =>
            new NuxOutcome(NuxOutcomeKind.Failed, errorCode: code ?? "error", errorMessage: message ?? "Standalone Nux execution failed.");

        public bool Equals(NuxOutcome other) =>
            other != null && Kind == other.Kind && Reason == other.Reason && ErrorCode == other.ErrorCode && ErrorMessage == other.ErrorMessage;
        public override bool Equals(object obj) => Equals(obj as NuxOutcome);
        public override int GetHashCode() => HashCode.Combine(Kind, Reason, ErrorCode, ErrorMessage);
    }

    public sealed class NuxConfiguration
    {
        public IReadOnlyDictionary<string, NuxValue> Resources { get; set; }
        public string StartEvent { get; set; }
        public IReadOnlyDictionary<string, NuxValue> StartArguments { get; set; }
        public NuxPresentationMode PresentationMode { get; set; } = NuxPresentationMode.Automatic;
        public NuxColorSchemeMode ColorScheme { get; set; } = NuxColorSchemeMode.System;
        public string PersistencePath { get; set; }
        public bool UseDefaultAppAdapter { get; set; } = true;
        public NuxStoreConfig Store { get; set; } = NuxStoreConfig.NativeDefault();
        public IReadOnlyDictionary<NuxExternKey, NuxExternHandler> SendHandlers { get; set; }
        public IReadOnlyDictionary<NuxExternKey, NuxExternHandler> SourceHandlers { get; set; }
        public Action<NuxOutcome> OnOutcome { get; set; }

        internal NuxConfiguration Clone() => new NuxConfiguration
        {
            Resources = Resources,
            StartEvent = StartEvent,
            StartArguments = StartArguments,
            PresentationMode = PresentationMode,
            ColorScheme = ColorScheme,
            PersistencePath = PersistencePath,
            UseDefaultAppAdapter = UseDefaultAppAdapter,
            Store = Store,
            SendHandlers = SendHandlers,
            SourceHandlers = SourceHandlers,
            OnOutcome = OnOutcome,
        };
    }

    public sealed class NuxPresentationHandle
    {
        private readonly Func<NuxOutcome> getOutcome;
        private readonly Func<IReadOnlyDictionary<string, NuxValue>, Task> updateResources;
        private readonly Func<NuxColorSchemeMode, Task> setColorScheme;
        private readonly Func<IReadOnlyDictionary<NuxExternKey, NuxExternHandler>, IReadOnlyDictionary<NuxExternKey, NuxExternHandler>, bool?, NuxStoreConfig, Task> updateHandlers;
        private readonly Func<string, Task> dismiss;

        public string SessionId { get; }
        public NuxOutcome Outcome => getOutcome();
        public Task<NuxOutcome> OutcomeTask { get; }

        internal NuxPresentationHandle(
            string sessionId,
            Task<NuxOutcome> outcomeTask,
            Func<NuxOutcome> getOutcome,
            Func<IReadOnlyDictionary<string, NuxValue>, Task> updateResources,
            Func<NuxColorSchemeMode, Task> setColorScheme,
            Func<IReadOnlyDictionary<NuxExternKey, NuxExternHandler>, IReadOnlyDictionary<NuxExternKey, NuxExternHandler>, bool?, NuxStoreConfig, Task> updateHandlers,
            Func<string, Task> dismiss)
        {
            SessionId = sessionId;
            OutcomeTask = outcomeTask;
            this.getOutcome = getOutcome;
            this.updateResources = updateResources;
            this.setColorScheme = setColorScheme;
            this.updateHandlers = updateHandlers;
            this.dismiss = dismiss;
        }

        public Task UpdateResourcesAsync(IReadOnlyDictionary<string, NuxValue> resources) => updateResources(resources);

        public Task SetResourceAsync(string name, NuxValue value) =>
            updateResources(new Dictionary<string, NuxValue> { [name] = value });

        public Task SetColorSchemeAsync(NuxColorSchemeMode colorScheme) => setColorScheme(colorScheme);

        public Task UpdateHandlersAsync(
            IReadOnlyDictionary<NuxExternKey, NuxExternHandler> sendHandlers = null,
            IReadOnlyDictionary<NuxExternKey, NuxExternHandler> sourceHandlers = null,
            bool? useDefaultAppAdapter = null,
            NuxStoreConfig store = null) => updateHandlers(sendHandlers, sourceHandlers, useDefaultAppAdapter, store);

        public Task DismissAsync(string reason = null) => dismiss(reason);
    }
}
