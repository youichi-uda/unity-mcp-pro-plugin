using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace UnityMcpPro.Tests
{
    /// <summary>Tools that said "done" while the thing looked or moved the same as before.</summary>
    [TestFixture]
    public class LookAndAnimationTests
    {
        private const string Folder = "Assets/McpLookTests";
        private CommandRouter _router;
        private GameObject _root;

        [SetUp]
        public void SetUp()
        {
            _router = new CommandRouter();
            GameObjectCommands.Register(_router);
            AnimationCommands.Register(_router);
            AnimationExtendedCommands.Register(_router);
            ParticleCommands.Register(_router);
            MaterialCommands.Register(_router);
            TerrainCommands.Register(_router);
            AudioCommands.Register(_router);
            InputCommands.Register(_router);
            AssetDatabase.CreateFolder("Assets", "McpLookTests");
            _root = new GameObject("McpLook");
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

        private static Dictionary<string, object> Dict(params object[] keysAndValues)
            => Enumerable.Range(0, keysAndValues.Length / 2).ToDictionary(i => (string)keysAndValues[2 * i], i => keysAndValues[2 * i + 1]);

        private static string Clip(string name)
        {
            AssetDatabase.CreateAsset(new AnimationClip(), $"{Folder}/{name}.anim");
            return $"{Folder}/{name}.anim";
        }

        private AnimatorController Controller()
        {
            Run("create_animator_controller", "path", Folder + "/C.controller", "states", new List<object> { "Idle", "Run" }, "default_state", "Idle");
            return AssetDatabase.LoadAssetAtPath<AnimatorController>(Folder + "/C.controller");
        }

        [Test]
        public void AddState_GivesTheClipToTheStateThatIsThere()
        {
            var controller = Controller();
            var result = Run("add_animator_state", "controller_path", Folder + "/C.controller", "state_name", "Idle", "clip_path", Clip("Idle"));
            Assert.AreEqual(false, result["created"]);
            Assert.AreEqual(2, controller.layers[0].stateMachine.states.Length);
            Assert.IsNotNull(controller.layers[0].stateMachine.defaultState.motion);
        }

        [Test]
        public void SetParameter_Twice_KeepsOne()
        {
            var controller = Controller();
            Run("set_animator_parameter", "controller_path", Folder + "/C.controller", "name", "Speed", "type", "Float");
            Run("set_animator_parameter", "controller_path", Folder + "/C.controller", "name", "Speed", "default_value", 2.5);
            Assert.AreEqual(1, controller.parameters.Length);
            Assert.AreEqual(AnimatorControllerParameterType.Float, controller.parameters[0].type);
            Assert.AreEqual(2.5f, controller.parameters[0].defaultFloat);
        }

        [Test]
        public void Transition_WithABadCondition_IsNotMade()
        {
            var controller = Controller();
            Run("set_animator_parameter", "controller_path", Folder + "/C.controller", "name", "Lives", "type", "Int");
            foreach (var conditions in new[] { Dict("Lives", ">half"), Dict("Life", ">1") })
                Assert.Throws<ArgumentException>(() => Run("add_animator_transition", "controller_path", Folder + "/C.controller",
                    "from_state", "Idle", "to_state", "Run", "conditions", conditions));
            var idle = controller.layers[0].stateMachine.states.First(s => s.state.name == "Idle").state;
            Assert.AreEqual(0, idle.transitions.Length);
            Run("add_animator_transition", "controller_path", Folder + "/C.controller", "from_state", "Idle", "to_state", "Run", "conditions", Dict("Lives", ">=2"));
            Assert.AreEqual(AnimatorConditionMode.Greater, idle.transitions[0].conditions[0].mode);
            Assert.AreEqual(1f, idle.transitions[0].conditions[0].threshold);
        }

        [Test]
        public void Keyframe_AtTheSameTime_IsChanged()
        {
            string path = Clip("Move");
            foreach (double value in new[] { 1.0, 5.0 })
                Run("add_animation_keyframe", "clip_path", path, "property_path", "localPosition.x", "component_type", "Transform", "time", 1.0, "value", value);
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            var curve = AnimationUtility.GetEditorCurve(clip, AnimationUtility.GetCurveBindings(clip).Single());
            Assert.AreEqual(1, curve.length);
            Assert.AreEqual(5f, curve[0].value);
            Assert.Throws<ArgumentException>(() => Run("add_animation_keyframe", "clip_path", path, "property_path", "x", "component_type", "NoSuchThing", "time", 0.0, "value", 1.0));
        }

        [Test]
        public void BlendTree_KeepsTheThresholds_InOrder()
        {
            var controller = Controller();
            Run("create_blend_tree", "controller_path", Folder + "/C.controller", "state_name", "Run", "parameter", "Speed");
            foreach (double threshold in new[] { 6.0, 0.0, 2.0 })
                Run("set_blend_tree_motion", "controller_path", Folder + "/C.controller", "state_name", "Run", "clip_path", Clip("T" + threshold), "threshold", threshold);
            var tree = (BlendTree)controller.layers[0].stateMachine.states.First(s => s.state.name == "Run").state.motion;
            CollectionAssert.AreEqual(new[] { 0f, 2f, 6f }, tree.children.Select(c => c.threshold));
        }

        [Test]
        public void AvatarMask_WithOnlyTrue_Warns()
        {
            Assert.IsTrue(Run("set_avatar_mask", "path", Folder + "/A.mask", "body_parts", Dict("LeftArm", true)).ContainsKey("warning"));
            Assert.IsFalse(Run("set_avatar_mask", "path", Folder + "/B.mask", "body_parts", Dict("Body", false)).ContainsKey("warning"));
        }

        [Test]
        public void Particles_RangesAreRead_AndNothingElseIsDropped()
        {
            var ps = _root.AddComponent<ParticleSystem>();
            Run("set_particle_module", "game_object_path", "/McpLook", "module", "main", "properties", Dict("startLifetime", new List<object> { 1L, 3L }));
            Assert.AreEqual(ParticleSystemCurveMode.TwoConstants, ps.main.startLifetime.mode);
            Assert.AreEqual(3f, ps.main.startLifetime.constantMax);

            Assert.Throws<ArgumentException>(() => Run("set_particle_module", "game_object_path", "/McpLook", "module", "main", "properties", Dict("startSize", 9L, "sizes", 1L)));
            Assert.AreNotEqual(9f, ps.main.startSize.constant);

            Run("set_particle_module", "game_object_path", "/McpLook", "module", "colorOverLifetime", "properties", Dict("start", "1,1,1,1", "end", "1,1,1,0"));
            Assert.AreEqual(0f, ps.colorOverLifetime.color.gradient.Evaluate(1f).a, 0.01f);

            Run("set_particle_module", "game_object_path", "/McpLook", "module", "velocityOverLifetime", "properties", Dict("y", new List<object> { 1L, 2L }));
            Assert.AreEqual(ps.velocityOverLifetime.y.mode, ps.velocityOverLifetime.x.mode);
        }

        [Test]
        public void ParticleSystem_FiresUp_RainFalls()
        {
            foreach (var (preset, y) in new[] { ("fire", 1f), ("rain", -1f) })
            {
                Run("create_particle_system", "name", preset, "preset", preset, "parent", "/McpLook");
                var made = _root.transform.Find(preset);
                Assert.AreEqual(y, made.forward.y, 0.001f);
                Assert.IsNotNull(made.GetComponent<ParticleSystemRenderer>().sharedMaterial);
            }
        }

        [Test]
        public void Material_UnknownNamesAndTextures_AreErrors()
        {
            Run("create_material", "path", Folder + "/M.mat", "properties", Dict("_Color", "Color(1,0,0,1)"));
            var material = AssetDatabase.LoadAssetAtPath<Material>(Folder + "/M.mat");
            Assert.AreEqual(Color.red, material.GetColor(material.HasProperty("_BaseColor") ? "_BaseColor" : "_Color"));
            Assert.Throws<ArgumentException>(() => Run("set_material_property", "path", Folder + "/M.mat", "property", "_Colour", "value", "#ff0000"));
            Assert.Throws<ArgumentException>(() => Run("set_material_property", "path", Folder + "/M.mat", "property", "_MainTex", "value", "Assets/NoSuch.png"));
            var none = Assert.Throws<ArgumentException>(() => Run("create_material", "path", Folder + "/N.mat", "properties", Dict("_Nope", 1L)));
            Assert.That(none.Message, Does.Contain(material.HasProperty("_BaseColor") ? "_BaseColor" : "_Color"));
            var near = Assert.Throws<ArgumentException>(() => Run("create_material", "path", Folder + "/N.mat", "shader", "Standard", "properties", Dict("color", "#FF0000")));
            Assert.That(near.Message, Does.Contain("Did you mean '_Color'?"));
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<Material>(Folder + "/N.mat"));
        }

        [Test]
        public void Trees_StandOnTheGround()
        {
            var data = new TerrainData { heightmapResolution = 33, size = new Vector3(100, 50, 100) };
            var heights = new float[33, 33];
            for (int i = 0; i < 33 * 33; i++) heights[i / 33, i % 33] = 0.5f;
            data.SetHeights(0, 0, heights);
            AssetDatabase.CreateAsset(data, Folder + "/T.asset");
            _root.AddComponent<Terrain>().terrainData = data;
            var tree = GameObject.CreatePrimitive(PrimitiveType.Cube);
            PrefabUtility.SaveAsPrefabAsset(tree, Folder + "/Tree.prefab");
            UnityEngine.Object.DestroyImmediate(tree);
            Run("set_terrain_trees", "game_object_path", "/McpLook", "tree_prefab", Folder + "/Tree.prefab", "count", 3L);
            Assert.AreEqual(3, data.treeInstanceCount);
            foreach (var instance in data.treeInstances) Assert.AreEqual(0.5f, instance.position.y, 0.01f);
        }

        [Test]
        public void AudioListener_SaysWhenNoneWasAdded()
        {
            var ears = new GameObject("Ears");
            ears.transform.SetParent(_root.transform);
            ears.AddComponent<AudioListener>();
            var result = Run("add_audio_listener", "game_object_path", "/McpLook");
            Assert.AreEqual(false, result["success"]);
            Assert.AreEqual(false, result["added"]);
            Assert.IsNull(_root.GetComponent<AudioListener>());
        }

        [Test]
        public void AddGameObject_TakesPositionInEveryForm()
        {
            foreach (var given in new object[] { "1,2,3", new List<object> { 1.0, 2.0, 3.0 }, Dict("x", 1.0, "y", 2.0, "z", 3.0) })
            {
                Run("add_gameobject", "name", "McpPlaced", "properties", Dict("position", given));
                var go = GameObject.Find("McpPlaced");
                try { Assert.AreEqual(new Vector3(1, 2, 3), go.transform.position); }
                finally { UnityEngine.Object.DestroyImmediate(go); }
            }
        }

        [Test]
        public void ACommandThatFails_LeavesNothingBehind()
        {
            NavigationCommands.Register(_router);
            Assert.Throws<ArgumentException>(() => Run("add_navmesh_obstacle", "game_object_path", "/McpLook", "shape", "Box", "carve", "maybe"));
            Assert.IsNull(_root.GetComponent<UnityEngine.AI.NavMeshObstacle>());

            int before = UnityEngine.SceneManagement.SceneManager.GetActiveScene().rootCount;
            Assert.Throws<ArgumentException>(() => Run("add_gameobject", "name", "McpOrphan", "properties", Dict("position", "bad")));
            Assert.AreEqual(before, UnityEngine.SceneManagement.SceneManager.GetActiveScene().rootCount);

            LightingCommands.Register(_router);
            bool fog = RenderSettings.fog;
            Assert.Throws<ArgumentException>(() => Run("set_lighting_settings", "fog_enabled", !fog, "ambient_mode", "NoSuchMode"));
            Assert.AreEqual(fog, RenderSettings.fog);
            Run("set_lighting_settings", "fog_enabled", null);
            Assert.AreEqual(fog, RenderSettings.fog);
            Assert.IsNotNull(_root);
        }

        [Test]
        public void Input_IsRefused_WhenTheGameDoesNotRun()
        {
            Assert.Throws<InvalidOperationException>(() => Run("simulate_key", "key", "W"));
            Assert.Throws<InvalidOperationException>(() => Run("simulate_mouse", "action", "click", "x", 1L, "y", 1L));
            Assert.Throws<ArgumentException>(() => Run("simulate_mouse", "action", "click", "x", 1L));
        }
    }
}
