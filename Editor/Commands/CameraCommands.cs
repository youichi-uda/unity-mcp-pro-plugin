using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcpPro
{
    public class CameraCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("add_cinemachine_camera", AddCinemachineCamera);
            router.Register("set_cinemachine_body", SetCinemachineBody);
            router.Register("set_cinemachine_aim", SetCinemachineAim);
            router.Register("get_cinemachine_info", GetCinemachineInfo);
            router.Register("add_camera_path", AddCameraPath);
            router.Register("setup_camera_follow", SetupCameraFollow);
        }

        // --- Reflection helpers for Cinemachine ---

        private static Type FindCinemachineType(string typeName)
        {
            foreach (var asm in AssemblyCompat.GetAssemblies())
            {
                var type = asm.GetType(typeName);
                if (type != null) return type;
            }
            return null;
        }

        private static Type GetVirtualCameraType()
        {
            // Try CM3 first (Cinemachine 3.x uses "CinemachineCamera")
            var cm3 = FindCinemachineType("Unity.Cinemachine.CinemachineCamera");
            if (cm3 != null) return cm3;

            // Try CM2 (Cinemachine 2.x uses "CinemachineVirtualCamera")
            var cm2 = FindCinemachineType("Cinemachine.CinemachineVirtualCamera");
            if (cm2 != null) return cm2;

            return null;
        }

        private static bool IsCinemachine3()
        {
            return FindCinemachineType("Unity.Cinemachine.CinemachineCamera") != null;
        }

        private static void RequireCinemachine()
        {
            if (GetVirtualCameraType() == null)
                throw new InvalidOperationException(
                    "Cinemachine package not installed. Add it via Window > Package Manager > Unity Registry > Cinemachine.");
        }

        private static object GetPropertyViaReflection(object obj, string propName)
        {
            var type = obj.GetType();
            var prop = type.GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (prop != null) return prop.GetValue(obj);
            var field = type.GetField(propName, BindingFlags.Public | BindingFlags.Instance);
            if (field != null) return field.GetValue(obj);
            return null;
        }

        // --- Tool handlers ---

        private static object AddCinemachineCamera(Dictionary<string, object> p)
        {
            RequireCinemachine();

            string name = GetStringParam(p, "name", "Virtual Camera");
            string posStr = GetStringParam(p, "position");
            string followPath = GetStringParam(p, "follow");
            string lookAtPath = GetStringParam(p, "look_at");

            // Find everything first, so a wrong name leaves no half-made camera behind.
            var follow = string.IsNullOrEmpty(followPath) ? null : FindGameObject(followPath).transform;
            var lookAt = string.IsNullOrEmpty(lookAtPath) ? null : FindGameObject(lookAtPath).transform;
            Vector3? position = string.IsNullOrEmpty(posStr) ? (Vector3?)null : TypeParser.ParseVector3(posStr);

            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "MCP: Add Cinemachine Camera");
            var vcam = go.AddComponent(GetVirtualCameraType());
            if (position.HasValue) go.transform.position = position.Value;

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "path", GetGameObjectPath(go) },
                { "cinemachineVersion", IsCinemachine3() ? "3.x" : "2.x" },
                { "follow", followPath ?? "none" },
                { "lookAt", lookAtPath ?? "none" }
            };

            // A target alone does nothing: the camera moves and turns only with a body and an aim.
            if (follow != null)
            {
                Member.Set(vcam, "Follow", follow);
                var offset = position.HasValue ? position.Value - follow.position : (Vector3?)null;
                result["body"] = SetBody(go, vcam, "Transposer", offset, null);
            }
            if (lookAt != null)
            {
                Member.Set(vcam, "LookAt", lookAt);
                result["aim"] = SetAim(go, vcam, "Composer", null, null);
            }

            AddBrain(result);
            return result;
        }

        /// <summary>Cinemachine drives the scene through a CinemachineBrain on the main camera.</summary>
        private static void AddBrain(Dictionary<string, object> result)
        {
            Type brainType = FindCinemachineType("Unity.Cinemachine.CinemachineBrain")
                ?? FindCinemachineType("Cinemachine.CinemachineBrain");
            var mainCam = Camera.main;
            if (brainType != null && mainCam != null && mainCam.GetComponent(brainType) == null)
                Undo.AddComponent(mainCam.gameObject, brainType);

            bool hasBrain = brainType != null && mainCam != null && mainCam.GetComponent(brainType) != null;
            result["hasBrain"] = hasBrain;
            if (!hasBrain)
                result["warning"] = "No active camera has the MainCamera tag, so no CinemachineBrain was added. " +
                    "Until a camera has one, this virtual camera does not affect the Game view.";
        }

        private static Component FindVirtualCamera(string targetPath, out GameObject go)
        {
            go = FindGameObject(targetPath);
            var vcam = go.GetComponent(GetVirtualCameraType());
            if (vcam == null)
                throw new ArgumentException($"No {GetVirtualCameraType().Name} found on {targetPath}");
            return vcam;
        }

        private static object SetCinemachineBody(Dictionary<string, object> p)
        {
            RequireCinemachine();

            string targetPath = GetStringParam(p, "target");
            string bodyType = GetStringParam(p, "body_type");
            string offsetStr = GetStringParam(p, "follow_offset");
            float damping = GetFloatParam(p, "damping", -1f);

            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(bodyType))
                throw new ArgumentException("body_type is required");

            var vcam = FindVirtualCamera(targetPath, out var go);
            var body = SetBody(go, vcam, bodyType,
                string.IsNullOrEmpty(offsetStr) ? (Vector3?)null : TypeParser.ParseVector3(offsetStr),
                damping >= 0 ? damping : (float?)null);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", GetGameObjectPath(go) },
                { "bodyType", bodyType }
            };
            foreach (var kvp in body) result[kvp.Key] = kvp.Value;
            return result;
        }

        /// <summary>Puts the body on the camera and returns what it holds afterwards.</summary>
        private static Dictionary<string, object> SetBody(GameObject go, Component vcam, string bodyType, Vector3? offset, float? damping)
        {
            bool cm3 = IsCinemachine3();
            string typeName, offsetName = null;
            string[] dampingNames;
            switch (bodyType.ToLowerInvariant())
            {
                case "transposer":
                    typeName = cm3 ? "CinemachineFollow" : "CinemachineTransposer";
                    offsetName = cm3 ? "FollowOffset" : "m_FollowOffset";
                    dampingNames = cm3 ? new[] { "TrackerSettings.PositionDamping" } : new[] { "m_XDamping", "m_YDamping", "m_ZDamping" };
                    break;
                case "framingtransposer":
                    typeName = cm3 ? "CinemachinePositionComposer" : "CinemachineFramingTransposer";
                    dampingNames = cm3 ? new[] { "Damping" } : new[] { "m_XDamping", "m_YDamping", "m_ZDamping" };
                    break;
                case "orbitaltransposer":
                    typeName = cm3 ? "CinemachineOrbitalFollow" : "CinemachineOrbitalTransposer";
                    offsetName = cm3 ? null : "m_FollowOffset";
                    dampingNames = cm3 ? new[] { "TrackerSettings.PositionDamping" } : new[] { "m_XDamping", "m_YDamping", "m_ZDamping" };
                    break;
                case "hardlocktotarget":
                    typeName = "CinemachineHardLockToTarget";
                    dampingNames = new[] { cm3 ? "Damping" : "m_Damping" };
                    break;
                default:
                    throw new ArgumentException($"Unknown body type: {bodyType}. Use: Transposer, FramingTransposer, OrbitalTransposer, HardLockToTarget");
            }
            if (offset.HasValue && offsetName == null)
                throw new ArgumentException($"{typeName} has no follow offset; nothing was changed. Leave follow_offset out, or use body_type 'Transposer'. " +
                    "The distance of the other types is a property of the component (update_component).");

            var body = PutStage(go, vcam, typeName, "Body");
            if (offset.HasValue) Member.Set(body, offsetName, offset.Value);
            if (damping.HasValue)
                foreach (string name in dampingNames)
                {
                    bool perAxis = Member.Get(body, name) is Vector3;
                    Member.Set(body, name, perAxis ? (object)(Vector3.one * damping.Value) : damping.Value);
                }
            EditorUtility.SetDirty(body);

            var now = new Dictionary<string, object> { { "component", typeName } };
            now["followOffset"] = offsetName != null ? Member.Get(body, offsetName).ToString() : "none";
            now["damping"] = string.Join(", ", dampingNames.Select(n => Member.Get(body, n).ToString()));
            return now;
        }

        /// <summary>
        /// The component of this type for a pipeline stage. Cinemachine uses only one per stage,
        /// so another one there is replaced; one of the same type keeps its settings.
        /// </summary>
        private static Component PutStage(GameObject go, Component vcam, string typeName, string stage)
        {
            var type = FindCinemachineType((IsCinemachine3() ? "Unity.Cinemachine." : "Cinemachine.") + typeName);
            if (type == null)
                throw new InvalidOperationException($"This version of Cinemachine has no {typeName}");

            if (!IsCinemachine3())
            {
                var stageType = FindCinemachineType("Cinemachine.CinemachineCore+Stage");
                var get = vcam.GetType().GetMethod("GetCinemachineComponent", new[] { stageType });
                var add = vcam.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "AddCinemachineComponent" && m.IsGenericMethod);
                if (get == null || add == null)
                    throw new InvalidOperationException("This version of Cinemachine is not supported: its component pipeline was not found");
                var current = get.Invoke(vcam, new[] { Enum.Parse(stageType, stage) }) as Component;
                if (current != null && current.GetType() == type)
                {
                    RecordUndo(current, "Set Cinemachine " + stage);
                    return current;
                }
                // This replaces the component of the stage.
                return (Component)add.MakeGenericMethod(type).Invoke(vcam, null);
            }

            var baseType = FindCinemachineType("Unity.Cinemachine.CinemachineComponentBase");
            var component = go.GetComponent(type);
            if (component != null) RecordUndo(component, "Set Cinemachine " + stage);
            else component = Undo.AddComponent(go, type);
            if (component == null) throw new InvalidOperationException($"Unity refused to add {typeName} (see the console)");
            // Switched off, it would not move the camera.
            if (component is Behaviour behaviour) behaviour.enabled = true;

            foreach (var other in go.GetComponents(baseType))
                if (other != component && Member.Get(other, "Stage").ToString() == stage)
                    Undo.DestroyObjectImmediate(other);
            return component;
        }

        private static object SetCinemachineAim(Dictionary<string, object> p)
        {
            RequireCinemachine();

            string targetPath = GetStringParam(p, "target");
            string aimType = GetStringParam(p, "aim_type");
            float deadZoneWidth = GetFloatParam(p, "dead_zone_width", -1f);
            float deadZoneHeight = GetFloatParam(p, "dead_zone_height", -1f);

            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(aimType))
                throw new ArgumentException("aim_type is required");

            var vcam = FindVirtualCamera(targetPath, out var go);
            var aim = SetAim(go, vcam, aimType,
                deadZoneWidth >= 0 ? deadZoneWidth : (float?)null,
                deadZoneHeight >= 0 ? deadZoneHeight : (float?)null);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", GetGameObjectPath(go) },
                { "aimType", aimType }
            };
            foreach (var kvp in aim) result[kvp.Key] = kvp.Value;
            return result;
        }

        private static Dictionary<string, object> SetAim(GameObject go, Component vcam, string aimType, float? deadZoneWidth, float? deadZoneHeight)
        {
            bool cm3 = IsCinemachine3();
            string typeName;
            bool hasDeadZone = false, group = false;
            switch (aimType.ToLowerInvariant())
            {
                case "composer":
                    typeName = cm3 ? "CinemachineRotationComposer" : "CinemachineComposer";
                    hasDeadZone = true;
                    break;
                case "hardlookat":
                    typeName = "CinemachineHardLookAt";
                    break;
                case "groupcomposer":
                    // In Cinemachine 3 this is a RotationComposer plus the GroupFraming extension.
                    typeName = cm3 ? "CinemachineRotationComposer" : "CinemachineGroupComposer";
                    hasDeadZone = true;
                    group = cm3;
                    break;
                case "pov":
                    typeName = cm3 ? "CinemachinePanTilt" : "CinemachinePOV";
                    break;
                default:
                    throw new ArgumentException($"Unknown aim type: {aimType}. Use: Composer, HardLookAt, GroupComposer, POV");
            }
            if (!hasDeadZone && (deadZoneWidth.HasValue || deadZoneHeight.HasValue))
                throw new ArgumentException($"{aimType} has no dead zone; nothing was changed. Use aim_type 'Composer' or 'GroupComposer'.");

            var aim = PutStage(go, vcam, typeName, "Aim");
            var now = new Dictionary<string, object> { { "component", typeName } };
            if (cm3)
            {
                var framingType = FindCinemachineType("Unity.Cinemachine.CinemachineGroupFraming");
                if (group && framingType == null) throw new InvalidOperationException("This version of Cinemachine has no CinemachineGroupFraming");
                var framing = framingType == null ? null : go.GetComponent(framingType) as Behaviour;
                if (framing != null)
                {
                    // Left on, it would go on framing the group with another aim type.
                    RecordUndo(framing, "Set Cinemachine Group Framing");
                    framing.enabled = group;
                }
                else if (group) framing = Undo.AddComponent(go, framingType) as Behaviour;
                if (framing != null) now["groupFraming"] = framing.enabled;
            }
            if (!hasDeadZone) return now;

            if (cm3)
            {
                var size = (Vector2)Member.Get(aim, "Composition.DeadZone.Size");
                if (deadZoneWidth.HasValue || deadZoneHeight.HasValue)
                {
                    size = new Vector2(deadZoneWidth ?? size.x, deadZoneHeight ?? size.y);
                    Member.Set(aim, "Composition.DeadZone.Size", size);
                    Member.Set(aim, "Composition.DeadZone.Enabled", true);
                }
                now["deadZoneEnabled"] = Member.Get(aim, "Composition.DeadZone.Enabled");
                now["deadZoneWidth"] = size.x;
                now["deadZoneHeight"] = size.y;
            }
            else
            {
                if (deadZoneWidth.HasValue) Member.Set(aim, "m_DeadZoneWidth", deadZoneWidth.Value);
                if (deadZoneHeight.HasValue) Member.Set(aim, "m_DeadZoneHeight", deadZoneHeight.Value);
                now["deadZoneWidth"] = Member.Get(aim, "m_DeadZoneWidth");
                now["deadZoneHeight"] = Member.Get(aim, "m_DeadZoneHeight");
            }
            EditorUtility.SetDirty(aim);
            return now;
        }

        private static object GetCinemachineInfo(Dictionary<string, object> p)
        {
            var vcamType = GetVirtualCameraType();
            if (vcamType == null)
            {
                return new Dictionary<string, object>
                {
                    { "success", true },
                    { "cinemachineInstalled", false },
                    { "message", "Cinemachine package not installed." },
                    { "cameras", new List<object>() }
                };
            }

            var scene = SceneManager.GetActiveScene();
            var rootObjects = scene.GetRootGameObjects();
            var cameras = new List<object>();

            foreach (var root in rootObjects)
            {
                foreach (var vcam in root.GetComponentsInChildren(vcamType, true))
                {
                    var info = new Dictionary<string, object>
                    {
                        { "name", vcam.gameObject.name },
                        { "path", GetGameObjectPath(vcam.gameObject) },
                        { "enabled", (vcam as Behaviour)?.enabled ?? false },
                        { "position", vcam.transform.position.ToString() },
                        { "rotation", vcam.transform.eulerAngles.ToString() }
                    };

                    // Get Follow and LookAt targets
                    var follow = GetPropertyViaReflection(vcam, "Follow");
                    var lookAt = GetPropertyViaReflection(vcam, "LookAt");
                    info["follow"] = follow != null ? (follow as Transform)?.gameObject?.name : "none";
                    info["lookAt"] = lookAt != null ? (lookAt as Transform)?.gameObject?.name : "none";

                    // Get priority
                    var priority = GetPropertyViaReflection(vcam, "Priority");
                    if (priority != null) info["priority"] = priority;

                    // List pipeline components (CM3 style)
                    var components = vcam.gameObject.GetComponents<Component>();
                    var pipelineComponents = new List<string>();
                    foreach (var comp in components)
                    {
                        if (comp == null) continue;
                        string typeName = comp.GetType().FullName ?? "";
                        if (typeName.Contains("Cinemachine") && comp != vcam)
                            pipelineComponents.Add(comp.GetType().Name);
                    }
                    if (pipelineComponents.Count > 0)
                        info["pipelineComponents"] = pipelineComponents;

                    cameras.Add(info);
                }
            }

            // Check for CinemachineBrain
            bool hasBrain = false;
            var brainType = FindCinemachineType("Unity.Cinemachine.CinemachineBrain")
                ?? FindCinemachineType("Cinemachine.CinemachineBrain");
            if (brainType != null)
            {
                foreach (var root in rootObjects)
                {
                    if (root.GetComponentInChildren(brainType, true) != null)
                    {
                        hasBrain = true;
                        break;
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "cinemachineInstalled", true },
                { "cinemachineVersion", IsCinemachine3() ? "3.x" : "2.x" },
                { "hasBrain", hasBrain },
                { "cameraCount", cameras.Count },
                { "cameras", cameras }
            };
        }

        private static object AddCameraPath(Dictionary<string, object> p)
        {
            RequireCinemachine();

            string name = GetStringParam(p, "name", "Dolly Track");
            bool closed = GetBoolParam(p, "closed", false);
            var waypointStrs = GetStringListParam(p, "waypoints");

            if (waypointStrs == null || waypointStrs.Length < 2)
                throw new ArgumentException("waypoints array is required (at least 2 points)");
            var points = waypointStrs.Select(TypeParser.ParseVector3).ToArray();

            var pathType = IsCinemachine3() ? null
                : FindCinemachineType("Cinemachine.CinemachineSmoothPath") ?? FindCinemachineType("Cinemachine.CinemachinePath");
            if (!IsCinemachine3() && pathType == null)
                throw new InvalidOperationException("This version of Cinemachine has no path component");

            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "MCP: Add Camera Path");

            int count;
            if (pathType == null)
            {
                // Cinemachine 3 follows a Unity spline.
                count = SplineCommands.AddSpline(go, points, closed, "AutoSmooth");
            }
            else
            {
                var path = go.AddComponent(pathType);
                var waypointType = pathType.GetField("m_Waypoints")?.FieldType.GetElementType()
                    ?? throw new MissingMemberException(pathType.Name, "m_Waypoints");
                var waypoints = Array.CreateInstance(waypointType, points.Length);
                for (int i = 0; i < points.Length; i++)
                {
                    var waypoint = Activator.CreateInstance(waypointType);
                    Member.Set(waypoint, "position", points[i]);
                    waypoints.SetValue(waypoint, i);
                }
                Member.Set(path, "m_Waypoints", waypoints);
                Member.Set(path, "m_Looped", closed);
                count = ((Array)Member.Get(path, "m_Waypoints")).Length;
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "path", GetGameObjectPath(go) },
                { "waypointCount", count },
                { "closed", closed },
                { "message", IsCinemachine3()
                    ? "Path created. To move a camera along it, add CinemachineSplineDolly to the CinemachineCamera and set its Spline to this object."
                    : "Path created. To move a camera along it, give the virtual camera a Tracked Dolly body and set its Path to this object." }
            };
        }

        private static object SetupCameraFollow(Dictionary<string, object> p)
        {
            RequireCinemachine();

            string followTargetPath = GetStringParam(p, "follow_target");
            var offset = TypeParser.ParseVector3(GetStringParam(p, "offset", "0,5,-10"));
            float damping = GetFloatParam(p, "damping", 1f);

            if (string.IsNullOrEmpty(followTargetPath))
                throw new ArgumentException("follow_target is required");

            var followTarget = FindGameObject(followTargetPath);

            var go = new GameObject("Follow Camera");
            Undo.RegisterCreatedObjectUndo(go, "MCP: Setup Camera Follow");
            go.transform.position = followTarget.transform.position + offset;

            var vcam = go.AddComponent(GetVirtualCameraType());
            Member.Set(vcam, "Follow", followTarget.transform);
            Member.Set(vcam, "LookAt", followTarget.transform);
            var body = SetBody(go, vcam, "Transposer", offset, damping);
            SetAim(go, vcam, "Composer", null, null);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "path", GetGameObjectPath(go) },
                { "followTarget", GetGameObjectPath(followTarget) },
                { "offset", body["followOffset"] },
                { "damping", damping },
                { "cinemachineVersion", IsCinemachine3() ? "3.x" : "2.x" }
            };
            AddBrain(result);
            return result;
        }
    }
}
