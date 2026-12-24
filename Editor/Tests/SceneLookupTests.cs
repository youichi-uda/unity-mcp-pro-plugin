using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro.Tests
{
    public class SceneLookupTests
    {
        private GameObject _root;
        private readonly List<GameObject> _enemies = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("McpLookupRoot");
            _enemies.Clear();
            for (int i = 0; i < 3; i++) _enemies.Add(Child(_root, "McpEnemy"));
            Child(_enemies[2], "McpGun");
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(_root);

        private static GameObject Child(GameObject parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform);
            return go;
        }

        private static string PathOf(GameObject go) => new SceneLookup.PathWriter().Of(go);

        [Test]
        public void SharedName_IsRefusedAndNamesEachPath()
        {
            var ex = Assert.Throws<ArgumentException>(() => SceneLookup.Find("/McpLookupRoot/McpEnemy"));
            StringAssert.Contains("matches 3", ex.Message);
            StringAssert.Contains("/McpLookupRoot/McpEnemy[2]", ex.Message);
            Assert.Throws<ArgumentException>(() => SceneLookup.Find("McpEnemy"));
        }

        [Test]
        public void EveryPath_LeadsBackToItsObject()
        {
            foreach (var t in _root.GetComponentsInChildren<Transform>(true))
                Assert.AreSame(t.gameObject, SceneLookup.Find(PathOf(t.gameObject)));
            Assert.AreEqual("/McpLookupRoot/McpEnemy[2]/McpGun", PathOf(_enemies[2].transform.GetChild(0).gameObject));
        }

        [Test]
        public void Inactive_IsFoundByPathAndName()
        {
            _root.SetActive(false);
            Assert.AreSame(_enemies[1], SceneLookup.Find("/McpLookupRoot/McpEnemy[1]"));
            Assert.AreEqual("McpGun", SceneLookup.Find("McpGun").name);
        }

        [Test]
        public void PartialPath_AndMissing()
        {
            Assert.AreEqual("McpGun", SceneLookup.Find("McpEnemy[2]/McpGun").name);
            Assert.Throws<ArgumentException>(() => SceneLookup.Find("/McpEnemy[2]"));
            Assert.Throws<ArgumentException>(() => SceneLookup.Find("McpNothingHere"));
        }
    }

    public class PropertySetterTests
    {
        private GameObject _go;

        [SetUp] public void SetUp() => _go = new GameObject("McpSetter");
        [TearDown] public void TearDown() => UnityEngine.Object.DestroyImmediate(_go);

        private static List<object> List(params object[] items) => new List<object>(items);

        [Test]
        public void PublicAndSerializedNames()
        {
            var rb = _go.AddComponent<Rigidbody>();
            PropertySetter.Set(rb, "mass", 5.0);
            Assert.AreEqual(5f, rb.mass);
            PropertySetter.Set(rb, "m_Mass", 7.0);
            Assert.AreEqual(7f, rb.mass, 1e-4f); // 2022.3 reads back 6.9999995
            PropertySetter.Set(rb, "useGravity", false);
            Assert.IsFalse(rb.useGravity);
            Assert.Throws<ArgumentException>(() => PropertySetter.Set(rb, "weight", 1.0));
        }

        [Test]
        public void SetAll_ReportsWhatIsNotIn()
        {
            var rb = _go.AddComponent<Rigidbody>();
            var answer = new Dictionary<string, object>();
            PropertySetter.SetAll(new[] { rb }, new Dictionary<string, object> { { "mass", 3.0 }, { "weight", 1.0 } }, answer);
            Assert.AreEqual(3f, rb.mass);
            CollectionAssert.AreEqual(new[] { "mass" }, (List<string>)answer["properties_set"]);
            CollectionAssert.AreEquivalent(new[] { "weight" }, ((Dictionary<string, object>)answer["properties_failed"]).Keys);
            StringAssert.Contains("weight", (string)answer["warning"]);
        }

        [Test]
        public void SceneReference_ByObjectName()
        {
            var joint = _go.AddComponent<FixedJoint>();
            var other = new GameObject("McpOther");
            try
            {
                Assert.Throws<ArgumentException>(() => PropertySetter.Set(joint, "m_ConnectedBody", "McpOther"));
                var body = other.AddComponent<Rigidbody>();
                PropertySetter.Set(joint, "m_ConnectedBody", "McpOther");
                Assert.AreSame(body, joint.connectedBody);
                PropertySetter.Set(joint, "m_ConnectedBody", null);
                Assert.IsNull(joint.connectedBody);
            }
            finally { UnityEngine.Object.DestroyImmediate(other); }
        }

        [Test]
        public void LayerMaskEnumAndList()
        {
            var cam = _go.AddComponent<Camera>();
            PropertySetter.Set(cam, "m_CullingMask", "Default, UI");
            Assert.AreEqual(LayerMask.GetMask("Default", "UI"), cam.cullingMask);
            Assert.Throws<ArgumentException>(() => PropertySetter.Set(cam, "m_CullingMask", "NoSuchLayer"));

            PropertySetter.Set(cam, "clearFlags", "Depth");
            Assert.AreEqual(CameraClearFlags.Depth, cam.clearFlags);
            Assert.Throws<ArgumentException>(() => PropertySetter.Set(cam, "clearFlags", "Nope"));

            var mr = _go.AddComponent<MeshRenderer>();
            PropertySetter.Set(mr, "m_Materials", List(null, null, null));
            Assert.AreEqual(3, new SerializedObject(mr).FindProperty("m_Materials").arraySize);
            Assert.Throws<ArgumentException>(() => PropertySetter.Set(mr, "m_Materials", "Assets/None.mat"));
        }

        [Test]
        public void Vector_FromTextListAndObject()
        {
            var box = _go.AddComponent<BoxCollider>();
            PropertySetter.Set(box, "m_Size", "1,2,3");
            Assert.AreEqual(new Vector3(1, 2, 3), box.size);
            PropertySetter.Set(box, "size", List(4.0, 5.0, 6.0));
            Assert.AreEqual(new Vector3(4, 5, 6), box.size);
            PropertySetter.Set(box, "m_Size", new Dictionary<string, object> { { "x", 7.0 }, { "y", 8.0 }, { "z", 9.0 } });
            Assert.AreEqual(new Vector3(7, 8, 9), box.size);
        }
    }

    public class UndoStepTests
    {
        [Test]
        public void EachCommand_IsOneUndoStep()
        {
            var router = new CommandRouter();
            GameObjectCommands.Register(router);
            UndoCommands.Register(router);
            void Run(string method, Dictionary<string, object> p)
                => router.Dispatch(new JsonRpcRequest { id = "1", method = method, @params = p }, _ => { });

            for (int i = 0; i < 3; i++)
                Run("add_gameobject", new Dictionary<string, object> { { "name", "McpUndo" + i } });
            Run("perform_undo", new Dictionary<string, object>());

            Assert.IsNull(GameObject.Find("McpUndo2"));
            Assert.IsNotNull(GameObject.Find("McpUndo1"));
            Run("perform_undo", new Dictionary<string, object> { { "count", 2.0 } });
            Assert.IsNull(GameObject.Find("McpUndo0"));
        }

        [Test]
        public void FailedBatch_KeepsTheEditBeforeIt()
        {
            var router = new CommandRouter();
            GameObjectCommands.Register(router);
            BatchCommands.Register(router);
            var before = new GameObject("McpBefore");
            Undo.RegisterCreatedObjectUndo(before, "by hand");
            try
            {
                var answer = (Dictionary<string, object>)router.ExecuteDirect("batch_execute", new Dictionary<string, object>
                {
                    { "commands", new List<object>
                        {
                            Command("add_gameobject", "name", "McpInBatch"),
                            Command("delete_gameobject", "path", "McpNothingHere"),
                        } }
                });
                Assert.AreEqual(true, answer["rolledBack"]);
                Assert.IsNull(GameObject.Find("McpInBatch"));
                Assert.IsNotNull(GameObject.Find("McpBefore"));
            }
            finally { if (before != null) UnityEngine.Object.DestroyImmediate(before); }
        }

        private static Dictionary<string, object> Command(string method, string key, string value) => new Dictionary<string, object>
        {
            { "method", method },
            { "params", new Dictionary<string, object> { { key, value } } }
        };
    }
}
