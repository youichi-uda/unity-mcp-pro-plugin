using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class TerrainCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_terrain", CreateTerrain);
            router.Register("set_terrain_heightmap", SetTerrainHeightmap);
            router.Register("add_terrain_layer", AddTerrainLayer);
            router.Register("set_terrain_trees", SetTerrainTrees);
        }

        private static object CreateTerrain(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_terrain");
            string name = GetStringParam(p, "name", "Terrain");
            int width = GetIntParam(p, "width", 500);
            int length = GetIntParam(p, "length", 500);
            int height = GetIntParam(p, "height", 200);
            int heightmapResolution = GetIntParam(p, "heightmap_resolution", 513);
            string posStr = GetStringParam(p, "position");

            var terrainData = new TerrainData();
            terrainData.heightmapResolution = heightmapResolution;
            terrainData.size = new Vector3(width, height, length);

            // Save terrain data as asset
            // The caller did not pick this path, so a second terrain gets its own file
            // instead of replacing the data of the first.
            string assetPath = AssetDatabase.GenerateUniqueAssetPath($"Assets/{name}_Data.asset");
            AssetDatabase.CreateAsset(terrainData, assetPath);

            var go = Terrain.CreateTerrainGameObject(terrainData);
            go.name = name;
            Undo.RegisterCreatedObjectUndo(go, "MCP: Create Terrain");

            if (!string.IsNullOrEmpty(posStr))
                go.transform.position = TypeParser.ParseVector3(posStr);

            AssetDatabase.SaveAssets();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "size", $"{width}x{height}x{length}" },
                { "heightmapResolution", heightmapResolution },
                { "dataAsset", assetPath },
                { "path", GetGameObjectPath(go) }
            };
        }

        private static object SetTerrainHeightmap(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_terrain_heightmap");
            string goPath = GetStringParam(p, "game_object_path");
            string mode = GetStringParam(p, "mode");
            float value = GetFloatParam(p, "value", 0f);
            int radius = GetIntParam(p, "radius", 50);
            float strength = GetFloatParam(p, "strength", 0.1f);

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            var terrain = go.GetComponent<Terrain>();
            if (terrain == null)
                throw new ArgumentException($"No Terrain on {go.name}");

            var data = terrain.terrainData;
            int res = data.heightmapResolution;
            int centerX = GetIntParam(p, "center_x", res / 2);
            int centerY = GetIntParam(p, "center_y", res / 2);

            if (string.IsNullOrEmpty(mode))
            {
                var others = Array.FindAll(new[] { "center_x", "center_y", "radius", "strength", "scale" }, p.ContainsKey);
                if (others.Length > 0)
                    throw new ArgumentException($"mode is needed with {string.Join(", ", others)}: 'raise' lifts one area and 'perlin' replaces all heights with noise. " +
                        "Without a mode the whole terrain would be made flat. Nothing was changed.");
                mode = "flat";
            }
            if (mode.ToLower() == "flat" && !(value >= 0f && value <= 1f))
                throw new ArgumentException($"value is a part of the terrain's height of {data.size.y}, from 0 to 1, not {value}. " +
                    $"For {value} units, pass {(value / data.size.y).ToString(System.Globalization.CultureInfo.InvariantCulture)}. Nothing was changed.");
            RecordUndo(data, "Set Heightmap");

            switch (mode.ToLower())
            {
                case "flat":
                    var flatHeights = new float[res, res];
                    for (int y = 0; y < res; y++)
                        for (int x = 0; x < res; x++)
                            flatHeights[y, x] = value;
                    data.SetHeights(0, 0, flatHeights);
                    break;

                case "raise":
                    // From the center to the nearest point of the terrain.
                    var outside = new Vector2((float)centerX - Mathf.Clamp(centerX, 0, res - 1), (float)centerY - Mathf.Clamp(centerY, 0, res - 1));
                    if (radius <= 0 || outside.magnitude >= radius)
                        throw new ArgumentException($"That circle is outside the terrain, so nothing was changed. center_x, center_y and radius are in heightmap points, from 0 to {res - 1}; " +
                            $"one unit in the scene is {((res - 1) / data.size.x).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} points along X and {((res - 1) / data.size.z).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} along Z.");
                    var currentHeights = data.GetHeights(0, 0, res, res);
                    for (int y = 0; y < res; y++)
                    {
                        for (int x = 0; x < res; x++)
                        {
                            float dist = Mathf.Sqrt((x - centerX) * (x - centerX) + (y - centerY) * (y - centerY));
                            if (dist < radius)
                            {
                                float falloff = 1f - (dist / radius);
                                currentHeights[y, x] += strength * falloff;
                                currentHeights[y, x] = Mathf.Clamp01(currentHeights[y, x]);
                            }
                        }
                    }
                    data.SetHeights(0, 0, currentHeights);
                    break;

                case "perlin":
                    float scale = GetFloatParam(p, "scale", 20f);
                    var perlinHeights = new float[res, res];
                    for (int y = 0; y < res; y++)
                    {
                        for (int x = 0; x < res; x++)
                        {
                            perlinHeights[y, x] = Mathf.PerlinNoise(
                                (float)x / res * scale,
                                (float)y / res * scale
                            ) * strength;
                        }
                    }
                    data.SetHeights(0, 0, perlinHeights);
                    break;

                default:
                    throw new ArgumentException($"Unknown mode: {mode}. Use 'flat', 'raise', or 'perlin'");
            }

            terrain.Flush();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "terrain", go.name },
                { "mode", mode },
                { "resolution", res }
            };
        }

        private static object AddTerrainLayer(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_terrain_layer");
            string goPath = GetStringParam(p, "game_object_path");
            string diffusePath = GetStringParam(p, "diffuse_texture");
            string normalPath = GetStringParam(p, "normal_texture");
            float tileX = GetFloatParam(p, "tile_size_x", 15f);
            float tileY = GetFloatParam(p, "tile_size_y", 15f);

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");
            if (string.IsNullOrEmpty(diffusePath))
                throw new ArgumentException("diffuse_texture is required");

            var go = FindGameObject(goPath);
            var terrain = go.GetComponent<Terrain>();
            if (terrain == null)
                throw new ArgumentException($"No Terrain on {go.name}");

            var diffuse = AssetDatabase.LoadAssetAtPath<Texture2D>(diffusePath);
            if (diffuse == null)
                throw new ArgumentException($"Texture not found at: {diffusePath}");

            var layer = new TerrainLayer();
            layer.diffuseTexture = diffuse;
            layer.tileSize = new Vector2(tileX, tileY);

            if (!string.IsNullOrEmpty(normalPath))
            {
                var normal = AssetDatabase.LoadAssetAtPath<Texture2D>(normalPath);
                if (normal != null)
                    layer.normalMapTexture = normal;
            }

            // Save the terrain layer as an asset
            string layerPath = AssetDatabase.GenerateUniqueAssetPath($"Assets/TerrainLayer_{diffuse.name}.asset");
            AssetDatabase.CreateAsset(layer, layerPath);

            var data = terrain.terrainData;
            RecordUndo(data, "Add Terrain Layer");

            var layers = new List<TerrainLayer>(data.terrainLayers);
            layers.Add(layer);
            data.terrainLayers = layers.ToArray();

            AssetDatabase.SaveAssets();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "terrain", go.name },
                { "layerCount", data.terrainLayers.Length },
                { "diffuse", diffuse.name },
                { "layerAsset", layerPath }
            };
        }

        private static object SetTerrainTrees(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_terrain_trees");
            string goPath = GetStringParam(p, "game_object_path");
            string prefabPath = GetStringParam(p, "tree_prefab");
            int count = GetIntParam(p, "count", 100);
            float minHeight = GetFloatParam(p, "min_height", 0.8f);
            float maxHeight = GetFloatParam(p, "max_height", 1.2f);
            float minWidth = GetFloatParam(p, "min_width", 0.8f);
            float maxWidth = GetFloatParam(p, "max_width", 1.2f);
            if (count <= 0) throw new ArgumentException("count must be more than 0");

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");
            if (string.IsNullOrEmpty(prefabPath))
                throw new ArgumentException("tree_prefab is required");

            var go = FindGameObject(goPath);
            var terrain = go.GetComponent<Terrain>();
            if (terrain == null)
                throw new ArgumentException($"No Terrain on {go.name}");

            var treePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (treePrefab == null)
                throw new ArgumentException($"Tree prefab not found at: {prefabPath}");

            var data = terrain.terrainData;
            // With one fixed seed a second kind of tree would stand exactly where the first one does.
            int seed = GetIntParam(p, "seed", 42 + data.treeInstanceCount);
            RecordUndo(data, "Set Terrain Trees");

            // Add tree prototype if not already present
            var protos = new List<TreePrototype>(data.treePrototypes);
            int protoIdx = -1;
            for (int i = 0; i < protos.Count; i++)
            {
                if (protos[i].prefab == treePrefab)
                {
                    protoIdx = i;
                    break;
                }
            }

            if (protoIdx < 0)
            {
                protos.Add(new TreePrototype { prefab = treePrefab });
                data.treePrototypes = protos.ToArray();
                protoIdx = protos.Count - 1;
            }

            // Generate random tree instances
            var rng = new System.Random(seed);
            var trees = new List<TreeInstance>(data.treeInstances);

            for (int i = 0; i < count; i++)
            {
                float x = (float)rng.NextDouble(), z = (float)rng.NextDouble();
                var tree = new TreeInstance
                {
                    prototypeIndex = protoIdx,
                    // On the ground; the trees that were there keep their height.
                    position = new Vector3(x, data.GetInterpolatedHeight(x, z) / data.size.y, z),
                    widthScale = Mathf.Lerp(minWidth, maxWidth, (float)rng.NextDouble()),
                    heightScale = Mathf.Lerp(minHeight, maxHeight, (float)rng.NextDouble()),
                    color = Color.white,
                    lightmapColor = Color.white,
                    rotation = (float)(rng.NextDouble() * Mathf.PI * 2)
                };
                trees.Add(tree);
            }

            data.SetTreeInstances(trees.ToArray(), false);
            terrain.Flush();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "terrain", go.name },
                { "treesAdded", count },
                { "seed", seed },
                { "totalTrees", data.treeInstances.Length },
                { "prototype", treePrefab.name }
            };
        }
    }
}
