using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Nuxie.Unity;
using Xunit;

namespace Nuxie.Unity.Tests
{
    /// <summary>
    /// Verifies that Unity's IL2CPP managed bytecode stripper preserves every
    /// P/Invoke, AOT MonoPInvokeCallback, JNI AndroidJavaProxy, Unity serialized
    /// component, and wire serialization / reflection type in <c>Runtime/link.xml</c>.
    /// </summary>
    public sealed class Il2CppStrippingGuardTests
    {
        private static readonly Regex NamespaceRegex = new Regex(
            @"\bnamespace\s+([A-Za-z0-9_.]+)",
            RegexOptions.Compiled);

        private static readonly Regex TypeDeclRegex = new Regex(
            @"\b(?:class|struct|enum|interface)\s+([A-Za-z_][A-Za-z0-9_]*)\b(?:\s*:\s*([^\{]+))?",
            RegexOptions.Compiled);

        private static readonly Regex StrippingSensitiveMemberRegex = new Regex(
            @"\[(?:[A-Za-z0-9_.]*\.)?(?:Preserve|DllImport|MonoPInvokeCallback|RuntimeInitializeOnLoadMethod)\b",
            RegexOptions.Compiled);

        private static readonly string[] RequiredWireAndReflectionTypes =
        {
            "Nuxie.Unity.Internal.NativeTransport",
            "Nuxie.Unity.Internal.SharedNativeChannel",
            "Nuxie.Unity.Internal.SharedNativeChannel/AndroidCallback",
            "Nuxie.Unity.Internal.NativeDispatcher",
            "Nuxie.Unity.Internal.Wire",
            "Nuxie.Unity.Internal.Client",
            "Nuxie.Unity.Internal.StandaloneNuxClient",
            "Nuxie.Unity.FeatureStateKind",
            "Nuxie.Unity.RestoreOutcome",
            "Nuxie.Unity.NuxieEnvironment",
            "Nuxie.Unity.NuxieLogLevel",
            "Nuxie.Unity.WebReturnMode",
            "Nuxie.Unity.WebSessionLifecycleStatus",
            "Nuxie.Unity.NuxValue",
            "Nuxie.Unity.NuxSource",
            "Nuxie.Unity.NuxTrustPolicy",
            "Nuxie.Unity.NuxPublicKey",
            "Nuxie.Unity.NuxExternKey",
            "Nuxie.Unity.NuxCallResult",
            "Nuxie.Unity.NuxStoreProduct",
            "Nuxie.Unity.NuxStoreOffer",
            "Nuxie.Unity.NuxOutcome",
            "Nuxie.Unity.NuxieDiagnostics",
        };

        private static string LocateRepoRoot()
        {
            foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var current = new DirectoryInfo(start);
                while (current != null)
                {
                    if (File.Exists(Path.Combine(current.FullName, "Runtime", "link.xml")) &&
                        File.Exists(Path.Combine(current.FullName, "Runtime", "Nuxie.Unity.asmdef")))
                    {
                        return current.FullName;
                    }
                    current = current.Parent;
                }
            }
            throw new InvalidOperationException("Unable to locate repository root containing Runtime/link.xml.");
        }

        private static (string AssemblyName, Dictionary<string, string> PreservedTypes) LoadLinkXml(string repoRoot)
        {
            var linkPath = Path.Combine(repoRoot, "Runtime", "link.xml");
            var doc = XDocument.Load(linkPath);
            var root = doc.Root;
            Assert.NotNull(root);
            Assert.Equal("linker", root.Name.LocalName);

            var assemblies = root.Elements("assembly").ToList();
            Assert.Single(assemblies);
            var assemblyEl = assemblies[0];
            var assemblyName = (string)assemblyEl.Attribute("fullname");
            Assert.False(string.IsNullOrWhiteSpace(assemblyName));

            var preserved = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var typeEl in assemblyEl.Elements("type"))
            {
                var fullName = (string)typeEl.Attribute("fullname");
                var preserve = (string)typeEl.Attribute("preserve");
                Assert.False(string.IsNullOrWhiteSpace(fullName), "link.xml contains a <type> without fullname.");
                Assert.False(preserved.ContainsKey(fullName), "Duplicate link.xml entry: " + fullName);
                preserved[fullName] = preserve;
            }
            return (assemblyName, preserved);
        }

        private static (HashSet<string> AllDeclaredTypes, HashSet<string> SensitiveTypes) ScanRuntimeSourceTypes(string repoRoot)
        {
            var allDeclared = new HashSet<string>(StringComparer.Ordinal);
            var sensitive = new HashSet<string>(StringComparer.Ordinal);
            var runtimeDir = Path.Combine(repoRoot, "Runtime");

            foreach (var file in Directory.GetFiles(runtimeDir, "*.cs", SearchOption.AllDirectories))
            {
                var lines = File.ReadAllLines(file);
                var scopeStack = new Stack<(string Kind, string Name, int Depth)>();
                int braceDepth = 0;
                bool pendingAttributeSensitive = false;
                string pendingNamespace = null;
                string pendingTypeName = null;
                bool pendingTypeInheritsSensitive = false;

                foreach (var rawLine in lines)
                {
                    var line = StripLineComment(rawLine);
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    if (StrippingSensitiveMemberRegex.IsMatch(line))
                    {
                        var enclosing = CurrentTypeName(scopeStack);
                        if (enclosing != null)
                        {
                            // Could be an attribute on a member OR on a nested type declared on the next line.
                            sensitive.Add(enclosing);
                        }
                        pendingAttributeSensitive = true;
                    }

                    var nsMatch = NamespaceRegex.Match(line);
                    if (nsMatch.Success)
                    {
                        pendingNamespace = nsMatch.Groups[1].Value;
                    }

                    var typeMatch = TypeDeclRegex.Match(line);
                    if (typeMatch.Success && !line.TrimStart().StartsWith("using ", StringComparison.Ordinal))
                    {
                        pendingTypeName = typeMatch.Groups[1].Value;
                        var bases = typeMatch.Groups[2].Success ? typeMatch.Groups[2].Value : "";
                        pendingTypeInheritsSensitive =
                            bases.Contains("AndroidJavaProxy", StringComparison.Ordinal) ||
                            bases.Contains("MonoBehaviour", StringComparison.Ordinal) ||
                            bases.Contains("ScriptableObject", StringComparison.Ordinal);
                    }

                    foreach (var ch in line)
                    {
                        if (ch == '{')
                        {
                            braceDepth++;
                            if (pendingNamespace != null)
                            {
                                scopeStack.Push(("namespace", pendingNamespace, braceDepth));
                                pendingNamespace = null;
                            }
                            else if (pendingTypeName != null)
                            {
                                scopeStack.Push(("type", pendingTypeName, braceDepth));
                                var fullName = CurrentTypeName(scopeStack);
                                allDeclared.Add(fullName);
                                if (pendingAttributeSensitive || pendingTypeInheritsSensitive)
                                {
                                    sensitive.Add(fullName);
                                }
                                pendingTypeName = null;
                                pendingTypeInheritsSensitive = false;
                                pendingAttributeSensitive = false;
                            }
                        }
                        else if (ch == '}')
                        {
                            while (scopeStack.Count > 0 && scopeStack.Peek().Depth == braceDepth)
                            {
                                scopeStack.Pop();
                            }
                            braceDepth = Math.Max(0, braceDepth - 1);
                        }
                        else if (ch == ';')
                        {
                            // Attribute applied to a field/method/extern declaration, not a following type.
                            pendingAttributeSensitive = false;
                            pendingTypeName = null;
                            pendingTypeInheritsSensitive = false;
                        }
                    }
                }
            }

            return (allDeclared, sensitive);
        }

        private static string StripLineComment(string line)
        {
            var idx = line.IndexOf("//", StringComparison.Ordinal);
            return idx >= 0 ? line.Substring(0, idx) : line;
        }

        private static string CurrentTypeName(Stack<(string Kind, string Name, int Depth)> stack)
        {
            if (stack.Count == 0) return null;
            var items = stack.Reverse().ToList();
            string ns = null;
            var types = new List<string>();
            foreach (var item in items)
            {
                if (item.Kind == "namespace")
                {
                    ns = ns == null ? item.Name : ns + "." + item.Name;
                }
                else if (item.Kind == "type")
                {
                    types.Add(item.Name);
                }
            }
            if (types.Count == 0) return null;
            var typePath = string.Join("/", types);
            return ns == null ? typePath : ns + "." + typePath;
        }

        [Fact]
        public void LinkXmlMatchesAsmdefAssemblyNameAndHasMetaFile()
        {
            var repoRoot = LocateRepoRoot();
            Assert.True(File.Exists(Path.Combine(repoRoot, "Runtime", "link.xml.meta")), "Runtime/link.xml.meta must exist.");

            var asmdef = JObject.Parse(File.ReadAllText(Path.Combine(repoRoot, "Runtime", "Nuxie.Unity.asmdef")));
            var expectedAssembly = (string)asmdef["name"];
            var (actualAssembly, preserved) = LoadLinkXml(repoRoot);

            Assert.Equal(expectedAssembly, actualAssembly);
            Assert.NotEmpty(preserved);
            foreach (var entry in preserved)
            {
                Assert.Equal("all", entry.Value);
            }
        }

        [Fact]
        public void AllLinkXmlTypesResolveToRealRuntimeTypesWithoutStaleEntries()
        {
            var repoRoot = LocateRepoRoot();
            var (_, preserved) = LoadLinkXml(repoRoot);
            var (declaredInSource, _) = ScanRuntimeSourceTypes(repoRoot);
            var runtimeAssembly = typeof(Nuxie).Assembly;

            Assert.False(
                preserved.ContainsKey("Nuxie.Unity.Internal.NativeTransport/AndroidCallback"),
                "Stale pre-0.12 link.xml entry NativeTransport/AndroidCallback must be replaced by SharedNativeChannel/AndroidCallback.");

            foreach (var fullName in preserved.Keys)
            {
                var clrName = fullName.Replace('/', '+');
                var resolvedInAssembly = runtimeAssembly.GetType(clrName, throwOnError: false) != null;
                var declaredInRuntime = declaredInSource.Contains(fullName);
                Assert.True(
                    resolvedInAssembly || declaredInRuntime,
                    "link.xml entry does not resolve to any Runtime type: " + fullName);
            }
        }

        [Fact]
        public void AllPreservePInvokeJniAndUnityComponentTypesAreListedInLinkXml()
        {
            var repoRoot = LocateRepoRoot();
            var (_, preserved) = LoadLinkXml(repoRoot);
            var (_, sensitive) = ScanRuntimeSourceTypes(repoRoot);

            Assert.Contains("Nuxie.Unity.Internal.SharedNativeChannel", sensitive);
            Assert.Contains("Nuxie.Unity.Internal.SharedNativeChannel/AndroidCallback", sensitive);
            Assert.Contains("Nuxie.Unity.Internal.NativeDispatcher", sensitive);
            Assert.Contains("Nuxie.Unity.NuxieSettings", sensitive);
            Assert.Contains("Nuxie.Unity.NuxieBootstrap", sensitive);
            Assert.Contains("Nuxie.Unity.NuxieFeatureGate", sensitive);
            Assert.Contains("Nuxie.Unity.NuxieTrigger", sensitive);
            Assert.Contains("Nuxie.Unity.NuxExperienceBehaviour", sensitive);

            var missing = sensitive.Where(typeName => !preserved.ContainsKey(typeName)).OrderBy(x => x).ToList();
            Assert.True(
                missing.Count == 0,
                "Stripping-sensitive Runtime types missing from Runtime/link.xml: " + string.Join(", ", missing));
        }

        [Fact]
        public void WireSerializationAndDiagnosticsTypesArePreservedInLinkXml()
        {
            var repoRoot = LocateRepoRoot();
            var (_, preserved) = LoadLinkXml(repoRoot);
            var (declaredInSource, _) = ScanRuntimeSourceTypes(repoRoot);
            var runtimeAssembly = typeof(Nuxie).Assembly;

            foreach (var required in RequiredWireAndReflectionTypes)
            {
                Assert.True(
                    preserved.TryGetValue(required, out var mode) && mode == "all",
                    "Required type missing preserve=\"all\" in Runtime/link.xml: " + required);

                var clrName = required.Replace('/', '+');
                var exists = runtimeAssembly.GetType(clrName, throwOnError: false) != null || declaredInSource.Contains(required);
                Assert.True(exists, "Required type not found in Runtime assembly or source: " + required);
            }
        }
    }
}
