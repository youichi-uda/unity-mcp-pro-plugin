using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class CommandRouter
    {
        private readonly Dictionary<string, Func<Dictionary<string, object>, object>> _handlers
            = new Dictionary<string, Func<Dictionary<string, object>, object>>();

        private static readonly string[] NoUndoStep =
            { "get_", "list_", "find_", "search_", "read_", "perform_undo", "perform_redo" };

        // Commands that change the open scene and are allowed in Play Mode. The ones that refuse
        // Play Mode (ThrowIfPlaying) and the ones that only write assets are not here.
        private static readonly HashSet<string> SceneChanges = new HashSet<string>
        {
            "add_2d_collider", "add_audio_listener", "add_audio_source", "add_camera_path",
            "add_cinemachine_camera", "add_collider", "add_component", "add_gameobject", "add_joint",
            "add_light", "add_navmesh_agent", "add_navmesh_obstacle", "add_offmesh_link",
            "add_particle_sub_emitter", "add_reflection_probe", "add_spline_knot", "add_ui_element",
            "add_ui_layout", "add_volume", "assign_material", "attach_script", "batch_add_component",
            "batch_rename", "batch_set_layer", "batch_set_static", "batch_set_tag", "create_canvas",
            "create_particle_system", "create_spline", "delete_gameobject", "duplicate_gameobject",
            "extrude_spline_mesh", "generate_lod_group", "instantiate_prefab", "move_gameobject",
            "rename_gameobject", "revert_prefab_overrides", "set_cinemachine_aim", "set_cinemachine_body",
            "set_lighting_settings", "set_particle_module", "set_particle_renderer", "set_rect_transform",
            "set_skybox", "set_spline_knot", "set_transform", "set_ui_image", "set_ui_text",
            "setup_2d_physics", "setup_camera_follow", "setup_rigidbody", "unpack_prefab", "update_component"
        };

        public const string PlayModeWarning =
            "Unity is in Play Mode: this scene change is lost when Play Mode stops. " +
            "To keep it, call stop_scene and make the change again.";

        /// <summary>
        /// Says in the answer that a scene change made in Play Mode does not last. Changing
        /// values while playing is a normal way to try them, so nothing is refused.
        /// </summary>
        public static void AddPlayModeWarning(string method, Dictionary<string, object> parameters, object result)
        {
            if (!ChangesScene(method, parameters)) return;
            if (!(result is Dictionary<string, object> answer)) return;
            if (answer.TryGetValue("success", out var ok) && ok is bool success && !success) return;

            answer["warning"] = answer.TryGetValue("warning", out var other) && other != null
                ? $"{other} {PlayModeWarning}"
                : PlayModeWarning;
        }

        private static bool ChangesScene(string method, Dictionary<string, object> parameters)
        {
            if (method != "batch_execute") return SceneChanges.Contains(method);
            return parameters != null && parameters.TryGetValue("commands", out var list) && list is List<object> commands &&
                commands.OfType<Dictionary<string, object>>().Any(c =>
                    c.TryGetValue("method", out var m) && m != null && SceneChanges.Contains(m.ToString()));
        }

        public void Register(string method, Func<Dictionary<string, object>, object> handler)
        {
            _handlers[method] = handler;
        }

        public void Dispatch(JsonRpcRequest request, Action<string> sendResponse)
        {
            string responseJson;

            try
            {
                if (!_handlers.TryGetValue(request.method, out var handler))
                {
                    responseJson = JsonHelper.CreateErrorResponse(request.id, -32601,
                        $"Method not found: {request.method}");
                    sendResponse(responseJson);
                    return;
                }

                var paramDict = request.@params ?? new Dictionary<string, object>();
                var result = Run(request.method, handler, paramDict);
                if (EditorApplication.isPlaying)
                    AddPlayModeWarning(request.method, paramDict, result);
                responseJson = JsonHelper.CreateSuccessResponse(request.id, result);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MCP] Command error ({request.method}): {ex.Message}\n{ex.StackTrace}");
                responseJson = JsonHelper.CreateErrorResponse(request.id, -32000, ex.Message);
            }

            sendResponse(responseJson);
        }

        public object ExecuteDirect(string method, Dictionary<string, object> parameters)
        {
            if (!_handlers.TryGetValue(method, out var handler))
                throw new ArgumentException($"Method not found: {method}");

            return Run(method, handler, parameters);
        }

        /// <summary>
        /// Some clients send every argument, with null for the ones that were not given. Only a
        /// null "value" says something: it clears the property.
        /// </summary>
        private static Dictionary<string, object> WithoutNulls(Dictionary<string, object> parameters)
            => parameters.All(p => p.Value != null) ? parameters
                : parameters.Where(p => p.Value != null || p.Key == "value").ToDictionary(p => p.Key, p => p.Value);

        private static object Run(string method, Func<Dictionary<string, object>, object> handler, Dictionary<string, object> parameters)
        {
            // Unity only starts a new undo step on mouse clicks and the like, so a run of
            // commands would otherwise be undone all at once.
            bool changes = !NoUndoStep.Any(prefix => method.StartsWith(prefix, StringComparison.Ordinal));
            if (changes) Undo.IncrementCurrentGroup();
            int step = Undo.GetCurrentGroup();
            // Where the system writes 0,5, a "0.5" would be read as 5 and generated code would not compile.
            var thread = System.Threading.Thread.CurrentThread;
            var culture = thread.CurrentCulture;
            thread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            try
            {
                var result = handler(WithoutNulls(parameters));
                AssetRefresh.AddNote(result);
                BaseCommand.AddUnchecked(result);
                return result;
            }
            catch
            {
                // A command that fails halfway leaves nothing of it in the scene.
                if (changes) Undo.RevertAllDownToGroup(step);
                throw;
            }
            finally
            {
                thread.CurrentCulture = culture;
                BaseCommand.ForgetUnchecked();
                BaseCommand.KeepPrefabOverrides();
            }
        }
    }
}
