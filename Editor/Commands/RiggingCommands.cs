using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class RiggingCommands : BaseCommand
    {
        private const string RigBuilderTypeName = "UnityEngine.Animations.Rigging.RigBuilder, Unity.Animation.Rigging";
        private const string RigTypeName = "UnityEngine.Animations.Rigging.Rig, Unity.Animation.Rigging";
        private const string RigLayerTypeName = "UnityEngine.Animations.Rigging.RigLayer, Unity.Animation.Rigging";

        public static void Register(CommandRouter router)
        {
            router.Register("add_rig_constraint", AddRigConstraint);
            router.Register("setup_ik", SetupIK);
            router.Register("get_rig_info", GetRigInfo);
            router.Register("add_rig_layer", AddRigLayer);
        }

        private static Type GetRiggingType(string typeName)
        {
            // Try full assembly-qualified name
            var type = Type.GetType(typeName);
            if (type != null) return type;

            // Search all assemblies
            string shortName = typeName.Contains(",") ? typeName.Split(',')[0].Trim() : typeName;

            // Match the full name only: Unity 7 has its own Unity.Animations.RigBuilder (a struct)
            // in UnityEngine.AnimationCoreModule, which a short-name match would return.
            foreach (var assembly in AssemblyCompat.GetAssemblies())
            {
                if (!assembly.FullName.Contains("Animation") && !assembly.FullName.Contains("Rigging"))
                    continue;
                foreach (var t in assembly.GetTypes())
                {
                    if (t.FullName == shortName)
                        return t;
                }
            }
            return null;
        }

        private static Type GetConstraintType(string constraintType)
        {
            string fullName = $"UnityEngine.Animations.Rigging.{constraintType}Constraint";
            // For types like "TwoBoneIK" -> "TwoBoneIKConstraint"
            if (!constraintType.EndsWith("Constraint"))
                fullName = $"UnityEngine.Animations.Rigging.{constraintType}Constraint";

            foreach (var assembly in AssemblyCompat.GetAssemblies())
            {
                foreach (var t in assembly.GetTypes())
                {
                    if (!typeof(Component).IsAssignableFrom(t)) continue;
                    if (t.FullName == fullName || t.Name == constraintType + "Constraint" || t.Name == constraintType)
                        return t;
                }
            }
            return null;
        }

        private static Component EnsureRigBuilder(GameObject root)
        {
            var rigBuilderType = GetRiggingType(RigBuilderTypeName);
            if (rigBuilderType == null)
                throw new InvalidOperationException(
                    "Animation Rigging package not found. Install 'com.unity.animation.rigging' via Package Manager.");

            var rigBuilder = root.GetComponent(rigBuilderType);
            if (rigBuilder == null)
                rigBuilder = Undo.AddComponent(root, rigBuilderType);
            return rigBuilder;
        }

        private static Transform EnsureRigLayer(GameObject root, string rigName = "Rig")
        {
            var rigType = GetRiggingType(RigTypeName);
            if (rigType == null)
                throw new InvalidOperationException("Rig type not found. Animation Rigging package may not be installed.");

            // Look for existing rig child
            foreach (Transform child in root.transform)
            {
                if (child.GetComponent(rigType) != null)
                    return child;
            }

            // Create new rig
            var rigGo = new GameObject(rigName);
            Undo.RegisterCreatedObjectUndo(rigGo, "Create Rig");
            rigGo.transform.SetParent(root.transform, false);
            Undo.AddComponent(rigGo, rigType);

            // Add rig to RigBuilder layers
            var rigBuilder = EnsureRigBuilder(root);
            var layersProp = rigBuilder.GetType().GetProperty("layers") ??
                             rigBuilder.GetType().GetProperty("RigLayers");
            if (layersProp != null)
            {
                var layers = layersProp.GetValue(rigBuilder);
                var addMethod = layers.GetType().GetMethod("Add");
                if (addMethod != null)
                {
                    // Create RigLayer struct/class
                    var rigLayerType = GetRiggingType(RigLayerTypeName);

                    if (rigLayerType != null)
                    {
                        var rigComponent = rigGo.GetComponent(GetRiggingType(RigTypeName));
                        var ctor = rigLayerType.GetConstructor(new[] { GetRiggingType(RigTypeName), typeof(bool) });
                        if (ctor != null)
                        {
                            var layer = ctor.Invoke(new object[] { rigComponent, true });
                            addMethod.Invoke(layers, new[] { layer });
                        }
                        else
                        {
                            ctor = rigLayerType.GetConstructor(new[] { GetRiggingType(RigTypeName) });
                            if (ctor != null)
                            {
                                var layer = ctor.Invoke(new object[] { rigComponent });
                                addMethod.Invoke(layers, new[] { layer });
                            }
                        }
                    }
                }
            }

            return rigGo.transform;
        }

        private static object AddRigConstraint(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_rig_constraint");

            string targetPath = GetStringParam(p, "target");
            string constraintTypeName = GetStringParam(p, "constraint_type");
            string constraintTargetPath = GetStringParam(p, "constraint_target");
            string sourcePath = GetStringParam(p, "source");
            string hintPath = GetStringParam(p, "hint");

            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(constraintTypeName))
                throw new ArgumentException("constraint_type is required");
            if (string.IsNullOrEmpty(constraintTargetPath))
                throw new ArgumentException("constraint_target is required");

            // Find everything first, so a wrong name leaves nothing half-made behind.
            var root = FindGameObject(targetPath);
            var constraintType = GetConstraintType(constraintTypeName);
            if (constraintType == null)
                throw new ArgumentException($"Constraint type '{constraintTypeName}' not found. Is com.unity.animation.rigging installed? Available: TwoBoneIK, MultiAim, MultiPosition, MultiRotation, ChainIK, DampedTransform, OverrideTransform");
            var constraintBone = FindGameObject(constraintTargetPath);
            var source = FindOptional(sourcePath);
            var references = GetConstraintReferences(constraintTypeName, constraintBone.transform,
                FindOptional(GetStringParam(p, "root_bone")), FindOptional(GetStringParam(p, "mid_bone")), source, FindOptional(hintPath));

            EnsureRigBuilder(root);
            var rigTransform = EnsureRigLayer(root);
            var constraint = AddConstraint(rigTransform, $"{constraintBone.name}_{constraintTypeName}", constraintType, references, source);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "constraint_type", constraintTypeName },
                { "constraint_object", constraint.name },
                { "rig", rigTransform.name },
                { "target_bone", constraintBone.name },
                { "references", references.ToDictionary(r => r.Key, r => (object)r.Value.name) }
            };
            if (source == null)
                result["warning"] = "No source was given, so the constraint has nothing to follow and does nothing yet.";
            return result;
        }

        private static bool IsBelow(Transform bone, Transform above) => bone != above && bone.IsChildOf(above);

        private static Transform FindOptional(string path)
            => string.IsNullOrEmpty(path) ? null : FindGameObject(path).transform;

        /// <summary>
        /// The references of a constraint by their names in the scene file, without the source
        /// list of the Multi* constraints.
        /// </summary>
        private static Dictionary<string, Transform> GetConstraintReferences(string type, Transform bone,
            Transform rootBone, Transform midBone, Transform source, Transform hint)
        {
            var references = new Dictionary<string, Transform>();
            switch (type)
            {
                case "TwoBoneIK":
                    midBone = midBone != null ? midBone : bone.parent;
                    rootBone = rootBone != null ? rootBone : midBone != null ? midBone.parent : null;
                    if (midBone == null || rootBone == null)
                        throw new ArgumentException("TwoBoneIK needs two bones above constraint_target (the end bone), or mid_bone and root_bone");
                    if (!IsBelow(bone, midBone) || !IsBelow(midBone, rootBone))
                        throw new ArgumentException("The bones must be a chain: constraint_target below mid_bone below root_bone");
                    references["m_Root"] = rootBone;
                    references["m_Mid"] = midBone;
                    references["m_Tip"] = bone;
                    break;
                case "ChainIK":
                    if (rootBone == null || !IsBelow(bone, rootBone) || bone.parent == rootBone)
                        throw new ArgumentException("ChainIK needs root_bone: the first bone of the chain, at least two levels above constraint_target");
                    references["m_Root"] = rootBone;
                    references["m_Tip"] = bone;
                    break;
                default:
                    references["m_ConstrainedObject"] = bone;
                    break;
            }
            if (source != null)
            {
                string name = type == "TwoBoneIK" || type == "ChainIK" ? "m_Target"
                    : type == "DampedTransform" ? "m_Source"
                    : type == "OverrideTransform" ? "m_OverrideSource" : null;
                if (name != null) references[name] = source;
            }
            if (hint != null)
            {
                if (type != "TwoBoneIK") throw new ArgumentException($"{type} has no hint");
                references["m_Hint"] = hint;
            }
            return references;
        }

        /// <summary>
        /// Adds the constraint and fills it through its serialized data. (Its `data` property
        /// returns a reference that reflection can't write.) All or nothing.
        /// </summary>
        private static Component AddConstraint(Transform rig, string name, Type type, Dictionary<string, Transform> references, Transform listSource)
        {
            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "Add Rig Constraint");
            go.transform.SetParent(rig, false);
            try
            {
                var constraint = Undo.AddComponent(go, type);
                var so = new SerializedObject(constraint);
                foreach (var reference in references)
                    FindData(so, reference.Key).objectReferenceValue = reference.Value;

                var list = so.FindProperty("m_Data.m_SourceObjects");
                if (listSource != null && list != null)
                {
                    FindData(so, "m_SourceObjects.m_Length").intValue = 1;
                    FindData(so, "m_SourceObjects.m_Item0.transform").objectReferenceValue = listSource;
                    FindData(so, "m_SourceObjects.m_Item0.weight").floatValue = 1f;
                }
                so.ApplyModifiedProperties();

                so.Update();
                foreach (var reference in references)
                    if (FindData(so, reference.Key).objectReferenceValue != reference.Value)
                        throw new InvalidOperationException($"{type.Name}.{reference.Key} did not take {reference.Value.name}");
                return constraint;
            }
            catch
            {
                Undo.DestroyObjectImmediate(go);
                throw;
            }
        }

        private static SerializedProperty FindData(SerializedObject so, string name)
            => so.FindProperty("m_Data." + name)
                ?? throw new InvalidOperationException($"This version of Animation Rigging is not supported: {so.targetObject.GetType().Name} has no {name}");

        private static object SetupIK(Dictionary<string, object> p)
        {
            ThrowIfPlaying("setup_ik");

            string targetPath = GetStringParam(p, "target");
            string chain = GetStringParam(p, "chain");
            string tipBonePath = GetStringParam(p, "tip_bone");
            string midBonePath = GetStringParam(p, "mid_bone");
            string rootBonePath = GetStringParam(p, "root_bone");

            if (string.IsNullOrEmpty(targetPath)) throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(chain)) throw new ArgumentException("chain is required");
            if (string.IsNullOrEmpty(tipBonePath)) throw new ArgumentException("tip_bone is required");
            if (string.IsNullOrEmpty(midBonePath)) throw new ArgumentException("mid_bone is required");
            if (string.IsNullOrEmpty(rootBonePath)) throw new ArgumentException("root_bone is required");

            var root = FindGameObject(targetPath);
            var tipBone = FindGameObject(tipBonePath);
            var midBone = FindGameObject(midBonePath);
            var rootBone = FindGameObject(rootBonePath);
            var twoBoneType = GetConstraintType("TwoBoneIK");
            if (twoBoneType == null)
                throw new InvalidOperationException("TwoBoneIKConstraint not found. Install 'com.unity.animation.rigging'.");
            if (!tipBone.transform.IsChildOf(midBone.transform) || !midBone.transform.IsChildOf(rootBone.transform) ||
                tipBone == midBone || midBone == rootBone)
                throw new ArgumentException("The bones must be a chain: tip_bone below mid_bone below root_bone");

            EnsureRigBuilder(root);
            var rigTransform = EnsureRigLayer(root);

            // Create target and hint GameObjects
            var ikTargetGo = new GameObject($"{chain}_IK_Target");
            Undo.RegisterCreatedObjectUndo(ikTargetGo, "Create IK Target");
            ikTargetGo.transform.SetParent(rigTransform, false);
            ikTargetGo.transform.position = tipBone.transform.position;
            ikTargetGo.transform.rotation = tipBone.transform.rotation;

            var ikHintGo = new GameObject($"{chain}_IK_Hint");
            Undo.RegisterCreatedObjectUndo(ikHintGo, "Create IK Hint");
            ikHintGo.transform.SetParent(rigTransform, false);
            ikHintGo.transform.position = midBone.transform.position +
                (midBone.transform.position - (tipBone.transform.position + rootBone.transform.position) * 0.5f).normalized * 0.3f;

            // The weights are 1 by default.
            var constraintGo = AddConstraint(rigTransform, $"{chain}_TwoBoneIK", twoBoneType, new Dictionary<string, Transform>
            {
                { "m_Root", rootBone.transform },
                { "m_Mid", midBone.transform },
                { "m_Tip", tipBone.transform },
                { "m_Target", ikTargetGo.transform },
                { "m_Hint", ikHintGo.transform }
            }, null).gameObject;

            return new Dictionary<string, object>
            {
                { "success", true },
                { "chain", chain },
                { "constraint", constraintGo.name },
                { "ik_target", ikTargetGo.name },
                { "ik_hint", ikHintGo.name },
                { "root_bone", rootBone.name },
                { "mid_bone", midBone.name },
                { "tip_bone", tipBone.name }
            };
        }

        private static object GetRigInfo(Dictionary<string, object> p)
        {
            string targetPath = GetStringParam(p, "target");
            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");

            var root = FindGameObject(targetPath);

            var rigBuilderType = GetRiggingType(RigBuilderTypeName);
            var rigType = GetRiggingType(RigTypeName);

            var result = new Dictionary<string, object>
            {
                { "gameObject", root.name },
                { "has_animation_rigging", rigBuilderType != null }
            };

            if (rigBuilderType == null)
            {
                result["message"] = "Animation Rigging package not installed";
                return result;
            }

            var rigBuilder = root.GetComponent(rigBuilderType);
            result["has_rig_builder"] = rigBuilder != null;

            if (rigBuilder == null)
            {
                result["rigs"] = new List<object>();
                return result;
            }

            // Enumerate rig layers
            var rigs = new List<object>();

            if (rigType != null)
            {
                var rigComponents = root.GetComponentsInChildren(rigType);
                foreach (var rig in rigComponents)
                {
                    var rigGo = ((Component)rig).gameObject;
                    var rigInfo = new Dictionary<string, object>
                    {
                        { "name", rigGo.name },
                        { "path", GetGameObjectPath(rigGo) }
                    };

                    // Get weight
                    var weightProp = rigType.GetProperty("weight");
                    if (weightProp != null)
                        rigInfo["weight"] = weightProp.GetValue(rig);

                    // Enumerate constraints under this rig
                    var constraints = new List<object>();
                    foreach (Transform child in rigGo.transform)
                    {
                        var components = child.GetComponents<Component>();
                        foreach (var comp in components)
                        {
                            if (comp == null) continue;
                            var compType = comp.GetType();
                            // Check if it implements IRigConstraint or has "Constraint" in name
                            if (compType.Name.Contains("Constraint") && compType.Namespace != null &&
                                compType.Namespace.Contains("Rigging"))
                            {
                                var constraintInfo = new Dictionary<string, object>
                                {
                                    { "name", child.name },
                                    { "type", compType.Name },
                                    { "path", GetGameObjectPath(child.gameObject) }
                                };

                                // Try to read weight
                                var cWeightProp = compType.GetProperty("weight");
                                if (cWeightProp != null)
                                    constraintInfo["weight"] = cWeightProp.GetValue(comp);

                                constraints.Add(constraintInfo);
                            }
                        }
                    }

                    rigInfo["constraints"] = constraints;
                    rigInfo["constraint_count"] = constraints.Count;
                    rigs.Add(rigInfo);
                }
            }

            result["rigs"] = rigs;
            result["rig_count"] = rigs.Count;
            result["success"] = true;

            return result;
        }

        private static object AddRigLayer(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_rig_layer");

            string targetPath = GetStringParam(p, "target");
            string rigName = GetStringParam(p, "rig_name", "Rig");
            float weight = GetFloatParam(p, "weight", 1f);

            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");

            var root = FindGameObject(targetPath);
            EnsureRigBuilder(root);

            var rigType = GetRiggingType(RigTypeName);
            if (rigType == null)
                throw new InvalidOperationException("Rig type not found. Animation Rigging package may not be installed.");

            var rigGo = new GameObject(rigName);
            Undo.RegisterCreatedObjectUndo(rigGo, "Add Rig Layer");
            rigGo.transform.SetParent(root.transform, false);

            var rigComponent = Undo.AddComponent(rigGo, rigType);

            // Set weight
            var weightProp = rigType.GetProperty("weight");
            if (weightProp != null && weightProp.CanWrite)
                weightProp.SetValue(rigComponent, weight);

            // Add to RigBuilder layers
            var rigBuilder = root.GetComponent(GetRiggingType(RigBuilderTypeName));
            if (rigBuilder != null)
            {
                var layersProp = rigBuilder.GetType().GetProperty("layers") ??
                                 rigBuilder.GetType().GetProperty("RigLayers");
                if (layersProp != null)
                {
                    try
                    {
                        var layers = layersProp.GetValue(rigBuilder);
                        var addMethod = layers.GetType().GetMethod("Add");
                        if (addMethod != null)
                        {
                            var rigLayerType = GetRiggingType(RigLayerTypeName);
                            var ctor = rigLayerType?.GetConstructor(new[] { rigType, typeof(bool) });
                            if (ctor != null)
                            {
                                var layer = ctor.Invoke(new object[] { rigComponent, true });
                                addMethod.Invoke(layers, new[] { layer });
                            }
                            else
                            {
                                ctor = rigLayerType?.GetConstructor(new[] { rigType });
                                if (ctor != null)
                                {
                                    var layer = ctor.Invoke(new object[] { rigComponent });
                                    addMethod.Invoke(layers, new[] { layer });
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"Could not add rig to RigBuilder layers: {ex.Message}");
                    }
                }
            }

            EditorUtility.SetDirty(root);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "rig_name", rigName },
                { "weight", weight },
                { "parent", root.name },
                { "path", GetGameObjectPath(rigGo) }
            };
        }
    }
}
