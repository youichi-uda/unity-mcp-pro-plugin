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

                // Unity only starts a new undo step on mouse clicks and the like, so a run of
                // commands would otherwise be undone all at once.
                if (!NoUndoStep.Any(prefix => request.method.StartsWith(prefix, StringComparison.Ordinal)))
                    Undo.IncrementCurrentGroup();

                var paramDict = request.@params ?? new Dictionary<string, object>();
                var result = handler(paramDict);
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

            return handler(parameters);
        }
    }
}
