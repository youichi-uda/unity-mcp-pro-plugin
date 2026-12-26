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
        private class Child : Parent { public int life; public readonly int ro; public Dictionary<string, int> map; public List<Vector3> points; [NonSerialized] public int skipped; private int hidden; }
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

        [TestCase(542, false, true)]
        [TestCase(1002, false, true)]
        [TestCase(246, false, false)]
        [TestCase(246, true, true)]
        [TestCase(433, true, false)]
        public void CompileCheck_IgnoresTypesThatAreNotKnownYet(int code, bool complete, bool expected)
            => Assert.AreEqual(expected, BaseCommand.IsOwnError(code, complete));

        [Test]
        public void NodeId_GivesTheSameGuidEveryTime()
        {
            Assert.AreEqual(VisualScriptCommands.GuidOf("start"), VisualScriptCommands.GuidOf("start"));
            Assert.AreNotEqual(VisualScriptCommands.GuidOf("start"), VisualScriptCommands.GuidOf("Start"));
            var guid = Guid.NewGuid();
            Assert.AreEqual(guid, VisualScriptCommands.GuidOf(guid.ToString()));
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
                PackageCommands.ReadPackage(_file, guid => guid == "b2" ? "moved.txt" : "", folder, (path, differs) => seen[path] = differs);
                CollectionAssert.AreEquivalent(new Dictionary<string, bool> { { "same.txt", false }, { "moved.txt", true }, { "new.txt", false } }, seen);
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
