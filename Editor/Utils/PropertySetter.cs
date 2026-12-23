using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    /// <summary>
    /// Sets a component property from a JSON value. Either the value is in, or it throws and
    /// says why; it never skips a value.
    /// </summary>
    public static class PropertySetter
    {
        private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        /// <summary>
        /// `name` is a serialized name (m_Mass, my field), the public C# name (mass), or a
        /// serialized name without its m_ prefix.
        /// </summary>
        public static void Set(Component comp, string name, object value)
        {
            if (comp is Transform && (name == "parent" || name == "parentInternal"))
                throw new ArgumentException("Use move_gameobject to change the parent, so that it can be undone");
            if (SetSerialized(comp, name, value)) return;
            if (SetMember(comp, name, value)) return;

            if (name.Length > 0 && SetSerialized(comp, "m_" + char.ToUpperInvariant(name[0]) + name.Substring(1), value)) return;

            throw new ArgumentException($"Property '{name}' not found on {comp.GetType().Name}");
        }

        private static bool SetMember(Component comp, string name, object value)
        {
            var property = comp.GetType().GetProperty(name, AnyInstance);
            if (property != null && property.CanWrite)
            {
                property.SetValue(comp, ToType(value, property.PropertyType, name));
                return true;
            }
            var field = comp.GetType().GetField(name, AnyInstance);
            if (field != null)
            {
                field.SetValue(comp, ToType(value, field.FieldType, name));
                return true;
            }
            return false;
        }

        /// <summary>
        /// Sets what it can. Adds properties_set to the answer, and properties_failed with the
        /// reasons when some are not in.
        /// </summary>
        public static void SetAll(IEnumerable<Component> comps, Dictionary<string, object> properties, Dictionary<string, object> answer)
        {
            if (properties == null || properties.Count == 0) return;
            var failed = new Dictionary<string, object>();
            foreach (var comp in comps)
                foreach (var kvp in SetSerializedTogether(comp, properties, failed))
                {
                    try { Set(comp, kvp.Key, kvp.Value); }
                    catch (Exception ex) { failed[kvp.Key] = (ex.InnerException ?? ex).Message; }
                }

            answer["properties_set"] = properties.Keys.Where(k => !failed.ContainsKey(k)).ToList();
            if (failed.Count == 0) return;
            answer["properties_failed"] = failed;
            answer["warning"] = $"The component was added, but these properties were not set: {string.Join(", ", failed.Keys)}.";
        }

        /// <summary>
        /// Applies the serialized properties at once: one by one, OnValidate would clamp a new min
        /// to the old max. Returns the properties that are not serialized under the name given.
        /// </summary>
        private static List<KeyValuePair<string, object>> SetSerializedTogether(Component comp,
            Dictionary<string, object> properties, Dictionary<string, object> failed)
        {
            var others = new List<KeyValuePair<string, object>>();
            var staged = new List<KeyValuePair<string, object>>();
            var so = new SerializedObject(comp);
            foreach (var kvp in properties)
            {
                var prop = so.FindProperty(kvp.Key);
                if (prop == null)
                {
                    others.Add(kvp);
                    continue;
                }
                try
                {
                    Set(prop, kvp.Value);
                    staged.Add(kvp);
                }
                catch (Exception ex)
                {
                    failed[kvp.Key] = (ex.InnerException ?? ex).Message;
                    // It may be half in, a list for example: start again with the good ones.
                    so = new SerializedObject(comp);
                    foreach (var good in staged) Set(so.FindProperty(good.Key), good.Value);
                }
            }
            so.ApplyModifiedProperties();
            return others;
        }

        private static bool SetSerialized(Component comp, string name, object value)
        {
            var so = new SerializedObject(comp);
            var prop = so.FindProperty(name);
            if (prop == null) return false;
            Set(prop, value);
            so.ApplyModifiedProperties();
            return true;
        }

        // ───────────────────────── serialized properties ─────────────────────────

        public static void Set(SerializedProperty prop, object value)
        {
            if (value == null && prop.propertyType != SerializedPropertyType.ObjectReference)
                throw new ArgumentException($"'{prop.propertyPath}' needs a value, not null");

            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer:
                    long number = ToInteger(value);
                    prop.longValue = number;
                    if (prop.longValue != number)
                        throw new ArgumentException($"{number} does not fit in '{prop.propertyPath}'");
                    break;
                case SerializedPropertyType.Boolean:
                    prop.boolValue = Convert.ToBoolean(value, CultureInfo.InvariantCulture);
                    break;
                case SerializedPropertyType.Float:
                    prop.doubleValue = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case SerializedPropertyType.String:
                    if (!(value is string) && value is IEnumerable)
                        throw new ArgumentException($"'{prop.propertyPath}' needs a text");
                    prop.stringValue = Convert.ToString(value, CultureInfo.InvariantCulture);
                    break;
                case SerializedPropertyType.Character:
                    string text = value.ToString();
                    prop.intValue = text.Length == 1 && !(value is double) ? text[0] : (int)ToInteger(value);
                    break;
                case SerializedPropertyType.ArraySize:
                    prop.intValue = (int)ToInteger(value);
                    break;
                case SerializedPropertyType.LayerMask:
                    prop.intValue = ToLayerMask(value);
                    break;
                case SerializedPropertyType.Enum:
                    SetEnum(prop, value);
                    break;
                case SerializedPropertyType.ObjectReference:
                    var type = Regex.Match(prop.type, @"^PPtr<\$?(.+)>$");
                    var target = ToReference(value, type.Success ? type.Groups[1].Value : "Object");
                    prop.objectReferenceValue = target;
                    if (prop.objectReferenceValue != target)
                        throw new ArgumentException($"'{prop.propertyPath}' does not accept {target.name} ({target.GetType().Name})");
                    break;
                case SerializedPropertyType.Color:
                    prop.colorValue = TypeParser.ParseColor(NumberText(value, "r", "g", "b", "a"));
                    break;
                case SerializedPropertyType.Vector2:
                    prop.vector2Value = TypeParser.ParseVector2(NumberText(value, "x", "y"));
                    break;
                case SerializedPropertyType.Vector3:
                    prop.vector3Value = TypeParser.ParseVector3(NumberText(value, "x", "y", "z"));
                    break;
                case SerializedPropertyType.Vector4:
                    prop.vector4Value = TypeParser.ParseVector4(NumberText(value, "x", "y", "z", "w"));
                    break;
                case SerializedPropertyType.Quaternion:
                    prop.quaternionValue = ToQuaternion(value);
                    break;
                case SerializedPropertyType.Vector2Int:
                    prop.vector2IntValue = Vector2Int.RoundToInt(TypeParser.ParseVector2(NumberText(value, "x", "y")));
                    break;
                case SerializedPropertyType.Vector3Int:
                    prop.vector3IntValue = Vector3Int.RoundToInt(TypeParser.ParseVector3(NumberText(value, "x", "y", "z")));
                    break;
                case SerializedPropertyType.Rect:
                    var r = TypeParser.ParseVector4(NumberText(value, "x", "y", "width", "height"));
                    prop.rectValue = new Rect(r.x, r.y, r.z, r.w);
                    break;
                case SerializedPropertyType.Generic:
                    SetGeneric(prop, value);
                    break;
                default:
                    throw new NotSupportedException($"'{prop.propertyPath}' is a {prop.propertyType}, which can't be set with this tool");
            }
        }

        private static void SetGeneric(SerializedProperty prop, object value)
        {
            if (prop.isArray)
            {
                if (!(value is List<object> items))
                    throw new ArgumentException($"'{prop.propertyPath}' needs a list, e.g. [a, b]");
                prop.arraySize = items.Count;
                for (int i = 0; i < items.Count; i++) Set(prop.GetArrayElementAtIndex(i), items[i]);
                return;
            }

            if (!(value is Dictionary<string, object> fields))
                throw new ArgumentException($"'{prop.propertyPath}' ({prop.type}) needs an object with its fields, or use '{prop.propertyPath}.<field>' as the property");
            foreach (var kvp in fields)
            {
                var child = prop.FindPropertyRelative(kvp.Key)
                    ?? throw new ArgumentException($"'{prop.propertyPath}' ({prop.type}) has no field '{kvp.Key}'");
                Set(child, kvp.Value);
            }
        }

        private static void SetEnum(SerializedProperty prop, object value)
        {
            string text = Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
            // A number is the enum's value, not its place in the list.
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
            {
                prop.intValue = number;
                return;
            }

            // Several names are flags.
            var parts = text.Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries);
            var type = parts.Length == 1 ? null : FieldType(prop);
            if (parts.Length == 0 || (type != null && type.IsEnum && !type.IsDefined(typeof(FlagsAttribute), false)))
                throw new ArgumentException($"'{prop.propertyPath}' needs one of: {ShortList(prop.enumNames)}");
            int total = 0;
            foreach (var part in parts)
            {
                int index = IndexOfName(prop.enumNames, prop.enumDisplayNames, part);
                if (index < 0)
                    throw new ArgumentException($"'{part.Trim()}' is not a value of '{prop.propertyPath}'. Use one of: {ShortList(prop.enumNames)}");
                prop.enumValueIndex = index;
                total |= prop.intValue;
            }
            prop.intValue = total;
        }

        /// <summary>The C# type of a script's field; null for a built-in component, which has none.</summary>
        private static Type FieldType(SerializedProperty prop)
        {
            var type = prop.serializedObject.targetObject.GetType();
            foreach (string part in prop.propertyPath.Replace(".Array.data[", "[").Split('.'))
            {
                string name = part.Split('[')[0];
                FieldInfo field = null;
                for (var t = type; t != null && field == null; t = t.BaseType)
                    field = t.GetField(name, AnyInstance | BindingFlags.DeclaredOnly);
                if (field == null) return null;
                type = field.FieldType;
                if (part == name) continue;
                type = type.IsArray ? type.GetElementType() : type.IsGenericType ? type.GetGenericArguments()[0] : null;
                if (type == null) return null;
            }
            return type;
        }

        /// <summary>Finds "LeftShift", "Left Shift" or "leftshift"; -1 when there is none.</summary>
        public static int IndexOfName(string[] names, string[] displayNames, string wanted)
        {
            string Plain(string s) => s.Replace(" ", "").Replace("_", "");
            wanted = wanted.Trim();
            int i = Array.IndexOf(names, wanted);
            if (i < 0) i = Array.FindIndex(displayNames, n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (i < 0) i = Array.FindIndex(names, n => Plain(n).Equals(Plain(wanted), StringComparison.OrdinalIgnoreCase));
            return i;
        }

        // ───────────────────────── plain C# properties ─────────────────────────

        private static object ToType(object value, Type type, string name)
        {
            if (typeof(UnityEngine.Object).IsAssignableFrom(type)) return ToReference(value, type.Name, type);
            if (value == null)
            {
                if (type.IsValueType) throw new ArgumentException($"'{name}' needs a value, not null");
                return null;
            }
            if (type == typeof(LayerMask)) return (LayerMask)ToLayerMask(value);
            if (type.IsArray && value is List<object> items)
            {
                var element = type.GetElementType();
                var array = Array.CreateInstance(element, items.Count);
                for (int i = 0; i < items.Count; i++) array.SetValue(ToType(items[i], element, name), i);
                return array;
            }
            if (type.IsEnum)
            {
                string enumText = value.ToString().Replace('|', ',');
                if ((!enumText.Contains(",") || type.IsDefined(typeof(FlagsAttribute), false)) &&
                    Enum.TryParse(type, enumText, true, out var parsed)) return parsed;
                throw new ArgumentException($"'{value}' is not a value of '{name}'. Use one of: {ShortList(Enum.GetNames(type))}");
            }

            if (type == typeof(Quaternion)) return ToQuaternion(value);
            if (type == typeof(Vector2)) value = NumberText(value, "x", "y");
            else if (type == typeof(Vector3)) value = NumberText(value, "x", "y", "z");
            else if (type == typeof(Vector4)) value = NumberText(value, "x", "y", "z", "w");
            else if (type == typeof(Color)) value = NumberText(value, "r", "g", "b", "a");
            try { return TypeParser.ConvertValue(value, type); }
            catch (InvalidCastException) { throw new ArgumentException($"'{name}' is a {type.Name}, which can't be set from {value}"); }
        }

        // ───────────────────────── values ─────────────────────────

        private static long ToInteger(object value)
        {
            // A double can't hold every long.
            if (value is long || value is int) return Convert.ToInt64(value);
            if (value is string s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long whole)) return whole;
            double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return (long)Math.Round(d);
        }

        /// <summary>Three numbers are Euler angles in degrees, four are x, y, z, w.</summary>
        private static Quaternion ToQuaternion(object value)
        {
            bool hasW = value is Dictionary<string, object> dict && dict.ContainsKey("w");
            string text = hasW ? NumberText(value, "x", "y", "z", "w") : NumberText(value, "x", "y", "z");
            int count = TypeParser.ExtractNumbers(text).Length;
            if (count == 3) return Quaternion.Euler(TypeParser.ParseVector3(text));
            if (count != 4) throw new ArgumentException("A rotation needs 3 numbers (Euler angles) or 4 (x, y, z, w)");
            var v = TypeParser.ParseVector4(text);
            if (v.sqrMagnitude < 1e-6f) throw new ArgumentException("A rotation of 0, 0, 0, 0 is not valid; no rotation is 0, 0, 0, 1");
            return new Quaternion(v.x, v.y, v.z, v.w).normalized;
        }

        private static int ToLayerMask(object value)
        {
            if (value is List<object> list) return list.Aggregate(0, (mask, v) => mask | ToLayerMask(v));
            string text = Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long bits)) return (int)bits;
            if (text.Equals("Everything", StringComparison.OrdinalIgnoreCase)) return ~0;
            if (text.Equals("Nothing", StringComparison.OrdinalIgnoreCase)) return 0;
            int result = 0;
            foreach (var part in text.Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int layer = LayerMask.NameToLayer(part.Trim());
                if (layer < 0) throw new ArgumentException($"Layer not found: {part.Trim()}");
                result |= 1 << layer;
            }
            return result;
        }

        /// <summary>[1,2,3] and {x:1,y:2,z:3} become the "1,2,3" that TypeParser reads.</summary>
        public static string NumberText(object value, params string[] keys)
        {
            if ((value is List<object> l && l.Contains(null)) || (value is Dictionary<string, object> d && d.ContainsValue(null)))
                throw new ArgumentException("A number is missing (null)");
            if (value is List<object> list)
                return string.Join(",", list.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)));
            if (value is Dictionary<string, object> dict)
            {
                var wrong = dict.Keys.FirstOrDefault(k => !keys.Contains(k));
                if (wrong != null) throw new ArgumentException($"Unknown field '{wrong}'. Expected {string.Join(", ", keys)}");
                // Alpha may be left out.
                var missing = keys.FirstOrDefault(k => !dict.ContainsKey(k) && k != "a");
                if (missing != null) throw new ArgumentException($"Field '{missing}' is missing. Expected {string.Join(", ", keys)}");
                return string.Join(",", keys.Where(dict.ContainsKey).Select(k => Convert.ToString(dict[k], CultureInfo.InvariantCulture)));
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static string ShortList(string[] names)
            => string.Join(", ", names.Take(40)) + (names.Length > 40 ? $" and {names.Length - 40} more" : "");

        // ───────────────────────── references ─────────────────────────

        /// <summary>
        /// An asset path ("Assets/Red.mat", "Assets/Sheet.png#Walk_0" for one of several assets in a
        /// file), a scene object, or null / "None" for an empty reference. Give `type` when it is known.
        /// </summary>
        private static UnityEngine.Object ToReference(object value, string typeName, Type type = null)
        {
            string text = value?.ToString().Trim();
            if (string.IsNullOrEmpty(text) || text.Equals("none", StringComparison.OrdinalIgnoreCase) || text == "null")
                return null;

            bool Fits(UnityEngine.Object o)
            {
                if (o == null) return false;
                if (type != null) return type.IsInstanceOfType(o);
                for (var t = o.GetType(); t != null; t = t.BaseType)
                    if (t.Name == typeName) return true;
                return false;
            }

            // "Assets/B/Level.unity:/Player" is an object in a loaded scene.
            if ((text.StartsWith("Assets/") || text.StartsWith("Packages/")) && !text.Contains(".unity:/"))
                return AssetReference(text, typeName, Fits);

            var go = SceneLookup.Find(text);
            if (Fits(go)) return go;
            var fitting = go.GetComponents<Component>().Where(Fits).ToList();
            if (fitting.Count == 1) return fitting[0];
            throw new ArgumentException(fitting.Count == 0
                ? $"{text} has no {typeName}"
                : $"{text} has {fitting.Count} {typeName} components, and this tool can't tell them apart");
        }

        private static UnityEngine.Object AssetReference(string path, string typeName, Func<UnityEngine.Object, bool> fits)
        {
            string name = null;
            var main = AssetDatabase.LoadMainAssetAtPath(path);
            int hash = path.LastIndexOf('#');
            if (main == null && hash > 0)
            {
                name = path.Substring(hash + 1);
                path = path.Substring(0, hash);
                main = AssetDatabase.LoadMainAssetAtPath(path);
            }
            if (main == null) throw new ArgumentException($"No asset at {path}");

            if (name == null)
            {
                if (fits(main)) return main;
                // A prefab stands for the component on its root.
                var onRoot = main is GameObject go ? go.GetComponents<Component>().FirstOrDefault(fits) : null;
                if (onRoot != null) return onRoot;
            }

            var found = AssetDatabase.LoadAllAssetsAtPath(path).Where(o => fits(o) && (name == null || o.name == name)).ToList();
            if (found.Count == 1) return found[0];
            throw new ArgumentException(found.Count == 0
                ? $"{path} has no {typeName}{(name == null ? "" : $" named '{name}'")} (it is a {main.GetType().Name})"
                : $"{path} has {found.Count} {typeName} assets. Use {path}#name with one of: {ShortList(found.Select(o => o.name).ToArray())}");
        }
    }
}
