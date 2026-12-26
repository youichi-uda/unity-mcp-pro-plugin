using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcpPro
{
    public class PostProcessCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("add_volume", AddVolume);
            router.Register("set_volume_effect", SetVolumeEffect);
            router.Register("get_volume_info", GetVolumeInfo);
            router.Register("create_volume_profile", CreateVolumeProfile);
            router.Register("apply_visual_preset", ApplyVisualPreset);
        }

        // --- Reflection helpers for Volume system ---

        private static Type FindRenderingType(string typeName)
        {
            foreach (var asm in AssemblyCompat.GetAssemblies())
            {
                var type = asm.GetType(typeName);
                if (type != null) return type;
            }
            return null;
        }

        private static Type GetVolumeType()
        {
            return FindRenderingType("UnityEngine.Rendering.Volume");
        }

        private static Type GetVolumeProfileType()
        {
            return FindRenderingType("UnityEngine.Rendering.VolumeProfile");
        }

        private static Type FindVolumeComponentType(string effectName)
        {
            // Search common namespaces for URP/HDRP/Core
            string[] prefixes = new[]
            {
                "UnityEngine.Rendering.Universal.",
                "UnityEngine.Rendering.HighDefinition.",
                "UnityEngine.Rendering.",
                "UnityEngine.Rendering.PostProcessing.",
            };

            foreach (var prefix in prefixes)
            {
                var type = FindRenderingType(prefix + effectName);
                if (type != null) return type;
            }

            // Fallback: search all assemblies for matching name
            foreach (var asm in AssemblyCompat.GetAssemblies())
            {
                foreach (var type in asm.GetTypes())
                {
                    if (type.Name.Equals(effectName, StringComparison.OrdinalIgnoreCase) &&
                        type.Namespace != null && type.Namespace.Contains("Rendering"))
                        return type;
                }
            }

            return null;
        }

        private static void RequireVolumeSystem()
        {
            if (GetVolumeType() == null)
                throw new InvalidOperationException(
                    "Volume system not found. Ensure URP or HDRP is installed. " +
                    "The Volume-based post-processing requires a Scriptable Render Pipeline.");
        }

        // --- Tool handlers ---

        private static object AddVolume(Dictionary<string, object> p)
        {
            RequireVolumeSystem();

            string name = GetStringParam(p, "name", "Post-Process Volume");
            bool isGlobal = GetBoolParam(p, "is_global", true);
            float priority = GetFloatParam(p, "priority", 0f);
            string profilePath = GetStringParam(p, "profile_path");

            var volumeType = GetVolumeType();
            ScriptableObject profile = null;
            if (!string.IsNullOrEmpty(profilePath))
            {
                profile = AssetDatabase.LoadAssetAtPath(profilePath, GetVolumeProfileType()) as ScriptableObject;
                if (profile == null)
                    throw new ArgumentException($"VolumeProfile not found at: {profilePath}");
            }

            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "MCP: Add Volume");

            var volume = go.AddComponent(volumeType);
            Member.Set(volume, "isGlobal", isGlobal);
            Member.Set(volume, "priority", priority);

            // If not global, add a BoxCollider for the local volume bounds
            if (!isGlobal)
            {
                var collider = go.AddComponent<BoxCollider>();
                collider.isTrigger = true;
                collider.size = new Vector3(10, 10, 10);
            }

            // sharedProfile is the field the scene file keeps. `profile` is a copy that lives only
            // in memory.
            if (profile == null)
                profile = SaveProfileFor(volume, ScriptableObject.CreateInstance(GetVolumeProfileType()));
            Member.Set(volume, "sharedProfile", profile);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "path", GetGameObjectPath(go) },
                { "isGlobal", Member.Get(volume, "isGlobal") },
                { "priority", Member.Get(volume, "priority") },
                { "hasProfile", true },
                { "profilePath", AssetDatabase.GetAssetPath(profile) }
            };
            string warning = CameraWarning();
            if (warning != null) result["warning"] = warning;
            return result;
        }

        /// <summary>In URP a camera shows volumes only when its Post Processing box is on, and one made by a script has it off.</summary>
        private static string CameraWarning()
        {
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            var dataType = FindRenderingType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData");
            if (pipeline == null || !pipeline.GetType().Name.StartsWith("Universal") || dataType == null) return null;
            var camera = Camera.main != null ? Camera.main : FindFirstObjectByTypeCompat<Camera>();
            if (camera == null) return null;
            var data = camera.GetComponent(dataType);
            if (data != null && (bool)Member.Get(data, "renderPostProcessing")) return null;
            return $"Post Processing is off on the camera {GetGameObjectPath(camera.gameObject)}, so it shows no volume effects. Turn it on: " +
                (data == null ? "add_component UniversalAdditionalCameraData, then " : "") +
                "update_component with component UniversalAdditionalCameraData, property m_RenderPostProcessing, value true.";
        }

        private static object SetVolumeEffect(Dictionary<string, object> p)
        {
            RequireVolumeSystem();

            string targetPath = GetStringParam(p, "target");
            string effectName = GetStringParam(p, "effect");
            var properties = GetDictParam(p, "properties");

            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(effectName))
                throw new ArgumentException("effect is required");

            var volume = FindVolume(targetPath);
            var effectType = FindVolumeComponentType(effectName);
            if (effectType == null)
                throw new ArgumentException(
                    $"Effect type '{effectName}' not found. Available effects depend on your render pipeline (URP/HDRP). " +
                    "Common effects: Bloom, Vignette, ColorAdjustments, DepthOfField, MotionBlur, ChromaticAberration, " +
                    "FilmGrain, LensDistortion, Tonemapping.");

            var values = new Dictionary<string, object>();
            var failed = new Dictionary<string, object>();
            if (properties != null && properties.Count > 0)
            {
                // Try them on a spare effect first: when none fits, the profile is left alone.
                var spare = ScriptableObject.CreateInstance(effectType);
                SetVolumeParameters(spare, properties, "", values, failed);
                UnityEngine.Object.DestroyImmediate(spare);
                if (values.Count == 0)
                    throw new ArgumentException("Nothing was changed: " + string.Join("; ", failed.Select(f => $"{f.Key}: {f.Value}")));
                values.Clear();
                failed.Clear();
            }

            var profile = GetEditableProfile(volume, out string note);
            var effect = GetOrAddEffect(profile, effectType);

            SetVolumeParameters(effect, properties, "", values, failed);
            SaveProfile(profile, effect);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", GetGameObjectPath(volume.gameObject) },
                { "effect", effectName },
                { "propertiesSet", values.Keys.ToList() },
                { "values", values }
            };
            DescribeProfile(result, profile, note, failed, cameras: true);
            return result;
        }

        // --- Volume profiles ---

        private static Component FindVolume(string targetPath)
        {
            var volume = FindGameObject(targetPath).GetComponent(GetVolumeType());
            if (volume == null)
                throw new ArgumentException($"No Volume component found on {targetPath}");
            return volume;
        }

        /// <summary>
        /// The in-memory copy of the profile, or null when there is none. Reading
        /// Volume.profile without this check would create the copy.
        /// </summary>
        private static ScriptableObject GetProfileCopy(Component volume)
        {
            var has = volume.GetType().GetMethod("HasInstantiatedProfile", Type.EmptyTypes);
            if (has == null) throw new MissingMethodException(volume.GetType().Name, "HasInstantiatedProfile");
            return (bool)has.Invoke(volume, null) ? Member.Get(volume, "profile") as ScriptableObject : null;
        }

        /// <summary>
        /// The profile that an edit must go to so that it shows and stays: the asset, or in
        /// Play Mode the running game's own copy when it has made one.
        /// </summary>
        private static ScriptableObject GetEditableProfile(Component volume, out string note)
        {
            note = null;
            var shared = Member.Get(volume, "sharedProfile") as ScriptableObject;
            var copy = GetProfileCopy(volume);

            if (Application.isPlaying)
            {
                // Reading `profile` makes the copy when the game has not made one: a change to the
                // asset would stay after Play Mode and show in every volume that uses it.
                if (copy == null) copy = (ScriptableObject)Member.Get(volume, "profile");
                if (AssetDatabase.Contains(copy) || GetEffects(copy).Cast<UnityEngine.Object>().Any(o => o != null && AssetDatabase.Contains(o)))
                {
                    // The game put an asset, or a copy that shares the asset's effects, there itself. Other volumes may use it too.
                    copy = UnityEngine.Object.Instantiate(copy);
                    Member.Set(volume, "profile", copy);
                }
                OwnEffects(copy);
                note = "The running game uses its own copy of the profile, so only that copy was changed. " + CommandRouter.PlayModeWarning;
                return copy;
            }

            if (shared == null || copy != null)
            {
                // A Volume without a profile, or one that shows a copy that was never saved (1.5.2
                // and older made those). The copy holds work, so it becomes the profile.
                string before = shared == null ? null : AssetDatabase.GetAssetPath(shared);
                if (copy != null && !AssetDatabase.Contains(copy)) OwnEffects(copy);
                shared = copy != null && AssetDatabase.Contains(copy) ? copy
                    : SaveProfileFor(volume, copy != null ? copy : ScriptableObject.CreateInstance(GetVolumeProfileType()));
                RecordUndo(volume, "Assign Volume Profile");
                Member.Set(volume, "sharedProfile", shared);
                PrefabUtility.RecordPrefabInstancePropertyModifications(volume);
                EditorUtility.SetDirty(volume);
                note = copy != null && AssetDatabase.GetAssetPath(copy) == before ? null : before == null
                    ? "The Volume had no saved profile; one was created and assigned."
                    : $"The Volume was showing an unsaved copy of {before}; it is now assigned as {AssetDatabase.GetAssetPath(shared)}, and {before} is as before.";
            }
            if (copy != null) Member.Set(volume, "profile", null);

            string path = AssetDatabase.GetAssetPath(shared);
            if (!string.IsNullOrEmpty(path) && !AssetDatabase.IsOpenForEdit(shared))
                throw new InvalidOperationException(
                    $"The profile {path} is read-only. Make one with create_volume_profile and assign it to the Volume first.");
            return shared;
        }

        /// <summary>A profile copied with Instantiate still lists the effects of the asset; give it copies of them.</summary>
        private static void OwnEffects(ScriptableObject profile)
        {
            var effects = GetEffects(profile);
            for (int i = 0; i < effects.Count; i++)
            {
                var effect = effects[i] as UnityEngine.Object;
                if (effect == null || !AssetDatabase.Contains(effect)) continue;
                var own = UnityEngine.Object.Instantiate(effect);
                own.name = effect.name;
                effects[i] = own;
            }
        }

        /// <summary>Where Unity's own "New" button on a Volume puts it: a folder next to the scene.</summary>
        private static ScriptableObject SaveProfileFor(Component volume, ScriptableObject profile)
        {
            string scenePath = volume.gameObject.scene.path;
            string folder = string.IsNullOrEmpty(scenePath) || !scenePath.StartsWith("Assets/")
                ? "Assets"
                : scenePath.Substring(0, scenePath.Length - ".unity".Length) + "_Profiles";
            EnsureAssetFolder(folder);

            string fileName = volume.gameObject.name;
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');
            CreateProfileAsset(profile, AssetDatabase.GenerateUniqueAssetPath($"{folder}/{fileName} Profile.asset"));
            return profile;
        }

        private static void CreateProfileAsset(ScriptableObject profile, string path)
        {
            AssetDatabase.CreateAsset(profile, path);
            if (AssetDatabase.GetAssetPath(profile) != path)
                throw new InvalidOperationException($"Unity could not create {path} (see the console)");
            // The effects are objects of their own: outside the file they are gone after a restart.
            foreach (var effect in GetEffects(profile).Cast<UnityEngine.Object>())
                if (effect != null && !AssetDatabase.Contains(effect))
                    AssetDatabase.AddObjectToAsset(effect, profile);
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
        }

        private static void EnsureAssetFolder(string folder)
        {
            string[] parts = folder.Replace("\\", "/").Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }

        private static System.Collections.IList GetEffects(ScriptableObject profile)
            => (System.Collections.IList)Member.Get(profile, "components");

        /// <summary>The effect of exactly this type, added (and put in the asset file) when missing.</summary>
        private static ScriptableObject GetOrAddEffect(ScriptableObject profile, Type effectType)
        {
            foreach (var existing in GetEffects(profile))
                if (existing as UnityEngine.Object != null && existing.GetType() == effectType)
                {
                    string profilePath = AssetDatabase.GetAssetPath(profile);
                    string effectPath = AssetDatabase.GetAssetPath((ScriptableObject)existing);
                    if (profilePath != "" && effectPath != "" && effectPath != profilePath)
                        throw new InvalidOperationException($"{profilePath} uses the {effectType.Name} of {effectPath}, so a change would show there too; " +
                            "nothing was changed. Make a new profile with create_volume_profile and assign it to the Volume.");
                    RecordUndo((ScriptableObject)existing, "Set Volume Effect");
                    return (ScriptableObject)existing;
                }

            RecordUndo(profile, "Add Volume Effect");
            var effect = AddEffect(profile, effectType);
            Undo.RegisterCreatedObjectUndo(effect, "MCP: Add Volume Effect");
            if (AssetDatabase.Contains(profile)) AssetDatabase.AddObjectToAsset(effect, profile);
            return effect;
        }

        private static ScriptableObject AddEffect(ScriptableObject profile, Type effectType)
        {
            var add = profile.GetType().GetMethod("Add", new[] { typeof(Type), typeof(bool) });
            if (add == null) throw new MissingMethodException(profile.GetType().Name, "Add");
            try { return (ScriptableObject)add.Invoke(profile, new object[] { effectType, false }); }
            catch (TargetInvocationException ex) { throw new InvalidOperationException(ex.InnerException.Message, ex.InnerException); }
        }

        private static void SaveProfile(ScriptableObject profile, params ScriptableObject[] effects)
        {
            foreach (var effect in effects) EditorUtility.SetDirty(effect);
            EditorUtility.SetDirty(profile);
            if (AssetDatabase.Contains(profile)) AssetDatabase.SaveAssets();
        }

        private static void DescribeProfile(Dictionary<string, object> result, ScriptableObject profile, string note,
            Dictionary<string, object> failed, bool cameras = false)
        {
            string path = AssetDatabase.GetAssetPath(profile);
            if (!string.IsNullOrEmpty(path)) result["profilePath"] = path;

            var warnings = new List<string>();
            if (note != null) warnings.Add(note);
            if (cameras && CameraWarning() is string camera) warnings.Add(camera);
            if (failed.Count > 0)
            {
                result["properties_failed"] = failed;
                warnings.Add($"Not set: {string.Join(", ", failed.Keys)}.");
            }
            if (warnings.Count > 0) result["warning"] = string.Join(" ", warnings);
        }

        /// <summary>
        /// Fills `values` with what the effect holds afterwards (Unity limits some parameters to
        /// a range) and `failed` with the reasons.
        /// </summary>
        private static void SetVolumeParameters(object effect, Dictionary<string, object> properties, string prefix,
            Dictionary<string, object> values, Dictionary<string, object> failed)
        {
            if (properties == null) return;
            foreach (var kvp in properties)
            {
                try { values[prefix + kvp.Key] = SetVolumeParameter(effect, kvp.Key, kvp.Value); }
                catch (Exception ex) { failed[prefix + kvp.Key] = (ex.InnerException ?? ex).Message; }
            }
        }

        private static object SetVolumeParameter(object effectInstance, string paramName, object value)
        {
            var effectType = effectInstance.GetType();

            // Volume parameters are VolumeParameter<T> fields
            var fields = effectType.GetFields(BindingFlags.Public | BindingFlags.Instance);
            var field = fields.FirstOrDefault(f => f.Name == paramName)
                ?? fields.FirstOrDefault(f => f.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
            var paramObj = field?.GetValue(effectInstance);
            var valueProp = paramObj?.GetType().GetProperty("value", BindingFlags.Public | BindingFlags.Instance);
            var overrideStateProp = paramObj?.GetType().GetProperty("overrideState", BindingFlags.Public | BindingFlags.Instance);
            if (valueProp == null || overrideStateProp == null)
                throw new ArgumentException($"{effectType.Name} has no parameter '{paramName}'. It has: " +
                    string.Join(", ", fields.Where(f => f.FieldType.GetProperty("overrideState") != null).Select(f => f.Name)));

            valueProp.SetValue(paramObj, ConvertParameterValue(value, valueProp.PropertyType));
            // Without the override the value is stored but not used.
            overrideStateProp.SetValue(paramObj, true);

            var now = valueProp.GetValue(paramObj);
            return now == null || now is float || now is int || now is bool ? now : now.ToString();
        }

        private static object ConvertParameterValue(object value, Type targetType)
        {
            if (value == null)
            {
                if (targetType.IsValueType) throw new ArgumentException("needs a value, not null");
                return null;
            }

            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            string strVal = Convert.ToString(value, invariant);

            if (targetType == typeof(float))
                return Convert.ToSingle(value, invariant);
            if (targetType == typeof(int))
                return Convert.ToInt32(value, invariant);
            if (targetType == typeof(bool))
                return Convert.ToBoolean(value, invariant);
            if (targetType == typeof(Color))
                return TypeParser.ParseColor(strVal);
            if (targetType == typeof(Vector2))
                return TypeParser.ParseVector2(strVal);
            if (targetType == typeof(Vector3))
                return TypeParser.ParseVector3(strVal);
            if (targetType == typeof(Vector4))
                return TypeParser.ParseVector4(strVal);

            if (targetType.IsEnum)
            {
                try
                {
                    var parsed = Enum.Parse(targetType, strVal, true);
                    if (Enum.IsDefined(targetType, parsed) || targetType.IsDefined(typeof(FlagsAttribute), false)) return parsed;
                }
                catch (ArgumentException) { }
                throw new ArgumentException($"'{strVal}' is not one of: {string.Join(", ", Enum.GetNames(targetType))}");
            }

            if (typeof(UnityEngine.Object).IsAssignableFrom(targetType))
            {
                var asset = AssetDatabase.LoadAssetAtPath(strVal, targetType);
                if (asset == null) throw new ArgumentException($"No {targetType.Name} asset at '{strVal}'");
                return asset;
            }

            try { return Convert.ChangeType(value, targetType, invariant); }
            catch (Exception) { throw new ArgumentException($"Can't make a {targetType.Name} from '{strVal}'"); }
        }

        private static object GetVolumeInfo(Dictionary<string, object> p)
        {
            var volumeType = GetVolumeType();
            if (volumeType == null)
            {
                return new Dictionary<string, object>
                {
                    { "success", true },
                    { "volumeSystemAvailable", false },
                    { "message", "Volume system not found. URP or HDRP is required." },
                    { "volumes", new List<object>() }
                };
            }

            var scene = SceneManager.GetActiveScene();
            var rootObjects = scene.GetRootGameObjects();
            var volumes = new List<object>();

            foreach (var root in rootObjects)
            {
                foreach (var vol in root.GetComponentsInChildren(volumeType, true))
                {
                    var info = new Dictionary<string, object>
                    {
                        { "name", vol.gameObject.name },
                        { "path", GetGameObjectPath(vol.gameObject) },
                        { "enabled", (vol as Behaviour)?.enabled ?? false }
                    };

                    info["isGlobal"] = Member.Get(vol, "isGlobal");

                    info["priority"] = Member.Get(vol, "priority");
                    info["weight"] = Member.Get(vol, "weight");

                    // What the Volume shows now: its in-memory copy when there is one, else the asset.
                    var copy = GetProfileCopy(vol);
                    var profile = copy != null ? copy : Member.Get(vol, "sharedProfile") as ScriptableObject;
                    info["profileSaved"] = copy == null && profile != null;

                    if (profile != null)
                    {
                        var effects = new List<object>();
                        var componentsField = profile.GetType().GetField("components",
                            BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);

                        if (componentsField != null)
                        {
                            var componentsList = componentsField.GetValue(profile) as System.Collections.IList;
                            if (componentsList != null)
                            {
                                foreach (var comp in componentsList)
                                {
                                    if (comp == null) continue;
                                    var effectInfo = new Dictionary<string, object>
                                    {
                                        { "type", comp.GetType().Name }
                                    };

                                    var activeProp = comp.GetType().GetProperty("active",
                                        BindingFlags.Public | BindingFlags.Instance);
                                    if (activeProp != null)
                                        effectInfo["active"] = activeProp.GetValue(comp);

                                    // List override parameters
                                    var overrides = new Dictionary<string, object>();
                                    foreach (var field in comp.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                                    {
                                        var fieldVal = field.GetValue(comp);
                                        if (fieldVal == null) continue;

                                        var overrideState = fieldVal.GetType().GetProperty("overrideState",
                                            BindingFlags.Public | BindingFlags.Instance);
                                        if (overrideState != null && (bool)overrideState.GetValue(fieldVal))
                                        {
                                            var valProp = fieldVal.GetType().GetProperty("value",
                                                BindingFlags.Public | BindingFlags.Instance);
                                            if (valProp != null)
                                            {
                                                try
                                                {
                                                    overrides[field.Name] = valProp.GetValue(fieldVal)?.ToString() ?? "null";
                                                }
                                                catch { overrides[field.Name] = "error reading"; }
                                            }
                                        }
                                    }
                                    if (overrides.Count > 0)
                                        effectInfo["overrides"] = overrides;

                                    effects.Add(effectInfo);
                                }
                            }
                        }

                        info["profileName"] = profile.name;
                        info["profilePath"] = AssetDatabase.GetAssetPath(profile);
                        info["effects"] = effects;
                    }
                    else
                    {
                        info["profileName"] = "none";
                        info["effects"] = new List<object>();
                    }

                    volumes.Add(info);
                }
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "volumeSystemAvailable", true },
                { "volumeCount", volumes.Count },
                { "volumes", volumes }
            };
        }

        private static object CreateVolumeProfile(Dictionary<string, object> p)
        {
            RequireVolumeSystem();

            string path = GetStringParam(p, "path");
            var effectNames = GetStringListParam(p, "effects");

            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required (e.g. 'Assets/Settings/MyProfile.asset')");
            RefuseOverwrite(p, path);

            var effectTypes = (effectNames ?? new string[0])
                .Select(n => new KeyValuePair<string, Type>(n, FindVolumeComponentType(n))).ToList();
            var unknown = effectTypes.Where(e => e.Value == null).Select(e => e.Key).ToList();
            if (unknown.Count > 0)
                throw new ArgumentException(
                    $"Effect type(s) not found: {string.Join(", ", unknown)}; nothing was created. Available effects depend on your render pipeline (URP/HDRP).");

            var profile = ScriptableObject.CreateInstance(GetVolumeProfileType());
            foreach (var type in effectTypes.Select(e => e.Value).Distinct())
                AddEffect(profile, type);

            string dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) EnsureAssetFolder(dir);
            CreateProfileAsset(profile, path);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "path", path },
                { "addedEffects", GetEffects(profile).Cast<object>().Select(e => e.GetType().Name).ToList() }
            };
        }

        private static object ApplyVisualPreset(Dictionary<string, object> p)
        {
            RequireVolumeSystem();

            string targetPath = GetStringParam(p, "target");
            string presetName = GetStringParam(p, "preset");

            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(presetName))
                throw new ArgumentException("preset is required");

            var preset = GetPresetDefinition(presetName);
            var volume = FindVolume(targetPath);
            var profile = GetEditableProfile(volume, out string note);

            var applied = new List<ScriptableObject>();
            var values = new Dictionary<string, object>();
            var failed = new Dictionary<string, object>();
            foreach (var effectDef in preset)
            {
                var effectType = FindVolumeComponentType(effectDef.Key);
                if (effectType == null)
                {
                    failed[effectDef.Key] = "This render pipeline has no such effect";
                    continue;
                }
                var effect = GetOrAddEffect(profile, effectType);
                Member.Set(effect, "active", true);
                SetVolumeParameters(effect, effectDef.Value, effectDef.Key + ".", values, failed);
                applied.Add(effect);
            }
            if (applied.Count == 0)
                throw new InvalidOperationException($"None of the effects of '{presetName}' exist in this render pipeline");
            SaveProfile(profile, applied.ToArray());

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", GetGameObjectPath(volume.gameObject) },
                { "preset", presetName },
                { "appliedEffects", applied.Select(e => e.GetType().Name).ToList() },
                { "values", values }
            };
            DescribeProfile(result, profile, note, failed, cameras: true);
            return result;
        }

        private static Dictionary<string, Dictionary<string, object>> GetPresetDefinition(string presetName)
        {
            switch (presetName.ToLower())
            {
                case "cinematic":
                    return new Dictionary<string, Dictionary<string, object>>
                    {
                        { "Bloom", new Dictionary<string, object> { { "intensity", 0.3f }, { "threshold", 0.9f }, { "scatter", 0.7f } } },
                        { "Vignette", new Dictionary<string, object> { { "intensity", 0.3f }, { "smoothness", 0.4f } } },
                        { "ColorAdjustments", new Dictionary<string, object> { { "contrast", 15f }, { "saturation", 10f } } },
                        { "Tonemapping", new Dictionary<string, object> { { "mode", 2 } } }, // ACES
                        { "FilmGrain", new Dictionary<string, object> { { "intensity", 0.15f } } }
                    };

                case "horror":
                    return new Dictionary<string, Dictionary<string, object>>
                    {
                        { "ColorAdjustments", new Dictionary<string, object> { { "saturation", -40f }, { "contrast", 30f }, { "postExposure", -0.5f } } },
                        { "Vignette", new Dictionary<string, object> { { "intensity", 0.5f }, { "smoothness", 0.3f } } },
                        { "FilmGrain", new Dictionary<string, object> { { "intensity", 0.4f } } },
                        { "ChromaticAberration", new Dictionary<string, object> { { "intensity", 0.15f } } },
                        { "Bloom", new Dictionary<string, object> { { "intensity", 0.1f }, { "threshold", 1.2f } } }
                    };

                case "retro":
                    return new Dictionary<string, Dictionary<string, object>>
                    {
                        { "ColorAdjustments", new Dictionary<string, object> { { "saturation", -20f }, { "contrast", 25f } } },
                        { "FilmGrain", new Dictionary<string, object> { { "intensity", 0.6f } } },
                        { "Vignette", new Dictionary<string, object> { { "intensity", 0.4f }, { "smoothness", 0.5f } } },
                        { "ChromaticAberration", new Dictionary<string, object> { { "intensity", 0.3f } } },
                        { "LensDistortion", new Dictionary<string, object> { { "intensity", -0.15f } } }
                    };

                case "noir":
                    return new Dictionary<string, Dictionary<string, object>>
                    {
                        { "ColorAdjustments", new Dictionary<string, object> { { "saturation", -100f }, { "contrast", 40f }, { "postExposure", -0.3f } } },
                        { "Vignette", new Dictionary<string, object> { { "intensity", 0.45f }, { "smoothness", 0.35f } } },
                        { "FilmGrain", new Dictionary<string, object> { { "intensity", 0.35f } } },
                        { "Tonemapping", new Dictionary<string, object> { { "mode", 2 } } }
                    };

                case "dream":
                    return new Dictionary<string, Dictionary<string, object>>
                    {
                        { "Bloom", new Dictionary<string, object> { { "intensity", 1.5f }, { "threshold", 0.5f }, { "scatter", 0.8f } } },
                        { "ColorAdjustments", new Dictionary<string, object> { { "saturation", 20f }, { "postExposure", 0.3f } } },
                        { "Vignette", new Dictionary<string, object> { { "intensity", 0.25f }, { "smoothness", 0.6f } } },
                        { "ChromaticAberration", new Dictionary<string, object> { { "intensity", 0.1f } } },
                        { "LensDistortion", new Dictionary<string, object> { { "intensity", -0.1f } } }
                    };

                case "sci_fi":
                    return new Dictionary<string, Dictionary<string, object>>
                    {
                        { "Bloom", new Dictionary<string, object> { { "intensity", 0.8f }, { "threshold", 0.7f }, { "scatter", 0.65f } } },
                        { "ChromaticAberration", new Dictionary<string, object> { { "intensity", 0.2f } } },
                        { "ColorAdjustments", new Dictionary<string, object> { { "contrast", 20f }, { "saturation", -10f } } },
                        { "Vignette", new Dictionary<string, object> { { "intensity", 0.3f } } },
                        { "Tonemapping", new Dictionary<string, object> { { "mode", 2 } } }
                    };

                case "warm_sunset":
                    return new Dictionary<string, Dictionary<string, object>>
                    {
                        { "ColorAdjustments", new Dictionary<string, object> { { "saturation", 25f }, { "contrast", 10f }, { "postExposure", 0.2f } } },
                        { "Bloom", new Dictionary<string, object> { { "intensity", 0.5f }, { "threshold", 0.8f } } },
                        { "Vignette", new Dictionary<string, object> { { "intensity", 0.2f } } },
                        { "Tonemapping", new Dictionary<string, object> { { "mode", 2 } } }
                    };

                case "cold_night":
                    return new Dictionary<string, Dictionary<string, object>>
                    {
                        { "ColorAdjustments", new Dictionary<string, object> { { "saturation", -15f }, { "contrast", 20f }, { "postExposure", -0.4f } } },
                        { "Bloom", new Dictionary<string, object> { { "intensity", 0.2f }, { "threshold", 1.0f } } },
                        { "Vignette", new Dictionary<string, object> { { "intensity", 0.4f }, { "smoothness", 0.3f } } },
                        { "FilmGrain", new Dictionary<string, object> { { "intensity", 0.1f } } }
                    };

                case "underwater":
                    return new Dictionary<string, Dictionary<string, object>>
                    {
                        { "ColorAdjustments", new Dictionary<string, object> { { "saturation", -10f }, { "contrast", 5f } } },
                        { "Bloom", new Dictionary<string, object> { { "intensity", 0.6f }, { "threshold", 0.6f }, { "scatter", 0.85f } } },
                        { "Vignette", new Dictionary<string, object> { { "intensity", 0.35f } } },
                        { "ChromaticAberration", new Dictionary<string, object> { { "intensity", 0.25f } } },
                        { "LensDistortion", new Dictionary<string, object> { { "intensity", -0.2f } } }
                    };

                case "vintage":
                    return new Dictionary<string, Dictionary<string, object>>
                    {
                        { "ColorAdjustments", new Dictionary<string, object> { { "saturation", -30f }, { "contrast", 20f } } },
                        { "Vignette", new Dictionary<string, object> { { "intensity", 0.45f }, { "smoothness", 0.5f } } },
                        { "FilmGrain", new Dictionary<string, object> { { "intensity", 0.5f } } },
                        { "Bloom", new Dictionary<string, object> { { "intensity", 0.2f }, { "threshold", 1.0f } } },
                        { "LensDistortion", new Dictionary<string, object> { { "intensity", -0.1f } } }
                    };

                default:
                    throw new ArgumentException(
                        $"Unknown preset: '{presetName}'. Available: cinematic, horror, retro, noir, dream, sci_fi, warm_sunset, cold_night, underwater, vintage");
            }
        }
    }
}
