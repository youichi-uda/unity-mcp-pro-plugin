using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>In no namespace and internal on purpose: what a script of the same assembly can use, and no other one.</summary>
internal class McpInternalOfTests { }

/// <summary>A class as a game has it: in no namespace of Unity.</summary>
[Serializable]
internal class McpBagOfTests
{
    public int count = 3;
    public List<List<int>> rows = new List<List<int>> { new List<int> { 7, 8 } };
}

namespace UnityMcpPro.Tests
{
    /// <summary>Generated scripts are checked while earlier ones wait to be compiled, and below assembly definitions.</summary>
    [TestFixture]
    public class NothingLeftBrokenTests
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private const string Game = "Assets/McpGenerated.cs";
        // Unity ignores a folder with this name, so nothing here starts a compilation.
        private static readonly string Ignored = Application.dataPath + "/McpWaiting~";

        private class Check : BaseCommand
        {
            public static void Names(string path, params string[] names) => RefuseTakenTypeNames(names, path);
            public static void Code(string path, params string[] codes) => RefuseUncompilableAt(path, codes);
            public static void SystemCode(string path, string code) => RefuseUncompilableAt(path, false, code);
        }

        private static void Forget() => typeof(BaseCommand).GetMethod("ForgetUnchecked", Any)?.Invoke(null, null);

        /// <summary>The warning that the answer of the command gets.</summary>
        private static string Warning()
        {
            var answer = new Dictionary<string, object> { { "warning", "First." } };
            typeof(BaseCommand).GetMethod("AddUnchecked", Any)?.Invoke(null, new object[] { answer });
            Forget();
            return (string)answer["warning"];
        }

        private static HashSet<string> Waiting => (HashSet<string>)typeof(AssetRefresh).GetField("_notCompiled", Any).GetValue(null);

        /// <summary>A path in the folder of the assembly definition of these tests.</summary>
        private static string BelowDefinition
            => Path.GetDirectoryName(UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName("com.unity-mcp-pro.editor.tests")).Replace('\\', '/') + "/McpGenerated.cs";

        private HashSet<string> _before;

        [SetUp]
        public void SetUp()
        {
            if (RuntimeCommands.FindCompileErrors(new[] { "class A { }" }) == null) Assert.Ignore("No compiler was found in this editor");
            _before = new HashSet<string>(Waiting);
            Forget();
            Directory.CreateDirectory(Ignored);
        }

        [TearDown]
        public void TearDown()
        {
            Waiting.Clear();
            Waiting.UnionWith(_before);
            if (Directory.Exists(Ignored)) Directory.Delete(Ignored, true);
        }

        private static string Write(string name, string code)
        {
            string file = Path.GetFullPath(Path.Combine(Ignored, name));
            File.WriteAllText(file, code);
            return file;
        }

        private static string Uses(string type) => "public class McpGenerated : UnityEngine.MonoBehaviour { public " + type + " other; }";

        [Test]
        public void MissingType_IsRefused_AlsoWhileAnotherScriptWaits()
        {
            Waiting.Add(Write("McpWaits.cs", "public class McpWaits { }"));
            Assert.Throws<ArgumentException>(() => Check.Code(Game, Uses("McpMissing")));
            Assert.DoesNotThrow(() => Check.Code(Game, Uses("System.String")));
            Assert.AreEqual("First.", Warning());
            Assert.DoesNotThrow(() => Check.Code(Game, Uses("McpWaits")));
            StringAssert.IsMatch("First.*could not be checked.*CS0246.*McpWaits", Warning());
            Assert.DoesNotThrow(() => Check.Code(Game, Uses("System.Collections.Generic.List<McpWaits>")));
        }

        [Test]
        public void MissingReference_IsRefused_AlsoWhileAnotherScriptWaits()
        {
            Waiting.Add(Write("McpWaits.cs", "public class McpWaits { }"));
            Assert.Throws<ArgumentException>(() => Check.Code(BelowDefinition, "using UnityEngine.InputSystem;\n" + Uses("Keyboard")));
            // It waits for Assembly-CSharp, which no assembly definition can use.
            Assert.Throws<ArgumentException>(() => Check.Code(BelowDefinition, Uses("McpWaits")));
        }

        [Test]
        public void SystemCode_WithATypeItCannotUse_IsRefused()
        {
            Assert.Throws<ArgumentException>(() => Check.SystemCode(Game, Uses("McpMissing")));
            Assert.Throws<ArgumentException>(() => Check.SystemCode(Game, Uses("McpInternalOfTests").Replace("public McpI", "McpI")));
            // What the generator of Entities would add is not known here.
            Assert.DoesNotThrow(() => Check.SystemCode(Game, "public class McpGenerated : System.IDisposable { }"));
        }

        [Test]
        public void InternalType_CanBeUsedInItsOwnAssembly()
        {
            Assert.AreEqual("global::McpInternalOfTests", ECSCommands.ResolveGroup("McpInternalOfTests", typeof(object)));
            string code = "public class McpGenerated { McpInternalOfTests other; }";
            Assert.DoesNotThrow(() => Check.Code(BelowDefinition, code));
            Assert.Throws<ArgumentException>(() => Check.Code(Game, code));
        }

        [Test]
        public void InternalType_OfTheSameAssembly_TakesTheName()
        {
            Assert.Throws<InvalidOperationException>(() => Check.Names(BelowDefinition, "McpInternalOfTests"));
            Assert.DoesNotThrow(() => Check.Names(Game, "McpInternalOfTests"));
        }

        [Test]
        public void ScriptThatWasJustWritten_TakesItsNames()
        {
            AssetRefresh.Scripts(Write("Other.cs", "public class McpJustWritten { }"), Write("Spaced.cs", "namespace Game { public class McpSpaced { } } public class McpAfterIt { class McpInside { } }"));
            Assert.Throws<InvalidOperationException>(() => Check.Names(Game, "McpAfterIt"));
            Assert.DoesNotThrow(() => Check.Names(Game, "McpInside"));
            Assert.Throws<InvalidOperationException>(() => Check.Names(Game, "McpJustWritten"));
            Assert.DoesNotThrow(() => Check.Names(Game, "McpSpaced"));
        }

        [TestCase("McpTaken", "public static class A { static string D(string s) => $\"{s.StartsWith(\"{\")}\"; }\npublic class McpTaken { }", true)]
        [TestCase("McpTaken", "public static class A { static string D(string s) => $@\"{(s == \"{\" ? 1 : 2)}\"; }\npublic class McpTaken { }", true)]
        [TestCase("McpTaken", "#if UNITY_EDITOR\nclass A {\n#else\nclass B {\n#endif\n}\npublic class McpTaken { }", true)]
        [TestCase("McpTaken", "public delegate void McpTaken();", true)]
        [TestCase("McpTaken", "namespace McpTaken { class A { } }", true)]
        [TestCase("McpTaken", "public partial class McpTaken { }", true)]
        [TestCase("McpTaken", "#if UNITY_EDITOR\nclass A {\n#else\nclass B {\n#endif\n}\npublic partial class McpTaken { }", true)]
        [TestCase("McpTaken", "using No.Such.Name; public class McpTaken : NoSuchClass { }", true)]
        // The compiler gives up before it looks at the names
        [TestCase("McpTaken", "public class McpTaken { void A( }", true)]
        [TestCase("McpTaken", "public class A { public class McpTaken { } static string D(string s) => $\"{s.StartsWith(\"}\")}\"; }", false)]
        [TestCase("McpTaken", "class A { const string T = \"class McpTaken\"; /* class McpTaken { } */ }", false)]
        // A symbol from csc.rsp is not known here
        [TestCase("McpTaken", "#if MCP_NEVER\npublic class McpTaken { }\n#endif", true)]
        public void NameInAScriptThatWaits_IsReadAsTheCompilerDoes(string name, string code, bool taken)
        {
            Waiting.Add(Write("Other.cs", code));
            if (taken) Assert.Throws<InvalidOperationException>(() => Check.Names(Game, name));
            else Assert.DoesNotThrow(() => Check.Names(Game, name));
        }

        [Test]
        public void NamespaceInAnotherAssembly_DoesNotTakeTheName()
        {
            Waiting.Add(Write("Other.cs", "namespace McpTaken { public class Settings { } }"));
            Assert.Throws<InvalidOperationException>(() => Check.Names(Game, "McpTaken"));
            Assert.DoesNotThrow(() => Check.Names(BelowDefinition, "McpTaken"));
        }

        [Test]
        public void ScriptOutsideTheProject_DoesNotStopTheCheck()
        {
            string file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, "public class McpElsewhere { }");
                Waiting.Add(file);
                Assert.DoesNotThrow(() => Check.Names(Game, "McpGenerated"));
            }
            finally { File.Delete(file); }
        }

        [Test]
        public void PackageWithoutAutoReferenced_CannotBeUsedWithoutADefinition()
        {
            var type = UnityEditor.Compilation.CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.Editor)
                .Where(a => !a.name.EndsWith(".TestRunner"))
                .Where(a => UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(a.name) is string path && path.StartsWith("Packages/") &&
                    AssetDatabase.LoadAssetAtPath<TextAsset>(path) is TextAsset text && text.text.Replace(" ", "").Contains("\"autoReferenced\":false"))
                .SelectMany(a => AppDomain.CurrentDomain.GetAssemblies().Where(l => l.GetName().Name == a.name)).SelectMany(a => a.GetTypes())
                .FirstOrDefault(t => t.IsPublic && t.IsClass && !t.IsGenericType && !t.IsAbstract);
            if (type == null) Assert.Ignore("No package here has it switched off");
            string code = $"public class McpGenerated {{ global::{type.FullName} other; }}";
            Assert.Throws<ArgumentException>(() => Check.Code("Assets/Editor/McpGenerated.cs", code), type.FullName);
            Assert.Throws<ArgumentException>(() => Check.Code(Game, code), type.FullName);
        }

        [Test]
        public void PluginWithoutAutoReference_CannotBeUsedWithoutADefinition()
        {
            // Any managed DLL of a package or the project that Unity has loaded, with Auto Reference switched off.
            var off = PluginImporter.GetAllImporters().Where(p => !p.isNativePlugin && new SerializedObject(p).FindProperty("m_IsExplicitlyReferenced").boolValue)
                .Select(p => Path.GetFileNameWithoutExtension(p.assetPath)).Where(name => name != "nunit.framework").ToList();
            var type = AppDomain.CurrentDomain.GetAssemblies().Where(a => off.Contains(a.GetName().Name)).SelectMany(a => a.GetTypes())
                .FirstOrDefault(t => t.IsPublic && t.IsClass && !t.IsGenericType);
            if (type == null) Assert.Ignore("No plugin here has it switched off");
            string code = $"public class McpGenerated {{ public static System.Type T() {{ return typeof(global::{type.FullName}); }} }}";
            Assert.Throws<ArgumentException>(() => Check.Code("Assets/Editor/McpGenerated.cs", code), type.FullName);
            Assert.Throws<ArgumentException>(() => Check.Code(Game, code), type.FullName);
        }

        [TestCase("Assets/../Generated/Foo")]
        [TestCase("../Foo")]
        [TestCase("Assets/Tools~/Editor/Foo")]
        [TestCase("Assets/.hidden/Foo")]
        [TestCase("Assets/StreamingAssets/Foo")]
        [TestCase("./Assets/../Foo")]
        public void PathThatUnityDoesNotLoad_IsRefused(string path) => Assert.Throws<ArgumentException>(() => BaseCommand.AssetPathOf(path, ".cs"));

        [Test]
        public void PathOfAnotherPlace_IsRefused()
        {
            // As on macOS and Linux: /Users/me/OtherGame/Assets/Tool.cs
            string first = Path.GetFileName(Directory.GetDirectories(Path.GetPathRoot(Path.GetFullPath("/"))).First());
            Assert.Throws<ArgumentException>(() => BaseCommand.AssetPathOf($"/{first}/OtherGame/Assets/Tool.cs", ".cs"));
            Assert.AreEqual("Assets/Tool.cs", BaseCommand.AssetPathOf("Assets/Sub/../Tool.cs", ".cs"));
            Assert.AreEqual("Assets/Sub/Tool.cs", BaseCommand.AssetPathOf("./Assets/./Sub/Tool", ".cs"));
            Assert.AreEqual("Assets/StreamingAssets/Data.asset", BaseCommand.AssetPathOf("StreamingAssets/Data", ".asset"));
            Assert.AreEqual("Assets/Sub/Tool.cs", BaseCommand.AssetPathOf("/assets//Sub/Tool", ".cs"));
        }

        [Test]
        public void AssemblyWithoutAutoReferenced_CannotBeUsedFromOutside()
        {
            // The definition of these tests has it switched off, the one of the plugin has it on.
            var usable = (Func<string, bool>)typeof(BaseCommand).GetMethod("UsableFrom", Any).Invoke(null, new object[] { "Assets/Editor/McpGenerated.cs" });
            Assert.IsFalse(usable(BelowDefinition));

            // Compiled and loaded, but Unity does not pass it to scripts without a definition.
            if (!BelowDefinition.StartsWith("Assets/")) Assert.Ignore("The plugin is not in the Assets folder");
            const string code = "public class McpGenerated { UnityMcpPro.Tests.NothingLeftBrokenTests tests; }";
            Assert.Throws<ArgumentException>(() => Check.Code("Assets/Editor/McpGenerated.cs", code));
            Assert.DoesNotThrow(() => Check.Code(BelowDefinition, code));
        }

        [TestCase("UnityMcpPro.BaseCommand")]
        [TestCase("UnityEditor.Editor")]
        [TestCase("UnityEngine.Rigidbody")]
        [TestCase("NUnit.Framework.TestAttribute")]
        // Its definition has Auto Referenced switched off, and Unity passes it to editor scripts all the same.
        [TestCase("UnityEngine.TestTools.UnityTestAttribute")]
        [TestCase("UnityEditor.TestTools.TestRunner.Api.TestRunnerApi")]
        public void WhatUnityPassesToEveryEditorScript_CanBeUsed(string type)
        {
            Assert.DoesNotThrow(() => Check.Code("Assets/Editor/McpGenerated.cs", $"public class McpGenerated {{ {type} used; }}"));
            Assert.AreEqual("First.", Warning());
        }

        [Test]
        public void BracesInTextAndComments_DoNotCount()
        {
            AssetRefresh.Scripts(
                Write("Tokens.cs", "public static class McpTokens { public const char Open = '{', Quote = '\\''; } public class McpAfterChar { }"),
                Write("Verbatim.cs", "class McpVerbatim { string a = @\"\\\"; string b = @\"\"\"{\"; string c = \"\\\"{\"; } public class McpAfterVerbatim { }"),
                Write("Interpolated.cs", "class McpInterpolated { string A(int n) => $\"{{{n}\"; string B(int n) => $@\"{{\\{n}\"; } public class McpAfterInterpolated { }"),
                Write("Comments.cs", "// isn't {\n/* {\n { */ public class McpAfterComment { } // class McpInComment"),
                Write("Closing.cs", "namespace Game { class A { string s = \"}\"; } public class McpInNamespace { } }"));
            foreach (string name in new[] { "McpAfterChar", "McpAfterVerbatim", "McpAfterInterpolated", "McpAfterComment" })
                Assert.Throws<InvalidOperationException>(() => Check.Names(Game, name), name);
            Assert.DoesNotThrow(() => Check.Names(Game, "McpInComment"));
            Assert.DoesNotThrow(() => Check.Names(Game, "McpInNamespace"));
        }

        [Test]
        public void Agent_ThatCannotUseTheWaypointScript_IsNotWritten()
        {
            var agent = new GameObject("McpAgent");
            try
            {
                var router = new CommandRouter();
                AICommands.Register(router);
                Assert.Throws<ArgumentException>(() => router.ExecuteDirect("setup_ai_agent", new Dictionary<string, object> { { "target", "/McpAgent" }, { "script_path", BelowDefinition } }));
                Assert.IsNull(agent.GetComponent<UnityEngine.AI.NavMeshAgent>());
                Assert.IsFalse(File.Exists(BelowDefinition));
            }
            finally { UnityEngine.Object.DestroyImmediate(agent); }
        }

        [Test]
        public void DrawerLoop_SkipsAFieldThatIsNotThere()
        {
            string code = (string)typeof(CustomEditorCommands).GetMethod("EachField", Any).Invoke(null, new object[] { "", new[] { "amount" } });
            StringAssert.Contains("if (iter == null) continue;", code);
        }

        [Test]
        public void RuntimeValue_ShowsWhatUnityDoesNotSave()
        {
            var value = (Dictionary<string, object>)typeof(DebugCommands).GetMethod("RuntimeValue", Any).Invoke(null, new object[] { new McpBagOfTests(), 0 });
            CollectionAssert.AreEquivalent(new[] { "count", "rows" }, value.Keys);
        }

        private static void ImportBinary(UnityEngine.Object asset, string file)
        {
            UnityEditorInternal.InternalEditorUtility.SaveToSerializedFileAndForget(new[] { asset }, file, false);
            var binary = File.ReadAllBytes(file);
            AssetDatabase.ImportAsset(file);
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(file));
            // The import writes it as text again in a project that is set to that.
            File.WriteAllBytes(file, binary);
            StringAssert.DoesNotStartWith("%YAML", File.ReadAllText(file));
        }

        [Test]
        public void AssetsNamedInABinaryFile_AreFound()
        {
            string guid = AssetDatabase.FindAssets("t:MonoScript", new[] { "Assets" }).First();
            string file = "Assets/McpBinary.asset";
            var named = new Material(Shader.Find("Hidden/InternalErrorShader"));
            named.SetOverrideTag("Note", guid);
            try
            {
                ImportBinary(named, file);
                var found = (IEnumerable<string>)typeof(AnalysisCommands).GetMethod("AssetsNamedIn", Any).Invoke(null, new object[] { Path.GetFullPath(file) });
                CollectionAssert.Contains(found.ToList(), AssetDatabase.GUIDToAssetPath(guid));
            }
            finally { AssetDatabase.DeleteAsset(file); }
        }

        [Test]
        public void ReferencesInACircle_InABinaryFile_End()
        {
            string file = "Assets/McpCircle.asset";
            var circle = ScriptableObject.CreateInstance<McpCircleOfTests>();
            var asset = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(AssetDatabase.FindAssets("t:MonoScript", new[] { "Assets" }).First()));
            circle.first = new McpCircleOfTests.Link { asset = asset };
            circle.first.next = new McpCircleOfTests.Link { asset = asset, next = circle.first };
            try
            {
                ImportBinary(circle, file);
                var loaded = AssetDatabase.LoadAssetAtPath<McpCircleOfTests>(file);
                Assert.IsNotNull(loaded.first?.next, "The file has no circle");
                Assert.AreSame(loaded.first, loaded.first.next.next);
                var found = (IEnumerable<string>)typeof(AnalysisCommands).GetMethod("AssetsNamedIn", Any).Invoke(null, new object[] { Path.GetFullPath(file) });
                Assert.That(found.Take(1000).Count(), Is.InRange(1, 999));
            }
            finally { AssetDatabase.DeleteAsset(file); }
        }

        [Test]
        public void SocketWarning_WhenTheTriggerIsOff()
        {
            var socket = new GameObject("McpSocket");
            try
            {
                socket.AddComponent<BoxCollider>();
                var trigger = new GameObject("Trigger").AddComponent<SphereCollider>();
                trigger.transform.SetParent(socket.transform);
                trigger.isTrigger = true;
                Assert.IsNotNull(XRCommands.SolidSocketWarning(socket), "Nothing tells the socket about this trigger");
                socket.AddComponent<Rigidbody>();
                Assert.IsNull(XRCommands.SolidSocketWarning(socket));
                trigger.enabled = false;
                Assert.IsNotNull(XRCommands.SolidSocketWarning(socket));
                trigger.enabled = true;
                trigger.gameObject.SetActive(false);
                Assert.IsNotNull(XRCommands.SolidSocketWarning(socket));
                trigger.gameObject.SetActive(true);
                socket.SetActive(false);
                Assert.IsNull(XRCommands.SolidSocketWarning(socket));
            }
            finally { UnityEngine.Object.DestroyImmediate(socket); }
        }
    }
}
