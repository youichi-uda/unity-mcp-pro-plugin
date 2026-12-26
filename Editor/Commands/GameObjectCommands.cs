using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class GameObjectCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("add_gameobject", AddGameObject);
            router.Register("delete_gameobject", DeleteGameObject);
            router.Register("rename_gameobject", RenameGameObject);
            router.Register("get_components", GetComponents);
            router.Register("update_component", UpdateComponent);
            router.Register("add_component", AddComponent);
            router.Register("set_transform", SetTransform);
            router.Register("duplicate_gameobject", DuplicateGameObject);
            router.Register("move_gameobject", MoveGameObject);
            router.Register("select_gameobject", SelectGameObject);
            router.Register("find_gameobjects", FindGameObjects);
        }

        private static object AddGameObject(Dictionary<string, object> p)
        {
            string name = GetStringParam(p, "name", "GameObject");
            string type = GetStringParam(p, "type", "Empty");
            string parentPath = GetStringParam(p, "parent");
            var parent = string.IsNullOrEmpty(parentPath) ? null : FindGameObject(parentPath).transform;

            // Read before the object is made, so that an error leaves nothing behind.
            var props = GetDictParam(p, "properties");
            Vector3? Read(string key) => props != null && props.TryGetValue(key, out var given) && given != null
                ? TypeParser.ParseVector3(PropertySetter.NumberText(given, "x", "y", "z")) : (Vector3?)null;
            var position = Read("position");
            var rotation = Read("rotation");
            var scale = Read("scale");

            var component = ComponentFor(type, out var lightType);
            GameObject go;

            switch (TypeKey(type))
            {
                case "cube": go = GameObject.CreatePrimitive(PrimitiveType.Cube); break;
                case "sphere": go = GameObject.CreatePrimitive(PrimitiveType.Sphere); break;
                case "capsule": go = GameObject.CreatePrimitive(PrimitiveType.Capsule); break;
                case "cylinder": go = GameObject.CreatePrimitive(PrimitiveType.Cylinder); break;
                case "plane": go = GameObject.CreatePrimitive(PrimitiveType.Plane); break;
                case "quad": go = GameObject.CreatePrimitive(PrimitiveType.Quad); break;
                default: go = new GameObject(); break;
            }

            // Before the component is added: in Play Mode its Awake runs at once, and may read all of this.
            go.name = name;
            if (parent != null) go.transform.SetParent(parent, false);

            if (position.HasValue) go.transform.position = position.Value;
            if (rotation.HasValue) go.transform.eulerAngles = rotation.Value;
            if (scale.HasValue) go.transform.localScale = scale.Value;

            if (component != null)
            {
                var made = component == typeof(Transform) ? go.transform : go.AddComponent(component);
                if (made == null)
                {
                    UnityEngine.Object.DestroyImmediate(go);
                    throw new InvalidOperationException($"Unity refused to add {component.Name} (see the console); nothing was created");
                }
                if (made is Light light && lightType.HasValue) light.type = lightType.Value;
            }

            // Last: a redo brings the object back as it is here.
            Undo.RegisterCreatedObjectUndo(go, $"MCP: Create {name}");

            return new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "type", type },
                { "path", GetGameObjectPath(go) }
            };
        }

        private static string TypeKey(string type) => type.Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");

        /// <summary>
        /// The component that makes an object of this type, or null for an empty one and the basic
        /// shapes. An unknown type is an error: it used to give an empty object.
        /// </summary>
        private static Type ComponentFor(string type, out LightType? lightType)
        {
            lightType = null;
            string key = TypeKey(type);
            switch (key)
            {
                case "": case "empty": case "gameobject": case "none": case "transform":
                case "cube": case "sphere": case "capsule": case "cylinder": case "plane": case "quad":
                    return null;
                case "pointlight": lightType = LightType.Point; return typeof(Light);
                case "spotlight": case "spot": lightType = LightType.Spot; return typeof(Light);
                case "directionallight": lightType = LightType.Directional; return typeof(Light);
                case "sprite": case "2dsprite": return typeof(SpriteRenderer);
            }

            var found = TypeParser.FindComponentType(type.Trim());
            string space = found?.Namespace ?? "";
            if (found == typeof(Canvas) || found == typeof(RectTransform) || space.StartsWith("UnityEngine.UI") || space == "TMPro" ||
                new[] { "button", "text", "image", "panel", "slider", "toggle", "dropdown", "inputfield", "scrollview", "canvas" }.Contains(key))
                throw new ArgumentException($"'{type}' is a UI element; nothing was created. Use create_canvas for a canvas, and add_ui_element for what goes on it.");
            if (found == null || found.IsAbstract)
                throw new ArgumentException($"Unknown type: {type}; nothing was created. Use Empty, Cube, Sphere, Capsule, Cylinder, Plane, Quad, " +
                    "Point Light, Spot Light, Directional Light, or the name of a component such as Camera or AudioSource.");
            return found;
        }

        private static object DeleteGameObject(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            var go = FindGameObject(path);
            string goName = go.name;
            Undo.DestroyObjectImmediate(go);
            return Success($"Deleted GameObject: {goName}");
        }

        private static object RenameGameObject(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            string newName = GetStringParam(p, "new_name");

            if (string.IsNullOrEmpty(newName))
                throw new ArgumentException("new_name is required");

            var go = FindGameObject(path);
            RecordUndo(go, "Rename");
            string oldName = go.name;
            go.name = newName;

            return Success($"Renamed '{oldName}' to '{newName}'");
        }

        private static object GetComponents(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            string componentFilter = GetStringParam(p, "component");

            var go = FindGameObject(path);
            var components = go.GetComponents<Component>();
            var result = new List<object>();
            var seen = new Dictionary<string, int>();

            foreach (var comp in components)
            {
                if (comp == null) continue;
                string typeName = comp.GetType().Name;
                seen.TryGetValue(typeName, out int index);
                seen[typeName] = index + 1;

                if (componentFilter != null &&
                    !typeName.Equals(componentFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                var compData = new Dictionary<string, object>
                {
                    { "type", typeName }
                };
                // For update_component: BoxCollider[1] is the one with index 1.
                if (components.Count(c => c != null && c.GetType().Name == typeName) > 1)
                    compData["index"] = index;

                // Serialize properties using SerializedObject
                var so = new SerializedObject(comp);
                var props = new Dictionary<string, object>();
                var prop = so.GetIterator();

                if (prop.NextVisible(true))
                {
                    do
                    {
                        if (prop.name == "m_Script") continue;
                        props[prop.name] = GetSerializedPropertyValue(prop);
                    }
                    while (prop.NextVisible(false));
                }

                compData["properties"] = props;
                result.Add(compData);
            }

            return new Dictionary<string, object>
            {
                { "gameObject", go.name },
                { "components", result }
            };
        }

        private static object UpdateComponent(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            string componentName = GetStringParam(p, "component");
            string property = GetStringParam(p, "property");
            object value = p.ContainsKey("value") ? p["value"] : null;

            if (string.IsNullOrEmpty(componentName))
                throw new ArgumentException("component is required");
            if (string.IsNullOrEmpty(property))
                throw new ArgumentException("property is required");
            // Leaving it out must not empty a reference; null does that.
            if (!p.ContainsKey("value"))
                throw new ArgumentException("value is required (null empties a reference)");

            var go = FindGameObject(path);
            var comp = FindComponent(go, componentName);

            RecordUndo(comp, $"Update {componentName}.{property}");

            PropertySetter.Set(comp, property, value);

            EditorUtility.SetDirty(comp);
            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "message", $"Updated {componentName}.{property}" }
            };
            // Read back what is really there: Unity may clamp it, or OnValidate may change it.
            var stored = new SerializedObject(comp).FindProperty(property);
            if (stored != null) result["value"] = GetSerializedPropertyValue(stored);
            return result;
        }

        private static object AddComponent(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            string componentName = GetStringParam(p, "component");

            if (string.IsNullOrEmpty(componentName))
                throw new ArgumentException("component is required");

            var go = FindGameObject(path);

            // Try to find the type
            Type componentType = TypeParser.FindComponentType(componentName);
            if (componentType == null)
                throw new ArgumentException($"Component type not found: {componentName}");

            var comp = Undo.AddComponent(go, componentType);
            if (comp == null)
                throw new InvalidOperationException($"Unity refused to add {componentType.Name} to {go.name} (see the console)");

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "component", componentType.Name }
            };
            PropertySetter.SetAll(new[] { comp }, GetDictParam(p, "properties"), result);
            return result;
        }

        private static object SetTransform(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            string posStr = GetStringParam(p, "position");
            string rotStr = GetStringParam(p, "rotation");
            string scaleStr = GetStringParam(p, "scale");
            bool local = GetBoolParam(p, "local");

            var go = FindGameObject(path);
            RecordUndo(go.transform, "Set Transform");

            if (posStr != null)
            {
                var pos = TypeParser.ParseVector3(posStr);
                if (local) go.transform.localPosition = pos;
                else go.transform.position = pos;
            }

            if (rotStr != null)
            {
                var rot = TypeParser.ParseVector3(rotStr);
                if (local) go.transform.localEulerAngles = rot;
                else go.transform.eulerAngles = rot;
            }

            if (scaleStr != null)
            {
                go.transform.localScale = TypeParser.ParseVector3(scaleStr);
            }

            EditorUtility.SetDirty(go);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "position", $"{go.transform.position.x},{go.transform.position.y},{go.transform.position.z}" },
                { "rotation", $"{go.transform.eulerAngles.x},{go.transform.eulerAngles.y},{go.transform.eulerAngles.z}" },
                { "scale", $"{go.transform.localScale.x},{go.transform.localScale.y},{go.transform.localScale.z}" }
            };
        }

        private static object DuplicateGameObject(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            string newName = GetStringParam(p, "new_name");
            string parentPath = GetStringParam(p, "parent");

            var original = FindGameObject(path);
            var parent = string.IsNullOrEmpty(parentPath) ? original.transform.parent : FindGameObject(parentPath).transform;
            string name = !string.IsNullOrEmpty(newName) ? newName : original.name + " (Copy)";

            // Instantiate gives a copy that is no longer linked to its prefab.
            var duplicate = HasPrefabParts(original) ? DuplicateLinked(original) : null;
            if (duplicate != null)
            {
                RecordUndo(duplicate, $"Duplicate {original.name}");
                duplicate.name = name;
                if (parent != original.transform.parent)
                {
                    var t = duplicate.transform;
                    var (position, rotation, scale) = (t.localPosition, t.localRotation, t.localScale);
                    Undo.SetTransformParent(t, parent, $"MCP: Duplicate {original.name}");
                    RecordUndo(t, $"Duplicate {original.name}");
                    (t.localPosition, t.localRotation, t.localScale) = (position, rotation, scale);
                }
            }
            else
            {
                duplicate = UnityEngine.Object.Instantiate(original);
                duplicate.name = name;
                if (parent != null) duplicate.transform.SetParent(parent, false);
                // Without a parent it is made in the active scene, which may be another one.
                else if (duplicate.scene != original.scene && original.scene.isLoaded)
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(duplicate, original.scene);
                Undo.RegisterCreatedObjectUndo(duplicate, $"MCP: Duplicate {original.name}");
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "original", GetGameObjectPath(original) },
                { "duplicate", GetGameObjectPath(duplicate) },
                { "name", duplicate.name }
            };
        }

        private static bool HasPrefabParts(GameObject go)
            => !EditorApplication.isPlaying && go.GetComponentsInChildren<Transform>(true).Any(t => PrefabUtility.IsPartOfPrefabInstance(t));

        /// <summary>What Ctrl+D does: prefabs in the copy stay linked. Null when Unity makes no copy.</summary>
        private static GameObject DuplicateLinked(GameObject original)
        {
            var selected = Selection.objects;
            try
            {
                Selection.objects = new UnityEngine.Object[] { original };
                Unsupported.DuplicateGameObjectsUsingPasteboard();
                var copy = Selection.activeGameObject;
                return copy != null && copy != original && copy.scene == original.scene ? copy : null;
            }
            finally { Selection.objects = selected; }
        }

        private static object MoveGameObject(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            string newParentPath = GetStringParam(p, "new_parent");
            int siblingIndex = GetIntParam(p, "sibling_index", -1);

            var go = FindGameObject(path);
            // Found before the move, because the move changes what Enemy[1] means.
            var newParent = string.IsNullOrEmpty(newParentPath) ? null : FindGameObject(newParentPath).transform;
            if (newParent != null && newParent.IsChildOf(go.transform))
                throw new ArgumentException($"'{newParentPath}' is '{go.name}' itself or inside it; nothing was moved");
            var oldParent = go.transform.parent;
            if (oldParent != null && oldParent != newParent && IsFixedInPrefab(go))
                throw new InvalidOperationException($"'{go.name}' belongs to the prefab instance '{PrefabUtility.GetOutermostPrefabInstanceRoot(go).name}', and Unity does not let its parts be moved; nothing was moved. " +
                    "Change the prefab itself, or unpack the instance first (PrefabUtility.UnpackPrefabInstance with execute_editor_script).");
            Undo.SetTransformParent(go.transform, newParent, $"MCP: Move {go.name}");
            if (go.transform.parent != newParent)
                throw new InvalidOperationException($"Unity did not move '{go.name}' (see the console); it is still at {GetGameObjectPath(go)}");

            string note = null;
            if (siblingIndex >= 0)
            {
                if (newParent != null)
                {
                    Undo.RegisterChildrenOrderUndo(newParent, $"MCP: Move {go.name}");
                    go.transform.SetSiblingIndex(siblingIndex);
                }
                else if (UndoSetSiblingIndex != null)
                    UndoSetSiblingIndex.Invoke(null, new object[] { go.transform, siblingIndex, $"MCP: Move {go.name}" });
                else
                {
                    go.transform.SetSiblingIndex(siblingIndex);
                    note = "This Unity version has no undo for the order of objects at the top of the scene, so an undo may leave the order as it is now.";
                }
            }

            EditorUtility.SetDirty(go);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "newPath", GetGameObjectPath(go) },
                { "siblingIndex", go.transform.GetSiblingIndex() }
            };
            if (note != null) result["note"] = note;
            return result;
        }

        /// <summary>Null on 2021.3 and on the first 2022.3 releases. No version symbol tells those from 2022.3.10, which has it.</summary>
        private static readonly System.Reflection.MethodInfo UndoSetSiblingIndex =
            typeof(Undo).GetMethod("SetSiblingIndex", new[] { typeof(Transform), typeof(int), typeof(string) });

        private static bool IsFixedInPrefab(GameObject go)
            => !EditorApplication.isPlaying && PrefabUtility.IsPartOfPrefabInstance(go) &&
                !PrefabUtility.IsAnyPrefabInstanceRoot(go) && !PrefabUtility.IsAddedGameObjectOverride(go);

        private static object SelectGameObject(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            bool ping = GetBoolParam(p, "ping", true);

            var go = FindGameObject(path);
            Selection.activeGameObject = go;

            if (ping)
                EditorGUIUtility.PingObject(go);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "selected", go.name },
                { "path", GetGameObjectPath(go) }
            };
        }

        private static object FindGameObjects(Dictionary<string, object> p)
        {
            string query = GetStringParam(p, "query");
            string tag = GetStringParam(p, "tag");
            string componentName = GetStringParam(p, "component");
            string layerName = GetStringParam(p, "layer");
            bool includeInactive = GetBoolParam(p, "include_inactive");
            int maxResults = GetIntParam(p, "max_results", 100);

            var results = new List<object>();


            // Collect candidates
            Type componentType = null;
            if (!string.IsNullOrEmpty(componentName))
            {
                componentType = TypeParser.FindComponentType(componentName);
                if (componentType == null)
                    throw new ArgumentException($"Component type not found: {componentName}");
            }

            int layerIndex = -1;
            if (!string.IsNullOrEmpty(layerName))
            {
                layerIndex = LayerMask.NameToLayer(layerName);
                if (layerIndex < 0)
                    throw new ArgumentException($"Layer not found: {layerName}");
            }

            // All loaded scenes, the active one first.
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var scenes = Enumerable.Range(0, UnityEngine.SceneManagement.SceneManager.sceneCount)
                .Select(UnityEngine.SceneManagement.SceneManager.GetSceneAt)
                .Where(s => s.isLoaded).OrderBy(s => s == active ? 0 : 1).ToList();
            var candidates = scenes.SelectMany(s => s.GetRootGameObjects())
                .SelectMany(root => root.GetComponentsInChildren<Transform>(includeInactive)).Select(t => t.gameObject).ToList();

            // DontDestroyOnLoad objects are in a scene that is not listed.
            if (EditorApplication.isPlaying)
                candidates.AddRange(FindObjectsByTypeCompat(typeof(Transform), includeInactive).Cast<Transform>()
                    .Select(t => t.gameObject).Where(g => !scenes.Contains(g.scene)));

            if (!string.IsNullOrEmpty(tag))
            {
                if (!UnityEditorInternal.InternalEditorUtility.tags.Contains(tag))
                    throw new ArgumentException($"Tag not found: {tag}");
                candidates.RemoveAll(c => !c.CompareTag(tag));
                // Those in no listed scene.
                candidates.AddRange(GameObject.FindGameObjectsWithTag(tag).Except(candidates).ToList());
            }

            int total = 0;
            var writer = new SceneLookup.PathWriter();
            foreach (var go in candidates)
            {
                if (!includeInactive && !go.activeInHierarchy) continue;

                // Name filter
                if (!string.IsNullOrEmpty(query))
                {
                    if (go.name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }

                // Component filter
                if (componentType != null && go.GetComponent(componentType) == null)
                    continue;

                // Layer filter
                if (layerIndex >= 0 && go.layer != layerIndex)
                    continue;

                total++;
                if (results.Count >= maxResults) continue;
                var item = new Dictionary<string, object>
                {
                    { "name", go.name },
                    { "path", GetGameObjectPath(go, writer) },
                    { "tag", go.tag },
                    { "layer", LayerMask.LayerToName(go.layer) },
                    { "active", go.activeSelf },
                    { "childCount", go.transform.childCount }
                };
                if (scenes.Count > 1) item["scene"] = go.scene.name;
                results.Add(item);
            }

            var answer = new Dictionary<string, object>
            {
                { "count", results.Count },
                { "total", total },
                { "results", results }
            };
            if (total > results.Count)
                answer["warning"] = $"{total} objects match, and only the first {results.Count} are listed. Pass a larger max_results, or a narrower search.";
            else if (total == 0 && !includeInactive)
                answer["note"] = "Inactive objects were not searched; include_inactive: true does that.";
            return answer;
        }

        // Helper methods now in BaseCommand: FindComponent, GetGameObjectPath, GetSerializedPropertyValue, SetSerializedPropertyValue
    }
}
