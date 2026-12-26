using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

namespace UnityMcpPro
{
    public class NavigationCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("bake_navmesh", BakeNavMesh);
            router.Register("add_navmesh_agent", AddNavMeshAgent);
            router.Register("add_navmesh_obstacle", AddNavMeshObstacle);
            router.Register("add_offmesh_link", AddOffMeshLink);
            router.Register("get_navmesh_info", GetNavMeshInfo);
        }

        private static object BakeNavMesh(Dictionary<string, object> p)
        {
            ThrowIfPlaying("bake_navmesh");
            // Unity 6+: the legacy NavMeshBuilder bake is gone; baking goes through
            // NavMeshSurface components from the AI Navigation package.
            var surfaceType = System.Type.GetType("Unity.AI.Navigation.NavMeshSurface, Unity.AI.Navigation");
            if (surfaceType == null)
                throw new InvalidOperationException("NavMeshSurface not found. Install the 'AI Navigation' package (com.unity.ai.navigation).");

            bool autoAdd = GetBoolParam(p, "auto_add_surface", true);
            string goPath = GetStringParam(p, "game_object_path");
            var surfaces = FindObjectsByTypeCompat(surfaceType);
            bool addedSurface = false;
            if (surfaces.Length == 0)
            {
                if (!autoAdd)
                    throw new InvalidOperationException("No NavMeshSurface components found in scene. Add a NavMeshSurface component first (or pass auto_add_surface: true).");

                GameObject host;
                if (!string.IsNullOrEmpty(goPath))
                    host = FindGameObject(goPath);
                else
                {
                    host = new GameObject("NavMeshSurface");
                    Undo.RegisterCreatedObjectUndo(host, "MCP: Create NavMeshSurface");
                }
                surfaces = new UnityEngine.Object[] { Undo.AddComponent(host, surfaceType) };
                addedSurface = true;
            }

            var buildMethod = surfaceType.GetMethod("BuildNavMesh", Type.EmptyTypes);
            var removeMethod = surfaceType.GetMethod("RemoveData", Type.EmptyTypes);
            var addMethod = surfaceType.GetMethod("AddData", Type.EmptyTypes);
            var dataProp = surfaceType.GetProperty("navMeshData");
            var empty = new List<string>();
            var disabled = new List<string>();
            var results = new List<object>();
            foreach (var surface in surfaces)
            {
                var comp = (Component)surface;
                RecordUndo(comp, "MCP: Bake NavMesh");
                string oldPath = AssetDatabase.GetAssetPath(dataProp?.GetValue(surface) as UnityEngine.Object);
                // Unity counts the triangles of all surfaces together, so this one's are what its bake adds.
                removeMethod?.Invoke(surface, null);
                int others = CountTriangles();
                buildMethod.Invoke(surface, null);
                bool inUse = !(comp is Behaviour behaviour) || behaviour.isActiveAndEnabled;
                if (inUse) addMethod?.Invoke(surface, null); // if the bake gave no data, the old data goes back
                int own = CountTriangles() - others;
                string assetPath = SaveNavMeshData(comp, dataProp);
                var entry = new Dictionary<string, object>
                {
                    { "gameObject", GetGameObjectPath(comp.gameObject) },
                    { "asset", assetPath },
                    { "triangles", own }
                };
                if (!inUse) disabled.Add(GetGameObjectPath(comp.gameObject));
                else if (own == 0) empty.Add(GetGameObjectPath(comp.gameObject));
                // Other scenes may use it, so it is not deleted.
                if (!string.IsNullOrEmpty(oldPath) && oldPath != assetPath) entry["previousAsset"] = oldPath;
                results.Add(entry);
                EditorUtility.SetDirty(comp);
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(comp.gameObject.scene);
            }

            int triangles = CountTriangles();
            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "addedSurface", addedSurface },
                { "surfaces", results },
                { "triangles", triangles },
                { "message", $"NavMesh bake completed ({results.Count} surface(s))" }
            };
            var warnings = new List<string>();
            if (empty.Count > 0)
                warnings.Add((triangles == 0 ? "The NavMesh is empty, so agents can't move." : $"The NavMesh of {string.Join(", ", empty)} is empty, so the agents it is for can't move there.") +
                    " The surface found no floor: check that the scene has meshes or terrain that are active, in the layers and area " +
                    "that the NavMeshSurface collects, not steeper than the agent's slope, and larger than its radius.");
            if (disabled.Count > 0)
                warnings.Add($"The NavMeshSurface of {string.Join(", ", disabled)} is disabled, so its NavMesh is not used until it is enabled.");
            if (warnings.Count > 0) result["warning"] = string.Join(" ", warnings);
            return result;
        }

        private static int CountTriangles() => NavMesh.CalculateTriangulation().indices.Length / 3;

        // BuildNavMesh() only creates in-memory NavMeshData; the Inspector's Bake button
        // also writes it to an asset. Do the same so the bake survives a scene reload.
        private static string SaveNavMeshData(Component surface, System.Reflection.PropertyInfo dataProp)
        {
            var data = dataProp?.GetValue(surface) as UnityEngine.Object;
            if (data == null) return null;
            string existing = AssetDatabase.GetAssetPath(data);
            if (!string.IsNullOrEmpty(existing)) return existing;

            string scenePath = surface.gameObject.scene.path;
            if (string.IsNullOrEmpty(scenePath))
                return null; // unsaved scene: data stays in memory until the scene is saved

            string dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(scenePath),
                System.IO.Path.GetFileNameWithoutExtension(scenePath)).Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(dir))
            {
                string parent = System.IO.Path.GetDirectoryName(dir).Replace('\\', '/');
                AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(dir));
            }
            string path = AssetDatabase.GenerateUniqueAssetPath($"{dir}/NavMesh-{surface.gameObject.name}.asset");
            AssetDatabase.CreateAsset(data, path);
            return path;
        }

        private static object AddNavMeshAgent(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            var agent = go.GetComponent<NavMeshAgent>();
            if (agent == null)
                agent = Undo.AddComponent<NavMeshAgent>(go);
            else
                RecordUndo(agent, "Setup NavMeshAgent");

            if (p.ContainsKey("speed"))
                agent.speed = GetFloatParam(p, "speed", 3.5f);
            if (p.ContainsKey("angular_speed"))
                agent.angularSpeed = GetFloatParam(p, "angular_speed", 120f);
            if (p.ContainsKey("acceleration"))
                agent.acceleration = GetFloatParam(p, "acceleration", 8f);
            if (p.ContainsKey("stopping_distance"))
                agent.stoppingDistance = GetFloatParam(p, "stopping_distance");
            if (p.ContainsKey("radius"))
                agent.radius = GetFloatParam(p, "radius", 0.5f);
            if (p.ContainsKey("height"))
                agent.height = GetFloatParam(p, "height", 2f);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "speed", agent.speed },
                { "radius", agent.radius }
            };
        }

        private static object AddNavMeshObstacle(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            string shapeStr = GetStringParam(p, "shape");
            var shape = NavMeshObstacleShape.Capsule;
            if (!string.IsNullOrEmpty(shapeStr) && (!Enum.TryParse(shapeStr, true, out shape) || !Enum.IsDefined(typeof(NavMeshObstacleShape), shape)))
                throw new ArgumentException($"Unknown shape: {shapeStr}. Use Capsule or Box. Nothing was changed.");
            string sizeStr = GetStringParam(p, "size");
            var size = string.IsNullOrEmpty(sizeStr) ? Vector3.one : TypeParser.ParseVector3(sizeStr);

            var obstacle = go.GetComponent<NavMeshObstacle>();
            if (obstacle == null)
                obstacle = Undo.AddComponent<NavMeshObstacle>(go);
            else
                RecordUndo(obstacle, "Setup NavMeshObstacle");

            if (!string.IsNullOrEmpty(shapeStr))
                obstacle.shape = shape;

            if (p.ContainsKey("carve"))
                obstacle.carving = GetBoolParam(p, "carve");

            if (!string.IsNullOrEmpty(sizeStr))
                obstacle.size = size;

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "shape", obstacle.shape.ToString() },
                { "carving", obstacle.carving }
            };
        }

        private static object AddOffMeshLink(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string startPath = GetStringParam(p, "start_point");
            string endPath = GetStringParam(p, "end_point");

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);

            // Unity 6+: Use NavMeshLink from AI Navigation package via reflection
            var linkType = System.Type.GetType("Unity.AI.Navigation.NavMeshLink, Unity.AI.Navigation");
            if (linkType == null)
                throw new InvalidOperationException("NavMeshLink not found. Install 'AI Navigation' package.");

            // Both are looked up before anything is added.
            var start = string.IsNullOrEmpty(startPath) ? null : FindGameObject(startPath).transform;
            var end = string.IsNullOrEmpty(endPath) ? null : FindGameObject(endPath).transform;

            var link = Undo.AddComponent(go, linkType);
            // AI Navigation 1.x has only points, 2.x follows the two objects.
            bool follows = Member.TypeOf(linkType, "startTransform") != null;
            void SetPoint(string side, Transform to)
            {
                if (to == null) return;
                if (follows) Member.Set(link, side + "Transform", to);
                // A link ignores the scale of its object.
                else Member.Set(link, side + "Point", Quaternion.Inverse(go.transform.rotation) * (to.position - go.transform.position));
            }
            SetPoint("start", start);
            SetPoint("end", end);

            bool bidirectional = true;
            if (p.ContainsKey("bidirectional"))
                bidirectional = GetBoolParam(p, "bidirectional", true);

            Member.Set(link, "bidirectional", bidirectional);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "start", start != null ? GetGameObjectPath(start.gameObject) : null },
                { "end", end != null ? GetGameObjectPath(end.gameObject) : null },
                { "followsObjects", follows },
                { "biDirectional", bidirectional }
            };
            if (start == null || end == null)
                result["warning"] = "Without both start_point and end_point the missing side stays at its default, close to the object itself.";
            else if (!follows)
                result["message"] = "This version of AI Navigation stores fixed points: call this again on a new object if the start or the end moves.";
            return result;
        }

        private static object GetNavMeshInfo(Dictionary<string, object> p)
        {
            var triangulation = NavMesh.CalculateTriangulation();

            // Count agents and obstacles in scene
            var agents = FindObjectsByTypeCompat<NavMeshAgent>();
            var obstacles = FindObjectsByTypeCompat<NavMeshObstacle>();

            var agentList = new List<object>();
            foreach (var agent in agents)
            {
                agentList.Add(new Dictionary<string, object>
                {
                    { "gameObject", agent.gameObject.name },
                    { "speed", agent.speed },
                    { "enabled", agent.enabled }
                });
            }

            var obstacleList = new List<object>();
            foreach (var obstacle in obstacles)
            {
                obstacleList.Add(new Dictionary<string, object>
                {
                    { "gameObject", obstacle.gameObject.name },
                    { "shape", obstacle.shape.ToString() },
                    { "carving", obstacle.carving }
                });
            }

            return new Dictionary<string, object>
            {
                { "hasNavMesh", triangulation.vertices.Length > 0 },
                { "vertices", triangulation.vertices.Length },
                { "triangles", triangulation.indices.Length / 3 },
                { "agents", agentList },
                { "obstacles", obstacleList }
            };
        }
    }
}
