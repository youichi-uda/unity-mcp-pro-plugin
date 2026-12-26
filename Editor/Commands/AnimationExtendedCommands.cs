using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace UnityMcpPro
{
    public class AnimationExtendedCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_blend_tree", CreateBlendTree);
            router.Register("set_blend_tree_motion", SetBlendTreeMotion);
            router.Register("add_animation_layer", AddAnimationLayer);
            router.Register("set_avatar_mask", SetAvatarMask);
            router.Register("get_animator_info", GetAnimatorInfo);
        }

        private static object CreateBlendTree(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_blend_tree");
            string controllerPath = GetStringParam(p, "controller_path");
            string stateName = GetStringParam(p, "state_name");
            string blendTypeStr = GetStringParam(p, "blend_type", "Simple1D");
            string parameter = GetStringParam(p, "parameter");

            if (string.IsNullOrEmpty(controllerPath))
                throw new ArgumentException("controller_path is required");
            if (string.IsNullOrEmpty(stateName))
                throw new ArgumentException("state_name is required");
            if (string.IsNullOrEmpty(parameter))
                throw new ArgumentException("parameter is required");

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
                throw new ArgumentException($"Animator controller not found at: {controllerPath}");

            if (!Enum.TryParse<BlendTreeType>(blendTypeStr, true, out var blendType) || !Enum.IsDefined(typeof(BlendTreeType), blendType))
                throw new ArgumentException($"Unknown blend_type: {blendTypeStr}. Use {string.Join(", ", Enum.GetNames(typeof(BlendTreeType)))}. Nothing was changed.");
            bool flat = blendType != BlendTreeType.Simple1D && blendType != BlendTreeType.Direct;
            foreach (var param in controller.parameters)
                if ((param.name == parameter || flat && param.name == parameter + "Y") && param.type != AnimatorControllerParameterType.Float)
                    throw new ArgumentException($"The parameter '{param.name}' is of type {param.type}, and a blend tree only works with a Float. Use another name. Nothing was changed.");

            // Find the state across all layers
            AnimatorState targetState = null;
            int foundLayer = -1;
            for (int li = 0; li < controller.layers.Length; li++)
            {
                var stateMachine = controller.layers[li].stateMachine;
                foreach (var cs in stateMachine.states)
                {
                    if (cs.state.name == stateName)
                    {
                        targetState = cs.state;
                        foundLayer = li;
                        break;
                    }
                }
                if (targetState != null) break;
            }

            if (targetState == null)
                throw new ArgumentException($"State not found: {stateName}");

            // Ensure the parameter exists on the controller
            bool paramExists = false;
            foreach (var param in controller.parameters)
            {
                if (param.name == parameter)
                {
                    paramExists = true;
                    break;
                }
            }
            if (!paramExists)
            {
                controller.AddParameter(parameter, AnimatorControllerParameterType.Float);
            }

            // Create blend tree and assign to state
            var blendTree = new BlendTree();
            blendTree.name = stateName + " BlendTree";
            blendTree.blendType = blendType;
            blendTree.blendParameter = parameter;

            // For 2D blend trees, set the second parameter to the same by default
            if (flat)
            {
                blendTree.blendParameterY = parameter + "Y";
                bool paramYExists = false;
                foreach (var param in controller.parameters)
                {
                    if (param.name == parameter + "Y")
                    {
                        paramYExists = true;
                        break;
                    }
                }
                if (!paramYExists)
                {
                    controller.AddParameter(parameter + "Y", AnimatorControllerParameterType.Float);
                }
            }

            // Add blend tree as sub-asset of the controller
            AssetDatabase.AddObjectToAsset(blendTree, controllerPath);
            var replaced = targetState.motion;
            RecordUndo(targetState, "Create Blend Tree");
            targetState.motion = blendTree;

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "controller", controller.name },
                { "state", stateName },
                { "blendType", blendType.ToString() },
                { "parameter", parameter },
                { "layer", foundLayer }
            };
            if (flat) result["parameterY"] = blendTree.blendParameterY;
            if (replaced != null)
            {
                result["replacedMotion"] = replaced.name;
                result["warning"] = $"State '{stateName}' played '{replaced.name}' before and now plays the new, empty blend tree. " +
                    (replaced is BlendTree old ? $"That was a blend tree with {old.children.Length} motion(s). To get it back, use perform_undo now."
                        : $"Add '{replaced.name}' to it with set_blend_tree_motion if it is still needed.");
            }
            return result;
        }

        private static object SetBlendTreeMotion(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_blend_tree_motion");
            string controllerPath = GetStringParam(p, "controller_path");
            string stateName = GetStringParam(p, "state_name");
            string clipPath = GetStringParam(p, "clip_path");
            float threshold = GetFloatParam(p, "threshold");
            string positionStr = GetStringParam(p, "position");

            if (string.IsNullOrEmpty(controllerPath))
                throw new ArgumentException("controller_path is required");
            if (string.IsNullOrEmpty(stateName))
                throw new ArgumentException("state_name is required");
            if (string.IsNullOrEmpty(clipPath))
                throw new ArgumentException("clip_path is required");

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
                throw new ArgumentException($"Animator controller not found at: {controllerPath}");

            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
            if (clip == null)
                throw new ArgumentException($"Animation clip not found at: {clipPath}");

            // Find the state and its blend tree
            BlendTree blendTree = null;
            foreach (var layer in controller.layers)
            {
                foreach (var cs in layer.stateMachine.states)
                {
                    if (cs.state.name == stateName)
                    {
                        blendTree = cs.state.motion as BlendTree;
                        break;
                    }
                }
                if (blendTree != null) break;
            }

            if (blendTree == null)
                throw new ArgumentException($"BlendTree not found in state: {stateName}. Create one first with create_blend_tree.");

            // A Direct tree has neither thresholds nor positions: a parameter is the weight of each motion.
            bool direct = blendTree.blendType == BlendTreeType.Direct;
            bool flat = !direct && blendTree.blendType != BlendTreeType.Simple1D;
            if (flat && string.IsNullOrEmpty(positionStr))
                throw new ArgumentException($"This blend tree is {blendTree.blendType}, so position ('x,y') is needed; nothing was added.");
            if (!flat && !direct && (!p.TryGetValue("threshold", out var given) || given == null))
                throw new ArgumentException("This blend tree is Simple1D, so threshold is needed: the value of the parameter at which this motion plays alone. Nothing was added.");
            string weight = GetStringParam(p, "parameter");
            if (!direct && !string.IsNullOrEmpty(weight))
                throw new ArgumentException($"parameter is only for Direct blend trees, and this one is {blendTree.blendType}; nothing was added.");
            if (direct && !controller.parameters.Any(c => c.type == AnimatorControllerParameterType.Float && c.name == weight))
                throw new ArgumentException("This blend tree is Direct, so parameter is needed: the Float parameter that is the weight of this motion. The controller has: " +
                    string.Join(", ", controller.parameters.Where(c => c.type == AnimatorControllerParameterType.Float).Select(c => c.name)) + ". Nothing was added.");
            RecordUndo(blendTree, "Add Blend Tree Motion");
            if (direct)
            {
                blendTree.AddChild(clip);
                var children = blendTree.children;
                children[children.Length - 1].directBlendParameter = weight;
                blendTree.children = children;
            }
            else if (flat)
            {
                // 2D blend tree - parse position
                var parts = positionStr.Split(',');
                if (parts.Length != 2)
                    throw new ArgumentException("position must be 'x,y' format");

                float px = float.Parse(parts[0].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                float py = float.Parse(parts[1].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                blendTree.AddChild(clip, new Vector2(px, py));
            }
            else
            {
                // Otherwise Unity spreads the values evenly from 0 to 1.
                blendTree.useAutomaticThresholds = false;
                blendTree.AddChild(clip, threshold);
                // Unity blends between neighbours, so the order matters.
                blendTree.children = blendTree.children.OrderBy(c => c.threshold).ToArray();
            }

            EditorUtility.SetDirty(blendTree);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "state", stateName },
                { "clip", clip.name },
                { "threshold", threshold },
                { "motions", blendTree.children.Select(c => (object)((c.motion != null ? c.motion.name : "(none)") + " at " +
                    (direct ? c.directBlendParameter : flat ? c.position.x.ToString(CultureInfo.InvariantCulture) + "," + c.position.y.ToString(CultureInfo.InvariantCulture)
                        : c.threshold.ToString(CultureInfo.InvariantCulture)))).ToList() },
                { "childCount", blendTree.children.Length }
            };
        }

        private static object AddAnimationLayer(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_animation_layer");
            string controllerPath = GetStringParam(p, "controller_path");
            string layerName = GetStringParam(p, "layer_name");
            float weight = GetFloatParam(p, "weight", 1f);
            string blendingStr = GetStringParam(p, "blending", "Override");
            string avatarMaskPath = GetStringParam(p, "avatar_mask_path");

            if (string.IsNullOrEmpty(controllerPath))
                throw new ArgumentException("controller_path is required");
            if (string.IsNullOrEmpty(layerName))
                throw new ArgumentException("layer_name is required");

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
                throw new ArgumentException($"Animator controller not found at: {controllerPath}");

            AnimatorLayerBlendingMode blendingMode;
            switch (blendingStr.ToLower())
            {
                case "additive": blendingMode = AnimatorLayerBlendingMode.Additive; break;
                case "override":
                default: blendingMode = AnimatorLayerBlendingMode.Override; break;
            }

            var newLayer = new AnimatorControllerLayer
            {
                name = layerName,
                defaultWeight = weight,
                blendingMode = blendingMode,
                stateMachine = new AnimatorStateMachine()
            };
            newLayer.stateMachine.name = layerName;
            newLayer.stateMachine.hideFlags = HideFlags.HideInHierarchy;

            if (!string.IsNullOrEmpty(avatarMaskPath))
            {
                var mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(avatarMaskPath);
                if (mask == null)
                    throw new ArgumentException($"AvatarMask not found at: {avatarMaskPath}");
                newLayer.avatarMask = mask;
            }

            // Add state machine as sub-asset
            AssetDatabase.AddObjectToAsset(newLayer.stateMachine, controllerPath);

            controller.AddLayer(newLayer);

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "controller", controller.name },
                { "layer", layerName },
                { "layerIndex", controller.layers.Length - 1 },
                { "weight", weight },
                { "blending", blendingStr },
                { "hasAvatarMask", !string.IsNullOrEmpty(avatarMaskPath) }
            };
        }

        private static object SetAvatarMask(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_avatar_mask");
            string path = GetStringParam(p, "path");
            var bodyParts = GetDictParam(p, "body_parts");

            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");
            if (bodyParts == null || bodyParts.Count == 0)
                throw new ArgumentException("body_parts is required");

            if (!path.EndsWith(".mask"))
                path += ".mask";
            RefuseOverwrite(p, path);

            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);

            var mask = new AvatarMask();

            // Map of body part names to AvatarMaskBodyPart enum values
            var bodyPartMap = new Dictionary<string, AvatarMaskBodyPart>(StringComparer.OrdinalIgnoreCase)
            {
                { "Root", AvatarMaskBodyPart.Root },
                { "Body", AvatarMaskBodyPart.Body },
                { "Head", AvatarMaskBodyPart.Head },
                { "LeftLeg", AvatarMaskBodyPart.LeftLeg },
                { "RightLeg", AvatarMaskBodyPart.RightLeg },
                { "LeftArm", AvatarMaskBodyPart.LeftArm },
                { "RightArm", AvatarMaskBodyPart.RightArm },
                { "LeftFingers", AvatarMaskBodyPart.LeftFingers },
                { "RightFingers", AvatarMaskBodyPart.RightFingers },
                { "LeftFootIK", AvatarMaskBodyPart.LeftFootIK },
                { "RightFootIK", AvatarMaskBodyPart.RightFootIK },
                { "LeftHandIK", AvatarMaskBodyPart.LeftHandIK },
                { "RightHandIK", AvatarMaskBodyPart.RightHandIK }
            };

            // Default all parts to active
            for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
            {
                mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, true);
            }

            // Apply user-specified body parts
            var appliedParts = new List<string>();
            foreach (var kvp in bodyParts)
            {
                if (bodyPartMap.TryGetValue(kvp.Key, out var part))
                {
                    bool active;
                    if (kvp.Value is bool b) active = b;
                    else if (!bool.TryParse(kvp.Value?.ToString(), out active))
                        throw new ArgumentException($"{kvp.Key} must be true or false. Nothing was created.");

                    mask.SetHumanoidBodyPartActive(part, active);
                    appliedParts.Add($"{kvp.Key}={active}");
                }
                else
                {
                    throw new ArgumentException($"Unknown body part: {kvp.Key}. Available: Root, Body, Head, LeftLeg, RightLeg, LeftArm, RightArm, LeftFingers, RightFingers, LeftFootIK, RightFootIK, LeftHandIK, RightHandIK");
                }
            }

            AssetDatabase.CreateAsset(mask, path);
            AssetDatabase.SaveAssets();

            var activeParts = new List<string>();
            foreach (var kvp in bodyPartMap)
                if (mask.GetHumanoidBodyPartActive(kvp.Value)) activeParts.Add(kvp.Key);
            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", path },
                { "bodyParts", appliedParts },
                { "activeParts", activeParts }
            };
            if (activeParts.Count == bodyPartMap.Count)
                result["warning"] = "Every body part is active, because parts that are not listed stay on. To limit the mask to some parts, pass false for all the others.";
            return result;
        }

        private static object GetAnimatorInfo(Dictionary<string, object> p)
        {
            string controllerPath = GetStringParam(p, "controller_path");

            if (string.IsNullOrEmpty(controllerPath))
                throw new ArgumentException("controller_path is required");

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
                throw new ArgumentException($"Animator controller not found at: {controllerPath}");

            // Parameters
            var parameters = new List<object>();
            foreach (var param in controller.parameters)
            {
                var paramInfo = new Dictionary<string, object>
                {
                    { "name", param.name },
                    { "type", param.type.ToString() }
                };
                switch (param.type)
                {
                    case AnimatorControllerParameterType.Float:
                        paramInfo["defaultValue"] = param.defaultFloat;
                        break;
                    case AnimatorControllerParameterType.Int:
                        paramInfo["defaultValue"] = param.defaultInt;
                        break;
                    case AnimatorControllerParameterType.Bool:
                        paramInfo["defaultValue"] = param.defaultBool;
                        break;
                }
                parameters.Add(paramInfo);
            }

            // Layers
            var layers = new List<object>();
            for (int li = 0; li < controller.layers.Length; li++)
            {
                var layer = controller.layers[li];
                var stateMachine = layer.stateMachine;

                // States
                var states = new List<object>();
                foreach (var cs in stateMachine.states)
                {
                    var stateInfo = new Dictionary<string, object>
                    {
                        { "name", cs.state.name },
                        { "speed", cs.state.speed },
                        { "tag", cs.state.tag },
                        { "hasMotion", cs.state.motion != null },
                        { "isDefault", stateMachine.defaultState == cs.state }
                    };

                    if (cs.state.motion != null)
                    {
                        stateInfo["motionName"] = cs.state.motion.name;
                        stateInfo["motionType"] = cs.state.motion is BlendTree ? "BlendTree" : "AnimationClip";

                        // Blend tree details
                        if (cs.state.motion is BlendTree bt)
                        {
                            var btChildren = new List<object>();
                            foreach (var child in bt.children)
                            {
                                btChildren.Add(new Dictionary<string, object>
                                {
                                    { "motion", child.motion != null ? child.motion.name : "(none)" },
                                    { "threshold", child.threshold },
                                    { "position", $"{child.position.x},{child.position.y}" }
                                });
                            }
                            stateInfo["blendTree"] = new Dictionary<string, object>
                            {
                                { "blendType", bt.blendType.ToString() },
                                { "blendParameter", bt.blendParameter },
                                { "blendParameterY", bt.blendParameterY },
                                { "children", btChildren }
                            };
                        }
                    }

                    // Transitions from this state
                    var transitions = new List<object>();
                    foreach (var t in cs.state.transitions)
                    {
                        var transInfo = new Dictionary<string, object>
                        {
                            { "destinationState", t.destinationState != null ? t.destinationState.name : "(exit)" },
                            { "hasExitTime", t.hasExitTime },
                            { "exitTime", t.exitTime },
                            { "duration", t.duration },
                            { "hasFixedDuration", t.hasFixedDuration }
                        };

                        var conditions = new List<object>();
                        foreach (var c in t.conditions)
                        {
                            conditions.Add(new Dictionary<string, object>
                            {
                                { "parameter", c.parameter },
                                { "mode", c.mode.ToString() },
                                { "threshold", c.threshold }
                            });
                        }
                        transInfo["conditions"] = conditions;
                        transitions.Add(transInfo);
                    }
                    stateInfo["transitions"] = transitions;

                    states.Add(stateInfo);
                }

                var layerInfo = new Dictionary<string, object>
                {
                    { "name", layer.name },
                    { "index", li },
                    { "weight", layer.defaultWeight },
                    { "blendingMode", layer.blendingMode.ToString() },
                    { "hasAvatarMask", layer.avatarMask != null },
                    { "avatarMask", layer.avatarMask != null ? layer.avatarMask.name : null },
                    { "states", states },
                    { "stateCount", stateMachine.states.Length }
                };

                layers.Add(layerInfo);
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "name", controller.name },
                { "path", controllerPath },
                { "parameters", parameters },
                { "layers", layers },
                { "layerCount", controller.layers.Length },
                { "parameterCount", controller.parameters.Length }
            };
        }
    }
}
