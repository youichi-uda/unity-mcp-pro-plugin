using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;

namespace UnityMcpPro
{
    /// <summary>
    /// AssetDatabase.Refresh for the commands. When a script has changed, Refresh cancels a
    /// compilation that is still running. If that one was about to finish, Unity 2022.3 throws in
    /// every frame from then on and hangs. So new scripts wait until Unity has finished compiling.
    /// </summary>
    public static class AssetRefresh
    {
        private const string Key = "UnityMcpPro.ScriptsToImport";

        /// <summary>
        /// Files that were written after the types that are loaded now were compiled, so those
        /// types do not include them. After the next reload only those that still wait are left.
        /// </summary>
        public static IReadOnlyCollection<string> NotCompiled => _notCompiled;
        private static readonly HashSet<string> _notCompiled = new HashSet<string>(Waiting(), StringComparer.OrdinalIgnoreCase);

        private static bool _toldToWait;

        private static string[] Waiting() => SessionState.GetString(Key, "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>Unity compiles, imports, or will do so in the next frame.</summary>
        public static bool Busy => EditorApplication.isUpdating || Compiling;

        public static bool Compiling => EditorApplication.isCompiling || SessionState.GetString(Key, "").Length > 0;

        [InitializeOnLoadMethod]
        private static void Resume()
        {
            if (Waiting().Length > 0) EditorApplication.update += WhenIdle;
        }

        /// <summary>Call after writing these scripts.</summary>
        public static void Scripts(params string[] files)
        {
            files = files.Select(Path.GetFullPath).ToArray();
            _notCompiled.UnionWith(files);
            if (!EditorApplication.isCompiling)
            {
                Now();
                return;
            }
            SessionState.SetString(Key, string.Join("\n", Waiting().Concat(files).Distinct()));
            EditorApplication.update -= WhenIdle;
            EditorApplication.update += WhenIdle;
            _toldToWait = true;
        }

        /// <summary>Call after making this file or folder, which has no script in it, when it is needed at once.</summary>
        public static void Asset(string assetPath)
        {
            if (!EditorApplication.isCompiling)
            {
                Now();
                return;
            }
            assetPath = assetPath.Replace('\\', '/');
            string folder = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(folder) && !AssetDatabase.IsValidFolder(folder)) Asset(folder);
            AssetDatabase.ImportAsset(assetPath);
        }

        private static void WhenIdle()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            Now();
        }

        private static void Now()
        {
            EditorApplication.update -= WhenIdle;
            SessionState.EraseString(Key);
            AssetDatabase.Refresh();
        }

        /// <summary>Says in the answer of a command that its script has to wait.</summary>
        internal static void AddNote(object result)
        {
            if (!_toldToWait) return;
            _toldToWait = false;
            if (!(result is Dictionary<string, object> answer)) return;
            const string note = "Unity is still compiling earlier scripts. It takes up this change right after that.";
            answer["note"] = answer.TryGetValue("note", out var other) && other != null ? $"{other} {note}" : note;
        }
    }
}
