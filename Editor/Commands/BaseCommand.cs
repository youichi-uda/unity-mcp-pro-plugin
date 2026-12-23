using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public abstract class BaseCommand
    {
        protected static object Success(object data = null)
        {
            var result = new Dictionary<string, object>
            {
                { "success", true }
            };
            if (data != null)
            {
                result["data"] = data;
            }
            return result;
        }

        protected static object Success(string message)
        {
            return new Dictionary<string, object>
            {
                { "success", true },
                { "message", message }
            };
        }

        protected static string GetStringParam(Dictionary<string, object> p, string key, string defaultValue = null)
        {
            if (p.TryGetValue(key, out var val) && val != null)
                return val.ToString();
            return defaultValue;
        }

        protected static int GetIntParam(Dictionary<string, object> p, string key, int defaultValue = 0)
        {
            if (p.TryGetValue(key, out var val) && val != null)
            {
                if (val is double d) return (int)d;
                if (val is long l) return (int)l;
                if (val is int i) return i;
                if (int.TryParse(val.ToString(), out int parsed)) return parsed;
            }
            return defaultValue;
        }

        protected static bool GetBoolParam(Dictionary<string, object> p, string key, bool defaultValue = false)
        {
            if (p.TryGetValue(key, out var val) && val != null)
            {
                if (val is bool b) return b;
                if (bool.TryParse(val.ToString(), out bool parsed)) return parsed;
            }
            return defaultValue;
        }

        protected static float GetFloatParam(Dictionary<string, object> p, string key, float defaultValue = 0f)
        {
            if (p.TryGetValue(key, out var val) && val != null)
            {
                if (val is double d) return (float)d;
                if (val is float f) return f;
                if (val is long l) return l;
                if (val is int i) return i;
                if (float.TryParse(val.ToString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float parsed)) return parsed;
            }
            return defaultValue;
        }

        protected static Dictionary<string, object> GetDictParam(Dictionary<string, object> p, string key)
        {
            if (p.TryGetValue(key, out var val) && val is Dictionary<string, object> dict)
                return dict;
            return null;
        }

        protected static string[] GetStringListParam(Dictionary<string, object> p, string key)
        {
            if (p.TryGetValue(key, out var val) && val != null)
            {
                if (val is List<object> list)
                    return list.Select(x => x?.ToString() ?? "").ToArray();
                if (val is string s)
                    return new[] { s };
            }
            return null;
        }

        /// <summary>Throws when nothing matches, and when several objects do.</summary>
        protected static GameObject FindGameObject(string path) => SceneLookup.Find(path);

        protected static void ThrowIfPlaying(string commandName)
        {
            if (EditorApplication.isPlaying)
                throw new InvalidOperationException($"'{commandName}' cannot be used during Play Mode. Use stop_scene first.");
        }

        /// <summary>
        /// Call before writing a file or asset at a path that may already be taken. Undo does
        /// not bring a replaced file back, so replacing one needs overwrite: true. Rewriting a
        /// text file with the content it already has is not a replacement.
        /// </summary>
        protected static void RefuseOverwrite(Dictionary<string, object> p, string path,
            string newContent = null, string hint = null)
        {
            if (GetBoolParam(p, "overwrite")) return;
            string full = System.IO.Path.Combine(Application.dataPath, "..", path);
            if (!System.IO.File.Exists(full)) return;
            if (newContent != null && System.IO.File.ReadAllText(full) == newContent) return;
            throw new InvalidOperationException(
                $"{path} already exists; nothing was changed. {hint ?? "Use another path."} " +
                "Pass overwrite: true to replace it (undo can't bring the old content back).");
        }

        protected static void RecordUndo(UnityEngine.Object obj, string actionName)
        {
            Undo.RecordObject(obj, $"MCP: {actionName}");
        }

        /// <summary>
        /// Pass one writer for a long list of objects; without it the siblings are read each time.
        /// </summary>
        protected static string GetGameObjectPath(GameObject go, SceneLookup.PathWriter writer = null)
            => (writer ?? new SceneLookup.PathWriter()).Of(go);

        /// <summary>
        /// "BoxCollider", or "BoxCollider[1]" (0-based) when the object has several of them.
        /// </summary>
        protected static Component FindComponent(GameObject go, string componentName)
        {
            string typeName = componentName;
            int index = -1;
            int open = componentName.IndexOf('[');
            if (open > 0 && componentName.EndsWith("]") &&
                int.TryParse(componentName.Substring(open + 1, componentName.Length - open - 2), out index))
                typeName = componentName.Substring(0, open);

            var matches = go.GetComponents<Component>()
                .Where(c => c != null && c.GetType().Name.Equals(typeName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (open < 0 && matches.Count == 1) return matches[0];
            if (index >= 0 && index < matches.Count) return matches[index];
            if (matches.Count == 0)
                throw new ArgumentException($"Component '{typeName}' not found on {go.name}");
            throw new ArgumentException(
                $"{go.name} has {matches.Count} {typeName} component(s). Use {typeName}[0] to {typeName}[{matches.Count - 1}].");
        }

        // Version-guarded scene object queries:
        //  - 6000.5+ deprecated the FindObjectsSortMode overloads and FindFirstObjectByType;
        //    the replacement overloads do not exist before 6000.5.
        //  - FindObjectsByType itself only exists from 2021.3.18 / 2022.2.5, so 2021.3.x and
        //    2022.1/2022.2 (all patches) use FindObjectsOfType, which is not obsolete there.
        protected static T[] FindObjectsByTypeCompat<T>() where T : UnityEngine.Object
        {
#if UNITY_6000_5_OR_NEWER
            return UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Exclude);
#elif UNITY_2022_3_OR_NEWER
            return UnityEngine.Object.FindObjectsByType<T>(FindObjectsSortMode.None);
#else
            return UnityEngine.Object.FindObjectsOfType<T>();
#endif
        }

        protected static UnityEngine.Object[] FindObjectsByTypeCompat(Type type)
        {
#if UNITY_6000_5_OR_NEWER
            return UnityEngine.Object.FindObjectsByType(type, FindObjectsInactive.Exclude);
#elif UNITY_2022_3_OR_NEWER
            return UnityEngine.Object.FindObjectsByType(type, FindObjectsSortMode.None);
#else
            return UnityEngine.Object.FindObjectsOfType(type);
#endif
        }

        protected static UnityEngine.Object[] FindObjectsByTypeCompat(Type type, bool includeInactive)
        {
#if UNITY_6000_5_OR_NEWER
            return UnityEngine.Object.FindObjectsByType(type, includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude);
#elif UNITY_2022_3_OR_NEWER
            return UnityEngine.Object.FindObjectsByType(type, includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude, FindObjectsSortMode.None);
#else
            return UnityEngine.Object.FindObjectsOfType(type, includeInactive);
#endif
        }

        protected static T FindFirstObjectByTypeCompat<T>() where T : UnityEngine.Object
        {
#if UNITY_2022_3_OR_NEWER
            return UnityEngine.Object.FindAnyObjectByType<T>();
#else
            return UnityEngine.Object.FindObjectOfType<T>();
#endif
        }

        /// <summary>
        /// Code generators must not write scripts that reference a package that isn't
        /// installed: the resulting compile error blocks every domain reload (and Play Mode)
        /// for the whole project until the user deletes the file.
        /// </summary>
        protected static void RequirePackageType(string assemblyQualifiedTypeName, string packageId, string toolName)
        {
            if (Type.GetType(assemblyQualifiedTypeName) == null)
                throw new InvalidOperationException(
                    $"{toolName} generates code that needs the '{packageId}' package, which is not installed. " +
                    $"Install it first (add_package identifier: '{packageId}'), then retry.");
        }

        protected static object GetSerializedPropertyValue(SerializedProperty prop)
        {
            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer: return prop.intValue;
                case SerializedPropertyType.Boolean: return prop.boolValue;
                case SerializedPropertyType.Float: return prop.floatValue;
                case SerializedPropertyType.String: return prop.stringValue;
                case SerializedPropertyType.Color:
                    var c = prop.colorValue;
                    return $"Color({c.r},{c.g},{c.b},{c.a})";
                case SerializedPropertyType.Vector2:
                    var v2 = prop.vector2Value;
                    return $"Vector2({v2.x},{v2.y})";
                case SerializedPropertyType.Vector3:
                    var v3 = prop.vector3Value;
                    return $"Vector3({v3.x},{v3.y},{v3.z})";
                case SerializedPropertyType.Vector4:
                    var v4 = prop.vector4Value;
                    return $"Vector4({v4.x},{v4.y},{v4.z},{v4.w})";
                case SerializedPropertyType.Enum:
                    return prop.enumDisplayNames.Length > prop.enumValueIndex && prop.enumValueIndex >= 0
                        ? prop.enumDisplayNames[prop.enumValueIndex]
                        : prop.enumValueIndex.ToString();
                case SerializedPropertyType.ObjectReference:
                    return prop.objectReferenceValue != null ? prop.objectReferenceValue.name : null;
                case SerializedPropertyType.Quaternion:
                    var q = prop.quaternionValue.eulerAngles;
                    return $"Euler({q.x},{q.y},{q.z})";
                case SerializedPropertyType.Rect:
                    var r = prop.rectValue;
                    return $"Rect({r.x},{r.y},{r.width},{r.height})";
                case SerializedPropertyType.Bounds:
                    var b = prop.boundsValue;
                    return $"Bounds(center:{b.center}, size:{b.size})";
                default:
                    return prop.propertyType.ToString();
            }
        }

        protected static void SetSerializedPropertyValue(SerializedProperty prop, object value)
        {
            string strVal = value?.ToString() ?? "";

            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer:
                    prop.intValue = Convert.ToInt32(value);
                    break;
                case SerializedPropertyType.Boolean:
                    prop.boolValue = Convert.ToBoolean(value);
                    break;
                case SerializedPropertyType.Float:
                    prop.floatValue = Convert.ToSingle(value);
                    break;
                case SerializedPropertyType.String:
                    prop.stringValue = strVal;
                    break;
                case SerializedPropertyType.Color:
                    prop.colorValue = TypeParser.ParseColor(strVal);
                    break;
                case SerializedPropertyType.Vector2:
                    prop.vector2Value = TypeParser.ParseVector2(strVal);
                    break;
                case SerializedPropertyType.Vector3:
                    prop.vector3Value = TypeParser.ParseVector3(strVal);
                    break;
                case SerializedPropertyType.Vector4:
                    prop.vector4Value = TypeParser.ParseVector4(strVal);
                    break;
                case SerializedPropertyType.Quaternion:
                    prop.quaternionValue = Quaternion.Euler(TypeParser.ParseVector3(strVal));
                    break;
                case SerializedPropertyType.Enum:
                    if (int.TryParse(strVal, out int enumIdx))
                        prop.enumValueIndex = enumIdx;
                    else
                    {
                        for (int i = 0; i < prop.enumDisplayNames.Length; i++)
                        {
                            if (prop.enumDisplayNames[i].Equals(strVal, StringComparison.OrdinalIgnoreCase))
                            {
                                prop.enumValueIndex = i;
                                break;
                            }
                        }
                    }
                    break;
            }
        }
    }
}
