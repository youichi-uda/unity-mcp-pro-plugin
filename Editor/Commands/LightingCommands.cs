using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityMcpPro
{
    public class LightingCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("add_light", AddLight);
            router.Register("set_lighting_settings", SetLightingSettings);
            router.Register("set_skybox", SetSkybox);
            router.Register("bake_lighting", BakeLighting);
            router.Register("add_reflection_probe", AddReflectionProbe);
        }

        private static object AddLight(Dictionary<string, object> p)
        {
            string typeStr = GetStringParam(p, "type", "Point");
            string name = GetStringParam(p, "name");
            string posStr = GetStringParam(p, "position");
            string rotStr = GetStringParam(p, "rotation");
            string colorStr = GetStringParam(p, "color");
            float intensity = GetFloatParam(p, "intensity", -1f);
            float range = GetFloatParam(p, "range", -1f);
            string shadowStr = GetStringParam(p, "shadows");

            LightType lightType;
            switch (typeStr.ToLower())
            {
                case "directional": lightType = LightType.Directional; break;
                case "spot": lightType = LightType.Spot; break;
                case "area": lightType = LightType.Rectangle; break;
                case "point":
                default: lightType = LightType.Point; break;
            }

            var go = new GameObject(name ?? (typeStr + " Light"));
            var light = go.AddComponent<Light>();
            light.type = lightType;
            Undo.RegisterCreatedObjectUndo(go, "MCP: Add Light");

            if (!string.IsNullOrEmpty(posStr))
                go.transform.position = TypeParser.ParseVector3(posStr);
            if (!string.IsNullOrEmpty(rotStr))
                go.transform.eulerAngles = TypeParser.ParseVector3(rotStr);
            if (!string.IsNullOrEmpty(colorStr))
                light.color = TypeParser.ParseColor(colorStr);
            if (intensity >= 0)
                light.intensity = intensity;
            if (range >= 0)
                light.range = range;

            if (!string.IsNullOrEmpty(shadowStr))
            {
                if (Enum.TryParse<LightShadows>(shadowStr, true, out var shadows))
                    light.shadows = shadows;
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "type", lightType.ToString() },
                { "path", GetGameObjectPath(go) }
            };
        }

        private static object SetLightingSettings(Dictionary<string, object> p)
        {
            string ambientModeStr = GetStringParam(p, "ambient_mode");
            string ambientColorStr = GetStringParam(p, "ambient_color");
            string fogColorStr = GetStringParam(p, "fog_color");

            // Everything is read before the first change.
            var mode = RenderSettings.ambientMode;
            if (!string.IsNullOrEmpty(ambientModeStr) && (!Enum.TryParse(ambientModeStr, true, out mode) || !Enum.IsDefined(typeof(AmbientMode), mode)))
                throw new ArgumentException($"Unknown ambient_mode: {ambientModeStr}. Use {string.Join(", ", Enum.GetNames(typeof(AmbientMode)))}. Nothing was changed.");
            var ambient = string.IsNullOrEmpty(ambientColorStr) ? RenderSettings.ambientLight : TypeParser.ParseColor(ambientColorStr);
            bool fog = GetBoolParam(p, "fog_enabled", RenderSettings.fog);
            var fogColor = string.IsNullOrEmpty(fogColorStr) ? RenderSettings.fogColor : TypeParser.ParseColor(fogColorStr);
            float fogDensity = GetFloatParam(p, "fog_density", RenderSettings.fogDensity);

            RecordRenderSettings("Set Lighting Settings");
            if (!string.IsNullOrEmpty(ambientModeStr)) RenderSettings.ambientMode = mode;
            if (!string.IsNullOrEmpty(ambientColorStr)) RenderSettings.ambientLight = ambient;
            RenderSettings.fog = fog;
            if (!string.IsNullOrEmpty(fogColorStr)) RenderSettings.fogColor = fogColor;
            RenderSettings.fogDensity = fogDensity;

            var color = RenderSettings.ambientLight;
            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "ambientMode", RenderSettings.ambientMode.ToString() },
                { "ambientColor", $"Color({color.r},{color.g},{color.b},{color.a})" },
                { "fog", RenderSettings.fog },
                { "fogDensity", RenderSettings.fogDensity }
            };
            if (!string.IsNullOrEmpty(ambientColorStr) && RenderSettings.ambientMode == AmbientMode.Skybox)
                result["warning"] = "The ambient color is stored but not used: in the Skybox mode the ambient light comes from the sky. Pass ambient_mode: \"Flat\" to use the color.";
            return result;
        }

        /// <summary>The settings of the active scene. Unity gives the object only to its own windows.</summary>
        internal static void RecordRenderSettings(string action)
        {
            var settings = typeof(RenderSettings).GetMethod("GetRenderSettings", System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.Invoke(null, null) as UnityEngine.Object;
            if (settings != null) RecordUndo(settings, action);
            if (!EditorApplication.isPlaying)
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        }

        private static object SetSkybox(Dictionary<string, object> p)
        {
            string matPath = GetStringParam(p, "material_path");
            string proceduralColorStr = GetStringParam(p, "procedural_color");
            ThrowIfPlaying("set_skybox");
            string created = null;

            if (!string.IsNullOrEmpty(matPath))
            {
                var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
                if (mat == null)
                    throw new ArgumentException($"Material not found at: {matPath}");
                RecordRenderSettings("Set Skybox");
                RenderSettings.skybox = mat;
            }
            else if (!string.IsNullOrEmpty(proceduralColorStr))
            {
                var color = TypeParser.ParseColor(proceduralColorStr);
                // Always a new material: the sky in use can be the one built into Unity, which is
                // never saved, or one that other scenes use as well.
                var current = RenderSettings.skybox;
                Material skyMat;
                if (current != null && current.shader.name == "Skybox/Procedural") skyMat = new Material(current);
                else
                {
                    var shader = Shader.Find("Skybox/Procedural");
                    if (shader == null)
                        throw new Exception("Skybox/Procedural shader not found");
                    skyMat = new Material(shader);
                }
                skyMat.hideFlags = HideFlags.None;
                skyMat.SetColor("_SkyTint", color);
                created = AssetDatabase.GenerateUniqueAssetPath("Assets/ProceduralSkybox.mat");
                AssetDatabase.CreateAsset(skyMat, created);
                AssetDatabase.SaveAssets();
                RecordRenderSettings("Set Skybox");
                RenderSettings.skybox = skyMat;
            }
            else throw new ArgumentException("material_path or procedural_color is required");

            return new Dictionary<string, object>
            {
                { "success", true },
                { "skybox", RenderSettings.skybox != null ? RenderSettings.skybox.name : "none" },
                { "createdMaterial", created }
            };
        }

        private static object BakeLighting(Dictionary<string, object> p)
        {
            ThrowIfPlaying("bake_lighting");
            string modeStr = GetStringParam(p, "mode", "bake");

            switch (modeStr.ToLower())
            {
                case "clear":
                    Lightmapping.Clear();
                    return Success("Cleared baked lighting data");
                case "cancel":
                    Lightmapping.Cancel();
                    return Success("Cancelled lighting bake");
                case "status":
                    return new Dictionary<string, object>
                    {
                        { "success", true },
                        { "running", Lightmapping.isRunning },
                        { "progress", Lightmapping.isRunning ? Lightmapping.buildProgress : 0f },
                        { "hasBakedData", Lightmapping.lightingDataAsset != null }
                    };
                case "bake":
                    bool started = Lightmapping.BakeAsync();
                    return new Dictionary<string, object>
                    {
                        { "success", started },
                        { "message", started ? "Lighting bake started. It goes on in the background: use mode 'status' to see when it is done." : "Failed to start bake" },
                        { "started", started }
                    };
                default:
                    throw new ArgumentException($"Unknown mode: {modeStr}. Use bake, status, clear or cancel. Nothing was started.");
            }
        }

        private static object AddReflectionProbe(Dictionary<string, object> p)
        {
            string posStr = GetStringParam(p, "position");
            string sizeStr = GetStringParam(p, "size", "10,10,10");
            string modeStr = GetStringParam(p, "mode", "Baked");
            int resolution = GetIntParam(p, "resolution", 256);

            var go = new GameObject("Reflection Probe");
            var probe = go.AddComponent<ReflectionProbe>();
            Undo.RegisterCreatedObjectUndo(go, "MCP: Add Reflection Probe");

            if (!string.IsNullOrEmpty(posStr))
                go.transform.position = TypeParser.ParseVector3(posStr);

            probe.size = TypeParser.ParseVector3(sizeStr);
            probe.resolution = resolution;

            if (Enum.TryParse<ReflectionProbeMode>(modeStr, true, out var mode))
                probe.mode = mode;

            return new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "mode", probe.mode.ToString() },
                { "resolution", probe.resolution },
                { "path", GetGameObjectPath(go) }
            };
        }
    }
}
