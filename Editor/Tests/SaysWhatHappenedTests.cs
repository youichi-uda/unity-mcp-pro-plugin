using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityMcpPro.Tests
{
    /// <summary>Tools that said "done" while nothing, or something else, had happened.</summary>
    [TestFixture]
    public class SaysWhatHappenedTests
    {
        private const string Folder = "Assets/McpSaysTests";
        private CommandRouter _router;
        private GameObject _root;

        [SetUp]
        public void SetUp()
        {
            _router = new CommandRouter();
            MaterialCommands.Register(_router);
            PhysicsCommands.Register(_router);
            LightingCommands.Register(_router);
            EnvironmentCommands.Register(_router);
            AnimationCommands.Register(_router);
            AnimationExtendedCommands.Register(_router);
            TerrainCommands.Register(_router);
            TwoDCommands.Register(_router);
            ScreenshotCommands.Register(_router);
            AssetDatabase.CreateFolder("Assets", "McpSaysTests");
            _root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _root.name = "McpSays";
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

        private static string Warning(Dictionary<string, object> result) => result.TryGetValue("warning", out var w) ? (string)w : null;

        private void Refused(string method, params object[] keysAndValues) => Assert.Throws<ArgumentException>(() => Run(method, keysAndValues));

        [Test]
        public void AssignMaterial_LeavesNoEmptySlots()
        {
            Run("create_material", "path", Folder + "/M.mat");
            var renderer = _root.GetComponent<Renderer>();
            Refused("assign_material", "game_object_path", "/McpSays", "material_path", Folder + "/M.mat", "slot", 3L);
            Assert.AreEqual(1, renderer.sharedMaterials.Length);
            Assert.IsNull(Warning(Run("assign_material", "game_object_path", "/McpSays", "material_path", Folder + "/M.mat")));
            Assert.IsNotNull(Warning(Run("assign_material", "game_object_path", "/McpSays", "material_path", Folder + "/M.mat", "slot", 1L)));
            Assert.IsFalse(renderer.sharedMaterials.Any(m => m == null));
        }

        [Test]
        public void MaterialValues_TurnTheirKeywordsOn()
        {
            Run("create_material", "path", Folder + "/M.mat", "properties", new Dictionary<string, object> { { "_EmissionColor", "Color(1,1,0,1)" } });
            var material = AssetDatabase.LoadAssetAtPath<Material>(Folder + "/M.mat");
            Assert.IsTrue(material.IsKeywordEnabled("_EMISSION"));
            Assert.AreEqual(MaterialGlobalIlluminationFlags.None, material.globalIlluminationFlags & MaterialGlobalIlluminationFlags.EmissiveIsBlack);
        }

        [Test]
        public void Shader_OfAnUnknownType_IsRefused_AndErrorsAreTold()
        {
            Refused("create_shader", "path", Folder + "/L.shader", "type", "Lit");
            Assert.IsFalse(System.IO.File.Exists(Folder + "/L.shader"));
            Assert.IsNull(Warning(Run("create_shader", "path", Folder + "/U.shader")));
            Assert.AreEqual(GraphicsSettings.currentRenderPipeline != null, Warning(Run("create_shader", "path", Folder + "/S.shader", "type", "Surface")) != null);
        }

        [Test]
        public void Collider_TellsAboutTheSolidOneThatIsThere()
        {
            var result = Run("add_collider", "game_object_path", "/McpSays", "is_trigger", true);
            StringAssert.Contains("BoxCollider", Warning(result));
            var mesh = Run("add_collider", "game_object_path", "/McpSays", "type", "Mesh", "is_trigger", true, "size", "1,1,1");
            Assert.IsTrue(_root.GetComponent<MeshCollider>().isTrigger);
            CollectionAssert.AreEqual(new[] { "size" }, (List<object>)mesh["ignored"]);
        }

        [Test]
        public void Rigidbody_UnknownConstraint_IsRefused()
        {
            Refused("setup_rigidbody", "game_object_path", "/McpSays", "constraints", "FreezeRotX");
            Assert.IsNull(_root.GetComponent<Rigidbody>());
            Assert.AreEqual("FreezePositionX, FreezeRotationY", Run("setup_rigidbody", "game_object_path", "/McpSays", "constraints", "freezepositionx,FreezeRotationY,")["constraints"]);
        }

        [Test]
        public void Raycast_SeesMovedObjects_And2D()
        {
            Assert.AreEqual(true, Run("raycast_test", "origin", "0,10,0")["hit"]);
            _root.transform.position = new Vector3(500, 0, 0);
            Assert.AreEqual(true, Run("raycast_test", "origin", "500,10,0")["hit"]);

            var flat = new GameObject("Flat").AddComponent<BoxCollider2D>();
            flat.transform.position = new Vector3(0, -300, 0);
            flat.transform.SetParent(_root.transform, true);
            var miss = Run("raycast_test", "origin", "-5,-300,0", "direction", "1,0,0");
            Assert.AreEqual(false, miss["hit"]);
            Assert.IsNotNull(Warning(miss));
            Assert.AreEqual("Flat", Run("raycast_test", "origin", "-5,-300,0", "direction", "1,0,0", "physics", "2D")["gameObject"]);
            Refused("raycast_test", "physics", "4D");
        }

        [Test]
        public void AmbientColor_InTheSkyboxMode_Warns()
        {
            var mode = RenderSettings.ambientMode;
            var color = RenderSettings.ambientLight;
            try
            {
                Assert.IsNotNull(Warning(Run("set_lighting_settings", "ambient_mode", "Skybox", "ambient_color", "Color(1,0,0,1)")));
                Assert.IsNull(Warning(Run("set_lighting_settings", "ambient_mode", "Flat", "ambient_color", "Color(1,0,0,1)")));
            }
            finally
            {
                RenderSettings.ambientMode = mode;
                RenderSettings.ambientLight = color;
            }
        }

        [Test]
        public void Bake_StatusDoesNotStartOne()
        {
            Assert.AreEqual(false, Run("bake_lighting", "mode", "status")["running"]);
            Refused("bake_lighting", "mode", "stat");
            Assert.IsFalse(Lightmapping.isRunning);
        }

        [Test]
        public void ClipLength_IsTheRealOne()
        {
            var result = Run("create_animation_clip", "path", Folder + "/A.anim", "length", 2.0);
            Assert.AreEqual(1f, result["length"]);
            Assert.IsNotNull(Warning(result));
            Assert.IsNull(Warning(Run("create_animation_clip", "path", Folder + "/B.anim")));
        }

        [Test]
        public void BlendTree_UnknownType_IsRefused_AndTheOldMotionIsNamed()
        {
            string path = Folder + "/C.controller";
            Run("create_animator_controller", "path", path, "states", new List<object> { "Move" });
            Run("create_animation_clip", "path", Folder + "/Walk.anim");
            Run("add_animator_state", "controller_path", path, "state_name", "Move", "clip_path", Folder + "/Walk.anim");
            Refused("create_blend_tree", "controller_path", path, "state_name", "Move", "parameter", "Speed", "blend_type", "2D");
            Assert.AreEqual("Walk", Run("create_blend_tree", "controller_path", path, "state_name", "Move", "parameter", "Speed")["replacedMotion"]);
            Run("create_blend_tree", "controller_path", path, "state_name", "Move", "parameter", "Speed", "blend_type", "direct");
            var state = AssetDatabase.LoadAssetAtPath<AnimatorController>(path).layers[0].stateMachine.states[0].state;
            Assert.AreEqual(BlendTreeType.Direct, ((BlendTree)state.motion).blendType);
        }

        [Test]
        public void Heightmap_WithoutAMode_IsNotFlattened()
        {
            var data = new TerrainData { heightmapResolution = 33, size = new Vector3(100, 50, 100) };
            data.SetHeights(0, 0, new[,] { { 0.5f } });
            AssetDatabase.CreateAsset(data, Folder + "/T.asset");
            _root.AddComponent<Terrain>().terrainData = data;
            Refused("set_terrain_heightmap", "game_object_path", "/McpSays", "center_x", 5L, "radius", 2L);
            Refused("set_terrain_heightmap", "game_object_path", "/McpSays", "mode", "flat", "value", 10L);
            Refused("set_terrain_heightmap", "game_object_path", "/McpSays", "mode", "raise", "center_x", 400L);
            Assert.AreEqual(0.5f, data.GetHeights(0, 0, 1, 1)[0, 0], 0.01f);
            Run("set_terrain_heightmap", "game_object_path", "/McpSays", "value", 0.25);
            Assert.AreEqual(0.25f, data.GetHeights(9, 9, 1, 1)[0, 0], 0.01f);
        }

        [Test]
        public void Composite2D_OnATilemap_DoesNotFall()
        {
            UnityEngine.Object.DestroyImmediate(_root.GetComponent<Collider>());
            var ground = new GameObject("Ground", typeof(UnityEngine.Tilemaps.Tilemap));
            ground.transform.SetParent(_root.transform);
            var result = Run("add_2d_collider", "target", "/McpSays/Ground", "type", "Composite2D");
            Assert.AreEqual(RigidbodyType2D.Static, ground.GetComponent<Rigidbody2D>().bodyType);
            Assert.AreEqual("added (Static)", result["rigidbody2D"]);
            Run("add_2d_collider", "target", "/McpSays", "type", "Composite2D");
            Assert.AreEqual(RigidbodyType2D.Dynamic, _root.GetComponent<Rigidbody2D>().bodyType);
        }

        [Test]
        public void SpriteAtlas_WithoutAnySource_IsNotMade()
        {
            Refused("create_sprite_atlas", "path", Folder + "/A.spriteatlas", "sources", new List<object> { "Assets/NoSuch" });
            Assert.IsFalse(System.IO.File.Exists(Folder + "/A.spriteatlas"));
            var result = Run("create_sprite_atlas", "path", Folder + "/A.spriteatlas", "sources", new List<object> { Folder, "Assets/NoSuch" });
            CollectionAssert.AreEqual(new[] { "Assets/NoSuch" }, (List<object>)result["notFound"]);
        }

        [Test]
        public void Compare_RefusesPicturesItCannotCompare()
        {
            string Png(int width, int height) => Convert.ToBase64String(new Texture2D(width, height).EncodeToPNG());
            Refused("compare_screenshots", "image_a", Png(16, 12), "image_b", Png(32, 24));
            Refused("compare_screenshots", "image_a", "AAAAAAAA", "image_b", "AAAAAAAA");
            Assert.AreEqual(true, Run("compare_screenshots", "image_a", Png(16, 12), "image_b", Png(16, 12))["identical"]);
        }
    }
}
