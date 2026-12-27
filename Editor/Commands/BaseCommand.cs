using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public abstract class BaseCommand
    {
        /// <summary>Throws when a script at this path could not use the Input System package.</summary>
        protected static void RequireInputReference(string scriptPath)
        {
            string definition = UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromScriptPath(scriptPath);
            if (string.IsNullOrEmpty(definition)) return;
            string text = System.IO.File.ReadAllText(definition);
            string input = UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName("Unity.InputSystem");
            if (text.Contains("\"Unity.InputSystem\"") || (!string.IsNullOrEmpty(input) && text.Contains(UnityEditor.AssetDatabase.AssetPathToGUID(input)))) return;
            throw new System.InvalidOperationException($"The script would belong to {definition}, which does not reference Unity.InputSystem, so it would not compile; nothing was written. " +
                "Add that reference, or give a script_path outside its folder.");
        }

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

        /// <summary>False when the key is not there or null. A value that is not a number is an error, not the default.</summary>
        private static bool TryGetNumber(Dictionary<string, object> p, string key, out double number)
        {
            number = 0;
            if (!p.TryGetValue(key, out var val) || val == null) return false;
            string text = System.Convert.ToString(val, System.Globalization.CultureInfo.InvariantCulture);
            if (val is bool || !double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number))
                throw new System.ArgumentException($"{key} must be a number, not '{text}'");
            return true;
        }

        protected static int GetIntParam(Dictionary<string, object> p, string key, int defaultValue = 0)
        {
            if (!TryGetNumber(p, key, out double number)) return defaultValue;
            if (!(number >= int.MinValue && number <= int.MaxValue))
                throw new System.ArgumentException($"{key} is too large for a whole number: {p[key]}");
            if (number != System.Math.Floor(number))
                throw new System.ArgumentException($"{key} must be a whole number, not {p[key]}");
            return (int)number;
        }

        protected static bool GetBoolParam(Dictionary<string, object> p, string key, bool defaultValue = false)
        {
            if (!p.TryGetValue(key, out var val) || val == null) return defaultValue;
            if (val is bool b) return b;
            return bool.TryParse(val.ToString(), out bool parsed) ? parsed
                : throw new System.ArgumentException($"{key} must be true or false, not '{val}'");
        }

        protected static float GetFloatParam(Dictionary<string, object> p, string key, float defaultValue = 0f)
        {
            if (!TryGetNumber(p, key, out double number)) return defaultValue;
            float value = (float)number;
            if (float.IsInfinity(value) || float.IsNaN(value))
                throw new System.ArgumentException($"{key} is too large or not a number: {p[key]}");
            return value;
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

        /// <summary>The folder that holds Assets. Not a Replace: the project can be inside another folder named Assets.</summary>
        protected static string ProjectRoot => Application.dataPath.Substring(0, Application.dataPath.Length - "/Assets".Length);

        /// <summary>
        /// The path of a file to write as Unity names it: "Editor/Tool" is Assets/Editor/Tool.cs. Unity loads
        /// nothing from outside Assets and Packages.
        /// </summary>
        public static string AssetPathOf(string path, string extension)
        {
            string given = path;
            ArgumentException Refuse(string why) => new ArgumentException($"{given} is {why}. Use a path such as Assets/Folder/Name{extension}. Nothing was created.");

            path = path.Replace('\\', '/');
            if (path.StartsWith(ProjectRoot + "/", StringComparison.OrdinalIgnoreCase)) path = path.Substring(ProjectRoot.Length + 1);
            // "/Editor/Tool" is taken as Assets/Editor/Tool, but /Users/me/Other/Tool.cs is a place on this computer.
            else if (path.Contains(":") || (path.StartsWith("/") && path.Trim('/').Contains("/") && System.IO.Directory.Exists("/" + path.TrimStart('/').Split('/')[0])))
                throw Refuse("outside the project");
            path = path.TrimStart('/');
            while (path.StartsWith("./")) path = path.Substring(2).TrimStart('/');
            if (!path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) path = "Assets/" + path;

            // Where it really is, without any "..".
            path = System.IO.Path.GetFullPath(System.IO.Path.Combine(ProjectRoot, path)).Replace('\\', '/');
            path = path.StartsWith(ProjectRoot + "/", StringComparison.OrdinalIgnoreCase) ? path.Substring(ProjectRoot.Length + 1) : "";
            var parts = path.Split('/');
            if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) path = "Assets/" + path.Substring("Assets/".Length);
            else if (!path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) throw Refuse("outside the Assets folder");
            else if (!System.IO.File.Exists(System.IO.Path.Combine(ProjectRoot, string.Join("/", parts.Take(2)), "package.json")))
                throw Refuse("not in a package whose files are in the Packages folder of this project");
            if (parts.Any(part => part.StartsWith(".") || part.EndsWith("~")))
                throw Refuse("in a place that Unity ignores, because a name in it starts with a dot or ends with ~");
            if (extension == ".cs" && path.StartsWith("Assets/StreamingAssets/", StringComparison.OrdinalIgnoreCase))
                throw Refuse("in StreamingAssets, where Unity does not compile scripts");
            return path.EndsWith(extension) ? path : path + extension;
        }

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

        private static readonly HashSet<string> Keywords = new HashSet<string>((
            "abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else " +
            "enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock " +
            "long namespace new null object operator out override params private protected public readonly ref return sbyte sealed " +
            "short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort " +
            "using virtual void volatile while").Split(' '));

        protected static bool IsIdentifier(string name)
            => name != null && System.Text.RegularExpressions.Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{Nd}_]*$") && !Keywords.Contains(name);

        /// <summary>
        /// The class a generated script declares. Unity finds a component's script by its file
        /// name, so the class has to have the same one.
        /// </summary>
        protected static string ClassNameOf(string scriptPath)
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(scriptPath);
            if (!IsIdentifier(name))
                throw new ArgumentException($"The script's file name becomes its class name, and '{name}' can't be one. Use letters, digits and _ only.");
            return name;
        }

        /// <summary>Namespaces that scripts, the generated ones too, have a using for. A type outside any namespace hides theirs.</summary>
        private static readonly string[] ImportedNamespaces =
        {
            "UnityEngine", "UnityEngine.AI", "UnityEngine.Events", "UnityEngine.UI", "UnityEngine.SceneManagement",
            "UnityEngine.InputSystem", "UnityEngine.InputSystem.LowLevel",
            "UnityEditor", "TMPro",
            "System", "System.Collections", "System.Collections.Generic", "System.Linq", "Unity.Burst", "Unity.Collections",
            "Unity.Entities", "Unity.Mathematics", "Unity.Transforms", "Unity.Netcode"
        };

        protected static bool Declares(string code, string typeName)
            => System.Text.RegularExpressions.Regex.IsMatch(code, $@"\b(class|struct|interface|enum)\s+{typeName}\b");

        /// <summary>
        /// Whether this script file declares the name in no namespace. In one of `assemblies`, those that the new type
        /// will be in, the compiler decides: text with braces, namespaces and delegates are easy to get wrong without it.
        /// </summary>
        private static bool DeclaresOutsideNamespaces(string file, string typeName, ICollection<string> assemblies)
        {
            string code = System.IO.File.ReadAllText(file);
            if (!System.Text.RegularExpressions.Regex.IsMatch(code, $@"\b{typeName}\b")) return false;
            // Not every symbol that #if can ask for is known here (csc.rsp), so what it leaves out counts too.
            if (LooksDeclaredOutsideNamespaces(code, typeName)) return true;
            file = file.Replace('\\', '/');
            if (!file.StartsWith(ProjectRoot + "/", StringComparison.OrdinalIgnoreCase)) return false;
            string scriptPath = file.Substring(ProjectRoot.Length + 1);
            if (!assemblies.Contains(AssemblyNameOf(scriptPath))) return false;
            const string Twice = "CS0101: The namespace '<global namespace>' already contains a definition for ";
            // The second McpTwice shows that the compiler got as far as the names. It does not when the script has a syntax error.
            var errors = RuntimeCommands.FindCompileErrors(new[] { code, $"class {typeName} {{ }} class McpTwice {{ }} class McpTwice {{ }}" },
                CustomAssemblyOf(scriptPath, out _));
            return errors != null && errors.Contains(Twice + "'McpTwice'") && (errors.Contains(Twice + $"'{typeName}'") ||
                errors.Any(e => e.StartsWith("CS0260") && e.Contains($"'{typeName}'")));    // it is partial there
        }

        /// <summary>In no namespace and in no other type: every brace before it is closed again.</summary>
        private static bool LooksDeclaredOutsideNamespaces(string code, string typeName)
        {
            // Braces in comments, in text and in characters are none.
            code = System.Text.RegularExpressions.Regex.Replace(code,
                @"//[^\n]*|/\*[\s\S]*?\*/|@\$?""(?:""""|[^""])*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'", " ");
            return System.Text.RegularExpressions.Regex.Matches(code, $@"\b(class|struct|interface|enum)\s+{typeName}\b").Cast<System.Text.RegularExpressions.Match>()
                .Any(found => code.Take(found.Index).Count(c => c == '{') == code.Take(found.Index).Count(c => c == '}'));
        }

        /// <summary>
        /// Call before writing a script. A second type with the same name in the project stops
        /// all of its scripts from compiling. Types that the files being replaced declare are fine.
        /// </summary>
        protected static void RefuseTakenTypeNames(IEnumerable<string> typeNames, params string[] scriptPaths)
        {
            // The commands put Assets/ in front of a path that lacks it, so compare them that way.
            scriptPaths = scriptPaths.Select(path => System.IO.Path.GetFullPath(System.IO.Path.Combine(ProjectRoot,
                AssetPathOf(path, ".cs")))).ToArray();
            string replaced = string.Join("\n", scriptPaths
                .Where(System.IO.File.Exists).Select(System.IO.File.ReadAllText));
            var names = typeNames.ToList();
            var own = scriptPaths.Select(path => AssemblyNameOf(path.Substring(ProjectRoot.Length + 1).Replace('\\', '/'))).ToList();
            string twice = names.GroupBy(n => n).FirstOrDefault(g => g.Count() > 1)?.Key;
            if (twice != null)
                throw new ArgumentException($"The script would declare '{twice}' twice; nothing was written. Use another file name or state name.");

            foreach (string name in names)
            {
                var builtIn = AssemblyCompat.GetAssemblies()
                    .SelectMany(a => ImportedNamespaces.Select(space => a.GetType(space + "." + name))).FirstOrDefault(type => type != null && type.IsPublic);
                if (builtIn != null)
                    throw new ArgumentException($"The script would declare '{name}', and scripts that use {builtIn.FullName} would " +
                        "get this one instead; nothing was written. Use another file name.");

                // Written by an earlier command and not compiled yet, so no assembly has it.
                string other = AssetRefresh.NotCompiled.Except(scriptPaths, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(file => System.IO.File.Exists(file) && DeclaresOutsideNamespaces(file, name, own));
                if (other != null)
                    throw new InvalidOperationException($"{other.Substring(ProjectRoot.Length + 1).Replace('\\', '/')} already declares '{name}'; nothing was written, because a second one " +
                        "would stop every script from compiling. Use another file name in script_path.");

                var taken = AssemblyCompat.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(type => type != null &&
                    (type.IsPublic || type.Assembly.GetName().Name.StartsWith("Assembly-CSharp") || own.Contains(type.Assembly.GetName().Name)));
                if (taken == null || Declares(replaced, name)) continue;
                throw new InvalidOperationException(
                    $"The project already has a type named '{name}' (in {taken.Assembly.GetName().Name}); nothing was written, " +
                    "because a second one would stop every script from compiling. Use another file name in script_path, or edit the script that is there.");
            }
        }

        /// <summary>
        /// Call before writing generated scripts, and before changing the scene for them. One
        /// script that does not compile stops every script of the project, so it is tried first.
        /// `codes` are the scripts that one command writes together, the first one to `scriptPath`.
        /// </summary>
        protected static void RefuseUncompilableAt(string scriptPath, params string[] codes) => RefuseUncompilableAt(scriptPath, true, codes);

        /// <summary>With `isComplete` false, a code generator of a package adds to the script later, so only types it can't use are errors.</summary>
        protected static void RefuseUncompilableAt(string scriptPath, bool isComplete, params string[] codes)
        {
            scriptPath = AssetPathOf(scriptPath, ".cs");
            var assembly = CustomAssemblyOf(scriptPath, out string definition);
            var notPassed = string.IsNullOrEmpty(definition) ? NotAutoReferenced() : new HashSet<string>();
            var errors = RuntimeCommands.FindCompileErrors(codes, assembly, notPassed);
            if (errors == null || errors.Count == 0) return;

            var waiting = WaitingTypes(scriptPath, codes);
            errors = errors.Where(e => !IsInternalOf(scriptPath, e)).ToList();
            // A type that the script gets from another one, in an assembly that Unity does not pass to it.
            var indirect = errors.Where(e => e.StartsWith("CS0012") && notPassed.Any(name => e.Contains($"'{name}, "))).ToList();
            errors = errors.Except(indirect).ToList();
            // Let through only because Unity still has scripts to compile, or because a type is in an assembly that is not loaded.
            _unchecked.AddRange(errors.Where(e => !IsOwnError(e, codes, waiting, assembly != null, isComplete) &&
                (IsOwnError(e, codes, new string[0], assembly != null, isComplete) || e.StartsWith("CS0012"))));
            errors = indirect.Concat(errors.Where(e => IsOwnError(e, codes, waiting, assembly != null, isComplete))).ToList();
            if (errors.Count > 0)
                throw new ArgumentException("The script made from these arguments would not compile, and that would stop every script in the project; nothing was written. " +
                    string.Join(" | ", errors.Take(5)) + (errors.Any(e => e.StartsWith("CS0542")) ? " | Use another file name in script_path." : "") +
                    (assembly != null && errors.Any(e => e.StartsWith("CS0246") || e.StartsWith("CS0234") || e.StartsWith("CS0012"))
                        ? $" | The script would belong to {definition}. If a type is missing that the project has, add the reference there, or give a script_path outside its folder." : ""));
        }

        private static readonly List<string> _unchecked = new List<string>();

        /// <summary>Says in the answer of a command what the check of its script could not decide.</summary>
        internal static void AddUnchecked(object result)
        {
            if (_unchecked.Count == 0 || !(result is Dictionary<string, object> answer)) return;
            string text = "Part of the script could not be checked, because it uses types that Unity has not compiled or loaded yet. " +
                "Wait until Unity has compiled, then look for errors with get_compilation_errors. Not checked: " + string.Join(" | ", _unchecked.Distinct().Take(5));
            answer["warning"] = answer.TryGetValue("warning", out var other) && other != null ? $"{other} {text}" : text;
        }

        internal static void ForgetUnchecked() => _unchecked.Clear();

        /// <summary>The check compiles the script as an assembly of its own, which can't see the internal types of the one it will be in.</summary>
        private static bool IsInternalOf(string scriptPath, string error)
        {
            if (!error.StartsWith("CS0122")) return false;
            string type = FirstName(error);
            return AssemblyCompat.GetAssemblies().Where(a => a.GetName().Name == AssemblyNameOf(scriptPath)).SelectMany(a => a.GetTypes())
                .Any(t => t.FullName.Replace('+', '.') == type && (t.IsNotPublic || t.IsNestedAssembly || t.IsNestedFamORAssem));
        }

        private static string FirstName(string error) => System.Text.RegularExpressions.Regex.Match(error, @"'(?:global::)?([\w.]+)").Groups[1].Value;

        /// <summary>The name of the assembly a script at this path belongs to, null outside Assets and Packages.</summary>
        private static string AssemblyNameOf(string scriptPath)
            => System.IO.Path.GetFileNameWithoutExtension(UnityEditor.Compilation.CompilationPipeline.GetAssemblyNameFromScriptPath(scriptPath));

        /// <summary>
        /// The names that scripts declare which are not compiled yet, and which a script at this path will be able to use.
        /// </summary>
        private static HashSet<string> WaitingTypes(string scriptPath, string[] codes)
        {
            var files = AssetRefresh.NotCompiled.AsEnumerable();
            // Then any script of the project can be newer than the types that are loaded.
            if (EditorApplication.isCompiling || EditorUtility.scriptCompilationFailed)
                files = files.Concat(AssetDatabase.FindAssets("t:MonoScript").Select(AssetDatabase.GUIDToAssetPath).Where(path => path.EndsWith(".cs")).Select(path => System.IO.Path.Combine(ProjectRoot, path)));
            var usable = UsableFrom(scriptPath);
            var paths = files.Select(file => file.Replace('\\', '/')).Where(file => file.StartsWith(ProjectRoot + "/", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(file))
                .Select(file => file.Substring(ProjectRoot.Length + 1)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(path => !path.Equals(scriptPath, StringComparison.OrdinalIgnoreCase) && usable(path));
            var names = new HashSet<string>(paths.SelectMany(path => DeclaredNames(System.IO.File.ReadAllText(System.IO.Path.Combine(ProjectRoot, path)))));
            names.ExceptWith(codes.SelectMany(DeclaredNames));
            return names;
        }

        /// <summary>The names of the types and namespaces in this code.</summary>
        private static IEnumerable<string> DeclaredNames(string code)
            => System.Text.RegularExpressions.Regex.Matches(code, @"\b(?:class|struct|interface|enum|namespace)\s+([\w.]+)").Cast<System.Text.RegularExpressions.Match>()
                .SelectMany(m => m.Groups[1].Value.Split('.'));

        /// <summary>Tells whether a script at `scriptPath` can use the types of a script at another path.</summary>
        protected static Func<string, bool> UsableFrom(string scriptPath)
        {
            string own = AssemblyNameOf(scriptPath);
            var assembly = CustomAssemblyOf(scriptPath, out string definition);
            var references = new HashSet<string>(assembly == null ? new string[0] : assembly.assemblyReferences.Select(a => a.name));
            bool IsEditor(string name) => name.Contains("-Editor");
            bool IsFirst(string name) => name.EndsWith("-firstpass");
            return path =>
            {
                string other = AssemblyNameOf(path);
                if (other == null || own == null) return false;
                if (other == own) return true;
                if (!string.IsNullOrEmpty(definition)) return assembly == null || references.Contains(other);
                return !other.StartsWith("Assembly-CSharp") ? IsAutoReferenced(path) : ((IsEditor(own) || !IsEditor(other)) && (!IsFirst(own) || IsFirst(other)));
            };
        }

        /// <summary>Scripts without an assembly definition can't use one that has Auto Referenced switched off.</summary>
        private static bool IsAutoReferenced(string scriptPath)
            => HasAutoReferenced(UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromScriptPath(scriptPath));

        /// <summary>Auto Referenced is off for these too, but Unity passes them to editor scripts all the same.</summary>
        private static readonly string[] TestRunner = { "UnityEngine.TestRunner", "UnityEditor.TestRunner", "nunit.framework" };

        /// <summary>The assemblies and DLLs of the project and its packages with Auto Referenced switched off, which scripts without a definition can't use.</summary>
        private static HashSet<string> NotAutoReferenced()
            => new HashSet<string>(UnityEditor.Compilation.CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.Editor).Select(a => a.name).Where(name =>
            {
                string path = UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(name);
                return path != null && !TestRunner.Contains(name) && !HasAutoReferenced(path);
            }).Concat(PluginsNotAutoReferenced()));

        /// <summary>The same switch in the import settings of a DLL. Unity has no public property for it. Assets/csc.rsp can pass a DLL all the same.</summary>
        private static IEnumerable<string> PluginsNotAutoReferenced()
        {
            string options = System.IO.File.Exists("Assets/csc.rsp") ? System.IO.File.ReadAllText("Assets/csc.rsp") : "";
            return PluginImporter.GetAllImporters().Where(p => !p.isNativePlugin && IsForEditor(p))
                .GroupBy(p => System.IO.Path.GetFileNameWithoutExtension(p.assetPath), StringComparer.OrdinalIgnoreCase)
                .Where(same => !TestRunner.Contains(same.Key) && options.IndexOf(same.Key + ".dll", StringComparison.OrdinalIgnoreCase) < 0 && same.All(p =>
                {
                    using (var settings = new SerializedObject(p)) return settings.FindProperty("m_IsExplicitlyReferenced")?.boolValue ?? false;
                })).Select(same => same.Key);
        }

        private static bool IsForEditor(PluginImporter plugin)
            => plugin.GetCompatibleWithAnyPlatform() ? !plugin.GetExcludeEditorFromAnyPlatform() : plugin.GetCompatibleWithEditor();

        private static bool HasAutoReferenced(string definitionPath)
        {
            var definition = AssetDatabase.LoadAssetAtPath<TextAsset>(definitionPath ?? "");
            return definition == null || !System.Text.RegularExpressions.Regex.IsMatch(definition.text, @"""autoReferenced""\s*:\s*false");
        }

        /// <summary>
        /// The assembly of the assembly definition that a script at this path belongs to. It can
        /// use only what is referenced there. Null when there is no definition, or nothing compiled for it yet.
        /// </summary>
        private static UnityEditor.Compilation.Assembly CustomAssemblyOf(string scriptPath, out string definition)
        {
            definition = UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromScriptPath(scriptPath);
            if (string.IsNullOrEmpty(definition)) return null;
            string name = System.IO.Path.GetFileNameWithoutExtension(UnityEditor.Compilation.CompilationPipeline.GetAssemblyNameFromScriptPath(scriptPath));
            return UnityEditor.Compilation.CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.Editor).FirstOrDefault(a => a.name == name);
        }

        private static readonly Dictionary<string, Color> UnityColors = typeof(Color)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(c => c.PropertyType == typeof(Color))
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(c => c.Key, c => (Color)c.First().GetValue(null), StringComparer.OrdinalIgnoreCase);

        /// <summary>The names every Unity version has, so that generated code works in all of them. Unity 6 has many more.</summary>
        private static readonly string[] PlainColors = { "red", "green", "blue", "white", "black", "yellow", "cyan", "magenta", "gray", "clear" };

        /// <summary>A color of UnityEngine.Color ("green"), an HTML one ("orange", "#FF8000"), or "r,g,b".</summary>
        public static Color ParseNamedColor(string text)
        {
            text = text.Trim();
            if (UnityColors.TryGetValue(text, out var named)) return named;
            if (ColorUtility.TryParseHtmlString(text.ToLowerInvariant(), out var html)) return html;
            if (text.Any(char.IsDigit)) return TypeParser.ParseColor(text);
            throw new ArgumentException($"Unknown color: {text}. Use a name such as green or orange, #RRGGBB, or r,g,b with numbers from 0 to 1");
        }

        /// <summary>The color as C#: Color.green, or new Color(1f, 0.5f, 0f, 1f).</summary>
        public static string ColorCode(Color color)
            => PlainColors.Where(name => UnityColors[name].Equals(color)).Select(name => "Color." + name).FirstOrDefault()
                ?? $"new Color({FloatCode(color.r)}, {FloatCode(color.g)}, {FloatCode(color.b)}, {FloatCode(color.a)})";

        public static string FloatCode(float value) => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f";

        /// <summary>The text as a C# string, with its quotes.</summary>
        public static string TextCode(string text)
        {
            var code = new System.Text.StringBuilder("\"");
            foreach (char c in text ?? "")
                code.Append(c == '"' || c == '\\' ? "\\" + c : c == '\n' ? "\\n" : c == '\r' ? "\\r" : c == '\t' ? "\\t"
                    : char.IsControl(c) || c == '\u2028' || c == '\u2029' ? "\\u" + ((int)c).ToString("x4") : c.ToString());
            return code.Append('"').ToString();
        }

        /// <summary>Letters, digits and _ of a title, to make a class name from: "2D Tool" gives _2DTool.</summary>
        public static string NameFromTitle(string title)
        {
            string name = System.Text.RegularExpressions.Regex.Replace(title, @"[^\p{L}\p{Nd}_]", "");
            return name.Length == 0 ? "Tool" : char.IsDigit(name[0]) ? "_" + name : name;
        }

        /// <summary>An editor script in a folder for the game works in the editor and then stops the build.</summary>
        protected static void WarnOutsideEditorFolder(Dictionary<string, object> result, string scriptPath)
        {
            string definition = UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromScriptPath(scriptPath);
            if (!string.IsNullOrEmpty(definition))
            {
                // Below an assembly definition the folder's name means nothing.
                if (!IsEditorOnly(System.IO.File.ReadAllText(definition)))
                    result["warning"] = $"{scriptPath} belongs to {definition}, which is part of the game, also in a folder named Editor. It works in the editor, but building the game will fail. " +
                        "Put it in a folder with an assembly definition of its own that has only the Editor platform.";
                return;
            }
            if (("/" + System.IO.Path.GetDirectoryName(scriptPath).Replace('\\', '/') + "/").Contains("/Editor/")) return;
            result["warning"] = $"{scriptPath} is not in a folder named Editor. It works in the editor, but building the game will fail. Move it into an Editor folder.";
        }

        /// <summary>Whether this text of an assembly definition keeps the assembly out of the game.</summary>
        public static bool IsEditorOnly(string definition)
            => System.Text.RegularExpressions.Regex.IsMatch(definition, @"""includePlatforms""\s*:\s*\[\s*""Editor""\s*\]") ||
               System.Text.RegularExpressions.Regex.IsMatch(definition, @"""defineConstraints""\s*:\s*\[[^\]]*""(UNITY_EDITOR|UNITY_INCLUDE_TESTS)""");

        /// <summary>
        /// False for errors that can come from how the check is made and not from the code. `waitingTypes` are the names of
        /// types that are not compiled yet. With `ownReferences` the check used the references of the script's assembly, so one that is missing is an error.
        /// </summary>
        public static bool IsOwnError(string error, string[] codes, ICollection<string> waitingTypes, bool ownReferences = false, bool isComplete = true)
        {
            int code = int.Parse(error.Substring(2, 4));
            // A member with the name of its class, a name used twice, and the syntax errors need no other type.
            if (code == 542 || code == 100 || code == 101 || code == 102 || code == 111 || code == 128 || (code >= 1001 && code <= 1056)) return true;
            // Assemblies that Unity would not pass to this script: missing, in two versions, or with the same type.
            if (code == 6 || code == 9 || (code == 12 && !ownReferences) || code == 433 || code == 518 || code == 1701 || code == 1703 || code == 1704) return false;
            bool isMissing = code == 246 || code == 234 || code == 103 || code == 400;
            if (!isComplete && !isMissing && code != 12 && code != 122) return false;
            if (code == 12) return true;
            // A name that is missing is explained only by a script that declares it, other errors by any type that may have changed.
            return isMissing ? !waitingTypes.Contains(FirstName(error).Split('.').Last())
                : !waitingTypes.Any(name => codes.Any(c => System.Text.RegularExpressions.Regex.IsMatch(c, $@"\b{name}\b")));
        }

        /// <summary>
        /// Renames the types in generated code: the main one to the file's name and, when that is
        /// not the default, the helpers with it in front, so that two systems don't declare the same types.
        /// </summary>
        protected static Dictionary<string, string> TypeNamesFor(string scriptPath, string mainType, params string[] helpers)
        {
            string main = ClassNameOf(scriptPath);
            var names = new Dictionary<string, string> { { mainType, main } };
            foreach (string helper in helpers.Distinct())
            {
                bool isInterface = helper.Length > 1 && helper[0] == 'I' && char.IsUpper(helper[1]);
                names[helper] = main == mainType ? helper : isInterface ? "I" + main + helper.Substring(1) : main + helper;
            }
            return names;
        }

        /// <summary>
        /// A new script can't be attached until it has compiled, so the answer says what is left to do.
        /// </summary>
        protected static void AddNextSteps(Dictionary<string, object> result, GameObject target, string scriptPath, params string[] more)
        {
            result["attached"] = false;
            // No file: the class comes from a compiled library.
            var steps = new List<string>
            {
                System.IO.File.Exists(System.IO.Path.Combine(ProjectRoot, scriptPath))
                    ? $"Wait until the script has compiled, then attach {scriptPath} to '{GetGameObjectPath(target)}' with attach_script."
                    : $"Add the {System.IO.Path.GetFileNameWithoutExtension(scriptPath)} component to '{GetGameObjectPath(target)}' with add_component."
            };
            steps.AddRange(more.Where(s => s != null));
            result["next_steps"] = steps;
        }

        protected static string RenameTypes(string code, Dictionary<string, string> names)
            => System.Text.RegularExpressions.Regex.Replace(code, @"\b[\p{L}_][\p{L}\p{Nd}_]*\b",
                m => names.TryGetValue(m.Value, out var name) ? name : m.Value);

        protected static void RecordUndo(UnityEngine.Object obj, string actionName)
        {
            Undo.RecordObject(obj, $"MCP: {actionName}");
            _changed.Add(obj);
        }

        private static readonly List<UnityEngine.Object> _changed = new List<UnityEngine.Object>();

        /// <summary>
        /// Called after each command. A value set on a prefab instance from code is only kept in
        /// the scene file when Unity is told about it.
        /// </summary>
        internal static void KeepPrefabOverrides()
        {
            foreach (var obj in _changed)
                if (obj != null && PrefabUtility.IsPartOfPrefabInstance(obj))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(obj);
            _changed.Clear();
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
                case SerializedPropertyType.Integer: return prop.longValue;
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
                case SerializedPropertyType.LayerMask:
                    return prop.intValue;
                case SerializedPropertyType.Vector2Int:
                    var v2i = prop.vector2IntValue;
                    return $"Vector2Int({v2i.x},{v2i.y})";
                case SerializedPropertyType.Vector3Int:
                    var v3i = prop.vector3IntValue;
                    return $"Vector3Int({v3i.x},{v3i.y},{v3i.z})";
                case SerializedPropertyType.Generic when prop.isArray:
                    return $"{prop.arrayElementType}[{prop.arraySize}]";
                default:
                    return prop.propertyType.ToString();
            }
        }

        protected static void SetSerializedPropertyValue(SerializedProperty prop, object value)
            => PropertySetter.Set(prop, value);
    }
}
