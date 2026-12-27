using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace UnityMcpPro.Tests
{
    /// <summary>Calls that used to answer "success" without doing what was asked.</summary>
    [TestFixture]
    public class HonestAnswersTests
    {
        private CommandRouter _router;
        private GameObject _root;
        private string _file;

        [SetUp]
        public void SetUp()
        {
            _router = new CommandRouter();
            GameObjectCommands.Register(_router);
            BatchCommands.Register(_router);
            ScriptCommands.Register(_router);
            DebugCommands.Register(_router);
            _root = new GameObject("McpHonest");
            _file = Path.Combine(Path.GetTempPath(), "mcp-test-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(_root);
            File.Delete(_file);
        }

        private Dictionary<string, object> Run(string method, params object[] keysAndValues)
        {
            var p = new Dictionary<string, object>();
            for (int i = 0; i < keysAndValues.Length; i += 2) p[(string)keysAndValues[i]] = keysAndValues[i + 1];
            return (Dictionary<string, object>)_router.ExecuteDirect(method, p);
        }

        [TestCase("Point Light", LightType.Point)]
        [TestCase("SpotLight", LightType.Spot)]
        [TestCase("directional_light", LightType.Directional)]
        public void AddGameObject_MakesTheLight(string type, LightType expected)
        {
            Run("add_gameobject", "name", "L", "type", type, "parent", "/McpHonest");
            Assert.AreEqual(expected, _root.GetComponentInChildren<Light>().type);
        }

        [Test]
        public void AddGameObject_TakesAComponent_AndRefusesWhatItDoesNotKnow()
        {
            Run("add_gameobject", "name", "C", "type", "Camera", "parent", "/McpHonest");
            Assert.IsNotNull(_root.GetComponentInChildren<Camera>());
            int before = _root.transform.childCount;
            foreach (var type in new[] { "Nonsense", "Button", "Canvas" })
                Assert.Throws<ArgumentException>(() => Run("add_gameobject", "name", "N", "type", type, "parent", "/McpHonest"), type);
            Assert.AreEqual(before, _root.transform.childCount);
        }

        [Test]
        public void Find_ByTag_AlsoInactive_AndSaysWhatIsLeftOut()
        {
            for (int i = 0; i < 3; i++)
            {
                var child = new GameObject("McpTagged") { tag = "Finish" };
                child.transform.SetParent(_root.transform);
                child.SetActive(i > 0);
            }
            Assert.AreEqual(3, Run("find_gameobjects", "tag", "Finish", "query", "McpTagged", "include_inactive", true)["count"]);
            Assert.AreEqual(2, Run("find_gameobjects", "tag", "Finish", "query", "McpTagged")["count"]);
            var cut = Run("find_gameobjects", "query", "McpTagged", "include_inactive", true, "max_results", 2);
            Assert.AreEqual(2, cut["count"]);
            Assert.AreEqual(3, cut["total"]);
            Assert.IsTrue(cut.ContainsKey("warning"));
        }

        [Test]
        public void SetStatic_UnknownFlag_ChangesNothing()
        {
            Run("batch_set_static", "game_object_paths", new List<object> { "/McpHonest" }, "static_flags", new List<object> { "BatchingStatic" });
            Assert.Throws<ArgumentException>(() => Run("batch_set_static", "game_object_paths", new List<object> { "/McpHonest" }, "static_flags", new List<object> { "BatchStatic" }));
            Assert.AreEqual(UnityEditor.StaticEditorFlags.BatchingStatic, UnityEditor.GameObjectUtility.GetStaticEditorFlags(_root));
        }



        [Test]
        public void RuntimeValue_ShowsWhatIsInLists()
        {
            CollectionAssert.AreEqual(new[] { "1", "2" }, (List<object>)DebugCommands.RuntimeValue(new[] { 1, 2 }));
            var map = (Dictionary<string, object>)DebugCommands.RuntimeValue(new Dictionary<string, List<int>> { { "a", new List<int> { 7 } } });
            CollectionAssert.AreEqual(new[] { "7" }, (List<object>)map["a"]);
            Assert.AreEqual(51, ((List<object>)DebugCommands.RuntimeValue(new int[60])).Count);
            Assert.AreEqual("Transform(McpHonest)", DebugCommands.RuntimeValue(_root.transform));
            Assert.AreEqual("text", DebugCommands.RuntimeValue("text"));
        }

        [Test]
        public void ResultOf_ShowsTheItems()
        {
            CollectionAssert.AreEqual(new[] { "2", "4" }, (List<object>)RuntimeCommands.ResultOf(new[] { 1, 2 }.Select(i => i * 2)));
            Assert.AreEqual(1, ((List<object>)RuntimeCommands.ResultOf(new HashSet<string> { "a" })).Count);
            Assert.AreEqual("abc", RuntimeCommands.ResultOf("abc"));
            Assert.AreEqual("5", RuntimeCommands.ResultOf(5));
            Assert.AreEqual(_root.transform.ToString(), RuntimeCommands.ResultOf(_root.transform));
            Assert.IsNull(RuntimeCommands.ResultOf(null));
        }

        private static IEnumerable<Encoding> Encodings()
        {
            yield return new UTF8Encoding(false);
            yield return new UTF8Encoding(true);
            yield return new UnicodeEncoding(false, true);
            yield return Encoding.GetEncoding(28591);
        }

        [TestCaseSource(nameof(Encodings))]
        public void ReadText_WritesBackTheSameBytes(Encoding encoding)
        {
            File.WriteAllText(_file, "// caf\u00e9\r\nint a;", encoding);
            var bytes = File.ReadAllBytes(_file);
            string text = ScriptCommands.ReadText(_file, out var found);
            StringAssert.Contains("int a;", text);
            File.WriteAllText(_file, text, found);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(_file));
        }

        [TestCase("2D Tool", "_2DTool")]
        [TestCase("Level-Editor & Co", "LevelEditorCo")]
        [TestCase("!?", "Tool")]
        public void NameFromTitle_IsAnIdentifier(string title, string expected) => Assert.AreEqual(expected, BaseCommand.NameFromTitle(title));

        [Test]
        public void TextCode_EscapesQuotesAndLines() => Assert.AreEqual("\"Say \\\"hi\\\" \\\\ \\n\"", BaseCommand.TextCode("Say \"hi\" \\ \n"));

        [Test]
        public void ColorCode_NamesHexAndNumbers()
        {
            Assert.AreEqual("Color.green", BaseCommand.ColorCode(BaseCommand.ParseNamedColor("Green")));
            Assert.AreEqual("new Color(1f, 0f, 0.5f, 1f)", BaseCommand.ColorCode(BaseCommand.ParseNamedColor("1,0,0.5")));
            Assert.AreEqual(1f, BaseCommand.ParseNamedColor("orange").r);
            Assert.Throws<ArgumentException>(() => BaseCommand.ParseNamedColor("no such color"));
            foreach (var color in typeof(Color).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Where(c => c.PropertyType == typeof(Color)))
                Assert.AreEqual(color.GetValue(null), BaseCommand.ParseNamedColor(color.Name), color.Name);
        }

        [TestCase("float", "0.5f", " = 0.5f")]
        [TestCase("float", "2", " = 2f")]
        [TestCase("bool", "True", " = true")]
        [TestCase("Vector3", "1,2,3", " = new Vector3(1f, 2f, 3f)")]
        [TestCase("Color", "red", " = Color.red")]
        [TestCase("string", "a\"b", " = \"a\\\"b\"")]
        [TestCase("GameObject", "", "")]
        public void WizardDefault_IsCode(string type, string value, string expected)
            => Assert.AreEqual(expected, CustomEditorCommands.GetDefaultValueString("f", type, value));

        [Test]
        public void WizardDefault_ThatDoesNotFit_IsAnError()
            => Assert.Throws<ArgumentException>(() => CustomEditorCommands.GetDefaultValueString("f", "int", "many"));

#pragma warning disable CS0169, CS0649
        private class Parent : MonoBehaviour { [SerializeField] private int secret; public Action OnDied; }
        private class Child : Parent { public int life; public readonly int ro; public Dictionary<string, int> map; public List<Vector3> points; public List<List<int>> grid; public List<int>[] rows; [NonSerialized] public int skipped; private int hidden; }
#pragma warning restore CS0169, CS0649

        [Test]
        public void SerializedFields_AreThoseUnitySaves()
            => CollectionAssert.AreEqual(new[] { "secret", "life", "points" }, CustomEditorCommands.SerializedFields(typeof(Child)).Select(f => f.Name));

        [Test]
        public void CompileCheck_FindsAMemberNamedLikeItsClass()
        {
            var errors = RuntimeCommands.FindCompileErrors(new[] { "public class TakeDamage : UnityEngine.MonoBehaviour { public void TakeDamage(float a) { } }" });
            if (errors == null) Assert.Ignore("No compiler was found in this editor");
            Assert.IsTrue(errors.Any(e => e.StartsWith("CS0542")), string.Join(" | ", errors));
            CollectionAssert.IsEmpty(RuntimeCommands.FindCompileErrors(new[] { "public class McpA : UnityEngine.MonoBehaviour { McpB b; }", "public class McpB { }" }));
        }

        [TestCase("CS0542: 'Waits': member names cannot be the same as their enclosing type", true)]
        [TestCase("CS1002: ; expected", true)]
        [TestCase("CS0246: The type or namespace name 'Waits' could not be found", false)]
        [TestCase("CS0246: The type or namespace name 'Other' could not be found", true)]
        [TestCase("CS0400: The type or namespace name 'Other' could not be found in the global namespace", true)]
        [TestCase("CS0234: The type or namespace name 'InputSystem' does not exist in the namespace 'UnityEngine'", true)]
        [TestCase("CS1503: Argument 1: cannot convert from 'int' to 'string'", false)]
        [TestCase("CS0433: The type 'A' exists in both 'B' and 'C'", false)]
        public void CompileCheck_IgnoresTypesThatAreNotKnownYet(string error, bool expected)
            => Assert.AreEqual(expected, BaseCommand.IsOwnError(error, new[] { "class A { Waits w; }" }, new[] { "Waits" }));

        [Test]
        public void NodeId_GivesTheSameGuidEveryTime()
        {
            Assert.AreEqual(VisualScriptCommands.GuidOf("start"), VisualScriptCommands.GuidOf("start"));
            Assert.AreNotEqual(VisualScriptCommands.GuidOf("start"), VisualScriptCommands.GuidOf("Start"));
            var guid = Guid.NewGuid();
            Assert.AreEqual(guid, VisualScriptCommands.GuidOf(guid.ToString()));
        }

        [TestCase("Editor/Tool", "Assets/Editor/Tool.cs")]
        [TestCase("Assets/Tool.cs", "Assets/Tool.cs")]
        [TestCase("/Tool.cs", "Assets/Tool.cs")]
        public void AssetPathOf_IsInsideAssets(string path, string expected)
        {
            Assert.AreEqual(expected, BaseCommand.AssetPathOf(path, ".cs"));
            Assert.AreEqual(expected, BaseCommand.AssetPathOf(Path.Combine(Path.GetDirectoryName(Application.dataPath), expected), ".cs"));
            Assert.Throws<ArgumentException>(() => BaseCommand.AssetPathOf("Packages/com.no.such/Tool.cs", ".cs"));
            Assert.Throws<ArgumentException>(() => BaseCommand.AssetPathOf("Q:/Other/Tool.cs", ".cs"));
        }

        private static void WritePackage(string file, params (string name, string content)[] entries)
        {
            using (var gzip = new GZipStream(File.Create(file), CompressionMode.Compress))
            {
                foreach (var (name, content) in entries)
                {
                    var header = new byte[512];
                    var data = Encoding.UTF8.GetBytes(content);
                    Encoding.ASCII.GetBytes(name).CopyTo(header, 0);
                    Encoding.ASCII.GetBytes(Convert.ToString(data.Length, 8).PadLeft(11, '0')).CopyTo(header, 124);
                    gzip.Write(header, 0, 512);
                    gzip.Write(data, 0, data.Length);
                    gzip.Write(new byte[512], 0, (512 - data.Length % 512) % 512);
                }
                gzip.Write(new byte[1024], 0, 1024);
            }
        }

        [Test]
        public void ReadPackage_FindsFilesWithOtherContent()
        {
            string folder = _file + "-project";
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "same.txt"), "one");
                File.WriteAllText(Path.Combine(folder, "moved.txt"), "mine");
                WritePackage(_file, ("a1/asset", "one"), ("a1/pathname", "same.txt\n00"), ("./b2/pathname", "old.txt"), ("./b2/asset", "theirs"), ("c3/pathname", "new.txt"), ("c3/asset", "x"));
                var seen = new Dictionary<string, bool>();
                PackageCommands.ReadPackage(_file, guid => guid == "b2" ? "moved.txt" : "", folder, (path, differs, settings) => seen[path] = differs);
                CollectionAssert.AreEquivalent(new Dictionary<string, bool> { { "same.txt", false }, { "moved.txt", true }, { "new.txt", false } }, seen);
            }
            finally { Directory.Delete(folder, true); }
        }

        [Test]
        public void ReadPackage_FindsOtherImportSettings_AndEmptyFiles()
        {
            string folder = _file + "-project";
            Directory.CreateDirectory(folder);
            try
            {
                foreach (string name in new[] { "same", "set", "filled" }) File.WriteAllText(Path.Combine(folder, name), name == "filled" ? "mine" : "x");
                File.WriteAllText(Path.Combine(folder, "same.meta"), "guid: 1\r\nwrap: 0\r\n");
                File.WriteAllText(Path.Combine(folder, "set.meta"), "guid: b\nwrap: 1\n");
                WritePackage(_file, ("a/asset", "x"), ("a/asset.meta", "guid: a\nwrap: 0\n"), ("a/pathname", "same"),
                    ("b/asset", "x"), ("b/asset.meta", "guid: b\nwrap: 0\n"), ("b/pathname", "set"), ("c/asset", ""), ("c/pathname", "filled"));
                var seen = new Dictionary<string, string>();
                PackageCommands.ReadPackage(_file, guid => "", folder, (path, differs, settings) => seen[path] = $"{differs} {settings}");
                CollectionAssert.AreEquivalent(new Dictionary<string, string> { { "same", "False False" }, { "set", "False True" }, { "filled", "True False" } }, seen);
            }
            finally { Directory.Delete(folder, true); }
        }

        [Test]
        public void ReadPackage_CutInAHeader_IsDamaged()
        {
            WritePackage(_file, ("a/pathname", "one.txt"));
            byte[] whole;
            using (var gzip = new GZipStream(File.OpenRead(_file), CompressionMode.Decompress))
            using (var memory = new MemoryStream())
            {
                gzip.CopyTo(memory);
                whole = memory.ToArray();
            }
            whole[1024] = (byte)'b';
            using (var gzip = new GZipStream(File.Create(_file), CompressionMode.Compress)) gzip.Write(whole, 0, 1100);
            Assert.Throws<InvalidDataException>(() => PackageCommands.ReadPackage(_file, guid => "", Path.GetTempPath(), (path, differs, settings) => { }));
        }

        [TestCase("Standalone, Android", false)]
        [TestCase("7", false)]
        [TestCase("Nonsense", false)]
        [TestCase(" android ", true)]
        public void PlatformName_IsOneName(string name, bool expected)
            => Assert.AreEqual(expected, BuildCommands.TryReadName<UnityEditor.BuildTargetGroup>(name, out _));

        [Test]
        public void PackedWith_StopsAtAddressableAssets()
        {
            var needs = new Dictionary<string, string[]>
            {
                { "a.prefab", new[] { "shared.mat", "own.png", "both.mesh", "Code.cs" } }, { "b.prefab", new[] { "shared.mat", "both.mesh" } },
                { "shared.mat", new[] { "tex.png" } }, { "both.mesh", new[] { "deep.asset" } }, { "deep.asset", new[] { "both.mesh" } }
            };
            var packed = AddressableCommands.PackedWith(new Dictionary<string, HashSet<string>>
            {
                { "A", new HashSet<string> { "a.prefab" } }, { "B", new HashSet<string> { "b.prefab" } }, { "C", new HashSet<string> { "shared.mat" } }
            }, path => needs.TryGetValue(path, out var direct) ? direct : new string[0]);
            CollectionAssert.AreEquivalent(new[] { "own.png:A", "both.mesh:A,B", "deep.asset:A,B", "tex.png:C" }, packed.Select(d => d.Key + ":" + string.Join(",", d.Value.OrderBy(g => g))));
        }

        [Test]
        public void FilesOfFolder_LeavesOutWhatHasItsOwnEntry()
            => CollectionAssert.AreEqual(new[] { "A/F/1", "A/F/S2/3" }, AddressableCommands.FilesOfFolder("A/F", new[] { "A/F/1", "A/F/2", "A/F/S/3", "A/F/S2/3" }, new HashSet<string> { "A/F", "A/F/2", "A/F/S", "A/F2" }));

        [TestCase("string", true)]
        [TestCase("System.String", true)]
        [TestCase("global::System.String", true)]
        [TestCase("string?", true)]
        [TestCase("System.String ?", true)]
        [TestCase("FixedString64Bytes", false)]
        [TestCase("Game.String", false)]
        public void NetworkVariable_TextTypes(string type, bool expected) => Assert.AreEqual(expected, NetcodeCommands.IsText(type));

        [Test]
        public void SocketWarning_OnlyWithoutATrigger()
        {
            var box = _root.AddComponent<BoxCollider>();
            StringAssert.Contains("solid", XRCommands.SolidSocketWarning(_root));
            box.isTrigger = true;
            Assert.IsNull(XRCommands.SolidSocketWarning(_root));
        }

        [Test]
        public void SystemGroup_HasToExist()
        {
            Assert.AreEqual("global::UnityEngine.BoxCollider", ECSCommands.ResolveGroup("BoxCollider", typeof(Collider)));
            Assert.AreEqual("global::UnityEngine.BoxCollider", ECSCommands.ResolveGroup("UnityEngine.BoxCollider", typeof(Collider)));
            Assert.Throws<ArgumentException>(() => ECSCommands.ResolveGroup("BoxColider", typeof(Collider)));
            Assert.Throws<ArgumentException>(() => ECSCommands.ResolveGroup("Camera", typeof(Collider)));
        }

        [TestCase("{ \"includePlatforms\": [ \"Editor\" ] }", true)]
        [TestCase("{ \"includePlatforms\": [\"Editor\", \"Android\"] }", false)]
        [TestCase("{ \"includePlatforms\": [], \"defineConstraints\": [ \"A\", \"UNITY_INCLUDE_TESTS\" ] }", true)]
        [TestCase("{ \"name\": \"Editor\" }", false)]
        public void EditorOnly_GoesByTheDefinition(string definition, bool expected) => Assert.AreEqual(expected, BaseCommand.IsEditorOnly(definition));

        [Test]
        public void CompileCheck_UsesTheReferencesOfTheAssembly()
        {
            string code = "public class McpA : UnityEngine.MonoBehaviour { void Start() { UnityMcpPro.Tests.HonestAnswersTests t = null; UnityMcpPro.BaseCommand.TextCode(null); } }";
            var assemblies = UnityEditor.Compilation.CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.Editor);
            var errors = RuntimeCommands.FindCompileErrors(new[] { code }, assemblies.First(a => a.name == "com.unity-mcp-pro.editor.tests"));
            if (errors == null) Assert.Ignore("No compiler was found in this editor");
            CollectionAssert.IsEmpty(errors);
            errors = RuntimeCommands.FindCompileErrors(new[] { code }, assemblies.First(a => a.name == "com.unity-mcp-pro.editor"));
            Assert.IsTrue(errors.All(e => e.Contains("Tests")) && errors.Count > 0, string.Join(" | ", errors));
        }

        [Test]
        public void EditScript_SaysWhatDidNotChange()
        {
            object Swap(params string[] texts) => Enumerable.Range(0, texts.Length / 2)
                .Select(i => (object)new Dictionary<string, object> { { "search", texts[i * 2] }, { "replace", texts[i * 2 + 1] } }).ToList();
            File.WriteAllText(_file, "one two");
            Assert.Throws<ArgumentException>(() => Run("edit_script", "path", _file, "replacements", Swap("one", "one", "nope", "x")));
            var result = Run("edit_script", "path", _file, "replacements", Swap("one", "1", "nope", "x", "two", "two"));
            Assert.AreEqual("1 two", File.ReadAllText(_file));
            Assert.AreEqual(1, result["replacements_made"]);
            Assert.AreEqual(1, result["places_changed"]);
            CollectionAssert.AreEqual(new object[] { 2 }, (List<object>)result["not_found"]);
            StringAssert.Contains("number 3", (string)result["warning"]);
        }
    }
}
