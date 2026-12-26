using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class BatchCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            _routerRef = router;
            router.Register("batch_rename", BatchRename);
            router.Register("batch_set_layer", BatchSetLayer);
            router.Register("batch_set_tag", BatchSetTag);
            router.Register("batch_set_static", BatchSetStatic);
            router.Register("batch_add_component", BatchAddComponent);
            router.Register("batch_execute", BatchExecute);
        }

        private static CommandRouter _routerRef;

        private static object BatchRename(Dictionary<string, object> p)
        {
            string parentPath = GetStringParam(p, "parent_path");
            string pattern = GetStringParam(p, "pattern");
            string replacement = GetStringParam(p, "replacement", "");
            bool useRegex = GetBoolParam(p, "regex");

            if (string.IsNullOrEmpty(pattern))
                throw new ArgumentException("pattern is required");

            List<Transform> targets = new List<Transform>();

            if (!string.IsNullOrEmpty(parentPath))
            {
                var parent = FindGameObject(parentPath);
                foreach (Transform child in parent.transform)
                    targets.Add(child);
            }
            else
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                foreach (var root in scene.GetRootGameObjects())
                    targets.Add(root.transform);
            }

            int renamed = 0;
            Undo.SetCurrentGroupName("MCP: Batch Rename");

            foreach (var t in targets)
            {
                string oldName = t.name;
                string newName;

                if (useRegex)
                    newName = Regex.Replace(oldName, pattern, replacement);
                else
                    newName = oldName.Replace(pattern, replacement);

                if (newName != oldName)
                {
                    RecordUndo(t.gameObject, "Batch Rename");
                    t.name = newName;
                    renamed++;
                }
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "renamed", renamed },
                { "total", targets.Count }
            };
        }

        /// <summary>Looks every path up before anything changes, so a bad one can't leave the job half done.</summary>
        private static List<GameObject> FindAllTargets(string[] paths) => paths.Select(FindGameObject).ToList();

        private static object BatchSetLayer(Dictionary<string, object> p)
        {
            var paths = GetStringListParam(p, "game_object_paths");
            string layer = GetStringParam(p, "layer");
            bool includeChildren = GetBoolParam(p, "include_children");

            if (paths == null || paths.Length == 0)
                throw new ArgumentException("game_object_paths is required");
            if (string.IsNullOrEmpty(layer))
                throw new ArgumentException("layer is required");

            int layerIdx = LayerMask.NameToLayer(layer);
            if (layerIdx < 0)
            {
                if (int.TryParse(layer, out int idx) && idx >= 0 && idx < 32)
                    layerIdx = idx;
                else
                    throw new ArgumentException($"Layer not found: {layer}");
            }

            var targets = FindAllTargets(paths);
            int modified = 0;
            Undo.SetCurrentGroupName("MCP: Batch Set Layer");

            foreach (var go in targets)
            {
                SetLayerRecursive(go, layerIdx, includeChildren, ref modified);
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "modified", modified },
                { "layer", LayerMask.LayerToName(layerIdx) }
            };
        }

        private static void SetLayerRecursive(GameObject go, int layer, bool includeChildren, ref int count)
        {
            RecordUndo(go, "Batch Set Layer");
            go.layer = layer;
            count++;

            if (includeChildren)
            {
                foreach (Transform child in go.transform)
                    SetLayerRecursive(child.gameObject, layer, true, ref count);
            }
        }

        private static object BatchSetTag(Dictionary<string, object> p)
        {
            var paths = GetStringListParam(p, "game_object_paths");
            string tag = GetStringParam(p, "tag");

            if (paths == null || paths.Length == 0)
                throw new ArgumentException("game_object_paths is required");
            if (string.IsNullOrEmpty(tag))
                throw new ArgumentException("tag is required");

            var targets = FindAllTargets(paths);
            int modified = 0;
            Undo.SetCurrentGroupName("MCP: Batch Set Tag");

            foreach (var go in targets)
            {
                RecordUndo(go, "Batch Set Tag");
                go.tag = tag;
                modified++;
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "modified", modified },
                { "tag", tag }
            };
        }

        private static object BatchSetStatic(Dictionary<string, object> p)
        {
            var paths = GetStringListParam(p, "game_object_paths");
            var flagNames = GetStringListParam(p, "static_flags");
            bool includeChildren = GetBoolParam(p, "include_children");

            if (paths == null || paths.Length == 0)
                throw new ArgumentException("game_object_paths is required");

            StaticEditorFlags flags = 0;
            if (flagNames != null)
            {
                foreach (var name in flagNames)
                {
                    if (name.Equals("Everything", StringComparison.OrdinalIgnoreCase))
                    {
                        flags = (StaticEditorFlags)(-1);
                        break;
                    }
                    if (name.Trim().Equals("Nothing", StringComparison.OrdinalIgnoreCase)) continue;
                    // Left out, it would clear the flags of the objects.
                    if (int.TryParse(name, out _) || !Enum.TryParse<StaticEditorFlags>(name.Trim(), true, out var parsed))
                        throw new ArgumentException($"Unknown static flag: {name}. Use Everything, Nothing, {string.Join(", ", Enum.GetNames(typeof(StaticEditorFlags)))}. Nothing was changed.");
                    flags |= parsed;
                }
            }

            var targets = FindAllTargets(paths);
            int modified = 0;
            Undo.SetCurrentGroupName("MCP: Batch Set Static");

            foreach (var go in targets)
            {
                SetStaticRecursive(go, flags, includeChildren, ref modified);
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "modified", modified },
                { "flags", flags.ToString() }
            };
        }

        private static void SetStaticRecursive(GameObject go, StaticEditorFlags flags, bool includeChildren, ref int count)
        {
            RecordUndo(go, "Batch Set Static");
            GameObjectUtility.SetStaticEditorFlags(go, flags);
            count++;

            if (includeChildren)
            {
                foreach (Transform child in go.transform)
                    SetStaticRecursive(child.gameObject, flags, true, ref count);
            }
        }

        private static object BatchAddComponent(Dictionary<string, object> p)
        {
            var paths = GetStringListParam(p, "game_object_paths");
            string componentName = GetStringParam(p, "component");

            if (paths == null || paths.Length == 0)
                throw new ArgumentException("game_object_paths is required");
            if (string.IsNullOrEmpty(componentName))
                throw new ArgumentException("component is required");

            Type componentType = TypeParser.FindComponentType(componentName);
            if (componentType == null)
                throw new ArgumentException($"Component type not found: {componentName}");

            var props = GetDictParam(p, "properties");
            var targets = FindAllTargets(paths);
            var comps = new List<Component>();
            var refused = new List<string>();
            Undo.SetCurrentGroupName("MCP: Batch Add Component");

            foreach (var go in targets)
            {
                var comp = Undo.AddComponent(go, componentType);
                if (comp == null) refused.Add(GetGameObjectPath(go));
                else comps.Add(comp);
            }
            if (comps.Count == 0)
                throw new InvalidOperationException($"Unity refused to add {componentType.Name} to: {string.Join(", ", refused)} (see the console)");

            var result = new Dictionary<string, object>
            {
                // Not a success when one was refused, so that batch_execute stops there.
                { "success", refused.Count == 0 },
                { "added", comps.Count },
                { "component", componentType.Name }
            };
            PropertySetter.SetAll(comps, props, result);
            if (refused.Count > 0)
            {
                result["refused"] = refused;
                result["warning"] = $"Unity refused to add {componentType.Name} to: {string.Join(", ", refused)} (see the console)." +
                    (result.TryGetValue("warning", out var more) ? " " + more : "");
            }
            return result;
        }

        private static object BatchExecute(Dictionary<string, object> p)
        {
            var commands = p.ContainsKey("commands") ? p["commands"] as List<object> : null;
            bool stopOnError = GetBoolParam(p, "stop_on_error", true);

            if (commands == null || commands.Count == 0)
                throw new ArgumentException("commands is required and must be non-empty");

            // Start a new undo group: without this the group also holds whatever was edited just
            // before the batch, and rolling back would take that with it.
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("MCP: Batch Execute");

            var results = new List<object>();
            var done = new List<Dictionary<string, object>>();
            int failed = 0;

            foreach (var cmdObj in commands)
            {
                var row = RunBatchCommand(cmdObj as Dictionary<string, object>);
                results.Add(row);
                if ((bool)row["success"])
                {
                    done.Add(row);
                    continue;
                }
                failed++;
                if (stopOnError) break;
            }

            int succeeded = done.Count;
            bool rolledBack = stopOnError && failed > 0;
            if (rolledBack)
            {
                Undo.RevertAllDownToGroup(undoGroup);
                foreach (var row in done) row["rolled_back"] = true;
            }
            else
            {
                Undo.SetCurrentGroupName("MCP: Batch Execute");
                Undo.CollapseUndoOperations(undoGroup);
            }

            var response = new Dictionary<string, object>
            {
                { "totalCommands", commands.Count },
                { "succeeded", succeeded },
                { "failed", failed },
                { "stoppedOnError", rolledBack },
                { "rolledBack", rolledBack },
                { "results", results }
            };
            if (rolledBack && succeeded > 0)
                response["warning"] = $"Stopped at the first error. The scene changes of the {succeeded} command(s) before it " +
                    "were undone; files and assets they created or changed were not.";
            return response;
        }

        private static Dictionary<string, object> RunBatchCommand(Dictionary<string, object> cmd)
        {
            string method = cmd != null && cmd.TryGetValue("method", out var m) ? m?.ToString() : null;
            if (string.IsNullOrEmpty(method))
                return BatchFailure("unknown", "method is required");

            var cmdParams = cmd.TryGetValue("params", out var ps) ? ps as Dictionary<string, object> : null;
            try
            {
                var result = _routerRef.ExecuteDirect(method, cmdParams ?? new Dictionary<string, object>());

                // Some commands report a failure in their result instead of throwing.
                if (result is Dictionary<string, object> r && r.TryGetValue("success", out var ok) && ok is bool b && !b)
                {
                    var row = BatchFailure(method, r.TryGetValue("message", out var msg) ? msg?.ToString()
                        : r.TryGetValue("error", out var err) ? err?.ToString() : "The command reported success: false");
                    row["result"] = result;
                    return row;
                }

                if (method == "batch_execute" && result is Dictionary<string, object> inner && inner["failed"] is int n && n > 0)
                {
                    var row = BatchFailure(method, $"{n} command(s) of the inner batch failed");
                    row["result"] = result;
                    return row;
                }

                return new Dictionary<string, object>
                {
                    { "method", method },
                    { "success", true },
                    { "result", result }
                };
            }
            catch (Exception ex)
            {
                return BatchFailure(method, ex.Message);
            }
        }

        private static Dictionary<string, object> BatchFailure(string method, string error)
        {
            return new Dictionary<string, object>
            {
                { "method", method },
                { "success", false },
                { "error", error }
            };
        }
    }
}
