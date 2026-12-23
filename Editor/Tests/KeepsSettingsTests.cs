using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace UnityMcpPro.Tests
{
    /// <summary>A call changes what it was given and leaves the rest of the object alone.</summary>
    [TestFixture]
    public class KeepsSettingsTests
    {
        private CommandRouter _router;
        private GameObject _go;

        [SetUp]
        public void SetUp()
        {
            _router = new CommandRouter();
            TwoDCommands.Register(_router);
            OptimizationCommands.Register(_router);
            _go = new GameObject("McpKeepsSettings");
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(_go);

        private Dictionary<string, object> Run(string method, params object[] keysAndValues)
        {
            var p = new Dictionary<string, object> { { "target", _go.name } };
            for (int i = 0; i < keysAndValues.Length; i += 2) p[(string)keysAndValues[i]] = keysAndValues[i + 1];
            return (Dictionary<string, object>)_router.ExecuteDirect(method, p);
        }

        [Test]
        public void Setup2DPhysics_ChangesOnlyWhatIsGiven()
        {
            var rb = _go.AddComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.gravityScale = 3f;
            rb.constraints = RigidbodyConstraints2D.FreezeAll;

            Run("setup_2d_physics", "mass", 2.0);
            Assert.AreEqual(2f, rb.mass);
            Assert.AreEqual(3f, rb.gravityScale);
            Assert.AreEqual(RigidbodyType2D.Kinematic, rb.bodyType);
            Assert.AreEqual(RigidbodyConstraints2D.FreezeAll, rb.constraints);

            Run("setup_2d_physics", "freeze_rotation", false);
            Assert.AreEqual(RigidbodyConstraints2D.FreezePosition, rb.constraints);
        }

        [Test]
        public void Setup2DPhysics_WrongName_ChangesNothing()
        {
            Assert.Throws<ArgumentException>(() => Run("setup_2d_physics", "body_type", "Fixed"));
            Assert.IsNull(_go.GetComponent<Rigidbody2D>());
        }

        private Renderer AddChild(string name)
        {
            var child = GameObject.CreatePrimitive(PrimitiveType.Cube);
            child.name = name;
            child.transform.SetParent(_go.transform);
            return child.GetComponent<Renderer>();
        }

        [Test]
        public void LodGroup_NoLevelIsEmpty()
        {
            var cube = AddChild("Cube");
            Run("generate_lod_group");
            var lods = _go.GetComponent<LODGroup>().GetLODs();
            Assert.AreEqual(3, lods.Length);
            Assert.IsTrue(lods.All(l => l.renderers.SequenceEqual(new[] { cube })));
            Assert.Less(lods.Last().screenRelativeTransitionHeight, 0.02f);
        }

        [Test]
        public void LodGroup_UsesTheNames_AndKeepsAnAssignedGroup()
        {
            var high = AddChild("Tree_LOD0");
            var low = AddChild("Tree_LOD1");
            Run("generate_lod_group");
            var group = _go.GetComponent<LODGroup>();
            Assert.AreEqual(2, group.GetLODs().Length);
            Assert.AreSame(high, group.GetLODs()[0].renderers.Single());
            Assert.AreSame(low, group.GetLODs()[1].renderers.Single());

            Assert.Throws<InvalidOperationException>(() => Run("generate_lod_group"));
            Run("generate_lod_group", "transitions", new List<object> { 0.4, 0.1 });
            Assert.AreEqual(0.4f, group.GetLODs()[0].screenRelativeTransitionHeight, 0.001f);
            Assert.AreSame(low, group.GetLODs()[1].renderers.Single());
        }

        [Test]
        public void LodGroup_TransitionsMustGetSmaller()
        {
            AddChild("Cube");
            Assert.Throws<ArgumentException>(() => Run("generate_lod_group", "transitions", new List<object> { 0.3, 0.6 }));
        }
    }
}
