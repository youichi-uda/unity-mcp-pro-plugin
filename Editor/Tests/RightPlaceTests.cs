using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityMcpPro.Tests
{
    /// <summary>Tools of the scene, the look and the animation that changed another place, or missed a part that does nothing.</summary>
    [TestFixture]
    public class RightPlaceTests
    {
        private const string Folder = "Assets/McpPlaceTests";
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private CommandRouter _router;
        private GameObject _root;

        [SetUp]
        public void SetUp()
        {
            _router = new CommandRouter();
            SceneViewCommands.Register(_router);
            TerrainCommands.Register(_router);
            ShaderGraphCommands.Register(_router);
            RiggingCommands.Register(_router);
            NavigationCommands.Register(_router);
            PhysicsCommands.Register(_router);
            TwoDCommands.Register(_router);
            MaterialCommands.Register(_router);
            AnimationCommands.Register(_router);
            AnimationExtendedCommands.Register(_router);
            PrefabCommands.Register(_router);
            SceneCommands.Register(_router);
            // Only there with the Timeline package.
            typeof(CommandRouter).Assembly.GetType("UnityMcpPro.TimelineCommands")?.GetMethod("Register").Invoke(null, new object[] { _router });
            AssetDatabase.CreateFolder("Assets", "McpPlaceTests");
            _root = new GameObject("McpPlace");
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

        private static string Warning(Dictionary<string, object> result) => result.TryGetValue("warning", out var w) ? (string)w : "";

        [TestCase("create_prefab", "save_path", ".prefab", "game_object_path", "/McpPlace")]
        [TestCase("create_material", "path", ".mat")]
        [TestCase("create_shader", "path", ".shader")]
        [TestCase("create_animation_clip", "path", ".anim")]
        [TestCase("create_animator_controller", "path", ".controller")]
        [TestCase("create_sprite_atlas", "path", ".spriteatlas", "sources", Folder)]
        [TestCase("set_avatar_mask", "path", ".mask", "body_parts", "Head")]
        [TestCase("create_timeline", "path", ".playable")]
        public void NewFiles_AreInsideAssets_OrNothingIsWritten(string method, string pathName, string extension, string name = null, string value = null)
        {
            if (method == "create_timeline" && typeof(CommandRouter).Assembly.GetType("UnityMcpPro.TimelineCommands") == null) Assert.Ignore("Timeline is not installed");
            object argument = name == "sources" ? new List<object> { value } : name == "body_parts" ? new Dictionary<string, object> { { value, true } } : (object)value;
            Dictionary<string, object> Make(string path) => name == null ? Run(method, pathName, path) : Run(method, pathName, path, name, argument);

            string root = System.IO.Path.GetDirectoryName(Application.dataPath);
            string stray = System.IO.Path.Combine(root, "McpPlaceTests"), above = System.IO.Path.Combine(root, "McpPlaceAbove");
            try
            {
                Make("McpPlaceTests/Sub/New");
                Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(root, Folder + "/Sub/New" + extension)), "not in Assets");
                Assert.IsFalse(System.IO.Directory.Exists(stray), "wrote next to Assets");
                Assert.Throws<ArgumentException>(() => Make("../McpPlaceAbove/New"));
                Assert.IsFalse(System.IO.Directory.Exists(above), "left something next to Assets");
            }
            finally
            {
                if (System.IO.Directory.Exists(stray)) System.IO.Directory.Delete(stray, true);
                if (System.IO.Directory.Exists(above)) System.IO.Directory.Delete(above, true);
            }
        }

        private void Refused(string method, params object[] keysAndValues) => Assert.Throws<ArgumentException>(() => Run(method, keysAndValues));

        private GameObject Child(string name, Transform parent = null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent != null ? parent : _root.transform, false);
            return go;
        }

        private static Type TypeOrIgnore(string name)
        {
            var type = Type.GetType(name);
            if (type == null) Assert.Ignore($"{name} is not installed");
            return type;
        }

        [Test]
        public void SceneView_ChangingTheProjection_KeepsThePosition()
        {
            var view = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView : EditorWindow.GetWindow<SceneView>();
            var (pivot, rotation, size, orthographic) = (view.pivot, view.rotation, view.size, view.orthographic);
            try
            {
                foreach (bool wanted in new[] { true, false })
                {
                    view.orthographic = !wanted;
                    view.camera.orthographic = !wanted;
                    Run("set_scene_view_camera", "orthographic", wanted, "position", "0,0,-10", "rotation", "0,0,0", "size", 5.0);
                    view.camera.orthographic = wanted; // what drawing the view does
                    Assert.AreEqual(-10f, view.pivot.z - view.cameraDistance, 0.01f, $"orthographic {wanted}");
                }
            }
            finally
            {
                view.orthographic = orthographic;
                view.camera.orthographic = orthographic;
                view.LookAtDirect(pivot, rotation, size);
            }
        }

        [Test]
        public void RaisingTheTerrain_StaysAtTheGivenPlace()
        {
            var data = new TerrainData { heightmapResolution = 33 };
            try
            {
                _root.AddComponent<Terrain>().terrainData = data;
                foreach (var (x, y) in new[] { (-100, 16), (16, -100), (40, 40), (-8, -8) })
                    Refused("set_terrain_heightmap", "game_object_path", "/McpPlace", "mode", "raise", "center_x", x, "center_y", y, "radius", 10);
                Assert.AreEqual(0f, data.GetHeights(0, 0, 33, 33).Cast<float>().Sum());

                Run("set_terrain_heightmap", "game_object_path", "/McpPlace", "mode", "raise", "center_x", -2, "center_y", 0, "radius", 5, "strength", 0.5);
                Assert.Greater(data.GetHeight(0, 0), 0f);
                Assert.AreEqual(0f, data.GetHeight(16, 16));
                Run("set_terrain_heightmap", "game_object_path", "/McpPlace", "mode", "raise", "radius", 5, "strength", 0.5);
                Assert.Greater(data.GetHeight(16, 16), 0f);
            }
            finally { UnityEngine.Object.DestroyImmediate(data); }
        }

        private static object Graph(string method, params object[] args)
            => typeof(ShaderGraphCommands).GetMethod(method, Any).Invoke(null, args);

        private string NewGraph()
        {
            if (!UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages().Any(i => i.name == "com.unity.shadergraph"))
                Assert.Ignore("Shader Graph is not installed");
            Run("create_shader_graph", "path", Folder + "/G.shadergraph", "type", "Unlit");
            return Folder + "/G.shadergraph";
        }

        [Test]
        public void GraphTexture_ABuiltInDefault_TakesTheImageOut()
        {
            string graph = NewGraph();
            AssetDatabase.CreateAsset(new Texture2D(4, 4), Folder + "/T.asset");
            string guid = AssetDatabase.AssetPathToGUID(Folder + "/T.asset");
            Run("set_shader_property", "graph_path", graph, "property_name", "Tex", "property_type", "Texture2D", "default_value", Folder + "/T.asset");
            StringAssert.Contains(guid, System.IO.File.ReadAllText(graph));
            Run("set_shader_property", "graph_path", graph, "property_name", "Tex", "property_type", "Texture2D", "default_value", "Black");
            StringAssert.DoesNotContain(guid, System.IO.File.ReadAllText(graph));
        }

        [Test]
        public void GraphProperty_IsConnected_OnlyWhenItReachesAnOutput()
        {
            string path = NewGraph();
            Dictionary<string, object> SetTint() => Run("set_shader_property", "graph_path", path, "property_name", "Tint", "property_type", "Color", "default_value", "1,0,0,1");
            SetTint();
            var graph = Graph("LoadGraph", path);
            var node = Activator.CreateInstance((Type)Graph("SGType", "UnityEditor.ShaderGraph.PropertyNode"), true);
            Graph("Invoke", graph, "AddNode", new[] { node });
            Graph("Set", node, "property", ((IEnumerable)Graph("Get", graph, "properties")).Cast<object>().Single());
            Graph("SaveGraph", path, graph);
            Assert.AreEqual(false, SetTint()["connected"]);

            Run("connect_shader_nodes", "graph_path", path, "from_node", (string)Graph("NodeId", node), "to_node", "BaseColor");
            var result = SetTint();
            Assert.AreEqual(true, result["connected"]);
            Assert.AreEqual("", Warning(result));
        }

        private class OtherPipelineAsset : RenderPipelineAsset
        {
            protected override RenderPipeline CreatePipeline() => null;
        }

        [Test]
        public void Graph_ForAnotherPipeline_IsRefused()
        {
            NewGraph();
            var before = QualitySettings.renderPipeline;
            var other = ScriptableObject.CreateInstance<OtherPipelineAsset>();
            try
            {
                QualitySettings.renderPipeline = other;
                foreach (string type in new[] { "Sprite", "Lit" })
                    Assert.Throws<InvalidOperationException>(() => Run("create_shader_graph", "path", Folder + "/H.shadergraph", "type", type));
                Assert.IsFalse(System.IO.File.Exists(Folder + "/H.shadergraph"));
            }
            finally
            {
                QualitySettings.renderPipeline = before;
                UnityEngine.Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void Rig_WithItsLayerSwitchedOff_Warns()
        {
            var builderType = TypeOrIgnore("UnityEngine.Animations.Rigging.RigBuilder, Unity.Animation.Rigging");
            _root.AddComponent<Animator>();
            Child("Tip", Child("Mid", Child("Upper").transform).transform);
            Child("Aim");
            Dictionary<string, object> Add() => Run("add_rig_constraint", "target", "/McpPlace", "constraint_type", "MultiPosition",
                "constraint_target", "/McpPlace/Upper/Mid/Tip", "source", "/McpPlace/Aim");
            Dictionary<string, object> Ik(string chain) => Run("setup_ik", "target", "/McpPlace", "chain", chain, "tip_bone", "/McpPlace/Upper/Mid/Tip",
                "mid_bone", "/McpPlace/Upper/Mid", "root_bone", "/McpPlace/Upper");
            Assert.AreEqual("", Warning(Add()));
            Assert.AreEqual("", Warning(Ik("A")));

            var layer = ((IList)builderType.GetProperty("layers").GetValue(_root.GetComponent(builderType)))[0];
            layer.GetType().GetProperty("active").SetValue(layer, false);
            StringAssert.Contains("switched off", Warning(Add()));
            StringAssert.Contains("switched off", Warning(Ik("B")));
        }

        [Test]
        public void NavMesh_NamesTheSurfaceThatIsEmpty()
        {
            var type = TypeOrIgnore("Unity.AI.Navigation.NavMeshSurface, Unity.AI.Navigation");
            GameObject.CreatePrimitive(PrimitiveType.Plane).transform.SetParent(_root.transform, false);
            void Surface(string name, int layers) => type.GetProperty("layerMask").SetValue(Child(name).AddComponent(type), (LayerMask)layers);
            Surface("Good", 1);
            Assert.AreEqual("", Warning(Run("bake_navmesh")));
            Surface("Bad", 1 << 30);
            foreach (int run in new[] { 1, 2 })
            {
                var result = Run("bake_navmesh");
                StringAssert.Contains("/McpPlace/Bad", Warning(result), $"run {run}");
                StringAssert.DoesNotContain("/McpPlace/Good", Warning(result), $"run {run}");
                var own = ((List<object>)result["surfaces"]).Cast<Dictionary<string, object>>().ToDictionary(s => (string)s["gameObject"], s => (int)s["triangles"]);
                Assert.Greater(own["/McpPlace/Good"], 0);
                Assert.AreEqual(0, own["/McpPlace/Bad"]);
                Assert.AreEqual(own["/McpPlace/Good"], result["triangles"]);
            }
        }

        [Test]
        public void RigidbodyConstraints_ThatStandForNothing_AreRefused()
        {
            var body = _root.AddComponent<Rigidbody>();
            body.constraints = RigidbodyConstraints.FreezeRotation;
            foreach (string wrong in new[] { "1", "128", "-1" })
                Refused("setup_rigidbody", "game_object_path", "/McpPlace", "constraints", wrong);
            Assert.AreEqual(RigidbodyConstraints.FreezeRotation, body.constraints);
            Run("setup_rigidbody", "game_object_path", "/McpPlace", "constraints", "80");
            Assert.AreEqual((RigidbodyConstraints)80, body.constraints);
            Run("setup_rigidbody", "game_object_path", "/McpPlace", "constraints", "FreezePositionX, FreezeRotationY");
            Assert.AreEqual(RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezeRotationY, body.constraints);
        }

        [Test]
        public void Composite_CountsOnlyTheCollidersOfItsOwnBody()
        {
            Child("Own").AddComponent<Rigidbody2D>();
            Run("add_2d_collider", "target", "/McpPlace/Own", "type", "Box2D", "used_by_composite", true);
            StringAssert.Contains("no shape of its own", Warning(Run("add_2d_collider", "target", "/McpPlace", "type", "Composite2D")));

            Child("Part", Child("Ground").transform);
            Run("add_2d_collider", "target", "/McpPlace/Ground/Part", "type", "Box2D", "used_by_composite", true);
            StringAssert.DoesNotContain("no shape of its own", Warning(Run("add_2d_collider", "target", "/McpPlace/Ground", "type", "Composite2D")));
        }

        [Test]
        public void Shader_IsWrittenWhereUnityLoadsIt()
        {
            var result = Run("create_shader", "path", "McpPlaceTests/Glow.shader");
            Assert.AreEqual(Folder + "/Glow.shader", result["path"]);
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Shader>(Folder + "/Glow.shader"));
            Assert.AreEqual("", Warning(result));
            Assert.AreEqual(Folder + "/Full.shader", Run("create_shader", "path", System.IO.Path.GetFullPath(Folder + "/Full.shader"))["path"]);
            Refused("create_shader", "path", "Q:/Elsewhere/Glow.shader");
            StringAssert.Contains("did not load", Warning(Run("create_shader", "path", Folder + "/Hidden~/Glow.shader")));
        }

        [Test]
        public void ExtraMaterial_AlsoNamesTheEmptySlots()
        {
            Run("create_material", "path", Folder + "/M.mat");
            var mesh = new Mesh { vertices = new Vector3[3], subMeshCount = 3 };
            try
            {
                _root.AddComponent<MeshFilter>().sharedMesh = mesh;
                _root.AddComponent<MeshRenderer>().sharedMaterials = new[] { AssetDatabase.LoadAssetAtPath<Material>(Folder + "/M.mat") };
                string warning = Warning(Run("assign_material", "game_object_path", "/McpPlace", "material_path", Folder + "/M.mat", "slot", 3));
                StringAssert.Contains("extra material", warning);
                StringAssert.Contains("Slots 1 to 2 have no material", warning);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void Timeline_RefusesImpossibleTimes_AndSeesInactiveDirectors()
        {
            TypeOrIgnore("UnityEngine.Timeline.TimelineAsset, Unity.Timeline");
            string path = Folder + "/T.playable";
            Child("Lamp");
            Child("Director");
            Run("create_timeline", "path", path, "target", "/McpPlace/Director");
            Run("add_timeline_track", "timeline_path", path, "track_type", "Activation", "track_name", "On");
            Run("bind_timeline_track", "director_target", "/McpPlace/Director", "timeline_path", path, "track_index", 0, "bind_target", "/McpPlace/Lamp");
            _root.transform.Find("Director").gameObject.SetActive(false);
            var track = (Dictionary<string, object>)((List<object>)Run("get_timeline_info", "timeline_path", path)["tracks"]).Single();
            Assert.AreEqual(true, track["hasBinding"]);
            CollectionAssert.AreEqual(new[] { "/McpPlace/Lamp" }, (List<object>)track["boundTo"]);

            Refused("add_timeline_clip", "timeline_path", path, "track_index", 0, "start_time", -1);
            Refused("add_timeline_clip", "timeline_path", path, "track_index", 0, "duration", 0);
            Assert.AreEqual(2.5, Run("add_timeline_clip", "timeline_path", path, "track_index", 0, "start_time", 0, "duration", 2.5)["duration"]);
        }

        [Test]
        public void ReplacedBlendTree_SaysHowToGetItBack()
        {
            string path = Folder + "/C.controller";
            Run("create_animator_controller", "path", path, "states", new List<object> { "Run" }, "default_state", "Run");
            AssetDatabase.CreateAsset(new AnimationClip(), Folder + "/Walk.anim");
            Run("create_blend_tree", "controller_path", path, "state_name", "Run", "parameter", "Speed");
            Run("set_blend_tree_motion", "controller_path", path, "state_name", "Run", "clip_path", Folder + "/Walk.anim", "threshold", 0);
            Undo.IncrementCurrentGroup();
            string warning = Warning(Run("create_blend_tree", "controller_path", path, "state_name", "Run", "parameter", "Speed"));
            StringAssert.Contains("perform_undo", warning);
            StringAssert.DoesNotContain("set_blend_tree_motion", warning);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            var state = AssetDatabase.LoadAssetAtPath<AnimatorController>(path).layers[0].stateMachine.states[0].state;
            Assert.AreEqual(1, ((BlendTree)state.motion).children.Length);
        }
    }
}
