using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcpPro
{
    public class SceneCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("get_hierarchy", GetHierarchy);
            router.Register("create_scene", CreateScene);
            router.Register("open_scene", OpenScene);
            router.Register("save_scene", SaveScene);
            router.Register("play_scene", PlayScene);
            router.Register("stop_scene", StopScene);
        }

        private static object GetHierarchy(Dictionary<string, object> p)
        {
            int maxDepth = GetIntParam(p, "max_depth", -1);
            var scene = SceneManager.GetActiveScene();

            var hierarchy = new List<object>();
            foreach (var root in scene.GetRootGameObjects())
            {
                hierarchy.Add(BuildHierarchyNode(root, maxDepth, 0));
            }

            var result = new Dictionary<string, object>
            {
                { "scene_name", scene.name },
                { "scene_path", scene.path },
                { "is_dirty", scene.isDirty },
                { "root_count", scene.rootCount },
                { "hierarchy", hierarchy }
            };
            var others = OtherScenes(s => s.isLoaded);
            if (others.Count > 0)
            {
                result["other_loaded_scenes"] = others;
                result["note"] = "hierarchy lists the active scene only; set_active_scene changes which one that is";
            }
            return result;
        }

        private static List<string> OtherScenes(System.Func<Scene, bool> which)
        {
            var names = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (s != SceneManager.GetActiveScene() && which(s)) names.Add(string.IsNullOrEmpty(s.path) ? "(untitled)" : s.path);
            }
            return names;
        }

        private static Dictionary<string, object> BuildHierarchyNode(GameObject go, int maxDepth, int currentDepth)
        {
            var components = new List<string>();
            foreach (var comp in go.GetComponents<Component>())
            {
                if (comp != null)
                    components.Add(comp.GetType().Name);
            }

            var node = new Dictionary<string, object>
            {
                { "name", go.name },
                { "active", go.activeSelf },
                { "tag", go.tag },
                { "layer", LayerMask.LayerToName(go.layer) },
                { "components", components }
            };

            if (maxDepth < 0 || currentDepth < maxDepth)
            {
                var children = new List<object>();
                foreach (Transform child in go.transform)
                {
                    children.Add(BuildHierarchyNode(child.gameObject, maxDepth, currentDepth + 1));
                }
                if (children.Count > 0)
                    node["children"] = children;
            }
            else if (go.transform.childCount > 0)
                node["child_count"] = go.transform.childCount; // max_depth leaves them out

            return node;
        }

        private static object CreateScene(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_scene");
            string path = GetStringParam(p, "path");
            if (string.IsNullOrEmpty(path))
                throw new System.ArgumentException("Scene path is required");

            // Ensure path starts with Assets/
            if (!path.StartsWith("Assets/"))
                path = "Assets/" + path;

            // Ensure .unity extension
            if (!path.EndsWith(".unity"))
                path += ".unity";

            RefuseOverwrite(p, path);
            var autoSaved = SaveOpenScenes(GetBoolParam(p, "discard_unsaved"));

            // Create directory if needed
            string dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
            {
                System.IO.Directory.CreateDirectory(dir);
                AssetDatabase.Refresh();
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            if (!EditorSceneManager.SaveScene(scene, path))
                throw new System.InvalidOperationException(
                    $"Unity could not save the new scene to {path}. It is open, but untitled.");

            return SceneOpened($"Scene created at {path}", autoSaved);
        }

        private static Dictionary<string, object> SceneOpened(string message, List<string> autoSaved)
        {
            var result = new Dictionary<string, object> { { "success", true }, { "message", message } };
            if (autoSaved.Count > 0) result["auto_saved"] = autoSaved;
            return result;
        }

        /// <summary>
        /// Call before replacing the open scenes: Unity drops their unsaved changes without a
        /// word. Scenes that have a file are saved. An untitled scene can't be saved without
        /// the modal "Save Scene" dialog (which froze the editor), so it must be saved with a
        /// path first or explicitly discarded.
        /// </summary>
        private static List<string> SaveOpenScenes(bool discardUntitled)
        {
            var dirty = new List<Scene>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (!s.isDirty) continue;
                if (!string.IsNullOrEmpty(s.path))
                    dirty.Add(s);
                else if (!discardUntitled)
                    throw new System.InvalidOperationException(
                        "The current scene is untitled and has unsaved changes. Save it first with save_scene (path: ...), " +
                        "or pass discard_unsaved: true to drop them.");
            }

            var saved = new List<string>();
            foreach (var s in dirty)
            {
                if (!EditorSceneManager.SaveScene(s))
                    throw new System.InvalidOperationException(
                        $"Unity could not save the changes in {s.path}, so the scene was left open.");
                saved.Add(s.path);
            }
            return saved;
        }

        private static object OpenScene(Dictionary<string, object> p)
        {
            ThrowIfPlaying("open_scene");
            string path = GetStringParam(p, "path");
            if (string.IsNullOrEmpty(path))
                throw new System.ArgumentException("Scene path is required");

            if (!System.IO.File.Exists(path))
                throw new System.ArgumentException($"Scene file not found: {path}");

            var autoSaved = SaveOpenScenes(GetBoolParam(p, "discard_unsaved"));

            EditorSceneManager.OpenScene(path);

            return SceneOpened($"Opened scene: {path}", autoSaved);
        }

        private static object SaveScene(Dictionary<string, object> p)
        {
            ThrowIfPlaying("save_scene");
            string path = GetStringParam(p, "path");
            var scene = SceneManager.GetActiveScene();

            if (string.IsNullOrEmpty(path))
                path = scene.path;

            // An untitled scene with no path makes SaveScene open a modal "Save Scene"
            // file dialog, which freezes the editor for every automation client until a
            // human closes it. Require an explicit path instead.
            if (string.IsNullOrEmpty(path))
                throw new System.ArgumentException(
                    "The active scene has never been saved. Pass path (e.g. 'Assets/Scenes/Main.unity').");
            if (!path.StartsWith("Assets/") && !path.StartsWith("Packages/"))
                path = "Assets/" + path.TrimStart('/');
            if (!path.EndsWith(".unity"))
                path += ".unity";
            if (!string.Equals(path, scene.path, System.StringComparison.OrdinalIgnoreCase))
                RefuseOverwrite(p, path);
            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                System.IO.Directory.CreateDirectory(dir);

            if (!EditorSceneManager.SaveScene(scene, path))
                throw new System.InvalidOperationException($"Unity could not save the scene to {path}");
            var unsaved = OtherScenes(s => s.isDirty);
            var result = SceneOpened($"Scene saved to {path}", new List<string>());
            if (unsaved.Count > 0)
                result["warning"] = $"Only the active scene was saved. These open scenes still have unsaved changes: {string.Join(", ", unsaved)}. Use set_active_scene, then save_scene.";
            return result;
        }

        private static object PlayScene(Dictionary<string, object> p)
        {
            if (EditorApplication.isPlaying)
                return Success("Already in Play Mode");



            // Unity silently drops a Play request made while scripts compile or assets
            // import, so the old "Entering Play Mode" reply was a lie in that case.
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new System.InvalidOperationException(
                    "Scripts are compiling / assets are importing; Play Mode can't start yet. " +
                    "Wait until get_play_state reports isCompiling=false, then call play_scene again.");

            if (EditorUtility.scriptCompilationFailed)
                throw new System.InvalidOperationException(
                    "The scripts have compile errors, and Unity does not enter Play Mode until they are fixed. get_compilation_errors lists them.");

            var saved = SaveBeforePlay();
            EditorApplication.isPlaying = true;
            return SceneOpened("Entering Play Mode", saved);
        }

        /// <summary>Saves the changed scenes that have a file, so that no save dialog comes up. Returns their paths.</summary>
        internal static List<string> SaveBeforePlay()
        {
            var saved = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (!s.isDirty || string.IsNullOrEmpty(s.path)) continue;
                if (!EditorSceneManager.SaveScene(s))
                    throw new System.InvalidOperationException(
                        $"Unity could not save the changes in {s.path} (is the file read-only?), so nothing was started.");
                saved.Add(s.path);
            }
            return saved;
        }

        private static object StopScene(Dictionary<string, object> p)
        {
            if (!EditorApplication.isPlaying)
                return Success("Not in Play Mode");

            EditorApplication.isPlaying = false;
            return Success("Exiting Play Mode");
        }
    }
}
