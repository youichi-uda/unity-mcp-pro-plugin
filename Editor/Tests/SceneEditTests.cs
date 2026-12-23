using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace UnityMcpPro.Tests
{
    [TestFixture]
    public class SceneEditTests
    {
        private CommandRouter _router;
        private GameObject _root;

        [SetUp]
        public void SetUp()
        {
            _router = new CommandRouter();
            GameObjectCommands.Register(_router);
            BatchCommands.Register(_router);
            _root = new GameObject("McpSceneEdit");
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(_root);

        private Dictionary<string, object> Run(string method, params object[] keysAndValues)
        {
            var p = new Dictionary<string, object>();
            for (int i = 0; i < keysAndValues.Length; i += 2) p[(string)keysAndValues[i]] = keysAndValues[i + 1];
            return (Dictionary<string, object>)_router.ExecuteDirect(method, p);
        }

        private Transform AddChild(string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(_root.transform, false);
            return child;
        }

        [Test]
        public void Move_FindsTheParentBeforeTheNumbersChange()
        {
            var enemies = Enumerable.Range(0, 3).Select(_ => AddChild("Enemy")).ToArray();
            Run("move_gameobject", "path", "/McpSceneEdit/Enemy[0]", "new_parent", "/McpSceneEdit/Enemy[1]");
            Assert.AreEqual(enemies[1], enemies[0].parent);
        }

        [Test]
        public void Move_IntoItsOwnChild_ChangesNothing()
        {
            var a = AddChild("A");
            var b = new GameObject("B").transform;
            b.SetParent(a, false);
            Assert.Throws<ArgumentException>(() => Run("move_gameobject", "path", "/McpSceneEdit/A", "new_parent", "/McpSceneEdit/A/B"));
            Assert.AreEqual(_root.transform, a.parent);
        }

        [Test]
        public void Rotation_FourNumbersAreAQuaternion_ThreeAreEuler()
        {
            Run("update_component", "path", "/McpSceneEdit", "component", "Transform", "property", "m_LocalRotation",
                "value", new List<object> { 0L, 0L, 1L, 0L });
            Assert.AreEqual(180f, _root.transform.localEulerAngles.z, 0.01f);
            Run("update_component", "path", "/McpSceneEdit", "component", "Transform", "property", "m_LocalRotation",
                "value", new List<object> { 0L, 90L, 0L });
            Assert.AreEqual(90f, _root.transform.localEulerAngles.y, 0.01f);
        }

        [Test]
        public void UpdateComponent_WithoutValue_OrForTheParent_IsRefused()
        {
            Assert.Throws<ArgumentException>(() => Run("update_component", "path", "/McpSceneEdit", "component", "Transform", "property", "m_LocalScale"));
            Assert.Throws<ArgumentException>(() => Run("update_component", "path", "/McpSceneEdit", "component", "Transform", "property", "parent", "value", null));
        }

        [Test]
        public void Batch_StopsWhenAnInnerBatchFails()
        {
            Dictionary<string, object> Command(string method, Dictionary<string, object> p)
                => new Dictionary<string, object> { { "method", method }, { "params", p } };
            var inner = new Dictionary<string, object> { { "commands", new List<object> { Command("no_such_command", new Dictionary<string, object>()) } } };
            var result = Run("batch_execute", "commands", new List<object>
            {
                Command("batch_execute", inner),
                Command("delete_gameobject", new Dictionary<string, object> { { "path", "/McpSceneEdit" } })
            });
            Assert.AreEqual(1, result["failed"]);
            Assert.IsTrue(_root != null);
        }
    }

    /// <summary>Names of the types that generated scripts declare.</summary>
    [TestFixture]
    public class GeneratedTypeNameTests
    {
        private class Names : BaseCommand
        {
            public static string Class(string path) => ClassNameOf(path);
            public static Dictionary<string, string> For(string path, string main, params string[] helpers) => TypeNamesFor(path, main, helpers);
            public static string Rename(string code, Dictionary<string, string> names) => RenameTypes(code, names);
            public static void Refuse(params string[] names) => RefuseTakenTypeNames(names, "Assets/McpNoSuchFile.cs");
        }

        [Test]
        public void DefaultFileName_KeepsTheTypeNames()
        {
            var names = Names.For("Assets/SpawnSystem.cs", "SpawnSystem", "ObjectPool", "IState");
            Assert.IsTrue(names.All(n => n.Key == n.Value));
        }

        [Test]
        public void OtherFileName_RenamesEveryType()
        {
            var names = Names.For("Assets/Wave.cs", "SpawnSystem", "ObjectPool", "IState");
            Assert.AreEqual("class Wave { WaveObjectPool a; IWaveState b; MyObjectPool c; }",
                Names.Rename("class SpawnSystem { ObjectPool a; IState b; MyObjectPool c; }", names));
        }

        [Test]
        public void NamesThatBreakTheCompile_AreRefused()
        {
            foreach (string file in new[] { "My-Health", "2D", "class" })
                Assert.Throws<ArgumentException>(() => Names.Class($"Assets/{file}.cs"));
            Assert.Throws<ArgumentException>(() => Names.Refuse("Rigidbody"));
            Assert.Throws<ArgumentException>(() => Names.Refuse("McpTwice", "McpTwice"));
            Assert.DoesNotThrow(() => Names.Refuse("McpNameNobodyHas"));
        }
    }
}
