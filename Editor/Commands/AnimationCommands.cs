using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace UnityMcpPro
{
    public class AnimationCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_animation_clip", CreateAnimationClip);
            router.Register("add_animation_keyframe", AddAnimationKeyframe);
            router.Register("get_animation_clip_info", GetAnimationClipInfo);
            router.Register("create_animator_controller", CreateAnimatorController);
            router.Register("add_animator_state", AddAnimatorState);
            router.Register("add_animator_transition", AddAnimatorTransition);
            router.Register("set_animator_parameter", SetAnimatorParameter);
        }

        private static object CreateAnimationClip(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_animation_clip");
            string path = GetStringParam(p, "path");
            float length = GetFloatParam(p, "length", 1f);
            bool loop = GetBoolParam(p, "loop");

            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");

            if (!path.EndsWith(".anim"))
                path += ".anim";
            RefuseOverwrite(p, path);

            var clip = new AnimationClip();

            if (loop)
            {
                var settings = AnimationUtility.GetAnimationClipSettings(clip);
                settings.loopTime = true;
                AnimationUtility.SetAnimationClipSettings(clip, settings);
            }

            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);

            AssetDatabase.CreateAsset(clip, path);
            AssetDatabase.SaveAssets();

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", path },
                { "length", clip.length },
                { "loop", loop }
            };
            if (p.ContainsKey("length") && !Mathf.Approximately(length, clip.length))
                result["warning"] = "Unity has no length setting for a clip: it ends at its last key, and an empty one counts as 1 second. " +
                    $"For {length.ToString(System.Globalization.CultureInfo.InvariantCulture)} seconds, add a key at that time with add_animation_keyframe.";
            return result;
        }

        private static object AddAnimationKeyframe(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_animation_keyframe");
            string clipPath = GetStringParam(p, "clip_path");
            string propertyPath = GetStringParam(p, "property_path");
            string componentType = GetStringParam(p, "component_type");
            float time = GetFloatParam(p, "time");

            if (string.IsNullOrEmpty(clipPath))
                throw new ArgumentException("clip_path is required");
            if (string.IsNullOrEmpty(propertyPath))
                throw new ArgumentException("property_path is required");
            if (string.IsNullOrEmpty(componentType))
                throw new ArgumentException("component_type is required");
            if (!p.TryGetValue("value", out var given) || given == null)
                throw new ArgumentException("value is required");

            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
            if (clip == null)
                throw new ArgumentException($"Animation clip not found at: {clipPath}");

            float value = GetFloatParam(p, "value");

            var type = componentType == "GameObject" ? typeof(GameObject) : TypeParser.FindComponentType(componentType);
            if (type == null)
                throw new ArgumentException($"Component type not found: {componentType}. Nothing was changed.");
            if (time < 0) throw new ArgumentException("time must be 0 or more");
            if (typeof(Transform).IsAssignableFrom(type))
            {
                // The names Unity itself stores.
                propertyPath = System.Text.RegularExpressions.Regex.Replace(propertyPath, @"^local(Position|Rotation|Scale)\.", "m_Local$1.");
                propertyPath = System.Text.RegularExpressions.Regex.Replace(propertyPath, @"^localEulerAngles\.", "localEulerAnglesRaw.");
            }
            var binding = EditorCurveBinding.FloatCurve("", type, propertyPath);
            var existingCurve = AnimationUtility.GetEditorCurve(clip, binding);
            var curve = existingCurve ?? new AnimationCurve();

            // AddKey does nothing when there is already a key at this time.
            int at = -1;
            if (curve.AddKey(new Keyframe(time, value)) < 0)
            {
                at = 0;
                for (int i = 1; i < curve.length; i++)
                    if (Mathf.Abs(curve[i].time - time) < Mathf.Abs(curve[at].time - time)) at = i;
                var key = curve[at];
                key.value = value;
                curve.MoveKey(at, key);
            }
            AnimationUtility.SetEditorCurve(clip, binding, curve);

            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssets();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "clip", clip.name },
                { "property", propertyPath },
                { "time", time },
                { "value", value },
                { "changedExistingKey", at >= 0 },
                { "keyCount", curve.length }
            };
        }

        private static object GetAnimationClipInfo(Dictionary<string, object> p)
        {
            string clipPath = GetStringParam(p, "clip_path");
            if (string.IsNullOrEmpty(clipPath))
                throw new ArgumentException("clip_path is required");

            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
            if (clip == null)
                throw new ArgumentException($"Animation clip not found at: {clipPath}");

            var bindings = AnimationUtility.GetCurveBindings(clip);
            var curves = new List<object>();

            foreach (var binding in bindings)
            {
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                var keys = new List<object>();
                if (curve != null)
                {
                    foreach (var key in curve.keys)
                    {
                        keys.Add(new Dictionary<string, object>
                        {
                            { "time", key.time },
                            { "value", key.value }
                        });
                    }
                }

                curves.Add(new Dictionary<string, object>
                {
                    { "path", binding.path },
                    { "propertyName", binding.propertyName },
                    { "type", binding.type.Name },
                    { "keyframes", keys }
                });
            }

            var settings = AnimationUtility.GetAnimationClipSettings(clip);

            return new Dictionary<string, object>
            {
                { "name", clip.name },
                { "length", clip.length },
                { "frameRate", clip.frameRate },
                { "loop", settings.loopTime },
                { "curves", curves }
            };
        }

        private static object CreateAnimatorController(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_animator_controller");
            string path = GetStringParam(p, "path");
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");

            if (!path.EndsWith(".controller"))
                path += ".controller";
            string wantedDefault = GetStringParam(p, "default_state");
            if (!string.IsNullOrEmpty(wantedDefault) && Array.IndexOf(GetStringListParam(p, "states") ?? new string[0], wantedDefault) < 0)
                throw new ArgumentException($"default_state '{wantedDefault}' is not in states; nothing was created.");
            RefuseOverwrite(p, path);

            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);

            var controller = AnimatorController.CreateAnimatorControllerAtPath(path);

            var stateNames = GetStringListParam(p, "states");
            string defaultState = GetStringParam(p, "default_state");
            var stateMachine = controller.layers[0].stateMachine;

            if (stateNames != null)
            {
                foreach (var stateName in stateNames)
                {
                    var state = stateMachine.AddState(stateName);
                    if (stateName == defaultState)
                        stateMachine.defaultState = state;
                }
            }

            AssetDatabase.SaveAssets();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "path", path },
                { "stateCount", stateMachine.states.Length }
            };
        }

        private static object AddAnimatorState(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_animator_state");
            string controllerPath = GetStringParam(p, "controller_path");
            string stateName = GetStringParam(p, "state_name");
            string clipPath = GetStringParam(p, "clip_path");
            int layer = GetIntParam(p, "layer", 0);

            if (string.IsNullOrEmpty(controllerPath))
                throw new ArgumentException("controller_path is required");
            if (string.IsNullOrEmpty(stateName))
                throw new ArgumentException("state_name is required");

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
                throw new ArgumentException($"Animator controller not found at: {controllerPath}");

            if (layer < 0 || layer >= controller.layers.Length)
                throw new ArgumentException($"Layer {layer} does not exist");

            AnimationClip clip = null;
            if (!string.IsNullOrEmpty(clipPath))
            {
                clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
                if (clip == null) throw new ArgumentException($"Animation clip not found at: {clipPath}. Nothing was changed.");
            }

            // AddState would make a second one with a number behind its name.
            var stateMachine = controller.layers[layer].stateMachine;
            AnimatorState state = null;
            foreach (var child in stateMachine.states)
                if (child.state.name == stateName) state = child.state;
            bool existed = state != null;
            if (!existed) state = stateMachine.AddState(stateName);
            string before = state.motion != null ? state.motion.name : null;

            if (clip != null)
            {
                RecordUndo(state, "Set Animator State Clip");
                state.motion = clip;
                EditorUtility.SetDirty(state);
            }

            AssetDatabase.SaveAssets();

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "state", state.name },
                { "created", !existed },
                { "controller", controller.name },
                { "hasClip", state.motion != null }
            };
            if (existed)
                result["message"] = clip == null ? $"State '{state.name}' was already there; nothing was changed."
                    : $"State '{state.name}' was already there; its motion is now '{clip.name}'" + (before != null ? $" instead of '{before}'." : ".");
            return result;
        }

        private static object AddAnimatorTransition(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_animator_transition");
            string controllerPath = GetStringParam(p, "controller_path");
            string fromState = GetStringParam(p, "from_state");
            string toState = GetStringParam(p, "to_state");
            bool hasExitTime = GetBoolParam(p, "has_exit_time", true);
            int layer = GetIntParam(p, "layer", 0);

            if (string.IsNullOrEmpty(controllerPath))
                throw new ArgumentException("controller_path is required");
            if (string.IsNullOrEmpty(fromState))
                throw new ArgumentException("from_state is required");
            if (string.IsNullOrEmpty(toState))
                throw new ArgumentException("to_state is required");

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
                throw new ArgumentException($"Animator controller not found at: {controllerPath}");

            if (layer < 0 || layer >= controller.layers.Length)
                throw new ArgumentException($"Layer {layer} does not exist");
            var stateMachine = controller.layers[layer].stateMachine;
            AnimatorState srcState = null, dstState = null;

            foreach (var cs in stateMachine.states)
            {
                if (cs.state.name == fromState) srcState = cs.state;
                if (cs.state.name == toState) dstState = cs.state;
            }

            if (srcState == null) throw new ArgumentException($"State not found: {fromState}");
            if (dstState == null) throw new ArgumentException($"State not found: {toState}");

            // All conditions are read before the transition is made.
            var parsed = new List<AnimatorCondition>();
            var warnings = new List<string>();
            var conditions = GetDictParam(p, "conditions");
            if (conditions != null)
                foreach (var kvp in conditions)
                {
                    var parameter = Array.Find(controller.parameters, c => c.name == kvp.Key);
                    if (parameter == null)
                        throw new ArgumentException($"The controller has no parameter '{kvp.Key}'. Add it with set_animator_parameter first; no transition was made.");
                    string text = Convert.ToString(kvp.Value, CultureInfo.InvariantCulture) ?? "";
                    parsed.Add(ParseCondition(parameter.name, parameter.type, text, out string warning));
                    if (warning != null) warnings.Add(warning);
                }

            var transition = srcState.AddTransition(dstState);
            transition.hasExitTime = hasExitTime;
            foreach (var condition in parsed)
                transition.AddCondition(condition.mode, condition.threshold, condition.parameter);

            AssetDatabase.SaveAssets();

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "from", fromState },
                { "to", toState },
                { "hasExitTime", hasExitTime },
                { "conditions", transition.conditions.Select(c => (object)(c.mode == AnimatorConditionMode.If ? c.parameter
                    : c.mode == AnimatorConditionMode.IfNot ? "not " + c.parameter
                    : $"{c.parameter} {c.mode} {c.threshold.ToString(CultureInfo.InvariantCulture)}")).ToList() }
            };
            if (warnings.Count > 0) result["warnings"] = warnings;
            return result;
        }

        internal static AnimatorCondition ParseCondition(string name, AnimatorControllerParameterType type, string text, out string warning)
        {
            warning = null;
            AnimatorCondition Make(AnimatorConditionMode mode, float threshold = 0)
                => new AnimatorCondition { mode = mode, threshold = threshold, parameter = name };

            text = text.Trim();
            string op = new[] { ">=", "<=", "==", "!=", ">", "<", "=" }.FirstOrDefault(o => text.StartsWith(o)) ?? "";
            string value = text.Substring(op.Length).Trim();

            if (type == AnimatorControllerParameterType.Trigger)
            {
                if (value.Length == 0 && op.Length == 0 || op.Length == 0 && value.Equals("true", StringComparison.OrdinalIgnoreCase)) return Make(AnimatorConditionMode.If);
                throw new ArgumentException($"'{name}' is a Trigger, so its condition can only be 'true', not '{text}'; no transition was made.");
            }
            if (type == AnimatorControllerParameterType.Bool)
            {
                bool wanted = true;
                if ((value.Length > 0 && !bool.TryParse(value, out wanted)) || op.StartsWith(">") || op.StartsWith("<") || (value.Length == 0 && op.Length > 0))
                    throw new ArgumentException($"'{name}' is a Bool, so its condition is 'true' or 'false', not '{text}'; no transition was made.");
                return Make(wanted != (op == "!=") ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot);
            }

            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                throw new ArgumentException($"Could not read the condition '{text}' of '{name}'. Use for example '>0.5', '<2'" +
                    (type == AnimatorControllerParameterType.Int ? ", '>=1', '==2' or '!=3'" : "") + "; no transition was made.");

            if (type == AnimatorControllerParameterType.Int)
            {
                if (number != Mathf.Floor(number))
                    throw new ArgumentException($"'{name}' is an Int, so '{text}' needs a whole number; no transition was made.");
                switch (op)
                {
                    case ">": return Make(AnimatorConditionMode.Greater, number);
                    case "<": return Make(AnimatorConditionMode.Less, number);
                    case ">=": return Make(AnimatorConditionMode.Greater, number - 1);
                    case "<=": return Make(AnimatorConditionMode.Less, number + 1);
                    case "!=": return Make(AnimatorConditionMode.NotEqual, number);
                    default: return Make(AnimatorConditionMode.Equals, number);
                }
            }

            if (op != ">" && op != "<" && op != ">=" && op != "<=")
                throw new ArgumentException($"'{name}' is a Float, and Unity can only compare those with > and <, not '{text}'; no transition was made.");
            if (op.Length == 2)
                warning = $"Unity has no {op} for Float parameters; '{name}' uses {op[0]} {value}.";
            return Make(op[0] == '>' ? AnimatorConditionMode.Greater : AnimatorConditionMode.Less, number);
        }

        private static object SetAnimatorParameter(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_animator_parameter");
            string controllerPath = GetStringParam(p, "controller_path");
            string paramName = GetStringParam(p, "name");
            string typeStr = GetStringParam(p, "type", "Bool");

            if (string.IsNullOrEmpty(controllerPath))
                throw new ArgumentException("controller_path is required");
            if (string.IsNullOrEmpty(paramName))
                throw new ArgumentException("name is required");

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
                throw new ArgumentException($"Animator controller not found at: {controllerPath}");

            AnimatorControllerParameterType paramType;
            switch (typeStr.ToLower())
            {
                case "float": paramType = AnimatorControllerParameterType.Float; break;
                case "int": paramType = AnimatorControllerParameterType.Int; break;
                case "trigger": paramType = AnimatorControllerParameterType.Trigger; break;
                case "bool": paramType = AnimatorControllerParameterType.Bool; break;
                default: throw new ArgumentException($"Unknown type: {typeStr}. Use Bool, Float, Int or Trigger. Nothing was changed.");
            }

            // AddParameter would make a second one with a number behind its name.
            var existing = Array.Find(controller.parameters, c => c.name == paramName);
            bool typeGiven = !string.IsNullOrEmpty(GetStringParam(p, "type"));
            if (existing != null && !typeGiven) paramType = existing.type;
            bool typeChanged = existing != null && existing.type != paramType;
            bool hasDefault = p.TryGetValue("default_value", out var given) && given != null;
            if (hasDefault && paramType == AnimatorControllerParameterType.Trigger)
                throw new ArgumentException("A Trigger has no default value. Nothing was changed.");

            double defaultNumber = 0;
            bool defaultOn = false;
            if (hasDefault)
            {
                string text = Convert.ToString(given, CultureInfo.InvariantCulture);
                bool read = paramType == AnimatorControllerParameterType.Bool ? bool.TryParse(text, out defaultOn)
                    : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out defaultNumber) &&
                        (paramType == AnimatorControllerParameterType.Int
                            ? defaultNumber == Math.Floor(defaultNumber) && defaultNumber >= int.MinValue && defaultNumber <= int.MaxValue
                            : Math.Abs(defaultNumber) <= float.MaxValue);
                if (!read)
                    throw new ArgumentException($"default_value '{text}' does not fit the type {paramType}. Nothing was changed.");
            }

            if (existing == null) controller.AddParameter(paramName, paramType);
            else if (typeChanged)
            {
                var all = controller.parameters;
                foreach (var one in all)
                    if (one.name == paramName) one.type = paramType;
                controller.parameters = all;
            }

            if (hasDefault)
            {
                var parameters = controller.parameters;
                for (int i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].name == paramName)
                    {
                        switch (paramType)
                        {
                            case AnimatorControllerParameterType.Float:
                                parameters[i].defaultFloat = (float)defaultNumber;
                                break;
                            case AnimatorControllerParameterType.Int:
                                parameters[i].defaultInt = (int)defaultNumber;
                                break;
                            case AnimatorControllerParameterType.Bool:
                                parameters[i].defaultBool = defaultOn;
                                break;
                        }
                        controller.parameters = parameters;
                        break;
                    }
                }
            }

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "controller", controller.name },
                { "parameter", paramName },
                { "created", existing == null },
                { "type", paramType.ToString() }
            };
            if (typeChanged)
                result["warning"] = $"The type of '{paramName}' was changed. Transitions that use it keep their old conditions; check them.";
            return result;
        }
    }
}
