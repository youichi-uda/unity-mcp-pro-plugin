using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace UnityMcpPro
{
    public class ScriptCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("list_scripts", ListScripts);
            router.Register("read_script", ReadScript);
            router.Register("create_script", CreateScript);
            router.Register("edit_script", EditScript);
            router.Register("attach_script", AttachScript);
            router.Register("get_compilation_errors", GetCompilationErrors);

            EnsureCompilationListener();
        }

        private static object ListScripts(Dictionary<string, object> p)
        {
            string relativePath = GetStringParam(p, "path", "");
            bool recursive = GetBoolParam(p, "recursive", true);

            string searchPath = string.IsNullOrEmpty(relativePath) ? "Assets" : "Assets/" + relativePath;
            var guids = AssetDatabase.FindAssets("t:MonoScript", new[] { searchPath });

            var scripts = new List<object>();
            foreach (var guid in guids)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guid);

                if (!recursive && Path.GetDirectoryName(assetPath).Replace("\\", "/") != searchPath)
                    continue;

                if (!assetPath.EndsWith(".cs")) continue;

                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(assetPath);
                var scriptClass = script?.GetClass();

                scripts.Add(new Dictionary<string, object>
                {
                    { "path", assetPath },
                    { "name", Path.GetFileNameWithoutExtension(assetPath) },
                    { "class_name", scriptClass?.Name },
                    { "base_class", scriptClass?.BaseType?.Name },
                    { "namespace", scriptClass?.Namespace }
                });
            }

            return new Dictionary<string, object>
            {
                { "count", scripts.Count },
                { "scripts", scripts }
            };
        }

        private static object ReadScript(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("Script path is required");

            string fullPath = path.StartsWith("Assets")
                ? Path.Combine(ProjectRoot, path)
                : path;

            if (!File.Exists(fullPath))
                throw new ArgumentException($"Script file not found: {path}");

            string content = ReadText(fullPath, out var encoding);
            int lines = 1;
            for (int at = content.IndexOf('\n'); at >= 0; at = content.IndexOf('\n', at + 1)) lines++;

            var result = new Dictionary<string, object>
            {
                { "path", path },
                { "content", content },
                { "lines", lines }
            };
            if (!IsUnicode(encoding))
                result["warning"] = $"This file is not UTF-8. It was read as {encoding.WebName}, so letters outside English may look wrong. edit_script keeps them as they are.";
            return result;
        }

        private static bool IsUnicode(Encoding encoding) => encoding is UTF8Encoding || encoding is UnicodeEncoding;

        /// <summary>
        /// Reads a script that may be older than UTF-8. Writing the text back with the same
        /// encoding gives the same bytes, so an edit leaves the rest of the file alone.
        /// </summary>
        public static string ReadText(string fullPath, out Encoding encoding)
        {
            byte[] bytes = File.ReadAllBytes(fullPath);
            var system = System.Globalization.CultureInfo.InstalledUICulture.TextInfo.ANSICodePage;
            foreach (var open in new Func<Encoding>[]
                {
                    () => new UTF8Encoding(true, true), () => new UnicodeEncoding(false, true, true), () => new UnicodeEncoding(true, true, true),
                    () => new UTF8Encoding(false, true), () => Encoding.GetEncoding(system), () => Encoding.GetEncoding(28591)
                })
            {
                try
                {
                    encoding = open();
                    byte[] mark = encoding.GetPreamble();
                    // Without its mark a UTF-16 file is not recognized; a code page has none.
                    if (mark.Length > 0 ? !bytes.Take(mark.Length).SequenceEqual(mark) : encoding is UnicodeEncoding) continue;
                    string text = encoding.GetString(bytes, mark.Length, bytes.Length - mark.Length);
                    // A plain loop, because this is done for every byte of the file.
                    byte[] back = encoding.GetBytes(text);
                    int same = 0;
                    if (back.Length == bytes.Length - mark.Length)
                        while (same < back.Length && back[same] == bytes[mark.Length + same]) same++;
                    if (same == bytes.Length - mark.Length) return text;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException) { }
            }
            throw new InvalidOperationException($"{fullPath} is not a text file");
        }

        private static object CreateScript(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_script");
            string path = GetStringParam(p, "path");
            string content = GetStringParam(p, "content");
            string baseClass = GetStringParam(p, "base_class", "MonoBehaviour");
            string ns = GetStringParam(p, "namespace");

            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("Script path is required");

            path = AssetPathOf(path, ".cs");

            string fullPath = Path.Combine(ProjectRoot, path);

            // Generate template if no content provided
            if (string.IsNullOrEmpty(content))
            {
                string className = Path.GetFileNameWithoutExtension(path);
                content = GenerateTemplate(className, baseClass, ns);
            }
            RefuseOverwrite(p, path, content, "Change it with edit_script, or use another path.");

            // Create directory if needed
            string dir = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, content);
            AssetRefresh.Scripts(fullPath);

            return Success($"Script created at {path}");
        }

        private static object EditScript(Dictionary<string, object> p)
        {
            ThrowIfPlaying("edit_script");
            string path = GetStringParam(p, "path");
            string fullContent = GetStringParam(p, "content");

            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("Script path is required");

            string fullPath = path.StartsWith("Assets")
                ? Path.Combine(ProjectRoot, path)
                : path;

            if (!File.Exists(fullPath))
                throw new ArgumentException($"Script file not found: {path}");

            if (!string.IsNullOrEmpty(fullContent))
            {
                // Full replacement
                bool marked = File.ReadAllBytes(fullPath).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF });
                File.WriteAllText(fullPath, fullContent, new UTF8Encoding(marked));
                AssetRefresh.Scripts(fullPath);
                return Success($"Script replaced: {path}");
            }

            // Search and replace
            if (p.TryGetValue("replacements", out var replacementsObj) && replacementsObj is List<object> replacements)
            {
                string content = ReadText(fullPath, out var encoding);
                string before = content;
                int totalReplacements = 0, places = 0;
                var notFound = new List<object>();
                var same = new List<string>();
                var several = new List<string>();

                for (int i = 0; i < replacements.Count; i++)
                {
                    if (!(replacements[i] is Dictionary<string, object> rep)) continue;
                    string search = GetStringParam(rep, "search");
                    if (string.IsNullOrEmpty(search)) continue;

                    var pieces = content.Split(new[] { search }, StringSplitOptions.None);
                    if (pieces.Length == 1)
                    {
                        notFound.Add(i + 1);
                        continue;
                    }
                    string replace = GetStringParam(rep, "replace", "");
                    if (replace == search)
                    {
                        same.Add($"{i + 1}");
                        continue;
                    }
                    content = string.Join(replace, pieces);
                    totalReplacements++;
                    places += pieces.Length - 1;
                    if (pieces.Length > 2) several.Add($"search text {i + 1} in {pieces.Length - 1} places");
                }

                if (totalReplacements + same.Count == 0)
                    throw new ArgumentException($"None of the search texts are in {path}; nothing was changed. Read the script again: the text has to match exactly, spaces and line ends too.");
                if (content == before)
                    throw new ArgumentException($"These replacements leave {path} as it is; nothing was changed. Each needs a replace text that differs from its search text." +
                        (notFound.Count > 0 ? $" Not in the script: search text {string.Join(", ", notFound)}." : ""));
                if (encoding.GetString(encoding.GetBytes(content)) != content)
                    throw new ArgumentException($"{path} is saved as {encoding.WebName}, which can't hold all the letters of the new text; nothing was changed. Save the file as UTF-8 first (edit_script with content does that).");

                File.WriteAllText(fullPath, content, encoding);
                AssetRefresh.Scripts(fullPath);

                var result = new Dictionary<string, object>
                {
                    { "success", true },
                    { "path", path },
                    { "replacements_made", totalReplacements },
                    { "places_changed", places }
                };
                var warnings = new List<string>();
                if (several.Count > 0) warnings.Add($"Every match was replaced: {string.Join(", ", several)}. To change only one, search for a longer text.");
                if (same.Count > 0) warnings.Add($"The search and replace texts of number {string.Join(", ", same)} are the same, so that one changed nothing.");
                if (warnings.Count > 0) result["warning"] = string.Join(" ", warnings);
                if (notFound.Count > 0) result["not_found"] = notFound;
                return result;
            }

            throw new ArgumentException("Provide either 'content' (full replacement) or 'replacements' (search/replace)");
        }

        private static object AttachScript(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string scriptPath = GetStringParam(p, "script_path");

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");
            if (string.IsNullOrEmpty(scriptPath))
                throw new ArgumentException("script_path is required");

            var go = FindGameObject(goPath);

            // Take up a script that was written outside of Unity
            if (!EditorApplication.isCompiling) AssetRefresh.Scripts();

            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(scriptPath);
            if (script == null && AssetRefresh.Compiling && File.Exists(Path.Combine(ProjectRoot, scriptPath)))
                throw new ArgumentException($"Script class not yet compiled: {scriptPath}. Unity is still compiling. Wait until get_play_state reports isCompiling=false, then try again.");
            if (script == null)
                throw new ArgumentException($"Script not found: {scriptPath}");

            var scriptClass = script.GetClass();
            if (scriptClass == null)
            {
                // Try finding the class by filename as fallback
                string className = System.IO.Path.GetFileNameWithoutExtension(scriptPath);
                scriptClass = TypeParser.FindComponentType(className);
                if (scriptClass == null)
                    throw new ArgumentException($"Script class not yet compiled: {scriptPath}. Try calling refresh_asset_db first and wait for compilation.");
            }

            if (!typeof(Component).IsAssignableFrom(scriptClass))
                throw new ArgumentException($"Script class '{scriptClass.Name}' does not derive from Component/MonoBehaviour");

            Undo.AddComponent(go, scriptClass);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "script", scriptClass.Name }
            };
        }

        private const string SESSION_KEY_ERRORS = "MCP_CompilationErrors";
        private const string SESSION_KEY_WARNINGS = "MCP_CompilationWarnings";
        private static bool _compilationListenerRegistered;

        private static void EnsureCompilationListener()
        {
            if (_compilationListenerRegistered) return;
            _compilationListenerRegistered = true;
            CompilationPipeline.compilationStarted += OnCompilationStarted;
            CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompilationFinished;
        }

        private static void OnCompilationStarted(object context)
        {
            // Clear previous results when a new compilation starts
            SessionState.SetString(SESSION_KEY_ERRORS, "[]");
            SessionState.SetString(SESSION_KEY_WARNINGS, "[]");
        }

        private static void OnAssemblyCompilationFinished(string assemblyPath, CompilerMessage[] messages)
        {
            // Accumulate across all assemblies (each assembly fires this event separately)
            var errors = SessionStateGetList(SESSION_KEY_ERRORS);
            var warnings = SessionStateGetList(SESSION_KEY_WARNINGS);

            foreach (var msg in messages)
            {
                var entry = new Dictionary<string, object>
                {
                    { "message", msg.message },
                    { "file", msg.file },
                    { "line", msg.line },
                    { "column", msg.column }
                };

                if (msg.type == CompilerMessageType.Error)
                    errors.Add(entry);
                else if (msg.type == CompilerMessageType.Warning)
                    warnings.Add(entry);
            }

            SessionState.SetString(SESSION_KEY_ERRORS, JsonHelper.Serialize(errors));
            SessionState.SetString(SESSION_KEY_WARNINGS, JsonHelper.Serialize(warnings));
        }

        private static object GetCompilationErrors(Dictionary<string, object> p)
        {
            EnsureCompilationListener();
            bool includeConsole = GetBoolParam(p, "include_console", true);

            var errors = SessionStateGetList(SESSION_KEY_ERRORS);
            var warnings = SessionStateGetList(SESSION_KEY_WARNINGS);

            var result = new Dictionary<string, object>
            {
                { "errors", errors },
                { "warnings", warnings },
                { "error_count", errors.Count },
                { "warning_count", warnings.Count },
                { "has_errors", errors.Count > 0 }
            };

            if (includeConsole)
            {
                var consoleErrors = EditorCommands.GetRecentConsoleErrors();
                result["console_errors"] = consoleErrors;
                result["console_error_count"] = consoleErrors.Count;
                if (consoleErrors.Count > 0)
                    result["has_errors"] = true;
            }

            return result;
        }

        private static List<object> SessionStateGetList(string key)
        {
            string json = SessionState.GetString(key, "[]");
            var parsed = JsonHelper.Parse(json);
            return parsed as List<object> ?? new List<object>();
        }

        private static string GenerateTemplate(string className, string baseClass, string ns)
        {
            string indent = string.IsNullOrEmpty(ns) ? "" : "    ";
            string classContent = $@"{indent}public class {className} : {baseClass}
{indent}{{
{indent}    void Start()
{indent}    {{
{indent}
{indent}    }}

{indent}    void Update()
{indent}    {{
{indent}
{indent}    }}
{indent}}}";

            if (!string.IsNullOrEmpty(ns))
            {
                return $@"using UnityEngine;

namespace {ns}
{{
{classContent}
}}
";
            }

            return $@"using UnityEngine;

{classContent}
";
        }
    }
}
