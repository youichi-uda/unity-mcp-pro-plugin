using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class XRCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("setup_xr", SetupXR);
            router.Register("add_xr_interactable", AddXRInteractable);
            router.Register("add_xr_controller", AddXRController);
            router.Register("get_xr_info", GetXRInfo);
        }

        private static Type FindXRType(string typeName)
        {
            foreach (var assembly in AssemblyCompat.GetAssemblies())
            {
                foreach (var type in assembly.GetTypes())
                {
                    // Other SDKs have types with the same short name.
                    if (type.Name == typeName && (type.Namespace ?? "").StartsWith("Unity"))
                        return type;
                }
            }
            return null;
        }

        private static object SetupXR(Dictionary<string, object> p)
        {
            ThrowIfPlaying("setup_xr");

            string mode = GetStringParam(p, "mode", "VR");
            string trackingOrigin = GetStringParam(p, "tracking_origin", "Floor");
            bool controllers = GetBoolParam(p, "controllers", true);

            // Check for XR Origin type (XR Interaction Toolkit 2.x+)
            var xrOriginType = FindXRType("XROrigin");
            // Fallback to older XR Rig
            if (xrOriginType == null)
                xrOriginType = FindXRType("XRRig");

            if (xrOriginType == null)
                throw new InvalidOperationException(
                    "XR Interaction Toolkit not found. Install 'com.unity.xr.interaction.toolkit' via Package Manager.");

            var modeProperty = xrOriginType.GetProperty("RequestedTrackingOriginMode") ?? xrOriginType.GetProperty("requestedTrackingOriginMode")
                ?? throw new InvalidOperationException($"This version of {xrOriginType.Name} is not supported: its tracking origin mode was not found");
            if (!Enum.TryParse(modeProperty.PropertyType, trackingOrigin, true, out object originMode))
                throw new ArgumentException($"Unknown tracking_origin: {trackingOrigin}. Use: Floor, Device");

            var warnings = new List<string>();
            // A new camera is the main camera, so look for the old one before making it.
            var defaultCam = Camera.main;
            var xrOriginComp = FindObjectsByTypeCompat(xrOriginType).FirstOrDefault() as Component;
            bool created = xrOriginComp == null;
            Transform offset;
            if (created)
            {
                var newGo = new GameObject("XR Origin");
                Undo.RegisterCreatedObjectUndo(newGo, "Create XR Origin");
                xrOriginComp = Undo.AddComponent(newGo, xrOriginType);

                var cameraOffset = new GameObject("Camera Offset");
                Undo.RegisterCreatedObjectUndo(cameraOffset, "Create Camera Offset");
                offset = cameraOffset.transform;
                offset.SetParent(newGo.transform, false);
                SetFirst(xrOriginComp, cameraOffset, "CameraFloorOffsetObject", "cameraFloorOffsetObject");

                var cameraGo = new GameObject("Main Camera");
                Undo.RegisterCreatedObjectUndo(cameraGo, "Create XR Camera");
                cameraGo.transform.SetParent(offset, false);
                cameraGo.tag = "MainCamera";
                var camera = cameraGo.AddComponent<Camera>();
                cameraGo.AddComponent<AudioListener>();
                AddTracking(cameraGo, null, warnings);
                if (xrOriginType.GetProperty("Camera") != null) Member.Set(xrOriginComp, "Camera", camera);
                else SetFirst(xrOriginComp, cameraGo, "cameraGameObject");

                // Don't destroy the default camera; just disable it
                if (defaultCam != null)
                {
                    RecordUndo(defaultCam.gameObject, "Disable default camera");
                    defaultCam.gameObject.SetActive(false);
                    warnings.Add($"The camera '{defaultCam.name}' was turned off; the XR camera takes its place.");
                }
            }
            else
            {
                RecordUndo(xrOriginComp, "Configure XR Origin");
                offset = FindCameraOffset(xrOriginComp.transform);
            }
            var xrOriginGo = xrOriginComp.gameObject;

            // An origin that was already there keeps what the call leaves out.
            if (created || p.ContainsKey("tracking_origin"))
                Member.Set(xrOriginComp, modeProperty.Name, originMode);

            var controllersAdded = new List<string>();
            if (controllers && (created || p.ContainsKey("controllers")))
                foreach (string hand in new[] { "Left", "Right" })
                {
                    if (offset.Cast<Transform>().Any(c => c.name.Contains(hand))) continue;
                    CreateController(offset, hand, warnings);
                    controllersAdded.Add(hand);
                }

            if (mode != "VR")
                warnings.Add($"mode '{mode}' only names the goal: the rig is the same as for VR. For {mode}, add AR Foundation's ARSession and, on the camera, ARCameraManager and ARCameraBackground.");
            warnings.Add("This tool does not turn on an XR provider. Do that in Project Settings > XR Plug-in Management, or no device will be used.");

            // Add XR Interaction Manager if not present
            var interactionManagerType = FindXRType("XRInteractionManager");
            if (interactionManagerType != null)
            {
                var existingManagers = FindObjectsByTypeCompat(interactionManagerType);
                if (existingManagers.Length == 0)
                {
                    var managerGo = new GameObject("XR Interaction Manager");
                    Undo.RegisterCreatedObjectUndo(managerGo, "Create XR Interaction Manager");
                    Undo.AddComponent(managerGo, interactionManagerType);
                }
            }

            EditorUtility.SetDirty(xrOriginGo);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "xr_origin", xrOriginGo.name },
                { "mode", mode },
                { "created", created },
                { "tracking_origin", modeProperty.GetValue(xrOriginComp).ToString() },
                { "controllers_added", controllersAdded.Count > 0 },
                { "new_controllers", controllersAdded },
                { "path", GetGameObjectPath(xrOriginGo) },
                { "warnings", warnings }
            };
        }

        private static void CreateController(Transform parent, string hand, List<string> warnings)
        {
            var controllerGo = new GameObject($"{hand} Controller");
            Undo.RegisterCreatedObjectUndo(controllerGo, $"Create {hand} Controller");
            controllerGo.transform.SetParent(parent, false);
            SetUpController(controllerGo, hand, FindXRType("XRDirectInteractor")
                ?? throw new InvalidOperationException("XRDirectInteractor not found in this version of XR Interaction Toolkit"), warnings);
        }

        /// <summary>Tracking, the grab and trigger buttons, and the interactor. Keeps components that are there.</summary>
        private static void SetUpController(GameObject go, string hand, Type interactorType, List<string> warnings)
        {
            string interactorName = interactorType.Name;
            var controllerType = FindXRType("ActionBasedController") ?? FindXRType("XRController");
            if (controllerType != null && go.GetComponent(controllerType) == null)
            {
                var controller = Undo.AddComponent(go, controllerType);
                bool bound = BindAction(controller, "selectAction", $"{hand} Select", $"<XRController>{{{hand}Hand}}/gripPressed", true)
                    & BindAction(controller, "activateAction", $"{hand} Activate", $"<XRController>{{{hand}Hand}}/triggerPressed", true);
                if (!bound)
                    warnings.Add($"The grip and trigger of the {hand} controller are not assigned. Set its Select and Activate actions in the Inspector.");
            }
            else if (controllerType == null)
                warnings.Add($"No controller component was found, so set the select and activate input on the {interactorName} of the {hand} controller.");

            AddTracking(go, hand, warnings);

            if (go.GetComponent(interactorType) == null && Undo.AddComponent(go, interactorType) == null)
                throw new InvalidOperationException($"Unity refused to add {interactorName} to '{go.name}' (see the console)");

            // A direct interactor touches things with a trigger collider.
            if (FindXRType("XRDirectInteractor")?.IsAssignableFrom(interactorType) == true && !go.GetComponents<Collider>().Any(c => c.isTrigger))
            {
                var sphere = Undo.AddComponent<SphereCollider>(go);
                sphere.isTrigger = true;
                sphere.radius = 0.1f;
            }
        }

        /// <summary>A TrackedPoseDriver that follows the head (hand null) or a hand.</summary>
        private static void AddTracking(GameObject go, string hand, List<string> warnings)
        {
            // Two packages have a component with this name.
            var types = AssemblyCompat.GetAssemblies();
            var inputSystemDriver = types.Select(a => a.GetType("UnityEngine.InputSystem.XR.TrackedPoseDriver")).FirstOrDefault(x => x != null);
            var legacyDriver = types.Select(a => a.GetType("UnityEngine.SpatialTracking.TrackedPoseDriver")).FirstOrDefault(x => x != null);
            if ((inputSystemDriver != null && go.GetComponent(inputSystemDriver) != null) ||
                (legacyDriver != null && go.GetComponent(legacyDriver) != null)) return;

            bool bound = false;
            if (inputSystemDriver != null)
            {
                string device = hand == null ? "<XRHMD>/centerEye" : $"<XRController>{{{hand}Hand}}/device";
                var driver = Undo.AddComponent(go, inputSystemDriver);
                bound = BindAction(driver, "positionInput", "Position", device + "Position", false)
                    & BindAction(driver, "rotationInput", "Rotation", device + "Rotation", false);
            }
            else if (legacyDriver != null)
            {
                var driver = Undo.AddComponent(go, legacyDriver);
                var set = legacyDriver.GetMethod("SetPoseSource");
                var kinds = set?.GetParameters().Select(x => x.ParameterType).ToArray();
                if (kinds != null && kinds.Length == 2)
                    bound = (bool)set.Invoke(driver, new[]
                    {
                        Enum.Parse(kinds[0], hand == null ? "GenericXRDevice" : "GenericXRController"),
                        Enum.Parse(kinds[1], hand == null ? "Center" : hand + "Pose")
                    });
            }
            if (!bound)
                warnings.Add($"'{go.name}' does not follow the device yet: assign the position and rotation input of its TrackedPoseDriver" +
                    (inputSystemDriver == null && legacyDriver == null ? " (install com.unity.inputsystem first)." : "."));
        }

        /// <summary>Puts a new input action in an InputActionProperty. False when the component has no such input.</summary>
        private static bool BindAction(Component component, string property, string actionName, string binding, bool button)
        {
            var target = component.GetType().GetProperty(property);
            var actionType = AssemblyCompat.GetAssemblies().Select(a => a.GetType("UnityEngine.InputSystem.InputAction")).FirstOrDefault(x => x != null);
            var create = target == null || actionType == null ? null : target.PropertyType.GetConstructor(new[] { actionType });
            var kind = actionType?.Assembly.GetType("UnityEngine.InputSystem.InputActionType");
            if (create == null || kind == null || !target.CanWrite) return false;

            var constructor = actionType.GetConstructors().FirstOrDefault(c => c.GetParameters().Length >= 3 &&
                c.GetParameters()[0].ParameterType == typeof(string) && c.GetParameters()[1].ParameterType == kind &&
                c.GetParameters()[2].ParameterType == typeof(string));
            if (constructor == null) return false;
            var args = new object[constructor.GetParameters().Length];
            args[0] = actionName;
            args[1] = Enum.Parse(kind, button ? "Button" : "Value");
            args[2] = binding;
            target.SetValue(component, create.Invoke(new[] { constructor.Invoke(args) }));
            EditorUtility.SetDirty(component);
            return true;
        }

        private static void SetFirst(object target, object value, params string[] names)
        {
            foreach (string name in names)
                if (target.GetType().GetProperty(name) != null || target.GetType().GetField(name) != null)
                {
                    Member.Set(target, name, value);
                    return;
                }
            throw new MissingMemberException(target.GetType().Name, names[0]);
        }

        private static Transform FindCameraOffset(Transform origin)
            => origin.Cast<Transform>().FirstOrDefault(c => c.name.Contains("Camera Offset") || c.name.Contains("CameraOffset")) ?? origin;

        private static object AddXRInteractable(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_xr_interactable");

            string targetPath = GetStringParam(p, "target");
            string interactionType = GetStringParam(p, "interaction_type");

            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(interactionType))
                throw new ArgumentException("interaction_type is required");

            bool useGravity = GetBoolParam(p, "use_gravity", interactionType == "Grab");
            bool throwOnDetach = GetBoolParam(p, "throw_on_detach", true);

            var go = FindGameObject(targetPath);

            string typeName;
            bool needsRigidbody = false;
            bool needsCollider = false;

            switch (interactionType)
            {
                case "Grab":
                    typeName = "XRGrabInteractable";
                    needsRigidbody = true;
                    needsCollider = true;
                    break;
                case "Poke":
                    typeName = "XRSimpleInteractable";
                    needsCollider = true;
                    break;
                case "RayInteractable":
                    typeName = "XRSimpleInteractable";
                    needsCollider = true;
                    break;
                case "Teleport":
                    typeName = "TeleportationArea";
                    needsCollider = true;
                    break;
                case "Socket":
                    typeName = "XRSocketInteractor";
                    needsCollider = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown interaction_type: {interactionType}");
            }

            var interactableType = FindXRType(typeName);
            if (interactableType == null)
                throw new InvalidOperationException(
                    $"XR type '{typeName}' not found. Install 'com.unity.xr.interaction.toolkit' via Package Manager.");

            // Add Collider if needed and missing
            if (needsCollider && go.GetComponent<Collider>() == null)
            {
                // Add a BoxCollider by default
                var box = Undo.AddComponent<BoxCollider>(go);
                // A socket notices what is held into it, and is not hit by it.
                if (interactionType == "Socket") box.isTrigger = true;
            }

            // Add Rigidbody if needed
            if (needsRigidbody)
            {
                var rb = go.GetComponent<Rigidbody>();
                if (rb == null)
                    rb = Undo.AddComponent<Rigidbody>(go);
                rb.useGravity = useGravity;
            }

            // Add interactable component
            var existingComp = go.GetComponent(interactableType);
            if (existingComp == null)
                existingComp = Undo.AddComponent(go, interactableType);

            // Configure grab-specific settings
            if (interactionType == "Grab")
            {
                try
                {
                    var throwProp = interactableType.GetProperty("throwOnDetach");
                    if (throwProp != null && throwProp.CanWrite)
                        throwProp.SetValue(existingComp, throwOnDetach);
                }
                catch { /* Best effort */ }
            }

            EditorUtility.SetDirty(go);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "path", GetGameObjectPath(go) },
                { "interaction_type", interactionType },
                { "component", typeName },
                { "has_rigidbody", needsRigidbody },
                { "has_collider", true }
            };
            string solid = interactionType == "Socket" ? SolidSocketWarning(go) : null;
            if (solid != null) result["warning"] = solid;
            return result;
        }

        /// <summary>
        /// A socket that was there with a solid collider. Null when it has a trigger that works once the object itself is
        /// active. Unity tells the object of the trigger and the one with its Rigidbody, so a trigger elsewhere does not count.
        /// </summary>
        public static string SolidSocketWarning(GameObject go)
            => go.GetComponentsInChildren<Collider>(true).Any(c => c.isTrigger && c.enabled && IsActiveBelow(c.transform, go.transform) &&
                (c.gameObject == go || c.GetComponentInParent<Rigidbody>(true)?.gameObject == go)) ? null
                : $"The active colliders of '{go.name}' are solid, and a socket only notices what enters a trigger, so nothing can be put into it yet. " +
                  "Turn on isTrigger of its collider with update_component, or add a trigger that is larger than the solid one with add_collider.";

        private static bool IsActiveBelow(Transform t, Transform root) => t == root || (t.gameObject.activeSelf && IsActiveBelow(t.parent, root));

        private static object AddXRController(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_xr_controller");

            string hand = GetStringParam(p, "hand");
            string controllerType = GetStringParam(p, "controller_type");
            if (controllerType != null && !new[] { "Direct", "Ray", "Poke" }.Contains(controllerType))
                throw new ArgumentException($"Unknown controller_type: {controllerType}. Use: Direct, Ray, Poke");
            string modelPrefab = GetStringParam(p, "model_prefab");

            if (string.IsNullOrEmpty(hand))
                throw new ArgumentException("hand is required");
            var model = string.IsNullOrEmpty(modelPrefab) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(modelPrefab);
            if (model == null && !string.IsNullOrEmpty(modelPrefab))
                throw new ArgumentException($"No prefab at '{modelPrefab}'; nothing was changed");

            // Find XR Origin
            var xrOriginType = FindXRType("XROrigin") ?? FindXRType("XRRig");
            if (xrOriginType == null)
                throw new InvalidOperationException("XR Origin not found in scene. Run setup_xr first.");

            var origins = FindObjectsByTypeCompat(xrOriginType);
            if (origins.Length == 0)
                throw new InvalidOperationException("No XR Origin found in scene. Run setup_xr first.");

            var originComp = origins[0] as Component;
            var originGo = originComp.gameObject;

            Transform cameraOffset = FindCameraOffset(originGo.transform);

            // Find or create controller GO
            string controllerName = $"{hand} Controller";
            var socketType = FindXRType("XRSocketInteractor");
            var ofHand = cameraOffset.Cast<Transform>()
                .Where(c => c.name.Contains(hand) && (socketType == null || c.GetComponent(socketType) == null)).ToList();
            var exact = ofHand.Where(c => c.name == controllerName).ToList();
            if (exact.Count > 0) ofHand = exact;
            if (ofHand.Count > 1)
                throw new InvalidOperationException($"Several objects could be the {hand} controller: " +
                    $"{string.Join(", ", ofHand.Select(c => GetGameObjectPath(c.gameObject)))}; nothing was changed. Name the right one '{controllerName}'.");
            Transform controllerTransform = ofHand.FirstOrDefault();

            // Without controller_type a controller keeps the interactor it has, also one of the project's own.
            var interactorBase = FindXRType("XRBaseInteractor");
            var current = controllerTransform == null || interactorBase == null ? null : controllerTransform.GetComponent(interactorBase);
            string interactorTypeName = controllerType == null && current != null ? current.GetType().Name : $"XR{controllerType ?? "Direct"}Interactor";
            var warnings = new List<string>();
            var wantedType = controllerType == null && current != null ? current.GetType() : FindXRType(interactorTypeName);
            if (wantedType == null)
                throw new InvalidOperationException($"{interactorTypeName} not found in this version of XR Interaction Toolkit; nothing was changed");

            GameObject controllerGo;
            if (controllerTransform != null)
            {
                controllerGo = controllerTransform.gameObject;
                RecordUndo(controllerGo, "Configure XR Controller");
            }
            else
            {
                controllerGo = new GameObject(controllerName);
                Undo.RegisterCreatedObjectUndo(controllerGo, "Create XR Controller");
                controllerGo.transform.SetParent(cameraOffset, false);
            }

            // An object can have only one interactor, so the new kind takes the place of the old one.
            if (current != null && !wantedType.IsInstanceOfType(current))
            {
                string replaced = current.GetType().Name;
                Undo.DestroyObjectImmediate(current);
                warnings.Add($"{interactorTypeName} took the place of {replaced}, whose settings are gone (undo brings them back).");
            }
            SetUpController(controllerGo, hand, wantedType, warnings);

            if (model != null)
            {
                var controller = controllerGo.GetComponent(FindXRType("ActionBasedController") ?? FindXRType("XRController") ?? typeof(Transform));
                if (controller.GetType().GetProperty("modelPrefab") != null) Member.Set(controller, "modelPrefab", model.transform);
                else warnings.Add("The model was not set: the controller component has no model prefab. Put the model under the controller instead.");
            }

            EditorUtility.SetDirty(controllerGo);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "controller", controllerGo.name },
                { "hand", hand },
                { "controller_type", controllerType ?? new[] { "Direct", "Ray", "Poke" }.FirstOrDefault(kind => FindXRType($"XR{kind}Interactor")?.IsAssignableFrom(wantedType) == true) },
                { "interactor", interactorTypeName },
                { "path", GetGameObjectPath(controllerGo) },
                { "warnings", warnings }
            };
        }

        private static object GetXRInfo(Dictionary<string, object> p)
        {
            var result = new Dictionary<string, object> { { "success", true } };

            // Check installed XR plugins
            var installedPlugins = new List<string>();
            var xrOriginType = FindXRType("XROrigin");
            var xrRigType = FindXRType("XRRig");
            var xrInteractionManager = FindXRType("XRInteractionManager");

            result["xr_interaction_toolkit_installed"] = xrOriginType != null || xrRigType != null;

            // Check for specific XR loaders
            var oculusLoaderType = FindXRType("OculusLoader");
            if (oculusLoaderType != null) installedPlugins.Add("Oculus/Meta");

            var openXRLoaderType = FindXRType("OpenXRLoader");
            if (openXRLoaderType != null) installedPlugins.Add("OpenXR");

            var arCoreLoaderType = FindXRType("ARCoreLoader");
            if (arCoreLoaderType != null) installedPlugins.Add("ARCore");

            var arKitLoaderType = FindXRType("ARKitLoader");
            if (arKitLoaderType != null) installedPlugins.Add("ARKit");

            result["installed_plugins"] = installedPlugins;

            // Find XR Origin
            var originType = xrOriginType ?? xrRigType;
            if (originType != null)
            {
                var origins = FindObjectsByTypeCompat(originType);
                if (origins.Length > 0)
                {
                    var originComp = origins[0] as Component;
                    var originInfo = new Dictionary<string, object>
                    {
                        { "name", originComp.gameObject.name },
                        { "path", GetGameObjectPath(originComp.gameObject) },
                        { "type", originType.Name }
                    };

                    // Get tracking origin mode
                    try
                    {
                        var trackingProp = originType.GetProperty("RequestedTrackingOriginMode") ??
                                           originType.GetProperty("TrackingOriginMode");
                        if (trackingProp != null)
                            originInfo["tracking_origin"] = trackingProp.GetValue(originComp)?.ToString();
                    }
                    catch { }

                    result["xr_origin"] = originInfo;
                }
                else
                {
                    result["xr_origin"] = null;
                }
            }

            // Find interactors
            var interactors = new List<object>();
            var baseInteractorType = FindXRType("XRBaseInteractor") ?? FindXRType("XRBaseInputInteractor");
            if (baseInteractorType != null)
            {
                var found = FindObjectsByTypeCompat(baseInteractorType);
                foreach (var interactor in found)
                {
                    var comp = interactor as Component;
                    if (comp == null) continue;
                    interactors.Add(new Dictionary<string, object>
                    {
                        { "name", comp.gameObject.name },
                        { "type", comp.GetType().Name },
                        { "path", GetGameObjectPath(comp.gameObject) }
                    });
                }
            }
            result["interactors"] = interactors;
            result["interactor_count"] = interactors.Count;

            // Find interactables
            var interactables = new List<object>();
            var baseInteractableType = FindXRType("XRBaseInteractable");
            if (baseInteractableType != null)
            {
                var found = FindObjectsByTypeCompat(baseInteractableType);
                foreach (var interactable in found)
                {
                    var comp = interactable as Component;
                    if (comp == null) continue;
                    interactables.Add(new Dictionary<string, object>
                    {
                        { "name", comp.gameObject.name },
                        { "type", comp.GetType().Name },
                        { "path", GetGameObjectPath(comp.gameObject) }
                    });
                }
            }
            result["interactables"] = interactables;
            result["interactable_count"] = interactables.Count;

            return result;
        }
    }
}
