using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class CustomEditorCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_custom_inspector", CreateCustomInspector);
            router.Register("create_editor_window", CreateEditorWindow);
            router.Register("create_property_drawer", CreatePropertyDrawer);
            router.Register("create_scriptable_wizard", CreateScriptableWizard);
        }

        private static object CreateCustomInspector(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_custom_inspector");

            string targetScript = GetStringParam(p, "target_script");
            if (string.IsNullOrEmpty(targetScript))
                throw new ArgumentException("target_script is required");

            // The class can be in a namespace, so the generated code names it in full.
            Type targetType = targetScript.EndsWith(".cs")
                ? AssetDatabase.LoadAssetAtPath<MonoScript>(targetScript)?.GetClass() : null;
            if (targetType == null || !typeof(MonoBehaviour).IsAssignableFrom(targetType))
                targetType = FindType(targetScript.EndsWith(".cs") ? Path.GetFileNameWithoutExtension(targetScript) : targetScript,
                    typeof(MonoBehaviour), "generating its inspector");
            RequireVisible(targetType);
            string className = targetType.Name;
            string typeReference = CodeName(targetType);

            string scriptPath = GetStringParam(p, "script_path", $"Assets/Editor/{className}Editor.cs");
            scriptPath = AssetPathOf(scriptPath, ".cs");

            // Get field customizations
            var fieldsList = p.ContainsKey("fields") ? p["fields"] as List<object> : null;

            CheckInspectorFields(targetType, fieldsList);
            string editorClass = ClassNameOf(scriptPath);
            RefuseTakenTypeNames(new[] { editorClass }, scriptPath);

            // The fields that Unity shows, those of the base classes first
            var discoveredFields = new List<Dictionary<string, string>>();
            if (targetType != null)
            {
                foreach (var field in SerializedFields(targetType))
                {
                    if (field.GetCustomAttribute<HideInInspector>() == null)
                    {
                        discoveredFields.Add(new Dictionary<string, string>
                        {
                            { "name", field.Name },
                            { "fieldType", field.FieldType.Name }
                        });
                    }
                }
            }

            var sb = new StringBuilder();
            sb.AppendLine("using UnityEditor;");
            sb.AppendLine("using UnityEngine;");
            sb.AppendLine();
            sb.AppendLine($"[CustomEditor(typeof({typeReference}))]");
            sb.AppendLine($"public class {editorClass} : UnityEditor.Editor");
            sb.AppendLine("{");

            // Declare SerializedProperty fields
            if (fieldsList != null && fieldsList.Count > 0)
            {
                foreach (var fieldObj in fieldsList)
                {
                    var field = fieldObj as Dictionary<string, object>;
                    if (field == null) continue;
                    string fieldName = field.ContainsKey("name") ? field["name"].ToString() : "";
                    string fieldType = field.ContainsKey("type") ? field["type"].ToString() : "default";
                    if (string.IsNullOrEmpty(fieldName)) continue;
                    if (fieldType == "space" || fieldType == "header" || fieldType == "button") continue;
                    sb.AppendLine($"    private SerializedProperty {VariableOf(fieldName)};");
                }

                // Foldout booleans
                foreach (var fieldObj in fieldsList)
                {
                    var field = fieldObj as Dictionary<string, object>;
                    if (field == null) continue;
                    string fieldType = field.ContainsKey("type") ? field["type"].ToString() : "default";
                    string fieldName = field.ContainsKey("name") ? field["name"].ToString() : "";
                    if (fieldType == "foldout")
                        sb.AppendLine($"    private bool _show{VariableOf(fieldName)} = true;");
                }
            }
            else
            {
                // Auto-generate from discovered fields
                foreach (var field in discoveredFields)
                {
                    sb.AppendLine($"    private SerializedProperty {VariableOf(field["name"])};");
                }
            }

            sb.AppendLine();
            sb.AppendLine("    private void OnEnable()");
            sb.AppendLine("    {");

            if (fieldsList != null && fieldsList.Count > 0)
            {
                foreach (var fieldObj in fieldsList)
                {
                    var field = fieldObj as Dictionary<string, object>;
                    if (field == null) continue;
                    string fieldName = field.ContainsKey("name") ? field["name"].ToString() : "";
                    string fieldType = field.ContainsKey("type") ? field["type"].ToString() : "default";
                    if (string.IsNullOrEmpty(fieldName) || fieldType == "space" || fieldType == "header" || fieldType == "button") continue;
                    sb.AppendLine($"        {VariableOf(fieldName)} = serializedObject.FindProperty(\"{fieldName}\");");
                }
            }
            else
            {
                foreach (var field in discoveredFields)
                {
                    sb.AppendLine($"        {VariableOf(field["name"])} = serializedObject.FindProperty(\"{field["name"]}\");");
                }
            }

            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    public override void OnInspectorGUI()");
            sb.AppendLine("    {");
            sb.AppendLine("        serializedObject.Update();");
            sb.AppendLine();

            if (fieldsList != null && fieldsList.Count > 0)
            {
                foreach (var fieldObj in fieldsList)
                {
                    var field = fieldObj as Dictionary<string, object>;
                    if (field == null) continue;
                    string fieldName = field.ContainsKey("name") ? field["name"].ToString() : "";
                    string fieldType = field.ContainsKey("type") ? field["type"].ToString() : "default";
                    string label = field.ContainsKey("label") ? field["label"].ToString() : PropertyOf(fieldName) ?? fieldName;
                    string variable = VariableOf(fieldName);

                    switch (fieldType)
                    {
                        case "slider":
                            float min = GetFloatParam(field, "min", 0f);
                            float max = GetFloatParam(field, "max", 1f);
                            sb.AppendLine($"        EditorGUILayout.Slider({variable}, {FloatCode(min)}, {FloatCode(max)}, new GUIContent({TextCode(label)}));");
                            break;
                        case "color":
                            sb.AppendLine($"        EditorGUILayout.PropertyField({variable}, new GUIContent({TextCode(label)}));");
                            break;
                        case "gradient":
                            sb.AppendLine($"        EditorGUILayout.PropertyField({variable}, new GUIContent({TextCode(label)}));");
                            break;
                        case "reorderable_list":
                            sb.AppendLine($"        EditorGUILayout.PropertyField({variable}, new GUIContent({TextCode(label)}), true);");
                            break;
                        case "foldout":
                            sb.AppendLine($"        _show{variable} = EditorGUILayout.Foldout(_show{variable}, {TextCode(label)}, true);");
                            sb.AppendLine($"        if (_show{variable})");
                            sb.AppendLine("        {");
                            sb.AppendLine("            EditorGUI.indentLevel++;");
                            sb.AppendLine($"            EditorGUILayout.PropertyField({variable}, true);");
                            sb.AppendLine("            EditorGUI.indentLevel--;");
                            sb.AppendLine("        }");
                            break;
                        case "button":
                            sb.AppendLine($"        if (GUILayout.Button({TextCode(label)}))");
                            sb.AppendLine("        {");
                            sb.AppendLine($"            (({typeReference})target).{fieldName}();");
                            sb.AppendLine("        }");
                            break;
                        case "space":
                            sb.AppendLine("        EditorGUILayout.Space();");
                            break;
                        case "header":
                            sb.AppendLine($"        EditorGUILayout.LabelField({TextCode(label)}, EditorStyles.boldLabel);");
                            break;
                        default:
                            sb.AppendLine($"        EditorGUILayout.PropertyField({variable}, new GUIContent({TextCode(label)}));");
                            break;
                    }
                }
            }
            else
            {
                // Auto-generated fields
                foreach (var field in discoveredFields)
                {
                    string variable = VariableOf(field["name"]);
                    // Null when Unity does not save a field of this type.
                    sb.AppendLine($"        if ({variable} != null) EditorGUILayout.PropertyField({variable}, true);");
                }

                if (discoveredFields.Count == 0)
                {
                    sb.AppendLine("        DrawDefaultInspector();");
                }
            }

            sb.AppendLine();
            sb.AppendLine("        serializedObject.ApplyModifiedProperties();");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            RefuseOverwrite(p, scriptPath, sb.ToString());
            RefuseUncompilableAt(scriptPath, sb.ToString());
            string fullPath = Path.Combine(ProjectRoot, scriptPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, sb.ToString());
            AssetRefresh.Scripts(fullPath);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", scriptPath },
                { "target_class", className },
                { "discovered_fields", discoveredFields.Count },
                { "custom_fields", fieldsList?.Count ?? 0 }
            };
            WarnOutsideEditorFolder(result, scriptPath);
            return result;
        }

        /// <summary>"Speed" for the field that C# makes for [field: SerializeField] float Speed { get; set; }, else null.</summary>
        private static string PropertyOf(string fieldName)
        {
            var match = System.Text.RegularExpressions.Regex.Match(fieldName, "^<(.+)>k__BackingField$");
            return match.Success ? match.Groups[1].Value : null;
        }

        /// <summary>The variable for a field in the generated inspector. The field of a property has &lt; and &gt; in its name.</summary>
        private static string VariableOf(string fieldName)
            => "_" + (PropertyOf(fieldName) is string property ? property + "_property" : fieldName);

        private static object CreateEditorWindow(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_editor_window");

            string title = GetStringParam(p, "title");
            if (string.IsNullOrEmpty(title))
                throw new ArgumentException("title is required");

            string scriptPath = GetStringParam(p, "script_path", $"Assets/Editor/{NameFromTitle(title)}Window.cs");
            string menuPath = GetStringParam(p, "menu_path", $"Window/{title}");
            string sizeStr = GetStringParam(p, "size", "400,300");

            scriptPath = AssetPathOf(scriptPath, ".cs");

            string windowClass = ClassNameOf(scriptPath);
            RefuseTakenTypeNames(new[] { windowClass }, scriptPath);

            var sizeParts = sizeStr.Split(',');
            int width = sizeParts.Length > 0 ? int.Parse(sizeParts[0].Trim()) : 400;
            int height = sizeParts.Length > 1 ? int.Parse(sizeParts[1].Trim()) : 300;

            var fieldsList = p.ContainsKey("fields") ? p["fields"] as List<object> : null;
            CheckWindowFields(fieldsList);

            var sb = new StringBuilder();
            sb.AppendLine("using UnityEditor;");
            sb.AppendLine("using UnityEngine;");
            sb.AppendLine();
            sb.AppendLine($"public class {windowClass} : EditorWindow");
            sb.AppendLine("{");

            // Declare fields
            if (fieldsList != null)
            {
                foreach (var fieldObj in fieldsList)
                {
                    var field = fieldObj as Dictionary<string, object>;
                    if (field == null) continue;
                    string fieldName = field.ContainsKey("name") ? field["name"].ToString() : "";
                    string fieldType = field.ContainsKey("type") ? field["type"].ToString() : "text_field";
                    if (string.IsNullOrEmpty(fieldName) || fieldType == "button" || fieldType == "label") continue;

                    switch (fieldType)
                    {
                        case "text_field":
                        case "text_area":
                            sb.AppendLine($"    private string {fieldName} = \"\";");
                            break;
                        case "int_field":
                            sb.AppendLine($"    private int {fieldName};");
                            break;
                        case "float_field":
                            sb.AppendLine($"    private float {fieldName};");
                            break;
                        case "toggle":
                            sb.AppendLine($"    private bool {fieldName};");
                            break;
                        case "popup":
                            sb.AppendLine($"    private int {fieldName}Index;");
                            var options = field.ContainsKey("options") ? field["options"] as List<object> : null;
                            if (options != null)
                            {
                                var optStr = string.Join(", ", options.Select(o => TextCode(o?.ToString())));
                                sb.AppendLine($"    private string[] {fieldName}Options = new string[] {{ {optStr} }};");
                            }
                            break;
                        case "color_field":
                            sb.AppendLine($"    private Color {fieldName} = Color.white;");
                            break;
                        case "vector3_field":
                            sb.AppendLine($"    private Vector3 {fieldName};");
                            break;
                        case "object_field":
                            string objectType = field.ContainsKey("object_type") ? field["object_type"].ToString() : "Object";
                            sb.AppendLine($"    private {objectType} {fieldName};");
                            break;
                        case "enum_field":
                            var names = GetStringListParam(field, "options");
                            if (names != null && names.Length > 0)
                                sb.AppendLine($"    private enum {fieldName}Choice {{ {string.Join(", ", names.Select(NameFromTitle))} }}");
                            sb.AppendLine($"    private {EnumOf(field, fieldName)} {fieldName};");
                            break;
                    }
                }
            }

            sb.AppendLine($"    private Vector2 scrollPosition;");
            sb.AppendLine();
            sb.AppendLine($"    [MenuItem({TextCode(menuPath)})]");
            sb.AppendLine($"    public static void ShowWindow()");
            sb.AppendLine("    {");
            sb.AppendLine($"        var window = GetWindow<{windowClass}>({TextCode(title)});");
            sb.AppendLine($"        window.minSize = new Vector2({width}, {height});");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    private void OnGUI()");
            sb.AppendLine("    {");
            sb.AppendLine("        scrollPosition = EditorGUILayout.BeginScrollView(scrollPosition);");
            sb.AppendLine("        EditorGUILayout.Space(5);");

            if (fieldsList != null)
            {
                foreach (var fieldObj in fieldsList)
                {
                    var field = fieldObj as Dictionary<string, object>;
                    if (field == null) continue;
                    string fieldName = field.ContainsKey("name") ? field["name"].ToString() : "";
                    string fieldType = field.ContainsKey("type") ? field["type"].ToString() : "text_field";
                    string label = field.ContainsKey("label") ? field["label"].ToString() : fieldName;

                    switch (fieldType)
                    {
                        case "text_field":
                            sb.AppendLine($"        {fieldName} = EditorGUILayout.TextField({TextCode(label)}, {fieldName});");
                            break;
                        case "text_area":
                            sb.AppendLine($"        EditorGUILayout.LabelField({TextCode(label)});");
                            sb.AppendLine($"        {fieldName} = EditorGUILayout.TextArea({fieldName}, GUILayout.Height(60));");
                            break;
                        case "int_field":
                            sb.AppendLine($"        {fieldName} = EditorGUILayout.IntField({TextCode(label)}, {fieldName});");
                            break;
                        case "float_field":
                            sb.AppendLine($"        {fieldName} = EditorGUILayout.FloatField({TextCode(label)}, {fieldName});");
                            break;
                        case "toggle":
                            sb.AppendLine($"        {fieldName} = EditorGUILayout.Toggle({TextCode(label)}, {fieldName});");
                            break;
                        case "popup":
                            sb.AppendLine($"        {fieldName}Index = EditorGUILayout.Popup({TextCode(label)}, {fieldName}Index, {fieldName}Options);");
                            break;
                        case "button":
                            sb.AppendLine($"        if (GUILayout.Button({TextCode(label)}))");
                            sb.AppendLine("        {");
                            sb.AppendLine($"            // TODO: Implement {fieldName} action");
                            sb.AppendLine($"            Debug.Log({TextCode(label + " clicked")});");
                            sb.AppendLine("        }");
                            break;
                        case "label":
                            sb.AppendLine($"        EditorGUILayout.LabelField({TextCode(label)}, EditorStyles.boldLabel);");
                            break;
                        case "color_field":
                            sb.AppendLine($"        {fieldName} = EditorGUILayout.ColorField({TextCode(label)}, {fieldName});");
                            break;
                        case "vector3_field":
                            sb.AppendLine($"        {fieldName} = EditorGUILayout.Vector3Field({TextCode(label)}, {fieldName});");
                            break;
                        case "object_field":
                            string objectType = field.ContainsKey("object_type") ? field["object_type"].ToString() : "Object";
                            sb.AppendLine($"        {fieldName} = ({objectType})EditorGUILayout.ObjectField({TextCode(label)}, {fieldName}, typeof({objectType}), true);");
                            break;
                        case "enum_field":
                            sb.AppendLine($"        {fieldName} = ({EnumOf(field, fieldName)})EditorGUILayout.EnumPopup({TextCode(label)}, {fieldName});");
                            break;
                    }

                    sb.AppendLine("        EditorGUILayout.Space(2);");
                }
            }

            sb.AppendLine("        EditorGUILayout.EndScrollView();");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            RefuseOverwrite(p, scriptPath, sb.ToString());
            RefuseUncompilableAt(scriptPath, sb.ToString());
            string fullPath = Path.Combine(ProjectRoot, scriptPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, sb.ToString());
            AssetRefresh.Scripts(fullPath);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", scriptPath },
                { "class_name", windowClass },
                { "title", title },
                { "menu_path", menuPath },
                { "size", $"{width}x{height}" }
            };
            WarnOutsideEditorFolder(result, scriptPath);
            return result;
        }

        private static readonly string[] WindowFieldTypes =
        {
            "text_field", "int_field", "float_field", "toggle", "popup", "button", "label", "object_field", "color_field", "vector3_field", "text_area", "enum_field"
        };

        /// <summary>A field that would be missing in the window, or empty, is an error.</summary>
        private static void CheckWindowFields(List<object> fields)
        {
            foreach (var field in (fields ?? new List<object>()).OfType<Dictionary<string, object>>())
            {
                string name = GetStringParam(field, "name", "");
                string type = GetStringParam(field, "type", "text_field");
                if (!WindowFieldTypes.Contains(type))
                    throw new ArgumentException($"Unknown type '{type}' of field '{name}'. Use: {string.Join(", ", WindowFieldTypes)}. Nothing was written.");
                if (type == "button" || type == "label") continue;
                if (!IsIdentifier(name))
                    throw new ArgumentException($"The field name '{name}' can't be a variable name. Use letters, digits and _, and put the text to show in label. Nothing was written.");
                bool hasOptions = (GetStringListParam(field, "options")?.Length ?? 0) > 0;
                if (type == "popup" && !hasOptions)
                    throw new ArgumentException($"The popup '{name}' needs options; nothing was written");
                if (type == "enum_field" && !hasOptions && string.IsNullOrEmpty(GetStringParam(field, "object_type")))
                    throw new ArgumentException($"The enum_field '{name}' needs options (its values), or object_type with the name of an enum; nothing was written");
            }
        }

        private static string EnumOf(Dictionary<string, object> field, string fieldName)
            => (GetStringListParam(field, "options")?.Length ?? 0) > 0 ? fieldName + "Choice" : GetStringParam(field, "object_type");

        /// <summary>
        /// The fields Unity saves and shows, those of the base classes first. Private ones of a
        /// base class are not in GetFields of the class itself.
        /// </summary>
        public static List<FieldInfo> SerializedFields(Type type)
            => DataFields(type).Where(f => IsSaved(f.FieldType) || f.IsDefined(typeof(SerializeReference), true)).ToList();

        /// <summary>Those and the ones of a type that Unity does not save, such as a list of lists. They have a value while the game runs.</summary>
        public static List<FieldInfo> DataFields(Type type)
        {
            var found = new List<FieldInfo>();
            for (var t = type; t != null && t != typeof(MonoBehaviour) && t != typeof(ScriptableObject) && t != typeof(object); t = t.BaseType)
                found.InsertRange(0, t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(f => !f.IsInitOnly && !f.IsNotSerialized && (f.IsPublic || f.IsDefined(typeof(SerializeField), true) || f.IsDefined(typeof(SerializeReference), true))));
            return found.GroupBy(f => f.Name).Select(g => g.First()).ToList();
        }

        /// <summary>What an array or a list holds, null for other types. Unity does not save a list of lists.</summary>
        private static Type ItemOf(Type type)
            => type.IsArray ? type.GetElementType() : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

        private static bool IsSaved(Type type)
        {
            var item = ItemOf(type);
            if (item != null) return (!type.IsArray || type.GetArrayRank() == 1) && ItemOf(item) == null && IsSaved(item);
            if (typeof(Delegate).IsAssignableFrom(type) || type.IsInterface || type == typeof(decimal) || type == typeof(object)) return false;
            if (type.IsPrimitive || type.IsEnum || type == typeof(string) || typeof(UnityEngine.Object).IsAssignableFrom(type)) return true;
            // Dictionary, DateTime and the like are [Serializable] for .NET, but not for Unity.
            string space = type.Namespace ?? "";
            if (space == "System" || space.StartsWith("System.")) return false;
            return space.StartsWith("UnityEngine") || (type.IsSerializable && !type.IsAbstract);
        }

        /// <summary>
        /// Finds a compiled type by its full name, or by its short name when only one has it.
        /// typeof(X) on a type that doesn't exist breaks the whole project's compile.
        /// </summary>
        private static Type FindType(string name, Type baseType, string purpose)
        {
            string fullName = name.Replace("global::", "");
            var matches = new List<Type>();
            foreach (var assembly in AssemblyCompat.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(x => x != null).ToArray(); }
                matches.AddRange(types.Where(type => !type.IsGenericTypeDefinition && baseType.IsAssignableFrom(type) &&
                    (type.Name == fullName || type.FullName.Replace('+', '.') == fullName.Replace('+', '.'))));
            }

            var exact = matches.Where(type => type.FullName.Replace('+', '.') == fullName.Replace('+', '.')).ToList();
            if (exact.Count > 0) matches = exact;
            // An internal type of some library is no match for the user's own.
            if (matches.Count > 1 && matches.Any(type => type.IsVisible)) matches = matches.Where(type => type.IsVisible).ToList();
            if (matches.Count == 0)
                throw new ArgumentException(
                    $"{(baseType == typeof(object) ? "Type" : baseType.Name)} '{name}' not found in the compiled project. Create it (and wait for compilation) before {purpose}.");
            if (matches.Count > 1)
                throw new ArgumentException($"'{name}' is the name of {matches.Count} types. Give the full name: " +
                    string.Join(", ", matches.Take(5).Select(type => type.FullName.Replace('+', '.'))));
            return matches[0];
        }

        private static void RequireVisible(Type type)
        {
            if (!type.IsVisible)
                throw new ArgumentException($"'{type.FullName.Replace('+', '.')}' is not public, so an editor script can't use it. Make the type public first.");
        }

        private static string CodeName(Type type) => "global::" + type.FullName.Replace('+', '.');

        /// <summary>A button for a missing method would not compile, and a missing field fails each time the inspector draws.</summary>
        private static void CheckInspectorFields(Type targetType, List<object> fields)
        {
            var members = new HashSet<string>();
            foreach (var field in (fields ?? new List<object>()).OfType<Dictionary<string, object>>())
            {
                string name = GetStringParam(field, "name", "");
                string type = GetStringParam(field, "type", "default");
                if (type == "space" || type == "header") continue;
                if (type == "button")
                {
                    if (!targetType.GetMethods().Any(m => m.Name == name && !m.IsStatic && !m.IsGenericMethod &&
                            m.GetParameters().All(x => x.IsOptional)))
                        throw new ArgumentException($"{targetType.Name} has no public method '{name}' that a button can call without arguments; nothing was written");
                    continue;
                }
                FieldInfo found = null;
                for (var t = targetType; t != null && found == null; t = t.BaseType)
                    found = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (found == null)
                    throw new ArgumentException($"{targetType.Name} has no field '{name}'; nothing was written");
                if (found.DeclaringType.Assembly != typeof(MonoBehaviour).Assembly && !SerializedFields(targetType).Any(f => f.Name == name))
                    throw new ArgumentException($"Unity does not save the field '{name}' ({found.FieldType.Name}) of {targetType.Name}, so an inspector can't show it; nothing was written. " +
                        "Fields have to be public or have [SerializeField], and be of a type Unity can save.");
                if (type == "slider" && found.FieldType != typeof(float) && found.FieldType != typeof(int))
                    throw new ArgumentException($"A slider needs a float or int, and '{name}' is a {found.FieldType.Name}; nothing was written");
                if (!members.Add(VariableOf(name)) || (type == "foldout" && !members.Add("_show" + VariableOf(name))))
                    throw new ArgumentException($"The field '{name}' is listed twice; nothing was written");
            }
        }

        private static object CreatePropertyDrawer(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_property_drawer");

            string targetType = GetStringParam(p, "target_type");
            if (string.IsNullOrEmpty(targetType))
                throw new ArgumentException("target_type is required");

            Type type = FindType(targetType, typeof(object), "generating its property drawer");
            RequireVisible(type);

            string scriptPath = GetStringParam(p, "script_path", $"Assets/Editor/{type.Name}Drawer.cs");
            string layout = GetStringParam(p, "layout", "single_line");
            string[] fields = GetStringListParam(p, "fields");

            scriptPath = AssetPathOf(scriptPath, ".cs");

            var sb = new StringBuilder();
            sb.AppendLine("using UnityEditor;");
            sb.AppendLine("using UnityEngine;");
            sb.AppendLine();
            bool isAttribute = typeof(PropertyAttribute).IsAssignableFrom(type);
            string unknown = isAttribute ? null : fields?.FirstOrDefault(name => !SerializedFields(type).Any(f => f.Name == name));
            if (unknown != null)
                throw new ArgumentException($"{type.Name} has no field '{unknown}' that Unity saves; nothing was written. It has: {string.Join(", ", SerializedFields(type).Select(f => f.Name))}");
            string drawerClass = ClassNameOf(scriptPath);
            RefuseTakenTypeNames(new[] { drawerClass }, scriptPath);
            sb.AppendLine($"[CustomPropertyDrawer(typeof({CodeName(type)}))]");
            sb.AppendLine($"public class {drawerClass} : UnityEditor.PropertyDrawer");
            sb.AppendLine("{");

            bool chosen = fields != null && fields.Length > 0;
            if (layout == "custom" || (isAttribute && (fields == null || fields.Length == 0)))
            {
                // The value stays in the inspector until the drawing is written.
                sb.AppendLine("    public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)");
                sb.AppendLine("    {");
                if (isAttribute)
                    sb.AppendLine($"        // The values of the attribute: (({CodeName(type)})attribute)");
                sb.AppendLine("        // TODO: Implement custom drawing logic. This draws the value as Unity does.");
                sb.AppendLine("        EditorGUI.PropertyField(position, property, label, true);");
                sb.AppendLine("    }");
                sb.AppendLine();
                sb.AppendLine("    public override float GetPropertyHeight(SerializedProperty property, GUIContent label)");
                sb.AppendLine("    {");
                sb.AppendLine("        return EditorGUI.GetPropertyHeight(property, label, true);");
                sb.AppendLine("    }");
            }
            else if (layout == "single_line")
            {
                sb.AppendLine("    public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)");
                sb.AppendLine("    {");
                sb.AppendLine("        EditorGUI.BeginProperty(position, label, property);");
                sb.AppendLine("        position = EditorGUI.PrefixLabel(position, GUIUtility.GetControlID(FocusType.Passive), label);");
                sb.AppendLine();
                sb.AppendLine("        var indent = EditorGUI.indentLevel;");
                sb.AppendLine("        EditorGUI.indentLevel = 0;");
                sb.AppendLine();

                if (fields != null && fields.Length > 0)
                {
                    sb.AppendLine($"        float fieldWidth = (position.width - {(fields.Length - 1) * 5}f) / {fields.Length}f;");
                    sb.AppendLine($"        float x = position.x;");
                    sb.AppendLine();

                    foreach (var fieldName in fields)
                    {
                        sb.AppendLine($"        if (property.FindPropertyRelative(\"{fieldName}\") != null) EditorGUI.PropertyField(");
                        sb.AppendLine($"            new Rect(x, position.y, fieldWidth, position.height),");
                        sb.AppendLine($"            property.FindPropertyRelative(\"{fieldName}\"), GUIContent.none);");
                        sb.AppendLine($"        x += fieldWidth + 5f;");
                        sb.AppendLine();
                    }
                }
                else
                {
                    sb.AppendLine("        // Auto-draw all visible children in a single line");
                    sb.AppendLine("        var iter = property.Copy();");
                    sb.AppendLine("        var end = property.GetEndProperty();");
                    sb.AppendLine("        iter.NextVisible(true);");
                    sb.AppendLine("        int count = 0;");
                    sb.AppendLine("        var tempIter = property.Copy();");
                    sb.AppendLine("        tempIter.NextVisible(true);");
                    sb.AppendLine("        while (!SerializedProperty.EqualContents(tempIter, end)) { count++; if (!tempIter.NextVisible(false)) break; }");
                    sb.AppendLine("        if (count == 0) count = 1;");
                    sb.AppendLine("        float fieldWidth = (position.width - (count - 1) * 5f) / count;");
                    sb.AppendLine("        float x = position.x;");
                    sb.AppendLine("        do");
                    sb.AppendLine("        {");
                    sb.AppendLine("            if (SerializedProperty.EqualContents(iter, end)) break;");
                    sb.AppendLine("            EditorGUI.PropertyField(");
                    sb.AppendLine("                new Rect(x, position.y, fieldWidth, position.height),");
                    sb.AppendLine("                iter, GUIContent.none);");
                    sb.AppendLine("            x += fieldWidth + 5f;");
                    sb.AppendLine("        } while (iter.NextVisible(false));");
                }

                sb.AppendLine();
                sb.AppendLine("        EditorGUI.indentLevel = indent;");
                sb.AppendLine("        EditorGUI.EndProperty();");
                sb.AppendLine("    }");
                sb.AppendLine();
                sb.AppendLine("    public override float GetPropertyHeight(SerializedProperty property, GUIContent label)");
                sb.AppendLine("    {");
                sb.AppendLine("        return EditorGUIUtility.singleLineHeight;");
                sb.AppendLine("    }");
            }
            else
            {
                sb.AppendLine("    public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)");
                sb.AppendLine("    {");
                sb.AppendLine("        EditorGUI.BeginProperty(position, label, property);");
                sb.AppendLine("        property.isExpanded = EditorGUI.Foldout(");
                sb.AppendLine("            new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight),");
                sb.AppendLine("            property.isExpanded, label, true);");
                sb.AppendLine();
                sb.AppendLine("        if (property.isExpanded)");
                sb.AppendLine("        {");
                sb.AppendLine("            EditorGUI.indentLevel++;");
                sb.AppendLine("            float y = position.y + EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;");
                sb.Append(EachField("            ", fields));
                sb.AppendLine("                float h = EditorGUI.GetPropertyHeight(iter, true);");
                sb.AppendLine("                EditorGUI.PropertyField(");
                sb.AppendLine("                    new Rect(position.x, y, position.width, h), iter, true);");
                sb.AppendLine("                y += h + EditorGUIUtility.standardVerticalSpacing;");
                sb.AppendLine(chosen ? "            }" : "            } while (iter.NextVisible(false));");
                sb.AppendLine("            EditorGUI.indentLevel--;");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        EditorGUI.EndProperty();");
                sb.AppendLine("    }");
                sb.AppendLine();
                sb.AppendLine("    public override float GetPropertyHeight(SerializedProperty property, GUIContent label)");
                sb.AppendLine("    {");
                sb.AppendLine("        if (!property.isExpanded)");
                sb.AppendLine("            return EditorGUIUtility.singleLineHeight;");
                sb.AppendLine();
                sb.AppendLine("        float height = EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;");
                sb.Append(EachField("        ", fields));
                sb.AppendLine("            height += EditorGUI.GetPropertyHeight(iter, true) + EditorGUIUtility.standardVerticalSpacing;");
                sb.AppendLine(chosen ? "        }" : "        } while (iter.NextVisible(false));");
                sb.AppendLine("        return height;");
                sb.AppendLine("    }");
            }


            sb.AppendLine("}");

            RefuseOverwrite(p, scriptPath, sb.ToString());
            RefuseUncompilableAt(scriptPath, sb.ToString());
            string fullPath = Path.Combine(ProjectRoot, scriptPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, sb.ToString());
            AssetRefresh.Scripts(fullPath);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", scriptPath },
                { "target_type", targetType },
                { "layout", layout }
            };
            if (layout == "custom" && chosen)
                result["note"] = "The custom layout is a start for your own drawing code and does not use fields. For these fields use single_line or multi_line.";
            WarnOutsideEditorFolder(result, scriptPath);
            return result;
        }

        /// <summary>The start of a loop in which `iter` is each of the given fields, or else each visible one.</summary>
        private static string EachField(string indent, string[] fields)
        {
            var lines = fields != null && fields.Length > 0
                ? new[]
                {
                    $"foreach (string name in new[] {{ {string.Join(", ", fields.Select(TextCode))} }})", "{",
                    // An attribute can be on a field of any type, also on one without this child.
                    "    var iter = property.FindPropertyRelative(name);", "    if (iter == null) continue;"
                }
                : new[]
                {
                    "var iter = property.Copy();", "var end = property.GetEndProperty();", "iter.NextVisible(true);", "do", "{",
                    "    if (SerializedProperty.EqualContents(iter, end)) break;"
                };
            return string.Concat(lines.Select(line => indent + line + Environment.NewLine));
        }

        private static object CreateScriptableWizard(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_scriptable_wizard");

            string title = GetStringParam(p, "title");
            if (string.IsNullOrEmpty(title))
                throw new ArgumentException("title is required");

            string scriptPath = GetStringParam(p, "script_path", $"Assets/Editor/{NameFromTitle(title)}Wizard.cs");
            string menuPath = GetStringParam(p, "menu_path", $"Tools/{title}");
            string createButtonText = GetStringParam(p, "create_button_text", "Create");
            string otherButtonText = GetStringParam(p, "other_button_text");

            scriptPath = AssetPathOf(scriptPath, ".cs");

            string wizardClass = ClassNameOf(scriptPath);
            RefuseTakenTypeNames(new[] { wizardClass }, scriptPath);
            var fieldsList = p.ContainsKey("fields") ? p["fields"] as List<object> : null;

            var sb = new StringBuilder();
            sb.AppendLine("using UnityEditor;");
            sb.AppendLine("using UnityEngine;");
            sb.AppendLine();
            sb.AppendLine($"public class {wizardClass} : ScriptableWizard");
            sb.AppendLine("{");

            // Declare fields
            if (fieldsList != null)
            {
                foreach (var fieldObj in fieldsList)
                {
                    var field = fieldObj as Dictionary<string, object>;
                    if (field == null) continue;
                    string fieldName = field.ContainsKey("name") ? field["name"].ToString() : "";
                    string fieldType = field.ContainsKey("type") ? field["type"].ToString() : "string";
                    string tooltip = field.ContainsKey("tooltip") ? field["tooltip"].ToString() : null;
                    string defaultValue = field.ContainsKey("default_value") ? field["default_value"].ToString() : null;

                    if (string.IsNullOrEmpty(fieldName)) continue;

                    if (!string.IsNullOrEmpty(tooltip))
                        sb.AppendLine($"    [Tooltip({TextCode(tooltip)})]");

                    string csType = MapFieldType(fieldType);
                    string defaultStr = GetDefaultValueString(fieldName, csType, defaultValue);
                    sb.AppendLine($"    public {csType} {fieldName}{defaultStr};");
                }
            }

            sb.AppendLine();
            sb.AppendLine($"    [MenuItem({TextCode(menuPath)})]");
            sb.AppendLine($"    static void Open()");
            sb.AppendLine("    {");

            if (!string.IsNullOrEmpty(otherButtonText))
                sb.AppendLine($"        DisplayWizard<{wizardClass}>({TextCode(title)}, {TextCode(createButtonText)}, {TextCode(otherButtonText)});");
            else
                sb.AppendLine($"        DisplayWizard<{wizardClass}>({TextCode(title)}, {TextCode(createButtonText)});");

            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    private void OnWizardCreate()");
            sb.AppendLine("    {");
            sb.AppendLine($"        // TODO: Implement create action");
            sb.AppendLine($"        Debug.Log({TextCode(title + ": Create action executed")});");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    private void OnWizardUpdate()");
            sb.AppendLine("    {");
            sb.AppendLine("        helpString = \"Configure the settings and click the button to execute.\";");
            sb.AppendLine("    }");

            if (!string.IsNullOrEmpty(otherButtonText))
            {
                sb.AppendLine();
                sb.AppendLine("    private void OnWizardOtherButton()");
                sb.AppendLine("    {");
                sb.AppendLine($"        // TODO: Implement the action of the second button");
                sb.AppendLine($"        Debug.Log({TextCode(title + ": Other button action executed")});");
                sb.AppendLine("    }");
            }

            sb.AppendLine("}");

            RefuseOverwrite(p, scriptPath, sb.ToString());
            RefuseUncompilableAt(scriptPath, sb.ToString());
            string fullPath = Path.Combine(ProjectRoot, scriptPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, sb.ToString());
            AssetRefresh.Scripts(fullPath);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", scriptPath },
                { "class_name", wizardClass },
                { "title", title },
                { "menu_path", menuPath }
            };
            WarnOutsideEditorFolder(result, scriptPath);
            return result;
        }

        private static string MapFieldType(string type)
        {
            switch (type.ToLower())
            {
                case "string": return "string";
                case "int": return "int";
                case "float": return "float";
                case "bool": return "bool";
                case "color": return "Color";
                case "vector3": return "Vector3";
                case "gameobject": return "GameObject";
                case "material": return "Material";
                case "object": return "UnityEngine.Object";
                default: return type;
            }
        }

        /// <summary>" = 0.5f" for "0.5" and "0.5f". A default that can't be written in code is an error, not left out.</summary>
        public static string GetDefaultValueString(string fieldName, string csType, string defaultValue)
        {
            if (string.IsNullOrEmpty(defaultValue)) return "";
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            string text = defaultValue.Trim();

            switch (csType)
            {
                case "string": return " = " + TextCode(defaultValue);
                case "int": if (int.TryParse(text, System.Globalization.NumberStyles.Integer, invariant, out int whole)) return $" = {whole}"; break;
                case "float": if (float.TryParse(text.TrimEnd('f', 'F'), System.Globalization.NumberStyles.Float, invariant, out float number)) return " = " + FloatCode(number); break;
                case "bool": if (bool.TryParse(text, out bool flag)) return flag ? " = true" : " = false"; break;
                case "Color": return " = " + ColorCode(ParseNamedColor(text));
                case "Vector3": var v = TypeParser.ParseVector3(text); return $" = new Vector3({FloatCode(v.x)}, {FloatCode(v.y)}, {FloatCode(v.z)})";
                case "Vector2": var v2 = TypeParser.ParseVector2(text); return $" = new Vector2({FloatCode(v2.x)}, {FloatCode(v2.y)})";
            }
            if (text == "null" || text.Equals("none", StringComparison.OrdinalIgnoreCase)) return "";
            throw new ArgumentException($"'{defaultValue}' can't be the default_value of '{fieldName}' ({csType}); nothing was written. Leave it out, or use a type from the list with a value that fits.");
        }
    }
}
