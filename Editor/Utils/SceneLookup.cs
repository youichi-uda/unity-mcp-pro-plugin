using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcpPro
{
    /// <summary>
    /// The path syntax: "/Root/Child". Siblings with the same name get a 0-based index, "/Enemies/Enemy[2]".
    /// Plain C# on purpose, so it can be tested without the editor.
    /// </summary>
    public static class ScenePath
    {
        /// <summary>Adds every node `rest` leads to. An unindexed name matches all siblings that have it.</summary>
        public static void Match<T>(IEnumerable<T> siblings, string rest,
            Func<T, string> name, Func<T, IEnumerable<T>> children, List<T> found)
        {
            bool indexed = rest.IndexOf('[') >= 0;
            var seen = new Dictionary<string, int>();
            foreach (var node in siblings)
            {
                string n = name(node);
                // Not split on '/', because a name may contain one.
                if (rest.StartsWith(n, StringComparison.Ordinal))
                    Descend(node, n);
                if (!indexed) continue;
                seen.TryGetValue(n, out int i);
                seen[n] = i + 1;
                string label = $"{n}[{i}]";
                if (rest.StartsWith(label, StringComparison.Ordinal))
                    Descend(node, label);
            }

            void Descend(T node, string label)
            {
                if (rest.Length == label.Length)
                    found.Add(node);
                else if (rest[label.Length] == '/')
                    Match(children(node), rest.Substring(label.Length + 1), name, children, found);
            }
        }

        /// <summary>What to call each sibling so that the path leads to it alone.</summary>
        public static Dictionary<T, string> Labels<T>(IEnumerable<T> siblings, Func<T, string> name)
        {
            var result = new Dictionary<T, string>();
            foreach (var group in siblings.GroupBy(name))
            {
                bool shared = group.Skip(1).Any();
                int i = 0;
                foreach (var node in group)
                    result[node] = shared ? $"{group.Key}[{i++}]" : group.Key;
            }
            return result;
        }
    }

    public static class SceneLookup
    {
        /// <summary>
        /// The one GameObject `path` means, inactive ones included. Throws when there is none, and
        /// when there are several, because picking one would change the wrong object without a word.
        /// </summary>
        public static GameObject Find(string path)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("GameObject path cannot be empty");

            var matches = FindAll(path);
            if (matches.Count == 0) matches = PersistentScene().SelectMany(s => FindIn(s, path)).ToList();
            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1)
            {
                var writer = new PathWriter();
                string list = string.Join(", ", matches.Take(10).Select(writer.Of));
                if (matches.Count > 10) list += $" and {matches.Count - 10} more";
                throw new ArgumentException($"'{path}' matches {matches.Count} GameObjects: {list}. Use one of these paths.");
            }

            // Objects that no loaded scene lists.
            var found = GameObject.Find(path);
            if (found != null) return found;
            throw new ArgumentException($"GameObject not found: {path}");
        }

        /// <summary>
        /// Everything `path` can mean, in this order: the active scene before the other loaded ones;
        /// a path from the scene root before the same name or path deeper down. "Level2:/Player"
        /// looks only in the loaded scene Level2, "DontDestroyOnLoad:/Player" among the objects that outlive scenes, and "Assets/B/Level.unity:/Player" in that file
        /// when several loaded scenes have the same name.
        /// </summary>
        public static List<GameObject> FindAll(string path)
        {
            var scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToList();
            if (path.StartsWith(Persistent + ":/", StringComparison.Ordinal)) scenes.AddRange(PersistentScene());
            foreach (Func<Scene, string> label in new Func<Scene, string>[] { s => s.path, s => s.name })
            {
                var named = scenes.Where(s => !string.IsNullOrEmpty(label(s)) && path.StartsWith(label(s) + ":/", StringComparison.Ordinal)).ToList();
                if (named.Count > 0) return named.SelectMany(s => FindIn(s, path.Substring(label(s).Length + 1))).ToList();
            }

            var active = SceneManager.GetActiveScene();
            var found = FindIn(active, path);
            if (found.Count > 0) return found;
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene != active) found.AddRange(FindIn(scene, path));
            }
            return found;
        }

        private const string Persistent = "DontDestroyOnLoad";

        /// <summary>The scene of the DontDestroyOnLoad objects in Play Mode. Unity does not list it.</summary>
        private static IEnumerable<Scene> PersistentScene()
            => Application.isPlaying ? Resources.FindObjectsOfTypeAll<Transform>().Select(t => t.gameObject.scene).Where(s => s.IsValid() && s.name == Persistent).Take(1) : Enumerable.Empty<Scene>();

        private static List<GameObject> FindIn(Scene scene, string path)
        {
            var found = new List<Transform>();
            if (scene.IsValid() && scene.isLoaded)
            {
                var roots = Siblings(scene).ToList();
                bool fromRoot = path.StartsWith("/");
                Match(roots, fromRoot ? path.Substring(1) : path, found);
                if (found.Count == 0 && !fromRoot)
                    foreach (var root in roots)
                        foreach (var parent in root.GetComponentsInChildren<Transform>(true))
                            if (parent.childCount > 0) Match(Siblings(parent), path, found);
            }
            return found.Select(t => t.gameObject).ToList();
        }

        private static void Match(IEnumerable<Transform> siblings, string path, List<Transform> found)
            => ScenePath.Match(siblings, path, t => t.name, Siblings, found);

        private static IEnumerable<Transform> Siblings(Transform parent) => parent.Cast<Transform>();

        private static IEnumerable<Transform> Siblings(Scene scene) => scene.GetRootGameObjects().Select(g => g.transform);

        /// <summary>
        /// Writes paths that Find reads back to the same object. Keeps the names it has seen, so
        /// use one instance for a long list, and a new one after anything was changed.
        /// </summary>
        public class PathWriter
        {
            private readonly Dictionary<Transform, string> _labels = new Dictionary<Transform, string>();

            public string Of(GameObject go)
            {
                string path = "";
                for (var t = go.transform; t != null; t = t.parent)
                    path = "/" + Label(t) + path;

                // The same path in another scene would come first, so say which scene this one is in.
                var scene = go.scene;
                if ((SceneManager.sceneCount > 1 || (Application.isPlaying && scene.name == Persistent)) && scene.IsValid() && !string.IsNullOrEmpty(scene.name) && scene != SceneManager.GetActiveScene())
                {
                    var found = FindAll(path);
                    if (found.Count == 0 && scene.name == Persistent) return path; // Find looks there last
                    if (found.Count != 1 || found[0] != go)
                    {
                        bool sameName = Enumerable.Range(0, SceneManager.sceneCount).Count(i => SceneManager.GetSceneAt(i).name == scene.name) > 1;
                        return (sameName && !string.IsNullOrEmpty(scene.path) ? scene.path : scene.name) + ":" + path;
                    }
                }
                return path;
            }

            private string Label(Transform t)
            {
                if (_labels.TryGetValue(t, out var label)) return label;
                var scene = t.gameObject.scene;
                IEnumerable<Transform> siblings =
                    t.parent != null ? Siblings(t.parent)
                    : scene.IsValid() && scene.isLoaded ? Siblings(scene)
                    : Enumerable.Empty<Transform>();
                foreach (var kv in ScenePath.Labels(siblings, s => s.name)) _labels[kv.Key] = kv.Value;
                if (!_labels.ContainsKey(t)) _labels[t] = t.name;
                return _labels[t];
            }
        }
    }
}
