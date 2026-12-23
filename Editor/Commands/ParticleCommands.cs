using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityMcpPro
{
    public class ParticleCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_particle_system", CreateParticleSystem);
            router.Register("set_particle_module", SetParticleModule);
            router.Register("get_particle_info", GetParticleInfo);
            router.Register("add_particle_sub_emitter", AddParticleSubEmitter);
            router.Register("set_particle_renderer", SetParticleRenderer);
        }

        private static object CreateParticleSystem(Dictionary<string, object> p)
        {
            string name = GetStringParam(p, "name", "Particle System");
            string preset = GetStringParam(p, "preset");
            string posStr = GetStringParam(p, "position");
            string parentPath = GetStringParam(p, "parent");

            if (!string.IsNullOrEmpty(preset) && Array.IndexOf(Presets, preset.ToLower()) < 0)
                throw new ArgumentException($"Unknown preset: {preset}. Use {string.Join(", ", Presets)}. Nothing was created.");
            var parent = string.IsNullOrEmpty(parentPath) ? null : FindGameObject(parentPath).transform;
            var position = string.IsNullOrEmpty(posStr) ? (Vector3?)null : TypeParser.ParseVector3(posStr);

            var go = new GameObject(name);
            var ps = go.AddComponent<ParticleSystem>();
            Undo.RegisterCreatedObjectUndo(go, "MCP: Create Particle System");

            if (parent != null) go.transform.SetParent(parent, false);
            if (position.HasValue) go.transform.position = position.Value;
            // Particles leave along the Z axis. Up, like the ones made with Unity's menu; rain falls.
            go.transform.localRotation = Quaternion.Euler(preset != null && preset.ToLower() == "rain" ? 90 : -90, 0, 0);

            if (!string.IsNullOrEmpty(preset))
                ApplyPreset(ps, preset);

            string warning = ApplyDefaultMaterial(go.GetComponent<ParticleSystemRenderer>());

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "preset", preset ?? "default" },
                { "path", GetGameObjectPath(go) }
            };
            if (warning != null) result["warning"] = warning;
            return result;
        }

        private static object SetParticleModule(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string moduleName = GetStringParam(p, "module");

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");
            if (string.IsNullOrEmpty(moduleName))
                throw new ArgumentException("module is required");

            var go = FindGameObject(goPath);
            var ps = go.GetComponent<ParticleSystem>();
            if (ps == null)
                throw new ArgumentException($"No ParticleSystem on {go.name}");

            var props = GetDictParam(p, "properties") ?? new Dictionary<string, object>();

            // Everything is read first; nothing is changed when one value is wrong.
            var known = new List<string>();
            var changes = new List<Action>();
            var set = new List<string>();
            void Take(string key, Func<object, Action> read)
            {
                known.Add(key);
                if (!props.TryGetValue(key, out var value) || value == null) return;
                changes.Add(read(value));
                set.Add(key);
            }
            void Number(string key, Action<float> apply)
                => Take(key, v => { float n = ReadNumber(key, v); return () => apply(n); });
            void Range(string key, Action<ParticleSystem.MinMaxCurve> apply)
                => Take(key, v => { var c = ReadRange(key, v); return () => apply(c); });
            void Bool(string key, Action<bool> apply)
                => Take(key, v =>
                {
                    if (!bool.TryParse(v.ToString(), out bool b)) throw new ArgumentException($"{key} must be true or false. Nothing was changed.");
                    return () => apply(b);
                });

            string note = null;
            switch (moduleName.ToLower())
            {
                case "main":
                    var main = ps.main;
                    Number("duration", v => main.duration = v);
                    Bool("loop", v => main.loop = v);
                    Range("startLifetime", v => main.startLifetime = v);
                    Range("startSpeed", v => main.startSpeed = v);
                    Range("startSize", v => main.startSize = v);
                    Number("maxParticles", v => main.maxParticles = Mathf.RoundToInt(v));
                    Range("gravityModifier", v => main.gravityModifier = v);
                    Take("startColor", v => { var c = ReadColor(v); return () => main.startColor = c; });
                    break;
                case "emission":
                    var emission = ps.emission;
                    Bool("enabled", v => emission.enabled = v);
                    Range("rateOverTime", v => emission.rateOverTime = v);
                    break;
                case "shape":
                    var shape = ps.shape;
                    Bool("enabled", v => shape.enabled = v);
                    Take("shapeType", v =>
                    {
                        if (!Enum.TryParse<ParticleSystemShapeType>(v.ToString(), true, out var st) || !Enum.IsDefined(typeof(ParticleSystemShapeType), st))
                            throw new ArgumentException($"Unknown shapeType: {v}. Use for example Cone, Sphere, Hemisphere, Box, Circle, Donut or Rectangle. Nothing was changed.");
                        return () => shape.shapeType = st;
                    });
                    Number("radius", v => shape.radius = v);
                    Number("angle", v => shape.angle = v);
                    Take("scale", v => { var s = TypeParser.ParseVector3(AsText(v)); return () => shape.scale = s; });
                    break;
                case "coloroverlifetime":
                    var col = ps.colorOverLifetime;
                    if (!props.ContainsKey("enabled")) changes.Add(() => col.enabled = true);
                    Bool("enabled", v => col.enabled = v);
                    known.Add("start");
                    known.Add("end");
                    if (HasBoth(props))
                    {
                        Color from = ReadColor(props["start"]), to = ReadColor(props["end"]);
                        var gradient = new Gradient();
                        gradient.SetKeys(new[] { new GradientColorKey(from, 0), new GradientColorKey(to, 1) },
                            new[] { new GradientAlphaKey(from.a, 0), new GradientAlphaKey(to.a, 1) });
                        changes.Add(() => col.color = gradient);
                        set.Add("start");
                        set.Add("end");
                    }
                    else note = "The colors themselves were not changed. Pass start and end (for example \"1,1,1,1\" and \"1,1,1,0\" to fade out).";
                    break;
                case "sizeoverlifetime":
                    var sol = ps.sizeOverLifetime;
                    if (!props.ContainsKey("enabled")) changes.Add(() => sol.enabled = true);
                    Bool("enabled", v => sol.enabled = v);
                    known.Add("start");
                    known.Add("end");
                    if (HasBoth(props))
                    {
                        float from = ReadNumber("start", props["start"]), to = ReadNumber("end", props["end"]);
                        changes.Add(() =>
                        {
                            sol.separateAxes = false;
                            sol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0, from, 1, to));
                        });
                        set.Add("start");
                        set.Add("end");
                    }
                    else note = "The sizes themselves were not changed. Pass start and end (times the start size, for example 1 and 0 to shrink away).";
                    break;
                case "velocityoverlifetime":
                    var vol = ps.velocityOverLifetime;
                    if (!props.ContainsKey("enabled")) changes.Add(() => vol.enabled = true);
                    Bool("enabled", v => vol.enabled = v);
                    Take("space", v =>
                    {
                        if (!Enum.TryParse<ParticleSystemSimulationSpace>(v.ToString(), true, out var space) || space == ParticleSystemSimulationSpace.Custom)
                            throw new ArgumentException($"Unknown space: {v}. Use Local or World. Nothing was changed.");
                        return () => vol.space = space;
                    });
                    var axes = new[] { vol.x, vol.y, vol.z };
                    int given = 0;
                    for (int i = 0; i < 3; i++)
                    {
                        string axis = "xyz"[i].ToString();
                        known.Add(axis);
                        if (!props.TryGetValue(axis, out var value) || value == null) continue;
                        axes[i] = ReadRange(axis, value);
                        set.Add(axis);
                        given++;
                    }
                    if (given > 0)
                    {
                        // Unity wants the same kind of value on all three axes.
                        for (int i = 0; i < 3; i++)
                        {
                            if (axes[i].mode == ParticleSystemCurveMode.Curve || axes[i].mode == ParticleSystemCurveMode.TwoCurves)
                                throw new ArgumentException($"The {"xyz"[i]} axis has a curve, which can't be mixed with numbers. Pass x, y and z. Nothing was changed.");
                            if (axes[i].mode == ParticleSystemCurveMode.Constant)
                                axes[i] = new ParticleSystem.MinMaxCurve(axes[i].constant, axes[i].constant);
                        }
                        changes.Add(() => { vol.x = axes[0]; vol.y = axes[1]; vol.z = axes[2]; });
                    }
                    else note = "The velocities themselves were not changed. Pass x, y and z (a number or [min, max]).";
                    break;
                default:
                    throw new ArgumentException($"Unknown module: {moduleName}. Use main, emission, shape, colorOverLifetime, sizeOverLifetime or velocityOverLifetime.");
            }
            foreach (string key in props.Keys)
                if (!known.Contains(key))
                    throw new ArgumentException($"Unknown property of {moduleName}: {key}. Available: {string.Join(", ", known)}. Nothing was changed.");
            if (changes.Count == 0)
                throw new ArgumentException($"properties is empty; nothing was changed. Available for {moduleName}: {string.Join(", ", known)}.");

            RecordUndo(ps, "Set Particle Module");
            // The duration can't be changed while the system plays.
            bool restart = set.Contains("duration") && ps.isPlaying;
            if (restart) ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            foreach (var change in changes) change();
            if (restart) ps.Play(false);

            EditorUtility.SetDirty(ps);
            var result = (Dictionary<string, object>)Success($"Updated {moduleName} module on {go.name}");
            result["propertiesSet"] = set;
            if (note != null && !(props.TryGetValue("enabled", out var on) && on is bool b2 && !b2)) result["warning"] = note;
            return result;
        }

        private static bool HasBoth(Dictionary<string, object> props)
        {
            bool start = props.TryGetValue("start", out var a) && a != null, end = props.TryGetValue("end", out var b) && b != null;
            if (start != end) throw new ArgumentException("start and end are needed together. Nothing was changed.");
            return start;
        }

        private static string AsText(object value) => value is List<object> list
            ? string.Join(",", list.ConvertAll(v => Convert.ToString(v, CultureInfo.InvariantCulture)))
            : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

        private static Color ReadColor(object value) => TypeParser.ParseColor(AsText(value));

        private static float ReadNumber(string key, object value)
        {
            if (value is bool || !float.TryParse(AsText(value), NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                throw new ArgumentException($"{key} needs a number, not '{AsText(value)}'. Nothing was changed.");
            return number;
        }

        /// <summary>A number, or [min, max] / {min, max} for a random value between the two.</summary>
        private static ParticleSystem.MinMaxCurve ReadRange(string key, object value)
        {
            if (value is List<object> list && list.Count == 2)
                return new ParticleSystem.MinMaxCurve(ReadNumber(key, list[0]), ReadNumber(key, list[1]));
            if (value is Dictionary<string, object> dict && dict.Count == 2 && dict.TryGetValue("min", out var min) && dict.TryGetValue("max", out var max))
                return new ParticleSystem.MinMaxCurve(ReadNumber(key, min), ReadNumber(key, max));
            if (value is List<object> || value is Dictionary<string, object>)
                throw new ArgumentException($"{key} needs a number, [min, max] or {{min, max}}. Nothing was changed.");
            return new ParticleSystem.MinMaxCurve(ReadNumber(key, value));
        }

        private static object GetParticleInfo(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            var ps = go.GetComponent<ParticleSystem>();
            if (ps == null)
                throw new ArgumentException($"No ParticleSystem on {go.name}");

            var main = ps.main;
            var emission = ps.emission;
            var shape = ps.shape;

            return new Dictionary<string, object>
            {
                { "name", go.name },
                { "isPlaying", ps.isPlaying },
                { "particleCount", ps.particleCount },
                { "main", new Dictionary<string, object>
                    {
                        { "duration", main.duration },
                        { "loop", main.loop },
                        { "maxParticles", main.maxParticles },
                        { "gravityModifier", main.gravityModifier.constant }
                    }
                },
                { "emission", new Dictionary<string, object>
                    {
                        { "enabled", emission.enabled },
                        { "rateOverTime", emission.rateOverTime.constant }
                    }
                },
                { "shape", new Dictionary<string, object>
                    {
                        { "enabled", shape.enabled },
                        { "shapeType", shape.shapeType.ToString() },
                        { "radius", shape.radius }
                    }
                }
            };
        }

        private static object AddParticleSubEmitter(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string subEmitterPath = GetStringParam(p, "sub_emitter_path");
            string typeStr = GetStringParam(p, "type", "Birth");

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");
            if (string.IsNullOrEmpty(subEmitterPath))
                throw new ArgumentException("sub_emitter_path is required");

            var go = FindGameObject(goPath);
            var ps = go.GetComponent<ParticleSystem>();
            if (ps == null)
                throw new ArgumentException($"No ParticleSystem on {go.name}");

            var subGo = FindGameObject(subEmitterPath);
            var subPs = subGo.GetComponent<ParticleSystem>();
            if (subPs == null)
                throw new ArgumentException($"No ParticleSystem on {subGo.name}");

            if (!Enum.TryParse<ParticleSystemSubEmitterType>(typeStr, true, out var subType))
                throw new ArgumentException($"Unknown type: {typeStr}. Use Birth, Collision, Death, Trigger or Manual. Nothing was changed.");

            RecordUndo(ps, "Add Sub Emitter");
            var subEmitters = ps.subEmitters;
            subEmitters.enabled = true;

            subEmitters.AddSubEmitter(subPs, subType, ParticleSystemSubEmitterProperties.InheritNothing);
            return Success($"Added sub-emitter {subGo.name} to {go.name} ({subType})");
        }

        private static object SetParticleRenderer(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string modeStr = GetStringParam(p, "render_mode");
            string materialPath = GetStringParam(p, "material_path");

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (renderer == null)
                throw new ArgumentException($"No ParticleSystemRenderer on {go.name}");

            // Everything is looked up before anything is changed.
            var mode = renderer.renderMode;
            if (!string.IsNullOrEmpty(modeStr) && !Enum.TryParse(modeStr, true, out mode))
                throw new ArgumentException($"Unknown render_mode: {modeStr}. Use Billboard, Stretch, HorizontalBillboard, VerticalBillboard or Mesh. Nothing was changed.");
            Material mat = null;
            if (!string.IsNullOrEmpty(materialPath))
            {
                mat = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
                if (mat == null) throw new ArgumentException($"Material not found at: {materialPath}. Nothing was changed.");
            }
            Mesh mesh = null;
            string meshPath = GetStringParam(p, "mesh_path");
            if (!string.IsNullOrEmpty(meshPath))
            {
                mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                if (mesh == null) throw new ArgumentException($"Mesh not found at: {meshPath}. Nothing was changed.");
            }

            RecordUndo(renderer, "Set Particle Renderer");
            renderer.renderMode = mode;
            if (mat != null) renderer.sharedMaterial = mat;
            if (mesh != null) renderer.mesh = mesh;

            EditorUtility.SetDirty(renderer);
            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "renderMode", renderer.renderMode.ToString() }
            };
        }

        /// <summary>
        /// The see-through particle material of the render pipeline. A system made by a script has none.
        /// Gives a warning when there is none to use.
        /// </summary>
        internal static string ApplyDefaultMaterial(ParticleSystemRenderer renderer)
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;
            var material = pipeline != null ? pipeline.defaultParticleMaterial
                : AssetDatabase.GetBuiltinExtraResource<Material>("Default-ParticleSystem.mat");
            if (material != null) renderer.sharedMaterial = material;
            return renderer.sharedMaterial != null ? null
                : "The render pipeline has no default particle material, so the particles show pink. Assign one with set_particle_renderer.";
        }

        private static readonly string[] Presets = { "fire", "smoke", "sparkle", "rain", "explosion" };

        private static void ApplyPreset(ParticleSystem ps, string preset)
        {
            var main = ps.main;
            var emission = ps.emission;
            var shape = ps.shape;

            switch (preset.ToLower())
            {
                case "fire":
                    main.startLifetime = 1.5f;
                    main.startSpeed = 2f;
                    main.startSize = 0.5f;
                    main.startColor = new Color(1f, 0.5f, 0.1f, 1f);
                    main.gravityModifier = -0.2f;
                    main.maxParticles = 200;
                    emission.rateOverTime = 50;
                    shape.shapeType = ParticleSystemShapeType.Cone;
                    shape.angle = 15f;
                    shape.radius = 0.3f;
                    break;
                case "smoke":
                    main.startLifetime = 4f;
                    main.startSpeed = 0.5f;
                    main.startSize = 1f;
                    main.startColor = new Color(0.6f, 0.6f, 0.6f, 0.5f);
                    main.gravityModifier = -0.05f;
                    main.maxParticles = 100;
                    emission.rateOverTime = 15;
                    shape.shapeType = ParticleSystemShapeType.Cone;
                    shape.angle = 25f;
                    break;
                case "sparkle":
                    main.startLifetime = 0.5f;
                    main.startSpeed = 5f;
                    main.startSize = 0.1f;
                    main.startColor = new Color(1f, 0.95f, 0.6f, 1f);
                    main.gravityModifier = 0.5f;
                    main.maxParticles = 300;
                    emission.rateOverTime = 100;
                    shape.shapeType = ParticleSystemShapeType.Sphere;
                    shape.radius = 0.5f;
                    break;
                case "rain":
                    main.startLifetime = 1.5f;
                    main.startSpeed = 15f;
                    main.startSize = 0.05f;
                    main.startColor = new Color(0.7f, 0.8f, 1f, 0.6f);
                    main.gravityModifier = 1f;
                    main.maxParticles = 1000;
                    emission.rateOverTime = 300;
                    shape.shapeType = ParticleSystemShapeType.Box;
                    // Turned to face down: Z points to the ground.
                    shape.scale = new Vector3(20, 20, 0);
                    shape.position = new Vector3(0, 0, -10);
                    break;
                case "explosion":
                    main.startLifetime = 1f;
                    main.startSpeed = 10f;
                    main.startSize = 0.3f;
                    main.startColor = new Color(1f, 0.6f, 0.2f, 1f);
                    main.gravityModifier = 0.5f;
                    main.maxParticles = 500;
                    main.loop = false;
                    main.duration = 0.5f;
                    emission.rateOverTime = 0;
                    var burst = new ParticleSystem.Burst(0f, 100);
                    emission.SetBursts(new[] { burst });
                    shape.shapeType = ParticleSystemShapeType.Sphere;
                    shape.radius = 0.1f;
                    break;
            }
        }
    }
}
