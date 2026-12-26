using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace UnityMcpPro.Tests
{
    /// <summary>Calls that worked on something else than what was meant, or gave a wrong count.</summary>
    [TestFixture]
    public class RightTargetTests
    {
        private const string Folder = "Assets/_McpRightTarget";
        private CommandRouter _router;
        private GameObject _root;

        [SetUp]
        public void SetUp()
        {
            _router = new CommandRouter();
            GameObjectCommands.Register(_router);
            RuntimeCommands.Register(_router);
            AnalysisCommands.Register(_router);
            ProfilerCommands.Register(_router);
            WatchCommands.Register(_router);
            TestingCommands.Register(_router);
            _root = new GameObject("McpRight");
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(_root);
            AssetDatabase.DeleteAsset(Folder);
        }

        private Dictionary<string, object> Run(string method, params object[] keysAndValues)
        {
            var p = new Dictionary<string, object>();
            for (int i = 0; i < keysAndValues.Length; i += 2) p[(string)keysAndValues[i]] = keysAndValues[i + 1];
            return (Dictionary<string, object>)_router.ExecuteDirect(method, p);
        }

        private static Component Add(GameObject go, string type)
        {
            var found = TypeParser.FindComponentType(type);
            if (found == null) Assert.Ignore($"No {type} in this project");
            return go.AddComponent(found);
        }

        private static GameObject Child(GameObject parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent.transform, false);
            return go;
        }

        [Test]
        public void AddGameObject_ShapeWithASpaceAfterIt()
        {
            Run("add_gameobject", "name", "C", "type", "Cube ", "parent", "/McpRight");
            Assert.IsNotNull(_root.GetComponentInChildren<MeshFilter>());
        }

        [Test]
        public void Move_AtTheTop_KeepsTheOrderItWasGiven()
        {
            var answer = Run("move_gameobject", "path", "/McpRight", "sibling_index", 0);
            Assert.AreEqual(0, _root.transform.GetSiblingIndex());
            Assert.AreEqual(0, answer["siblingIndex"]);
        }

        [Test]
        public void ClickButton_DoesNotTakeTheLabelOfAButtonInside()
        {
            Add(_root, "Canvas");
            var card = Child(_root, "Card");
            var cardButton = Add(card, "Button");
            var buy = Child(card, "Buy");
            Member.Set(Add(buy, "Button"), "interactable", false);
            Member.Set(Add(Child(buy, "Label"), "Text"), "text", "McpBuy");
            int clicks = 0;
            Member.Get(cardButton, "onClick").GetType().GetMethod("AddListener").Invoke(Member.Get(cardButton, "onClick"), new object[] { new UnityEngine.Events.UnityAction(() => clicks++) });
            Assert.Throws<InvalidOperationException>(() => Run("click_button_by_text", "text", "McpBuy"));
            Assert.AreEqual(0, clicks);
            Member.Set(Add(Child(card, "Title"), "Text"), "text", "McpCard");
            Run("click_button_by_text", "text", "McpCard");
            Assert.AreEqual(1, clicks);
        }

        [Test]
        public void RuntimeValue_KeepsKeysWithTheSameText()
        {
            var other = new GameObject("McpRight");
            try
            {
                var map = (Dictionary<string, object>)DebugCommands.RuntimeValue(new Dictionary<GameObject, int> { { _root, 1 }, { other, 2 } });
                CollectionAssert.AreEquivalent(new[] { "1", "2" }, map.Values);
            }
            finally { UnityEngine.Object.DestroyImmediate(other); }
            Assert.AreEqual(3, ((Dictionary<string, object>)DebugCommands.RuntimeValue(new Dictionary<float, string> { { 0.0001f, "a" }, { 0.0002f, "b" }, { 0.0003f, "c" } })).Count);
        }

        [Test]
        public void ResultOf_LongIterator_SaysAtLeast()
        {
            var items = (List<object>)RuntimeCommands.ResultOf(Enumerable.Range(0, 2000).Where(x => true));
            Assert.AreEqual("... at least 951 more", items.Last());
            Assert.AreEqual("... 950 more", ((List<object>)RuntimeCommands.ResultOf(Enumerable.Range(0, 1000).Where(x => true))).Last());
        }

        [Test]
        public void Watch_ThresholdOnAValueThatIsNotThereYet()
        {
            try
            {
                foreach (var property in new[] { "parent", "parent.position" })
                    Assert.Throws<ArgumentException>(() => Run("watch_property", "target", "/McpRight", "component", "Transform", "property", property, "threshold_max", 10, "label", "McpRight"), property);
                Run("watch_property", "target", "/McpRight", "component", "Transform", "property", "parent.position.x", "threshold_max", 10, "label", "McpRight");
                Run("watch_property", "target", "/McpRight", "component", "Transform", "property", "parent.position", "label", "McpRight");
            }
            finally { Run("unwatch_property", "label", "McpRight"); }
        }

        [Test]
        public void RegisteringAgain_DoesNotBringSavedRecordsBack()
        {
            const string watches = "UnityMcpPro.Watches", results = "UnityMcpPro.TestResults";
            string oldWatches = SessionState.GetString(watches, "[]"), oldResults = SessionState.GetString(results, "[]");
            int Watches() => (int)Run("get_watch_values")["watchCount"];
            string Report() => JsonHelper.Serialize(Run("get_test_report"));
            int watchesBefore = Watches();
            string reportBefore = Report();
            try
            {
                SessionState.SetString(watches, "[{\"label\":\"McpOld\",\"target\":\"/X\",\"component\":\"Transform\",\"property\":\"position\",\"violations\":[],\"times\":[],\"values\":[],\"count\":0}]");
                SessionState.SetString(results, "[{\"type\":\"node_state\",\"name\":\"McpOld\",\"passed\":true}]");
                WatchCommands.Register(_router);
                TestingCommands.Register(_router);
                Assert.AreEqual(watchesBefore, Watches());
                Assert.AreEqual(reportBefore, Report());
            }
            finally
            {
                SessionState.SetString(watches, oldWatches);
                SessionState.SetString(results, oldResults);
                Run("unwatch_property", "label", "McpOld");
            }
        }

        [Test]
        public void Profiler_ASecondStart_SwitchesDeepProfilingOff()
        {
            bool before = ProfilerDriver.deepProfiling;
            try
            {
                ProfilerDriver.deepProfiling = false;
                Assert.AreEqual(true, Run("start_profiler_capture", "action", "start", "deep_profile", true)["deep_profile"]);
                Assert.AreEqual(false, Run("start_profiler_capture", "action", "start")["deep_profile"]);
                Assert.IsFalse(ProfilerDriver.deepProfiling);
                // What the user switched on stays on, and the answer says so.
                ProfilerDriver.deepProfiling = true;
                Assert.AreEqual(true, Run("start_profiler_capture", "action", "start")["deep_profile"]);
                Run("start_profiler_capture", "action", "stop");
                Assert.IsTrue(ProfilerDriver.deepProfiling);
            }
            finally
            {
                Run("start_profiler_capture", "action", "stop");
                ProfilerDriver.deepProfiling = before;
            }
        }

        [Test]
        public void UnusedAssets_CountsTheSameAssets()
        {
            AssetDatabase.CreateFolder("Assets", "_McpRightTarget");
            AssetDatabase.CreateFolder(Folder, "Resources");
            for (int i = 0; i < 3; i++) AssetDatabase.CreateAsset(new AnimationClip(), $"{Folder}/Resources/{i}.anim");
            var answer = Run("find_unused_assets");
            Assert.AreEqual(answer["totalAssets"], (int)answer["usedAssets"] + (int)answer["unusedCount"]);
        }

        [Test]
        public void UnusedAssets_FindsAddressableGroupsInAnyFolder()
        {
            var type = TypeCache.GetTypesDerivedFrom<ScriptableObject>().FirstOrDefault(t => t.FullName == "UnityEditor.AddressableAssets.Settings.AddressableAssetGroup");
            if (type == null) Assert.Ignore("Addressables is not installed");
            AssetDatabase.CreateFolder("Assets", "_McpRightTarget");
            AssetDatabase.CreateAsset(new AnimationClip(), Folder + "/Named.anim");
            AssetDatabase.CreateAsset(new AnimationClip(), Folder + "/Loose.anim");
            var group = ScriptableObject.CreateInstance(type);
            var so = new SerializedObject(group);
            var entries = so.FindProperty("m_SerializeEntries");
            entries.arraySize = 1;
            entries.GetArrayElementAtIndex(0).FindPropertyRelative("m_GUID").stringValue = AssetDatabase.AssetPathToGUID(Folder + "/Named.anim");
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.CreateAsset(group, Folder + "/Group.asset");
            AssetDatabase.SaveAssets();

            try
            {
                var unused = UnusedIn(Folder);
                CollectionAssert.DoesNotContain(unused, Folder + "/Named.anim");
                CollectionAssert.DoesNotContain(unused, Folder + "/Group.asset");
                CollectionAssert.Contains(unused, Folder + "/Loose.anim");
            }
            finally
            {
                // Addressables adds a new group to the project's settings by itself. Only deleted, it would stay there as a missing one.
                var settings = type.Assembly.GetType("UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject").GetProperty("Settings").GetValue(null) as UnityEngine.Object;
                if (settings != null) settings.GetType().GetMethod("RemoveGroup", new[] { type }).Invoke(settings, new object[] { group });
                AssetDatabase.SaveAssets();
            }
        }

        private List<string> UnusedIn(string folder)
        {
            var answer = Run("find_unused_assets");
            var all = ((List<object>)answer["unusedAssets"]).Select(a => (string)((Dictionary<string, object>)a)["path"]).ToList();
            if ((bool)answer["capped"] && !all.Any(path => path.StartsWith(folder))) Assert.Ignore("The project has too many unused assets to list these");
            return all.Where(path => path.StartsWith(folder)).ToList();
        }
    }
}
